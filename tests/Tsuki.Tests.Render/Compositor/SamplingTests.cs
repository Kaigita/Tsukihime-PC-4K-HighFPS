using Tsuki.Engine.Contracts;
using Tsuki.Platform;
using Tsuki.Render.Compositor;
using Tsuki.Render.Textures;
using Tsuki.Tests.Render.Smoke;

namespace Tsuki.Tests.Render.Compositor;

[Collection(SdlCollection.Name)]
public sealed class SamplingTests
{
    [Fact]
    public async Task ReadingMethodsCanBePreparedRepeatedlyOnWorkersWithoutAGraphicsContext()
    {
        await Task.Run(GpuCompositor.PreparePageMethods, TestContext.Current.CancellationToken);
        await Task.Run(GpuCompositor.PreparePageMethods, TestContext.Current.CancellationToken);
    }

    private static DisplayList Make(params DrawCmd[] draws)
    {
        var list = new DisplayList();
        list.Reset(100);
        foreach (DrawCmd draw in draws)
        {
            list.Add(draw);
        }

        list.Seal();
        return list;
    }

    [Theory]
    [InlineData(3840, 2160, 320, 180)]
    [InlineData(1920, 1080, 320, 180)]
    [InlineData(197, 151, 38, 37)]
    public void GpuThumbnailMatchesEveryChannelOfTheSaveCodec(int width, int height, int w, int h)
    {
        using var context = GlContext.CreateHidden();
        using var c = new GpuCompositor(context.Device.Gl, width, height);
        byte[] original = new byte[width * height * 4];
        new Random(51).NextBytes(original);
        c.Load(c.Frame, original);
        c.KeepCleanFrame();
        c.Load(c.Target(2), original);
        byte[] result = c.ReadReduced(c.Picture, w, h);
        Assert.Equal(w * h * 4, result.Length);
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int destination = (y * w + x) * 4;
            for (int channel = 0; channel < 3; channel++)
            {
                int total = 0, count = 0;
                for (int sy = y * height / h; sy < (y + 1) * height / h; sy++)
                for (int sx = x * width / w; sx < (x + 1) * width / w; sx++)
                {
                    total += original[(sy * width + sx) * 4 + channel];
                    count++;
                }

                Assert.Equal((byte)(total / count), result[destination + channel]);
            }

            Assert.Equal(255, result[destination + 3]);
        }

        Assert.True(original.AsSpan().SequenceEqual(c.Read(c.Frame)));
        Assert.True(original.AsSpan().SequenceEqual(c.Read(c.Picture)));
        Assert.True(result.AsSpan().SequenceEqual(c.ReadReduced(c.Target(2), w, h)));
        Assert.Null(context.Device.TakeError());
    }

    [Theory]
    [InlineData(960, 540, 240)]
    [InlineData(480, 270, 180)]
    [InlineData(576, 324, 240)]
    [InlineData(640, 360, 180)]
    public void ShrinkingTheWindowPreservesThinStripesOrientationAndBlackBars(int width, int height, int windowH)
    {
        const int w = 320, h = 180;
        using var context = GlContext.Create(new WindowOptions("area filter", w, windowH, Hidden: true, Resizable: false, SwapInterval: 0));
        using var c = new GpuCompositor(context.Device.Gl, width, height);
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int p = (y * width + x) * 4;
            pixels[p] = x % 3 == 0 ? (byte)255 : (byte)0;
            pixels[p + (y < height / 2 ? 1 : 2)] = 255;
            pixels[p + 3] = 255;
        }

        c.Load(c.Frame, pixels);
        c.Present(w, windowH);
        byte[] frame = c.ReadWindow(w, windowH);
        for (int y = 0; y < windowH; y++)
        for (int x = 0; x < w; x++)
        {
            int p = (y * w + x) * 4;
            int dy = y - (windowH - h) / 2;
            int red = 0;
            if (dy >= 0 && dy < h)
            {
                // Integrate the covered fraction of each red source column.
                double a = x * (double)width / w;
                double b = (x + 1) * (double)width / w;
                double sum = 0;
                for (int sx = (int)a; sx < b; sx++)
                {
                    if (sx % 3 == 0)
                    {
                        sum += Math.Min(b, sx + 1) - Math.Max(a, sx);
                    }
                }

                red = (int)Math.Round(255 * sum / (b - a));
            }

            Assert.InRange(Math.Abs(frame[p] - red), 0, 1);
            Assert.Equal(dy >= 0 && dy < h / 2 ? 255 : 0, frame[p + 1]);
            Assert.Equal(dy >= h / 2 && dy < h ? 255 : 0, frame[p + 2]);
            Assert.Equal(255, frame[p + 3]);
        }

        Assert.True(pixels.AsSpan().SequenceEqual(c.Read(c.Frame)));
        Assert.Null(context.Device.TakeError());
    }

    [Fact]
    public void RotatedMirroredAndFoldedStripsAgreeWithAFullBackdropCopy()
    {
        using var context = GlContext.CreateHidden();
        using var c = new GpuCompositor(context.Device.Gl, 160, 120);
        using var cache = new TextureCache(c.Gl);
        var executor = new DisplayListExecutor(c, cache, 2);
        var rng = new Random(283);
        byte[] backdrop = new byte[160 * 120 * 4], pixels = new byte[32 * 32 * 4];
        rng.NextBytes(backdrop);
        rng.NextBytes(pixels);
        TextureRef key = TextureRef.ForPictureTile(0, 7, 0);
        cache.Upload(key, 32, 32, pixels);
        DrawCmd baseline = Quads.Textured(key, 0, 0, 50, 38, 0, 0, 1, 1, Quads.White(173), 0, 1);
        var tilted = baseline with
        {
            V0 = baseline.V0 with { X = 16.25f, Y = -3.5f },
            V1 = baseline.V1 with { X = 68.6f, Y = 12f },
            V2 = baseline.V2 with { X = 6f, Y = 40.6f },
            V3 = baseline.V3 with { X = 61.5f, Y = 55.25f },
        };
        var mirrored = tilted with { V0 = tilted.V1, V1 = tilted.V0, V2 = tilted.V3, V3 = tilted.V2 };
        var folded = tilted with { V3 = tilted.V3 with { X = 12, Y = 20 } };
        int direct = 0;
        foreach (DrawCmd shape in new[] { tilted, mirrored, tilted with { V2 = tilted.V3, V3 = tilted.V2 }, folded })
        {
            for (short word = 0; word < 68; word++)
            {
                DrawCmd cmd = shape with { EffectWord = word, BlendState = (byte)DrawEffect.Decode(word).BlendState };
                DisplayList draws = Make(cmd, cmd with { BlendState = 1 }, cmd with { Clip = new PixelRect(6, 11, 51, 27) });
                c.Blit = BackdropBlit.Full;
                c.Load(c.Frame, backdrop);
                ExecuteStats full = executor.Execute(draws);
                byte[] reference = c.Read(c.Frame);
                c.Blit = BackdropBlit.Bounds;
                c.Load(c.Frame, backdrop);
                ExecuteStats optimized = executor.Execute(draws);
                Assert.True(reference.AsSpan().SequenceEqual(c.Read(c.Frame)), $"different pixels with word {word}, {shape}");
                if (shape == folded)
                {
                    Assert.Equal(full.Blits, optimized.Blits);
                }

                direct += full.Blits - optimized.Blits;
            }
        }

        if (c.Gl.IsExtensionPresent("GL_ARB_texture_barrier"))
        {
            Assert.True(direct > 0);
        }

        Assert.Null(context.Device.TakeError());
    }

    [Fact]
    public void PictureBoundsAgreeWithClippingIncludingSubpixelsAndPartialAlpha()
    {
        var key = TextureRef.ForPictureTile(1, 3, 0);
        DrawCmd MakeQuad(float x, float y) =>
            Quads.Textured(key, x, y, x + 4, y + 4, 0, 0, 1, 1, Quads.White(), 0);
        bool Skip(DrawCmd cmd) => DisplayListExecutor.SkipTile(cmd, 1920, 1080);
        Assert.True(Skip(MakeQuad(-4, 10)));
        Assert.True(Skip(MakeQuad(5, 1080)));
        Assert.True(Skip(MakeQuad(1920, 0)));
        Assert.False(Skip(MakeQuad(1919.75f, 1079.8f)));
        Assert.False(Skip(MakeQuad(-3.99f, 0)));
        DrawCmd clip = MakeQuad(10, 3) with { Clip = new PixelRect(1, 1, 9, 10) };
        Assert.True(Skip(clip));
        Assert.False(Skip(clip with { V1 = clip.V1 with { X = 9.75f } }));
        var transparent = Quads.Textured(key, 0, 0, 1, 1, 0, 0, 1, 1, Quads.White(0), 0);
        Assert.True(Skip(transparent));
        Assert.False(Skip(transparent with { V2 = transparent.V2 with { Rgba = Quads.White(1) } }));
        Assert.False(Skip(Quads.Capture(1)));
        Assert.False(Skip(MakeQuad(2000, 0) with { Texture = TextureRef.ForMovieFrame(1) }));
    }

    [Fact]
    public void AFreeBufferOfAnotherSizeDoesNotStallAnUrgentRequest()
    {
        var pool = new StagingPool(4096);
        StagingBuffer first = pool.Rent(1024, TestContext.Current.CancellationToken);
        StagingBuffer other = pool.Rent(2048, TestContext.Current.CancellationToken);
        pool.Return(other);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        StagingBuffer larger = pool.Rent(3072, timeout.Token);
        Assert.Equal(4096, pool.OutstandingBytes);
        Assert.Equal(0, pool.Waits);
        pool.Return(larger);
        pool.Return(first);
        Assert.Equal(0, pool.OutstandingBytes);
        Assert.Equal(4096, pool.PeakTotalBytes);
    }

    [Fact]
    public void GlyphInkSharpensWithoutLeakingAndSpecialPicturePagesKeepTheirExactAlpha()
    {
        using var context = GlContext.CreateHidden();
        using var c = new GpuCompositor(context.Device.Gl, 48, 8);
        using var cache = new TextureCache(c.Gl);
        var run = new DisplayListExecutor(c, cache, 2);
        byte[] texture = new byte[8 * 4];
        for (int i = 0; i < 8; i++)
        {
            texture[i * 4] = texture[i * 4 + 1] = texture[i * 4 + 2] = 255;
            texture[i * 4 + 3] = i >= 4 ? (byte)255 : (byte)0;
        }

        byte[] Render(int page, bool native = false)
        {
            var key = TextureRef.ForGlyphPage(Language.Zc, page);
            cache.Upload(key, 8, 1, texture);
            DrawCmd cmd = Quads.Textured(key, 0, 0, 24, 4, 0, 0, 1, 1, Quads.Rgba(221, 128, 77, 255), 0, 0);
            if (native)
            {
                c.BeginFrame();
                cache.TryGetTexture(key, out uint t, out _);
                c.DrawQuad(0, t, new[] { cmd.V0, cmd.V1 with { X = 48 }, cmd.V2 with { Y = 8 }, cmd.V3 with { X = 48, Y = 8 } }, 0, 0, atlasCell: true);
            }
            else
            {
                Assert.Equal(0, run.Execute(Make(cmd)).MissingTextures);
            }

            return c.Read(c.Frame);
        }

        byte[] original = Render(61, native: true);
        foreach (int p in new[] { 0, 61, 62, 63, 64 })
        {
            Assert.True(original.AsSpan().SequenceEqual(Render(p)));
        }

        byte[] improved = Render(26);
        int intermediate = 0;
        for (int x = 0; x < 48; x++)
        {
            int offset = 4 * x;
            Assert.Equal(original[offset], improved[offset]);
            Assert.Equal(original[offset + 1], improved[offset + 1]);
            Assert.Equal(original[offset + 2], improved[offset + 2]);
            if (improved[offset + 3] is > 0 and < 255) intermediate++;
            if (x != 0) Assert.True(improved[offset + 3] >= improved[offset - 1]);
        }

        Assert.InRange(intermediate, 2, 6);
        Assert.True(improved[23 * 4 + 3] < original[23 * 4 + 3]);
        Assert.True(improved[24 * 4 + 3] > original[24 * 4 + 3]);
        Assert.Null(context.Device.TakeError());
    }

    [Fact]
    public void ATransparentRedBorderCannotTintAnEnlargedBlueSprite()
    {
        using var context = GlContext.CreateHidden();
        using var c = new GpuCompositor(context.Device.Gl, 48, 12);
        using var cache = new TextureCache(c.Gl);
        var run = new DisplayListExecutor(c, cache, 2);
        var key = TextureRef.ForUiTile(UiSet.SelectParts, Language.Zc, 3, 0);
        cache.Upload(key, 4, 1, new byte[] { 255, 0, 0, 0, 255, 0, 0, 0, 0, 0, 255, 255, 0, 0, 255, 255 });
        DrawCmd cmd = Quads.Textured(key, 0, 0, 24, 6, 0, 0, 1, 1, Quads.White(), 0, 1);
        run.Execute(Make(new DrawCmd { Kind = DrawKind.Clear }, cmd));
        byte[] result = c.Read(c.Frame);
        for (int x = 0; x < 48; x++)
        {
            Assert.Equal(0, result[4 * x]);
            Assert.Equal(0, result[4 * x + 1]);
        }

        Assert.InRange((int)result[23 * 4 + 2], 1, 254);
        Assert.Equal(255, result[47 * 4 + 2]);
        Assert.Null(context.Device.TakeError());
    }

    [Theory]
    [InlineData(16, 0.25f)] // same scale, subpixel placement
    [InlineData(24, 0f)]    // 1.5 texels per pixel
    [InlineData(48, 0f)]    // wider reduction kernel
    public void TransparentTexelsDoNotColourFractionalOrReducedSprites(int width, float offset)
    {
        using var context = GlContext.CreateHidden();
        using var c = new GpuCompositor(context.Device.Gl, 16, 16);
        using var cache = new TextureCache(c.Gl);
        var run = new DisplayListExecutor(c, cache, 2);
        var key = TextureRef.ForUiTile(UiSet.SelectParts, Language.Zc, 3, 0);
        byte[] tex = new byte[width * 16 * 4];
        for (int i = 0; i < width * 16; i++)
        {
            bool visible = (i & 1) == 0;
            tex[4 * i] = visible ? (byte)0 : (byte)255;
            tex[4 * i + 2] = tex[4 * i + 3] = visible ? (byte)255 : (byte)0;
        }

        cache.Upload(key, width, 16, tex);
        DrawCmd q = Quads.Textured(key, offset / 2, 0, 8 + offset / 2, 8, 0, 0, 1, 1, Quads.White(), 0, 1);
        run.Execute(Make(new DrawCmd { Kind = DrawKind.Clear }, q));
        byte[] result = c.Read(c.Frame);
        for (int x = 1; x < 15; x++)
        {
            Assert.Equal(0, result[x * 4]);
            Assert.InRange((int)result[x * 4 + 2], 40, 215);
        }

        // A replace pass still carries hidden RGB, even at zero opacity.
        run.Execute(Make(q with { BlendState = 0 }));
        Assert.InRange((int)c.Read(c.Frame)[8 * 4], 40, 215);
        Assert.Null(context.Device.TakeError());
    }

    [Fact]
    public void ReducedCheckerboardAveragesWithoutChangingNearestOrMaskSampling()
    {
        using var context = GlContext.CreateHidden();
        using var c = new GpuCompositor(context.Device.Gl, 16, 16);
        using var cache = new TextureCache(c.Gl);
        var run = new DisplayListExecutor(c, cache, 2);
        var key = TextureRef.ForThumbnail(1, 1);
        byte[] tex = new byte[64 * 64 * 4];
        for (int i = 0; i < 64 * 64; i++)
        {
            tex[4 * i] = (byte)(((i + i / 64) & 1) * 255);
            tex[4 * i + 3] = 255;
        }
        cache.Upload(key, 64, 64, tex);
        DrawCmd q = Quads.Textured(key, 0, 0, 8, 8, 0, 0, 1, 1, Quads.White(), 0, 0);
        run.Execute(Make(q));
        byte[] result = c.Read(c.Frame);
        for (int i = 0; i < 16 * 16; i++)
        {
            Assert.InRange((int)result[4 * i], 126, 129);
        }
        run.Execute(Make(q with { Fx = new QuadFx(Nearest: true) }));
        Assert.True(c.Read(c.Frame)[0] is 0 or 255);
        Assert.Null(context.Device.TakeError());
    }
}
