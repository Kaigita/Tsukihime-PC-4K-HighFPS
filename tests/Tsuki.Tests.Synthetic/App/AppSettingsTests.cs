using Tsuki.App;
using Tsuki.App.Services;
using Tsuki.Ui;

namespace Tsuki.Tests.Synthetic.App;

/// <summary>Package K9: the small settings file next to the save file, and the prompt state that keeps its one setting in it.</summary>
public sealed class AppSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tsuki-settings-" + Guid.NewGuid().ToString("N"));

    public AppSettingsTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
    }

    [Theory]
    [InlineData("prompts=auto", PromptSetting.Auto)]
    [InlineData("prompts=keyboard", PromptSetting.Keyboard)]
    [InlineData("prompts=playstation", PromptSetting.PlayStation)]
    [InlineData("prompts=xbox", PromptSetting.Xbox)]
    [InlineData("  Prompts =  XBOX  ", PromptSetting.Xbox)]
    [InlineData("prompts=ps5", PromptSetting.PlayStation)]
    [InlineData("# prompts=xbox\nprompts=keyboard", PromptSetting.Keyboard)]
    [InlineData("prompts=nonsense", PromptSetting.Auto)]
    [InlineData("other=1\nprompts=xbox\nmore=2", PromptSetting.Xbox)]
    [InlineData("", PromptSetting.Auto)]
    public void TheFileIsReadLineByLineAndABadValueKeepsTheDefault(string text, PromptSetting expected)
    {
        Assert.Equal(expected, AppSettings.Parse(text).Prompts);
    }

    [Fact]
    public void LegacyResolutionKeyDoesNotControlRenderingOrChangeOtherPreferences()
    {
        const string existing = "window=1920x1080\ntrophy_notice=on";
        var settings = AppSettings.Parse(existing);
        Assert.Equal(settings, AppSettings.Parse(existing + "\nrender_4k=off"));
        Assert.Equal(settings, AppSettings.Parse(existing + "\nrender_4k=on"));
        Assert.DoesNotContain("render_4k", AppSettings.Format(settings), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", 2, 160)]
    [InlineData("render_4k=off\nrender_height=1080\nframe_limit=auto", 2, 160)]
    [InlineData("render_height=1080\nframe_limit=120", 2, 120)]
    [InlineData("enhance_4k=maybe\nhigh_frame_rate=unknown\nframe_limit=1000", 2, 160)]
    [InlineData("enhance_4k=off\nhigh_frame_rate=off\nframe_limit=240", 1, 60)]
    [InlineData("enhance_4k=off", 1, 160)]
    [InlineData("high_frame_rate=off", 2, 60)]
    [InlineData("HIGH_FRAME_RATE=off\nhigh_frame_rate=bad", 2, 60)]
    public void EnhancementsDefaultToOnAndRespectIndependentOverrides(string ini, int scale, int rate)
    {
        var settings = AppSettings.Parse(ini);
        Assert.Equal(scale, settings.RenderScale);
        Assert.Equal(scale == 2, settings.Enhance4KOn);
        Assert.Equal(rate > 60, settings.HighFrameRateOn);
        Assert.Equal((float)rate, settings.LimitRefresh(160f));
        Assert.Equal(59.94f, settings.LimitRefresh(59.94f));
        Assert.Equal(settings, AppSettings.Parse(AppSettings.Format(settings)));
    }

    [Fact]
    public void NewProfileUsesAutoWithoutCreatingAFileUntilTheFirstEdit()
    {
        string path = Path.Combine(_dir, AppSettings.FileName);
        var defaults = AppSettings.Load(path);
        Assert.True(defaults.Enhance4KOn);
        Assert.True(defaults.HighFrameRateOn);
        Assert.Null(defaults.FrameLimit);
        Assert.Equal(240f, defaults.LimitRefresh(360));
        Assert.False(File.Exists(path));
        Assert.True(AppSettings.SaveGraphics(path, s => s with { HighFrameRate = false }));
        Assert.True(AppSettings.Load(path).Enhance4KOn);
        Assert.False(AppSettings.Load(path).HighFrameRateOn);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(61)]
    [InlineData(75)]
    [InlineData(90)]
    [InlineData(120)]
    [InlineData(144)]
    [InlineData(160)]
    [InlineData(165)]
    [InlineData(237)]
    [InlineData(240)]
    public void SwitchesAreIndependentAndTheirCapSurvivesGameAndLauncherWrites(int? limit)
    {
        string path = Path.Combine(_dir, AppSettings.FileName);
        foreach (bool uhd in new[] { false, true })
        {
            foreach (bool high in new[] { true, false })
            {
                Assert.True(AppSettings.SaveGraphics(path, s => s with { Enhance4K = uhd, HighFrameRate = high, FrameLimit = limit }));
                Assert.True(AppSettings.Update(path, s => s with { WindowWidth = 1280, WindowHeight = 720, RememberedFullscreen = false }));
                var saved = AppSettings.Load(path);
                Assert.Equal((1280, 720), saved.WindowSize);
                Assert.False(saved.RememberedFullscreen);
                Assert.Equal(uhd ? 2 : 1, saved.RenderScale);
                Assert.Equal(high, saved.HighFrameRate);
                Assert.Equal(limit, saved.FrameLimit);
                int cap = high ? limit ?? 240 : 60;
                foreach (float hz in new[] { 59.94f, 60f, 75f, 89.91f, 119.88f, 144f, 160f, 165f, 239.76f, 240f, 360f })
                {
                    Assert.Equal(Math.Min(hz, cap), saved.LimitRefresh(hz));
                }

                Assert.Equal(60f, saved.LimitRefresh(float.NaN));
                Assert.Equal(60f, saved.LimitRefresh(float.PositiveInfinity));
                Assert.Equal(60f, saved.LimitRefresh(0f));
                Assert.Equal(saved, AppSettings.Parse(AppSettings.Format(saved)));
            }
        }
    }

    [Theory]
    [InlineData("60")]
    [InlineData("241")]
    [InlineData("0")]
    [InlineData("-90")]
    [InlineData("144.1")]
    [InlineData("144 Hz")]
    [InlineData("99999999999999999")]
    [InlineData("")]
    [InlineData(null)]
    public void FrameLimitFieldRejectsOutOfBoundsAndMalformedEntries(string? text)
    {
        Assert.False(AppSettings.TryFrameLimit(text, out int? value));
        Assert.Null(value);
        Assert.Null(AppSettings.Parse("frame_limit=" + text).FrameLimit);
    }

    [Fact]
    public void LauncherUpdatesOnlyEnhancementsMergingTheLatestPreferenceAndCanClearACap()
    {
        string path = Path.Combine(_dir, AppSettings.FileName);
        const string kept = "# user comment\nother=1\nwindow=1920x1080\nlanguage=zc\ntrophy_notice=on\ndisplay_mode=fullscreen\n";
        File.WriteAllText(path, kept + " frame_limit = 120\nFrame_Limit=144\nrender_height=1080\nrender_4k=on\n");
        Assert.True(AppSettings.SaveGraphics(path, s => s with { Enhance4K = true }));
        Assert.Equal(kept + "enhance_4k=on\nframe_limit=144\n", File.ReadAllText(path));
        Assert.Equal(144f, AppSettings.Load(path).LimitRefresh(165));
        Assert.True(AppSettings.SaveGraphics(path, s => s with { HighFrameRate = true }));
        Assert.Equal(144f, AppSettings.Load(path).LimitRefresh(165));
        Assert.True(AppSettings.SaveGraphics(path, s => s with { FrameLimit = null }));
        Assert.Equal(kept + "enhance_4k=on\nhigh_frame_rate=on\nframe_limit=auto\n", File.ReadAllText(path));
        Assert.Null(AppSettings.Load(path).FrameLimit);
        Assert.Equal(240f, AppSettings.Load(path).LimitRefresh(360));
        Assert.True(AppSettings.Load(path).RememberedFullscreen);
        Assert.True(AppSettings.Load(path).TrophyNotice);
        Assert.Null(AppSettings.Parse("frame_limit=120\nFRAME_LIMIT=Auto").FrameLimit);
        Assert.Equal(165, AppSettings.Parse("frame_limit= 165 ").FrameLimit);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void SavingAnEnhancementLeavesAnExistingTemporaryFileAlone()
    {
        string path = Path.Combine(_dir, AppSettings.FileName);
        File.WriteAllText(path, "language=ja\n");
        string legacy = path + ".tmp";
        File.WriteAllText(legacy, "prior interrupted save");
        Assert.True(AppSettings.SaveGraphics(path, s => s with { FrameLimit = 137 }));
        Assert.Equal(137, AppSettings.Load(path).FrameLimit);
        Assert.Equal("prior interrupted save", File.ReadAllText(legacy));
        Assert.Empty(Directory.GetFiles(_dir, "settings.ini.*.tmp"));
        File.SetLastWriteTimeUtc(legacy, DateTime.UtcNow.AddMinutes(-10));
        Assert.False(AppSettings.WriteUnderWay(path));
        File.WriteAllText(path + ".abcdef01.tmp", "in progress");
        Assert.True(AppSettings.WriteUnderWay(path));
    }

    [Fact]
    public void LauncherRefusesUnsupportedChoicesAndUnreadableFiles()
    {
        string path = Path.Combine(_dir, AppSettings.FileName);
        File.WriteAllText(path, "# keep this\n");
        Assert.False(AppSettings.SaveGraphics(path, s => s with { FrameLimit = 241 }));
        Assert.False(AppSettings.SaveGraphics(path, s => s with { FrameLimit = 60 }));
        Assert.False(AppSettings.SaveGraphics(_dir, s => s with { Enhance4K = true }));
        Assert.Equal("# keep this\n", File.ReadAllText(path));
        Assert.False(File.Exists(_dir + ".tmp"));
    }

    [Fact]
    public void Native4KThumbnailKeepsTheLastBlockAndOriginalSaveDimensions()
    {
        byte[] frame = new byte[3840 * 2160 * 4];
        for (int y = 2148; y < 2160; y++)
            Array.Fill(frame, (byte)255, ((y * 3840) + 3828) * 4, 12 * 4);
        byte[] thumb = ThumbnailCodec.Downscale(frame, 3840, 2160);
        Assert.Equal(320 * 180 * 4, thumb.Length);
        Assert.Equal(255, thumb[^4]);
        Assert.Equal(0, thumb[^8]);
        Assert.Equal(thumb, ThumbnailCodec.Decode(ThumbnailCodec.Encode(320, 180, thumb))!.Value.Rgba);
    }

    [Fact]
    public void FormatAndParseAreInverse()
    {
        foreach (PromptSetting s in Enum.GetValues<PromptSetting>())
        {
            Assert.Equal(s, AppSettings.Parse(AppSettings.Format(new AppSettingsData(s))).Prompts);
        }
    }

    [Fact]
    public void MacProcessSerialNumberArgumentsAreIgnored()
    {
        Assert.True(AppArgs.IsIgnoredLaunchArgument("-psn_0_12345", macOS: true));
        Assert.False(AppArgs.IsIgnoredLaunchArgument("-psn_0_12345", macOS: false));
        Assert.False(AppArgs.IsIgnoredLaunchArgument("--game", macOS: true));
    }

    [Fact]
    public void HeadlessSmokeHasItsOwnModeWithoutChangingTheFullSmoke()
    {
        Assert.True(AppArgs.TryParse(["--smoke-headless", "--report", "smoke.txt"], out AppArgs? headless, out _));
        Assert.Equal(AppMode.Smoke, headless!.Mode);
        Assert.True(headless.HeadlessSmoke);
        Assert.Equal("smoke.txt", headless.ReportPath);
        Assert.True(AppArgs.TryParse(["--smoke"], out AppArgs? full, out _));
        Assert.False(full!.HeadlessSmoke);
    }

    [Fact]
    public void ASettingIsSavedWhenItChangesAndReadBackOnTheNextRun()
    {
        string path = Path.Combine(_dir, AppSettings.FileName);
        var first = new PromptState(path);
        Assert.Equal(PromptSetting.Auto, first.Setting);
        Assert.False(File.Exists(path));                      // nothing is written until the player changes something
        first.Setting = PromptSetting.Xbox;
        Assert.True(File.Exists(path));
        Assert.Contains("prompts=xbox", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.False(File.Exists(path + ".tmp"));
        Assert.Equal(PromptSetting.Xbox, new PromptState(path).Setting);

        first.Setting = PromptSetting.Auto;
        Assert.Equal(PromptSetting.Auto, new PromptState(path).Setting);
    }

    [Theory]
    [InlineData("auto", PromptSetting.Auto)]
    [InlineData("keyboard", PromptSetting.Keyboard)]
    [InlineData("PlayStation", PromptSetting.PlayStation)]
    [InlineData("xbox", PromptSetting.Xbox)]
    public void ThePromptsOptionOfTheAppIsReadAndABadNameIsAnError(string name, PromptSetting expected)
    {
        Assert.True(AppArgs.TryParse(["--prompts", name], out AppArgs? args, out string? error));
        Assert.Null(error);
        Assert.Equal(expected, args!.Prompts);
        Assert.False(AppArgs.TryParse(["--prompts", "gamepad"], out _, out string? bad));
        Assert.Contains("--prompts", bad, StringComparison.Ordinal);
        Assert.True(AppArgs.TryParse([], out AppArgs? none, out _));
        Assert.Null(none!.Prompts);
    }

    [Fact]
    public void ARunOverrideReplacesTheSavedSettingButIsNotSavedUntilTheMenuChangesIt()
    {
        string path = Path.Combine(_dir, AppSettings.FileName);
        AppSettings.Save(path, new AppSettingsData(PromptSetting.PlayStation));
        var state = new PromptState(path, PromptSetting.Keyboard);
        Assert.Equal(PromptSetting.Keyboard, state.Setting);
        Assert.Equal(PromptSetting.PlayStation, AppSettings.Load(path).Prompts);
        state.Setting = PromptSetting.Xbox;
        Assert.Equal(PromptSetting.Xbox, AppSettings.Load(path).Prompts);
    }

    [Fact]
    public void WithoutAPathNothingIsReadOrWrittenAndAnUnwritablePathIsLoggedNotThrown()
    {
        var quiet = new PromptState(null) { Setting = PromptSetting.Xbox };
        Assert.Equal(PromptSetting.Xbox, quiet.Setting);
        Assert.False(AppSettings.Save(null, default));
        Assert.Equal(default, AppSettings.Load(null));

        var logged = new List<string>();
        var broken = new PromptState(Path.Combine(_dir, "no-such-folder", AppSettings.FileName), null, logged.Add);
        broken.Setting = PromptSetting.Keyboard;
        Assert.Equal(PromptSetting.Keyboard, broken.Setting);
        Assert.Single(logged);
    }
}
