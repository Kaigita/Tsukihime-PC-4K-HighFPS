using System.Reflection;
using System.Runtime.CompilerServices;
using SDL;
using Tsuki.Platform;

namespace Tsuki.Tests.Synthetic.Platform;

public sealed class FullscreenEventTests
{
    private static (GameWindow Window, List<PlatformEvent> Events, Action<SDL_EventType> Dispatch) Pump(bool? fromEvents)
    {
        var window = (GameWindow)RuntimeHelpers.GetUninitializedObject(typeof(GameWindow));
        EventPump pump = fromEvents is { } sync ? new EventPump(window, null) { FullscreenFromEvents = sync } : new EventPump(window, null);
        var events = new List<PlatformEvent>();
        MethodInfo handle = typeof(EventPump).GetMethod("Handle", BindingFlags.Instance | BindingFlags.NonPublic)!;
        void Dispatch(SDL_EventType type)
        {
            SDL_Event ev = default;
            ev.window.type = type;
            handle.Invoke(pump, [ev, events]);
        }

        return (window, events, Dispatch);
    }

    [Fact]
    public void ExposeAndRestoreRequestPresentationWithoutForgettingTheSelectedMode()
    {
        (GameWindow window, List<PlatformEvent> events, Action<SDL_EventType> dispatch) = Pump(false);
        window.NoteFullscreenFromEvent(true);
        dispatch(SDL_EventType.SDL_EVENT_WINDOW_FOCUS_LOST);
        dispatch(SDL_EventType.SDL_EVENT_WINDOW_EXPOSED);
        dispatch(SDL_EventType.SDL_EVENT_WINDOW_RESTORED);
        dispatch(SDL_EventType.SDL_EVENT_WINDOW_FOCUS_GAINED);
        Assert.True(window.FullscreenRequested);
        Assert.Equal([PlatformEventKind.FocusLost, PlatformEventKind.RedrawRequested, PlatformEventKind.RedrawRequested, PlatformEventKind.FocusGained], events.Select(e => e.Kind));
    }

    [Fact]
    public void WindowPositionIsPreservedAndAnUnpluggedMonitorReturnsToAReachableWorkArea()
    {
        var left = new DisplayInfo(-3840, -360, 3840, 2160, "left", -3840, -300, 3840, 2100);
        var right = new DisplayInfo(0, 0, 1920, 1080, "right", 0, 30, 1920, 1050);
        Assert.Equal((-3705, -102, 1920, 1080), GameWindow.RestoredBounds(left, left, -3705, -102, 1920, 1080));
        var moved = GameWindow.RestoredBounds(left, right, -3705, -102, 1920, 1080);
        Assert.True(WindowFit.Fits(moved.Width, moved.Height, right.WorkWidth, right.WorkHeight));
        Assert.True(moved.X >= right.WorkX && moved.Y >= right.WorkY);
        Assert.True(moved.X + moved.Width <= right.WorkWidth && moved.Y + moved.Height <= right.WorkY + right.WorkHeight);
        var other = GameWindow.RestoredBounds(right, left, 42, 67, 800, 450);
        Assert.Equal((-2320, 525, 800, 450), other);
    }

    [Fact]
    public void OnMacOSTheWindowFullscreenEventsKeepTheRequestedStateInSync()
    {
        (GameWindow window, List<PlatformEvent> events, Action<SDL_EventType> dispatch) = Pump(fromEvents: true);
        dispatch(SDL_EventType.SDL_EVENT_WINDOW_ENTER_FULLSCREEN);
        Assert.True(window.FullscreenRequested);
        dispatch(SDL_EventType.SDL_EVENT_WINDOW_LEAVE_FULLSCREEN);
        Assert.False(window.FullscreenRequested);
        Assert.Equal([PlatformEventKind.EnteredFullscreen, PlatformEventKind.LeftFullscreen], events.Select(e => e.Kind));
    }

    [Fact]
    public void WindowsAndLinuxKeepTheStateTheAppAskedForAsV016Did()
    {
        (GameWindow window, List<PlatformEvent> events, Action<SDL_EventType> dispatch) = Pump(fromEvents: false);
        window.NoteFullscreenFromEvent(true);                                   // the app asked for fullscreen
        dispatch(SDL_EventType.SDL_EVENT_WINDOW_LEAVE_FULLSCREEN);
        Assert.True(window.FullscreenRequested);
        window.NoteFullscreenFromEvent(false);                                  // and for a window
        dispatch(SDL_EventType.SDL_EVENT_WINDOW_ENTER_FULLSCREEN);
        Assert.False(window.FullscreenRequested);
        Assert.Equal([PlatformEventKind.LeftFullscreen, PlatformEventKind.EnteredFullscreen], events.Select(e => e.Kind));
    }

    [Fact]
    public void OnlyMacOSSyncsByDefault()
    {
        (GameWindow window, _, Action<SDL_EventType> dispatch) = Pump(fromEvents: null);
        dispatch(SDL_EventType.SDL_EVENT_WINDOW_ENTER_FULLSCREEN);
        Assert.Equal(OperatingSystem.IsMacOS(), window.FullscreenRequested);
    }
}
