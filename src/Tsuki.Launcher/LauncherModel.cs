// The state behind every page of the launcher (package K17). The settings pages write settings.ini at once; nothing is applied until the game starts and reads it.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tsuki.App.Services;
using Tsuki.Engine.Contracts;
using Tsuki.Launcher.Core;
using Tsuki.Ui;

namespace Tsuki.Launcher;

/// <summary>A sidebar entry.</summary>
/// <param name="Page">The page it shows.</param>
/// <param name="Label">Its text.</param>
/// <param name="Glyph">Its icon: a character that Segoe Fluent Icons and Segoe MDL2 Assets both have (the theme's IconFont falls back to the second).</param>
public sealed record NavItem(LauncherPage Page, string Label, string Glyph);

/// <summary>A backup as the saves page lists it.</summary>
public sealed class BackupRow(BackupInfo info, ICommand restore)
{
    /// <summary>The backup.</summary>
    public BackupInfo Info { get; } = info;

    /// <summary>"27 Oct 2026, 15:30".</summary>
    public string Title { get; } = info.Created.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture);

    /// <summary>"12 save slots, 18.2 KB".</summary>
    public string Detail { get; } = info.Save.Error is not null ? "save.dat cannot be read" : $"{info.Save.Describe()}  ·  {GameFolderCheck.FormatSize(info.Bytes)}";

    /// <summary>Restores this backup (asks first).</summary>
    public ICommand Restore { get; } = restore;
}

/// <summary>A question the confirm overlay asks.</summary>
/// <param name="Title">The heading.</param>
/// <param name="Body">The explanation.</param>
/// <param name="ConfirmLabel">The text of the confirming button.</param>
/// <param name="Action">What happens on yes.</param>
public sealed record ConfirmRequest(string Title, string Body, string ConfirmLabel, Action Action);

/// <summary>Simple delegate command.</summary>
public sealed class RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null) : ICommand
{
    /// <inheritdoc/>
    public event EventHandler? CanExecuteChanged;

    /// <inheritdoc/>
    public bool CanExecute(object? parameter) => canExecute?.Invoke(parameter) ?? true;

    /// <inheritdoc/>
    public void Execute(object? parameter) => execute(parameter);

    /// <summary>Tells the buttons to ask again.</summary>
    public void Raise() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>The launcher's view model.</summary>
public sealed partial class LauncherModel : INotifyPropertyChanged
{
    private static readonly Language[] LanguageOrder = [Language.Ja, Language.En, Language.Zc, Language.Zt];

    private readonly LauncherPaths _paths;
    private readonly string _launcherDirectory;
    private readonly LauncherLog _log;
    private LauncherBuild? _build;

    /// <summary>The local launcher diagnostics.</summary>
    public LauncherLog Log => _log;

    /// <summary>Version and personal-icon marker for this copy.</summary>
    public LauncherBuild Build => _build ??= LauncherBuild.Of(typeof(LauncherModel).Assembly, _launcherDirectory);

    private string? _gameFolderOverride;
    private GameFolderInfo? _rejectedFolder;
    private int _folderRequest;
    private int _folderEdit;
    private bool _uncommittedFolder;
    private int _refreshRequest;
    private bool _choosingFolder;
    private readonly ProfileWatch _profileWatch;
    private LauncherProfile _profile;
    private bool _profileFollowing;
    private GameFolderInfo _folder = GameFolderCheck.NotSet;
    private string _folderText = string.Empty;
    private string? _appExe;
    private IReadOnlyList<string> _missingFfmpeg = [];
    private IReadOnlyList<string> _graphics = [];
    private IReadOnlyList<ReadyRow> _readyRows = [];
    private IReadOnlyList<MonitorEntry> _monitors = [];
    private (int Width, int Height)? _presetArea;
    private IReadOnlyList<WindowSizeChoice> _windowSizes = WindowSizeChoice.All;
    private bool _publishingProfile;
    private LauncherPage _page;
    private string _toast = string.Empty;
    private int _toastShown;
    private ConfirmRequest? _confirm;
    private Process? _process;
    private string? _shadImage;
    private string _folderMessage = string.Empty;
    private ImageSource? _heroArt;
    private ImageSource? _heroLogo;
    private string? _heroArtFolder;
    private bool _openingBanner;
    private string? _gameIconPath;
    private readonly ControllerList _controllers;
    private bool _portableBusy;
    private bool? _portableOverride;
    private bool _profileRestartRequired;

    /// <summary>Creates the model; call <see cref="RefreshAsync"/> to fill it.</summary>
    /// <param name="paths">The profile folder.</param>
    /// <param name="launcherDirectory">The folder of TsukiLauncher.exe (the game program is looked for there).</param>
    /// <param name="gameFolder">A game folder that replaces the remembered one (the <c>--game</c> option of the launcher; tests).</param>
    /// <param name="localEdition">Show the two port-specific choices in the original Play page.</param>
    public LauncherModel(LauncherPaths paths, string launcherDirectory, string? gameFolder = null, bool localEdition = false)
    {
        LocalEdition = localEdition;
        _paths = paths;
        _launcherDirectory = launcherDirectory;
        _gameFolderOverride = gameFolder;
        _profileWatch = new ProfileWatch(paths);
        ReadProfile();
        NavItems =
        [
            new(LauncherPage.Play, "Play", ""),
            new(LauncherPage.GameFiles, "Game files", ""),
            new(LauncherPage.Display, "Display", ""),
            new(LauncherPage.Language, "Language & sound", ""),
            new(LauncherPage.Controls, "Controls", ""),
            new(LauncherPage.Saves, "Saves", ""),
            new(LauncherPage.Achievements, LauncherTexts.AchievementsTitle, ""),    // FavoriteStar: Segoe Fluent Icons and Segoe MDL2 Assets both have it
            new(LauncherPage.Help, "Help & about", ""),
        ];
        FixCommand = new RelayCommand(p => { if (p is LauncherPage page) { Page = page; } });
        PlayCommand = new RelayCommand(_ => Play(), _ => !_choosingFolder && !GameRunning && !_portableBusy);
        BrowseCommand = new RelayCommand(_ => BrowseRequested?.Invoke());
        OpenGameFolderCommand = new RelayCommand(_ => OpenPath(Folder.Path), _ => Folder.State is not (FolderState.NotSet or FolderState.Missing));
        RecheckCommand = new RelayCommand(async _ => await RefreshAsync());
        OpenLogCommand = new RelayCommand(_ => OpenLog());
        OpenGuideCommand = new RelayCommand(_ => OpenGuide());
        OpenSavesFolderCommand = new RelayCommand(_ => OpenPath(EnsureDataDirectory()));
        OpenBackupsFolderCommand = new RelayCommand(_ => OpenPath(Directory.Exists(_paths.BackupsDirectory) ? _paths.BackupsDirectory : EnsureDataDirectory()));
        BackupNowCommand = new RelayCommand(_ => BackupNow(), _ => !GameRunning && !_portableBusy);
        PortableSavesCommand = new RelayCommand(async _ => await SetPortableSavesAsync(!PortableSaves), _ => !_choosingFolder && !_portableBusy && !_profileRestartRequired && !GameRunning);
        ImportCommand = new RelayCommand(_ => ImportRequested?.Invoke(), _ => !GameRunning && !_portableBusy);
        ImportFoundCommand = new RelayCommand(_ => AskImport(_shadImage!), _ => !GameRunning && !_portableBusy && _shadImage is not null);
        ConfirmYesCommand = new RelayCommand(_ => AnswerConfirm(true));
        ConfirmNoCommand = new RelayCommand(_ => AnswerConfirm(false));
        ApplyFolderCommand = new RelayCommand(_ => ApplyFolderText());
        ShortcutFolders = ShortcutFolders.ForUser();
        DesktopShortcutCommand = new RelayCommand(_ => AskShortcut(ShortcutKind.DesktopGame));
        DesktopLauncherShortcutCommand = new RelayCommand(_ => AskShortcut(ShortcutKind.DesktopLauncher));
        StartMenuShortcutsCommand = new RelayCommand(_ => AskShortcut(ShortcutKind.StartMenu));
        _log = LauncherLog.For(paths);
        _controllers = new ControllerList(Controllers.Connected, _log.Write);
        _controllers.Changed += () => Raise(nameof(ControllersText));
        _achievements = new AchievementsState(paths);
        AchievementTabs = [.. AchievementsState.Filters.Select(f => new AchievementTabView(f, _achievements.TabLabel(f)))];
        _pictures.Changed += OnAchievementIcon;
        ShowAchievements();
    }

    /// <inheritdoc/>
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised when the user asked to choose a folder (the window shows the dialog).</summary>
    public event Action? BrowseRequested;

    /// <summary>Raised when the user asked to import a save image from a file (the window shows the dialog).</summary>
    public event Action? ImportRequested;

    /// <summary>Raised when the game process started (the window minimises).</summary>
    public event Action? GameStarted;

    /// <summary>Raised when the game process ended, with its exit code.</summary>
    public event Action<int>? GameExited;

    // -- navigation ---------------------------------------------------------------------------------------------------

    /// <summary>The sidebar entries.</summary>
    public IReadOnlyList<NavItem> NavItems { get; }

    /// <summary>The page on show.</summary>
    public LauncherPage Page
    {
        get => _page;
        set
        {
            if (value == LauncherPage.Achievements && _page != value)
            {
                // v0.1.9: the pictures of its rows are made from the first time the page is shown, not at the launcher's start
                OpenAchievements();
            }

            if (Set(ref _page, value))
            {
                Raise(nameof(SelectedNav));
                Raise(nameof(EnterToPlay));
                RefreshDesktopShortcut();
            }
        }
    }

    /// <summary>The sidebar entry of <see cref="Page"/>.</summary>
    public NavItem SelectedNav
    {
        get => NavItems.First(n => n.Page == _page);
        set
        {
            if (value is not null)
            {
                Page = value.Page;
            }
        }
    }

    // -- the game folder ----------------------------------------------------------------------------------------------

    /// <summary>What is known about the game folder.</summary>
    public GameFolderInfo Folder
    {
        get => _folder;
        private set
        {
            _folder = value;
            PublishProfile();
        }
    }

    /// <summary>The path box of the Game files page.</summary>
    public string FolderText
    {
        get => _folderText;
        set
        {
            if (Set(ref _folderText, value))
            {
                // Text typed during a scan belongs to a new choice, even before Enter.
                _folderEdit++;
                _uncommittedFolder = true;
                _rejectedFolder = null;
                FolderMessage = string.Empty;
            }
        }
    }

    /// <summary>A sentence under the path box after the user chose or typed a folder.</summary>
    public string FolderMessage
    {
        get => Chinese && _rejectedFolder is { } rejected ? ChineseUi.Folder(rejected) + " 未更改原目录。"
            : Chinese && _gameFolderOverride is not null && _folderMessage.Length != 0
                ? $"当前会话将使用所选目录。无法写入 {_paths.GameDirFile}" : _folderMessage;
        private set => Set(ref _folderMessage, value);
    }

    /// <summary>True when the game can start.</summary>
    public bool CanPlay => ReadyCheck.CanPlay(_folder, _appExe, _missingFfmpeg);

    /// <summary>The ready-check rows.</summary>
    public IReadOnlyList<ReadyRow> ReadyRows => _readyRows;

    /// <summary>Leave the summary blank until the first check has results.</summary>
    public string ReadySummary => _readyRows.Count == 0 ? string.Empty
        : !Chinese ? LauncherTexts.ReadySummary(_readyRows)
        : ReadyAllGood ? "已就绪" : $"{_readyRows.Count(r => r.State == CheckState.Warning)} 项待处理";

    /// <summary>True when every ready-check row is fine.</summary>
    public bool ReadyAllGood => _readyRows.Count != 0 && _readyRows.All(r => r.State == CheckState.Ok);

    /// <summary>Reserve the banner's layout but show the actual shell background until the first result.</summary>
    public Visibility BannerVisibility => _openingBanner ? Visibility.Hidden : Visibility.Visible;

    /// <summary>The title art of the game on the banner; null until it is read (or without a game folder).</summary>
    public ImageSource? HeroArt => _heroArt;

    /// <summary>The game's own logo (with alpha) over the banner picture; null without art.</summary>
    public ImageSource? HeroLogo => _heroLogo;

    /// <summary>Visible while the game's own logo is the banner title.</summary>
    public Visibility LogoVisibility => _heroLogo is null ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Visible while the serif title is the banner title (no logo could be read).</summary>
    public Visibility TitleTextVisibility => !_openingBanner && _heroLogo is null ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Visible while the drawn moon is the banner.</summary>
    public Visibility FallbackVisibility => !_openingBanner && _heroArt is null ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The few keys of the Help page.</summary>
    public IReadOnlyList<KeyRow> EssentialKeys => KeyTable.Essentials;

    /// <summary>"Ready" or why not (package K25: a usable copy that is not the verified build says so).</summary>
    public string StatusText => Chinese ? ChineseUi.Folder(_folder) : LocalEdition && _folder.IsReady
        ? _folder.IsVerifiedBuild ? "Ready" : "Ready · not the verified build"
        : LauncherTexts.StatusText(_folder);

    /// <summary>What the dump is, in words (package K25): "known build: CUSA47999 01.01 (official 1.01 update eboot)", with the update folder when there is one.</summary>
    public string BuildDetail => Chinese ? ChineseUi.Build(_folder) : LocalEdition ? _folder.BuildName ?? "Unknown" : LauncherTexts.BuildDetail(_folder);

    /// <summary>The languages the data carries, in words (package K25): "日本語, English, 简体中文, 繁體中文".</summary>
    public string LanguagesDetail => LauncherTexts.LanguagesDetail(_folder);

    /// <summary>Whether a language tile is shown: the data carries the language, or no folder is ready yet (package K25).</summary>
    public Visibility LanguageVisibility(Language language) => !_folder.IsReady || _folder.LanguageList.Contains(language) ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The Japanese tile.</summary>
    public Visibility JaVisibility => LanguageVisibility(Language.Ja);

    /// <summary>The English tile.</summary>
    public Visibility EnVisibility => LanguageVisibility(Language.En);

    /// <summary>The Simplified Chinese tile.</summary>
    public Visibility ZcVisibility => LanguageVisibility(Language.Zc);

    /// <summary>The Traditional Chinese tile.</summary>
    public Visibility ZtVisibility => LanguageVisibility(Language.Zt);

    /// <summary>"CUSA47999, version 01.01".</summary>
    public string TitleText => Chinese ? ChineseUi.Title(_folder) : LauncherTexts.TitleText(_folder);

    /// <summary>"120 of 120 passed".</summary>
    public string ChecksText => Chinese
        ? _folder.ChecksTotal == 0 ? "未执行" : $"{_folder.ChecksPassed} / {_folder.ChecksTotal} 项通过"
        : LauncherTexts.ChecksText(_folder);

    /// <summary>"20 archives and data files, 134 movies".</summary>
    public string ContentsText => Chinese
        ? _folder.ChecksTotal == 0 ? "未知" : $"{_folder.Archives} 个数据包和数据文件，{_folder.Movies} 个视频"
        : LauncherTexts.ContentsText(_folder);

    /// <summary>The connected controllers, in words.</summary>
    public string ControllersText => _controllers.Names.Count == 0 ? "No controller detected" : string.Join("\n", _controllers.Names.Select(c => "•  " + c));

    /// <summary>"CUSA47999 · game version 01.01" (a folder that is set but incomplete says "version unknown", not "not set"; package R1).</summary>
    public string GameChip => Chinese ? ChineseUi.Chip(_folder) : LauncherTexts.GameChip(_folder);

    /// <summary>The launcher's own version.</summary>
    public string LauncherVersion => LocalEdition && Chinese ? $"启动器 {Build.Version.Tag} · 增强版 1.0.9"
        : LauncherTexts.LauncherVersion(typeof(LauncherModel).Assembly) + (LocalEdition ? " · Enhanced 1.0.9" : string.Empty);

    /// <summary>"46.3 GB".</summary>
    public string FolderSize => LauncherTexts.FolderSize(_folder);

    /// <summary>The adapter name for the Display page.</summary>
    public string GraphicsName => _graphics.Count > 0 ? string.Join(", ", _graphics) : "not detected";

    // -- settings -----------------------------------------------------------------------------------------------------

    /// <summary>The language of the next start as an index into ja, en, zc, zt.</summary>
    public int LanguageIndex
    {
        get => Math.Max(0, Array.IndexOf(LanguageOrder, _profile.Language));
        set
        {
            if (value is >= 0 and < 4)
            {
                UpdateSettings(s => s with { GameLanguage = LanguageOrder[value] });
            }
        }
    }

    /// <summary>Borderless fullscreen at the next start.</summary>
    public bool Fullscreen
    {
        get => _profile.Fullscreen;
        set => UpdateSettings(s => s with { Fullscreen = value });
    }

    /// <summary>VSync.</summary>
    public bool VSync
    {
        get => _profile.VSync;
        set => UpdateSettings(s => s with { VSync = value });
    }

    /// <summary>The button prompts as an index into auto, keyboard, playstation, xbox.</summary>
    public int PromptsIndex
    {
        get => (int)_profile.Settings.Prompts;
        set
        {
            if (value is >= 0 and < 4)
            {
                UpdateSettings(s => s with { Prompts = (PromptSetting)value });
            }
        }
    }

    /// <summary>The window size presets shared by Play and Display: the ones that fit the work area of the chosen monitor (every preset while no monitor is known); package K19.</summary>
    public IReadOnlyList<WindowSizeChoice> WindowSizes
    {
        get
        {
            // WPF resets the Selector when ItemsSource changes by reference. Its two-way
            // SelectedItem binding can otherwise write back while the original click is still on the stack.
            var area = SelectedMonitor?.WorkArea;
            if (area != _presetArea)
            {
                _presetArea = area;
                var presets = area is { } size ? WindowSizeChoice.For(size) : WindowSizeChoice.All;
                if (!_windowSizes.SequenceEqual(presets))
                {
                    _windowSizes = presets;
                }
            }

            return _windowSizes;
        }
    }

    /// <summary>The windowed preset is kept for the next switch back from borderless fullscreen.</summary>
    public bool CanEditWindowSize => !Fullscreen && !_portableBusy && !_profileRestartRequired && WindowSizes.Count != 0;

    /// <summary>Also show the effective size when a custom or clamped window has no matching preset.</summary>
    public string WindowSizeLabel
    {
        get
        {
            (int w, int h) = _profile.EffectiveWindowSize(SelectedMonitor?.WorkArea);
            return $"{w} × {h}";
        }
    }

    /// <summary>The preset in use, or null for a size that is none of the offered ones (a size the player dragged the window to, or one too big for the monitor, which the game clamps).</summary>
    public WindowSizeChoice? SelectedWindowSize
    {
        get
        {
            (int w, int h) = _profile.WindowSize;
            return WindowSizes.FirstOrDefault(c => c.Width == w && c.Height == h);
        }
        set
        {
            if (value is null || _publishingProfile)
            {
                return;
            }

            // A popup or a delayed selection can outlive a change of mode or monitor.
            if (!CanEditWindowSize || !WindowSizes.Contains(value))
            {
                RestoreSetting(nameof(SelectedWindowSize));
                return;
            }

            UpdateSettings(s => s with { WindowWidth = value.Width, WindowHeight = value.Height });
        }
    }

    /// <summary>The attached monitors.</summary>
    public IReadOnlyList<MonitorEntry> Monitors => _monitors;

    /// <summary>The offscreen checks can supply different desktop layouts without changing Windows settings.</summary>
    internal Func<IReadOnlyList<MonitorEntry>> MonitorSource { get; init; } = SystemInfo.Monitors;

    /// <summary>The monitor to open on (the primary one when the file names none that is attached).</summary>
    public MonitorEntry? SelectedMonitor
    {
        get => _profile.Settings.Monitor is { } m
            ? _monitors.FirstOrDefault(x => x.X == m.X && x.Y == m.Y) ?? _monitors.FirstOrDefault(x => x.Primary)
            : _monitors.FirstOrDefault(x => x.Primary);
        set
        {
            if (value is not null)
            {
                UpdateSettings(s => s with { Monitor = new MonitorOrigin(value.X, value.Y) });
            }
        }
    }

    /// <summary>The key table.</summary>
    public IReadOnlyList<KeyRow> Keys => KeyTable.Rows;

    // -- saves --------------------------------------------------------------------------------------------------------

    /// <summary>What save.dat holds.</summary>
    public SaveSummary Saves => _profile.Saves;

    /// <summary>The sentence under "Save data".</summary>
    public string SaveText => Chinese
        ? ChineseUi.Save(_profile.Saves) + (_profile.Saves.LastWrite is { } date ? $"  ·  最后修改于 {date:yyyy-MM-dd HH:mm}" : string.Empty)
        : _profile.Saves.Describe() + (_profile.Saves.LastWrite is { } t ? $"  ·  last changed {t.ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture)}" : string.Empty);

    /// <summary>The save folder, shown in short.</summary>
    public string DataDirectory => _paths.DataDirectory;

    /// <summary>Whether the next launcher start uses the portable folder.</summary>
    public bool PortableSaves => _portableOverride ?? PortableProfile.InUse(_paths, _launcherDirectory);

    /// <summary>The portable switch is available on Windows.</summary>
    public bool PortableSavesAvailable => true;

    /// <summary>Copies the current profile in the requested direction and verifies it.</summary>
    public ICommand PortableSavesCommand { get; }

    /// <summary>The backups, newest first.</summary>
    public ObservableCollection<BackupRow> Backups { get; } = [];

    /// <summary>True when there are no backups.</summary>
    public bool NoBackups => Backups.Count == 0;

    /// <summary>A found shadPS4 image, or null.</summary>
    public string? ShadImage => _shadImage;

    /// <summary>True when a shadPS4 image was found.</summary>
    public bool HasShadImage => _shadImage is not null;

    // -- overlays and state -------------------------------------------------------------------------------------------

    /// <summary>The message at the bottom (empty: none).</summary>
    public string Toast
    {
        get => _toast;
        private set
        {
            if (Set(ref _toast, value))
            {
                Raise(nameof(ToastVisible));
            }
        }
    }

    /// <summary>True while a message is shown.</summary>
    public bool ToastVisible => _toast.Length > 0;

    /// <summary>The pending question, or null.</summary>
    public ConfirmRequest? Confirm
    {
        get => _confirm;
        private set
        {
            if (Set(ref _confirm, value))
            {
                Raise(nameof(ConfirmVisible));
                Raise(nameof(OverlayVisible));
            }
        }
    }

    /// <summary>True while a question is shown.</summary>
    public bool ConfirmVisible => _confirm is not null;

    /// <summary>True while the question or the update overlay is up: the content behind takes no keys (package K40 added the second overlay).</summary>
    public bool OverlayVisible => ConfirmVisible;

    /// <summary>True while the game process runs.</summary>
    public bool GameRunning => _process is { HasExited: false };

    /// <summary>The text of the big button.</summary>
    public string PlayLabel => GameRunning || _graphicsLocked ? "RUNNING" : "PLAY";

    // -- commands -----------------------------------------------------------------------------------------------------

    /// <summary>Opens the page in <c>CommandParameter</c>.</summary>
    public ICommand FixCommand { get; }

    /// <summary>Starts the game.</summary>
    public ICommand PlayCommand { get; }

    /// <summary>Asks for a folder.</summary>
    public ICommand BrowseCommand { get; }

    /// <summary>Opens the game folder in Explorer.</summary>
    public ICommand OpenGameFolderCommand { get; }

    /// <summary>Checks the folder again.</summary>
    public ICommand RecheckCommand { get; }

    /// <summary>Opens the log.</summary>
    public ICommand OpenLogCommand { get; }

    /// <summary>Opens the player's setup guide, <c>SETUP_GUIDE.txt</c> next to the launcher (package K29).</summary>
    public ICommand OpenGuideCommand { get; }

    /// <summary>The setup guide next to the launcher, or null when the folder has none (a development output without it).</summary>
    public string? SetupGuidePath => GameLauncher.FindSetupGuide(AppContext.BaseDirectory);

    /// <summary>Opens the save folder.</summary>
    public ICommand OpenSavesFolderCommand { get; }

    /// <summary>Opens the backup folder.</summary>
    public ICommand OpenBackupsFolderCommand { get; }

    /// <summary>Backs up save.dat and settings.ini.</summary>
    public ICommand BackupNowCommand { get; }

    /// <summary>Asks for a PS4 image file.</summary>
    public ICommand ImportCommand { get; }

    /// <summary>Imports the image that was found under shadPS4.</summary>
    public ICommand ImportFoundCommand { get; }

    /// <summary>Answers the question yes.</summary>
    public ICommand ConfirmYesCommand { get; }

    /// <summary>Answers the question no.</summary>
    public ICommand ConfirmNoCommand { get; }

    /// <summary>Applies the path box.</summary>
    public ICommand ApplyFolderCommand { get; }

    /// <summary>Creates Tsukihime.lnk on the desktop (asks before replacing one); package K20.</summary>
    public ICommand DesktopShortcutCommand { get; }

    /// <summary>Creates Tsukihime Launcher.lnk on the desktop.</summary>
    public ICommand DesktopLauncherShortcutCommand { get; }

    /// <summary>Creates both shortcuts in Start menu > Programs > Tsukihime.</summary>
    public ICommand StartMenuShortcutsCommand { get; }

    /// <summary>Where the shortcuts go: the user's desktop and Start menu, or a temporary folder in the tests and the self-test (never the real desktop there).</summary>
    public ShortcutFolders ShortcutFolders { get; set; }

    /// <summary>The game program the shortcuts point at (null until the refresh found it).</summary>
    public string? GameExe => _appExe;

    /// <summary>The launcher program next to the game, or null in a development build of the game alone.</summary>
    public string? LauncherExe => GameLauncher.FindLauncher(_launcherDirectory);

    /// <summary>The Play footer offers to replace an existing game link, with confirmation.</summary>
    public bool HasDesktopShortcut => File.Exists(Path.Combine(ShortcutFolders.Desktop, Shortcuts.GameLinkName));

    // Explorer may have moved or removed the link while the launcher was in the background.
    internal void RefreshDesktopShortcut()
    {
        if (Page == LauncherPage.Play)
        {
            Raise(nameof(HasDesktopShortcut));
        }
    }

    // -- refresh ------------------------------------------------------------------------------------------------------

    internal Func<string, (BitmapSource? Background, BitmapSource? Logo)> BannerSource { get; init; } = LauncherArt.LoadHero;

    // Called once before constructing the views. Show the shell immediately, even on a slow drive.
    internal async Task StartWindowAsync()
    {
        _openingBanner = true;
        Task refresh = RefreshAsync();
        int request = _refreshRequest;
        try
        {
            await refresh;
        }
        catch (Exception error)
        {
            // The initial scan has no caller to retry it yet. Leave the folder controls usable.
            if (request == _refreshRequest && _openingBanner)
            {
                SetBanner(null, null, null);
            }

            _log.Write($"startup refresh: {error}");
        }
    }

    /// <summary>Reads everything again: the profile, the game folder (on a worker thread), the machine.</summary>
    public Task RefreshAsync() => RefreshFolderAsync(null);

    private async Task RefreshFolderAsync(GameFolderInfo? inspected)
    {
        int request = ++_refreshRequest;
        bool opening = _openingBanner;
        // The constructor has just read the profile, including the save summary and write probe.
        if (!opening || request != 1)
        {
            ReadProfile();
        }

        string? selected = _gameFolderOverride;
        string appDir = _launcherDirectory;

        // v0.1.9 (FIXES D12 P-1): the controller list is read beside the refresh, as a task of its own from here on. It never decides when the game folder is
        // shown, and nothing it does (a device that is slow to name itself or never does, an exception) can cost more than the names on the Controls page
        Task controllers = _controllers.ReadAsync();
        var (remembered, folder, graphics, monitors, shad, banner) = await Task.Run(() =>
        {
            string? remembered = selected ?? _paths.ReadGameDirectory() ?? Environment.GetEnvironmentVariable("TSUKI_GAME_DIR")
                ?? (LocalEdition && Directory.Exists(Path.Combine(appDir, "Game")) ? "Game" : null);
            GameFolderInfo info = inspected ?? GameFolderCheck.Inspect(remembered);
            // Start decoding as soon as validation succeeds. Return the task, not its result:
            // the display controls and Play button must not wait for the title sheets.
            var art = opening && info is { IsReady: true, Path: { } path } ? Task.Run(() => ReadBanner(path)) : null;
            return (remembered, info, SystemInfo.VideoAdapters(), MonitorSource(),
                SaveTools.FindShadPs4Image(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)), art);
        });
        if (request != _refreshRequest)
        {
            return;
        }

        _graphics = graphics;
        if (!_monitors.SequenceEqual(monitors))
        {
            _monitors = monitors;
        }
        _shadImage = shad;
        _appExe = GameLauncher.FindApp(appDir);
        _missingFfmpeg = _appExe is null ? [] : GameLauncher.MissingFfmpegDlls(Path.GetDirectoryName(_appExe)!);
        if (!_uncommittedFolder && (_folderText.Length == 0 || remembered is not null))
        {
            _folderText = remembered ?? folder.Path ?? string.Empty;
        }

        _folder = folder;
        RefreshGraphics();
        RebuildDerived();
        Folder = folder;
        if (_rejectedFolder is null && _gameFolderOverride is null)
        {
            FolderMessage = string.Empty;
        }

        // The backup list, achievements and icon can also finish independently of the artwork.
        Task reveal = opening ? RevealBannerAsync(request, folder, banner) : Task.CompletedTask;
        ReloadBackups();
        await LoadAchievementsAsync();
        if (request != _refreshRequest)
        {
            return;
        }

        if (!opening)
        {
            await LoadHeroAsync();
        }

        await LoadGameIconAsync();
        await reveal;

        // on a normal PC the names are there long before; a list that takes longer than the short wait is shown when it comes
        await _controllers.WaitBrieflyAsync(controllers);
    }

    /// <summary>
    /// The Arcueid icon of a ready game folder (package K23): <c>icons\tsukihime.ico</c> in the profile folder, built from the player's files on a worker thread when it
    /// is missing or was made from another folder; null while the folder is not ready or the picture is not there (the window and the shortcuts keep the crescent).
    /// </summary>
    public string? GameIconPath
    {
        get => _gameIconPath;
        private set => Set(ref _gameIconPath, value);
    }

    /// <summary>
    /// Builds or finds the cached Arcueid icon for the current folder (see <see cref="GameIconPath"/>); then, in the window, the program icons follow it (package
    /// K43: <see cref="StampIconsAsync"/>, started and not waited for, so the window and PLAY never wait on it).
    /// </summary>
    public async Task LoadGameIconAsync()
    {
        if (!_folder.IsReady || _folder.Path is null)
        {
            GameIconPath = null;
        }
        else
        {
            string folder = _folder.Path;
            string data = _paths.DataDirectory;
            string? icon = await Task.Run(() => Tsuki.Data.Icons.FaceIconCache.Ensure(data, folder, () => Tsuki.Data.GameFolderSource.Open(folder)));
            if (_folder.Path != folder || !_folder.IsReady)
            {
                return;
            }

            GameIconPath = icon;
        }

        if (StampProgramIcons && (!LocalEdition || _profile.Settings.ArcueidIcon.HasValue))
        {
            _ = StampIconsAsync("the game folder was read");
        }
    }

    private async Task RevealBannerAsync(int request, GameFolderInfo folder,
        Task<(BitmapSource? Background, BitmapSource? Logo)>? banner)
    {
        var images = banner is null ? default : await banner;
        // A warm disk can beat the first WPF layout. Give rendering and input priority
        // over attaching the two large bitmaps. No timer or minimum display interval.
        await Dispatcher.Yield(DispatcherPriority.Background);
        if (request == _refreshRequest && _openingBanner)
        {
            SetBanner(folder.IsReady ? folder.Path : null, images.Background, images.Logo);
        }
    }

    // An optional picture can fail even after a successful folder check. Observe failures
    // on the worker itself, including work superseded by a different folder selection.
    private (BitmapSource? Background, BitmapSource? Logo) ReadBanner(string folder)
    {
        try
        {
            return BannerSource(folder);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _log.Write($"title art: {error}");
            return default;
        }
    }

    /// <summary>Reads the banner art of a ready game folder (once per folder) on a worker thread.</summary>
    public async Task LoadHeroAsync()
    {
        if (!_folder.IsReady || _folder.Path is null)
        {
            SetBanner(null, null, null);
            return;
        }

        if (_heroArt is not null && _heroArtFolder == _folder.Path)
        {
            return;
        }

        string folder = _folder.Path;
        int request = _refreshRequest;
        (BitmapSource? art, BitmapSource? logo) = await Task.Run(() => ReadBanner(folder));
        if (request != _refreshRequest || _folder.Path != folder || !_folder.IsReady)
        {
            return;
        }

        SetBanner(folder, art, logo);
    }

    // Reveal once, after both sources and their fallback choices have been published.
    private void SetBanner(string? folder, BitmapSource? art, BitmapSource? logo)
    {
        bool opening = _openingBanner;
        _openingBanner = false;
        _heroArtFolder = folder;
        _heroArt = art;
        _heroLogo = logo;
        Raise(nameof(HeroArt));
        Raise(nameof(HeroLogo));
        Raise(nameof(LogoVisibility));
        Raise(nameof(TitleTextVisibility));
        Raise(nameof(FallbackVisibility));
        if (opening)
        {
            Raise(nameof(BannerVisibility));
        }
    }

    private void RebuildDerived()
    {
        _readyRows = ReadyCheck.Build(_folder, _appExe, _missingFfmpeg, _graphics, _profile.Saves);
        if (Chinese)
        {
            _readyRows = [.. _readyRows.Select(row => ChineseUi.Localize(row, _folder, _appExe, _missingFfmpeg, _graphics, _profile.Saves))];
        }
    }

    private void ReloadBackups()
    {
        Backups.Clear();
        foreach (BackupInfo b in SaveTools.List(_paths))
        {
            Backups.Add(new BackupRow(b, new RelayCommand(_ => AskRestore(b), _ => !GameRunning && !_portableBusy)));
        }

        Raise(nameof(NoBackups));
    }

    /// <summary>True (and a toast) while a portable switch copies the profile, or after one until the launcher reopens: nothing else may change a profile then.</summary>
    private bool ProfileChangeRefused()
    {
        if (_portableBusy)
        {
            ShowToast(LauncherTexts.PortableCopyRunning);
            return true;
        }

        if (!_profileRestartRequired)
        {
            return false;
        }

        ShowToast("Close and reopen the launcher before using the profile you just copied.");
        return true;
    }

    private void UpdateSettings(Func<AppSettingsData, AppSettingsData> change, [CallerMemberName] string property = "")
    {
        // Ignore binding feedback. An explicit choice still differs from an absent setting.
        if (_publishingProfile || change(_profile.Settings) == _profile.Settings)
        {
            return;
        }

        if (ProfileChangeRefused() || !TryUpdateSettings(change))
        {
            RestoreSetting(property);
            return;
        }

        LauncherProfile before = _profile;
        ReadProfile();
        PublishProfile(before);
    }

    // WPF ignores a synchronous reset inside its own setter. Refresh from the last
    // good profile once the binding finishes, including when the file is locked.
    private void RestoreSetting(string property) =>
        _ = System.Windows.Application.Current?.Dispatcher.InvokeAsync(() => Raise(property),
            DispatcherPriority.DataBind);

    private bool TryUpdateSettings(Func<AppSettingsData, AppSettingsData> change)
    {
        try
        {
            EnsureDataDirectory();
            if (AppSettings.Update(_paths.SettingsFile, change))
            {
                return true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _log.Write(e.Message);
        }

        ShowToast(Chinese ? "无法保存 settings.ini，已保留原设置。" : "Could not save settings.ini. The previous setting was kept.");
        return false;
    }

    /// <summary>
    /// Reads the whole profile (settings.ini, save.dat and the probe of the folder), and tells the poll's watch, which counts the changes made behind the
    /// launcher from here. The files are looked at before they are read, so a write during the reading is seen by the next poll.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(_profile))]
    private void ReadProfile()
    {
        ProfileLook look = _profileWatch.Look();
        _profile = LauncherProfile.Read(_paths);
        _profileWatch.Took(look);
    }

    /// <summary>How often the poll found settings.ini changed by somebody else (the game) and read it (the self-test).</summary>
    public int SettingsReadings => _profileWatch.SettingsReadings;

    /// <summary>How often the poll found save.dat changed by somebody else (the game) and read its summary (the self-test).</summary>
    public int SaveReadings => _profileWatch.SaveReadings;

    /// <summary>
    /// The poll's look at the files the settings pages show (two file lookups): the game writes settings.ini (trophy_notice and trophy_sound from its Config; at
    /// its start it takes the launcher's language and window mode out of it) and save.dat (where that language and window mode then live) while the launcher is
    /// open, and the launcher would otherwise show what they said when it last read them. What changed is read on a worker thread (settings.ini alone, and
    /// save.dat's summary; never through LauncherProfile, whose reading writes a probe file), and the pages that show it follow. A file that could not be read
    /// just now leaves them as they are and is read at the next poll. One look at a time: a poll that finds one under way leaves it to that one.
    /// </summary>
    /// <returns>True when the pages show something new.</returns>
    private async Task<bool> FollowProfileAsync()
    {
        if (_profileFollowing || !_profileWatch.Due(out ProfilePoll poll))
        {
            return false;
        }

        _profileFollowing = true;
        try
        {
            LauncherPaths paths = _paths;
            ProfileReading reading = await Task.Run(() => ProfileWatch.Take(paths, poll));
            if (_profileWatch.Apply(reading, _profile) is not { } profile)
            {
                return false;
            }

            LauncherProfile before = _profile;
            _profile = profile;
            PublishProfile(before);
            return true;
        }
        finally
        {
            _profileFollowing = false;
        }
    }

    // A user edit and a change made by the game must update the same controls in the same order.
    // Only a full scan or save import needs a global notification. Never hold this flag across an await.
    private void PublishProfile(LauncherProfile? before = null)
    {
        bool wasPublishing = _publishingProfile;
        _publishingProfile = true;
        try
        {
            if (before is null)
            {
                Raise(null);
                return;
            }

            var old = before.Settings;
            var now = _profile.Settings;
            bool monitor = old.Monitor != now.Monitor;
            bool size = before.WindowSize != _profile.WindowSize;
            bool language = before.Language != _profile.Language;
            bool fullscreen = before.Fullscreen != _profile.Fullscreen;
            if (monitor)
            {
                Raise(nameof(SelectedMonitor));
                // Rebind the available choices before restoring the requested size, which
                // may now fit again even if it was absent on the previous monitor.
                Raise(nameof(WindowSizes));
            }

            if (size || monitor)
            {
                Raise(nameof(SelectedWindowSize));
                Raise(nameof(WindowSizeLabel));
            }

            if (fullscreen || monitor)
            {
                Raise(nameof(CanEditWindowSize));
            }

            if (language)
            {
                Raise(nameof(LanguageIndex));
            }

            if (fullscreen)
            {
                Raise(nameof(Fullscreen));
            }

            if (before.VSync != _profile.VSync)
            {
                Raise(nameof(VSync));
            }

            if (old.Prompts != now.Prompts)
            {
                Raise(nameof(PromptsIndex));
            }

            if (old.TrophyNotice != now.TrophyNotice)
            {
                Raise(nameof(TrophyNotice));
            }

            if (old.TrophySound != now.TrophySound)
            {
                Raise(nameof(TrophySound));
            }

            if (old.ArcueidIcon != now.ArcueidIcon)
            {
                Raise(nameof(ShowArcueidOnPrograms));
            }

            if (monitor || old.Enhance4K != now.Enhance4K || old.HighFrameRate != now.HighFrameRate || old.FrameLimit != now.FrameLimit)
            {
                RefreshGraphics();
            }

            if (_profile.Saves != before.Saves)
            {
                RebuildDerived();
                Raise(nameof(Saves));
                Raise(nameof(SaveText));
                Raise(nameof(ReadyRows));
                Raise(nameof(ReadySummary));
                Raise(nameof(ReadyAllGood));
            }
        }
        finally
        {
            _publishingProfile = wasPublishing;
        }
    }

    // -- game folder --------------------------------------------------------------------------------------------------

    /// <summary>Takes the folder the user chose or typed: checks it and, when it holds the game, remembers it for the game and the launcher.</summary>
    public async Task SetGameFolderAsync(string path, bool picker = false)
    {
        if (ProfileChangeRefused())
        {
            return;
        }

        int request = ++_folderRequest;
        int edit = _folderEdit;
        _choosingFolder = true;
        RaiseProfileCommands();
        try
        {
            // Inspect away from the dispatcher. A superseded scan never writes game_dir.txt.
            var info = await Task.Run(() => GameFolderCheck.Inspect(path));
            if (request != _folderRequest || edit != _folderEdit || ProfileChangeRefused())
            {
                return;
            }

            LauncherFolderChoice choice = LauncherFolderChoice.Apply(_paths, path, picker, info);
            _rejectedFolder = choice.RejectedFolder;
            _uncommittedFolder = !choice.Accepted;
            _folderText = choice.DisplayPath;
            Raise(nameof(FolderText));
            if (!choice.Accepted)
            {
                FolderMessage = choice.Message;
                return;
            }

            // If the write failed, keep the selected directory for this session instead of launching the old game.
            _gameFolderOverride = choice.Saved ? null : choice.DisplayPath;
            FolderMessage = choice.Saved ? string.Empty : choice.Message;
            await RefreshFolderAsync(info);
        }
        finally
        {
            if (request == _folderRequest)
            {
                _choosingFolder = false;
                RaiseProfileCommands();
            }
        }
    }

    private async void ApplyFolderText()
    {
        await SetGameFolderAsync(_folderText);
    }

    // -- play ---------------------------------------------------------------------------------------------------------

    private void Play()
    {
        if (ProfileChangeRefused())
        {
            return;
        }

        if (_choosingFolder)
        {
            return;
        }

        if (!CanPlay)
        {
            Page = !_folder.IsReady ? LauncherPage.GameFiles : LauncherPage.Help;
            ShowToast(LauncherTexts.CannotPlay(_folder));
            return;
        }

        if (GameLauncher.IsGameRunning())
        {
            // started by hand, or by another launcher: a second copy would die on the shared log file or overwrite the first one's save.dat at quit (package R1)
            ShowToast(LauncherTexts.GameAlreadyRunning);
            return;
        }

        try
        {
            LaunchPlan plan = GameLauncher.Plan(_appExe!, _folder.Path!, _paths, Fullscreen);
            lock (ExeIconStamp.SwapGate)
            {
                // package K43: never in the moment a stamp of the program icons has renamed Tsukihime.exe and not yet moved the new one in (microseconds)
                _process = GameLauncher.Start(plan, _paths);
            }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            ShowToast(Chinese ? $"无法启动游戏：{e.Message}" : LauncherTexts.GameNotStarted(e.Message));
            return;
        }

        var started = _process;
        started.Exited += (_, _) =>
        {
            int code = started.ExitCode;
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => OnGameExited(code));
        };
        started.EnableRaisingEvents = true;
        RefreshGraphics();
        Raise(nameof(GameRunning));
        Raise(nameof(PlayLabel));
        (PlayCommand as RelayCommand)?.Raise();
        ((RelayCommand)PortableSavesCommand).Raise();
        GameStarted?.Invoke();
    }

    private async void OnGameExited(int code)
    {
        _process = null;
        Raise(nameof(GameRunning));
        Raise(nameof(PlayLabel));
        (PlayCommand as RelayCommand)?.Raise();
        ((RelayCommand)PortableSavesCommand).Raise();
        try
        {
            await RefreshAsync();
        }
        finally
        {
            // v0.1.9 FIXES D13 S-7: the window was minimised for the game and only this brings it back, so it is said whatever the refresh did (a refresh that
            // threw left the launcher in the task bar behind its error box). What the refresh threw goes on to the dispatcher's handler as before
            GameExited?.Invoke(code);
        }

        if (LauncherTexts.GameExited(code) is { } toast)
        {
            ShowToast(toast);
        }
    }

    // -- saves --------------------------------------------------------------------------------------------------------

    /// <summary>Tells PLAY, the saves buttons and the portable switch that the copy started or ended.</summary>
    private void RaiseProfileCommands()
    {
        Raise(nameof(CanSwitchLanguage));
        Raise(nameof(CanEditGraphics));
        Raise(nameof(CanEditFrameLimit));
        Raise(nameof(CanEditWindowSize));
        ((RelayCommand)PlayCommand).Raise();
        ((RelayCommand)BackupNowCommand).Raise();
        ((RelayCommand)ImportCommand).Raise();
        ((RelayCommand)ImportFoundCommand).Raise();
        ((RelayCommand)PortableSavesCommand).Raise();
        foreach (BackupRow row in Backups)
        {
            (row.Restore as RelayCommand)?.Raise();
        }
    }

    private async Task SetPortableSavesAsync(bool enable)
    {
        if (_choosingFolder || _portableBusy || ProfileChangeRefused())
        {
            return;
        }

        _portableBusy = true;
        RaiseProfileCommands();
        try
        {
            PortableProfileResult result = await Task.Run(() => PortableProfile.Set(enable, _paths, _launcherDirectory, gameRunning: () => GameRunning || GameLauncher.IsGameRunning()));
            if (result.Changed)
            {
                _portableOverride = enable;
                _profileRestartRequired = result.RestartRequired;
            }

            Raise(nameof(PortableSaves));
            ShowToast(result.Message);
        }
        finally
        {
            _portableBusy = false;
            RaiseProfileCommands();
        }
    }

    private void BackupNow()
    {
        if (ProfileChangeRefused())
        {
            return;
        }

        try
        {
            BackupInfo? b = SaveTools.Backup(_paths, DateTime.Now);
            ShowToast(b is null ? "There is nothing to back up yet." : (Chinese ? "已备份到 " : "Backed up to ") + b.Name);
            ReloadBackups();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowToast((Chinese ? "备份失败：" : "Backup failed: ") + e.Message);
        }
    }

    private void AskRestore(BackupInfo backup)
    {
        if (ProfileChangeRefused())
        {
            return;
        }

        (string title, string body, string label) = LauncherTexts.RestoreQuestion(backup);
        if (Chinese)
        {
            body = $"将使用 {backup.Created:yyyy-MM-dd HH:mm} 的备份（{ChineseUi.Save(backup.Save)}）替换 save.dat。会先备份当前存档。设置保持不变，已有成就会与备份中的成就合并。";
        }

        Confirm = new ConfirmRequest(title, body, label, () => DoRestore(backup));
    }

    private void DoRestore(BackupInfo backup)
    {
        if (ProfileChangeRefused())
        {
            return;
        }

        try
        {
            SaveTools.Restore(_paths, backup, DateTime.Now, AchievementsFolder);
            ShowToast(Chinese ? $"已恢复 {backup.Name}。原存档已保存到备份列表。" : "Restored " + backup.Name + ". The previous save is in the backup list.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowToast((Chinese ? "恢复失败：" : "Restore failed: ") + e.Message);
        }

        AfterSaveChange();
    }

    /// <summary>Asks before replacing the save by a PS4 image.</summary>
    public void AskImport(string imagePath)
    {
        if (ProfileChangeRefused())
        {
            return;
        }

        (string title, string body, string label) = LauncherTexts.ImportQuestion(imagePath);
        if (Chinese)
        {
            body = $"将读取 {Path.GetFileName(imagePath)}，用其中的存档和系统数据替换 save.dat。会先备份当前存档，不会修改源文件。";
        }

        Confirm = new ConfirmRequest(title, body, label, () => DoImport(imagePath));
    }

    private void DoImport(string imagePath)
    {
        if (ProfileChangeRefused())
        {
            return;
        }

        try
        {
            (BackupInfo? _, int slots) = SaveTools.ImportPs4(_paths, imagePath, DateTime.Now, AchievementsFolder);
            ShowToast(Chinese ? $"已从 PS4 镜像导入 {slots} 个存档。" : $"Imported {slots} save slots from the PS4 image.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Tsuki.Engine.Save.SaveFormatException)
        {
            ShowToast((Chinese ? "导入失败：" : "Import failed: ") + e.Message);
        }

        AfterSaveChange();
    }

    private void AfterSaveChange()
    {
        ReadProfile();
        RebuildDerived();
        ReloadBackups();
        PublishProfile();
    }

    // -- shortcuts (package K20) --------------------------------------------------------------------------------------

    /// <summary>Which shortcuts a command makes.</summary>
    public enum ShortcutKind
    {
        /// <summary>Tsukihime.lnk on the desktop.</summary>
        DesktopGame,

        /// <summary>Tsukihime Launcher.lnk on the desktop.</summary>
        DesktopLauncher,

        /// <summary>Both, in Start menu > Programs > Tsukihime.</summary>
        StartMenu,
    }

    /// <summary>The shortcut files a kind writes, or the reason none can be written.</summary>
    public (IReadOnlyList<ShortcutSpec> Specs, string? Problem) PlanShortcuts(ShortcutKind kind)
    {
        string? game = _appExe;
        string? launcher = LauncherExe;
        switch (kind)
        {
            case ShortcutKind.DesktopGame:
                return game is null ? ([], $"{GameLauncher.AppFileName} was not found next to the launcher.") : ([Shortcuts.Game(ShortcutFolders.Desktop, game, ShortcutIcon)], null);
            case ShortcutKind.DesktopLauncher:
                return launcher is null ? ([], $"{GameLauncher.LauncherFileName} was not found (a development build).") : ([Shortcuts.Launcher(ShortcutFolders.Desktop, launcher)], null);
            default:
                if (game is null)
                {
                    return ([], $"{GameLauncher.AppFileName} was not found next to the launcher.");
                }

                var specs = new List<ShortcutSpec> { Shortcuts.Game(ShortcutFolders.StartMenu, game, ShortcutIcon) };
                if (launcher is not null)
                {
                    specs.Add(Shortcuts.Launcher(ShortcutFolders.StartMenu, launcher));
                }

                return (specs, null);
        }
    }

    /// <summary>The icon the game shortcuts take: the cached Arcueid icon when it exists (package K23), else null for the executable's own crescent.</summary>
    private string? ShortcutIcon => _gameIconPath is { } icon && File.Exists(icon) ? icon : null;

    private void AskShortcut(ShortcutKind kind)
    {
        (IReadOnlyList<ShortcutSpec> specs, string? problem) = PlanShortcuts(kind);
        if (problem is not null)
        {
            ShowToast((Chinese ? "未创建快捷方式：" : "No shortcut was made: ") + problem);
            return;
        }

        string[] existing = [.. specs.Where(s => File.Exists(s.LinkPath)).Select(s => Path.GetFileName(s.LinkPath))];
        if (existing.Length == 0)
        {
            CreateShortcuts(specs);
            return;
        }

        string where = kind == ShortcutKind.StartMenu ? "in the Start menu" : "on your desktop";
        Confirm = new ConfirmRequest(
            existing.Length == 1 ? "Replace the shortcut?" : "Replace the shortcuts?",
            Chinese ? $"{(kind == ShortcutKind.StartMenu ? "开始菜单" : "桌面")}中已存在 {string.Join("、", existing)}。新快捷方式将指向 {specs[0].TargetPath}。"
                : $"{string.Join(" and ", existing)} already {(existing.Length == 1 ? "exists" : "exist")} {where}. The new shortcut points at {Path.GetFileName(specs[0].TargetPath)} in {specs[0].WorkingDirectory}.",
            "Replace",
            () => CreateShortcuts(specs));
    }

    /// <summary>Writes the shortcuts, shows the result, and refreshes the Play footer.</summary>
    public void CreateShortcuts(IReadOnlyList<ShortcutSpec> specs)
    {
        ArgumentNullException.ThrowIfNull(specs);
        try
        {
            foreach (ShortcutSpec spec in specs)
            {
                Shortcuts.Create(spec);
            }

            string folder = Path.GetDirectoryName(specs[0].LinkPath)!;
            string where = string.Equals(folder, ShortcutFolders.Desktop, StringComparison.OrdinalIgnoreCase) ? "on your desktop" : "in the Start menu (Programs > Tsukihime)";
            ShowToast(Chinese ? $"已创建快捷方式 {string.Join("、", specs.Select(s => Path.GetFileName(s.LinkPath)))}。"
                : specs.Count == 1
                ? $"{Path.GetFileName(specs[0].LinkPath)} was created {where}."
                : $"{string.Join(" and ", specs.Select(s => Path.GetFileName(s.LinkPath)))} were created {where}.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidCastException or NotSupportedException)
        {
            ShowToast((Chinese ? "无法创建快捷方式：" : "The shortcut could not be created: ") + e.Message);
        }

        Raise(nameof(HasDesktopShortcut));
    }

    // -- helpers ------------------------------------------------------------------------------------------------------

    private void AnswerConfirm(bool yes)
    {
        ConfirmRequest? request = _confirm;
        Confirm = null;
        if (yes)
        {
            request?.Action();
        }
    }

    /// <summary>
    /// Shows a message for a few seconds, counted from the last call: a timer of an earlier message never takes away a later one, also when both say the same
    /// (package K42, review: a second press of Check for updates within the six seconds kept its message for only the rest of the first one's).
    /// </summary>
    public void ShowToast(string text)
    {
        Toast = text;
        int shown = ++_toastShown;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (shown == _toastShown)
            {
                Toast = string.Empty;
            }
        };
        timer.Start();
    }

    private string EnsureDataDirectory()
    {
        if (ProfileChangeRefused())
        {
            return _paths.DataDirectory;
        }

        Directory.CreateDirectory(_paths.DataDirectory);
        return _paths.DataDirectory;
    }

    private void OpenLog()
    {
        string? log = _paths.LogToShow();
        if (log is null)
        {
            ShowToast("There is no log yet. The game writes one each time it runs.");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { log }, UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            OpenPath(_paths.DataDirectory);
        }
    }

    /// <summary>The setup guide in Notepad (as the log), else its folder; a missing file is said in a toast (package K29).</summary>
    private void OpenGuide()
    {
        string? guide = SetupGuidePath;
        if (guide is null)
        {
            ShowToast($"{GameLauncher.SetupGuideFileName} was not found next to the launcher. The guide is docs/SETUP_GUIDE.md of the source.");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { guide }, UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            OpenPath(Path.GetDirectoryName(guide));
        }
    }

    private static void OpenPath(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Explorer could not open it; nothing else to try
        }
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        Raise(name);
        return true;
    }

    private void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
