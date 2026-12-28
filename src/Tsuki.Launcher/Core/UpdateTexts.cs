namespace Tsuki.Launcher.Core;

/// <summary>Text for editions with an updater.</summary>
public static partial class LauncherTexts
{
    // -- updates ------------------------------------------------------------------------------------------------------

    /// <summary>The Help page's status line while a check runs.</summary>
    public const string Checking = "Checking for updates...";

    /// <summary>The Help page's status line after a check that failed (a release found earlier stays offered).</summary>
    public static string CheckFailed(string error) => $"Could not check for updates ({error}). The launcher works as before; Check now tries again.";

    /// <summary>The Help page's status line after a check that found a newer release.</summary>
    public static string UpdateAvailable(string tag, string at) => $"{tag} is available (checked at {at}). Press \"Update to {tag}\" at the bottom of the window.";

    /// <summary>The Help page's status line after a check that found nothing newer.</summary>
    public static string Newest(ReleaseVersion current, string at) => $"You have the newest version, {current.Tag} (checked at {at}).";

    /// <summary>Why the update does not start while the game of the launcher's folder runs (<paramref name="appFileName"/>: Tsukihime.exe, or Tsukihime on macOS and Linux).</summary>
    public static string UpdateGameRunning(string appFileName) =>
        $"Close the game first: {appFileName} of this folder is running, and its files are the ones the update replaces. Quit the game (your progress is in your saves), then press Update now again.";

    /// <summary>Why the update does not start while the files of the last one are still in use.</summary>
    public const string UpdateLastStillInUse = "The files of the last update are still in use. Close the launcher, start it again, then press Update now.";

    /// <summary>The overlay after Cancel: not a failure.</summary>
    public const string UpdateCancelled = "The download was cancelled. Nothing was changed.";

    /// <summary>The overlay after a download, check or unpack that failed (<paramref name="why"/>: <see cref="UpdateClient.Describe"/>).</summary>
    public static string UpdateFailed(string why) => $"The update did not work: {why}. Nothing was changed; the launcher you have keeps working.";

    /// <summary>The overlay when the game was started while the update downloaded (nothing was replaced).</summary>
    public const string UpdateGameStartedMeanwhile = "The game was started while the update downloaded. Quit it, then press Update now again.";

    /// <summary>The Help page's status line of the launcher an update restarted into.</summary>
    public static string UpdatedStatus(ReleaseVersion from, ReleaseVersion to) => $"Updated from {from.Tag} to {to.Tag}.";

    /// <summary>The toast of the launcher an update restarted into.</summary>
    public static string UpdatedToast(ReleaseVersion from, ReleaseVersion to) => $"Updated from {from.Tag} to {to.Tag}. Your saves and settings are as they were.";

    /// <summary>The launcher.log line of the launcher an update restarted into.</summary>
    public static string UpdatedLog(ReleaseVersion from, ReleaseVersion to, string informationalVersion) => $"updated from {from.Tag} to {to.Tag} ({informationalVersion})";
}
