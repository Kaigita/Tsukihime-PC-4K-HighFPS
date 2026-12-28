using Tsuki.Engine.Contracts;
using Tsuki.Engine.Game;

namespace Tsuki.Tests.Synthetic.Game;

/// <summary>
/// The page text and F1103 (package K15). The PS4's HUD draws the current message only while F1103 is 0 (VA 0x54BD8) and the earlier ones through a loop that also needs
/// F1103 == 0 (VA 0x550F7 / 0x551D9). F1103 is set by <c>_CLO2</c> / <c>_CLO3</c>, by a story movie (<c>_TOMP</c>), by a layer change that hides the text and by the prompts, and
/// cleared by the next message; the last message of a scene used to stay over the ending movie. A list choice does not set it: the question stays above the lines.
/// </summary>
public sealed class PageVisibilityTests
{
    private const string Page = "_WKST(F822,eq,1);_WKAD(F823,1);_WNTY(0);";

    private static GameHost Start(string script, out GameRig rig)
    {
        rig = new GameRig().Line(1, "abcdefghijklmnopqrst").Line(2, "left").Line(3, "right").Line(43960, "1. ").Line(43961, "2. ").Script(script);
        GameHost host = rig.Build();
        host.NewGame(100);
        host.Wait.WindowAlpha = 1f;
        host.Wait.WindowTarget = 1;
        return host;
    }

    private static int Glyphs(GameHost host)
    {
        var list = new DisplayList(2048);
        list.Reset(host.Frame);
        host.Step(default, list);
        int n = 0;
        foreach (DrawCmd c in list.Commands)
        {
            if (c.Texture.Kind == TextureKind.GlyphPage)
            {
                n++;
            }
        }

        return n;
    }

    [Fact]
    public void Scene300CloseAndReopenFadesAllThreeLinesIncludingTheirOutlinesAndShadows()
    {
        const string lines = "_ZM00101($000001@e);_WKAD(F823,1);_ZM00201($000002@e);_WKAD(F823,1);_ZM00301($000003@e);";
        GameHost host = Start(Page + lines + "_WTTM(1200,1);_CLO4(1900);_WTTM(2000,1);_CLO5(1000);_WTTM(1200,1);_CLO3();_END_();", out GameRig rig);
        host.Config.Text28 = 1;
        host.Config.TextDraw26 = 1;
        rig.Run(h => h.PageMessages.Count == 3 && h.Wait.Timer > 0, 600);
        var list = new DisplayList(1024);
        DrawCmd[] StepPage()
        {
            list.Reset(host.Frame);
            host.Step(default, list);
            return list.Commands.ToArray().Where(c => c.PageOpacity.HasValue).ToArray();
        }

        DrawCmd[] stable = StepPage();
        Assert.Equal(3, host.PageMessages.Count);
        Assert.NotEmpty(stable);
        Assert.Equal(0, stable.Length % 3);
        Assert.All(stable, c => Assert.Equal((byte)255, c.PageOpacity));
        int falling = 0, hidden = 0, rising = 0;
        bool reopened = false;
        for (int frame = 0; frame < 340; frame++)
        {
            DrawCmd[] glyphs = StepPage();
            if (host.F(1103) != 0)
            {
                Assert.Empty(glyphs);
                break;
            }

            byte opacity = (byte)MathF.Round(255 * host.TextFade);
            Assert.Equal(stable.Length, glyphs.Length);
            Assert.All(glyphs, c => Assert.Equal(opacity, c.PageOpacity));
            // Full opacity for each intrinsic pass of the current glyph, even in the second half.
            DrawCmd shadow = glyphs[^3], outline = glyphs[^2], fill = glyphs[^1];
            Assert.Equal(168u, shadow.V0.Rgba >> 24);
            Assert.Equal(0xFF000000u, outline.V0.Rgba);
            Assert.Equal(255u, fill.V0.Rgba >> 24);
            Assert.Equal(fill.V0.X, outline.V0.X);
            Assert.Equal(fill.V0.Y, outline.V0.Y);
            Assert.True(glyphs[2].V0.Rgba >> 24 < 255, "the earlier line remains dimmed");
            if (opacity == 0)
            {
                hidden++;
            }
            else if (opacity < 128)
            {
                if (host.Wait.TextFadeStep < 0)
                {
                    falling++;
                }
                else
                {
                    rising++;
                }
            }

            reopened |= rising > 0 && opacity == 255;
        }

        Assert.InRange(falling, 55, 58);
        Assert.InRange(rising, 28, 31);
        Assert.True(hidden > 0 && reopened);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 10)]
    [InlineData(100, 100)]
    [InlineData(200, 300)]
    [InlineData(300, 400)]
    [InlineData(400, 500)]
    [InlineData(500, 600)]
    [InlineData(600, 800)]
    [InlineData(800, 1000)]
    [InlineData(1000, 1200)]
    [InlineData(1200, 1400)]
    [InlineData(1400, 1500)]
    [InlineData(1500, 1600)]
    [InlineData(1600, 2000)]
    [InlineData(1900, 3000)]
    [InlineData(2000, 1000)]
    [InlineData(2400, 1000)]
    [InlineData(3000, 2000)]
    [InlineData(3500, 500)]
    [InlineData(4000, 2000)]
    [InlineData(4500, 600)]
    [InlineData(5000, 3000)]
    [InlineData(6000, 500)]
    [InlineData(7000, 500)]
    [InlineData(8000, 2000)]
    public void EveryRetailTextFadeDurationIsMonotoneAndKeepsBothPassesInLockstep(int closeMs, int openMs)
    {
        string script = FormattableString.Invariant($"_CLO4({closeMs});_WTTM({closeMs + 150},1);_CLO5({openMs});_WTTM({openMs + 150},1);_CLO3();_END_();");
        GameHost host = Start(Page + "_ZM00101($000002@e);_WTTM(100,1);" + script, out GameRig rig);
        rig.Run(h => h.Wait.Timer > 0 && h.TextFade == 1, 400);
        var list = new DisplayList();
        bool hidden = false, shownAgain = false;
        int previous = 255;
        for (int frame = 0; frame < 800; frame++)
        {
            list.Reset(host.Frame);
            host.Step(default, list);
            if (host.F(1103) != 0)
            {
                break;
            }

            int expected = (int)MathF.Round(255 * host.TextFade);
            Assert.True(hidden ? expected >= previous : expected <= previous);
            hidden |= expected == 0;
            shownAgain |= hidden && expected == 255;
            previous = expected;
            int count = 0;
            foreach (ref readonly DrawCmd c in list.Commands)
            {
                if (c.Texture.Kind == TextureKind.GlyphPage)
                {
                    Assert.Equal((byte)expected, c.PageOpacity);
                    Assert.Equal(255u, c.V0.Rgba >> 24);
                    count++;
                }
            }

            Assert.Equal(8, count);
        }

        Assert.True(hidden && shownAgain);
        Assert.Equal(1, host.F(1103));
    }

    [Theory]
    [InlineData(0, 0, 1)]
    [InlineData(0, 1, 2)]
    [InlineData(1, 0, 2)]
    [InlineData(1, 1, 3)]
    public void InstantFadeRespectsTheOriginalOutlineAndShadowSwitches(int outline, int shadow, int passes)
    {
        GameHost host = Start(Page + "_ZM00101($000002@e);_CLO4(0);_WTTM(300,1);_CLO5(0);_WTTM(300,1);_END_();", out GameRig rig);
        host.Config.Text28 = (ushort)shadow;
        host.Config.TextDraw26 = (ushort)outline;
        rig.Run(h => h.TextFade == 0 && h.Wait.Timer > 0, 600);
        var list = new DisplayList();
        foreach (byte value in new byte[] { 0, 255 })
        {
            rig.Run(h => h.TextFade == value / 255f, 60);
            list.Reset(host.Frame);
            host.Step(default, list);
            DrawCmd[] glyphs = list.Commands.ToArray().Where(c => c.PageOpacity.HasValue).ToArray();
            Assert.Equal(4 * passes, glyphs.Length);
            Assert.All(glyphs, c => Assert.Equal(value, c.PageOpacity));
        }
    }

    [Fact]
    public void ARevealedMessageIsDrawnAndAClo3HidesItAtOnceWhileTheWindowIsStillFading()
    {
        GameHost host = Start(Page + "_ZM00101($000001@e);_WTTM(3000,1);_CLO3();_WTTM(3000,1);_END_();", out GameRig rig);
        rig.Run(h => (h.Wait.Bits & WaitBits.Shown) != 0, 400);
        Assert.Equal(0, host.F(1103));
        Assert.True(Glyphs(host) >= 20, "the revealed message is drawn");
        int guard = 0;
        while (host.F(1103) == 0 && guard++ < 400)
        {
            host.Step(default);
        }

        Assert.Equal(1, host.F(1103));
        Assert.True(host.Wait.WindowAlpha > 0f, "the window is still fading out");
        Assert.Equal(0, Glyphs(host));
    }

    [Fact]
    public void ALayerChangeThatHidesTheTextHidesThePageUntilTheNextMessage()
    {
        GameHost host = Start(Page + "_ZM00101($000001@e);_WTTM(500,1);_FADS(1,0,0,1);_WTTM(3000,1);_ZM00201($000002@e);_WTTM(3000,1);_END_();", out GameRig rig);
        rig.Run(h => (h.Wait.Bits & WaitBits.Shown) != 0, 400);
        Assert.True(Glyphs(host) >= 20);
        rig.Run(h => h.F(1103) == 1, 400);
        Assert.Equal(1, host.F(1103));
        Assert.Equal(0, Glyphs(host));
        rig.Run(h => h.F(1103) == 0, 600);
        Assert.Equal(0, host.F(1103));
        rig.Run(h => (h.Wait.Bits & WaitBits.Shown) != 0, 400);
        Assert.True(Glyphs(host) >= 4, "the next message is drawn");
    }

    [Fact]
    public void AListChoiceDoesNotSetF1103AndTheQuestionStaysOnThePage()
    {
        GameHost host = Start(Page + "_ZM00101($000001@e);_SELR(0,$000002);_SELR(1,$000003);_SELD(_D000,5);_GOTS(_D000,A,B);_ZZ00101(A);_END_();_ZZ00201(B);_END_();", out GameRig rig);
        rig.Run(h => h.ChoiceOpen, 400);
        Assert.Equal(ChoiceKind.List, host.ChoiceKind);
        Assert.Equal(0, host.F(1103));
        int guard = 0;
        while (!host.ChoiceSelectable && guard++ < 200)
        {
            host.Step(default);
        }

        Assert.True(host.ChoiceSelectable);
        // the 20 letters of the question (fill and outline quads) plus the two lines
        Assert.True(Glyphs(host) >= 20 + 10, "the question and the lines are drawn");
    }

    [Fact]
    public void ASpeechBubbleWindowDrawsItsTextAtTheBubblesOwnOriginNotAtTheFullScreenOne()
    {
        // package K15: the QA scenes set F1105 to a bubble index; the page text used to start at the full-screen origin for every window
        string full = Page + "_ZM00101($000001@e);_WTTM(3000,1);_END_();";
        string bubble = "_WKST(F1105,eq,5);" + Page + "_ZM00101($000001@e);_WTTM(3000,1);_END_();";
        double FirstX(string script)
        {
            GameHost host = Start(script, out GameRig rig);
            rig.Run(h => (h.Wait.Bits & WaitBits.Shown) != 0, 400);
            var list = new DisplayList(2048);
            list.Reset(host.Frame);
            host.Step(default, list);
            foreach (DrawCmd c in list.Commands)
            {
                if (c.Texture.Kind == TextureKind.GlyphPage)
                {
                    return c.V0.X;
                }
            }

            return double.NaN;
        }

        double fullX = FirstX(full);
        double bubbleX = FirstX(bubble);
        Assert.InRange(fullX, 80.0, 140.0);                     // (30, 35) units * 3 px
        Assert.InRange(bubbleX, 600.0, 700.0);                  // bubble 5: text origin (213.5, 244.5) units = 640 px
    }
}
