using Tsuki.App.Services;
using Tsuki.Engine.Save;
using Tsuki.Ui;

namespace Tsuki.Tests.Synthetic.App;

public sealed class AutomaticSaveTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("tsuki-automatic-").FullName;
    private string FileName => Path.Combine(_folder, "save.dat");

    private static int Mark(string path) => SaveFile.FromBytes(File.ReadAllBytes(path)).SystemData.Block.GetG(10);

    private int Volume(string suffix = "") => SaveFile.FromBytes(File.ReadAllBytes(FileName + suffix)).SystemData.Config.MusicVolume;

    [Fact]
    public void ADragAppliesEachEditAndWritesTheFirstAndLastAfterAQuietInterval()
    {
        var writes = new AutomaticSaveQueue();
        var rig = new AppRig(savePath: FileName, writes: writes);
        for (byte i = 11; i <= 25; i++)
        {
            rig.Services.Config.MusicVolume = i;
            rig.Services.ConfigChanged(ConfigChange.Volume);
            Assert.Equal(i, rig.Host.Sound.Config.Bgm);
            rig.Services.Tick();
        }

        writes.Drain(e => throw e, wait: true);
        Assert.Equal(11, Volume());
        for (int i = 0; i < 5; i++)
        {
            rig.Services.Tick();
        }

        writes.Drain(e => throw e, wait: true);
        Assert.Equal(25, Volume());
        Assert.Equal(11, Volume(".bak"));
        rig.Services.CommitSystemData();
        Assert.True(rig.Services.CommitAtQuit());
        Assert.Equal(25, Volume());
        Assert.Equal(11, Volume(".bak"));
    }

    [Fact]
    public void AContinuousDragCheckpointsAndClosingTheMenuFlushesTheLastEdit()
    {
        var writes = new AutomaticSaveQueue();
        var rig = new AppRig(savePath: FileName, writes: writes);
        for (byte i = 1; i <= 32; i++)
        {
            rig.Services.Config.MusicVolume = i;
            rig.Services.ConfigChanged(ConfigChange.Volume);
            rig.Services.Tick();
        }

        writes.Drain(e => throw e, wait: true);
        Assert.Equal(30, Volume());
        Assert.Equal(1, Volume(".bak"));
        rig.Services.CommitSystemData();
        Assert.Equal(32, Volume());
        Assert.Equal(30, Volume(".bak"));
        rig.Services.FlushAutomaticSaves();
        Assert.Equal(30, Volume(".bak"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AQuitOrAnEarlyDisposeIncludesAStillPendingSetting(bool quitting)
    {
        var rig = new AppRig(savePath: FileName, writes: new AutomaticSaveQueue());
        rig.Services.Config.MusicVolume = 20;
        rig.Services.ConfigChanged(ConfigChange.Volume);
        rig.Services.Config.MusicVolume = 60;
        rig.Services.ConfigChanged(ConfigChange.Volume);
        if (quitting)
        {
            Assert.True(rig.Services.CommitAtQuit());
        }
        else
        {
            rig.Services.FlushAutomaticSaves();
        }

        Assert.Equal(60, Volume());
        Assert.Equal(20, Volume(".bak"));
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }

    [Fact]
    public void DelayedSnapshotsKeepTheirOwnDataAndTheMostRecentBackup()
    {
        var rig = new AppRig(savePath: FileName);
        var writes = new AutomaticSaveQueue();
        var errors = new List<Exception>();
        rig.Services.SetGlobal(10, 11);
        var first = SaveFile.PrepareCommit(FileName, rig.Store, rig.Host.Vars);
        rig.Services.SetGlobal(10, 22);
        var second = SaveFile.PrepareCommit(FileName, rig.Store, rig.Host.Vars);
        rig.Services.SetGlobal(10, 33);
        rig.Store.SystemData.CaptureGlobalsFrom(rig.Host.Vars);
        writes.Enqueue(first, errors.Add);
        writes.Enqueue(second, errors.Add);
        writes.Drain(errors.Add, wait: true);
        Assert.Empty(errors);
        Assert.Equal(22, Mark(FileName));
        Assert.Equal(11, Mark(FileName + ".bak"));
        Assert.Equal(33, rig.Host.Vars.GetG(10));
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }

    [Fact]
    public void NewerAutomaticSavesCannotOvertakeAHeldWrite()
    {
        var queue = new AutomaticSaveQueue();
        var order = new List<int>();
        var errors = new List<Exception>();
        using var release = new ManualResetEventSlim(false);
        var cancellation = TestContext.Current.CancellationToken;
        queue.Enqueue(() =>
        {
            if (!release.Wait(TimeSpan.FromSeconds(10), cancellation)) throw new TimeoutException();
            order.Add(1);
        }, errors.Add);
        queue.Enqueue(() => order.Add(2), errors.Add);
        queue.Enqueue(() => order.Add(3), errors.Add);
        queue.Drain(errors.Add, wait: false);
        Assert.Empty(order);
        release.Set();
        for (int i = 4; i <= 30; i++)
        {
            int n = i;
            queue.Enqueue(() => order.Add(n), errors.Add);
        }

        queue.Drain(errors.Add, wait: true);
        Assert.Empty(errors);
        Assert.Equal(Enumerable.Range(1, 30), order);
    }

    [Fact]
    public void FailedSaveIsReportedOnOwnerThreadAndTheNextSaveStillRuns()
    {
        var queue = new AutomaticSaveQueue();
        int main = Environment.CurrentManagedThreadId;
        List<Exception> errors = [];
        bool ran = false;
        void Failed(Exception e)
        {
            Assert.Equal(main, Environment.CurrentManagedThreadId);
            errors.Add(e);
        }

        queue.Enqueue(() => throw new IOException("busy"), Failed);
        queue.Enqueue(() => ran = true, Failed);
        queue.Drain(Failed, wait: true);
        Assert.True(ran);
        Assert.Equal("busy", Assert.Single(errors).Message);
    }

    [Fact]
    public void ManualAndQuitSavesFlushAnAutomaticWriteBeforeReplacingIt()
    {
        var rig = new AppRig(savePath: FileName, writes: new AutomaticSaveQueue());
        rig.Services.SetGlobal(10, 1);
        rig.Services.CommitAutomatic();
        rig.Services.SetGlobal(10, 2);
        Assert.True(rig.Services.Commit());
        Assert.Equal(1, Mark(FileName + ".bak"));
        Assert.Equal(2, Mark(FileName));
        rig.Services.SetGlobal(10, 3);
        rig.Services.CommitAutomatic();
        rig.Services.SetGlobal(10, 4);
        Assert.True(rig.Services.CommitAtQuit());
        Assert.Equal(3, Mark(FileName + ".bak"));
        Assert.Equal(4, Mark(FileName));
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }

    [Fact]
    public void RecoveryRotatesTheRecoveredFileOnceEvenOnAnUnchangedExit()
    {
        var rig = new AppRig(savePath: FileName, writes: new AutomaticSaveQueue());
        rig.Services.Config.MusicVolume = 12;
        Assert.True(rig.Services.Commit());
        rig.Services.Config.MusicVolume = 34;
        Assert.True(rig.Services.Commit());
        Assert.Equal(12, Volume(".bak"));

        rig.Services.RefreshBackupAfterRecovery = true;
        Assert.True(rig.Services.CommitAtQuit());
        Assert.False(rig.Services.RefreshBackupAfterRecovery);
        Assert.Equal(34, Volume(".bak"));

        rig.Services.Config.MusicVolume = 56;
        rig.Services.CommitAutomatic();
        rig.Services.CommitSystemData();
        Assert.Equal(56, Volume());
        Assert.Equal(34, Volume(".bak"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedAutomaticSaveNotifiesOnceAndAQuitCanRecover(bool recovered)
    {
        string file = Path.Combine(_folder, "later", "save.dat");
        var rig = new AppRig(savePath: file, writes: new AutomaticSaveQueue());
        File.WriteAllText(Path.Combine(_folder, "later"), "blocked");
        List<string> paths = [];
        rig.Services.SaveFailed += (path, _) => paths.Add(path);
        rig.Services.RefreshBackupAfterRecovery = recovered;
        rig.Services.CommitAutomatic();
        Assert.Equal(recovered, rig.Services.RefreshBackupAfterRecovery);
        rig.Services.CommitAutomatic();
        rig.Services.FlushAutomaticSaves();
        Assert.Equal(file, Assert.Single(paths));
        File.Delete(Path.Combine(_folder, "later"));
        rig.Services.SetGlobal(10, 50);
        Assert.True(rig.Services.CommitAtQuit());
        Assert.False(rig.Services.RefreshBackupAfterRecovery);
        Assert.Equal(50, Mark(file));
    }

    [Fact]
    public void QuickSaveStartsBehindAnOlderWriteAndCanBeLoadedBeforeItFinishes()
    {
        var writes = new AutomaticSaveQueue();
        var rig = new AppRig(savePath: FileName, writes: writes);
        rig.Begin();
        rig.RunTo("beta line");
        rig.Services.FlushAutomaticSaves();
        int main = Environment.CurrentManagedThreadId;
        List<int> acknowledgements = [];
        var errors = new List<Exception>();
        using var gate = new ManualResetEventSlim(false);
        var cancellation = TestContext.Current.CancellationToken;
        writes.Enqueue(() =>
        {
            if (!gate.Wait(TimeSpan.FromSeconds(5), cancellation)) throw new TimeoutException();
        }, errors.Add);
        try
        {
            rig.Services.SetGlobal(10, 51);
            rig.Services.RequestQuickSave(() => acknowledgements.Add(Environment.CurrentManagedThreadId));
            rig.Services.RequestQuickSave(() => acknowledgements.Add(-1)); // cooldown
            Assert.True(rig.Services.HasQuickSave);
            rig.Services.SetGlobal(10, 52);
            rig.RunTo("gamma line");
            Assert.True(rig.Services.QuickLoad());
            rig.WaitFor("beta line");
            Assert.Empty(acknowledgements);
        }
        finally
        {
            gate.Set();
            rig.Services.FlushAutomaticSaves();
        }

        Assert.Empty(errors);
        Assert.Equal(main, Assert.Single(acknowledgements));
        Assert.Equal(51, Mark(FileName));
        Assert.True(SaveFile.FromBytes(File.ReadAllBytes(FileName)).HasSave(SaveStore.QuickSlot));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void OnlyTheCurrentScreenMayConfirmTheFinishedQuickSave(int change)
    {
        var rig = new AppRig(savePath: FileName, writes: new AutomaticSaveQueue());
        rig.Begin();
        var ui = new UiRoot(global::Tsuki.Tests.Synthetic.Ui.UiTestKit.Data(), rig.Services);
        ui.RequestQuickSave();
        Assert.Null(ui.Banner); // completion is observed at the next drain
        if (change == 1)
        {
            ui.Clear();
        }
        else if (change == 2)
        {
            ui.ShowBanner(BannerKind.Auto);
        }

        Assert.True(rig.Services.CommitAtQuit());
        if (change == 1)
        {
            Assert.Null(ui.Banner);
        }
        else
        {
            Assert.Equal(change == 0 ? BannerKind.QuickSave : BannerKind.Auto, ui.Banner!.Kind);
        }

        Assert.True(SaveFile.FromBytes(File.ReadAllBytes(FileName)).HasSave(SaveStore.QuickSlot));
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFailedQuickSaveRaisesAnErrorWithoutShowingSuccess(bool recovery)
    {
        string blocked = Path.Combine(_folder, "blocked");
        string destination = Path.Combine(blocked, "save.dat");
        var rig = new AppRig(savePath: destination, writes: new AutomaticSaveQueue());
        rig.Begin();
        rig.Services.FlushAutomaticSaves();
        if (Directory.Exists(blocked))
        {
            Directory.Move(blocked, Path.Combine(_folder, "old"));
        }

        File.WriteAllText(blocked, "no directory");
        List<string> errors = [];
        rig.Services.SaveFailed += (path, _) => errors.Add(path);
        rig.Services.RefreshBackupAfterRecovery = recovery;
        var ui = new UiRoot(global::Tsuki.Tests.Synthetic.Ui.UiTestKit.Data(), rig.Services);
        ui.RequestQuickSave();
        rig.Services.FlushAutomaticSaves();
        Assert.Null(ui.Banner);
        Assert.Equal(destination, Assert.Single(errors));
        Assert.True(rig.Services.HasQuickSave); // memory retained for a retry
        Assert.Equal(recovery, rig.Services.RefreshBackupAfterRecovery);
        File.Delete(blocked);
        Assert.True(rig.Services.CommitAtQuit());
        Assert.True(SaveFile.FromBytes(File.ReadAllBytes(destination)).HasSave(SaveStore.QuickSlot));
        Assert.Null(ui.Banner);
    }

    [Fact]
    public void TheCommitQueueAcknowledgesOnlySuccessfulSnapshotsAndKeepsTheirOrder()
    {
        var writes = new AutomaticSaveQueue();
        var results = new List<string>();
        void Failure(Exception e) => results.Add(e.Message);
        writes.Enqueue(() => throw new IOException("blocked"), Failure, () => results.Add("wrong"));
        writes.Enqueue(() => { }, Failure, () => results.Add("second"));
        writes.Enqueue(() => { }, Failure, () => results.Add("third"));
        writes.Drain(Failure, wait: true);
        Assert.Equal(["blocked", "second", "third"], results);
    }

    [Fact]
    public void AQuickSaveAcknowledgedByTheNormalPollHasItsOwnSnapshotAndBackup()
    {
        var writes = new AutomaticSaveQueue();
        var rig = new AppRig(savePath: FileName, writes: writes);
        rig.Begin();
        int completed = 0;
        rig.Services.SetGlobal(10, 41);
        rig.Services.RequestQuickSave(() => completed++);
        rig.Services.SetGlobal(10, 42);
        rig.Services.CommitAutomatic();
        Assert.True(SpinWait.SpinUntil(() =>
        {
            rig.Services.Tick();
            return completed == 1;
        }, TimeSpan.FromSeconds(5)));
        rig.Services.FlushAutomaticSaves();
        Assert.Equal(1, completed);
        Assert.Equal(42, Mark(FileName));
        Assert.Equal(41, Mark(FileName + ".bak"));
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);
}
