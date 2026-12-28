using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;

namespace Tsuki.Launcher.Views;

/// <summary>Commits a settings selection only when WPF has finished changing the selected row.</summary>
public sealed class SettingsListBox : ListBox
{
    /// <inheritdoc/>
    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        base.OnSelectionChanged(e);
        SettingsSelection.Commit(this, e);
    }
}

/// <summary>The non-editable window preset picker on the Play page.</summary>
public sealed class SettingsComboBox : ComboBox
{
    /// <summary>Drop a pending choice if the game changes mode or display.</summary>
    public SettingsComboBox()
    {
        IsEnabledChanged += (_, _) =>
        {
            if (!IsEnabled && IsDropDownOpen)
            {
                IsDropDownOpen = false;
            }
        };
    }

    /// <inheritdoc/>
    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        base.OnSelectionChanged(e);
        SettingsSelection.Commit(this, e);
    }

    /// <inheritdoc/>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // The Play button is the page default. Enter on a closed picker belongs here.
        if (e.Key == Key.Enter && !IsDropDownOpen && IsEnabled)
        {
            e.Handled = true;
            IsDropDownOpen = true;
            return;
        }

        base.OnPreviewKeyDown(e);
    }
}

internal static class SettingsSelection
{
    internal static void Commit(Selector control, SelectionChangedEventArgs e)
    {
        if (!control.IsLoaded)
        {
            return;
        }

        // A normal two-way binding invokes the setter while Selector is still updating
        // SelectedIndex, SelectedItem and IsSelected. A failed save or list replacement
        // at that point can leave those three disagreeing, or start a second selection.
        var binding = control.GetBindingExpression(Selector.SelectedItemProperty) ?? control.GetBindingExpression(Selector.SelectedIndexProperty);
        if (binding is not { IsDirty: true, ParentBinding.UpdateSourceTrigger: UpdateSourceTrigger.Explicit })
        {
            return;
        }

        if (e.AddedItems.Count == 1)
        {
            binding.UpdateSource();
        }
        else if (control.SelectedIndex < 0)
        {
            // Ctrl-click can clear a single selection. It is not a new setting. A monitor
            // change can also clear the row, so wait for the new source and ask the model
            // again. A custom size or a size that no longer fits correctly stays unselected.
            _ = control.Dispatcher.InvokeAsync(() =>
            {
                if (control.IsLoaded && control.SelectedIndex < 0 && binding.Status == BindingStatus.Active)
                {
                    binding.UpdateTarget();
                }
            }, System.Windows.Threading.DispatcherPriority.DataBind);
        }
    }
}
