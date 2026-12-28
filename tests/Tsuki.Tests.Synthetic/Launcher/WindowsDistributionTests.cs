using System.Diagnostics;
using Tsuki.Launcher.Core;

namespace Tsuki.Tests.Synthetic.Launcher;

// The launcher checks for Tsukihime.exe across the desktop on every graphics edit.
// A distribution or icon test that starts a game can otherwise lock an unrelated
// self-test between selecting a frame limit and saving it. Only group those suites.

/// <summary>Run independent local copies and check that the launcher never writes to the regular profile in diagnostic mode.</summary>
[Collection("Windows launcher processes")]
public sealed class WindowsDistributionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tsuki-win-qa-" + Guid.NewGuid().ToString("N"));

    public WindowsDistributionTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        KillLaunchersIn(_dir);
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // a launcher that has not quite ended; the temp folder is the system's to clean
        }
    }

    /// <summary>The build output of src/Tsuki.Launcher next to this test's output (artifacts layout or the plain bin layout), or null.</summary>
    internal static string? LauncherOutput()
    {
        string here = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        string[] candidates =
        [
            here.Replace($"{Path.DirectorySeparatorChar}Tsuki.Tests.Synthetic{Path.DirectorySeparatorChar}", $"{Path.DirectorySeparatorChar}Tsuki.Launcher{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase),
            here.Replace($"{Path.DirectorySeparatorChar}tests{Path.DirectorySeparatorChar}Tsuki.Tests.Synthetic{Path.DirectorySeparatorChar}", $"{Path.DirectorySeparatorChar}src{Path.DirectorySeparatorChar}Tsuki.Launcher{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                + "-windows",
        ];
        return candidates.FirstOrDefault(c => !string.Equals(c, here, StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(c, GameLauncher.LauncherFileName)));
    }

    /// <summary>
    /// A copy of the launcher's output that runs: the launcher with its libraries and Tsukihime.exe / Tsukihime.dll (nothing starts
    /// the game). The FFmpeg and SDL libraries and the debug files stay out (the launcher does not load them).
    /// </summary>
    internal static string CopyInstall(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string file in Directory.GetFiles(from))
        {
            string name = Path.GetFileName(file);
            if (name.StartsWith("av", StringComparison.OrdinalIgnoreCase) || name.StartsWith("swresample", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || name.StartsWith("SDL3", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            File.Copy(file, Path.Combine(to, name));
        }

        return to;
    }

    private static void KillLaunchersIn(string folder)
    {
        foreach (Process p in Process.GetProcessesByName("TsukihimeLauncher"))
        {
            using (p)
            {
                try
                {
                    if (p.MainModule?.FileName is { } path && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!p.WaitForExit(30_000))
                        {
                            p.Kill();
                        }
                    }
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    // gone already
                }
            }
        }
    }

    /// <summary>
    /// Waits for a process a test started. One that has not ended by then is stopped, through the test's own Process object (no other process, and never by
    /// name), so that a launcher that hangs does not stay behind, hidden, on the machine that ran the tests (v0.1.9 FIXES D11 W-1). False when it was stopped.
    /// </summary>
    internal static bool EndedOrStopped(Process started, int milliseconds)
    {
        if (started.WaitForExit(milliseconds))
        {
            return true;
        }

        try
        {
            started.Kill();
            _ = started.WaitForExit(15_000);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // it ended in this moment
        }

        return false;
    }

    /// <summary>
    /// A process named Tsukihime.exe started from <paramref name="folder"/> that stays up for a minute without a window: a copy of Windows' own ping.exe, pinging the
    /// loopback address (the game itself would open a window). Killed by the caller.
    /// </summary>
    private static Process StartFakeGame(string folder)
    {
        string ping = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "PING.EXE");
        Assert.True(File.Exists(ping), ping);
        string exe = Path.Combine(folder, GameLauncher.AppFileName);
        File.Copy(ping, exe, overwrite: true);
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        info.ArgumentList.Add("-n");
        info.ArgumentList.Add("60");
        info.ArgumentList.Add("127.0.0.1");
        return Process.Start(info)!;
    }

    [Fact]
    public void TheGameOfThisFolderCountsAsRunningAndAnotherFoldersGameDoesNot()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows only");
        }

        string here = Path.Combine(_dir, "here");
        string there = Path.Combine(_dir, "there");
        Directory.CreateDirectory(here);
        Directory.CreateDirectory(there);
        Assert.False(GameLauncher.IsGameRunningFrom(here));
        using Process game = StartFakeGame(here);
        try
        {
            Assert.True(GameLauncher.IsGameRunningFrom(here));
            Assert.False(GameLauncher.IsGameRunningFrom(there));
        }
        finally
        {
            game.Kill();
            game.WaitForExit(10_000);
        }

        Assert.False(GameLauncher.IsGameRunningFrom(here));
    }

    [Fact]
    public void SelfTestRequiresAnIsolatedProfile()
    {
        string? source = LauncherOutput();
        if (!OperatingSystem.IsWindows() || source is null)
        {
            Assert.Skip("a Windows launcher build is needed");
        }

        string report = Path.Combine(_dir, "unconfigured.txt");
        var start = new ProcessStartInfo(Path.Combine(source, GameLauncher.LauncherFileName))
        {
            WorkingDirectory = source,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("--selftest");
        start.ArgumentList.Add(report);
        using var run = Process.Start(start)!;
        Assert.True(EndedOrStopped(run, 30_000));
        Assert.Equal(64, run.ExitCode);
        Assert.Contains("--data DIR", File.ReadAllText(report), StringComparison.Ordinal);
    }
}
