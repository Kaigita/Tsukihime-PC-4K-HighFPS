using Tsuki.Engine.Contracts;

namespace Tsuki.Render.Compositor;

/// <summary>
/// Tracks adjacent simulation frames, never advancing the game. Only matching screen-space
/// primitives can move. Capture writes, offscreen passes and scene changes form hard barriers.
/// The simulation's own list may be overwritten as soon as the next logic tick starts.
/// </summary>
public sealed class FrameMotion
{
    private DisplayList _from = new();
    private DisplayList _to = new();
    private bool[] _moves = [];
    private long _last = -2;
    private int _uiStart = int.MaxValue;
    private bool _same;
    private bool _simple;
    private bool _canMeasure;
    private bool _stillPicture;
    private bool _settledPage;
    private const int QuietFrames = 6;
    private int _common;
    private int _quiet;
    private bool _validated;
    private bool _probing;
    private PixelRect _region;

    /// <summary>First quad that needs a fresh draw for fractional presentation.</summary>
    public int First { get; private set; } = -1;

    /// <summary>Index of the last completed simulation tick.</summary>
    public long Frame => _last;

    /// <summary>True when an additional display refresh can show a different image.</summary>
    public bool Active => First >= 0;

    /// <summary>Only a previously validated, pointwise page can stay on screen during an identical tick.</summary>
    public bool RepeatingPage => _same && _validated && _canMeasure;

    /// <summary>The current immutable display commands.</summary>
    public ReadOnlySpan<DrawCmd> Commands => _to.Commands;

    /// <summary>Drop both sides of the interpolation interval after a seek, hold or focus change.</summary>
    public void Reset()
    {
        _last = -2;
        _uiStart = int.MaxValue;
        _same = false;
        _simple = false;
        _canMeasure = false;
        _stillPicture = false;
        ForgetRegion();
        First = -1;
        _from.Reset(-1);
        _to.Reset(-1);
    }

    /// <summary>Record one completed frame. A dropped tick or a different screen starts a new interval.</summary>
    public void Prepare(DisplayList list, long frame, bool interpolate = true, bool persistent = false,
        int uiStart = int.MaxValue, TextureRef? backdropParticle = null, bool checkStillPictures = false)
    {
        ArgumentNullException.ThrowIfNull(list);
        bool adjacent = frame == _last + 1;
        int previousUiStart = _uiStart;
        _uiStart = uiStart;
        _last = frame;
        First = -1;
        (_from, _to) = (_to, _from);
        _to.Reset(frame);
        if (_moves.Length < list.Count)
        {
            Array.Resize(ref _moves, Math.Max(256, list.Count * 2));
        }

        ReadOnlySpan<DrawCmd> old = _from.Commands;
        _same = adjacent && old.Length == list.Count;
        _canMeasure = persistent && adjacent && _simple;
        _simple = true;
        _common = 0;
        for (int i = 0; i < list.Count; i++)
        {
            ref readonly DrawCmd c = ref list.Commands[i];
            _to.Add(c);
            _moves[i] = false;
            bool equal = adjacent && i < old.Length && old[i] == c;
            _same &= equal;
            _simple &= Pointwise(c);
            _canMeasure &= _simple && c.Texture.Kind != TextureKind.MovieFrame;
            if (equal && i == _common)
            {
                _common++;
            }
            // Everything before the last side effect is already baked into the new prefix.
            // Never run captures, clears, temporary targets or overlay snapshots twice.
            if (c.Target != 0 || c.Kind is DrawKind.Capture or DrawKind.Clear)
            {
                First = -1;
                continue;
            }

            if (equal || !interpolate || !adjacent || i >= old.Length || c.Kind is not (DrawKind.TexturedQuad or DrawKind.FillQuad)
                || c.Texture.Kind == TextureKind.MovieFrame || c.Fx.Nearest || c.Fx.Mask != 0
                || c.Fx.Pass == QuadPass.Blur)
            {
                continue;
            }

            ref readonly DrawCmd a = ref old[i];
            // A particle disappearing or a line of preview text growing can shift the
            // entire button guide by one draw. Rounded keys alone can have hundreds
            // of interchangeable solid strips. Never tween one strip into another.
            bool ui = i >= uiStart;
            if (ui != (i >= previousUiStart))
            {
                continue;
            }

            if (ui || c.Kind == DrawKind.FillQuad || c.Texture.Kind is TextureKind.GlyphPage or TextureKind.Thumbnail or TextureKind.UiComposed)
            {
                // Keep fades and focus pulses at fixed positions. The MenuParts
                // sparks can travel up to 6.4 canvas pixels per tick near the top.
                bool spark = ui && c.Kind == DrawKind.TexturedQuad && c.Texture == backdropParticle;
                float travel = spark ? 7f : 0f;
                if (!InRange(a.V0, c.V0, travel) || !InRange(a.V1, c.V1, travel)
                    || !InRange(a.V2, c.V2, travel) || !InRange(a.V3, c.V3, travel))
                {
                    continue;
                }
            }

            if (Compatible(a, c))
            {
                _moves[i] = true;
                if (First < 0)
                {
                    First = i;
                }
            }
        }

        // A fractional frame needs the background before the first glyph, even if only the last line changes.
        // Keep the prefix outside a fading run so the entire page is composited exactly once.
        if (First > 0 && Commands[First].PageOpacity is { } opacity
            && (opacity < 255 || old[First].PageOpacity is < 255))
        {
            while (First > 0 && Commands[First - 1].PageOpacity == opacity)
            {
                First--;
            }
        }

        _to.Seal();
        // A static picture can occur just before the decoder starts. Check the
        // first repeat while the graphics driver is free. Keep any established
        // partial redraw plan for a page with a moving cursor.
        bool still = checkStillPictures && persistent && _same && _region.Width == 0 && IsStillPicture(Commands);
        if (still && !_stillPicture)
        {
            _quiet = QuietFrames - 1;
        }

        _stillPicture = still;
        _canMeasure |= still;
        _settledPage &= _same && _canMeasure;
        if (!_canMeasure)
        {
            ForgetRegion();
        }
    }

    private static bool IsStillPicture(ReadOnlySpan<DrawCmd> commands)
    {
        // Starting with a picture never restores the previous clean surface. The
        // next evaluation depends only on the last composed image and fixed inputs.
        if (commands.IsEmpty || commands[0].Kind != DrawKind.TexturedQuad
            || commands[0].Texture.Kind != TextureKind.PictureTile)
        {
            return false;
        }

        foreach (ref readonly DrawCmd c in commands)
        {
            if (c.Kind == DrawKind.OverlaysBegin && c.Target == 0)
            {
                continue;
            }

            if (!Pointwise(c) || c.Texture.Kind == TextureKind.MovieFrame)
            {
                return false;
            }
        }

        return true;
    }

    // Pointwise blending with identical input and byte-identical output has
    // reached a fixed point. Do not resubmit the draws or wait for another GPU
    // query until a command changes or the persistent interval is broken.
    internal void NoteRepeat(bool samePixels) => _settledPage = samePixels && RepeatingPage && _simple;

    /// <summary>Reuse only independent frames or a GPU-verified still image.</summary>
    public bool CanReuse(bool clearAtStart, int width, int height)
    {
        if ((_stillPicture || _settledPage) && _validated && !clearAtStart)
        {
            return true;
        }

        if (!_same || !_simple)
        {
            return false;
        }

        if (clearAtStart)
        {
            return true;
        }

        if (Commands.IsEmpty)
        {
            return false;
        }

        // The video converter writes a constant 255 alpha byte. The host checks that
        // the movie frame itself has not changed since the previous presentation.
        ref readonly DrawCmd c = ref Commands[0];
        return c.Texture.Kind == TextureKind.MovieFrame && c.BlendState <= 1
            && (c.V0.Rgba & c.V1.Rgba & c.V2.Rgba & c.V3.Rgba) >> 24 == 255
            && c.V0.X == 0 && c.V0.Y == 0 && c.V1.X == width && c.V1.Y == 0
            && c.V2.X == 0 && c.V2.Y == height && c.V3.X == width && c.V3.Y == height;
    }

    private static bool Pointwise(in DrawCmd c) =>
        c.Kind is DrawKind.TexturedQuad or DrawKind.FillQuad
        && c.Target == 0 && c.Clip is null && c.Fx == default && c.EffectWord == 0 && c.BlendState <= 1
        && c.Texture.Kind is TextureKind.None or TextureKind.PictureTile or TextureKind.UiTile or TextureKind.GlyphPage or TextureKind.MovieFrame;

    private void ForgetRegion()
    {
        _probing = false;
        _validated = false;
        _settledPage = false;
        _quiet = 0;
        _region = default;
    }

    // A screen with alpha 254 can depend on its previous pixels even when every
    // vertex is identical. Wait for a byte-exact fixed point outside the changing
    // quads. All permitted operations read the backdrop only at their own pixel.
    internal PixelRect? PlanRedraw(GpuCompositor gpu, int scale, out PixelRect? check)
    {
        check = null;
        if (!_canMeasure)
        {
            ForgetRegion();
            return null;
        }

        // Cover both the old and the new suffix. No pixel once included in this
        // region can be dropped before a new full-frame comparison.
        _region = SuffixBounds(gpu, scale, _common, _region);
        if ((long)_region.Width * _region.Height > (long)gpu.Width * gpu.Height / 4)
        {
            ForgetRegion();
            return null;
        }

        if (_probing && gpu.PollStability() is bool same)
        {
            _probing = false;
            _validated = same;
            _quiet = 0;
        }

        if (_validated)
        {
            // On the tick that confirms a complete still, draw once more to
            // retain the clean picture under the overlays. Later ticks reuse
            // both surfaces without starting another compositor frame.
            return _stillPicture ? null : _region;
        }

        if (!_probing && ++_quiet >= QuietFrames)
        {
            gpu.KeepReference();
            check = _region;
            _probing = true;
        }

        return null;
    }

    // Every fractional vertex lies between its endpoints. Include later stationary
    // overlays too: replaying any translucent suffix twice would leave a trail.
    internal PixelRect? SampleBounds(GpuCompositor gpu, int scale)
    {
        PixelRect area = SuffixBounds(gpu, scale, First, default);
        return area.Width > 0 && (long)area.Width * area.Height <= (long)gpu.Width * gpu.Height / 4 ? area : null;
    }

    private PixelRect SuffixBounds(GpuCompositor gpu, int scale, int first, PixelRect prior)
    {
        int w = gpu.Width, h = gpu.Height;
        int left = prior.Width > 0 ? prior.X : w;
        int right = prior.X + prior.Width;
        int top = prior.Height > 0 ? prior.Y : h;
        int bottom = prior.Y + prior.Height;
        void Include(ReadOnlySpan<DrawCmd> cmds)
        {
            for (int i = first; i < cmds.Length; i++)
            {
                ref readonly DrawCmd c = ref cmds[i];
                if (c.Kind == DrawKind.OverlaysBegin)
                {
                    continue;
                }

                float x0 = MathF.Min(MathF.Min(c.V0.X, c.V1.X), MathF.Min(c.V2.X, c.V3.X));
                float x1 = MathF.Max(MathF.Max(c.V0.X, c.V1.X), MathF.Max(c.V2.X, c.V3.X));
                float y0 = MathF.Min(MathF.Min(c.V0.Y, c.V1.Y), MathF.Min(c.V2.Y, c.V3.Y));
                float y1 = MathF.Max(MathF.Max(c.V0.Y, c.V1.Y), MathF.Max(c.V2.Y, c.V3.Y));
                if (!float.IsFinite(x0) || !float.IsFinite(x1) || !float.IsFinite(y0) || !float.IsFinite(y1))
                {
                    left = top = 0;
                    right = w;
                    bottom = h;
                    return;
                }

                left = Math.Min(left, (int)Math.Clamp(MathF.Floor(x0 * scale) - 2, 0, w));
                top = Math.Min(top, (int)Math.Clamp(MathF.Floor(y0 * scale) - 2, 0, h));
                right = Math.Max(right, (int)Math.Clamp(MathF.Ceiling(x1 * scale) + 2, 0, w));
                bottom = Math.Max(bottom, (int)Math.Clamp(MathF.Ceiling(y1 * scale) + 2, 0, h));
            }
        }

        Include(_from.Commands);
        Include(Commands);
        return right > left && bottom > top ? new PixelRect(left, top, right - left, bottom - top) : default;
    }

    private static bool Compatible(in DrawCmd a, in DrawCmd b)
    {
        if (a.Kind != b.Kind || a.Target != b.Target || a.Texture != b.Texture || a.Clip != b.Clip
            || a.PageOpacity.HasValue != b.PageOpacity.HasValue || Math.Abs(a.PageOpacity.GetValueOrDefault() - b.PageOpacity.GetValueOrDefault()) > 64
            || a.EffectWord != b.EffectWord || a.BlendState != b.BlendState
            || !SameEffect(a.Fx, b.Fx) || !Near(a.V0, b.V0) || !Near(a.V1, b.V1)
            || !Near(a.V2, b.V2) || !Near(a.V3, b.V3))
        {
            return false;
        }

        // Disallow mirroring or degenerate geometry across a cut.
        return Area(a.V0, a.V1, a.V2) * Area(b.V0, b.V1, b.V2) > 0f
            && Area(a.V1, a.V2, a.V3) * Area(b.V1, b.V2, b.V3) > 0f;
    }

    private static float Area(in Vertex a, in Vertex b, in Vertex c) =>
        (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);

    private static bool InRange(in Vertex a, in Vertex b, float travel) =>
        MathF.Abs(a.X - b.X) <= travel && MathF.Abs(a.Y - b.Y) <= travel;

    private static bool Near(in Vertex a, in Vertex b) =>
        a.U == b.U && a.V == b.V && MathF.Abs(a.X - b.X) <= 144f && MathF.Abs(a.Y - b.Y) <= 108f
        && (a.Rgba & 0xffffff) == (b.Rgba & 0xffffff)
        && Math.Abs((int)(a.Rgba >> 24) - (int)(b.Rgba >> 24)) <= 64;

    private static bool SameEffect(in QuadFx a, in QuadFx b) => a == b || b.Pass switch
    {
        QuadPass.Rule => a with { A0 = b.A0, A1 = b.A1 } == b
            && MathF.Abs(a.A0 - b.A0) <= 0.5f && MathF.Abs(a.A1 - b.A1) <= 0.5f,
        QuadPass.Haze => a with { A2 = b.A2, B2 = b.B2 } == b
            && MathF.Abs(a.A2 - b.A2) < 0.5f && MathF.Abs(a.B2 - b.B2) < 0.5f,
        _ => false,
    };

    /// <summary>Sample one quad. UVs, vertex tint and authored effect modes stay unchanged.</summary>
    public DrawCmd Sample(int index, float t)
    {
        ref readonly DrawCmd b = ref _to.Commands[index];
        if (!Active || index < First || !_moves[index] || t >= 1f)
        {
            return b;
        }

        ref readonly DrawCmd a = ref _from.Commands[index];
        if (t <= 0f)
        {
            return a;
        }

        QuadFx fx = b.Fx;
        if (a.Fx != fx)
        {
            fx = fx.Pass == QuadPass.Rule
                ? fx with { A0 = Between(a.Fx.A0, fx.A0, t), A1 = Between(a.Fx.A1, fx.A1, t) }
                : fx with { A2 = Between(a.Fx.A2, fx.A2, t), B2 = Between(a.Fx.B2, fx.B2, t) };
        }

        return b with
        {
            V0 = Mix(a.V0, b.V0, t),
            V1 = Mix(a.V1, b.V1, t),
            V2 = Mix(a.V2, b.V2, t),
            V3 = Mix(a.V3, b.V3, t),
            PageOpacity = b.PageOpacity is { } opacity ? (byte)MathF.Round(Between(a.PageOpacity!.Value, opacity, t)) : null,
            Fx = fx,
        };
    }

    // A weighted sum can round even identical endpoints differently at each refresh.
    // Respect stationary edges during fades and constant parameters during wipes.
    private static float Between(float a, float b, float t) => a == b ? b : float.Lerp(a, b, t);

    private static Vertex Mix(in Vertex a, in Vertex b, float t)
    {
        uint alpha = (uint)MathF.Round(float.Lerp(a.Rgba >> 24, b.Rgba >> 24, t));
        return b with
        {
            X = Between(a.X, b.X, t),
            Y = Between(a.Y, b.Y, t),
            Rgba = (b.Rgba & 0xffffff) | (alpha << 24),
        };
    }
}
