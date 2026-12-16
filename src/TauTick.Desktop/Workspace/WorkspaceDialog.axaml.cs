using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace TauTick.Desktop.Workspace;

internal sealed record WorkspaceChoice(string? Name = null, string? File = null);

internal partial class WorkspaceDialog : Window
{
    public WorkspaceDialog() => InitializeComponent();

    internal WorkspaceDialog(bool save, string current, IReadOnlyList<string> names) : this()
    {
        Title = save ? "Save workspace" : "Load workspace";
        Description.Text = save ? "Save all windows, tabs and charts under a name."
            : "Loading replaces all windows and discards unsaved changes. Choose a saved workspace or browse for a layout file.";
        WorkspaceName.IsVisible = save;
        BrowseWorkspace.IsVisible = !save;
        SavedWorkspaces.ItemsSource = names;
        WorkspaceName.Text = current;
        void Update()
        {
            var replace = save && names.Contains(WorkspaceName.Text);
            ConfirmWorkspace.Content = save ? (replace ? "Replace" : "Save") : "Load";
            ConfirmWorkspace.IsEnabled = save ? !string.IsNullOrWhiteSpace(WorkspaceName.Text) : SavedWorkspaces.SelectedItem is string;
            Message.Text = replace ? "This will replace the saved workspace with that name."
                : !save && names.Count == 0 ? "No named workspaces found." : null;
        }
        SavedWorkspaces.SelectionChanged += (_, _) =>
        {
            if (SavedWorkspaces.SelectedItem is string name) WorkspaceName.Text = name;
            Update();
        };
        WorkspaceName.TextChanged += (_, _) => Update();
        void Confirm() => Close(new WorkspaceChoice(Name: save ? WorkspaceName.Text : (string?)SavedWorkspaces.SelectedItem));
        ConfirmWorkspace.Click += (_, _) => Confirm();
        // ListBox consumes Return before the window's default button sees it.
        SavedWorkspaces.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || !ConfirmWorkspace.IsEnabled) return;
            e.Handled = true;
            Confirm();
        }, RoutingStrategies.Tunnel);
        CancelWorkspace.Click += (_, _) => Close();
        BrowseWorkspace.Click += async (_, _) =>
        {
            try
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "Load workspace",
                    FileTypeFilter = [new FilePickerFileType("Workspace layout") { Patterns = ["*.json", "*.backup"] }]
                });
                using var file = files.FirstOrDefault();
                if (file is null) return;
                if (file.TryGetLocalPath() is { } path) Close(new WorkspaceChoice(File: path));
                else Message.Text = "Choose a local workspace file.";
            }
            catch (Exception)
            {
                Message.Text = "The file picker could not open this workspace.";
            }
        };
        Opened += (_, _) =>
        {
            if (save) { WorkspaceName.Focus(); WorkspaceName.SelectAll(); }
            else SavedWorkspaces.Focus();
        };
        Update();
    }
}
