using Tsuki.Engine.Contracts;
using Tsuki.Platform.Input;
using Tsuki.Render.Compositor;
using Tsuki.Render.Textures;
using Tsuki.Tests.Render.Smoke;
using Tsuki.Ui;

namespace Tsuki.Tests.Render.Compositor;

[Collection(SdlCollection.Name)]
public sealed class HighResolutionTests
{
    private static ExecuteStats Run(DisplayListExecutor executor, params DrawCmd[] cmds)
    {
        var list = new DisplayList();
        list.Reset(0);
        foreach (DrawCmd cmd in cmds)
        {
            list.Add(cmd);
        }
        list.Seal();
        var stats = executor.Execute(list);
        Assert.Equal(0, stats.MissingTextures);
        return stats;
    }

    private static DrawCmd Blit(TextureRef texture, int w, int h) =>
        Quads.Textured(texture, 0, 0, w, h, 0, 0, 1, 1, Quads.White(), DrawEffect.Normal, 0);

    [Fact]
    public void UnsupportedTargetFailsBeforeAllocatingAndTheSameContextCanUse1080p()
    {
        using var context = GlContext.CreateHidden();
        var gl = context.Device.Gl;
        Assert.Throws<RenderTargetAllocationException>(() => new GpuCompositor(gl, int.MaxValue, 2160));
        using var normal = new GpuCompositor(gl);
        Assert.Equal(1920, normal.Width);
        Assert.Equal(1080, normal.Height);
        Assert.Equal(Silk.NET.OpenGL.GLEnum.NoError, gl.GetError());
    }

    [Fact]
    public void NativePixelsAtTheBottomRightSurviveCaptureAndOverlayRestore()
    {
        using var context = GlContext.CreateHidden();
        using var c = new GpuCompositor(context.Device.Gl, 3840, 2160);
        using var cache = new TextureCache(c.Gl);
        var executor = new DisplayListExecutor(c, cache, 2);
        var stripe = TextureRef.ForPictureTile(1, 2, 3);
        cache.Upload(stripe, 2, 1, new byte[] { 255, 0, 0, 255, 0, 255, 0, 255 });
        Run(executor,
            new DrawCmd { Kind = DrawKind.Clear },
            Quads.Textured(stripe, 1919, 1079, 1920, 1080, 0, 0, 1, 1, Quads.White(), 0, 0),
            Quads.OverlaysBegin(), Quads.Fill(0, 0, 1920, 1080, Quads.White(), 0, 0));
        Run(executor, Quads.Capture(3), new DrawCmd { Kind = DrawKind.Clear }, Blit(TextureRef.ForCapture(3), 1920, 1080));
        var frame = c.Read(c.Frame);
        Assert.Equal(3840 * 2160 * 4, frame.Length);
        Assert.InRange(frame[^8], (byte)254, (byte)255);
        Assert.InRange(frame[^7], (byte)0, (byte)1);
        Assert.InRange(frame[^4], (byte)0, (byte)1);
        Assert.InRange(frame[^3], (byte)254, (byte)255);
        Assert.Equal(0, frame[^12]);
        Assert.Equal(0, frame[0]);
        Assert.Null(context.Device.TakeError());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ClipMaskAndBackdropAgreeInPixels(int scale)
    {
        using var context = GlContext.CreateHidden();
        int w = 80 * scale;
        using var c = new GpuCompositor(context.Device.Gl, w, 60 * scale);
        using var cache = new TextureCache(c.Gl);
        var executor = new DisplayListExecutor(c, cache, scale);
        var key = TextureRef.ForMovieFrame(0);
        cache.Upload(key, 1, 1, new byte[] { 64, 64, 64, 255 });
        var clip = new PixelRect(60, 35, 17, 20);
        var stats = Run(executor,
            Quads.Fill(0, 0, 80, 60, Quads.Rgba(32, 32, 32, 255), 0, 0),
            Quads.Fill(65, 30, 80, 51, Quads.White(), 0, 0, target: 2),
            Blit(key, 80, 60) with { Clip = clip, Fx = QuadFx.Masked(2), BlendState = 1 });
        byte[] frame = c.Read(c.Frame);
        Assert.Equal(3, stats.Draws);
        for (int y = 0; y < 60 * scale; y++)
        {
            for (int x = 0; x < w; x++)
            {
                bool lit = x >= 65 * scale && x < 77 * scale && y >= 35 * scale && y < 51 * scale;
                Assert.InRange((int)frame[(y * w + x) * 4], lit ? 63 : 31, lit ? 65 : 33);
            }
        }
        stats = Run(executor, Blit(key, 80, 60) with { EffectWord = 1, Clip = clip });
        Assert.Equal((long)clip.Width * clip.Height * scale * scale, stats.BlitPixels);
        Assert.Null(context.Device.TakeError());
    }

    [Fact]
    public void GlyphAndMirroredSpriteDoNotSampleNeighboursOrAffectFollowingDraws()
    {
        using var context = GlContext.CreateHidden();
        using var c = new GpuCompositor(context.Device.Gl, 8, 4);
        using var cache = new TextureCache(c.Gl);
        var executor = new DisplayListExecutor(c, cache, 2);
        var glyph = TextureRef.ForGlyphPage(Language.Ja, 0);
        var ui = TextureRef.ForUiTile(UiSet.SelectParts, Language.Ja, 1, 0);
        var video = TextureRef.ForMovieFrame(0);
        byte[] strip = [255, 0, 0, 255, 0, 255, 0, 255, 255, 0, 0, 255, 255, 0, 0, 255];
        foreach (var key in new[] { glyph, ui, video }) cache.Upload(key, 4, 1, strip);
        Run(executor,
            Quads.Textured(glyph, 0, 0, 2, 2, 0.25f, 0, 0.5f, 1, Quads.White(), 0, 0),
            Quads.Textured(ui, 2, 0, 3, 2, 0.5f, 0, 0.25f, 1, Quads.White(), 0, 0),
            Quads.Textured(video, 3, 0, 4, 2, 0.75f, 0, 1, 1, Quads.White(), 0, 0));
        var frame = c.Read(c.Frame);
        for (int x = 0; x < 8; x++)
        {
            Assert.Equal(x < 6 ? 0 : 255, frame[4 * x]);
            Assert.Equal(x < 6 ? 255 : 0, frame[4 * x + 1]);
        }
    }

    [Fact]
    public void RuleWipesKeepTheSameThresholdAcrossDoubleDensityCaptures()
    {
        using var context = GlContext.CreateHidden();
        using var c = new GpuCompositor(context.Device.Gl, 128, 72);
        using var cache = new TextureCache(c.Gl);
        var executor = new DisplayListExecutor(c, cache, 2);
        var rule = TextureRef.ForPictureTile(1, 1, 1);
        cache.Upload(rule, 2, 1, new byte[] { 0, 0, 0, 255, 255, 0, 0, 255 });
        foreach (int invert in new[] { 0, 1 })
        {
            Run(executor,
                Blit(rule, 64, 36) with { Fx = QuadFx.ForRule(0.25f, 0.75f, invert) },
                Quads.Capture(15), Blit(TextureRef.ForCapture(15), 64, 36));
            byte[] pixels = c.Read(c.Frame);
            Assert.Equal(invert * 255, pixels[0]);
            Assert.Equal((1 - invert) * 255, pixels[^4]);
            int left = pixels[63 * 4], right = pixels[64 * 4];
            Assert.True(invert == 0 ? left < right : left > right);
            Assert.InRange(left + right, 252, 258);
        }
        Assert.Null(context.Device.TakeError());
    }

    [Fact]
    public void AllEffectWordsAndBlendStatesMatchTheSingleDensityCopyPath()
    {
        using var context = GlContext.CreateHidden();
        var src = TextureRef.ForPictureTile(1, 2, 3);
        const int size = 16;
        byte[] texels = new byte[size * size * 4];
        new Random(407).NextBytes(texels);
        var draws = Enumerable.Range(0, 68)
            .Select(word => Quads.Textured(src, 0, 0, size, size, 0, 0, 1, 1, Quads.White(183), word))
            .Concat(Enumerable.Range(0, BlendStates.Count).Append(BlendStates.MaskMultiply)
                .Select(state => Quads.Textured(src, 0, 0, size, size, 0, 0, 1, 1, Quads.White(219), 0, state)))
            .ToArray();
        byte[][] Frames(int scale)
        {
            using var c = new GpuCompositor(context.Device.Gl, size * scale, size * scale)
            {
                Filter = SamplingFilter.Nearest,
                Blit = scale == 1 ? BackdropBlit.Full : BackdropBlit.Bounds,
            };
            using var cache = new TextureCache(c.Gl);
            cache.Upload(src, size, size, texels);
            var executor = new DisplayListExecutor(c, cache, scale);
            var frames = new List<byte[]>();
            foreach (DrawCmd draw in draws)
            {
                Run(executor, Quads.Fill(0, 0, size, size, Quads.Rgba(153, 64, 218, 149), 0, 0),
                    draw, draw with { Clip = new PixelRect(3, 5, 11, 6) });
                frames.Add(c.Read(c.Frame));
            }
            Assert.Null(context.Device.TakeError());
            return [.. frames];
        }
        byte[][] reference = Frames(1);
        byte[][] scaled = Frames(2);
        for (int i = 0; i < draws.Length; i++)
        {
            for (int y = 0; y < 2 * size; y++)
            {
                for (int x = 0; x < 2 * size; x++)
                {
                    int a = (y / 2 * size + x / 2) * 4, b = (y * 2 * size + x) * 4;
                    if (!reference[i].AsSpan(a, 4).SequenceEqual(scaled[i].AsSpan(b, 4)))
                    {
                        Assert.Fail($"effect {draws[i].EffectWord}, state {draws[i].BlendState} at {x},{y}");
                    }
                }
            }
        }
    }

    [Fact]
    public void OneHalfCanvasPixelIsExactlyOnePhysicalPixel()
    {
        using var context = GlContext.CreateHidden();
        using var c = new GpuCompositor(context.Device.Gl, 128, 72);
        using var cache = new TextureCache(c.Gl);
        var executor = new DisplayListExecutor(c, cache, 2);
        Run(executor, new DrawCmd { Kind = DrawKind.Clear },
            Quads.Fill(32.5f, 15.5f, 33, 16, Quads.White(), 0, 0));
        byte[] pixels = c.Read(c.Frame);
        Assert.Equal(255, pixels[(31 * 128 + 65) * 4]);
        Assert.Equal(4, pixels.Count(p => p != 0));
    }

    [Fact]
    public void BlurSamplesBothPixelParitiesAtDoubleDensity()
    {
        using var context = GlContext.CreateHidden();
        using var c = new GpuCompositor(context.Device.Gl, 3840, 2160);
        using var cache = new TextureCache(c.Gl);
        var executor = new DisplayListExecutor(c, cache, 2);
        var pixels = new byte[3840 * 2160 * 4];
        for (int i = 0; i < pixels.Length; i += 8) pixels[i] = 255;
        c.Load(c.Frame, pixels);
        var list = new DisplayList();
        list.Reset(0);
        UiMenuBlur.Append(list, 1);
        list.Seal();
        executor.Execute(list);
        byte[] frame = c.Read(c.Frame);
        foreach (int x in new[] { 50, 51, 3600, 3601 })
            Assert.InRange((int)frame[(1900 * 3840 + x) * 4], 124, 131);
        Assert.Null(context.Device.TakeError());
    }

    [Theory]
    [InlineData(3840, 2160)]
    [InlineData(3840, 1600)]
    [InlineData(1600, 1200)]
    public void LetterboxAndPointerPreserveLogicalCoordinates(int width, int height)
    {
        var area = Viewport.Fit(width, height);
        float x = area.X + area.Width / 2f, y = area.Y + area.Height / 2f;
        Assert.Equal((960f, 540f), area.ToCanvas(x, y));
        Assert.Equal((true, (short)320, (short)224), area.ToPointer(x, y));
        Assert.False(area.Contains(area.X - 1, y));
        Assert.False(area.Contains(x, area.Y + area.Height));
    }
}
