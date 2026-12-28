using Tsuki.Launcher.Core;

namespace Tsuki.Tests.Synthetic.Launcher;

public sealed class LauncherFolderChoiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tsuki-k48-folder-choice-" + Guid.NewGuid().ToString("N"));

    public LauncherFolderChoiceTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void ACustomSaveAndBothStandardProfileLocationsAreProtectedFromSelfTests()
    {
        Assert.False(LauncherPaths.ForUser().SuitableForSelfTest);
        Assert.False(new LauncherPaths(Path.Combine(AppContext.BaseDirectory, "save")).SuitableForSelfTest);
        var clean = new LauncherPaths(_root);
        Assert.True(clean.SuitableForSelfTest);
        foreach (string name in new[] { "save.dat", "settings.ini", "trophies.ini" })
        {
            var paths = new LauncherPaths(Path.Combine(_root, name + "-case"));
            Directory.CreateDirectory(paths.DataDirectory);
            File.WriteAllText(Path.Combine(paths.DataDirectory, name), "existing");
            Assert.False(paths.SuitableForSelfTest);
        }
    }

    [Fact]
    public void ProbingAnExistingProfileDoesNotTouchAnUnrelatedFile()
    {
        string sentinel = Path.Combine(_root, ".write_test");
        File.WriteAllText(sentinel, "keep me");
        Assert.Null(SaveTools.ProbeWritable(_root));
        Assert.Equal("keep me", File.ReadAllText(sentinel));
        Assert.Equal([sentinel], Directory.GetFiles(_root));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task AcceptedFoldersAreRememberedAndRejectedFoldersDoNotReplaceThem()
    {
        var paths = new LauncherPaths(Path.Combine(_root, "profile"));
        string game = Path.Combine(_root, "CUSA47999");
        Directory.CreateDirectory(Path.Combine(game, "image"));
        Directory.CreateDirectory(Path.Combine(game, "sce_sys"));
        File.WriteAllBytes(Path.Combine(game, "eboot.bin"), new byte[4096]);
        File.WriteAllBytes(Path.Combine(game, "sce_sys", "param.sfo"), GameFolderTests.Sfo(("APP_VER", "01.00"), ("CONTENT_ID", "HP3279-CUSA47999_00-GAME000TSUKIHIME"), ("TITLE", "TSUKIHIME")));
        LauncherFolderChoice accepted = await LauncherFolderChoice.ChooseAsync(paths, game);
        Assert.True(accepted.Accepted);
        Assert.True(accepted.Saved);
        Assert.Equal(Path.GetFullPath(game), paths.ReadGameDirectory());
        LauncherFolderChoice rejected = await LauncherFolderChoice.ChooseAsync(paths, Path.Combine(_root, "nowhere"));
        Assert.False(rejected.Accepted);
        Assert.False(rejected.Saved);
        Assert.Contains("not remembered", rejected.Message, StringComparison.Ordinal);
        Assert.Equal(Path.GetFullPath(game), paths.ReadGameDirectory());
    }

    [Fact]
    public void LauncherLanguageIsIndependentAndBadFilesDoNotBlockStartup()
    {
        string folder = Path.Combine(_root, "应用 数据 ü");
        string file = Path.Combine(folder, LauncherLocale.FileName);
        Assert.True(LauncherLocale.Load(folder, "zh-Hans"));
        Assert.False(Directory.Exists(folder));
        Assert.True(LauncherLocale.TrySave(folder, true));
        string settings = Path.Combine(folder, "settings.ini");
        const string original = "# untouched\nlanguage=ja\nenhance_4k=off\nframe_limit=137\n";
        File.WriteAllText(settings, original);
        Assert.True(LauncherLocale.Load(folder, "en-GB"));
        Assert.True(LauncherLocale.TrySave(folder, false));
        Assert.False(LauncherLocale.Load(folder, "zh-CN"));
        Assert.Equal("en", File.ReadAllText(file));
        Assert.Equal(original, File.ReadAllText(settings));

        File.WriteAllText(file, "zh".PadRight(128));
        Assert.False(LauncherLocale.Load(folder, "fr"));
        File.WriteAllBytes(file, [0x00, 0xff, 0xfe]);
        Assert.True(LauncherLocale.Load(folder, "zh-CN"));
        using var locked = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.False(LauncherLocale.TrySave(folder, true));
        Assert.True(LauncherLocale.Load(folder, "zh-Hant"));
        Assert.False(LauncherLocale.TrySave(settings, true));
        Assert.Equal(original, File.ReadAllText(settings));
    }
}
