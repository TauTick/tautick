using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using TauTick.Adapters.Databento;

namespace TauTick.Desktop.Workspace;

internal static class ContractPicker
{
    internal static async Task<RecordedContract?> Choose(Window owner, IReadOnlyList<RecordedContract> contracts, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var list = new ListBox { ItemsSource = contracts, SelectedIndex = 0 };
        var accept = new Button { Classes = { "tau", "primary" }, Content = "Open contract", IsDefault = true };
        var cancel = new Button { Classes = { "tau" }, Content = "Cancel", IsCancel = true };
        var actions = new StackPanel { Margin = new(0, 12, 0, 0), Orientation = Orientation.Horizontal, Spacing = 8, Children = { accept, cancel } };
        DockPanel.SetDock(actions, Avalonia.Controls.Dock.Bottom);
        var dialog = new Window
        {
            Title = "Choose a contract", Width = 330, Height = 320, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new DockPanel { Margin = new Thickness(16), Children = { actions, list } }
        };
        accept.Click += (_, _) => dialog.Close(list.SelectedItem);
        cancel.Click += (_, _) => dialog.Close();
        using var registration = stop.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (dialog.IsVisible) dialog.Close(); }));
        return await dialog.ShowDialog<RecordedContract?>(owner);
    }
}
