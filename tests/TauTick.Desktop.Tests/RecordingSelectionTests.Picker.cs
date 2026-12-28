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
                Assert.Equal((uint)id, choice.Selection.Contract.Id);
                Assert.Equal(new RecordingDates(Friday, Friday.AddDays(3)), choice.Selection.Dates);
                Assert.Equal(ChartTimeframe.M15, choice.Timeframe);
                Assert.Equal(name + ".dbn.zst", Path.GetFileName(Assert.Single(choice.Selection.Files).Header.Path));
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
            Assert.Equal("NQZ6", choice.Selection.Contract.Symbol);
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
                Assert.Equal(replacement, choice.Selection.Contract.Symbol);
                Assert.Equal(replacement == "ESH7" ? Friday.AddDays(10) : Friday, choice.Selection.Dates.First);
            }
            Assert.Equal("ESZ6", chart.Source!.Instrument.Symbol);
            Assert.Equal(100m, Assert.Single(chart.Dataset!.Bars).Close);
        }
        finally { host.Close(); chart.Close(); }
    }
}
