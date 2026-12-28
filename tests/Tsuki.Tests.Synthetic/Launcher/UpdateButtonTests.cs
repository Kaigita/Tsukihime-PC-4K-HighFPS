// The shared button-state logic still serves the Unix launcher. Windows uses offline ZIP distribution.
using System.Net.Sockets;
using System.Xml.Linq;
using Tsuki.Launcher.Core;

namespace Tsuki.Tests.Synthetic.Launcher;

public sealed class UpdateButtonTests : IDisposable
{
    private const string Repo = UpdateSource.DefaultRepository;
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tsuki-k42-button-" + Guid.NewGuid().ToString("N"));
    private readonly ReleaseVersion _version = ReleaseFiles.BuildVersion();

    public UpdateButtonTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // a launcher that has not quite ended; the temp folder is the system's to clean
        }
    }

    private ReleaseVersion Older => new(_version.Major, _version.Minor, Math.Max(0, _version.Patch - 1));

    /// <summary>A release of the build's own version with a zip and its SHA256SUMS.txt, as the check needs them to offer it.</summary>
    private object Publish(FakeGitHub server)
    {
        string zipName = UpdateSource.ZipAssetName(_version);
        string zip = ReleaseFiles.Zip(ReleaseFiles.Folder(_dir, "rel-" + Guid.NewGuid().ToString("N")[..6], "new"), Path.Combine(_dir, zipName));
        string sums = ReleaseFiles.Sums(Path.Combine(_dir, UpdateSource.SumsAssetName), zip);
        return server.Release(Repo, _version.Tag, [(zipName, zip), (UpdateSource.SumsAssetName, sums)]);
    }

    private static ReleaseInfo Sample(string tag) => new(
        ReleaseVersion.TryParseTag(tag, out ReleaseVersion v) ? v : default,
        tag,
        "Tsukihime PC port " + tag,
        "notes",
        null,
        true,
        new ReleaseAsset(UpdateSource.ZipAssetName(v), new Uri("https://github.com/x/y/releases/download/" + tag + "/z.zip"), 1),
        new ReleaseAsset(UpdateSource.SumsAssetName, new Uri("https://github.com/x/y/releases/download/" + tag + "/SHA256SUMS.txt"), 1));

    private static int ClosedPort()
    {
        var probe = new TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        int port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    [Fact]
    public void TheButtonReadsCheckForUpdatesUntilANewerReleaseIsKnown()
    {
        UpdateButtonState idle = UpdateButtonState.Of(personal: false, checking: false, busy: false, update: null);
        Assert.Equal(new UpdateButtonState("Check for updates", true, false, "Ask GitHub whether a newer release of the port is out"), idle);
        Assert.Equal("CheckUpdatesButton", idle.StyleKey);

        UpdateButtonState checking = UpdateButtonState.Of(false, checking: true, false, null);
        Assert.Equal("Checking…", checking.Label);                                  // the real ellipsis, one character
        Assert.False(checking.Enabled);
        Assert.False(checking.Accent);
        Assert.Equal("CheckUpdatesButton", checking.StyleKey);

        UpdateButtonState newer = UpdateButtonState.Of(false, false, false, Sample("v0.1.5"));
        Assert.Equal("Update to v0.1.5", newer.Label);
        Assert.True(newer.Enabled);
        Assert.True(newer.Accent);
        Assert.Equal("UpdateButton", newer.StyleKey);                                     // K40's gold look
        Assert.Contains("v0.1.5", newer.ToolTip, StringComparison.Ordinal);

        // while the update downloads or installs it cannot be pressed again; a check started from Help & about makes it "Checking…" for that while
        UpdateButtonState busy = UpdateButtonState.Of(false, false, busy: true, Sample("v0.1.5"));
        Assert.Equal(("Update to v0.1.5", false, true), (busy.Label, busy.Enabled, busy.Accent));
        Assert.Equal(checking, UpdateButtonState.Of(false, checking: true, false, Sample("v0.1.5")));

        // every state has a tooltip, and the text never is empty (the button is always shown)
        foreach (UpdateButtonState s in new[] { idle, checking, newer, busy, UpdateButtonState.Of(true, false, false, null) })
        {
            Assert.False(string.IsNullOrWhiteSpace(s.Label));
            Assert.False(string.IsNullOrWhiteSpace(s.ToolTip));
        }
    }

    [Fact]
    public void APersonalBuildKeepsTheQuietButtonAndOnlySaysSo()
    {
        // a personal build never checks (package K28), so it is never checking or offered a release; its button still reads "Check for updates" and can be pressed
        UpdateButtonState personal = UpdateButtonState.Of(personal: true, checking: false, busy: false, update: null);
        Assert.Equal(("Check for updates", true, false, "CheckUpdatesButton"), (personal.Label, personal.Enabled, personal.Accent, personal.StyleKey));
        Assert.Equal(personal, UpdateButtonState.Of(true, true, false, Sample("v9.9.9")));
        Assert.Contains("personal build", personal.ToolTip, StringComparison.Ordinal);
        Assert.Equal("This personal build doesn't update itself. New versions are on the port's GitHub Releases page.", UpdateButtonState.PersonalToast);
    }

    [Fact]
    public async Task AManualCheckSaysItsOutcomeInTheToast()
    {
        using var server = new FakeGitHub();
        server.List(Repo, Publish(server));
        using var client = new UpdateClient(UpdateSource.ForLoopback(server.Base), "TsukihimeLauncher/0.0.1 (+tests)");

        // the newest: "You have the newest version (vX.Y.Z).", the button stays "Check for updates"
        UpdateCheckResult same = await client.CheckAsync(_version, CancellationToken.None);
        Assert.Equal(UpdateCheckOutcome.Newest, UpdateButtonState.OutcomeOf(same));
        Assert.Equal($"You have the newest version ({_version.Tag}).", UpdateButtonState.ToastAfterManualCheck(same, _version));
        Assert.Equal("Check for updates", UpdateButtonState.Of(false, false, false, same.Update).Label);

        // a newer release: no toast (the overlay opens at once), the button turns gold
        UpdateCheckResult newer = await client.CheckAsync(Older, CancellationToken.None);
        Assert.Equal(UpdateCheckOutcome.Newer, UpdateButtonState.OutcomeOf(newer));
        Assert.Null(UpdateButtonState.ToastAfterManualCheck(newer, Older));
        UpdateButtonState offered = UpdateButtonState.Of(false, false, false, newer.Update);
        Assert.Equal(($"Update to {_version.Tag}", true, true), (offered.Label, offered.Enabled, offered.Accent));

        // GitHub's answer is not a release list, or a 404: the short sentence, never the raw error
        server.Map($"/repos/{Repo}/releases?per_page=20", FakeResponse.Json("{\"message\":\"Not Found\"}"));
        UpdateCheckResult notAList = await client.CheckAsync(Older, CancellationToken.None);
        Assert.Equal(UpdateCheckOutcome.Failed, UpdateButtonState.OutcomeOf(notAList));
        Assert.Equal("Couldn't reach GitHub. Try again later; Help & about says what went wrong.", UpdateButtonState.ToastAfterManualCheck(notAList, Older));
        server.Map($"/repos/{Repo}/releases?per_page=20", new FakeResponse(404, "not found"u8.ToArray()));
        UpdateCheckResult missing = await client.CheckAsync(Older, CancellationToken.None);
        Assert.Contains("404", missing.Error, StringComparison.Ordinal);
        Assert.Equal(UpdateButtonState.FailedToast, UpdateButtonState.ToastAfterManualCheck(missing, Older));

        // offline (a port nobody listens on)
        using var offline = new UpdateClient(UpdateSource.ForLoopback(new Uri($"http://127.0.0.1:{ClosedPort()}/")), "t/1");
        UpdateCheckResult unreachable = await offline.CheckAsync(Older, CancellationToken.None);
        Assert.Equal(UpdateCheckOutcome.Failed, UpdateButtonState.OutcomeOf(unreachable));
        Assert.Equal(UpdateButtonState.FailedToast, UpdateButtonState.ToastAfterManualCheck(unreachable, Older));
        Assert.DoesNotContain(unreachable.Error!, UpdateButtonState.FailedToast, StringComparison.Ordinal);
    }

    [Fact]
    public void TheWindowsFooterKeepsLogAndPlayButNoOnlineUpdater()
    {
        string root = Path.Combine(global::Tsuki.Tests.Synthetic.Repo.Src, "Tsuki.Launcher");
        XDocument shell = XDocument.Load(Path.Combine(root, "Shell.xaml"));
        var play = shell.Descendants(Xaml + "Button").Single(b => (string?)b.Attribute(X + "Name") == "PlayButton");
        var footer = play.Parent!;
        var log = footer.Elements(Xaml + "Button").Single(b => (string?)b.Attribute("Command") == "{Binding OpenLogCommand}");
        Assert.Equal("1", (string?)log.Attribute("Grid.Column"));
        Assert.Equal("2", (string?)play.Attribute("Grid.Column"));
        Assert.Equal("42", (string?)log.Attribute("Height"));
        var shortcut = footer.Elements(Xaml + "Button").Single(b => (string?)b.Attribute("Command") == "{Binding DesktopShortcutCommand}");
        Assert.Equal("0", (string?)shortcut.Attribute("Grid.Column"));
        Assert.Equal([shortcut, log, play], footer.Elements(Xaml + "Button"));
        Assert.DoesNotContain("DesktopShortcutCommand", File.ReadAllText(Path.Combine(root, "Views", "PlayPage.xaml")), StringComparison.Ordinal);
        Assert.Equal("{DynamicResource Ui.Log}", (string?)log.Attribute("Content"));
        Assert.Equal("{Binding PlayCommand}", (string?)play.Attribute("Command"));
        Assert.DoesNotContain("StatusLine", footer.ToString(), StringComparison.Ordinal);
        Assert.Empty(footer.Descendants(Xaml + "Ellipse"));
        Assert.DoesNotContain("UpdateButton", shell.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("UpdateOverlay", shell.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("CheckForUpdates", File.ReadAllText(Path.Combine(root, "Views", "HelpPage.xaml")), StringComparison.Ordinal);
        string startup = File.ReadAllText(Path.Combine(root, "LauncherApp.xaml.cs"));
        foreach (string old in new[] { "UpdateInstaller", "CheckOnStart", "--update-api", "--update-selftest", "--after-update", "RestartInto" })
        {
            Assert.DoesNotContain(old, startup, StringComparison.Ordinal);
        }

        string project = File.ReadAllText(Path.Combine(root, "Tsuki.Launcher.csproj"));
        Assert.Contains("Compile Remove=\"Core\\Update*.cs\"", project, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(root, "LauncherModel.Updates.cs")));
    }
}
