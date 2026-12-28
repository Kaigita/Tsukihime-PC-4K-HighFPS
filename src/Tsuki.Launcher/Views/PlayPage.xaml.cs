using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Tsuki.Launcher.Views;

/// <summary>The Play page, with the original quick settings and two independent enhancements.</summary>
public partial class PlayPage : UserControl
{
    private bool _syncing;

    /// <summary>Creates the page.</summary>
    public PlayPage()
    {
        InitializeComponent();
        SizeChanged += (_, _) => FitPage();
        // Reserve space for both controls at the minimum width, also with the English caption.
        FullscreenRow.SizeChanged += (_, e) =>
            SizeLabel.SetResourceReference(TextBlock.TextProperty, e.NewSize.Width < 350 ? "Ui.CompactSize" : "Ui.WindowSize");
    }

    private void FitPage()
    {
        if (DataContext is not LauncherModel { LocalEdition: true })
        {
            Hero.Height = 274;
            return;
        }

        // Fit every regular quick action even at the original 960 × 600 minimum.
        // Errors may need extra lines, so the upstream scroll viewer is still present.
        bool compact = ActualHeight < 550;
        double available = ActualHeight - (compact ? 346 : 390);
        Hero.Height = Math.Clamp(available, 116, Math.Max(248, ActualWidth * 0.28));
        Enhancements.Padding = compact ? new Thickness(18, 8, 18, 8) : new Thickness(22, 14, 22, 14);
        Enhancements.Margin = Cards.Margin = new Thickness(0, compact ? 10 : 14, 0, 0);
        Quick.Padding = Checks.Padding = compact ? new Thickness(16, 10, 16, 10) : new Thickness(22, 18, 22, 20);
        FullscreenRow.Margin = PromptsLabel.Margin = new Thickness(0, compact ? 6 : 13, 0, 0);
    }

    private void OnEnhancement(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _syncing || DataContext is not LauncherModel { LocalEdition: true } model || sender is not CheckBox toggle)
        {
            return;
        }

        _syncing = true;
        try
        {
            bool uhd = toggle == Enhance4KSwitch;
            if (uhd)
            {
                model.SetEnhance4K(toggle.IsChecked == true);
            }
            else
            {
                model.SetHighFrameRate(toggle.IsChecked == true);
            }

            // On write failure the source value has not changed, so explicitly undo the click.
            bool saved = uhd ? model.Enhance4K : model.HighFrameRate;
            if (toggle.IsChecked != saved)
            {
                toggle.SetCurrentValue(CheckBox.IsCheckedProperty, saved);
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void FinishCap(string? text)
    {
        if (_syncing || !IsLoaded || DataContext is not LauncherModel { LocalEdition: true } model)
        {
            return;
        }

        _syncing = true;
        try
        {
            if (text is not null && !string.Equals(text, model.FrameLimitText, StringComparison.Ordinal))
            {
                model.SetFrameLimit(text);
            }

            string saved = model.FrameLimitText;
            FrameCap.SetCurrentValue(ComboBox.SelectedItemProperty, FrameCap.Items.Contains(saved) ? saved : null);
            FrameCap.SetCurrentValue(ComboBox.TextProperty, saved);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnCapSelection(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing && IsLoaded && FrameCap.IsKeyboardFocusWithin && !FrameCap.IsDropDownOpen && e.AddedItems is [string value])
        {
            FinishCap(value);
        }
    }

    private void OnCapClosed(object? sender, EventArgs e) => FinishCap(FrameCap.SelectedItem as string ?? FrameCap.Text);

    private void OnCapBlur(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!FrameCap.IsDropDownOpen && !FrameCap.IsKeyboardFocusWithin)
        {
            FinishCap(FrameCap.Text);
        }
    }

    private void OnCapKey(object sender, KeyEventArgs e)
    {
        if (!FrameCap.IsDropDownOpen && e.Key is Key.Enter or Key.Escape)
        {
            e.Handled = true;
            FinishCap(e.Key == Key.Enter ? FrameCap.Text : null);
        }
    }
}
