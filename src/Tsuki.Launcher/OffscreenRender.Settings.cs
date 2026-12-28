using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Tsuki.App.Services;
using Tsuki.Launcher.Core;
using Tsuki.Launcher.Views;

namespace Tsuki.Launcher;

internal static partial class OffscreenRender
{
    // Setting the model directly misses the Selector -> binding -> ItemsSource feedback
    // that used to overflow the UI thread. Use realized WPF containers in an isolated profile.
    private static async Task SettingsControlsSelfTestAsync(LauncherPaths parent, Action<string, bool> check)
    {
        string data = Directory.CreateDirectory(Path.Combine(parent.DataDirectory, "controls-" + Guid.NewGuid().ToString("N"))).FullName;
        var paths = new LauncherPaths(data);
        File.WriteAllText(paths.SettingsFile,
            "fullscreen=on\nwindow=1920x1080\nlanguage=zc\nprompts=auto\nmonitor=0,0\nenhance_4k=on\nhigh_frame_rate=on\nframe_limit=160\n");
        MonitorEntry[] displays =
        [
            new(1, 0, 0, 3840, 2160, true, "UHD", 3840, 2100),
            new(2, -2560, 0, 2560, 1440, false, "QHD", 2560, 1392),
            new(3, 3840, 0, 1920, 1080, false, "FHD", 1920, 1040),
            new(4, 5760, 0, 1600, 900, false, "HD+", 1600, 860),
            new(5, 7360, 0, 1366, 768, false, "HD", 1366, 728),
        ];
        var model = new LauncherModel(paths, AppContext.BaseDirectory, Path.Combine(data, "absent"), localEdition: true)
        {
            MonitorSource = () => [.. displays.Select(m => m with { })],
            Page = LauncherPage.Display,
        };
        await model.RefreshAsync();
        var shell = new Shell { Animate = false, DataContext = model, Width = Width, Height = WindowHeight };
        using var source = new HwndSource(new HwndSourceParameters("SettingsControlsTest", Width, WindowHeight)
        {
            ParentWindow = MessageOnly,
            WindowStyle = 0,
        }) { RootVisual = shell };
        Task Layout() => LayoutAsync(shell, Width, WindowHeight);
        AppSettingsData Read() => AppSettings.Load(paths.SettingsFile);
        T Bound<T>(DependencyProperty property, string name) where T : FrameworkElement =>
            Find<T>(shell, c => c.GetBindingExpression(property)?.ParentBinding.Path.Path == name)
            ?? throw new InvalidOperationException($"Missing {name} binding on {model.Page}");
        CheckBox Toggle(string name) => Bound<CheckBox>(CheckBox.IsCheckedProperty, name);
        ListBox List(string name) => Bound<ListBox>(ListBox.SelectedItemProperty, name);
        static void Choose(ListBox list, int index)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(index) is not ListBoxItem row)
            {
                throw new InvalidOperationException($"Missing row {index} in {list.Name}");
            }

            row.SetCurrentValue(ListBoxItem.IsSelectedProperty, true);
        }

        bool initial = UiLanguage.Current.Chinese;
        try
        {
            await Layout();
            ListBox sizes = List(nameof(model.SelectedWindowSize));
            ListBox screens = List(nameof(model.SelectedMonitor));
            var note = Find<DisplayPage>(shell, _ => true)!.WindowSizeNote;
            var original = sizes.ItemsSource;
            int resets = 0, sizeChanges = 0;
            model.PropertyChanged += (_, args) =>
            {
                if (string.IsNullOrEmpty(args.PropertyName)) resets++;
                if (args.PropertyName == nameof(model.SelectedWindowSize)) sizeChanges++;
            };
            bool stable = sizes.Items.Count == 4 && sizes.SelectedIndex == 2 && ReferenceEquals(original, model.WindowSizes);
            check("WPF display bindings use one preset list and its actual selected item",
                stable && ReferenceEquals(sizes.SelectedItem, model.SelectedWindowSize));
            if (!stable)
            {
                return; // Never recurse through an unstable ItemsSource on a broken build.
            }

            var full = Toggle(nameof(model.Fullscreen));
            Choose(sizes, 1); // An already queued selection must not sneak through a fullscreen lock.
            await Layout();
            check("WPF fullscreen rejects a delayed window preset change on Display",
                full.IsChecked == true && !model.CanEditWindowSize && !sizes.IsEnabled
                && sizes.SelectedIndex == 2 && Read().WindowSize == (1920, 1080));
            full.SetCurrentValue(CheckBox.IsCheckedProperty, false);
            await Layout();
            check("WPF leaving fullscreen re-enables the preset without changing it",
                sizes.IsEnabled && sizes.SelectedIndex == 2 && Read().Fullscreen == false);
            sizeChanges = 0;
            for (int pass = 0; pass < 2; pass++)
            {
                shell.LanguageButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Layout();
                string expectedNote = UiLanguage.Current.Chinese
                    ? "仅影响窗口大小，与游戏内部渲染分辨率无关。全屏模式下不生效。"
                    : "Only affects window size. Does not change the internal rendering resolution. Has no effect in fullscreen mode.";
                bool sameNote = note.Text == expectedNote;
                int count = 0;
                foreach (int index in new[] { 1, 0, 2, 3, 0, 3, 1, 2, 1, 3, 2, 0, 1, 3 })
                {
                    var choice = (WindowSizeChoice)sizes.Items[index];
                    int before = sizeChanges;
                    Choose(sizes, index);
                    await Layout();
                    sameNote &= note.Text == expectedNote;
                    if (sizeChanges == before + 1 && resets == 0 && ReferenceEquals(original, sizes.ItemsSource)
                        && ReferenceEquals(choice, sizes.SelectedItem) && ReferenceEquals(choice, model.SelectedWindowSize)
                        && Read().WindowSize == (choice.Width, choice.Height))
                    {
                        count++;
                    }
                }

                check($"WPF {(UiLanguage.Current.Chinese ? "zh" : "en")} window hint stays fixed for all presets", sameNote);
                check($"WPF {(UiLanguage.Current.Chinese ? "zh" : "en")} window selection: one notification per edit, no list resets ({count}/14)", count == 14);
            }

            DateTime saved = File.GetLastWriteTimeUtc(paths.SettingsFile);
            ((ListBoxItem)sizes.ItemContainerGenerator.ContainerFromIndex(3)).SetCurrentValue(ListBoxItem.IsSelectedProperty, false);
            await Layout();
            check("WPF clearing a single-choice row keeps its saved selection",
                sizes.SelectedIndex == 3 && ReferenceEquals(model.SelectedWindowSize, sizes.SelectedItem));
            model.SelectedWindowSize = new WindowSizeChoice(2560, 1440);
            model.SelectedMonitor = model.SelectedMonitor;
            await Layout();
            check("WPF equal values do not rewrite settings", File.GetLastWriteTimeUtc(paths.SettingsFile) == saved && sizeChanges == 28 && resets == 0);
            using (File.Open(paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Choose(sizes, 1);
                await Layout();
                check($"WPF failed window edit restores the selected row and retains other settings (UI {sizes.SelectedIndex}, model {model.SelectedWindowSize?.Label}, fullscreen {model.Fullscreen}, language {model.LanguageIndex}, cap {model.FrameLimitText})",
                    sizes.SelectedIndex == 3 && sizes.IsEnabled && !model.Fullscreen && model.LanguageIndex == 2 && model.FrameLimitText == "160");
            }

            bool fits = true;
            using (File.Open(paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Choose(screens, 1);
                await Layout();
                check("WPF failed monitor switch restores the display and preset", screens.SelectedIndex == 0 &&
                    ReferenceEquals(model.SelectedMonitor, screens.SelectedItem) && sizes.SelectedIndex == 3 && sizes.Items.Count == 4);
            }

            foreach (int index in new[] { 1, 2, 3, 4, 2, 0 })
            {
                Choose(screens, index);
                await Layout();
                var stored = Read();
                fits &= screens.SelectedIndex == index && sizes.Items.Count == 4 - index
                    && sizes.SelectedIndex == (index == 0 ? 3 : -1) && ReferenceEquals(model.SelectedWindowSize, sizes.SelectedItem)
                    && stored.Monitor == new MonitorOrigin(displays[index].X, displays[index].Y)
                    && stored.WindowSize == (2560, 1440);
            }

            check("WPF changing monitors allows 0-4 presets and restores the stored size on return", fits && resets == 0);
            var screenList = screens.ItemsSource;
            var sizeList = sizes.ItemsSource;
            await model.RefreshAsync();
            await Layout();
            check("WPF rescanning the same monitors leaves both lists and selection intact",
                ReferenceEquals(screenList, screens.ItemsSource) && ReferenceEquals(sizeList, sizes.ItemsSource) && sizes.SelectedIndex == 3);

            full.SetCurrentValue(CheckBox.IsCheckedProperty, true);
            await Layout();
            var vsync = Toggle(nameof(model.VSync));
            string fullscreenNote = note.Text;
            using (File.Open(paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                full.SetCurrentValue(CheckBox.IsCheckedProperty, false);
                vsync.SetCurrentValue(CheckBox.IsCheckedProperty, false);
                await Layout();
                check("WPF failed fullscreen and sync changes keep the switches on",
                    full.IsChecked == true && vsync.IsChecked == true && model.Fullscreen && model.VSync && !sizes.IsEnabled);
            }

            full.SetCurrentValue(CheckBox.IsCheckedProperty, false);
            vsync.SetCurrentValue(CheckBox.IsCheckedProperty, false);
            await Layout();
            check("WPF fullscreen and sync remain independent from the window preset and enhancements",
                !model.Fullscreen && !model.VSync && Read().VSync == false && Read().Fullscreen == false
                && note.Text == fullscreenNote && sizes.IsEnabled && sizes.SelectedIndex == 3 && model.Enhance4K && model.HighFrameRate);

            bool updated = AppSettings.Update(paths.SettingsFile, s => s with
            {
                Monitor = new MonitorOrigin(-2560, 0), WindowWidth = 1920, WindowHeight = 1080, VSync = true, Fullscreen = true,
            });
            bool polled = await model.PollAchievementsAsync();
            await Layout();
            check($"WPF external settings select the right monitor, window preset and switches (wrote {updated}, polled {polled}, screen {screens.SelectedIndex}, count {sizes.Items.Count}, selected {sizes.SelectedIndex}, model {model.SelectedWindowSize?.Label}, fullscreen {full.IsChecked}, sync {vsync.IsChecked})",
                updated && polled && screens.SelectedIndex == 1 && sizes.Items.Count == 3 && sizes.SelectedIndex == 2
                && full.IsChecked == true && vsync.IsChecked == true && !sizes.IsEnabled);

            updated = AppSettings.Update(paths.SettingsFile, s => s with { WindowWidth = 1552, WindowHeight = 873 });
            polled = await model.PollAchievementsAsync();
            await Layout();
            check("WPF a custom size stays unselected without silently writing a preset",
                updated && polled && !sizes.IsEnabled && sizes.SelectedIndex == -1 && Read().WindowSize == (1552, 873));
            model.Page = LauncherPage.Play;
            await Layout();
            var picker = Find<PlayPage>(shell, _ => true)!.WindowSizePicker;
            string? Label() => (picker.Template.FindName("SizeValue", picker) as TextBlock)?.Text;
            check("WPF Play window picker shows a custom size while locked",
                !picker.IsEnabled && picker.SelectedIndex == -1 && Label() == "1552 × 873");
            model.Page = LauncherPage.Display;
            await Layout();
            full.SetCurrentValue(CheckBox.IsCheckedProperty, false);
            await Layout();
            Choose(sizes, 1);
            await Layout();
            check("WPF choosing a preset after a custom size still works", Read().WindowSize == (1600, 900) && sizes.SelectedIndex == 1);

            MonitorEntry[] attached = displays;
            displays = [attached[0]];
            await model.RefreshAsync();
            await Layout();
            check("WPF a missing secondary display uses the primary without losing its saved position",
                screens.Items.Count == 1 && screens.SelectedIndex == 0 && sizes.Items.Count == 4 && sizes.SelectedIndex == 1
                && Read().Monitor == new MonitorOrigin(-2560, 0));
            displays = attached;
            await model.RefreshAsync();
            await Layout();
            check("WPF reattaching the selected display restores its presets",
                screens.SelectedIndex == 1 && sizes.Items.Count == 3 && sizes.SelectedIndex == 1);
            displays = [attached[0], attached[1] with { WorkWidth = 1280, WorkHeight = 680 }];
            await model.RefreshAsync();
            await Layout();
            check("WPF a changed work area removes unavailable presets without discarding the size",
                screens.SelectedIndex == 1 && sizes.Items.Count == 0 && !sizes.IsEnabled && sizes.SelectedIndex == -1 && Read().WindowSize == (1600, 900));
            model.Page = LauncherPage.Play;
            await Layout();
            check("WPF Play window picker disables an empty list and shows the clamped size",
                !picker.IsEnabled && !picker.HasItems && Label() == model.WindowSizeLabel && Label() != "1600 × 900");
            displays = attached;
            await model.RefreshAsync();
            await Layout();
            check("WPF Play window picker restores its selection after a work area change",
                picker.IsEnabled && picker.Items.Count == 3 && picker.SelectedIndex == 1 && Label() == "1600 × 900");
            await QuickWindowSizeAsync(model, shell, Layout, Read, Label, () => sizeChanges, check);
            model.Page = LauncherPage.Display;
            await model.RefreshAsync();
            await Layout();
            check("WPF resizing the same display back restores the selected row",
                screens.SelectedIndex == 1 && sizes.Items.Count == 3 && sizes.SelectedIndex == 1
                && ReferenceEquals(sizes.SelectedItem, model.SelectedWindowSize));

            check("WPF Play fullscreen locks Display with the same preset",
                !sizes.IsEnabled && full.IsChecked == true && Read().Fullscreen == true);
            await OtherSelectorsAsync(model, shell, Layout, Choose, check);
        }
        finally
        {
            UiLanguage.Current.Apply(initial);
        }
    }

    private static async Task QuickWindowSizeAsync(LauncherModel model, Shell shell, Func<Task> layout,
        Func<AppSettingsData> read, Func<string?> label, Func<int> changes, Action<string, bool> check)
    {
        var play = Find<PlayPage>(shell, _ => true)!;
        var picker = play.WindowSizePicker;
        var source = picker.ItemsSource;
        // Lay out the actual popup content without creating a top-level window on the player's desktop.
        var menu = (System.Windows.Controls.Primitives.Popup)picker.Template.FindName("PART_Popup", picker);
        await LayoutAsync((FrameworkElement)menu.Child, (int)picker.ActualWidth, 152);
        int entries = 0;
        for (int i = 0; i < picker.Items.Count; i++)
        {
            var choice = (WindowSizeChoice)picker.Items[i];
            if (picker.ItemContainerGenerator.ContainerFromIndex(i) is ComboBoxItem item
                && Find<TextBlock>(item, text => text.Text == choice.Label) is { } row && row.ActualWidth > 0)
            {
                entries++;
            }
        }

        check($"WPF Play window menu uses size labels for every row ({entries}/{picker.Items.Count})",
            entries == 3 && !menu.IsOpen);
        string path = Path.Combine(model.DataDirectory, AppSettings.FileName);
        async Task Select(int index)
        {
            picker.SetCurrentValue(ComboBox.SelectedIndexProperty, index);
            await layout();
        }

        for (int pass = 0; pass < 2; pass++)
        {
            shell.LanguageButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await layout();
            int count = 0;
            foreach (int index in new[] { 2, 0, 1, 0, 2, 1 })
            {
                var choice = (WindowSizeChoice)picker.Items[index];
                int before = changes();
                await Select(index);
                if (changes() == before + 1 && ReferenceEquals(source, picker.ItemsSource)
                    && ReferenceEquals(choice, picker.SelectedItem) && ReferenceEquals(choice, model.SelectedWindowSize)
                    && label() == choice.Label && read().WindowSize == (choice.Width, choice.Height))
                {
                    count++;
                }
            }

            check($"WPF {(UiLanguage.Current.Chinese ? "zh" : "en")} Play window changes save once and update the label ({count}/6)", count == 6);
        }

        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await Select(0);
            check("WPF failed Play window edit restores the selection and label",
                picker.SelectedIndex == 1 && label() == "1600 × 900" && picker.IsEnabled);
        }

        await Select(2);
        model.Page = LauncherPage.Display;
        await layout();
        var presets = Find<DisplayPage>(shell, _ => true)!.SizePresets;
        check("WPF Display immediately reflects the Play window selection",
            presets.IsEnabled && presets.SelectedIndex == 2 && read().WindowSize == (1920, 1080));
        model.Page = LauncherPage.Play;
        await layout();
        play.FullscreenSwitch.SetCurrentValue(CheckBox.IsCheckedProperty, true);
        await Select(0);
        check("WPF Play window picker rejects stale selections in fullscreen",
            !picker.IsEnabled && !picker.IsDropDownOpen && picker.SelectedIndex == 2
            && label() == "1920 × 1080" && read().Fullscreen == true && read().WindowSize == (1920, 1080));
        play.FullscreenSwitch.SetCurrentValue(CheckBox.IsCheckedProperty, false);
        await layout();
        check("WPF Play window picker is editable again with its last value",
            picker.IsEnabled && picker.SelectedIndex == 2 && read().Fullscreen == false);
        await Select(1);
        play.FullscreenSwitch.SetCurrentValue(CheckBox.IsCheckedProperty, true);
        await layout();
    }

    private static async Task OtherSelectorsAsync(LauncherModel model, Shell shell, Func<Task> layout,
        Action<ListBox, int> choose, Action<string, bool> check)
    {
        async Task<T> Page<T>(LauncherPage page) where T : FrameworkElement
        {
            model.Page = page;
            await layout();
            return Find<T>(shell, _ => true) ?? throw new InvalidOperationException($"Missing {page} view");
        }

        string path = Path.Combine(model.DataDirectory, AppSettings.FileName);
        async Task CheckLockedList(ListBox list, int attempt, string name)
        {
            int expected = list.SelectedIndex;
            object prior = list.SelectedItem;
            using var held = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            choose(list, attempt);
            await layout();
            check($"WPF rejected {name} edit restores the row (index {list.SelectedIndex}, expected {expected})",
                ReferenceEquals(list.SelectedItem, prior) && list.SelectedIndex == expected
                && list.ItemContainerGenerator.ContainerFromIndex(expected) is ListBoxItem { IsSelected: true }
                && list.ItemContainerGenerator.ContainerFromIndex(attempt) is ListBoxItem { IsSelected: false });
        }

        var language = await Page<LanguagePage>(LauncherPage.Language);
        var languages = Find<ListBox>(language, _ => true)!;
        await CheckLockedList(languages, 1, "language");
        choose(languages, 0);
        await layout();
        var controls = await Page<ControlsPage>(LauncherPage.Controls);
        var prompts = Find<ListBox>(controls, _ => true)!;
        await CheckLockedList(prompts, 2, "prompt");
        choose(prompts, 3);
        await layout();
        var play = await Page<PlayPage>(LauncherPage.Play);
        check("WPF Play follows the language, prompts and fullscreen from other pages",
            model.LanguageIndex == 0 && play.LanguageOptions.SelectedIndex == 0 && model.PromptsIndex == 3
            && play.PromptOptions.SelectedIndex == 3 && play.FullscreenSwitch.IsChecked == true && !play.WindowSizePicker.IsEnabled);
        await CheckLockedList(play.LanguageOptions, 3, "quick language");
        await CheckLockedList(play.PromptOptions, 0, "quick prompt");
        choose(play.LanguageOptions, 2);
        choose(play.PromptOptions, 1);
        play.FullscreenSwitch.SetCurrentValue(CheckBox.IsCheckedProperty, false);
        await layout();
        await Page<LanguagePage>(LauncherPage.Language);
        bool languageOk = languages.SelectedIndex == 2;
        await Page<ControlsPage>(LauncherPage.Controls);
        bool promptsOk = prompts.SelectedIndex == 1;
        var display = await Page<DisplayPage>(LauncherPage.Display);
        var fullscreen = Find<CheckBox>(display, box =>
            box.GetBindingExpression(CheckBox.IsCheckedProperty)?.ParentBinding.Path.Path == nameof(model.Fullscreen))!;
        check("WPF quick settings flow back to the three cached pages", languageOk && promptsOk && fullscreen.IsChecked == false && display.SizePresets.IsEnabled);

        var achievements = await Page<AchievementsPage>(LauncherPage.Achievements);
        var tabs = Find<ListBox>(achievements, b => b.ItemsSource == model.AchievementTabs)!;
        choose(tabs, 1);
        await layout();
        choose(tabs, 2);
        await layout();
        var notice = Find<CheckBox>(achievements, box =>
            box.GetBindingExpression(CheckBox.IsCheckedProperty)?.ParentBinding.Path.Path == nameof(model.TrophyNotice))!;
        var sound = Find<CheckBox>(achievements, box =>
            box.GetBindingExpression(CheckBox.IsCheckedProperty)?.ParentBinding.Path.Path == nameof(model.TrophySound))!;
        notice.SetCurrentValue(CheckBox.IsCheckedProperty, true);
        sound.SetCurrentValue(CheckBox.IsCheckedProperty, true);
        await layout();
        check("WPF achievement tabs and both notification switches stay in sync",
            tabs.SelectedIndex == 2 && model.SelectedAchievementTab == model.AchievementTabs[2] && model.TrophyNotice && model.TrophySound);
        await model.AchievementPicturesSettledAsync();

        var help = await Page<HelpPage>(LauncherPage.Help);
        if (model.ProgramIconSwitchEnabled && !model.StampProgramIcons)
        {
            var icons = Find<CheckBox>(help, box =>
                box.GetBindingExpression(CheckBox.IsCheckedProperty)?.ParentBinding.Path.Path == nameof(model.ShowArcueidOnPrograms))!;
            icons.SetCurrentValue(CheckBox.IsCheckedProperty, true);
            await layout();
            bool enabled = model.ShowArcueidOnPrograms;
            icons.SetCurrentValue(CheckBox.IsCheckedProperty, false);
            await layout();
            check("WPF icon preference round trip with executable stamping disabled", enabled && !model.ShowArcueidOnPrograms);
        }

        var stored = AppSettings.Load(path);
        check("WPF unrelated edits keep the chosen window, monitor, 4K and cap",
            stored.WindowSize == (1600, 900) && stored.Monitor == new MonitorOrigin(-2560, 0)
            && stored.Enhance4K == true && stored.HighFrameRate == true && stored.FrameLimit == 160);
    }
}
