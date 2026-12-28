using System.Windows.Controls;
using System.Windows.Data;

namespace Tsuki.Launcher.Views;

/// <summary>Commits a settings selection only when WPF has finished changing the selected row.</summary>
public sealed class SettingsListBox : ListBox
{
    /// <inheritdoc/>
    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        base.OnSelectionChanged(e);
        if (!IsLoaded)
        {
            return;
        }

        // A normal two-way binding invokes the setter while Selector is still updating
        // SelectedIndex, SelectedItem and IsSelected. A failed save or list replacement
        // at that point can leave those three disagreeing, or start a second selection.
        var binding = GetBindingExpression(SelectedItemProperty) ?? GetBindingExpression(SelectedIndexProperty);
        if (binding is not { IsDirty: true, ParentBinding.UpdateSourceTrigger: UpdateSourceTrigger.Explicit })
        {
            return;
        }

        if (e.AddedItems.Count == 1)
        {
            binding.UpdateSource();
        }
        else if (SelectedIndex < 0)
        {
            // Ctrl-click can clear a single selection. It is not a new setting. A monitor
            // change can also clear the row, so wait for the new source and ask the model
            // again. A custom size or a size that no longer fits correctly stays unselected.
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (IsLoaded && SelectedIndex < 0 && binding.Status == BindingStatus.Active)
                {
                    binding.UpdateTarget();
                }
            }, System.Windows.Threading.DispatcherPriority.DataBind);
        }
    }
}
