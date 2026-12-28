namespace Tsuki.Launcher.Core;

/// <summary>Initial window bounds in device-independent units, after Windows scaling and taskbar reservation.</summary>
internal readonly record struct LauncherFit(double Width, double Height)
{
    internal const double DesignWidth = 960;
    internal const double DesignHeight = 600;

    internal static LauncherFit ForWorkArea(double workWidth, double workHeight, double normalWidth, double normalHeight) =>
        new(Math.Min(normalWidth, Math.Max(1, workWidth - 24)), Math.Min(normalHeight, Math.Max(1, workHeight - 24)));

    /// <summary>Keep the original shell at full size wherever it fits, including after maximizing.</summary>
    internal double Scale => Math.Min(1, Math.Min(Width / DesignWidth, Height / DesignHeight));
}
