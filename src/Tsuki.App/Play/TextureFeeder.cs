// Resolves every TextureRef a display list names into a GL texture (ARCHITECTURE 4.3, 6.3; package K6): picture tiles, UI sheet tiles (and the whole-sheet
// quads of the message window, D = -1), glyph pages, parts.mrg pictures, save thumbnails and the current frame of each movie slot. Tiles are decoded on the
// decode workers and uploaded in byte-capped slices by the upload scheduler; a frame that needs a texture which is not resident yet waits for it (up to a
// budget), so a scene change never shows a quad missing for a few frames. Captures are the compositor's own.
using System.Diagnostics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using Tsuki.Data;
using Tsuki.Data.Fonts;
using Tsuki.Data.Images;
using Tsuki.Engine.Contracts;
using Tsuki.Media.Movie;
using Tsuki.Platform.Input;
using Tsuki.Render.Compositor;
using Tsuki.Render.Textures;
using Tsuki.Ui;

namespace Tsuki.App.Play;

/// <summary>Counters of a <see cref="TextureFeeder"/>.</summary>
/// <param name="Requested">Tiles queued for decoding.</param>
/// <param name="Waits">Frames that waited for a texture.</param>
/// <param name="WaitMilliseconds">Total time spent waiting.</param>
/// <param name="TimedOut">Frames whose wait ran out of budget.</param>
/// <param name="Failures">Decode jobs that threw.</param>
/// <param name="MovieUploads">Movie frames uploaded.</param>
/// <param name="Prefetched">Tiles queued by the look-ahead before a frame named them.</param>
public readonly record struct FeederStats(long Requested, long Waits, double WaitMilliseconds, long TimedOut, long Failures, long MovieUploads, long Prefetched = 0);

/// <summary>Loads and uploads the textures of display lists.</summary>
public sealed class TextureFeeder : IDisposable
{
    [ThreadStatic]
    private static TileScratch? t_scratch;

    private readonly GameFolderSource _data;
    private readonly TextureCache _cache;
    private readonly StagingPool _pool = new();
    private readonly UploadScheduler _scheduler;
    private readonly DecodeWorkers _workers;
    private readonly HashSet<TextureRef> _queued = [];
    private readonly HashSet<TextureRef> _wanted = [];
    private long _prefetched;

    /// <summary>The keys the last <see cref="EnsureResident"/> had to queue itself (not seen by the look-ahead): the hitch log names their pictures.</summary>
    public List<TextureRef> LastFresh { get; } = [];
    private readonly Dictionary<int, (long Index, double Pts, WeakReference<VideoFrame> Source)> _movieShown = [];
    private readonly Dictionary<Language, int> _fontCursor = [];
    private ImageMzp? _image;
    private (int Archive, int Entry) _imageId;
    private byte[] _rgba = [];
    private long _requested;
    private long _waits;
    private double _waitMs;
    private long _timedOut;
    private long _movieUploads;
    private Picture? _partsPicture;
    private int _partsIndex = -1;

    /// <summary>Creates the feeder over a game source and a cache.</summary>
    public TextureFeeder(GameFolderSource data, TextureCache cache, int workers = 0)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(cache);
        _data = data;
        _cache = cache;
        _scheduler = new UploadScheduler(cache, _pool)
        {
            // uploaded: no longer queued, whether or not the cache keeps it (issue #13)
            Uploaded = key => _queued.Remove(key),
        };
        _workers = new DecodeWorkers(_scheduler, workers);
    }

    /// <summary>The save thumbnails (slot to pixels), set by the services.</summary>
    public Func<int, UiThumbnail?>? Thumbnails { get; set; }

    /// <summary>The frame to show for a movie slot, set by the movie host.</summary>
    public Func<int, VideoFrame?>? MovieFrames { get; set; }

    /// <summary>The movie is still opening or this frame is a virtual playback tick.</summary>
    public bool WaitingForMovie { get; private set; }

    /// <summary>The pictures the menus compose at run time from the player's sheets (package K33), by texture key; set by the host from the UI's assets.</summary>
    public Func<TextureRef, UiComposedPicture?>? Composed { get; set; }

    /// <summary>The staging pool (for the memory log).</summary>
    public StagingPool Pool => _pool;

    /// <summary>The sizes of the feeder's own sets, for the memory log (package K11).</summary>
    public string DescribeQueues() => $"queued set {_queued.Count}, wanted {_wanted.Count}, movie slots {_movieShown.Count}";

    /// <summary>The first decode failure, or null.</summary>
    public Exception? Fault => _workers.Fault;

    /// <summary>The counters.</summary>
    public FeederStats Stats => new(_requested, _waits, _waitMs, _timedOut, _workers.Fault is null ? 0 : 1, _movieUploads, _prefetched);

    /// <summary>
    /// Names textures that the next frames are expected to need (the host's look-ahead): their tiles are decoded by the workers behind every tile a frame is
    /// waiting for, so a scene change that names them finds them resident. Keys that are resident or already queued are skipped.
    /// </summary>
    public void Prefetch(IReadOnlyList<TextureRef> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (_cache.PinnedBytes >= _cache.CapacityBytes)
        {
            return;             // the frame on the screen fills the cache by itself (issue #13): a look-ahead tile would be evicted the moment it is uploaded
        }

        for (int i = 0; i < keys.Count; i++)
        {
            TextureRef key = keys[i];
            if (key.Kind == TextureKind.PictureTile && key.A != UiPictureArchive.Parts && !_cache.Touch(key) && _queued.Add(key))
            {
                _requested++;
                _prefetched++;
                _workers.EnqueueBackground(PictureJob(key));
            }
        }
    }

    /// <summary>Tiles queued or being decoded.</summary>
    public int Pending => _workers.Pending + _scheduler.Pending;

    /// <summary>
    /// Makes every texture the list names resident: movie frames and thumbnails are uploaded at once, tiles are decoded and uploaded, waiting at most
    /// <paramref name="budget"/> for them. Returns the textures still missing.
    /// </summary>
    public int EnsureResident(DisplayList list, TimeSpan budget)
    {
        ArgumentNullException.ThrowIfNull(list);
        _wanted.Clear();
        LastFresh.Clear();
        WaitingForMovie = false;
        // the textures this frame draws are not evicted while it is prepared, however many they are (issue #13). All of them are named before anything is
        // uploaded: an upload trims the cache, and a movie frame uploaded in the middle of the list evicted the textures named after it
        _cache.BeginFrame();
        foreach (ref readonly DrawCmd c in list.Commands)
        {
            if (c.Kind == DrawKind.TexturedQuad && c.Texture.Kind is not (TextureKind.Capture or TextureKind.None)
                && !DisplayListExecutor.SkipTile(c, Viewport.CanvasWidth, Viewport.CanvasHeight))
            {
                _cache.Pin(c.Texture);                          // a resident one is now the newest too (package K15)
            }
        }

        int fresh = 0;
        foreach (ref readonly DrawCmd c in list.Commands)
        {
            if (c.Kind != DrawKind.TexturedQuad || DisplayListExecutor.SkipTile(c, Viewport.CanvasWidth, Viewport.CanvasHeight))
            {
                continue;
            }

            TextureRef key = c.Texture;
            switch (key.Kind)
            {
                case TextureKind.Capture:
                case TextureKind.None:
                    break;
                case TextureKind.MovieFrame:
                    UploadMovieFrame(key);
                    break;
                case TextureKind.Thumbnail:
                    UploadThumbnail(key);
                    break;
                case TextureKind.UiComposed:
                    UploadComposed(key);
                    break;
                default:
                    if (!_cache.Contains(key) && !_workers.HasFailed(key) && _wanted.Add(key))
                    {
                        // a tile the look-ahead queued is already on its way; if it still waits among the background jobs it moves to the urgent queue
                        if (_queued.Add(key))
                        {
                            Enqueue(key);
                            LastFresh.Add(key);
                            fresh++;
                        }
                        else
                        {
                            _workers.Promote(key);              // queued by the look-ahead: now a frame waits for it
                        }
                    }

                    break;
            }
        }

        _cache.TrimUnpinned();                  // what a larger frame before this one left above the cap
        if (_wanted.Count == 0)
        {
            PumpReadyTiles();
            return 0;
        }

        var sw = Stopwatch.StartNew();
        int missing = _wanted.Count;
        while (missing > 0 && sw.Elapsed < budget)
        {
            _scheduler.UploadSlice();
            missing = CountMissing();
            if (missing > 0)
            {
                if (_workers.Fault is not null && _workers.Pending == 0 && _scheduler.Pending == 0)
                {
                    break;                                 // the rest failed to decode: do not wait for them
                }

                Thread.Sleep(0);
            }
        }

        _scheduler.UploadSlice();
        missing = CountMissing();
        if (fresh > 0 || missing > 0 || sw.Elapsed.TotalMilliseconds >= 1)
        {
            _waits++;
            _waitMs += sw.Elapsed.TotalMilliseconds;
        }

        // A zero budget is the live loop polling the queue. It has no timeout.
        if (missing > 0 && budget > TimeSpan.Zero && sw.Elapsed >= budget)
        {
            _timedOut++;
        }

        return missing;
    }

    /// <summary>
    /// Keep the worker pool supplied with free staging buffers. A burst of background
    /// tiles used to fill the 64 MiB pool, blocking urgent work behind future images.
    /// Stop at a slice boundary and never wait for a decoder on the display thread.
    /// </summary>
    internal void PumpReadyTiles()
    {
        if (_scheduler.Pending == 0)
        {
            return;
        }

        long start = Stopwatch.GetTimestamp();
        int slices = _cache.CapacityBytes >= (1536L << 20) ? 5 : 1;
        for (int i = 0; i < slices; i++)
        {
            UploadSliceStats slice = _scheduler.UploadSlice();
            if (slice.Pending == 0 || slice.Tiles == 0 || Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 1.0)
            {
                break;
            }
        }
    }

    private int CountMissing()
    {
        int missing = 0;
        foreach (TextureRef k in _wanted)
        {
            if (!_cache.Contains(k) && !_workers.HasFailed(k))
            {
                missing++;
                _workers.Promote(k);                        // a tile of the look-ahead that a frame now needs jumps the queues
            }
        }

        return missing;
    }

    private void Enqueue(in TextureRef key)
    {
        _requested++;
        switch (key.Kind)
        {
            case TextureKind.PictureTile when key.A == UiPictureArchive.Parts:
                _workers.Enqueue(PartsJob(key));
                break;
            case TextureKind.PictureTile:
                _workers.Enqueue(PictureJob(key));
                break;
            case TextureKind.UiTile when key.D < 0:
                _workers.Enqueue(WholeSheetJob(key));
                break;
            case TextureKind.UiTile:
                _workers.Enqueue(SheetTileJob(key));
                break;
            case TextureKind.GlyphPage:
                _workers.Enqueue(GlyphJob(key));
                break;
            default:
                throw new InvalidOperationException($"no texture source for {key}");
        }
    }

    private DecodeJob PictureJob(TextureRef key)
    {
        // An entire run of tiles shares the same read-only image header and section table.
        // Each worker uses its own scratch storage and closes over this particular image.
        if (_image is null || _imageId != (key.A, key.B))
        {
            _image = _data.OpenImage(key.A, key.B);
            _imageId = (key.A, key.B);
        }

        ImageMzp image = _image;
        ImageHeader h = image.Header;
        if (GameTextureProvider.IsTransitionRule(key))
        {
            return WholeImageJob(key, image);
        }

        // a key with D != 0 is a STEC / SNX grade key (GradeKeys): the colour kernel runs on the decode worker through TextureCache.Grader (package K7)
        return new DecodeJob(key, h.TileWidth, h.TileHeight, rgba => image.DecodeTile(key.C, Scratch(), rgba));
    }

    private DecodeJob SheetTileJob(TextureRef key)
    {
        ImageMzp image = _data.OpenUiSheetImage((UiSet)key.A, (Language)key.B, key.C);
        ImageHeader h = image.Header;
        return new DecodeJob(key, h.TileWidth, h.TileHeight, rgba => image.DecodeTile(key.D, Scratch(), rgba));
    }

    private DecodeJob WholeSheetJob(TextureRef key)
    {
        ImageMzp image = _data.OpenUiSheetImage((UiSet)key.A, (Language)key.B, key.C);
        return WholeImageJob(key, image);
    }

    internal static DecodeJob WholeImageJob(TextureRef key, ImageMzp image)
    {
        ImageHeader h = image.Header;
        return new DecodeJob(key, h.DisplayWidth, h.DisplayHeight, rgba =>
        {
            // Decode into the final staging buffer with one reusable tile. No array of
            // decoded tiles and no second full-resolution copy for a transition mask.
            byte[] tile = System.Buffers.ArrayPool<byte>.Shared.Rent(h.TileRgbaBytes);
            try
            {
                rgba.Clear();
                TileScratch scratch = Scratch();
                for (int t = 0; t < h.Tiles; t++)
                {
                    if (!h.IsLive(t))
                    {
                        continue;
                    }

                    var (sx, sy, w, height, x, y) = h.TileWindow(t);
                    if (w <= 0 || height <= 0)
                    {
                        continue;
                    }

                    image.DecodeTile(t, scratch, tile.AsSpan(0, h.TileRgbaBytes));
                    for (int row = 0; row < height; row++)
                    {
                        int source = ((sy + row) * h.TileWidth + sx) * 4;
                        int output = ((y + row) * h.DisplayWidth + x) * 4;
                        tile.AsSpan(source, w * 4).CopyTo(rgba.Slice(output, w * 4));
                    }
                }
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(tile);
            }
        });
    }

    /// <summary>Use quiet frames to warm the current language without competing with scene changes.</summary>
    public void WarmFont(Language language)
    {
        if (_cache.CapacityBytes < (1536L << 20) || _queued.Count > 0 || _cache.PinnedBytes + (16L << 20) > _cache.CapacityBytes)
        {
            return;
        }

        int page = _fontCursor.GetValueOrDefault(language) + 1;
        int remaining = 2;
        while (page < FontArchive.PageCount && remaining > 0)
        {
            TextureRef key = TextureRef.ForGlyphPage(language, page);
            _fontCursor[language] = page++;
            if (!_cache.Contains(key) && !_workers.HasFailed(key) && _queued.Add(key))
            {
                _requested++;
                _prefetched++;
                _workers.EnqueueBackground(GlyphJob(key));
                remaining--;
            }
        }
    }

    private DecodeJob GlyphJob(TextureRef key)
    {
        int size = key.B == 0 ? 256 : 1024;
        return new DecodeJob(key, size, size, rgba =>
        {
            FontPage page = _data.FontPage((Language)key.A, key.B);
            if (page.Width != size || page.Height != size)
            {
                throw new InvalidDataException($"unexpected dimensions for font {key}: {page.Width} x {page.Height}");
            }

            page.Rgba.Span.CopyTo(rgba);
        });
    }

    private DecodeJob PartsJob(TextureRef key)
    {
        Picture picture;
        lock (this)
        {
            if (_partsIndex != key.B || _partsPicture is null)
            {
                _partsPicture = _data.Parts(key.B) ?? throw new InvalidOperationException($"parts.mrg has no entry {key.B}");
                _partsIndex = key.B;
            }

            picture = _partsPicture;
        }

        PictureTile tile = picture.Tiles.First(t => t.Index == key.C);
        return new DecodeJob(key, tile.StoredWidth, tile.StoredHeight, rgba => tile.Rgba.Span.CopyTo(rgba));
    }

    private static TileScratch Scratch() => t_scratch ??= new TileScratch();

    private void UploadThumbnail(in TextureRef key)
    {
        if (_cache.Contains(key) || Thumbnails?.Invoke(key.A) is not { } thumb)
        {
            return;
        }

        _cache.Upload(key, thumb.Width, thumb.Height, thumb.Rgba.Span);
    }

    private void UploadComposed(in TextureRef key)
    {
        if (_cache.Contains(key) || Composed?.Invoke(key) is not { } pic)
        {
            return;
        }

        _cache.Upload(key, pic.Width, pic.Height, pic.Rgba.Span);
    }

    private void UploadMovieFrame(in TextureRef key)
    {
        VideoFrame? frame = MovieFrames?.Invoke(key.A);
        if (frame is null)
        {
            // No decoded image yet. The source-over pass must not expose the
            // previous movie's last frame while another clip opens in this slot.
            WaitingForMovie = true;
            if (_movieShown.Remove(key.A) || !_cache.Contains(key))
            {
                _cache.Upload(key, 1, 1, [0, 0, 0, 0]);
            }

            return;
        }

        // Two different movies can start on index 0 and the same PTS in the same slot.
        if (_movieShown.TryGetValue(key.A, out var last) && last.Index == frame.Index && last.Pts == frame.Pts
            && last.Source.TryGetTarget(out VideoFrame? source) && ReferenceEquals(source, frame) && _cache.Contains(key))
        {
            return;
        }

        int w = frame.Width, h = frame.Height;
        if (_rgba.Length < w * h * 4)
        {
            _rgba = new byte[w * h * 4];
        }

        YuvConverter.ToRgba(frame, _rgba);
        _cache.Upload(key, w, h, _rgba);
        var reference = last.Source ?? new WeakReference<VideoFrame>(frame);
        reference.SetTarget(frame);
        _movieShown[key.A] = (frame.Index, frame.Pts, reference);
        _movieUploads++;
    }

    /// <inheritdoc/>
    public void Dispose() => _workers.Dispose();
}

/// <summary>yuv420p to RGBA8 (BT.709 limited range, the way the movies are tagged; ARCHITECTURE 7.5).</summary>
public static class YuvConverter
{
    /// <summary>Converts <paramref name="frame"/> into <paramref name="rgba"/> (<c>Width * Height * 4</c> bytes, alpha 255).</summary>
    public static void ToRgba(VideoFrame frame, byte[] rgba)
    {
        int w = frame.Width;
        int h = frame.Height;
        byte[] yp = frame.Y, up = frame.U, vp = frame.V;
        Parallel.For(0, h / 2, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount) }, row =>
        {
            int first = 0;
            int co = row * (w / 2);
            if (Avx2.IsSupported)
            {
                // One chroma sample is shared by a 2x2 block. Apply the same
                // integer BT.709 coefficients and the same rounding as below.
                int top = row * 2 * w;
                for (; first <= w - 8; first += 8)
                {
                    int index = co + first / 2;
                    Vector256<int> d = DuplicateChroma(up, index);
                    Vector256<int> e = DuplicateChroma(vp, index);
                    var r = e * 459;
                    var g = d * -55 - e * 136;
                    var b = d * 541;
                    StoreEight(yp, top + first, r, g, b, rgba);
                    StoreEight(yp, top + first + w, r, g, b, rgba);
                }
            }

            for (int dy = 0; dy < 2; dy++)
            {
                int y = (row * 2) + dy;
                int yo = y * w;
                int o = (yo + first) * 4;
                for (int x = first; x < w; x++)
                {
                    int c = yp[yo + x] - 16;
                    int d = up[co + (x >> 1)] - 128;
                    int e = vp[co + (x >> 1)] - 128;
                    int c298 = 298 * c;
                    rgba[o] = Clamp((c298 + (459 * e) + 128) >> 8);
                    rgba[o + 1] = Clamp((c298 - (55 * d) - (136 * e) + 128) >> 8);
                    rgba[o + 2] = Clamp((c298 + (541 * d) + 128) >> 8);
                    rgba[o + 3] = 255;
                    o += 4;
                }
            }
        });
    }

    private static byte Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);

    private static Vector256<int> DuplicateChroma(byte[] plane, int offset)
    {
        var c = Vector128.CreateScalar(BitConverter.ToUInt32(plane, offset)).AsByte();
        return Avx2.ConvertToVector256Int32(Sse2.UnpackLow(c, c)) - Vector256.Create(128);
    }

    private static void StoreEight(byte[] y, int index, Vector256<int> r, Vector256<int> g, Vector256<int> b, byte[] rgba)
    {
        static Vector256<int> Channel(Vector256<int> v) =>
            Vector256.Min(Vector256.Max(v >> 8, Vector256<int>.Zero), Vector256.Create(255));

        var luma = Vector128.CreateScalar(BitConverter.ToUInt64(y, index)).AsByte();
        var c = Avx2.ConvertToVector256Int32(luma) * 298 + Vector256.Create(128 - 16 * 298);
        var pixels = Channel(c + r) | (Channel(c + g) << 8) | (Channel(c + b) << 16) | Vector256.Create(unchecked((int)0xFF000000));
        pixels.AsByte().CopyTo(rgba.AsSpan(index * 4, 32));
    }
}
