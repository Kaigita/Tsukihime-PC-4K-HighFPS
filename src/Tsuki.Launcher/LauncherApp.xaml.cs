// TsukihimeLauncher.exe entry (package K17; package K20 renamed the program from TsukiLauncher.exe).
//
//   TsukihimeLauncher.exe [--game DIR] [--data DIR]       the launcher window (--game replaces the remembered folder, --data the profile folder %APPDATA%\Tsuki)
//   TsukihimeLauncher.exe --selftest FILE --data DIR [--game DIR]
//                                                    drives the view model like the pages do over a temporary profile and writes the checks to FILE (verification mode)
//   TsukihimeLauncher.exe --render OUTDIR [--game DIR] [--data DIR] [--page NAME] [--height PIXELS] [--scale PERCENT]
//                                                    draws every page offscreen to PNG files and exits; no window is ever shown (verification mode).
//                                                    --scale 150 draws them as on a screen at 150 % (100 to 300)
//   TsukihimeLauncher.exe --stamp-selftest FILE --data DIR [--game DIR] [--stamp-off]
//                                                    package K43: builds the Arcueid icon from the game folder into the profile DIR, writes it (or, with --stamp-off,
//                                                    the port's crescent) into Tsukihime.exe and TsukihimeLauncher.exe of the launcher's own folder exactly as the
//                                                    window does, and writes ok / FAIL lines to FILE (verification mode, no window; run it on a COPY of a release)
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using Tsuki.Launcher.Core;

namespace Tsuki.Launcher;

/// <summary>The WPF application.</summary>
public partial class LauncherApp : Application
{
    private const string Usage = "usage: TsukihimeLauncher [--game DIR] [--data DIR] [--maintenance] [--render OUTDIR [--page NAME] [--height PIXELS] [--scale PERCENT]] [--selftest FILE] [--stamp-selftest FILE --data DIR [--stamp-off]]";

    /// <summary>The verification modes. Nobody watches them, so they never open a box: it would wait for a click on the screen of whoever started them (package R1).</summary>
    private static readonly string[] VerificationModes = ["--render", "--selftest", "--stamp-selftest"];

    private LauncherPaths _paths = LauncherPaths.ForUser();

    /// <summary>True when the command line names a verification mode, also one given without its value. Read before the arguments are parsed.</summary>
    private bool _unattended;

    /// <summary>The profile --data named, once it is read: the only place a verification mode writes its crash log (never the player's own profile).</summary>
    private LauncherPaths? _dataProfile;

    /// <summary>A verification mode met an exception nobody caught: its run does not end with 0.</summary>
    private bool _crashed;
    private Mutex? _instance;
    private EventWaitHandle? _showRequest;
    private RegisteredWaitHandle? _showListener;
    private LauncherModel? _windowModel;

    /// <inheritdoc/>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _unattended = e.Args.Any(a => VerificationModes.Contains(a, StringComparer.Ordinal));
        DispatcherUnhandledException += (_, args) =>
        {
            Report(args.Exception);
            args.Handled = true;
        };

        string? game = null;
        string? data = null;
        string? render = null;
        string? only = null;
        string? selfTest = null;
        string? stampSelfTest = null;
        bool stampOff = false;
        bool maintenance = false;
        string? bad = null;
        for (int i = 0; i < e.Args.Length && bad is null; i++)
        {
            switch (e.Args[i])
            {
                case "--maintenance":
                    maintenance = true;
                    break;
                case "--stamp-selftest" when i + 1 < e.Args.Length:
                    stampSelfTest = e.Args[++i];
                    break;
                case "--stamp-off":
                    stampOff = true;
                    break;
                case "--game" when i + 1 < e.Args.Length:
                    game = e.Args[++i];
                    break;
                case "--data" when i + 1 < e.Args.Length:
                    data = e.Args[++i];
                    break;
                case "--render" when i + 1 < e.Args.Length:
                    render = e.Args[++i];
                    break;
                case "--page" when i + 1 < e.Args.Length:
                    only = e.Args[++i];
                    break;
                case "--selftest" when i + 1 < e.Args.Length:
                    selfTest = e.Args[++i];
                    break;
                case "--height" when i + 1 < e.Args.Length && int.TryParse(e.Args[i + 1], out int height) && height is >= 400 and <= 4000:
                    OffscreenRender.Height = height;
                    i++;
                    break;
                case "--scale" when i + 1 < e.Args.Length && int.TryParse(e.Args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int percent) && percent is >= 100 and <= 300:
                    OffscreenRender.Scale = percent / 100.0;
                    i++;
                    break;
                default:
                    bad = e.Args[i];
                    break;
            }
        }

        // package K43: the stamp self-test changes the programs of the launcher's folder, so it only ever runs on a profile of its own (never the player's)
        if (bad is null && stampSelfTest is not null && data is null)
        {
            bad = "--stamp-selftest needs --data DIR (a temporary profile)";
        }

        // The automated save/restore tests write a whole profile. Never let a typo select real player data.
        if (bad is null && (selfTest is not null || stampSelfTest is not null)
            && (string.IsNullOrWhiteSpace(data) || !new LauncherPaths(data).SuitableForSelfTest))
        {
            bad = "self-tests require --data DIR pointing to a separate temporary profile";
        }

        if (bad is null && stampOff && stampSelfTest is null)
        {
            bad = "--stamp-off belongs to --stamp-selftest";
        }

        if (bad is not null)
        {
            // the verification modes run with nobody watching: a modal box there would hang the harness that started them (package R1)
            string message = $"{Usage}{Environment.NewLine}unknown or incomplete argument: {bad}";
            if (_unattended)
            {
                Console.Error.WriteLine(message);
                WriteUsageError(render, selfTest ?? stampSelfTest, message);
            }
            else
            {
                Box(message, MessageBoxImage.None);
            }

            Shutdown(64);
            return;
        }

        LauncherPaths paths = data is null ? LauncherPaths.ForUser() : new LauncherPaths(Path.GetFullPath(data));
        _paths = paths;
        _dataProfile = data is null ? null : paths;
        if (!_unattended)
        {
            _instance = new Mutex(true, @"Local\TsukihimeLauncher", out bool first);
            _showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\TsukihimeLauncher.Show");
            if (!first)
            {
                _instance.Dispose();
                _instance = null;
                // Windows may deny foreground activation, or the first window may still be loading.
                // A second click must never leave a modal dialog blocking the original launcher.
                _ = _showRequest.Set();
                ActivateOther();
                Shutdown(0);
                return;
            }

            // Process.MainWindowHandle may be unavailable on a different desktop. Let the
            // original UI thread restore its own window, without polling the taskbar.
            _showListener = ThreadPool.RegisterWaitForSingleObject(_showRequest, (_, _) =>
            {
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (MainWindow is { IsVisible: true } open)
                    {
                        if (open.WindowState == WindowState.Minimized)
                        {
                            open.WindowState = WindowState.Normal;
                        }

                        _ = open.Activate();
                    }
                });
            }, null, Timeout.Infinite, executeOnlyOnce: false);
        }

        bool local = !maintenance && selfTest is null && stampSelfTest is null;
        UiLanguage.Current.Apply(local && LauncherLocale.Load(paths.DataDirectory, CultureInfo.CurrentUICulture.Name));
        var model = new LauncherModel(paths, AppContext.BaseDirectory, game, local);
        if (selfTest is not null)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = Dispatcher.InvokeAsync(async () =>
            {
                string report;
                try
                {
                    report = await OffscreenRender.SelfTestAsync(model, paths, game);
                }
                catch (Exception ex)
                {
                    // v0.1.9 FIXES D11 W-1: an exception stayed in this lambda's task, so no report was written, Shutdown was never called and whoever started the
                    // self-test waited for ever (a trophies.ini that is a folder, a game folder that cannot be listed)
                    report = "FAIL  the self-test stopped: " + ex + Environment.NewLine;
                }

                EndSelfTest(selfTest, report, !report.Contains("FAIL", StringComparison.Ordinal));
            });
            return;
        }

        if (stampSelfTest is not null)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            string reportPath = Path.GetFullPath(stampSelfTest);
            _ = Dispatcher.InvokeAsync(async () =>
            {
                string report;
                try
                {
                    report = await IconStampSelfTest.RunAsync(model, paths, arcueid: !stampOff, reportPath);
                }
                catch (Exception ex)
                {
                    // a WinExe has no console: the reason goes into the report
                    report = "FAIL  the stamp self-test stopped: " + ex + Environment.NewLine;
                }

                EndSelfTest(reportPath, report, !report.Contains("FAIL", StringComparison.Ordinal));
            });
            return;
        }

        if (render is not null)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = Dispatcher.InvokeAsync(async () =>
            {
                int code = 0;
                try
                {
                    await OffscreenRender.RunAsync(model, Path.GetFullPath(render), only);
                }
                catch (Exception ex)
                {
                    // a WinExe has no console: the reason goes beside the pictures
                    Directory.CreateDirectory(render);
                    File.WriteAllText(Path.Combine(render, "render_error.txt"), ex.ToString());
                    code = 1;
                }

                Shutdown(code);
            });
            return;
        }

        Task firstFrame = model.PrepareWindowAsync(TimeSpan.FromSeconds(1.2));
        var window = new MainWindow(model);
        MainWindow = window;
        // package K43: the window writes Arcueid (or the crescent, Help & about) into the two programs of its folder once the game folder is read, off its thread.
        // Only in a release folder (a self-contained publish, as every release zip is): a build output of the source would keep a stamped program over later
        // builds, which copy the apphost only when it is newer (review of K43)
        _windowModel = model;
        if (ExeIconStamp.IsSelfContained(AppContext.BaseDirectory))
        {
            model.StampProgramIcons = true;
        }
        else if (!local)
        {
            model.Log.Write("program icons: this folder is a build of the source, not a published release (no hostfxr.dll beside the launcher); its programs are left as they are");
        }

        // Build the WPF templates while the background scan is still running.
        window.ShellView.Measure(new Size(window.Width, window.Height));
        ShowWhenReady(window, firstFrame);
    }

    private async void ShowWhenReady(MainWindow window, Task firstFrame)
    {
        await firstFrame;
        if (MainWindow == window && !Dispatcher.HasShutdownStarted)
        {
            window.Show();
        }
    }

    /// <summary>
    /// The end of every self-test (v0.1.9 FIXES D11 W-1): writes the report to <paramref name="file"/> and ends the run, with 0 only when <paramref name="ok"/> holds and
    /// the report was written. A report that cannot be written (its folder is not there, the file is held) is said on the error stream and the run ends with 1:
    /// thrown from here it would stay in the task of the lambda that ran the self-test, and the launcher would stay without a report for whoever waits for it.
    /// </summary>
    private void EndSelfTest(string file, string report, bool ok)
    {
        try
        {
            WriteReport(Path.GetFullPath(file), report);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"the self-test's report could not be written to {file}: {e.Message}");
            ok = false;
        }

        Shutdown(ok ? 0 : 1);
    }

    /// <summary>Writes a report through a temporary file, so that a reader never sees half of it.</summary>
    private static void WriteReport(string path, string report)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, report);
        File.Move(temp, path, overwrite: true);
    }

    /// <inheritdoc/>
    protected override void OnExit(ExitEventArgs e)
    {
        if (_windowModel is { StampProgramIcons: true } model)
        {
            // package K43, review: a stamp of the program icons that runs now ends before the process does (its worker is a background thread, which the exit
            // would cut anywhere, also between the launcher's two renames); then a program a failed stamp left missing is put back. Before the single-instance
            // mutex goes, so that a launcher started meanwhile never stamps beside this one.
            try
            {
                _ = model.ProgramIconsWork.Wait(TimeSpan.FromSeconds(10));
            }
            catch (AggregateException)
            {
                // the stamp's own failures are in launcher.log; the programs are the files they were
            }

            try
            {
                _ = ExeIconStamp.CleanLeftovers(AppContext.BaseDirectory, deleteCopies: false);
            }
            catch (Exception io) when (io is IOException or UnauthorizedAccessException)
            {
                // the next stamp tries again
            }
        }

        if (_crashed && e.ApplicationExitCode == 0)
        {
            e.ApplicationExitCode = 70;                 // EX_SOFTWARE: the checks may all have passed, but something nobody caught went wrong
        }

        _ = _showListener?.Unregister(null);
        _showRequest?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }

    private static void WriteUsageError(string? render, string? selfTest, string message)
    {
        try
        {
            if (render is not null)
            {
                Directory.CreateDirectory(render);
                File.WriteAllText(Path.Combine(render, "render_error.txt"), message);
            }

            if (selfTest is not null)
            {
                File.WriteAllText(Path.GetFullPath(selfTest), "FAIL  " + message + Environment.NewLine);
            }
        }
        catch (Exception io) when (io is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // the console line is all that can be said
        }
    }

    /// <summary>Request foreground focus for the existing window and exit even if Windows refuses.</summary>
    private static void ActivateOther()
    {
        try
        {
            using Process self = Process.GetCurrentProcess();
            foreach (Process p in Process.GetProcessesByName(self.ProcessName))
            {
                using (p)
                {
                    if (p.Id == self.Id || p.MainWindowHandle == IntPtr.Zero)
                    {
                        continue;
                    }

                    _ = NativeMethods.ShowWindowAsync(p.MainWindowHandle, NativeMethods.SwRestore);
                    _ = NativeMethods.SetForegroundWindow(p.MainWindowHandle);
                    return;
                }
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // the other launcher is leaving or cannot be reached
        }
    }

    /// <summary>An exception nobody caught: into launcher_crash.log, then a box. In a verification mode no box: the error stream instead, the log only in the
    /// profile --data named, and the run does not end with 0.</summary>
    private void Report(Exception e)
    {
        LauncherPaths? paths = _unattended ? _dataProfile : _paths;
        string? log = null;
        if (paths is not null)
        {
            try
            {
                Directory.CreateDirectory(paths.DataDirectory);
                log = Path.Combine(paths.DataDirectory, "launcher_crash.log");
                File.AppendAllText(log, $"{DateTime.Now:s}  {e}{Environment.NewLine}{Environment.NewLine}");
            }
            catch (Exception io) when (io is IOException or UnauthorizedAccessException)
            {
                log = null;
            }
        }

        if (_unattended)
        {
            _crashed = true;
            Console.Error.WriteLine($"unhandled exception: {e}");
            return;
        }

        Box(e.Message + (log is null ? string.Empty : "\n\nDetails: " + log), MessageBoxImage.Warning);
    }

    /// <summary>The launcher's one way to open a box. Never in a verification mode.</summary>
    private void Box(string text, MessageBoxImage image)
    {
        if (_unattended)
        {
            Console.Error.WriteLine(text);
            return;
        }

        MessageBox.Show(text, "Tsukihime Launcher", MessageBoxButton.OK, image);
    }

    private static class NativeMethods
    {
        public const int SwRestore = 9;

        // DllImport, not LibraryImport: the launcher compiles without unsafe code
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);
    }
}
