using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Tsuki.Launcher.Core;
using Tsuki.Launcher.Views;

namespace Tsuki.Launcher;

internal static partial class OffscreenRender
{
    // Exercise the shipped WPF bindings and handlers, not a second implementation of the controls.
    private static async Task EnhancedSelfTestAsync(LauncherPaths testPaths, Action<string, bool> check)
    {
        string data = Path.Combine(testPaths.DataDirectory, "enhanced-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var paths = new LauncherPaths(data);
        const string unchanged = "# keep this line\nlanguage=ja\ncustom_key=3\n";
        File.WriteAllText(paths.SettingsFile, unchanged);
        var model = new LauncherModel(paths, AppContext.BaseDirectory, Path.Combine(data, "no-game"), localEdition: true);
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

        bool before = UiLanguage.Current.Chinese;
        try
        {
            check("English 4K label and accessible name fit the minimum window", RenderingLabelFits("4K Rendering Enhancement"));
            check("both enhancements default on and Auto is selected",
                play.Enhance4KSwitch.IsChecked == true && play.HighFrameRateSwitch.IsChecked == true
                && cap.Text == "Auto" && model.LanguageIndex == 0);
            await Switch();
            check($"the title-bar button changes the live page ({shell.LanguageButton.Content}, {model.ReadyRows[0].Title})",
                (string)shell.LanguageButton.Content == "EN" && model.ReadyRows[0].Title == "游戏目录");
            check("Chinese 4K label and accessible name fit the minimum window", RenderingLabelFits("4K 渲染增强"));
            check($"the editable cap shows localized Auto ({cap.Text})", cap.Text == "自动");
            check("the launcher switch does not change the game language or the settings file",
                model.LanguageIndex == 0 && File.ReadAllText(paths.SettingsFile) == unchanged);
            check("the explicit Chinese selection is stored", LauncherLocale.Load(data, "en-US"));
            model.Page = LauncherPage.GameFiles;
            await Layout();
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
            if (!model.CanEditGraphics)
            {
                check("a running game locks the enhancement controls",
                    GameLauncher.IsGameRunning() && !cap.IsEnabled && !play.Enhance4KSwitch.IsEnabled && !play.HighFrameRateSwitch.IsEnabled);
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
