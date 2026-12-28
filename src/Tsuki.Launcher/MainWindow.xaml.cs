using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;
using Tsuki.Launcher.Core;

namespace Tsuki.Launcher;

/// <summary>The launcher window: custom frame, the shell inside, the folder and file dialogs.</summary>
public partial class MainWindow : Window
{
    private readonly LauncherModel _model;

    /// <summary>Creates the window over a model.</summary>
    public MainWindow(LauncherModel model)
    {
        _model = model;
        InitializeComponent();
        // A taskbar and high DPI can leave fewer than 600 logical pixels vertically.
        // Keep the original layout and scale the complete shell only below its design minimum.
        Rect work = SystemParameters.WorkArea;
        LauncherFit start = LauncherFit.ForWorkArea(work.Width, work.Height, Width, Height);
        if (start.Scale < 1)
        {
            MinWidth = Math.Min(MinWidth, start.Width);
            MinHeight = Math.Min(MinHeight, start.Height);
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = work.Left + (work.Width - start.Width) / 2;
            Top = work.Top + (work.Height - start.Height) / 2;
        }

        Width = start.Width;
        Height = start.Height;
        Frame.SizeChanged += (_, e) =>
        {
            Size size = e.NewSize;
            if (size.Width > 0 && size.Height > 0)
            {
                double scale = new LauncherFit(size.Width, size.Height).Scale;
                if (Math.Abs(scale - ShellView.LayoutTransform.Value.M11) > 0.0001)
                {
                    ShellView.LayoutTransform = scale < 1 ? new ScaleTransform(scale, scale) : Transform.Identity;
                    var chrome = (WindowChrome)WindowChrome.GetWindowChrome(this).Clone();
                    chrome.CaptionHeight = 40 * scale;
                    WindowChrome.SetWindowChrome(this, chrome);
                }
            }
        };
        DataContext = model;
        ShellView.DataContext = model;
        // the icon is the .ico of the executable (package K20: the same picture Explorer and the taskbar show for TsukihimeLauncher.exe); the drawn crescent is the fallback,
        // and the Arcueid icon built from the player's files replaces both while the game folder is valid (package K23)
        Icon ??= MoonIcon.Create();
        _crescent = Icon;
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is null or nameof(LauncherModel.GameIconPath))
            {
                ApplyGameIcon(model.GameIconPath);
            }
        };
        ApplyGameIcon(model.GameIconPath);
        StateChanged += (_, _) =>
        {
            // a maximised borderless window is larger than the screen by its resize border
            Frame.Margin = WindowState == WindowState.Maximized ? new Thickness(SystemParameters.WindowResizeBorderThickness.Left + 1) : default;
            ShellView.SetMaximized(WindowState == WindowState.Maximized);
        };
        model.BrowseRequested += OnBrowse;
        model.ImportRequested += OnImport;
        // the launcher comes back the way it was (a maximised one stays maximised) and takes the foreground only when the game failed and the toast needs eyes
        WindowState before = WindowState.Normal;
        model.GameStarted += () =>
        {
            before = WindowState;
            WindowState = WindowState.Minimized;
        };
        model.GameExited += code =>
        {
            WindowState = before == WindowState.Minimized ? WindowState.Normal : before;
            if (code != 0)
            {
                Activate();
            }
        };

        // v0.1.9: the Achievements page follows the game while it runs. Every two seconds while the window is not minimised, and whenever it is activated or
        // comes back from the taskbar, the model asks whether trophies.ini or save.dat changed (two file lookups) and reads them again only then.
        var achievementsPoll = new DispatcherTimer(DispatcherPriority.Background) { Interval = LauncherModel.AchievementsPollInterval };
        achievementsPoll.Tick += (_, _) => _ = model.PollAchievementsAsync();
        Loaded += (_, _) => achievementsPoll.IsEnabled = WindowState != WindowState.Minimized;
        Activated += (_, _) => _ = model.PollAchievementsAsync();
        Activated += (_, _) => model.RefreshDesktopShortcut();
        StateChanged += (_, _) =>
        {
            bool shown = WindowState != WindowState.Minimized;
            if (shown && !achievementsPoll.IsEnabled && IsLoaded)
            {
                _ = model.PollAchievementsAsync();
            }

            achievementsPoll.IsEnabled = shown && IsLoaded;
        };
        Closed += (_, _) => achievementsPoll.Stop();
    }

    private readonly ImageSource _crescent;
    private string? _gameIconApplied;

    /// <summary>The icon on show: the cached Arcueid .ico (its frames; WPF picks the title-bar and taskbar sizes), else the crescent.</summary>
    public string? GameIconApplied => _gameIconApplied;

    private void ApplyGameIcon(string? path)
    {
        if (string.Equals(path, _gameIconApplied, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        ImageSource? icon = path is null ? null : GameIcon.Load(path);
        _gameIconApplied = icon is null ? null : path;
        Icon = icon ?? _crescent;
    }

    private async void OnBrowse()
    {
        var dialog = new OpenFolderDialog { Title = UiLanguage.Current.Chinese ? "选择包含 eboot.bin 和 image 的 CUSA47999 文件夹" : "Choose the CUSA47999 folder (it holds eboot.bin and image\\)", Multiselect = false };
        string current = GameFolderCheck.Resolve(_model.FolderText);
        if (Directory.Exists(current))
        {
            dialog.InitialDirectory = current;
        }

        if (dialog.ShowDialog(this) == true)
        {
            await _model.SetGameFolderAsync(dialog.FolderName, picker: true);
        }
    }

    private void OnImport()
    {
        var dialog = new OpenFileDialog { Title = UiLanguage.Current.Chinese ? "选择 PS4 存档镜像 (savedata000)" : "Choose a PS4 save image (savedata000)", CheckFileExists = true, Filter = UiLanguage.Current.Chinese ? "PS4 存档镜像 (4 MiB)|*|所有文件|*.*" : "PS4 save image (4 MiB)|*|All files|*.*" };
        string? shad = _model.ShadImage;
        if (shad is not null && Path.GetDirectoryName(shad) is { } dir)
        {
            dialog.InitialDirectory = dir;
        }

        if (dialog.ShowDialog(this) == true)
        {
            _model.AskImport(dialog.FileName);
        }
    }
}

/// <summary>The Arcueid icon file as a WPF image (package K23): the first frame of the .ico with its decoder attached, so the window picks the frame of each size.</summary>
public static class GameIcon
{
    /// <summary>Loads <paramref name="path"/> (read whole, the file is not kept open); null when it is missing or not an icon.</summary>
    public static BitmapFrame? Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var decoder = new IconBitmapDecoder(new Uri(Path.GetFullPath(path)), BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.OnLoad);
            return decoder.Frames.Count == 0 ? null : decoder.Frames[0];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or UriFormatException or ArgumentException)
        {
            return null;
        }
    }
}

/// <summary>The fallback window icon: the crescent, drawn once at run time, for a build whose .ico resource could not be loaded (the shipped one is assets/icon/tsukihime.ico, package K20).</summary>
public static class MoonIcon
{
    /// <summary>A 64 x 64 bitmap of the crescent on a dark disc.</summary>
    public static BitmapSource Create()
    {
        var group = new DrawingGroup();
        using (DrawingContext dc = group.Open())
        {
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x0E, 0x15, 0x32)), new Pen(new SolidColorBrush(Color.FromArgb(0x66, 0x8F, 0xA6, 0xFF)), 1.5), new Point(32, 32), 30, 30);
            var brush = new LinearGradientBrush(Color.FromRgb(0x9C, 0xD2, 0xFF), Color.FromRgb(0x5E, 0x8B, 0xFF), 90);
            var moon = new CombinedGeometry(GeometryCombineMode.Exclude, new EllipseGeometry(new Point(28, 33), 16.5, 16.5), new EllipseGeometry(new Point(36, 28), 14, 14));
            dc.DrawGeometry(brush, null, moon);
        }

        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.DrawDrawing(group);
        }

        var bitmap = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
