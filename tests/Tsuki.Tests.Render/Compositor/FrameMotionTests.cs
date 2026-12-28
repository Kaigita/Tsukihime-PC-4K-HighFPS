using Tsuki.Engine.Contracts;
using Tsuki.Platform.Timing;
using Tsuki.Render.Compositor;
using Tsuki.Render.Textures;
using Tsuki.Tests.Render.Smoke;

namespace Tsuki.Tests.Render.Compositor;

[Collection(SdlCollection.Name)]
public sealed class FrameMotionTests
{
    private static DisplayList Make(params DrawCmd[] draws)
    {
        var list = new DisplayList();
        list.Reset(1);
        foreach (DrawCmd draw in draws)
        {
            list.Add(draw);
        }

        list.Seal();
        return list;
    }

    private static DrawCmd Sprite(float x, byte alpha = 255) => Quads.Textured(
        TextureRef.ForPictureTile(1, 4, 5), x, 0, x + 8, 8, 0, 0, 1, 1, Quads.White(alpha), 0, 1);

    [Theory]
    [InlineData(61)]
    [InlineData(72)]
    [InlineData(90)]
    [InlineData(120)]
    [InlineData(144)]
    [InlineData(160)]
    [InlineData(165)]
    [InlineData(237)]
    [InlineData(240)]
    public void PresentationNeverAdvancesTheGameOrRunsAway(int hz)
    {
        const long frequency = 10_000_000;
        var logic = new FixedStepClock(frequency, 0);
        var display = new RefreshClock(frequency);
        Assert.True(display.Update(hz, 0));
        long now = 0;
        for (int i = 0; i < hz * 10; i++)
        {
            while (logic.TryNextTick(now, out _))
            {
            }

            Assert.InRange(display.Fraction(now, logic.NextDueTimestamp), 0f, 1f);
            now = display.Next(now);
        }

        Assert.Equal(600, logic.Frame);
        Assert.Equal(frequency * 10, now);
        Assert.Equal(0, logic.SkippedSteps);
        long late = now + frequency * 3;
        Assert.InRange(display.Next(late), late + 1, late + frequency / hz + 1);
        Assert.True(display.Update(59.94f, late));
        Assert.False(display.High);
        Assert.False(display.Update(float.NaN, late));
        Assert.True(display.Update(119.88f, late));
        Assert.Equal(119.88, display.Rate, 2);
        Assert.Equal(0f, display.Fraction(0, frequency));
        Assert.Equal(1f, display.Fraction(frequency, 0));
    }

    [Fact]
    public void VariableBackdropCountsCannotTurnKeysDigitsAndLabelsIntoAnimations()
    {
        var plan = new FrameMotion();
        TextureRef glint = TextureRef.ForUiTile(UiSet.MenuParts, Language.Zc, 8, 0);
        DrawCmd Spark(float x) => Sprite(x) with { Texture = glint };
        static DrawCmd Line(int y) => Quads.Fill(40, y, 150, y + 1, Quads.White(230), 0, 1);
        var digit = TextureRef.ForUiTile(UiSet.MenuParts, Language.Zc, 18, 2);
        var ink = TextureRef.ForGlyphPage(Language.En, 1);
        DrawCmd[] controls = [Line(81), Line(115), Line(82), Line(114),
            Sprite(84) with { Texture = digit }, Sprite(108) with { Texture = digit },
            Sprite(50) with { Texture = ink }, Sprite(69) with { Texture = ink }];
        plan.Prepare(Make([Sprite(1), Spark(33), Spark(52), .. controls]), 1, uiStart: 1, backdropParticle: glint);
        // Drop a spark in front but add a guide at the end. Length alone cannot detect this case.
        plan.Prepare(Make([Sprite(3), Spark(34), .. controls, Line(144)]), 2, uiStart: 1, backdropParticle: glint);
        Assert.True(plan.Active);
        Assert.Equal(Sprite(2), plan.Sample(0, 0.5f));
        Assert.Equal(Spark(33.5f), plan.Sample(1, 0.5f));
        foreach (float fraction in new[] { 0f, 0.15f, 0.33f, 0.5f, 0.85f, 1f })
        {
            for (int i = 0; i < controls.Length; i++)
            {
                Assert.Equal(controls[i], plan.Sample(i + 2, fraction));
            }
        }

        plan.Prepare(Make([Sprite(4), Spark(35), Spark(106), .. controls]), 3, uiStart: 1, backdropParticle: glint);
        for (int i = 0; i < controls.Length; i++)
        {
            Assert.Equal(controls[i], plan.Sample(i + 3, 0.5f));
        }
    }

    [Fact]
    public void AMenuCanFadeInPlaceButNeverPairWithAStageDraw()
    {
        var plan = new FrameMotion();
        plan.Prepare(Make(Sprite(10, 180)), 1, uiStart: 0);
        plan.Prepare(Make(Sprite(10, 220)), 2, uiStart: 0);
        Assert.Equal(Sprite(10, 200), plan.Sample(0, 0.5f));
        plan.Prepare(Make(Sprite(10, 230)), 3, uiStart: 1);
        Assert.False(plan.Active);
        plan.Prepare(Make(Sprite(10, 240)), 4, uiStart: 0);
        Assert.False(plan.Active);
        plan.Prepare(Make(Sprite(16, 250)), 5, uiStart: 0);
        Assert.False(plan.Active);
    }

    [Fact]
    public void FractionalRefreshSamplesKeepStationaryEdgesBitExact()
    {
        // Fade a button at an off-grid position. In-between frames may change its opacity,
        // but even a fractional subpixel nudge can change edge coverage and texture samples.
        var plan = new FrameMotion();
        DrawCmd next = Sprite(1375.125f, 224);
        plan.Prepare(Make(Sprite(1375.125f, 176)), 1, uiStart: 0);
        plan.Prepare(Make(next), 2, uiStart: 0);
        Assert.True(plan.Active);
        for (int n = 1; n < 165; n++)
        {
            DrawCmd sample = plan.Sample(0, n / 165f);
            Assert.Equal(next.V0.X, sample.V0.X);
            Assert.Equal(next.V3.X, sample.V3.X);
            Assert.InRange(sample.V0.Rgba >> 24, 176u, 224u);
        }
    }

    [Fact]
    public void MotionRespectsInkTintUvChangesCutsSeekClipAndMovieTime()
    {
        var plan = new FrameMotion();
        DrawCmd a = Sprite(2, 185);
        DrawCmd b = Sprite(6, 225);
        plan.Prepare(Make(a), 1);
        plan.Prepare(Make(b), 2);
        Assert.True(plan.Active);
        Assert.Equal(a, plan.Sample(0, 0));
        Assert.Equal(b, plan.Sample(0, 1));
        Assert.Equal(Sprite(4, 205), plan.Sample(0, 0.5f));
        plan.Prepare(Make(a), 4);
        Assert.False(plan.Active);

        foreach (var cut in new[]
        {
            b with { Texture = TextureRef.ForGlyphPage(Language.Zc, 5) },
            b with { V1 = b.V1 with { U = 0.5f } },
            b with { V0 = b.V0 with { Rgba = Quads.Rgba(62, 33, 55, 185) } },
            b with { Clip = new PixelRect(0, 0, 10, 10) },
            b with { BlendState = 0 },
            b with { EffectWord = 58 },
            b with { Fx = new QuadFx(Nearest: true) },
            b with { V0 = b.V0 with { X = float.NaN } },
            Sprite(900), Sprite(10, 0),
        })
        {
            plan.Prepare(Make(a), 10);
            plan.Prepare(Make(cut), 11);
            Assert.False(plan.Active);
        }

        foreach (TextureRef texture in new[] { TextureRef.ForMovieFrame(0), TextureRef.ForMovieFrame(2) })
        {
            plan.Prepare(Make(a with { Texture = texture }), 20);
            plan.Prepare(Make(b with { Texture = texture }), 21);
            Assert.False(plan.Active);
        }

        plan.Prepare(Make(a), 30);
        plan.Prepare(Make(b, Quads.Capture(2)), 31);
        Assert.False(plan.Active);
        plan.Prepare(Make(a, Quads.Fill(0, 0, 12, 12, Quads.White(), 0, target: 3)), 32);
        Assert.False(plan.Active);
        plan.Reset();
        Assert.False(plan.Active);
    }

    [Fact]
    public void WipesAndHazeKeepTheirAuthoredInputs()
    {
        var motion = new FrameMotion();
        DrawCmd a = Sprite(4) with { EffectWord = 58, Fx = QuadFx.ForRule(0.1f, 0.7f, 1f) };
        DrawCmd b = a with { Fx = QuadFx.ForRule(0.3f, 0.9f, 1f) };
        QuadFx fx = new(QuadPass.Haze, A0: 0.03f, A2: 0.1f, B2: 0.4f);
        motion.Prepare(Make(a, Sprite(8) with { Fx = fx }), 5);
        motion.Prepare(Make(b, Sprite(8) with { Fx = fx with { A2 = 0.3f, B2 = 0.6f } }), 6);
        Assert.True(motion.Active);
        Assert.Equal(0.20f, motion.Sample(0, 0.5f).Fx.A0, 5);
        Assert.Equal(0.80f, motion.Sample(0, 0.5f).Fx.A1, 5);
        Assert.Equal(1f, motion.Sample(0, 0.5f).Fx.A2);
        Assert.Equal(0.2f, motion.Sample(1, 0.5f).Fx.A2, 5);
        Assert.Equal(0.5f, motion.Sample(1, 0.5f).Fx.B2, 5);
    }

    [Theory]
    [InlineData(1, BackdropBlit.Bounds)]
    [InlineData(2, BackdropBlit.Bounds)]
    [InlineData(2, BackdropBlit.Full)]
    public void ButtonStripsRespectOverlapsClippingAndTheMotionSnapshot(int scale, BackdropBlit blit)
    {
        using var context = GlContext.CreateHidden();
        using var gpu = new GpuCompositor(context.Device.Gl, 128 * scale, 100 * scale) { Blit = blit };
        using var cache = new TextureCache(gpu.Gl);
        var run = new DisplayListExecutor(gpu, cache, scale);
        var clip = new PixelRect(12, 7, 72, 88);
        DrawCmd[] Rows(byte alpha)
        {
            var rows = new List<DrawCmd>();
            for (int y = 0; y < 98; y++)
            {
                byte a = y < 5 ? (byte)110 : alpha;
                rows.Add(Quads.Fill(y % 17, y, 90, y + 1, Quads.Rgba(31, 149, (byte)y, a), 0, 1) with { Clip = clip });
            }

            rows.Add(Quads.Fill(20, 18, 58, 94, Quads.White(117), 0, 1) with { Clip = clip });
            rows.Add(Quads.Fill(58, 18, 79, 94, Quads.White(120), 0, 1) with { Clip = clip });
            rows.Add(Quads.Fill(10, 2, 82, 18, Quads.White(94), 0, 1));
            rows.Add(Quads.Fill(0, 8, 3, 13, Quads.White(0), 0, 1));
            rows.Add(Quads.Fill(42.25f, 27, 67, 37, Quads.White(33), 0, 1));
            return [.. rows];
        }

        byte[] Single(byte a)
        {
            gpu.Clear(0, 11, 23, 71, 180);
            foreach (DrawCmd c in Rows(a))
            {
                run.Execute(Make(c));
            }

            return gpu.Read(gpu.Frame);
        }

        byte[] full = Single(160), half = Single(140);
        var plan = new FrameMotion();
        plan.Prepare(Make(Rows(120)), 1, uiStart: 0);
        DisplayList now = Make(Rows(160));
        plan.Prepare(now, 2, uiStart: 0);
        Assert.Equal(5, plan.First);
        gpu.Clear(0, 11, 23, 71, 180);
        ExecuteStats stats = run.Execute(now, plan);
        Assert.InRange(stats.Draws, 1, 9);
        Assert.Equal(full, gpu.Read(gpu.Frame));
        Assert.Equal(half, gpu.Read(run.Sample(plan, 0.5f)));
        Assert.Equal(full, gpu.Read(gpu.Frame));
    }

    [Theory]
    [InlineData(1, BackdropBlit.Bounds)]
    [InlineData(2, BackdropBlit.Bounds)]
    [InlineData(2, BackdropBlit.Full)]
    public void PageFadeMixesFinishedTextOnceAndLeavesTheIconAndOtherSurfacesAlone(int scale, BackdropBlit blit)
    {
        using var context = GlContext.CreateHidden();
        using var gpu = new GpuCompositor(context.Device.Gl, 32 * scale, 16 * scale) { Blit = blit };
        using var cache = new TextureCache(gpu.Gl);
        var run = new DisplayListExecutor(gpu, cache, scale);
        var font = TextureRef.ForGlyphPage(Language.Zc, 1);
        cache.Upload(font, 1, 1, new byte[] { 255, 255, 255, 255 });
        DrawCmd Ink(float x0, float y0, float x1, float y1, uint rgb, byte? opacity) =>
            Quads.Textured(font, x0, y0, x1, y1, 0, 0, 1, 1, rgb, 0, 1) with { PageOpacity = opacity };
        DisplayList Page(byte opacity, byte reveal = 255) => Make(
            Quads.Fill(0, 0, 32, 16, Quads.Rgba(249, 251, 223, 255), 0, 1),
            Ink(-1.5f, 2, 12, 15, Quads.Rgba(0, 0, 0, 168), opacity),
            Ink(0, 1, 11, 14, Quads.Rgba(0, 0, 0, 255), opacity),
            Ink(2, 3, 9, 12, Quads.White(255), opacity),
            Ink(8, 6, 16, 12, Quads.Rgba(0, 0, 0, 255), opacity),
            Ink(9, 7, 15, 11, Quads.Rgba(211, 107, 82, reveal), opacity),
            Ink(13, 1, 17.5f, 3, Quads.White(100), opacity),
            Ink(20, 1, 22, 8, Quads.Rgba(9, 30, 80, 255), null),
            Quads.OverlaysBegin(),
            Quads.Fill(10, 10, 24, 13, Quads.Rgba(178, 32, 11, 255), 0, 1));

        byte[] Draw(byte opacity, byte reveal = 255)
        {
            Assert.Equal(0, run.Execute(Page(opacity, reveal)).MissingTextures);
            return gpu.Read(gpu.Picture);
        }

        byte[] none = Draw(0), all = Draw(255);
        Assert.NotEqual(none, all);
        foreach (byte opacity in new byte[] { 1, 47, 83, 127, 128, 169, 218, 254 })
        {
            byte[] faded = Draw(opacity);
            int max = 0;
            for (int i = 0; i < faded.Length; i++)
            {
                int expected = (none[i] * (255 - opacity) + all[i] * opacity + 127) / 255;
                max = Math.Max(max, Math.Abs(expected - faded[i]));
            }

            Assert.Equal(0, max);
        }

        // A fractional sample must reproduce a separately rendered frame, including the unmodified
        // overlay and the fill over the black underprint. It must not pollute the capture for the next tick.
        byte[] expectedClean = Draw(129);
        byte[] expectedPicture = gpu.Read(gpu.Frame);
        var motion = new FrameMotion();
        motion.Prepare(Page(105), 0);
        DisplayList current = Page(153);
        motion.Prepare(current, 1);
        Assert.Equal(1, motion.First);
        run.Execute(current, motion);
        byte[] actual = gpu.Read(gpu.Frame), clean = gpu.Read(gpu.Picture);
        Assert.Equal(expectedPicture, gpu.Read(run.Sample(motion, 0.5f)));
        Assert.Equal(actual, gpu.Read(gpu.Frame));
        Assert.Equal(clean, gpu.Read(gpu.Picture));
        Assert.NotEqual(expectedClean, clean);
        run.Execute(Make(Quads.Capture(3)));
        Assert.Equal(clean, gpu.Read(gpu.CaptureSurface(3)));

        // When only a late glyph changes, the sample must still restore the prefix before the first
        // glyph. Otherwise the top of the page darkens every time a partial fade is drawn.
        Draw(100, 136);
        expectedPicture = gpu.Read(gpu.Frame);
        motion.Reset();
        motion.Prepare(Page(100, 112), 0);
        current = Page(100, 160);
        motion.Prepare(current, 1);
        Assert.Equal(1, motion.First);
        run.Execute(current, motion);
        Assert.Equal(expectedPicture, gpu.Read(run.Sample(motion, 0.5f)));
    }

    [Fact]
    public void PersistentDamageWaitsForConvergenceAndInvalidatesOnFullChangesAndCaptures()
    {
        using var context = GlContext.CreateHidden();
        using var c = new GpuCompositor(context.Device.Gl, 160, 96);
        using var cache = new TextureCache(c.Gl);
        var run = new DisplayListExecutor(c, cache, 2);
        cache.Upload(Sprite(0).Texture, 1, 1, new byte[] { 210, 9, 33, 215 });

        DisplayList Scene(int t)
        {
            // A repeatedly composited, translucent background must keep changing.
            byte a = t < 40 ? (byte)8 : (byte)254;
            uint bg = Quads.Rgba(60, 122, t < 77 ? (byte)198 : (byte)62, a);
            DrawCmd fill = Quads.Fill(0, 0, 80, 48, bg, 0, 1);
            DrawCmd sprite = Sprite(t is 68 or 69 ? 42 : 3 + t % 7, 170);
            return t switch
            {
                88 => Make(fill, sprite, Quads.Capture(2)),
                53 or 91 => Make(fill),
                _ => Make(fill, sprite),
            };
        }

        const int count = 104;
        byte[][] reference = new byte[count][];
        c.Clear(0, 0, 0, 0, 255);
        for (int t = 0; t < count; t++)
        {
            run.Execute(Scene(t));
            reference[t] = c.Read(c.Frame);
        }

        var plan = new FrameMotion();
        c.Clear(0, 0, 0, 0, 255);
        for (int t = 0; t < count; t++)
        {
            DisplayList list = Scene(t);
            plan.Prepare(list, t, interpolate: true, persistent: true);
            long previous = run.PartialFrames;
            run.Execute(list, plan);
            Assert.True(reference[t].AsSpan().SequenceEqual(c.Read(c.Frame)), $"partial redraw differs at {t}");
            if (run.SamePixels)
            {
                Assert.True(t > 0 && reference[t].AsSpan().SequenceEqual(reference[t - 1]), $"unsafe presentation skip at {t}");
            }

            if (t == 88)
            {
                Assert.True(reference[t].AsSpan().SequenceEqual(c.Read(c.CaptureSurface(2))));
            }

            if (t < 41 || t is 77 or 88 or 89)
            {
                Assert.Equal(previous, run.PartialFrames);
            }
        }

        Assert.True(run.PartialFrames > 10);
        Assert.Null(context.Device.TakeError());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void CroppedMotionMatchesFullReplayWhenThePageChangesOrTheCursorMoves(int scale)
    {
        using var context = GlContext.CreateHidden();
        int w = 128 * scale, h = 72 * scale;
        using var c = new GpuCompositor(context.Device.Gl, w, h);
        using var reference = new GpuCompositor(context.Device.Gl, w, h);
        using var cache = new TextureCache(c.Gl);
        var run = new DisplayListExecutor(c, cache, scale);
        var full = new DisplayListExecutor(reference, cache, scale);
        cache.Upload(Sprite(0).Texture, 1, 1, new byte[] { 210, 9, 33, 215 });
        var plan = new FrameMotion();
        bool patched = false, seeded = false;
        for (int frame = 0; frame < 84; frame++)
        {
            // A translucent stationary decoration must not build up on extra refreshes.
            // Switch the background, add a capture, jump across the screen, and skip
            // some presentations to force fresh baselines and an expanding rectangle.
            var background = Quads.Fill(0, 0, 128, 72,
                Quads.Rgba(frame < 28 ? (byte)30 : (byte)86, 65, 140, 255), 0, 0);
            float x = (frame is >= 36 and < 49 ? 53 : 3) + frame % 7 * 0.75f;
            DrawCmd actor = Sprite(x, 173);
            DrawCmd overlay = Quads.Fill(17, 5, 24, 11, Quads.Rgba(90, 117, 2, 113), 0, 1);
            DisplayList scene = frame switch
            {
                34 => Make(background, actor, overlay, Quads.Capture(3)),
                54 or 55 => Make(background, actor, new DrawCmd { Kind = DrawKind.OverlaysBegin }, overlay),
                58 or 59 => Make(background, actor, overlay with { Clip = new PixelRect(18, 7, 4, 2) }),
                61 => Make(background, actor, Quads.Fill(0, 0, 128, 72, Quads.White(73), 0, 1)),
                _ => Make(background, actor, overlay),
            };
            if (frame == 50)
            {
                plan.Reset();
            }

            plan.Prepare(scene, frame, interpolate: true, persistent: true);
            run.Execute(scene, plan);
            full.Execute(scene);
            byte[] expected = reference.Read(reference.Frame);
            Assert.True(c.Read(c.Frame).AsSpan().SequenceEqual(expected), $"simulation {frame}");
            if (!plan.Active || frame % 13 == 0)
            {
                continue;
            }

            foreach (float t in new[] { 0f, 0.33f, 0.81f })
            {
                var commands = new DrawCmd[scene.Count];
                for (int i = 0; i < commands.Length; i++)
                {
                    commands[i] = plan.Sample(i, t);
                }

                full.Execute(Make(commands));
                byte[] actual = c.Read(run.Sample(plan, t));
                Assert.True(actual.AsSpan().SequenceEqual(reference.Read(reference.Frame)), $"sample {frame} at {t}");
            }

            Assert.True(c.Read(c.Frame).AsSpan().SequenceEqual(expected), $"sample damaged simulation {frame}");
            patched |= c.Counters.MotionCopyPixels < w * h;
            seeded |= c.Counters.MotionCopyPixels >= w * h && c.Counters.MotionCopyPixels < 2L * w * h;
            if (frame == 61)
            {
                Assert.Equal(4L * w * h, c.Counters.MotionCopyPixels);
            }
        }

        Assert.True(seeded);
        Assert.True(patched);
        Assert.Null(context.Device.TakeError());
    }

    [Fact]
    public void StillPictureReuseKeepsBothTheOverlayAndThePhotoUnderIt()
    {
        using var context = GlContext.CreateHidden();
        using var gpu = new GpuCompositor(context.Device.Gl, 32, 16);
        using var cache = new TextureCache(gpu.Gl);
        var run = new DisplayListExecutor(gpu, cache, 2);
        var plan = new FrameMotion();
        DrawCmd bg = Sprite(0);
        DrawCmd ink = Sprite(0, 155) with { Texture = TextureRef.ForGlyphPage(Language.Zc, 1) };
        cache.Upload(bg.Texture, 1, 1, new byte[] { 205, 25, 35, 255 });
        cache.Upload(ink.Texture, 1, 1, new byte[] { 20, 65, 140, 255 });
        DisplayList page = Make(bg, Sprite(8), Quads.OverlaysBegin(), ink);
        run.Execute(page);
        byte[] composed = gpu.Read(gpu.Frame), clean = gpu.Read(gpu.Picture);
        Assert.NotEqual(clean, composed);

        bool reused = false;
        for (int tick = 1; tick <= 12; tick++)
        {
            plan.Prepare(page, tick, persistent: true, checkStillPictures: true);
            if (plan.CanReuse(false, 16, 8))
            {
                Assert.True(plan.RepeatingPage);
                Assert.False(plan.Active);
                Assert.False(plan.CanReuse(true, 16, 8));
                reused = true;
            }
            else
            {
                Assert.False(reused);
                Assert.Equal(0, run.Execute(page, plan).MissingTextures);
            }

            Assert.Equal(composed, gpu.Read(gpu.Frame));
            Assert.Equal(clean, gpu.Read(gpu.Picture));
        }

        Assert.True(reused);
        DisplayList capture = Make(Quads.Capture(2));
        plan.Prepare(capture, 13, persistent: true, checkStillPictures: true);
        Assert.False(plan.CanReuse(false, 16, 8));
        run.Execute(capture, plan);
        Assert.Equal(clean, gpu.Read(gpu.CaptureSurface(2)));
        Assert.Null(context.Device.TakeError());
    }

    [Fact]
    public void TranslucentPicturesMustSettleAndAChangedCaptionOrVideoEndsReuse()
    {
        using var context = GlContext.CreateHidden();
        using var gpu = new GpuCompositor(context.Device.Gl, 32, 16);
        using var cache = new TextureCache(gpu.Gl);
        var run = new DisplayListExecutor(gpu, cache, 2);
        var plan = new FrameMotion();
        DrawCmd bg = Sprite(0);
        DrawCmd video = bg with { Texture = TextureRef.ForMovieFrame(0) };
        cache.Upload(bg.Texture, 1, 1, new byte[] { 228, 72, 125, 255 });
        cache.Upload(video.Texture, 1, 1, new byte[] { 0, 32, 211, 255 });
        DrawCmd caption = Quads.Fill(8, 0, 16, 8, Quads.White(), 0, 1);
        DisplayList Scene(int t) => t switch
        {
            < 12 => Make(Sprite(0, 9)),
            < 28 => Make(bg),
            < 44 => Make(bg, Quads.OverlaysBegin(), caption),
            < 60 => Make(bg, Quads.OverlaysBegin(), caption with { V0 = caption.V0 with { X = 11 } }),
            _ => Make(bg, video, Quads.OverlaysBegin(), caption),
        };

        const int count = 72;
        byte[][] reference = new byte[count][];
        gpu.Clear(0, 0, 0, 0, 255);
        for (int t = 0; t < count; t++)
        {
            run.Execute(Scene(t));
            reference[t] = gpu.Read(gpu.Frame);
        }

        gpu.Clear(0, 0, 0, 0, 255);
        for (int t = 0; t < count; t++)
        {
            DisplayList list = Scene(t);
            plan.Prepare(list, t, persistent: true, checkStillPictures: true);
            bool reuse = plan.CanReuse(false, 16, 8);
            if (t is <= 12 or 28 or 44 or >= 60)
            {
                Assert.False(reuse);
            }

            if (t is 27 or 43 or 59)
            {
                Assert.True(reuse);
            }

            if (!reuse)
            {
                run.Execute(list, plan);
            }

            Assert.Equal(reference[t], gpu.Read(gpu.Frame));
        }

        Assert.Null(context.Device.TakeError());
    }

    [Fact]
    public void SettledReadingPagesSkipRepeatedComparisonsUntilARealChange()
    {
        using var context = GlContext.CreateHidden();
        using var c = new GpuCompositor(context.Device.Gl, 128, 72);
        using var cache = new TextureCache(c.Gl);
        var run = new DisplayListExecutor(c, cache);
        cache.Upload(Sprite(0).Texture, 1, 1, new byte[] { 212, 87, 13, 190 });
        var plan = new FrameMotion();
        DrawCmd background = Quads.Fill(0, 0, 128, 72, Quads.Rgba(55, 33, 113, 255), 0, 0);
        DisplayList Scene(int n) => n switch
        {
            54 => Make(background, Sprite(13), Quads.Capture(2)),
            >= 55 => Make(background, Sprite(22)),
            >= 26 => Make(background, Sprite(13)),
            _ => Make(background, Sprite(1)),
        };

        int reused = 0;
        for (int frame = 0; frame < 80; frame++)
        {
            if (frame == 48)
            {
                plan.Reset();
            }

            DisplayList list = Scene(frame);
            plan.Prepare(list, frame, persistent: true);
            bool reuse = plan.CanReuse(false, 128, 72);
            if (frame is 0 or 26 or 48 or 54 or 55)
            {
                Assert.False(reuse);
            }

            if (reuse)
            {
                reused++;
                Assert.True(plan.RepeatingPage);
            }
            else
            {
                run.Execute(list, plan);
            }

            byte[] pixels = c.Read(c.Frame);
            int x = frame < 26 ? 1 : frame < 55 ? 13 : 22;
            Assert.Equal(55, pixels[(x - 1) * 4]);
            Assert.True(pixels[x * 4] > 100);
            if (frame == 54)
            {
                Assert.Equal(pixels, c.Read(c.CaptureSurface(2)));
            }
        }

        Assert.True(reused > 15);
        Assert.Null(context.Device.TakeError());
    }

    [Fact]
    public void ThreeExtraPresentsLeaveFrameCaptureCleanImageAndFollowingTransitionIntact()
    {
        using var context = GlContext.CreateHidden();
        using var c = new GpuCompositor(context.Device.Gl, 64, 32);
        using var cache = new TextureCache(c.Gl);
        var run = new DisplayListExecutor(c, cache, 2);
        cache.Upload(Sprite(0).Texture, 1, 1, new byte[] { 255, 0, 0, 255 });
        var plan = new FrameMotion();
        DrawCmd blue = Quads.Fill(0, 0, 32, 16, Quads.Rgba(0, 0, 255, 255), 0, 0);
        DrawCmd green = Quads.Fill(24, 0, 32, 16, Quads.Rgba(0, 255, 0, 255), 0, 0);
        DisplayList Scene(int x) => Make(blue, Quads.Capture(2), Sprite(x), Quads.OverlaysBegin(), green);
        var initial = Scene(0);
        plan.Prepare(initial, 10);
        run.Execute(initial, plan);
        var next = Scene(8);
        plan.Prepare(next, 11);
        run.Execute(next, plan);
        Assert.Equal(2, plan.First);
        byte[] canonical = c.Read(c.Frame);
        byte[] clean = c.Read(c.Picture);
        byte[] stored = c.Read(c.CaptureSurface(2));
        Assert.NotEqual(canonical, clean);
        foreach (float t in new[] { 0.25f, 0.5f, 0.75f })
        {
            var sampled = run.Sample(plan, t);
            Assert.NotSame(c.Frame, sampled);
            byte[] output = c.Read(sampled);
            int first = (int)(16 * t);
            Assert.Equal(255, output[4 * first]);
            Assert.Equal(0, output[4 * (first - 1)]);
            Assert.Equal(255, output[4 * 55 + 1]);
            Assert.True(canonical.AsSpan().SequenceEqual(c.Read(c.Frame)));
            Assert.True(stored.AsSpan().SequenceEqual(c.Read(c.CaptureSurface(2))));
            Assert.True(clean.AsSpan().SequenceEqual(c.Read(c.Picture)));
        }

        run.Execute(Make(Quads.Capture(15)));
        Assert.True(clean.AsSpan().SequenceEqual(c.Read(c.CaptureSurface(15))));
        Assert.Null(context.Device.TakeError());
    }
}
