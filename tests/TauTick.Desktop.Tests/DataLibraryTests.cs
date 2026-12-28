using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TauTick.Desktop.Workspace;
using TauTick.MarketData;
using TauTick.UI;

namespace TauTick.Desktop.Tests;

public sealed class DataLibraryTests
{
    [AvaloniaFact]
    public async Task ChartCalendarAcceptsTheFirstKeyAndCanCloseDuringCatalogRefresh()
    {
        var chart = new ChartDocument(Guid.NewGuid());
        var main = new Window { Content = new ChartView(chart), Width = 1200, Height = 800 };
        main.Show();
        try
        {
            var opener = Assert.Single(main.GetVisualDescendants().OfType<ChartToolbar>()).FindControl<Button>("OpenCsv")!;
            foreach (bool type in new[] { false, true })
            {
                opener.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var dialog = Assert.Single(main.OwnedWindows.OfType<HistoryPickerWindow>());
                var picker = Assert.IsType<HistoryPicker>(dialog.Content);
                var filter = picker.FindControl<TextBox>("Filter")!;
                Assert.True(filter.IsFocused);
                if (type)
                {
                    dialog.KeyTextInput("es");
                    Assert.Equal("es", filter.Text);
                }
                dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                await Task.Yield();
                Assert.Empty(main.OwnedWindows);
                Assert.Null(chart.Source);
                Assert.True(opener.IsFocused);
            }
        }
        finally { main.Close(); chart.Close(); }
    }

    [AvaloniaFact]
    public async Task CalendarFolderDialogAcceptsTabAndReturnsToTheFilterOnEscape()
    {
        var profile = Directory.CreateTempSubdirectory("tau-calendar-folders-");
        var calendar = new HistoryPickerWindow(profile.FullName, ChartTimeframe.M15);
        calendar.Show();
        try
        {
            var picker = Assert.IsType<HistoryPicker>(calendar.Content);
            var folders = picker.FindControl<Button>("Folders")!;
            var filter = picker.FindControl<TextBox>("Filter")!;
            async Task WaitForCalendar()
            {
                for (int i = 0; i < 1000 && !folders.IsEnabled; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
                Assert.True(folders.IsEnabled);
                Assert.True(filter.IsFocused);
            }
            await WaitForCalendar();
            calendar.KeyTextInput("es");
            foreach (bool enterPath in new[] { false, true })
            {
                folders.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var library = Assert.Single(calendar.OwnedWindows.OfType<DataLibraryWindow>());
                Assert.True(library.IsDialog);
                var panel = Assert.IsType<DataLibraryPanel>(library.Content);
                await Wait(panel);
                if (enterPath)
                {
                    library.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    var path = panel.FindControl<TextBox>("FolderPath")!;
                    Assert.True(path.IsFocused);
                    library.KeyTextInput(profile.FullName);
                    Assert.Equal(profile.FullName, path.Text);
                }
                library.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                await Task.Yield();
                Assert.Empty(calendar.OwnedWindows);
                await WaitForCalendar();
                Assert.Equal("es", filter.Text);
            }
        }
        finally { calendar.Close(); profile.Delete(true); }
    }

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
            Assert.False(library.IsDialog);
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

    [AvaloniaFact]
    public async Task ConfirmedActionsRefreshTheirPreviewAndReportMissingOriginals()
    {
        var profile = Directory.CreateTempSubdirectory("tau-library-maintenance-");
        var folder = profile.CreateSubdirectory("recordings").FullName;
        var path = Path.Combine(folder, "sample.dbn.zst");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "replay-price-history.mbo.dbn.zst"), path);
        var history = DesktopStorage.History(profile.FullName);
        var stop = TestContext.Current.CancellationToken;
        var window = new DataLibraryWindow(profile.FullName);
        try
        {
            history.AddFolder(folder, stop);
            var start = new DateTimeOffset(2023, 11, 14, 12, 0, 0, TimeSpan.Zero);
            await history.GetBarsAsync(new("ESZ2023", start, start.AddMinutes(2)), TimeSpan.FromMinutes(1), stop);
            window.Show();
            var panel = Assert.IsType<DataLibraryPanel>(window.Content);
            await Wait(panel);
            async Task Click(string name)
            {
                var button = panel.FindControl<Button>(name)!;
                Assert.True(button.IsEnabled && button.IsVisible, name);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for (int i = 0; i < 500 && panel.FindControl<Button>("Stop")!.IsVisible; i++)
                    await Task.Delay(10, stop);
                Assert.False(panel.FindControl<Button>("Stop")!.IsVisible);
            }
            string Totals() => panel.FindControl<TextBlock>("Totals")!.Text!;
            panel.FindControl<ListBox>("Files")!.SelectedIndex = 0;
            await Click("Manage");
            Assert.Contains("2 series", Totals());
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.False(panel.Managing);
            Assert.True(history.PreviewCache(cancellation: stop).ReclaimableBytes > 0);
            await Click("Manage");
            await Click("Clear");
            Assert.Contains("2 cleared", Totals());
            await Click("Refresh");
            Assert.Contains("0 B reclaimable", Totals());
            await Click("Rebuild");
            Assert.Contains("2 rebuilt", Totals());
            await Click("Refresh");
            File.Delete(path);
            await Click("Check");
            Assert.Contains("1 missing", Totals());
            Assert.Contains("2 verified", Totals());
            await Click("Back");
            await Wait(panel);
            Assert.Contains("Verify on load", panel.FindControl<ListBox>("Files")!.Items[0]!.ToString());
        }
        finally { window.Close(); profile.Delete(true); }
    }

    private static async Task Wait(DataLibraryPanel panel)
    {
        var add = panel.FindControl<Button>("Add")!;
        for (int i = 0; i < 1000 && !add.IsEnabled; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(add.IsEnabled, panel.FindControl<TextBlock>("Status")!.Text);
    }
}
