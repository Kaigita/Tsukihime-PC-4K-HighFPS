using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Tsuki.Launcher.Core;
using Tsuki.Launcher.Views;

namespace Tsuki.Launcher;

internal static partial class OffscreenRender
{
    private static async Task StartupBannerSelfTestAsync(LauncherPaths parent, string? game, Action<string, bool> check)
    {
        string data = Directory.CreateDirectory(Path.Combine(parent.DataDirectory, "banner-" + Guid.NewGuid().ToString("N"))).FullName;
        string missing = Path.Combine(data, "absent");
        var paths = new LauncherPaths(data);
        // Hold the scan and the art separately. Test the actual Play page at each milestone
        // without depending on how fast a particular drive or display is.
        using var scan = new ManualResetEventSlim();
        using var decode = new ManualResetEventSlim();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = new LauncherModel(paths, AppContext.BaseDirectory, game ?? missing, localEdition: true)
        {
            MonitorSource = () =>
            {
                scan.Wait(TimeSpan.FromSeconds(15));
                return [];
            },
            BannerSource = path =>
            {
                decode.Wait(TimeSpan.FromSeconds(15));
                return LauncherArt.LoadHero(path);
            },
        };
        int changes = 0, reveals = 0;
        bool mixed = false;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(LauncherModel.HeroArt) or nameof(LauncherModel.HeroLogo))
            {
                changes++;
                mixed |= (model.HeroArt is null) != (model.HeroLogo is null);
            }
            if (args.PropertyName == nameof(LauncherModel.BannerVisibility))
            {
                reveals++;
            }
            // A concurrent game locks the controls even though the folder is valid.
            if (model.CanPlay && model.ReadyRows.Count > 0)
            {
                ready.TrySetResult();
            }
        };

        Task startup = model.StartWindowAsync();
        var shell = new Shell { Animate = false, DataContext = model, Width = Width, Height = WindowHeight };
        using var source = new HwndSource(new HwndSourceParameters("StartupBannerTest", Width, WindowHeight)
        {
            ParentWindow = MessageOnly,
            WindowStyle = 0,
        }) { RootVisual = shell };
        await LayoutAsync(shell, Width, WindowHeight);
        var hero = Find<HeroView>(shell, _ => true)!;
        Size slot = hero.RenderSize;
        bool Pending() => hero.Frame.Visibility == Visibility.Hidden && hero.FallbackMoon.Visibility == Visibility.Collapsed
            && hero.FallbackTitle.Visibility == Visibility.Collapsed && hero.Art.Source is null && hero.Logo.Source is null;
        check("startup banner reserves space over the shell background without art or fallback",
            !startup.IsCompleted && slot.Width > 0 && slot.Height > 0 && Pending() && reveals == 0 && !model.ReadyAllGood);
        model.SwitchLanguage();
        await LayoutAsync(shell, Width, WindowHeight);
        check("switching language during the initial scan keeps the banner and status pending",
            Pending() && model.ReadyRows.Count == 0 && model.ReadySummary.Length == 0 && !shell.PlayButton.IsEnabled);
        model.SwitchLanguage();
        if (game is null)
        {
            scan.Set();
        }
        else
        {
            var watch = new GameWatch();
            (bool Running, bool Mixed) observed;
            try
            {
                scan.Set();
                await Task.WhenAny(ready.Task, startup).WaitAsync(TimeSpan.FromSeconds(20));
                await LayoutAsync(shell, Width, WindowHeight);
            }
            finally
            {
                observed = watch.Stop();
            }

            check("startup banner does not delay the folder check while decoding",
                !startup.IsCompleted && ready.Task.IsCompleted && model.CanPlay && Pending());
            bool locked = model.PlayLabel == "RUNNING";
            check("startup banner respects the game process seen during the check",
                observed.Mixed || locked == observed.Running);
            check(locked ? "startup banner keeps Play and graphics locked for a running game"
                : "startup banner leaves Play and graphics available while decoding",
                model.CanStartLocal == !locked && shell.PlayButton.IsEnabled == !locked && model.CanEditGraphics == !locked);
        }
        decode.Set();
        await startup;
        await LayoutAsync(shell, Width, WindowHeight);
        var art = model.HeroArt;
        var logo = model.HeroLogo;
        bool Matches() => ReferenceEquals(hero.Art.Source, art) && ReferenceEquals(hero.Logo.Source, logo)
            && hero.Frame.Visibility == Visibility.Visible && hero.Frame.Opacity == 1 && hero.RenderSize == slot
            && hero.FallbackMoon.Visibility == (game is null ? Visibility.Visible : Visibility.Collapsed)
            && hero.FallbackTitle.Visibility == hero.FallbackMoon.Visibility
            && hero.Logo.Visibility == (game is null ? Visibility.Collapsed : Visibility.Visible);
        check("startup banner publishes one complete result with stable layout",
            changes == 2 && !mixed && reveals == 1 && Matches());
        check(game is null ? "startup banner keeps the fallback for a missing folder"
            : "startup banner shows the real moon and logo without the fallback",
            game is null ? art is null && logo is null && Matches()
                : art is { IsFrozen: true } && logo is { IsFrozen: true } && hero.Art.ActualWidth > 0 && hero.Logo.ActualWidth > 0 && Matches());
        model.Page = LauncherPage.Display;
        await LayoutAsync(shell, Width, WindowHeight);
        model.Page = LauncherPage.Play;
        await LayoutAsync(shell, Width, WindowHeight);
        check("startup banner is retained on page return", reveals == 1 && Matches() && ReferenceEquals(hero, Find<HeroView>(shell, _ => true)));
        if (game is null)
        {
            return;
        }

        await model.RefreshAsync();
        await LayoutAsync(shell, Width, WindowHeight);
        check("startup banner keeps the same bitmaps without another reveal on recheck", changes == 2 && reveals == 1 && Matches());

        // The second scan wins, even if the old request finishes with valid art later.
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var replaced = new LauncherModel(paths, AppContext.BaseDirectory, game, localEdition: true)
        {
            BannerSource = _ =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    entered.TrySetResult();
                    release.Wait(TimeSpan.FromSeconds(15));
                    return ((BitmapSource?)art, (BitmapSource?)logo);
                }

                throw new InvalidDataException("simulated title sheet error");
            },
        };
        Task earlier = replaced.StartWindowAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await replaced.RefreshAsync();
        bool Fallback() => replaced.CanPlay && replaced.BannerVisibility == Visibility.Visible && replaced.HeroArt is null
            && replaced.HeroLogo is null && replaced.FallbackVisibility == Visibility.Visible && replaced.TitleTextVisibility == Visibility.Visible;
        check("startup banner failure keeps the validated game playable", calls == 2 && Fallback());
        release.Set();
        await earlier;
        check("startup banner ignores superseded artwork", Fallback());
    }

    // Exercise the shipped WPF bindings and handlers, not a second implementation of the controls.
    private static async Task EnhancedSelfTestAsync(LauncherPaths testPaths, Action<string, bool> check)
    {
        string data = Path.Combine(testPaths.DataDirectory, "enhanced-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var paths = new LauncherPaths(data);
        const string unchanged = "# keep this line\nlanguage=ja\ncustom_key=3\n";
        File.WriteAllText(paths.SettingsFile, unchanged);
        var model = new LauncherModel(paths, AppContext.BaseDirectory, Path.Combine(data, "no-game"), localEdition: true)
        {
            ShortcutFolders = new ShortcutFolders(Path.Combine(data, "desktop"), Path.Combine(data, "startmenu")),
        };
        await model.RefreshAsync();
        var shell = new Shell { Animate = false, DataContext = model, Width = MainWindowMinWidth, Height = MainWindowMinHeight };
        using var source = new HwndSource(new HwndSourceParameters("LauncherControlsTest", MainWindowMinWidth, MainWindowMinHeight)
        {
            ParentWindow = MessageOnly,
            WindowStyle = 0,
        }) { RootVisual = shell };
        Task Layout() => LayoutAsync(shell, MainWindowMinWidth, MainWindowMinHeight);
        async Task Switch()
        {
            shell.LanguageButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Layout();
        }

        await Layout();
        var play = Find<PlayPage>(shell, _ => true) ?? throw new InvalidOperationException("Missing Play page");
        ComboBox cap = play.FrameCap;
        bool RenderingLabelFits(string expected)
        {
            var label = play.Enhance4KLabel;
            var toggle = play.Enhance4KSwitch;
            return label.Text == expected && AutomationProperties.GetName(toggle) == expected
                && label.ActualWidth > 0 && label.TranslatePoint(new Point(label.ActualWidth, 0), toggle).X <= 0;
        }

        bool QuickControlsFit(string caption, string action)
        {
            var toggle = play.FullscreenSwitch;
            var label = play.SizeLabel;
            var picker = play.WindowSizePicker;
            var shortcut = shell.DesktopShortcut;
            return label.Text == caption && label.ActualWidth > 0 && picker.ActualWidth >= 120
                && toggle.TranslatePoint(new Point(toggle.ActualWidth, 0), label).X <= -4
                && label.TranslatePoint(new Point(label.ActualWidth, 0), picker).X <= -4
                && picker.TranslatePoint(new Point(picker.ActualWidth, 0), play.FullscreenRow).X <= play.FullscreenRow.ActualWidth + 1
                && shortcut.Visibility == Visibility.Visible && shell.ShortcutAction.Text == action
                && AutomationProperties.GetName(shortcut) == action && shortcut.ActualWidth > 0
                && shortcut.TranslatePoint(new Point(shortcut.ActualWidth, 0), shell.PlayButton).X < -85;
        }

        bool before = UiLanguage.Current.Chinese;
        try
        {
            check("English 4K label and accessible name fit the minimum window", RenderingLabelFits("4K Rendering Enhancement"));
            check("English window picker and footer shortcut fit the minimum window",
                QuickControlsFit("Size", "Create desktop shortcut"));
            check("both enhancements default on and Auto is selected",
                play.Enhance4KSwitch.IsChecked == true && play.HighFrameRateSwitch.IsChecked == true
                && cap.Text == "Auto" && model.LanguageIndex == 0);
            await Switch();
            check($"the title-bar button changes the live page ({shell.LanguageButton.Content}, {model.ReadyRows[0].Title})",
                (string)shell.LanguageButton.Content == "EN" && model.ReadyRows[0].Title == "游戏目录");
            check("Chinese 4K label and accessible name fit the minimum window", RenderingLabelFits("4K 渲染增强"));
            check("Chinese window picker and footer shortcut fit the minimum window",
                QuickControlsFit("窗口尺寸", "创建桌面快捷方式"));
            check($"the editable cap shows localized Auto ({cap.Text})", cap.Text == "自动");
            check("the launcher switch does not change the game language or the settings file",
                model.LanguageIndex == 0 && File.ReadAllText(paths.SettingsFile) == unchanged);
            check("the explicit Chinese selection is stored", LauncherLocale.Load(data, "en-US"));
            var shortcut = shell.DesktopShortcut;
            string link = Path.Combine(model.ShortcutFolders.Desktop, Shortcuts.GameLinkName);
            check("the footer shortcut uses the desktop game command",
                shortcut.IsEnabled && ReferenceEquals(shortcut.Command, model.DesktopShortcutCommand) && !model.HasDesktopShortcut);
            shortcut.Command.Execute(null);
            await Layout();
            check("the footer shortcut creates the game link and switches to Replace",
                model.HasDesktopShortcut && Shortcuts.Read(link) is { } made && made.TargetPath == model.GameExe
                && QuickControlsFit("窗口尺寸", "替换桌面快捷方式"));
            byte[] savedLink = File.ReadAllBytes(link);
            DateTime savedTime = File.GetLastWriteTimeUtc(link);
            shortcut.Command.Execute(null);
            await Layout();
            bool asked = model.ConfirmVisible;
            shell.ConfirmCancelButton.Command.Execute(null);
            await Layout();
            check("cancelling a footer shortcut replacement leaves the link unchanged",
                asked && !model.ConfirmVisible && File.GetLastWriteTimeUtc(link) == savedTime && File.ReadAllBytes(link).SequenceEqual(savedLink));
            var originalFolders = model.ShortcutFolders;
            model.ShortcutFolders = new ShortcutFolders(Path.Combine(data, "empty-desktop"), originalFolders.StartMenu);
            model.RefreshDesktopShortcut();
            await Layout();
            bool missingLink = shell.ShortcutAction.Text == "创建桌面快捷方式";
            model.ShortcutFolders = originalFolders;
            model.RefreshDesktopShortcut();
            await Layout();
            check("the footer shortcut follows external changes when the launcher regains focus",
                missingLink && shell.ShortcutAction.Text == "替换桌面快捷方式");
            model.Page = LauncherPage.GameFiles;
            await Layout();
            check("the footer shortcut only appears on Play", shortcut.Visibility == Visibility.Collapsed);
            const string typed = "C:\\test folder\\游戏 1";
            model.FolderText = typed;
            await Switch();
            check("switching back to English keeps a typed path and persists an explicit override",
                model.Page == LauncherPage.GameFiles && model.FolderText == typed && !LauncherLocale.Load(data, "zh-CN")
                && (string)shell.LanguageButton.Content == "中文" && model.LanguageIndex == 0);
            Task earlier = model.SetGameFolderAsync(Path.Combine(data, "earlier-missing"));
            model.FolderText = typed + "2";
            await earlier;
            await model.RefreshAsync();
            check("a scan and a refresh leave new unsubmitted text alone",
                model.FolderText == typed + "2" && model.FolderMessage.Length == 0);
            string missing = Path.Combine(data, "missing-last");
            await model.SetGameFolderAsync(missing);
            await model.RefreshAsync();
            check("a rejected choice survives a background refresh without being saved",
                model.FolderText == missing && model.FolderMessage.Contains("not remembered", StringComparison.Ordinal)
                && !File.Exists(paths.GameDirFile));
            await Switch();
            check("an earlier rejection is translated in place", model.FolderMessage.Contains("未更改原目录", StringComparison.Ordinal));
            await Switch();
            model.Page = LauncherPage.Play;
            await Layout();
            check("cached Play page follows the active UI language",
                ReferenceEquals(play, Find<PlayPage>(shell, _ => true)) && cap.Text == "Auto" && model.ReadyRows[0].Title == "Game folder"
                && RenderingLabelFits("4K Rendering Enhancement"));
            check("the English footer shortcut offers Replace after returning to Play",
                QuickControlsFit("Size", "Replace desktop shortcut"));
            if (!model.CanEditGraphics)
            {
                check("a running game locks the enhancement controls",
                    model.PlayLabel == "RUNNING" && !model.CanStartLocal && !shell.PlayButton.IsEnabled
                    && !cap.IsEnabled && !play.Enhance4KSwitch.IsEnabled && !play.HighFrameRateSwitch.IsEnabled);
                return;
            }

            void Enter(string value)
            {
                cap.SetCurrentValue(ComboBox.TextProperty, value);
                var key = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Enter)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent,
                };
                cap.RaiseEvent(key);
            }

            await Switch();
            Enter("137");
            await Layout();
            await Switch();
            check("custom 137 FPS survives a language switch and pressing Enter does not launch the game",
                cap.Text == "137" && model.FrameLimitText == "137" && !model.GameRunning);
            Enter("241");
            await Layout();
            check("invalid frame limit restores the saved value", cap.Text == "137" && model.FrameLimitText == "137");
            play.HighFrameRateSwitch.SetCurrentValue(CheckBox.IsCheckedProperty, false);
            await Layout();
            check("high frame rate off disables the cap without clearing it or changing 4K",
                !model.HighFrameRate && model.Enhance4K && !cap.IsEnabled && cap.Text == "137");
            play.Enhance4KSwitch.SetCurrentValue(CheckBox.IsCheckedProperty, false);
            play.HighFrameRateSwitch.SetCurrentValue(CheckBox.IsCheckedProperty, true);
            await Layout();
            check("4K off stays off when high frame rate is re-enabled", !model.Enhance4K && model.HighFrameRate && cap.IsEnabled && cap.Text == "137");
            await Switch();
            Enter("自动");
            await Layout();
            var again = new LauncherModel(paths, AppContext.BaseDirectory, localEdition: true);
            check("the localized Auto setting and both explicit switches survive reopening",
                !again.Enhance4K && again.HighFrameRate && again.FrameLimitText == "自动"
                && again.LanguageIndex == 0 && File.ReadAllText(paths.SettingsFile).StartsWith(unchanged, StringComparison.Ordinal));
            using var locked = File.Open(paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None);
            play.Enhance4KSwitch.SetCurrentValue(CheckBox.IsCheckedProperty, true);
            await Layout();
            check("failed preference writes restore the original check mark", !model.Enhance4K && play.Enhance4KSwitch.IsChecked == false);
        }
        finally
        {
            UiLanguage.Current.Apply(before);
        }
    }
}
