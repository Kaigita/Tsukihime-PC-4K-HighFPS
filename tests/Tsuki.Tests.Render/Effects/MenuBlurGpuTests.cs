using Tsuki.Engine.Contracts;
using Tsuki.Render.Compositor;
using Tsuki.Render.Textures;
using Tsuki.Tests.Render.Compositor;
using Tsuki.Tests.Render.Smoke;
using Tsuki.Ui;

namespace Tsuki.Tests.Render.Effects;

/// <summary>The blurred backdrop of the system menu and the backlog (package K16) on the GPU.</summary>
[Collection(SdlCollection.Name)]
public sealed class MenuBlurGpuTests
{
    private const int W = 1920;
    private const int H = 1080;

    [Fact]
    public void AFrozenBlurNeverFeedsTheMovingMenuBackIntoTheScene()
    {
        using var context = GlContext.CreateHidden();
        using var c = new GpuCompositor(context.Device.Gl, W, H);
        using var reference = new GpuCompositor(context.Device.Gl, W, H);
        using var cache = new TextureCache(c.Gl);
        var run = new DisplayListExecutor(c, cache);
        var full = new DisplayListExecutor(reference, cache);
        var plan = new FrameMotion();
        var list = new DisplayList(32);
        for (int frame = 1; frame <= 18; frame++)
        {
            long scene = frame < 16 ? 100 : 200;
            byte red = (byte)scene;
            if (frame is 1 or 16)
            {
                c.Clear(0, red, 12, 97, 40);
            }
            if (frame == 14)
            {
                plan.Reset(); // focus, screenshot or a clock change
            }

            // A translucent scene would otherwise pick up the previous frame's widgets.
            list.Reset(frame);
            list.Add(Quads.Fill(0, 0, W, H, Quads.Rgba(13, 69, 88, 140), 0, 1));
            list.Add(Quads.Fill(0, 0, W / 2, H, Quads.Rgba(74, 55, 25, 128), 0, 1));
            UiMenuBlur.Append(list, Math.Min(1f, frame / (float)UiMenuBlur.FadeFrames));
            int end = list.Count;
            list.Add(Quads.Fill(120, 135, 380, 155, Quads.White((byte)(50 + frame * 10)), 0, 1));
            list.Seal();
            plan.Prepare(list, frame, persistent: true, uiStart: 2);
            reference.Clear(0, red, 12, 97, 40);
            full.Execute(list);
            run.Execute(list, plan, end, scene);
            Assert.True(reference.Read(reference.Frame).AsSpan().SequenceEqual(c.Read(c.Frame)), $"frame {frame}");
            if (plan.Active)
            {
                _ = run.Sample(plan, 0.5f);
            }
        }

        Assert.Equal(16, run.FrozenBackgrounds);
        Assert.Null(context.Device.TakeError());
    }

    [Fact]
    public void AChangingVideoBufferCannotBeFrozenUnderTheMenu()
    {
        using var context = GlContext.CreateHidden();
        using var c = new GpuCompositor(context.Device.Gl, 160, 90);
        using var cache = new TextureCache(c.Gl);
        var run = new DisplayListExecutor(c, cache);
        var plan = new FrameMotion();
        var key = TextureRef.ForMovieFrame(1);
        var list = new DisplayList(16);
        for (int frame = 1; frame <= 3; frame++)
        {
            byte red = (byte)(60 * frame);
            cache.Upload(key, 1, 1, new byte[] { red, 0, 0, 255 });
            list.Reset(frame);
            list.Add(Quads.Textured(key, 0, 0, W, H, 0, 0, 1, 1, Quads.White(), 0, 0));
            UiMenuBlur.Append(list, 1f);
            int end = list.Count;
            list.Add(Quads.Fill(25, 25, 55, 55, Quads.White(), 0, 1));
            list.Seal();
            plan.Prepare(list, frame, persistent: true, uiStart: 1);
            run.Execute(list, plan, end, 72);
            Assert.InRange((int)c.Read(c.Frame)[0], red - 1, red + 1);
        }

        Assert.Equal(0, run.FrozenBackgrounds);
        Assert.Null(context.Device.TakeError());
    }

    [Fact]
    public void TheMenuBlurCoversTheWholeSceneWhateverAlphaTheFrameIsLeftWith()
    {
        // v0.1.12: a rule wipe leaves its mask in the frame's alpha (compositing.md 7.4: RT.alpha := f; 4.2, the alpha is a mask channel, not coverage),
        // and a menu opened during the wipe keeps that frame under it. The blur must not weight itself by that alpha: here the left half of a striped
        // scene has alpha 0 and must come out as evenly blurred as the right half
        using GlContext ctx = GlContext.CreateHidden();
        using var compositor = new GpuCompositor(ctx.Device.Gl, W, H);
        using var cache = new TextureCache(ctx.Device.Gl);
        byte[] scene = new byte[W * H * 4];
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                int i = ((y * W) + x) * 4;
                byte v = (byte)((x / 2) % 2 == 0 ? 0 : 255);         // stripes 2 px wide: a blur of several pixels turns them grey
                (scene[i], scene[i + 1], scene[i + 2], scene[i + 3]) = (v, v, v, (byte)(x < W / 2 ? 0 : 255));
            }
        }

        compositor.Load(compositor.Frame, scene);
        var list = new DisplayList();
        list.Reset(0);
        UiMenuBlur.Append(list, 1f);
        list.Seal();
        new DisplayListExecutor(compositor, cache).Execute(list);
        byte[] frame = compositor.Read(compositor.Frame);

        foreach (int x in new[] { 400, 401, 402, 403, 1400, 1401, 1402, 1403 })
        {
            int r = frame[((540 * W) + x) * 4];
            Assert.True(r is >= 96 and <= 160, $"pixel ({x}, 540) is {r}: the stripes are not blurred there");
        }
    }
}
