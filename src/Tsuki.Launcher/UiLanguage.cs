using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using Tsuki.Launcher.Core;

namespace Tsuki.Launcher;

/// <summary>Swap strings in place. Pages, user input, selection and the game profile stay alive.</summary>
internal sealed class UiLanguage : INotifyPropertyChanged
{
    internal ResourceDictionary Strings { get; } = new();

    internal static UiLanguage Current { get; } = new();

    public bool Chinese { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Apply(bool chinese)
    {
        var next = new ResourceDictionary();
        foreach (var (key, english, translated) in UiCatalog.Resources)
        {
            next.Add("Ui." + key, chinese ? translated : english);
        }

        if (Strings.MergedDictionaries.Count == 0)
        {
            Strings.MergedDictionaries.Add(next);
            Application.Current.Resources.MergedDictionaries.Add(Strings);
        }
        else
        {
            Strings.MergedDictionaries[0] = next;
        }

        Chinese = chinese;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Chinese)));
    }
}

/// <summary>One-way localization of launcher-owned labels in item templates, including cached pages.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class UiLabelExtension(string path) : MarkupExtension
{
    /// <inheritdoc/>
    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new MultiBinding
        {
            Mode = BindingMode.OneWay,
            Converter = LabelConverter.Instance,
            Bindings =
            {
                new Binding(path),
                new Binding(nameof(UiLanguage.Chinese)) { Source = UiLanguage.Current },
            },
        };
        return binding.ProvideValue(serviceProvider);
    }

    private sealed class LabelConverter : IMultiValueConverter
    {
        internal static readonly LabelConverter Instance = new();

        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            bool zh = values[1] is true;
            return values[0] switch
            {
                MonitorEntry m => zh ? $"显示器 {m.Index}  ·  {m.Width} × {m.Height}{(m.Primary ? "  ·  主显示器" : string.Empty)}" : m.Label,
                BackupRow b => zh ? $"{ChineseUi.Save(b.Info.Save)}  ·  {GameFolderCheck.FormatSize(b.Info.Bytes)}" : b.Detail,
                string label => zh ? UiLabels.Translate(label) : label,
                _ => string.Empty,
            };
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}

public sealed partial class LauncherModel
{
    private bool Chinese => LocalEdition && UiLanguage.Current.Chinese;

    /// <summary>Do not write a preference into a profile being copied or retired.</summary>
    public bool CanSwitchLanguage => LocalEdition && !_portableBusy && !_profileRestartRequired;

    /// <summary>Only a manual switch creates an override. Automatic startup never writes a locale.</summary>
    public void SwitchLanguage()
    {
        if (!CanSwitchLanguage || OverlayVisible)
        {
            return;
        }

        UiLanguage.Current.Apply(!Chinese);
        // A language switch during the first scan must not invent missing game files.
        if (_readyRows.Count > 0)
        {
            RebuildDerived();
        }
        RefreshLanguageLabels();
        if (!LauncherLocale.TrySave(DataDirectory, Chinese))
        {
            ShowToast(Chinese ? "无法保存启动器语言，本次切换仅在当前会话生效。" : "Could not save the launcher language. The change lasts until you close the launcher.");
        }
    }

    private void RefreshLanguageLabels()
    {
        // Never push a translated label back through the two-way game language, device or path bindings.
        Raise(nameof(FrameRateOptions));
        Raise(nameof(FrameLimitText));
        Raise(nameof(FrameLimitTip));
        Raise(nameof(ReadyRows));
        Raise(nameof(ReadySummary));
        Raise(nameof(LauncherVersion));
        Raise(nameof(FolderMessage));
        Raise(nameof(StatusText));
        Raise(nameof(TitleText));
        Raise(nameof(BuildDetail));
        Raise(nameof(ChecksText));
        Raise(nameof(ContentsText));
        Raise(nameof(GameChip));
        Raise(nameof(SaveText));
        Raise(nameof(AchievementCountLine));
        Raise(nameof(ProgramIconDescription));
    }
}
