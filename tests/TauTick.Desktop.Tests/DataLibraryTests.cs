using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TauTick.UI;

namespace TauTick.Desktop.Tests;

public sealed class DataLibraryTests
{
    [AvaloniaFact]
    public async Task WorkspaceOpensModelessInventoryAndRetainsChart()
    {
        var main = new MainWindow();
        main.Show();
        try
        {
            var chart = main.Chart;
            var header = Assert.Single(main.GetVisualDescendants().OfType<WindowHeader>());
            void Open() => header.FindControl<MenuItem>("Library")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Open();
            Open();
            var library = Assert.Single(main.OwnedWindows.OfType<DataLibraryWindow>());
            Assert.True(main.IsEnabled);
            Assert.Same(chart, main.Chart);
            await Wait((DataLibraryPanel)library.Content!);
        }
        finally { main.Close(); }
    }

    [AvaloniaFact]
    public async Task FolderAddsPersistShareWithResearchAndRetryMissingRecordings()
    {
        var profile = Directory.CreateTempSubdirectory("tau-library-ui-");
        string source = profile.CreateSubdirectory("recordings").FullName;
        string path = Path.Combine(source, "sample.dbn.zst");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "replay-price-history.mbo.dbn.zst"), path);
        var library = new DataLibraryWindow(profile.FullName);
        try
        {
            library.Show();
            var panel = (DataLibraryPanel)library.Content!;
            await Wait(panel);
            Assert.False(panel.FindControl<Button>("Rescan")!.IsEnabled);
            panel.FindControl<TextBox>("FolderPath")!.Text = source;
            panel.FindControl<Button>("Add")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(panel);
            Assert.Single(DesktopStorage.History(profile.FullName).Discover("ESZ2023", TestContext.Current.CancellationToken));
            library.Close();
            File.Delete(path);
            library = new DataLibraryWindow(profile.FullName);
            library.Show();
            panel = (DataLibraryPanel)library.Content!;
            await Wait(panel);
            InventoryItem FileRow() => Assert.IsType<InventoryItem>(Assert.Single(panel.FindControl<ListBox>("Files")!.Items));
            Assert.Equal("New", FileRow().Status);
            Assert.Contains("ESZ2023", FileRow().Detail);
            panel.FindControl<Button>("Rescan")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(panel);
            Assert.Equal("Missing", FileRow().Status);
        }
        finally { library.Close(); profile.Delete(true); }
    }

    private static async Task Wait(DataLibraryPanel panel)
    {
        var add = panel.FindControl<Button>("Add")!;
        for (int i = 0; i < 1000 && !add.IsEnabled; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(add.IsEnabled, panel.FindControl<TextBlock>("Status")!.Text);
    }
}
