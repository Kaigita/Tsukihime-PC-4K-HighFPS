// Which SDL video drivers the port asks for (issue #19). SDL 3.5 starts on native Wayland by itself where the compositor offers the fifo-v1 protocol, as KDE
// Plasma did in the first report from such a desktop: with NVIDIA's driver the game died there before its first frame, while the same build ran through X11.
// What ends it is not known, so a Linux start asks for X11 first, as SDL does by itself on a desktop without fifo-v1. A player's own SDL_VIDEODRIVER stands.
namespace Tsuki.Platform;

/// <summary>The video drivers a start asks SDL for, in order (see the file header).</summary>
public static class VideoDriverChoice
{
    private const string LinuxList = "x11,wayland,kmsdrm";

    /// <summary>The variables SDL reads a player's choice of video driver from: SDL 3's name, and the SDL 2 name it still reads when the first is not set.</summary>
    public static IReadOnlyList<string> PlayerVariables { get; } = ["SDL_VIDEO_DRIVER", "SDL_VIDEODRIVER"];

    /// <summary>
    /// The list for SDL's video driver hint (names with commas, tried in order), or null where SDL chooses as it always did: on Windows and macOS, and where the
    /// player chose. On Linux: X11 (XWayland on a Wayland desktop), then Wayland for a desktop without an X server, then the console driver SDL tried last before.
    /// </summary>
    /// <param name="linux">True on Linux.</param>
    /// <param name="variable">An environment variable's value, or null when it is not set.</param>
    public static string? Preferred(bool linux, Func<string, string?> variable)
    {
        ArgumentNullException.ThrowIfNull(variable);
        return linux && PlayersChoice(variable) is null ? LinuxList : null;
    }

    /// <summary>
    /// The player's own choice as "NAME=value", or null when SDL reads none. As in SDL (SDL_hints.c): SDL_VIDEO_DRIVER counts when it is set, even empty, and
    /// SDL_VIDEODRIVER only when the first is not set. An empty value chooses nothing, as in SDL; neither does a blank one, with which SDL could not start video.
    /// </summary>
    /// <param name="variable">An environment variable's value, or null when it is not set.</param>
    public static string? PlayersChoice(Func<string, string?> variable)
    {
        ArgumentNullException.ThrowIfNull(variable);
        string name = variable(PlayerVariables[0]) is null ? PlayerVariables[1] : PlayerVariables[0];
        return variable(name) is { } value && !string.IsNullOrWhiteSpace(value) ? $"{name}={value}" : null;
    }
}
