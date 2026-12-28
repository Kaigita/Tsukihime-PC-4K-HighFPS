using SDL;
using static SDL.SDL3;

namespace Tsuki.Platform;

// Windows keeps the same ordinary top-level window, GL context and desktop display mode throughout.
// SDL_WINDOW_FULLSCREEN stays clear. Losing focus never calls a fullscreen or minimize API.
public sealed unsafe partial class GameWindow
{
    private readonly record struct WindowedBounds(
        int X, int Y, int Width, int Height, bool Resizable, bool Maximized, DisplayInfo Display);

    private WindowedBounds? _windowed;

    private bool EnterBorderless()
    {
        if (_windowed.HasValue)
        {
            return FitBorderless();
        }

        SDL_WindowFlags flags = SDL_GetWindowFlags(Handle);
        bool maximized = (flags & SDL_WindowFlags.SDL_WINDOW_MAXIMIZED) != 0;
        bool resizable = (flags & SDL_WindowFlags.SDL_WINDOW_RESIZABLE) != 0;
        DisplayInfo display = WindowPlacement.DisplayOf(this);
        if (maximized && (!SDL_RestoreWindow(Handle) || !Sync()))
        {
            return false;
        }

        int x, y;
        if (!SDL_GetWindowPosition(Handle, &x, &y))
        {
            if (maximized)
            {
                _ = SDL_MaximizeWindow(Handle);
            }

            return false;
        }

        (int width, int height) = WindowSize;
        var previous = new WindowedBounds(x, y, width, height, resizable, maximized, display);
        if ((resizable && !SDL_SetWindowResizable(Handle, false))
            || !SDL_SetWindowBordered(Handle, false)
            || !CoverDisplay(display))
        {
            _ = RestoreWindowed(previous, display);
            return false;
        }

        _windowed = previous;
        return true;
    }

    private bool LeaveBorderless()
    {
        if (_windowed is not { } previous)
        {
            return true;
        }

        DisplayInfo display = WindowPlacement.DisplayOf(this);
        if (!RestoreWindowed(previous, display))
        {
            _ = SDL_SetWindowResizable(Handle, false);
            _ = SDL_SetWindowBordered(Handle, false);
            _ = CoverDisplay(display);
            return false;
        }

        _windowed = null;
        return true;
    }

    internal static (int X, int Y, int Width, int Height) RestoredBounds(
        DisplayInfo previous, DisplayInfo current, int x, int y, int width, int height)
    {
        // Keep the exact position the player chose unless the monitor moved or changed resolution.
        if ((previous.X, previous.Y, previous.Width, previous.Height) == (current.X, current.Y, current.Width, current.Height))
        {
            return (x, y, width, height);
        }

        (width, height) = WindowFit.Clamp(width, height, current.WorkWidth, current.WorkHeight);
        (x, y) = WindowFit.Centre(current.WorkX, current.WorkY, current.WorkWidth, current.WorkHeight, width, height);
        return (x, y, width, height);
    }

    private bool RestoreWindowed(WindowedBounds previous, DisplayInfo display)
    {
        var bounds = RestoredBounds(previous.Display, display, previous.X, previous.Y, previous.Width, previous.Height);
        bool ok = SDL_SetWindowBordered(Handle, true);
        ok &= SDL_SetWindowResizable(Handle, previous.Resizable);
        ok &= SDL_SetWindowSize(Handle, bounds.Width, bounds.Height);
        ok &= SDL_SetWindowPosition(Handle, bounds.X, bounds.Y);
        ok &= Sync();
        if (ok && previous.Maximized)
        {
            ok = SDL_MaximizeWindow(Handle) && Sync();
        }

        return ok;
    }

    private bool CoverDisplay(DisplayInfo display)
    {
        int x, y;
        if (SDL_GetWindowPosition(Handle, &x, &y) && (x, y) == (display.X, display.Y)
            && WindowSize == (display.Width, display.Height))
        {
            return true;
        }

        return SDL_SetWindowPosition(Handle, display.X, display.Y)
            && SDL_SetWindowSize(Handle, display.Width, display.Height) && Sync();
    }

    internal bool FitBorderless()
    {
        if (!_windowed.HasValue || (SDL_GetWindowFlags(Handle) & SDL_WindowFlags.SDL_WINDOW_MINIMIZED) != 0)
        {
            return true;
        }

        return CoverDisplay(WindowPlacement.DisplayOf(this));
    }
}
