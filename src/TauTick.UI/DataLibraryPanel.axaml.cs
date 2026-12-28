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

public sealed record CacheLine(string Heading, string Detail)
{
    public override string ToString() => $"{Heading} {Detail}";
}

public sealed record CacheScope(string Label, string? Folder = null, IReadOnlyList<string>? Files = null)
{
    public override string ToString() => Label;
}

public partial class DataLibraryPanel : UserControl
{
    private IReadOnlyList<FolderItem> folders = [];
    private bool busy;
    private string status = "";
    public event Action<string?>? AddRequested;
    public event Action? ImportRequested, RescanRequested, CancelRequested;
    public event Action<CacheScope>? PreviewRequested;
    public event Action? CheckRequested, ClearRequested, RebuildRequested, CacheClosed;
    public bool Managing => Maintenance.IsVisible;

    public DataLibraryPanel() { InitializeComponent(); InitializeComponentState(); }

    private void InitializeComponentState()
    {
        Import.Click += (_, _) => ImportRequested?.Invoke();
        Add.Click += (_, _) => AddRequested?.Invoke(FolderPath.Text);
        FolderPath.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            AddRequested?.Invoke(FolderPath.Text);
        };
        Rescan.Click += (_, _) => RescanRequested?.Invoke();
        Cancel.Click += (_, _) => CancelRequested?.Invoke();
        Manage.Click += (_, _) => OpenCache();
        Back.Click += (_, _) => CloseCache();
        Scope.SelectionChanged += (_, _) => RequestPreview();
        Refresh.Click += (_, _) => RequestPreview();
        Stop.Click += (_, _) => CancelRequested?.Invoke();
        Check.Click += (_, _) => CheckRequested?.Invoke();
        Clear.Click += (_, _) => ClearRequested?.Invoke();
        Rebuild.Click += (_, _) => RebuildRequested?.Invoke();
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

    private void OpenCache()
    {
        List<CacheScope> choices = [];
        if (Folders.SelectedItem is FolderItem folder)
        {
            var files = Files.SelectedItems!.Cast<InventoryItem>().Select(f => f.Name).ToArray();
            if (files.Length > 0) choices.Add(new($"Selected recordings ({files.Length})", folder.Path, files));
            choices.Add(new("Selected folder", folder.Path));
        }
        choices.Add(new("Whole library"));
        Scope.ItemsSource = choices;
        Inventory.IsVisible = false;
        Maintenance.IsVisible = true;
        Scope.SelectedIndex = 0;
        Back.Focus();
    }

    public void CloseCache()
    {
        if (!Managing || Stop.IsVisible) return;
        Maintenance.IsVisible = false;
        Inventory.IsVisible = true;
        Scope.ItemsSource = null;
        Details.ItemsSource = null;
        Manage.Focus();
        CacheClosed?.Invoke();
    }

    private void RequestPreview()
    {
        if (Managing && Scope.SelectedItem is CacheScope choice) PreviewRequested?.Invoke(choice);
    }

    public void ShowCacheProgress(string message, bool loadingPreview = false)
    {
        if (loadingPreview)
        {
            Totals.Text = "";
            Details.ItemsSource = null;
        }
        Feedback.Text = message;
        ToolTip.SetTip(Feedback, message);
        Scope.IsEnabled = Back.IsEnabled = false;
        Check.IsVisible = Clear.IsVisible = Rebuild.IsVisible = Refresh.IsVisible = false;
        Stop.IsVisible = true;
    }

    public void ShowCache(string totals, IReadOnlyList<CacheLine> lines, string message,
        bool canCheck = false, bool canClear = false, bool canRebuild = false, bool results = false)
    {
        Totals.Text = totals;
        Details.ItemsSource = lines;
        if (lines.Count != 0) Details.ScrollIntoView(0);
        CacheHint.IsVisible = !results;
        Feedback.Text = message;
        ToolTip.SetTip(Feedback, message);
        Scope.IsEnabled = Back.IsEnabled = true;
        Check.IsVisible = Clear.IsVisible = Rebuild.IsVisible = !results;
        Check.IsEnabled = canCheck;
        Clear.IsEnabled = canClear;
        Rebuild.IsEnabled = canRebuild;
        Stop.IsVisible = false;
        Refresh.IsVisible = results;
    }

    public void ShowStatus(string message, bool scanning)
    {
        status = message;
        busy = scanning;
        Status.Text = message;
        ToolTip.SetTip(Status, message);
        FolderPath.IsEnabled = Import.IsEnabled = Add.IsEnabled = Manage.IsEnabled = !busy;
        Rescan.IsEnabled = !busy && folders.Count != 0;
        Cancel.IsEnabled = busy;
    }
}
