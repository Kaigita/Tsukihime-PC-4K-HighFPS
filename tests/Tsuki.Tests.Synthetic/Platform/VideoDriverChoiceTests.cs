using SDL;
using Tsuki.Platform;

namespace Tsuki.Tests.Synthetic.Platform;

/// <summary>
/// Which video drivers the port asks SDL for (issue #19: SDL 3.5 picks native Wayland by itself on a desktop that offers fifo-v1, and the game died there before
/// its first frame; through X11 the same build ran). The list is SDL's own format for SDL_HINT_VIDEO_DRIVER: names with commas, no spaces, tried in order.
/// </summary>
public sealed class VideoDriverChoiceTests
{
    private static Func<string, string?> Variables(params (string Name, string Value)[] set) => name => set.FirstOrDefault(v => v.Name == name).Value;

    [Fact]
    public void OnLinuxX11IsAskedForBeforeNativeWaylandAndTheConsoleDriverStaysLast()
    {
        // X11 first (XWayland on a Wayland desktop); Wayland for a desktop without an X server; then the console driver SDL tried last before, too
        string? list = VideoDriverChoice.Preferred(linux: true, Variables());
        Assert.NotNull(list);
        Assert.Equal(["x11", "wayland", "kmsdrm"], list.Split(','));
    }

    [Theory]
    [InlineData("SDL_VIDEO_DRIVER", "wayland")]
    [InlineData("SDL_VIDEODRIVER", "wayland")]
    [InlineData("SDL_VIDEODRIVER", "offscreen")]
    [InlineData("SDL_VIDEO_DRIVER", "wayland,x11")]
    public void ThePlayersOwnVariableIsLeftToSdl(string name, string value)
    {
        Assert.Null(VideoDriverChoice.Preferred(linux: true, Variables((name, value))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void AnEmptyVariableChoosesNothing(string value)
    {
        // SDL takes an empty SDL_VIDEODRIVER as "choose yourself", which is native Wayland again
        Assert.Equal("x11,wayland,kmsdrm", VideoDriverChoice.Preferred(linux: true, Variables(("SDL_VIDEODRIVER", value))));
        Assert.Equal("x11,wayland,kmsdrm", VideoDriverChoice.Preferred(linux: true, Variables(("SDL_VIDEO_DRIVER", value))));
    }

    [Fact]
    public void AnEmptySdl3VariableHidesTheSdl2OneAsItDoesInSdl()
    {
        // SDL reads SDL_VIDEODRIVER only when SDL_VIDEO_DRIVER is not set at all (SDL_hints.c, GetHintEnvironmentVariable): with the first one empty SDL chooses
        // by itself, native Wayland again, so the order is asked for
        Func<string, string?> both = Variables(("SDL_VIDEO_DRIVER", ""), ("SDL_VIDEODRIVER", "wayland"));
        Assert.Null(VideoDriverChoice.PlayersChoice(both));
        Assert.Equal("x11,wayland,kmsdrm", VideoDriverChoice.Preferred(linux: true, both));
    }

    [Fact]
    public void WindowsAndMacOSKeepSdlsOwnChoice()
    {
        Assert.Null(VideoDriverChoice.Preferred(linux: false, Variables()));
        Assert.Null(VideoDriverChoice.Preferred(linux: false, Variables(("SDL_VIDEODRIVER", ""))));
    }

    [Fact]
    public void BeforeVideoStartsALinuxProcessHandsSdlTheOrder()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Skip("Linux only: Windows and macOS hand SDL nothing");
        }

        // the real SDL library, without starting video: what SDL will read when video starts. A run with SDL_VIDEODRIVER set (offscreen, in the checks of
        // a release) must still read the variable. SDL takes SDL_VIDEO_DRIVER when it is set, even empty, and SDL_VIDEODRIVER only otherwise
        string? variable = Environment.GetEnvironmentVariable("SDL_VIDEO_DRIVER") ?? Environment.GetEnvironmentVariable("SDL_VIDEODRIVER");
        string? players = string.IsNullOrWhiteSpace(variable) ? null : variable;
        string? asked = Sdl.AskForVideoDrivers();
        string? read = SDL3.SDL_GetHint(SDL3.SDL_HINT_VIDEO_DRIVER);
        if (players is null)
        {
            Assert.Equal("x11,wayland,kmsdrm", asked);
            Assert.Equal("x11,wayland,kmsdrm", read);
            Assert.Equal("x11,wayland,kmsdrm", Sdl.VideoDriverOrder);
        }
        else
        {
            Assert.Null(asked);
            Assert.Equal(players, read);
            Assert.Null(Sdl.VideoDriverOrder);
        }
    }

    [Fact]
    public void TheVariablesAreTheTwoNamesSdlReads()
    {
        // SDL 3's name and SDL 2's, which SDL 3 still reads: a player's guide may give either
        Assert.Equal("SDL_VIDEODRIVER=wayland", VideoDriverChoice.PlayersChoice(Variables(("SDL_VIDEODRIVER", "wayland"))));
        Assert.Equal("SDL_VIDEO_DRIVER=x11", VideoDriverChoice.PlayersChoice(Variables(("SDL_VIDEO_DRIVER", "x11"), ("SDL_VIDEODRIVER", "wayland"))));
        Assert.Null(VideoDriverChoice.PlayersChoice(Variables(("SDL_VIDEODRIVER", ""))));
        Assert.Null(VideoDriverChoice.PlayersChoice(Variables(("SDL_AUDIODRIVER", "dummy"))));
    }
}
