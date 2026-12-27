using Avalonia.Controls;
using Avalonia.Input;

namespace TauTick.UI;

public sealed record InventoryItem(string Status, string Name, string Detail)
{
    public override string ToString() => $"{Status} {Name} {Detail}";
}

public sealed record FolderItem(string Path, string Result, string Caption, IReadOnlyList<InventoryItem> Files)
{
    public override string ToString() => $"{Path} {Result}";
}

public partial class DataLibraryPanel : UserControl
{
    private IReadOnlyList<FolderItem> folders = [];
    private bool busy;
    private string status = "";
    public event Action<string?>? AddRequested;
    public event Action? RescanRequested, CancelRequested;

    public DataLibraryPanel() { InitializeComponent(); InitializeComponentState(); }

    private void InitializeComponentState()
    {
        Add.Click += (_, _) => AddRequested?.Invoke(FolderPath.Text);
        FolderPath.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            AddRequested?.Invoke(FolderPath.Text);
        };
        Rescan.Click += (_, _) => RescanRequested?.Invoke();
        Cancel.Click += (_, _) => CancelRequested?.Invoke();
        Folders.SelectionChanged += (_, _) => ShowFiles();
        ShowInventory(folders);
        ShowStatus(status, busy);
    }

    public void ShowInventory(IReadOnlyList<FolderItem> items, string? select = null)
    {
        select ??= (Folders.SelectedItem as FolderItem)?.Path;
        folders = items;
        Folders.ItemsSource = items;
        Folders.SelectedItem = items.FirstOrDefault(f => f.Path == select) ?? items.FirstOrDefault();
        Rescan.IsEnabled = !busy && items.Count > 0;
        ShowFiles();
    }

    private void ShowFiles()
    {
        var folder = Folders.SelectedItem as FolderItem;
        Files.ItemsSource = folder?.Files;
        Caption.Text = folder?.Caption;
        Empty.IsVisible = folders.Count == 0;
        Folders.IsVisible = !Empty.IsVisible;
        Caption.IsVisible = Files.IsVisible = folder != null;
    }

    public void ClearPath() => FolderPath.Text = null;

    public void ShowStatus(string message, bool scanning)
    {
        status = message;
        busy = scanning;
        Status.Text = message;
        ToolTip.SetTip(Status, message);
        FolderPath.IsEnabled = Add.IsEnabled = !busy;
        Rescan.IsEnabled = !busy && folders.Count != 0;
        Cancel.IsEnabled = busy;
    }
}
