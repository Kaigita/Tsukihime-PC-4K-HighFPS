using Tsuki.Launcher.Core;

namespace Tsuki.Tests.Synthetic.Launcher;

public sealed class LauncherLocaleTests
{
    [Theory]
    [InlineData(null, null, false)]
    [InlineData("", "", false)]
    [InlineData("", "en-US", false)]
    [InlineData(null, "de-DE", false)]
    [InlineData(null, "ja-JP", false)]
    [InlineData(null, "zh", true)]
    [InlineData(null, "zh-Hans", true)]
    [InlineData(null, "zh-Hant-HK", true)]
    [InlineData(null, "zh-CN", true)]
    [InlineData(null, "zh-TW", true)]
    [InlineData(" en\n", "zh-CN", false)]
    [InlineData(" ZH ", "fr-FR", true)]
    [InlineData("broken", "zh-SG", true)]
    [InlineData("broken", "en-ZH", false)]
    public void ExplicitSelectionThenWindowsUiThenEnglish(string? preference, string? environment, bool expected)
        => Assert.Equal(expected, LauncherLocale.IsChinese(preference, environment));

    [Fact]
    public void TranslatedChecksKeepTheSameButtonsWarningsAndFileNames()
    {
        var saves = new SaveSummary(true, 2, 2, null, null);
        string[] missing = ["avutil-test.dll"];
        string[] gpu = ["Adapter é 中文"];
        var folder = GameFolderCheck.NotSet;
        var rows = ReadyCheck.Build(folder, GameLauncher.AppFileName, missing, gpu, saves);
        foreach (var row in rows)
        {
            var translated = ChineseUi.Localize(row, folder, GameLauncher.AppFileName, missing, gpu, saves);
            Assert.NotEqual(row.Title, translated.Title);
            Assert.Equal(row.State, translated.State);
            Assert.Equal(row.Fix, translated.Fix);
            Assert.NotEmpty(translated.Detail);
            Assert.DoesNotContain("%APPDATA%", row.Detail, StringComparison.Ordinal);
            if (row.Title == "Game program")
            {
                Assert.Contains(missing[0], translated.Detail, StringComparison.Ordinal);
            }

            if (row.Title == "Graphics")
            {
                Assert.Contains(gpu[0], translated.Detail, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void EveryLocalizedControlHasBothTextsAndOnlyOneLanguageButtonIsAdded()
    {
        var catalog = UiCatalog.Resources.ToDictionary(r => "Ui." + r.Key, StringComparer.Ordinal);
        var launcher = Path.Combine(Repo.Src, "Tsuki.Launcher");
        var files = new[] { launcher, Path.Combine(launcher, "Views"), Path.Combine(launcher, "Themes") }
            .SelectMany(d => Directory.EnumerateFiles(d, "*.xaml"));
        var keys = new HashSet<string>(StringComparer.Ordinal);
        int buttons = 0;
        foreach (string file in files)
        {
            var page = System.Xml.Linq.XDocument.Load(file);
            foreach (var element in page.Descendants())
            {
                foreach (var attribute in element.Attributes())
                {
                    if (attribute.Value.StartsWith("{DynamicResource Ui.", StringComparison.Ordinal))
                    {
                        string key = attribute.Value["{DynamicResource ".Length..^1];
                        var text = catalog[key];
                        Assert.False(string.IsNullOrWhiteSpace(text.English));
                        Assert.False(string.IsNullOrWhiteSpace(text.Chinese));
                        keys.Add(key);
                    }

                    if (attribute.Name.LocalName == "Click" && attribute.Value == "OnSwitchLanguage")
                    {
                        buttons++;
                        Assert.Equal("{DynamicResource Ui.SwitchLanguage}", (string?)element.Attribute("AutomationProperties.Name"));
                    }
                }
            }
        }

        Assert.Equal(1, buttons);
        Assert.Equal(catalog.Keys.Order(StringComparer.Ordinal), keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void KeyActionsAndAchievementDefaultsHaveTranslationsButUnknownDataPassesThrough()
    {
        Assert.All(KeyTable.Rows, row => Assert.NotEqual(row.Action, UiLabels.Translate(row.Action)));
        for (int id = 0; id < 30; id++)
        {
            string name = LauncherTexts.AchievementFallbackName(id);
            string detail = LauncherTexts.AchievementDetail(id);
            Assert.NotEqual(name, UiLabels.Translate(name));
            Assert.NotEqual(detail, UiLabels.Translate(detail));
        }

        Assert.Equal("A custom label", UiLabels.Translate("A custom label"));
        Assert.Equal("PlayStation", UiLabels.Translate("PlayStation"));
    }
}
