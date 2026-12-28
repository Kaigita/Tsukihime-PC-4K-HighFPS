using System.Globalization;
using System.Windows;
using Tsuki.App.Services;
using Tsuki.Launcher.Core;

namespace Tsuki.Launcher;

/// <summary>Optional enhancements alongside the original launcher's settings and tools.</summary>
public sealed partial class LauncherModel
{
    private int? _screenHz;
    private bool _graphicsLocked;
    private bool _graphicsReady;

    /// <summary>False in the original diagnostics and compatibility view.</summary>
    public bool LocalEdition { get; }

    /// <summary>Additional controls of the enhanced build.</summary>
    public Visibility LocalVisibility => LocalEdition ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Long explanations from the original launcher, available with --maintenance.</summary>
    public Visibility MaintenanceVisibility => LocalEdition ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Whether to render at 3840 by 2160, independently of the window size.</summary>
    public bool Enhance4K => _profile.Settings.Enhance4KOn;

    /// <summary>Whether to sample motion between logic ticks.</summary>
    public bool HighFrameRate => _profile.Settings.HighFrameRateOn;

    /// <summary>The combo accepts these presets and any valid whole-number limit.</summary>
    public IReadOnlyList<string> FrameRateOptions => Chinese ? ChineseOptions : EnglishOptions;

    private static readonly string[] EnglishOptions = ["Auto", "90", "120", "144", "160", "240"];
    private static readonly string[] ChineseOptions = ["自动", "90", "120", "144", "160", "240"];

    /// <summary>The user's cap, preserved even when high refresh is disabled.</summary>
    public string FrameLimitText => _profile.Settings.FrameLimit?.ToString(CultureInfo.InvariantCulture) ?? FrameRateOptions[0];

    /// <summary>The display may be slower than the requested cap.</summary>
    public string FrameLimitTip => (Chinese ? "自动或 61–240 FPS" : "Auto or 61–240 FPS")
        + (_screenHz is { } hz ? (Chinese ? $" · 显示器 {hz} Hz" : $" · Display {hz} Hz") : string.Empty);

    /// <summary>Keep the original launcher and the game from racing an enhancement change.</summary>
    public bool CanEditGraphics => LocalEdition && _graphicsReady && !_graphicsLocked && !_portableBusy && !_profileRestartRequired;

    /// <summary>The cap controls high refresh only.</summary>
    public bool CanEditFrameLimit => CanEditGraphics && HighFrameRate;

    /// <summary>Wait for the scan, and never start a second instance.</summary>
    public bool CanStartLocal => !LocalEdition || (_graphicsReady && !_graphicsLocked);

    /// <summary>Other pages use their own default buttons.</summary>
    public bool EnterToPlay => LocalEdition && Page == LauncherPage.Play;

    /// <summary>Only the 4K toggle can change the canvas size.</summary>
    public void SetEnhance4K(bool enabled)
    {
        if (enabled != Enhance4K)
        {
            WriteGraphics(s => s with { Enhance4K = enabled });
        }
    }

    /// <summary>Keep the previous limit when toggling.</summary>
    public void SetHighFrameRate(bool enabled)
    {
        if (enabled != HighFrameRate)
        {
            WriteGraphics(s => s with { HighFrameRate = enabled });
        }
    }

    /// <summary>Never enable high refresh implicitly when a cap is edited.</summary>
    public void SetFrameLimit(string value)
    {
        if (!CanEditFrameLimit)
        {
            return;
        }

        if (!AppSettings.TryFrameLimit(value.Trim() == "自动" ? "Auto" : value, out int? limit))
        {
            ShowToast("Choose Auto or enter 61–240 FPS.");
        }
        else if (limit != _profile.Settings.FrameLimit)
        {
            WriteGraphics(s => s with { FrameLimit = limit });
        }
    }

    private void RefreshGameState()
    {
        if (!LocalEdition)
        {
            return;
        }

        bool locked = GameRunning || GameLauncher.IsGameRunning();
        if (locked != _graphicsLocked)
        {
            _graphicsLocked = locked;
            Raise(nameof(CanEditGraphics));
            Raise(nameof(CanEditFrameLimit));
            Raise(nameof(CanStartLocal));
            Raise(nameof(PlayLabel));
        }
    }

    private void RefreshGraphics()
    {
        if (!LocalEdition)
        {
            return;
        }

        MonitorOrigin monitor = _profile.Settings.Monitor ?? default;
        _screenHz = SystemInfo.ScreenHz(monitor.X, monitor.Y);
        _graphicsReady = true;
        RefreshGameState();
        Raise(nameof(CanStartLocal));
        Raise(nameof(CanEditGraphics));
        Raise(nameof(Enhance4K));
        Raise(nameof(HighFrameRate));
        Raise(nameof(CanEditFrameLimit));
        Raise(nameof(FrameLimitText));
        Raise(nameof(FrameLimitTip));
    }

    private void WriteGraphics(Func<AppSettingsData, AppSettingsData> change)
    {
        if (_publishingProfile)
        {
            return;
        }

        RefreshGameState();
        if (!CanEditGraphics)
        {
            return;
        }

        try
        {
            EnsureDataDirectory();
            if (AppSettings.SaveGraphics(_paths.SettingsFile, change))
            {
                LauncherProfile before = _profile;
                ReadProfile();
                PublishProfile(before);
                return;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _log.Write(e.Message);
        }

        ShowToast("Could not save settings.ini.");
    }
}
