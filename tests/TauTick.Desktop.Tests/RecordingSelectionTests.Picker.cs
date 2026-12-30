using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Headless.XUnit;
using TauTick.Adapters.Databento;
using TauTick.Adapters.Databento.Tests;
using TauTick.Desktop.Workspace;
using TauTick.MarketData;
using TauTick.UI;

namespace TauTick.Desktop.Tests;

public sealed partial class RecordingSelectionTests
{
    private static readonly DateOnly Friday = new(2026, 10, 30);

    private string Mapping(string name, uint id, string symbol = "ESZ6", int offset = 0, decimal price = 100)
    {
        ulong start = HistoryProjection.Nanos(new DateTimeOffset(Friday.AddDays(offset).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
        using var file = id == 7 ? new SyntheticMboFile(start, true, start + Day, symbol)
            : new SyntheticMboFile(start, false, start + Day, "OTHER", symbol);
        file.Row('T', price: price, size: 2, eventTime: start, receiveTime: start + 10, instrument: id);
        var path = Path.Combine(folder.FullName, name + ".dbn.zst");
        File.WriteAllBytes(path, file.Compress());
        return path;
    }

    private static async Task<HistoryPicker> ReadyPicker(HistoryPickerWindow dialog)
    {
        var control = Assert.IsType<HistoryPicker>(dialog.Content);
        var folders = control.FindControl<Button>("Folders")!;
        for (int i = 0; i < 500 && !folders.IsEnabled; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(folders.IsEnabled);
        dialog.UpdateLayout();
        return control;
    }

    [AvaloniaTheory]
    [InlineData(true, "SYN-GEN", "recording catalog")]
    [InlineData(false, "ESZ2026", "synthetic recipes")]
    public async Task UnreadableSourceDoesNotBlockSearchingAndOpeningTheOther(
        bool blockCatalog, string symbol, string warning)
    {
        var stop = TestContext.Current.CancellationToken;
        var library = DesktopStorage.History(folder.FullName);
        var store = SyntheticRecipeStore.ForProfile(folder.FullName);
        RecipeFile? preferred = null;
        // Incompatible path types fail even when the runner can bypass permission bits.
        if (blockCatalog)
        {
            Directory.CreateDirectory(Path.Combine(folder.FullName, "history", "history.sqlite"));
            store.Save(SyntheticRecipe.Create(Friday.AddDays(-1), Friday, 314), stop);
            preferred = Assert.Single(store.List(stop));
        }
        else
        {
            File.WriteAllText(store.DirectoryPath, "blocked");
            library.RegisterFile(Mapping("first", 7, symbol, offset: -1), stop);
            library.RegisterFile(Mapping("second", 7, symbol, price: 250), stop);
        }

        var chart = new ChartDocument(Guid.NewGuid(), historyCache: library);
        var host = new Window();
        host.Show();
        try
        {
            var dialog = new HistoryPickerWindow(folder.FullName, chart, preferred);
            var result = dialog.ShowDialog<HistoryChoice?>(host);
            var picker = await ReadyPicker(dialog);
            var open = picker.FindControl<Button>("Open")!;
            var filter = picker.FindControl<TextBox>("Filter")!;
            var summary = picker.FindControl<TextBlock>("Summary")!;
            Assert.True(open.IsEnabled);
            Assert.Contains(warning, summary.Text);
            filter.Text = "unmatched";
            Assert.False(open.IsEnabled);
            Assert.Contains(warning, summary.Text);
            filter.Text = symbol;
            picker.FindControl<TextBox>("Until")!.Text = "2026-10-30";
            picker.FindControl<TextBox>("From")!.Text = "2026-10-30";
            Assert.True(open.IsEnabled);
            Assert.Contains(warning, summary.Text);
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await chart.OpenInputAsync(() => result);
            Assert.Null(chart.Session.Error);
            Assert.Equal(symbol, chart.Source!.Instrument.Symbol);
            Assert.Equal(Friday, DateOnly.FromDateTime(chart.Dataset!.Bars[0].StartUtc.UtcDateTime));
            if (blockCatalog) Assert.Equal(314, chart.Source.Recipe!.Seed);
            else Assert.Equal(250m, Assert.Single(chart.Dataset.Bars).Close);
        }
        finally { host.Close(); chart.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StaleRecipeCannotSubmitTheCurrentChartOrFirstRecordingAfterTimeframeChange(bool paused)
    {
        var stop = TestContext.Current.CancellationToken;
        var library = DesktopStorage.History(folder.FullName);
        var store = SyntheticRecipeStore.ForProfile(folder.FullName);
        var day = new DateOnly(2028, 3, 30);
        store.Save(SyntheticRecipe.Create(new(2028, 1, 1), day, 314), stop);
        var requested = Assert.Single(store.List(stop));
        var chart = new ChartDocument(Guid.NewGuid(), historyCache: library);
        var host = new Window();
        host.Show();
        try
        {
            if (paused)
            {
                var solo = SyntheticRecipe.Create(day, day, 314);
                await chart.Session.OpenCalendarAsync(new(null, ChartTimeframe.M1, new(store.Save(solo, stop), solo, day)));
                var start = new DateTimeOffset(2028, 3, 30, 11, 0, 0, TimeSpan.Zero);
                await chart.BeginPick(RangePick.First);
                chart.Pick(chart.Dataset!.Bars.Single(bar => bar.StartUtc == start));
                Assert.True(await chart.Replay!.Prepare(false, start.AddSeconds(18)));
                Assert.Equal(15852, chart.Frame!.Cursor?.Record);
                File.WriteAllText(requested.Path, "invalid json");
            }
            else
            {
                library.RegisterFile(Mapping("first", 7, "ESZ2026"), stop);
                File.Delete(requested.Path);
            }

            var accepted = chart.Source;
            var dialog = new HistoryPickerWindow(folder.FullName, chart, requested);
            var operation = chart.OpenInputAsync(() => dialog.ShowDialog<HistoryChoice?>(host));
            var picker = await ReadyPicker(dialog);
            var open = picker.FindControl<Button>("Open")!;
            var contracts = picker.FindControl<ComboBox>("Contract")!;
            var dates = picker.FindControl<StackPanel>("DatesRow")!;
            var error = picker.FindControl<TextBlock>("Empty")!;
            Assert.Contains("changed or was removed", error.Text);
            Assert.False(open.IsEnabled);
            picker.FindControl<ComboBox>("WidthChoice")!.SelectedItem = paused ? "M5" : "M1";
            Assert.False(open.IsEnabled);
            Assert.Null(contracts.SelectedItem);
            Assert.True(error.IsVisible);
            Assert.False(dates.IsVisible);
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(dialog.IsVisible);
            Assert.Same(accepted, chart.Source);
            if (paused)
            {
                dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                await operation;
                Assert.Same(accepted, chart.Source);
                Assert.Equal(ChartTimeframe.M1, chart.Source!.Timeframe);
                Assert.Equal(PlaybackState.Paused, chart.Frame!.State);
                Assert.Equal(15852, chart.Frame.Cursor?.Record);
            }
            else
            {
                contracts.SelectedIndex = 0;
                Assert.False(error.IsVisible);
                Assert.True(dates.IsVisible);
                Assert.Equal("30 Oct 2026", picker.FindControl<TextBox>("From")!.Text);
                Assert.True(open.IsEnabled);
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await operation;
                Assert.Equal("ESZ2026", chart.Source!.Instrument.Symbol);
                Assert.Equal(ChartTimeframe.M1, chart.Source.Timeframe);
            }
        }
        finally { host.Close(); chart.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(7, "primary", "esz")]
    [InlineData(8, "backup", "S&P")]
    public async Task CompetingMappingsRequireAChoiceAndReopenTheSelectedIdentity(int id, string name, string query)
    {
        var library = DesktopStorage.History(folder.FullName);
        Mapping("primary", 7);
        Mapping("backup", 8, price: 250);
        library.AddFolder(folder.FullName, TestContext.Current.CancellationToken);
        var chart = new ChartDocument(Guid.NewGuid(), historyCache: library);
        var host = new Window();
        host.Show();
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var dialog = new HistoryPickerWindow(folder.FullName, ChartTimeframe.M15,
                    chart.Session.InputReference, chart.Source);
                var result = dialog.ShowDialog<HistoryChoice?>(host);
                var control = await ReadyPicker(dialog);
                var open = control.FindControl<Button>("Open")!;
                var list = control.FindControl<ComboBox>("Contract")!;
                if (attempt == 0)
                {
                    Assert.False(open.IsEnabled);
                    control.FindControl<TextBox>("Filter")!.Text = query;
                    Assert.False(open.IsEnabled);
                    Assert.True(control.FindControl<TextBlock>("Empty")!.IsVisible);
                    var items = list.Items.Cast<PickerContract>().ToArray();
                    Assert.Equal(2, items.Length);
                    Assert.Equal(2, items.Select(item => item.Label).Distinct().Count());
                    list.SelectedItem = items.Single(item => item.Label.Contains(name));
                    control.FindControl<TextBox>("Until")!.Text = "02 Nov 2026";
                    control.FocusFilter();
                    dialog.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                    dialog.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                    Assert.True(list.IsDropDownOpen);
                    dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    dialog.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    Assert.False(list.IsDropDownOpen);
                    Assert.True(dialog.IsVisible);
                }
                Assert.True(open.IsEnabled);
                Assert.Contains(name, Assert.IsType<PickerContract>(list.SelectedItem).Label);
                Assert.Equal("30 Oct 2026", control.FindControl<TextBox>("From")!.Text);
                Assert.Equal("02 Nov 2026", control.FindControl<TextBox>("Until")!.Text);
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var choice = Assert.IsType<HistoryChoice>(await result);
                Assert.Equal((uint)id, choice.Selection!.Contract.Id);
                Assert.Equal(new RecordingDates(Friday, Friday.AddDays(3)), choice.Selection!.Dates);
                Assert.Equal(ChartTimeframe.M15, choice.Timeframe);
                Assert.Equal(name + ".dbn.zst", Path.GetFileName(Assert.Single(choice.Selection!.Files).Header.Path));
                await chart.OpenInputAsync(() => Task.FromResult<HistoryChoice?>(choice));
                Assert.Null(chart.Session.Error);
                Assert.Equal(id == 7 ? 100m : 250m, Assert.Single(chart.Dataset!.Bars).Close);
            }
        }
        finally { host.Close(); chart.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true, false, DayMark.Partial)]
    [InlineData(false, true, DayMark.Partial)]
    [InlineData(true, true, DayMark.Partial)]
    [InlineData(false, false, DayMark.Available)]
    public async Task PickerSeparatesChannelLossFromTheLastHundredNanoseconds(bool opening, bool closing, DayMark expected)
    {
        var stop = TestContext.Current.CancellationToken;
        var library = DesktopStorage.History(folder.FullName);
        ulong start = HistoryProjection.Nanos(new DateTimeOffset(2026, 10, 30, 0, 0, 0, TimeSpan.Zero));
        using var file = new SyntheticMboFile(start, true, start + Day, "ESZ6");
        file.Row('T', price: 99, size: 2, eventTime: start, receiveTime: start);
        void Row(ulong time, bool gap) => file.Row('N', flags: (byte)(SyntheticMboFile.Last | (gap ? SyntheticMboFile.Gap : 0)),
            eventTime: time, receiveTime: time);
        Row(start + HistoryProjection.Minute, opening);
        Row(start + Day - 100, closing);
        string path = Path.Combine(folder.FullName, "events.dbn.zst");
        File.WriteAllBytes(path, file.Compress());
        var header = library.RegisterFile(path, stop);
        var chart = library.ReadChartHistory(Assert.Single(header.Contracts), [new(header)], stop, calendarYear: 2026);
        Assert.Equal(expected == DayMark.Partial, chart.Views[ChartTimeframe.M1].Any(i =>
            i.IsClosed && i.Coverage == TradeCoverageStatus.Missing));
        var host = new Window();
        host.Show();
        try
        {
            var dialog = new HistoryPickerWindow(folder.FullName, ChartTimeframe.M5);
            var result = dialog.ShowDialog<HistoryChoice?>(host);
            var picker = await ReadyPicker(dialog);
            var selected = Assert.IsType<PickerContract>(picker.FindControl<ComboBox>("Contract")!.SelectedItem);
            var label = selected.Describe(Friday)!;
            Assert.Equal(expected, label.Mark);
            Assert.Equal(expected == DayMark.Partial, label.Detail.Contains("Interruption"));
            Assert.Contains("Unconfirmed edge (1) · 2026-10-30 23:59:59.999999900", label.Detail);
            if (!closing) Assert.Contains("Quiet", label.Detail);
            dialog.Close();
            await result;
        }
        finally { host.Close(); }
    }

    [AvaloniaFact]
    public async Task ExactSymbolWinsOverTheMicroContractWhenConfirmedByKeyboard()
    {
        var library = DesktopStorage.History(folder.FullName);
        Mapping("micro", 7, "MNQZ6");
        Mapping("standard", 8, "NQZ6", price: 250);
        library.AddFolder(folder.FullName, TestContext.Current.CancellationToken);
        var chart = new ChartDocument(Guid.NewGuid(), historyCache: library);
        var host = new Window();
        host.Show();
        try
        {
            var dialog = new HistoryPickerWindow(folder.FullName, chart);
            var result = dialog.ShowDialog<HistoryChoice?>(host);
            var picker = await ReadyPicker(dialog);
            picker.FocusFilter();
            dialog.KeyTextInput("nQz6");
            dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            dialog.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            var open = picker.FindControl<Button>("Open")!;
            Assert.True(open.IsEnabled);
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var choice = Assert.IsType<HistoryChoice>(await result);
            Assert.Equal("NQZ6", choice.Selection!.Contract.Symbol);
            await chart.OpenInputAsync(() => Task.FromResult<HistoryChoice?>(choice));
            Assert.Null(chart.Session.Error);
            Assert.Equal("NQZ6", chart.Source!.Instrument.Symbol);
            Assert.Equal(250m, Assert.Single(chart.Dataset!.Bars).Close);
        }
        finally { host.Close(); chart.Close(); }
    }

    [AvaloniaFact]
    public async Task FailedRestoreKeepsTheOriginalPresetUntilExplicitReplacement()
    {
        var stop = TestContext.Current.CancellationToken;
        var library = DesktopStorage.History(folder.FullName);
        string path = Mapping("original", 7);
        library.AddFolder(folder.FullName, stop);
        var original = Assert.Single(library.RecordingCalendars(stop)).Preview(new(Friday, Friday.AddDays(3)),
            null, new Dictionary<DateOnly, string>()).Selection!;
        var chart = new ChartDocument(Guid.NewGuid(), historyCache: library);
        var restored = new ChartDocument(Guid.NewGuid(), historyCache: library);
        var host = new Window();
        host.Show();
        try
        {
            await chart.OpenInputAsync(() => Task.FromResult<HistoryChoice?>(new(original, ChartTimeframe.M30)));
            var state = chart.Capture();
            chart.Close();
            Mapping("original", 7, "ESH7", 10, price: 150);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-4));
            library.RescanFolders(stop);
            await restored.RestoreAsync(state);
            Assert.Null(restored.Source);
            Assert.NotNull(restored.Session.Error);
            foreach (bool replace in new[] { false, true })
            {
                var dialog = new HistoryPickerWindow(folder.FullName, restored);
                var operation = restored.OpenInputAsync(() => dialog.ShowDialog<HistoryChoice?>(host));
                var picker = await ReadyPicker(dialog);
                var open = picker.FindControl<Button>("Open")!;
                Assert.False(open.IsEnabled);
                Assert.Equal("ESZ6", picker.FindControl<TextBlock>("Code")!.Text);
                Assert.Equal("Dec 2026", picker.FindControl<TextBlock>("Expiry")!.Text);
                Assert.Equal("30 Oct 2026", picker.FindControl<TextBox>("From")!.Text);
                Assert.Equal("02 Nov 2026", picker.FindControl<TextBox>("Until")!.Text);
                Assert.Equal("M30", picker.FindControl<ComboBox>("WidthChoice")!.SelectedItem);
                if (!replace)
                {
                    dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                    await operation;
                    Assert.Equal(state.Input, restored.Capture().Input);
                    Assert.Equal(state.InputContractYear, restored.Capture().InputContractYear);
                    continue;
                }
                picker.FindControl<TextBox>("Filter")!.Text = "ESH7";
                Assert.True(open.IsEnabled);
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await operation;
                Assert.Equal("ESH7", restored.Source!.Instrument.Symbol);
                Assert.Equal(2027, restored.Capture().InputContractYear);
                Assert.Equal(Friday.AddDays(10), restored.Capture().Input!.CalendarDates!.First);
            }
        }
        finally { host.Close(); chart.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData("ESH7")]
    [InlineData("ESZ6")]
    public async Task UnavailableSavedRecordingCannotDefaultToAReplacement(string? replacement)
    {
        var stop = TestContext.Current.CancellationToken;
        var library = DesktopStorage.History(folder.FullName);
        string path = Mapping("original", 7);
        library.AddFolder(folder.FullName, stop);
        var original = Assert.Single(library.RecordingCalendars(stop)).Preview(new(Friday, Friday.AddDays(3)),
            null, new Dictionary<DateOnly, string>()).Selection!;
        var chart = new ChartDocument(Guid.NewGuid(), historyCache: library);
        var host = new Window();
        host.Show();
        try
        {
            await chart.OpenInputAsync(() => Task.FromResult<HistoryChoice?>(new(original, ChartTimeframe.M30)));
            Assert.Null(chart.Session.Error);
            string root = folder.FullName;
            if (replacement == null) root = folder.CreateSubdirectory("empty").FullName;
            else
            {
                Mapping("original", 7, replacement, replacement == "ESH7" ? 10 : 0, price: 150);
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-4));
                library.RescanFolders(stop);
            }
            var dialog = new HistoryPickerWindow(root, chart.TimeframePreference, chart.Session.InputReference, chart.Source);
            var result = dialog.ShowDialog<HistoryChoice?>(host);
            var control = await ReadyPicker(dialog);
            var list = control.FindControl<ComboBox>("Contract")!;
            var open = control.FindControl<Button>("Open")!;
            Assert.False(open.IsEnabled);
            Assert.Equal("ESZ6", Assert.IsType<PickerContract>(list.SelectedItem).Symbol);
            Assert.Equal("Dec 2026", control.FindControl<TextBlock>("Expiry")!.Text);
            Assert.Equal("30 Oct 2026", control.FindControl<TextBox>("From")!.Text);
            Assert.Equal("02 Nov 2026", control.FindControl<TextBox>("Until")!.Text);
            Assert.Equal("M30", control.FindControl<ComboBox>("WidthChoice")!.SelectedItem);
            Assert.Contains("unavailable", control.FindControl<TextBlock>("Summary")!.Text);
            if (replacement == null)
            {
                dialog.Close();
                Assert.Null(await result);
            }
            else
            {
                list.SelectedItem = list.Items.Cast<PickerContract>().Single(item => item.Saved == null);
                Assert.True(open.IsEnabled);
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var choice = Assert.IsType<HistoryChoice>(await result);
                Assert.Equal(replacement, choice.Selection!.Contract.Symbol);
                Assert.Equal(replacement == "ESH7" ? Friday.AddDays(10) : Friday, choice.Selection!.Dates.First);
            }
            Assert.Equal("ESZ6", chart.Source!.Instrument.Symbol);
            Assert.Equal(100m, Assert.Single(chart.Dataset!.Bars).Close);
        }
        finally { host.Close(); chart.Close(); }
    }
}
