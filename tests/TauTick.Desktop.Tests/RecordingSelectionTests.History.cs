using System.Collections.Concurrent;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TauTick.UI;
using Avalonia.Headless.XUnit;
using TauTick.Adapters.Databento;
using TauTick.Adapters.Databento.Tests;
using TauTick.Desktop.Studies;
using TauTick.Desktop.Workspace;
using TauTick.MarketData;
using TauTick.Runtime;
using TauTick.Studies;

namespace TauTick.Desktop.Tests;

public sealed partial class RecordingSelectionTests
{
    [AvaloniaFact]
    public async Task ReopeningPreservesTheExactSourceAndOmissionEvenAfterANewRegistration()
    {
        var stop = TestContext.Current.CancellationToken;
        var library = DesktopStorage.History(folder.FullName);
        string first = Write(0), last = Write(3);
        string alternate = Path.Combine(folder.FullName, "alternate.dbn.zst");
        File.Copy(first, alternate);
        library.AddFolder(folder.FullName, stop);
        var calendar = Assert.Single(library.RecordingCalendars(stop));
        var selected = calendar.Preview(new(calendar.First, calendar.Last), null,
            new Dictionary<DateOnly, string> { [calendar.First] = alternate }).Selection!;
        var chart = new ChartDocument(Guid.NewGuid(), historyCache: library);
        var restored = new ChartDocument(Guid.NewGuid(), historyCache: library);
        var host = new Window();
        host.Show();
        try
        {
            await chart.OpenInputAsync(() => Task.FromResult<HistoryChoice?>(new(selected, ChartTimeframe.M30)));
            Assert.Null(chart.Session.Error);
            library.RegisterFile(Write(1), stop);
            await restored.RestoreAsync(chart.Capture());
            Assert.Null(restored.Session.Error);
            var dialog = new HistoryPickerWindow(folder.FullName, restored.TimeframePreference,
                restored.Session.InputReference, restored.Source);
            var result = dialog.ShowDialog<HistoryChoice?>(host);
            var pickerControl = Assert.IsType<HistoryPicker>(dialog.Content);
            var open = pickerControl.FindControl<Button>("Open")!;
            for (int i = 0; i < 500 && !open.IsEnabled; i++) await Task.Delay(10, stop);
            Assert.True(open.IsEnabled);
            dialog.UpdateLayout();
            string Choice(string day) => Assert.IsType<SourceChoice>(pickerControl.GetVisualDescendants().OfType<ComboBox>()
                .Single(c => AutomationProperties.GetAutomationId(c) == "Source-" + day).SelectedItem).Key;
            Assert.Equal(alternate, Choice("2023-11-01"));
            Assert.Equal("", Choice("2023-11-02"));
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var choice = Assert.IsType<HistoryChoice>(await result);
            Assert.Equal(ChartTimeframe.M30, choice.Timeframe);
            Assert.Equal(selected.Dates, choice.Selection!.Dates);
            Assert.Equal([alternate, last], choice.Selection!.Files.Select(f => f.Header.Path));
        }
        finally { host.Close(); chart.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("ESZ6", true)]
    [InlineData("ESZ6", false)]
    [InlineData("CLZ6", false)]
    public async Task CalendarKeepsBothRecordingsWhenALateTradeArrivesAtExpiry(string symbol, bool definition)
    {
        var stop = TestContext.Current.CancellationToken;
        var day = symbol == "ESZ6" ? new DateOnly(2026, 12, 18) : new DateOnly(2027, 1, 1);
        ulong start = HistoryProjection.Nanos(new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
        ulong expiry = symbol == "ESZ6" ? start + (14 * 60 + 30) * HistoryProjection.Minute : start;
        string first = Path.Combine(folder.FullName, "first.dbn.zst");
        string late = Path.Combine(folder.FullName, "late.dbn.zst");
        using (var file = new SyntheticMboFile(start - Day, true, start, symbol))
        {
            file.Row('T', price: 101, size: 2, eventTime: start - Day + 1, receiveTime: start - Day + 1);
            File.WriteAllBytes(first, file.Compress());
        }
        using (var file = new SyntheticMboFile(expiry, true, start + Day, symbol))
        {
            file.Row('T', price: 99, size: 2, eventTime: expiry - 1, receiveTime: expiry + 10);
            File.WriteAllBytes(late, file.Compress());
        }
        if (definition)
            SyntheticDefinition.Write(Path.Combine(folder.FullName, "previous.definition.dbn"), symbol, 7,
                2026, 12, start - 2 * Day, 250_000_000, expiration: expiry + 100);
        var library = new LocalMarketData(Cache);
        library.AddFolder(folder.FullName, stop);
        var dates = new RecordingDates(day.AddDays(-1), day);
        var chart = Chart();
        var direct = new ChartDocument(Guid.NewGuid(), picker: picker, historyCache: new(Path.Combine(folder.FullName, "direct")));
        var restored = Chart();
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var calendar = Assert.Single(library.RecordingCalendars(stop));
                var preview = calendar.Preview(dates, 2026, new Dictionary<DateOnly, string>());
                Assert.Equal(0, preview.MissingDays);
                Assert.True(preview.PossibleReuse);
                var selected = Assert.IsType<CalendarSelection>(preview.Selection);
                Assert.Equal([first, late], selected.Files.Select(f => f.Header.Path));
                await chart.OpenInputAsync(() => Task.FromResult<HistoryChoice?>(new(selected, ChartTimeframe.M15)));
                Assert.Null(chart.Session.Error);
                Assert.Equal(new DateOnly(2026, 12, 1), chart.Source!.Instrument.ContractMonth);
                Assert.Equal(ChartTimeframe.M15, chart.Source.Timeframe);
                Assert.Equal([101m, 99m], chart.Dataset!.Bars.Select(b => b.Close));
                picker.Paths = [first, late];
                await direct.OpenInputAsync();
                Assert.Null(direct.Session.Error);
                direct.SetTimeframe(ChartTimeframe.M15);
                Assert.Equal(direct.Source!.Intervals, chart.Source.Intervals);
            }
            var state = JsonSerializer.Deserialize<ChartState>(JsonSerializer.Serialize(chart.Capture()))!;
            Assert.Equal(2026, state.InputContractYear);
            Assert.Equal(dates, state.Input!.CalendarDates);
            Assert.Equal([first, late], state.Input.Recordings!.Select(f => f.Path));
            await restored.RestoreAsync(state);
            Assert.Null(restored.Session.Error);
            Assert.Equal(chart.Source!.Instrument, restored.Source!.Instrument);
            Assert.Equal(ChartTimeframe.M15, restored.Source.Timeframe);
            Assert.Equal(chart.Source.Intervals, restored.Source.Intervals);
            Assert.Equal(state.Input.Recordings, restored.Capture().Input!.Recordings);
            Assert.Equal(dates, restored.Capture().Input!.CalendarDates);
        }
        finally { chart.Close(); direct.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CalendarYearCannotRelabelAPreExpiryTradeOnOpenOrRestore(bool multiple, bool definitions)
    {
        const string symbol = "ESZ6";
        var stop = TestContext.Current.CancellationToken;
        ulong start = HistoryProjection.Nanos(new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero));
        ulong expiry = start + (14 * 60 + 30) * HistoryProjection.Minute;
        ulong later = HistoryProjection.Nanos(new DateTimeOffset(2036, 11, 3, 0, 0, 0, TimeSpan.Zero));
        string first = Path.Combine(folder.FullName, "old.dbn.zst");
        string last = Path.Combine(folder.FullName, "new.dbn.zst");
        using (var file = new SyntheticMboFile(expiry, true, start + Day, symbol))
        {
            file.Row('T', price: 99, size: 2, eventTime: expiry - 1, receiveTime: expiry + 10);
            File.WriteAllBytes(first, file.Compress());
        }
        if (multiple)
        {
            using var file = new SyntheticMboFile(later, true, later + Day, symbol);
            file.Row('T', price: 300, size: 3, eventTime: later + 1000, receiveTime: later + 1000);
            File.WriteAllBytes(last, file.Compress());
        }
        if (definitions)
        {
            SyntheticDefinition.Write(Path.Combine(folder.FullName, "old.definition.dbn"), symbol, 7,
                2026, 12, start - Day, 250_000_000, expiration: expiry);
            SyntheticDefinition.Write(Path.Combine(folder.FullName, "new.definition.dbn"), symbol, 7,
                2036, 12, later - Day, 250_000_000);
        }
        var library = new LocalMarketData(Cache);
        library.AddFolder(folder.FullName, stop);
        var calendar = Assert.Single(library.RecordingCalendars(stop));
        var dates = new RecordingDates(calendar.First, calendar.Last);
        var selection = calendar.Preview(dates, 2036, new Dictionary<DateOnly, string>()).Selection!;
        var choice = new HistoryChoice(selection, ChartTimeframe.M15);
        var chart = Chart();
        var restored = Chart();
        try
        {
            picker.Paths = [Write(0, "ESZ2023")];
            await chart.OpenInputAsync();
            var source = chart.Source;
            var study = chart.Studies.Add(VwapDefinition.Id);
            await chart.Studies.Pending;
            var result = Assert.IsType<VwapResult>(study.Result);
            async Task RejectReplacement()
            {
                await chart.OpenInputAsync(() => Task.FromResult<HistoryChoice?>(choice));
                Assert.Contains("maturity", chart.Session.Error);
                Assert.Contains(first, chart.Session.Error);
                Assert.Same(source, chart.Source);
                Assert.Same(study, Assert.Single(chart.Studies.Instances));
                Assert.Same(result, study.Result);
            }
            await RejectReplacement();
            var writes = CacheStamps();
            Assert.Equal(multiple ? 3 : 2, writes.Count);
            await RejectReplacement();

            // Recreate a workspace saved before the loader checked the earlier exchange event.
            var files = library.Discover(symbol, stop).OrderBy(r => r.DeclaredStart)
                .Select(r => new CsvInputReference(r.Path, r.Revision!, new FileInfo(r.Path).Length)).ToArray();
            var input = multiple ? CsvInputReference.Selection(files) with { UsesSharedHistory = true } : files[0];
            var saved = restored.Capture() with
            {
                Input = input with { Symbol = symbol, InstrumentId = 7, CalendarDates = dates },
                InputContractYear = 2036, Timeframe = ChartTimeframe.M15
            };
            var state = JsonSerializer.Deserialize<ChartState>(JsonSerializer.Serialize(saved))!;
            await restored.RestoreAsync(state);
            Assert.Contains("maturity", restored.Session.Error);
            Assert.Null(restored.Source);
            Assert.Same(state.Input, restored.Capture().Input);
            if (multiple)
            {
                picker.Paths = [first, last];
                await chart.OpenInputAsync();
                Assert.Contains("maturity", chart.Session.Error);
                Assert.Same(source, chart.Source);
            }
            Assert.Equal(writes, CacheStamps());
        }
        finally { chart.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task CalendarEdgesStayEmptyAndAnOlderPickerCannotReplaceANewerDataset()
    {
        var catalog = new LocalMarketData(Cache);
        var token = TestContext.Current.CancellationToken;
        string path = Write(0, "ESZ2023");
        catalog.RegisterFile(path, token);
        var calendar = Assert.Single(catalog.RecordingCalendars(token));
        var dates = new RecordingDates(calendar.First.AddDays(-1), calendar.Last.AddDays(1));
        var preview = calendar.Preview(dates, null, new Dictionary<DateOnly, string>());
        var choice = new HistoryChoice(preview.Selection!, ChartTimeframe.M15);
        var chart = Chart();
        var restored = Chart();
        try
        {
            await chart.OpenInputAsync(() => Task.FromResult<HistoryChoice?>(choice));
            Assert.Null(chart.Session.Error);
            Assert.Equal(Start.AddDays(-1).Ticks, chart.Extent!.StartUtcTicks);
            Assert.Equal(Start.AddDays(2).Ticks, chart.Extent.EndUtcTicks);
            Assert.Equal(path, chart.Capture().Input!.Path);
            await restored.RestoreAsync(chart.Capture());
            Assert.Equal(chart.Extent, restored.Extent);
            Assert.Equal(chart.Source!.Intervals, restored.Source!.Intervals);

            var pending = new TaskCompletionSource<HistoryChoice?>();
            var attempt = chart.OpenInputAsync(() => pending.Task);
            picker.Paths = [Write(2, "ESZ2023")];
            await chart.Session.OpenAsync();
            var newSource = chart.Source;
            Assert.Equal(ChartTimeframe.M5, newSource!.Timeframe);
            pending.SetResult(choice);
            await attempt;
            Assert.Same(newSource, chart.Source);
        }
        finally { chart.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task CalendarAndExplicitFilesMatchThroughMidnightAndRestoreOnlyChosenInputs()
    {
        string first = Write(0), last = Write(3), correction = NextDayWithCorrection();
        Write(1, price: 888);
        Write(4, price: 999);
        var catalog = new LocalMarketData(Cache);
        catalog.AddFolder(folder.FullName, TestContext.Current.CancellationToken);
        var calendar = Assert.Single(catalog.RecordingCalendars(TestContext.Current.CancellationToken));
        DateOnly day = DateOnly.FromDateTime(Start.Date);
        var dates = new RecordingDates(day, day.AddDays(3));
        var preview = calendar.Preview(dates, 2023, new Dictionary<DateOnly, string> { [day.AddDays(1)] = correction });
        Assert.Equal(1, preview.MissingDays);
        var choice = new HistoryChoice(preview.Selection!, ChartTimeframe.M15);
        var chart = Chart();
        var direct = Chart();
        var restored = Chart();
        try
        {
            await chart.OpenInputAsync(() => Task.FromResult<HistoryChoice?>(choice));
            Assert.Null(chart.Session.Error);
            Assert.Equal(ChartTimeframe.M15, chart.Source!.Timeframe);
            Assert.Equal(correction, chart.Source.Intervals[95].CorrectionOrigin!.Path);
            Assert.Equal(105, chart.Source.Intervals[95].Values!.Close);
            Assert.DoesNotContain(chart.Source.Intervals, b => b.StartUtc.Date == Start.AddDays(2).Date);
            picker.Paths = [first, correction, last];
            await direct.OpenInputAsync();
            direct.SetTimeframe(ChartTimeframe.M15);
            Assert.Equal(direct.Source!.Intervals, chart.Source.Intervals);
            var state = JsonSerializer.Deserialize<ChartState>(JsonSerializer.Serialize(chart.Capture()))!;
            Assert.Equal(dates, state.Input!.CalendarDates);
            Assert.Equal(picker.Paths, state.Input.Recordings!.Select(f => f.Path));
            catalog.RegisterFile(Write(2), TestContext.Current.CancellationToken);
            await restored.RestoreAsync(state);
            Assert.Null(restored.Session.Error);
            Assert.Equal(chart.Source.Intervals, restored.Source!.Intervals);
            Assert.Equal(ChartTimeframe.M15, restored.Source.Timeframe);
            Assert.Equal(chart.VisibleTimeRange, restored.VisibleTimeRange);
            var study = chart.Studies.Add(VwapDefinition.Id);
            await chart.Studies.Pending;
            var source = chart.Source;
            await chart.OpenInputAsync(() => Task.FromResult<HistoryChoice?>(null));
            Assert.Same(source, chart.Source);
            File.Delete(correction);
            await chart.OpenInputAsync(() => Task.FromResult<HistoryChoice?>(choice));
            Assert.NotNull(chart.Session.Error);
            Assert.Same(source, chart.Source);
            Assert.Same(study, Assert.Single(chart.Studies.Instances));
        }
        finally { chart.Close(); direct.Close(); restored.Close(); }
    }

    private string NextDayWithCorrection(bool includeCorrection = true, decimal price = 105)
    {
        ulong edge = HistoryProjection.Nanos(Start.AddDays(1));
        using var recording = new SyntheticMboFile(edge, true, edge + Day, "ESZ3");
        recording.Row('T', price: 110, size: 2, eventTime: edge, receiveTime: edge);
        if (includeCorrection) recording.Row('T', price: price, size: 3, eventTime: edge - 1, receiveTime: edge + 100);
        recording.Row('N', eventTime: edge + 2 * HistoryProjection.Minute, receiveTime: edge + 2 * HistoryProjection.Minute);
        var path = Path.Combine(folder.FullName, "correction.dbn.zst");
        File.WriteAllBytes(path, recording.Compress());
        return path;
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WarmOverviewReadsOnlyMinutesUntilRangeSelection(bool multiple)
    {
        var progress = new ConcurrentQueue<HistoryProgress>();
        ChartDocument Pane() => new(Guid.NewGuid(), picker: picker, historyCache: new(Cache, progress.Enqueue));
        picker.Paths = multiple ? [Write(3), NextDayWithCorrection(), Write(0)] : [Write(0)];
        var chart = Pane();
        var peer = Pane();
        var restored = Pane();
        try
        {
            await chart.OpenInputAsync();
            Assert.Null(chart.Session.Error);
            Assert.Equal(picker.Paths.Length, progress.Count(p => p.Stage == "prepared"));
            Assert.DoesNotContain(progress, p => p.Stage is "open-clock" or "open-trades");
            chart.SetTimeframe(ChartTimeframe.M15);
            chart.SetViewport(new(Start.Ticks, Start.AddHours(3).Ticks), new(95, 115));
            var study = chart.Studies.Add(VwapDefinition.Id);
            await chart.Studies.Pending;
            chart.Studies.Apply(study, JsonSerializer.SerializeToElement(new VwapSettings(VwapPrice.Close, Start.Ticks)),
                new(), bindAnchor: true);
            await chart.Studies.Pending;
            var state = JsonSerializer.Deserialize<ChartState>(JsonSerializer.Serialize(chart.Capture()))!;
            var rows = chart.Source!.Intervals;
            Assert.Equal(TimeSpan.FromMinutes(15), rows[0].Interval);
            Assert.True(rows[1].IsKnownQuiet);
            if (multiple)
            {
                Assert.Equal(new Bar(Start.AddMinutes(1425), TimeSpan.FromMinutes(15), 99, 105, 99, 105, 4), rows[95].Values);
                Assert.Equal(2, rows[95].CorrectionRecord);
                Assert.Equal(picker.Paths[1], rows[95].CorrectionOrigin!.Path);
                Assert.Equal(TradeCoverageStatus.Partial, rows[95].Coverage);
                Assert.DoesNotContain(rows, r => r.StartUtc.Date == Start.AddDays(2).Date);
                Assert.Equal(TradeCoverageStatus.Missing, rows[97].Coverage);
            }

            progress.Clear();
            foreach (string file in Directory.GetFiles(Cache, "*.clock.bin")) File.Delete(file);
            await peer.OpenInputAsync();
            Assert.Null(peer.Session.Error);
            Assert.Equal(ChartTimeframe.M5, peer.Source!.Timeframe);
            peer.SetTimeframe(ChartTimeframe.M15);
            Assert.Equal(rows, peer.Source.Intervals);
            await restored.RestoreAsync(state);
            Assert.Null(restored.Session.Error);
            Assert.Equal(ChartTimeframe.M15, restored.Source!.Timeframe);
            Assert.Equal(rows, restored.Source.Intervals);
            Assert.Equal(chart.VisibleTimeRange, restored.VisibleTimeRange);
            Assert.Equal(chart.ManualPriceRange, restored.ManualPriceRange);
            await restored.Studies.Pending;
            Assert.Equal(StudyStatus.Ready, restored.Studies.Instances.Single().Status);
            Assert.Equal(study.Saved.AnchorInput, restored.Studies.Instances.Single().Saved.AnchorInput);
            Assert.Contains(progress, p => p.Stage == "read-m1");
            Assert.DoesNotContain(progress, p => p.Stage is "register" or "verify" or "decode" or "prepare"
                or "open-trades" or "open-clock" or "repair");
            Assert.Empty(Directory.GetFiles(Cache, "*.trades.bin"));
            if (!multiple)
            {
                Assert.False(restored.Source.Day!.HasBoundaries);
                await restored.BeginPick(RangePick.First);
                Assert.True(restored.Source.Day.HasBoundaries);
                Assert.Contains(progress, p => p.Stage == "open-clock");
                restored.Pick(restored.Dataset!.Bars[0]);
                Assert.Equal(Start.AddMinutes(15), restored.Selection!.EndUtc);
                Assert.Equal(2, restored.Selection.ThroughRecord);
            }
        }
        finally { chart.Close(); peer.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavedOverviewDefersEvictedClockAndVerifiesRecordsBeforeReplay(bool damaged)
    {
        var progress = new ConcurrentQueue<HistoryProgress>();
        var chart = Chart();
        var restored = new ChartDocument(Guid.NewGuid(), historyCache: new(Cache, progress.Enqueue));
        try
        {
            picker.Paths = [Write(0)];
            await chart.OpenInputAsync();
            await chart.BeginPick(RangePick.First);
            chart.Pick(chart.Dataset!.Bars[0]);
            var saved = chart.Capture();
            var range = saved.Replay!.Selection!;
            if (damaged) saved = saved with { Replay = saved.Replay with { Selection = range with { ThroughRecord = 1 } } };
            File.Delete(Assert.Single(Directory.GetFiles(Cache, "*.clock.bin")));

            await restored.RestoreAsync(saved);
            var owner = new ReplayOwner(restored, restored.UnresolvedReplay);
            owner.Attach(restored);
            await owner.Restore();
            Assert.NotNull(restored.Dataset);
            Assert.Null(restored.Frame);
            Assert.Equal(saved.Replay, restored.Capture().Replay);
            Assert.False(restored.Source!.Day!.HasBoundaries);
            Assert.DoesNotContain(progress, p => p.Stage is "open-clock" or "open-trades" or "verify" or "decode" or "repair");
            Assert.Empty(Directory.GetFiles(Cache, "*.clock.bin"));

            Assert.Equal(!damaged, await owner.Prepare(false));
            Assert.Contains(progress, p => p.Stage == "open-clock");
            if (damaged)
            {
                Assert.Equal(PlaybackState.Failed, restored.Frame!.State);
                Assert.NotNull(restored.Dataset);
                Assert.Equal(saved.Replay, restored.Capture().Replay);
                Assert.False(await owner.Prepare(false));
            }
            else Assert.Equal(PlaybackState.Paused, restored.Frame!.State);
        }
        finally { chart.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SameSizeAndModificationTimeDoNotHideAChangedCrossDayContribution(bool replace)
    {
        var first = Write(0);
        var later = NextDayWithCorrection();
        var original = File.ReadAllBytes(later);
        var replacement = Enumerable.Range(106, 200).Select(price => (Price: price, Bytes: File.ReadAllBytes(NextDayWithCorrection(price: price))))
            .First(candidate => candidate.Bytes.Length == original.Length);
        File.WriteAllBytes(later, original);
        var modified = File.GetLastWriteTimeUtc(later);
        var progress = new ConcurrentQueue<HistoryProgress>();
        var chart = new ChartDocument(Guid.NewGuid(), picker: picker, historyCache: new(Cache, progress.Enqueue));
        var restored = new ChartDocument(Guid.NewGuid(), historyCache: new(Cache, progress.Enqueue));
        try
        {
            picker.Paths = [later, first];
            await chart.OpenInputAsync();
            chart.SetTimeframe(ChartTimeframe.M15);
            var state = chart.Capture();
            Assert.Equal(105, chart.Source!.Intervals[95].Values!.Close);
            progress.Clear();
            if (replace) File.Delete(later);
            File.WriteAllBytes(later, replacement.Bytes);
            File.SetLastWriteTimeUtc(later, modified);
            await restored.RestoreAsync(state);
            Assert.Null(restored.Source);
            Assert.Contains(later, restored.Session.Error);
            Assert.Equal(state.Input, restored.Capture().Input);
            Assert.Contains(progress, p => p.Stage == "verify" && p.Path == later);
            Assert.DoesNotContain(progress, p => p.Stage == "decode");
            await chart.OpenInputAsync();
            Assert.Null(chart.Session.Error);
            chart.SetTimeframe(ChartTimeframe.M15);
            Assert.Equal(replacement.Price, chart.Source.Intervals[95].Values!.Close);
            Assert.DoesNotContain(progress, p => p.Path == first && p.Stage is "verify" or "decode");
            Assert.Equal(later, Assert.Single(progress, p => p.Stage == "prepared").Path);
        }
        finally { chart.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task ReplacingChartWhilePreparingRangeCannotArmTheNewSource()
    {
        var stop = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(15);
        var opening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var library = new LocalMarketData(Cache, progress =>
        {
            if (progress.Stage != "open-clock") return;
            opening.TrySetResult();
            if (!release.Wait(timeout, stop)) throw new TimeoutException();
        });
        var chart = new ChartDocument(Guid.NewGuid(), picker: picker, historyCache: library);
        try
        {
            picker.Paths = [Write(0)];
            await chart.OpenInputAsync();
            var pending = chart.BeginPick(RangePick.First);
            try
            {
                await opening.Task.WaitAsync(timeout, stop);
                Assert.False(chart.CanPick);
                picker.Paths = [Write(1)];
                await chart.OpenInputAsync().WaitAsync(timeout, stop);
                Assert.Equal(picker.Paths[0], chart.Session.InputReference!.Path);
            }
            finally { release.Set(); }
            await pending.WaitAsync(timeout, stop);
            Assert.True(chart.CanPick);
            Assert.Equal(RangePick.None, chart.Picking);
            Assert.False(chart.Source!.Day!.HasBoundaries);
        }
        finally { chart.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("pick")]
    [InlineData("overview")]
    [InlineData("play")]
    public async Task DelayedRangeCannotOverrideANewerGroupCommand(string command)
    {
        var stop = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(15);
        var opening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var first = Chart();
        var peer = new ChartDocument(Guid.NewGuid(), picker: picker, historyCache: new(Cache, progress =>
        {
            if (progress.Stage != "open-clock") return;
            opening.TrySetResult();
            if (!release.Wait(timeout, stop)) throw new TimeoutException();
        }));
        try
        {
            picker.Paths = [Write(0)];
            await first.OpenInputAsync();
            await peer.OpenInputAsync();
            await first.BeginPick(RangePick.First);
            first.Pick(first.Dataset!.Bars[0]);
            var owner = first.Replay!;
            owner.Attach(peer);
            var pending = peer.BeginPick(RangePick.AdjustEnd);
            try
            {
                await opening.Task.WaitAsync(timeout, stop);
                if (command == "play") first.Play();
                else if (command == "overview") first.Overview();
                else await first.BeginPick(RangePick.AdjustStart);
            }
            finally { release.Set(); }
            await pending.WaitAsync(timeout, stop);
            Assert.Equal(RangePick.None, peer.Picking);
            Assert.Equal(command == "pick" ? RangePick.AdjustStart : RangePick.None, first.Picking);
            if (command == "play") Assert.NotNull(first.Frame);
        }
        finally { first.Close(); peer.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BoundaryErrorClearsOnRetryOrReplacementWithoutLosingOtherNotices(bool replace)
    {
        bool fail = true;
        var chart = new ChartDocument(Guid.NewGuid(), picker: picker, historyCache: new(Cache, progress =>
        {
            if (fail && progress.Stage == "open-clock") throw new InvalidDataException("Unavailable clock");
        }));
        try
        {
            picker.Paths = [Write(0)];
            await chart.OpenInputAsync();
            chart.ReplayNotice("Other notice");
            await chart.BeginPick(RangePick.First);
            Assert.Equal("Unavailable clock", chart.Notice);
            Assert.Equal(RangePick.None, chart.Picking);
            fail = false;
            if (replace)
            {
                picker.Paths = [Write(1)];
                await chart.OpenInputAsync();
            }
            else
            {
                await chart.BeginPick(RangePick.First);
                Assert.Equal(RangePick.First, chart.Picking);
            }
            Assert.Equal("Other notice", chart.Notice);
        }
        finally { chart.Close(); }
    }

    [AvaloniaFact]
    public async Task RestoringAndNavigatingCloseM15ViewportRequiresAnExplicitFootprintRequest()
    {
        picker.Paths = [Write(0)];
        var chart = Chart();
        var detail = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var restored = new ChartDocument(Guid.NewGuid(), historyCache: new(Cache), prepareFootprints: (_, _, stop) =>
        {
            detail.TrySetResult();
            return Task.FromCanceled<FootprintSeries>(new CancellationToken(true));
        });
        var view = new ChartView(restored);
        var window = new Window { Width = 1000, Height = 750, Content = view };
        try
        {
            await chart.OpenInputAsync();
            chart.SetTimeframe(ChartTimeframe.M15);
            chart.SetViewport(new(Start.Ticks, Start.AddMinutes(30).Ticks), new(99, 102));
            window.Show();
            await restored.RestoreAsync(chart.Capture());
            window.UpdateLayout();
            Assert.True(view.Chart.CloseFootprintZoom);
            Assert.False(view.Chart.CrowdedFootprintRows);
            Assert.True(restored.CanLoadFootprints);
            Assert.False(detail.Task.IsCompleted);
            restored.SetVisibleTimeRange(new(Start.Ticks, Start.AddMinutes(15).Ticks));
            restored.SetTimeframe(ChartTimeframe.H4);
            restored.SetTimeframe(ChartTimeframe.M15);
            Assert.Equal(new(Start.Ticks, Start.AddMinutes(15).Ticks), view.Chart.VisibleTimeRange);
            Assert.True(restored.CanLoadFootprints);
            Assert.Single(view.Chart.PreparedLayout!.Candles);
            Assert.False(detail.Task.IsCompleted);
            restored.RequestFootprints();
            await detail.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
        finally { window.Close(); chart.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task ExplicitFilesMatchResearchAndReuseOnePreparationPerRevisionAcrossPanesAndRestore()
    {
        var stop = TestContext.Current.CancellationToken;
        var prepared = new ConcurrentQueue<string>();
        LocalMarketData Library() => new(Cache, p => { if (p.Stage == "prepared") prepared.Enqueue(p.Path); });
        var library = Library();
        var competing = Path.Combine(folder.FullName, "alternative.dbn.zst");
        File.Move(Write(0, price: 999), competing);
        var omitted = Write(2, price: 888);
        library.RegisterFile(competing, stop);
        library.RegisterFile(omitted, stop);
        var first = Write(0);
        var second = NextDayWithCorrection();
        var last = Write(3);
        picker.Paths = [last, second, first];
        var chart = new ChartDocument(Guid.NewGuid(), picker: picker, historyCache: library);
        var peer = new ChartDocument(Guid.NewGuid(), picker: picker, historyCache: Library());
        var restored = new ChartDocument(Guid.NewGuid(), historyCache: Library());
        try
        {
            await chart.OpenInputAsync();
            Assert.Null(chart.Session.Error);
            Assert.Equal(new[] { first, second, last }, prepared.ToArray());
            Assert.Equal(ChartTimeframe.M5, chart.Source!.Timeframe);
            Assert.Equal(ChartTimeframe.M5.Width(), chart.Dataset!.Interval);
            var request = new HistoryRequest("ESZ3", Start, Start.AddDays(4), SourcePaths: picker.Paths);
            var research = new HistoryWorkspace(Library());
            foreach (var width in ChartTimeframes.Choices)
            {
                chart.SetTimeframe(width);
                var view = await research.Browse(request, width.Width(), stop).LastAsync(stop);
                Assert.False(view.Provisional);
                Assert.True(view.Input.Source!.CacheHit);
                Assert.Equal(view.Input.Instrument, chart.Dataset!.Instrument);
                Assert.Equal(view.Input.Source.Segments.Select(s => s.Origin.Revision.ToLowerInvariant()),
                    chart.Session.InputReference!.Recordings!.Select(r => r.Sha256));
                Assert.Equal(view.Rows.Where(b => b.StartUtc.Date != Start.AddDays(2).Date), chart.Source!.Intervals);
                Assert.Equal(view.Rows.Select(b => b.Values).OfType<Bar>(), chart.Dataset.Bars);
                Assert.Equal(17, chart.Dataset.Bars.Sum(b => b.Volume));
                Assert.DoesNotContain(chart.Dataset.Bars, b => b.High >= 888);
            }
            chart.SetTimeframe(ChartTimeframe.M1);
            var edge = Start.AddDays(1);
            var rows = chart.Source!.Intervals;
            Assert.True(rows[1].IsKnownQuiet);
            Assert.Equal(0, rows[1].Volume);
            Assert.Null(rows[1].Values);
            var corrected = rows[1439];
            Assert.Equal(new Bar(edge.AddMinutes(-1), TimeSpan.FromMinutes(1), 99, 105, 99, 105, 4), corrected.Values);
            Assert.Equal(2, corrected.CorrectionRecord);
            Assert.Equal(second, corrected.CorrectionOrigin!.Path);
            Assert.Equal(TradeCoverageStatus.Partial, corrected.Coverage);
            Assert.Equal(110, rows[1440].Values!.Open);
            Assert.Equal(2, rows[1440].Volume);
            Assert.Equal(TradeCoverageStatus.Missing, rows[1442].Coverage);
            Assert.Null(rows[1442].Volume);
            await peer.OpenInputAsync();
            Assert.Null(peer.Session.Error);
            await restored.RestoreAsync(chart.Capture());
            Assert.Equal(chart.Dataset.Bars, restored.Dataset!.Bars);
            Assert.Equal(3, prepared.Count);
            Assert.Empty(Directory.GetFiles(Cache, "*.json"));
            Assert.Empty(Directory.GetFiles(Cache, "*.trades.bin"));
        }
        finally { chart.Close(); peer.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VerifiedLegacyAnchorMigratesAcrossMidnightAndReopensWithoutRebindingUnrelatedStudies(bool changeWidthAndResolveYear)
    {
        var stop = TestContext.Current.CancellationToken;
        picker.Paths = [NextDayWithCorrection(), Write(0)];
        var chart = Chart();
        var restored = Chart();
        var reopened = Chart();
        try
        {
            await chart.OpenInputAsync();
            chart.SetTimeframe(ChartTimeframe.M1);
            chart.SetViewport(new(Start.Ticks, Start.AddHours(3).Ticks), new(95, 115));
            var data = chart.Dataset!;
            // Before migration each day discarded prints outside its receive date.
            var old = new BarDataset(data.Instrument, data.Source, [
                new(Start, data.Interval, 100, 101, 100, 101, 5),
                new(Start.AddDays(1).AddMinutes(-1), data.Interval, 99, 99, 99, 99, 1),
                new(Start.AddDays(1), data.Interval, 110, 110, 110, 110, 2)]);
            var binding = ChartStudies.Fingerprint(old, stop);
            var settings = new VwapSettings(VwapPrice.Close, Start.Ticks);
            SavedStudy Study(string digest) => new(new(Guid.NewGuid(), VwapDefinition.Id, 1,
                JsonSerializer.SerializeToElement(settings)), new(), digest);
            var state = chart.Capture();
            state = state with { Input = state.Input! with { UsesSharedHistory = false } };
            state.Settings["indicators"] = new(1, JsonSerializer.SerializeToElement(new[] { Study(binding), Study("foreign") }));
            if (changeWidthAndResolveYear)
            {
                state = state with { Timeframe = ChartTimeframe.H4, TimeRange = null };
                SyntheticDefinition.Write(Path.Combine(folder.FullName, "ES.definition.dbn"), "ESZ3", 7,
                    2023, 12, HistoryProjection.Nanos(Start.AddHours(-1)), 250_000_000);
            }
            await restored.RestoreAsync(JsonSerializer.Deserialize<ChartState>(JsonSerializer.Serialize(state))!);
            // Capture before the chart view or the anchor's original width is shown.
            await reopened.RestoreAsync(restored.Capture());
            Assert.Equal(restored.VisibleTimeRange, reopened.VisibleTimeRange);
            Assert.Equal(chart.ManualPriceRange, reopened.ManualPriceRange);
            if (changeWidthAndResolveYear)
            {
                Assert.Equal(new DateOnly(2023, 12, 1), reopened.Source!.Instrument.ContractMonth);
                await reopened.Studies.Pending;
                Assert.Equal(StudyStatus.Error, reopened.Studies.Instances[0].Status);
                reopened.SetTimeframe(ChartTimeframe.M1);
            }
            await reopened.Studies.Pending;
            var migrated = reopened.Studies.Instances[0];
            Assert.Equal(ChartStudies.Fingerprint(reopened.Dataset!, stop), migrated.Saved.AnchorInput);
            Assert.Equal(StudyStatus.Error, reopened.Studies.Instances[1].Status);
            Assert.Equal((101m * 5 + 105m * 4 + 110m * 2) / 11, Assert.IsType<VwapResult>(migrated.Result).Values[^1]);
            Assert.Equal(ChartTimeframe.M1, reopened.Source!.Timeframe);
        }
        finally { chart.Close(); restored.Close(); reopened.Close(); }
    }

    [AvaloniaFact]
    public async Task ReplacementWithMidnightCorrectionCannotRebindAnIncompatibleAnchorOnRestart()
    {
        picker.Paths = [Write(0), NextDayWithCorrection(false)];
        var chart = Chart();
        var restored = Chart();
        try
        {
            await chart.OpenInputAsync();
            chart.SetTimeframe(ChartTimeframe.M1);
            var study = chart.Studies.Add(VwapDefinition.Id);
            await chart.Studies.Pending;
            chart.Studies.Apply(study, JsonSerializer.SerializeToElement(new VwapSettings(VwapPrice.Close, Start.Ticks)),
                new(), bindAnchor: true);
            await chart.Studies.Pending;
            Assert.Equal(StudyStatus.Ready, study.Status);
            var original = study.Saved.AnchorInput;
            NextDayWithCorrection();
            await chart.OpenInputAsync();
            chart.SetTimeframe(ChartTimeframe.M1);
            await chart.Studies.Pending;
            Assert.Equal(StudyStatus.Error, study.Status);
            await restored.RestoreAsync(JsonSerializer.Deserialize<ChartState>(JsonSerializer.Serialize(chart.Capture()))!);
            await restored.Studies.Pending;
            Assert.Equal(StudyStatus.Error, restored.Studies.Instances.Single().Status);
            Assert.Equal(original, restored.Studies.Instances.Single().Saved.AnchorInput);
        }
        finally { chart.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FitAndRestoreIncludeTheLastHeaderWithoutAnEndOrReceiveIndex(bool lateTrade)
    {
        var path = Path.Combine(folder.FullName, "unindexed.dbn.zst");
        var midnight = Start.AddDays(1);
        ulong edge = HistoryProjection.Nanos(midnight);
        using (var file = new SyntheticMboFile(edge, true, symbol: "ESZ3"))
        {
            if (lateTrade) file.Row('T', price: 105, size: 2, eventTime: edge - 1, receiveTime: ulong.MaxValue);
            else file.Row('N', eventTime: edge, receiveTime: ulong.MaxValue);
            File.WriteAllBytes(path, file.Compress());
        }
        picker.Paths = [path, Write(0)];
        var chart = Chart();
        var restored = Chart();
        try
        {
            await chart.OpenInputAsync();
            Assert.Null(chart.Session.Error);
            Assert.Null(chart.Source!.ExclusiveEnd);
            Assert.Null(chart.Source.LastIndexedRecord);
            var state = chart.Capture();
            var legacy = state with
            {
                Input = state.Input! with { UsesSharedHistory = false },
                TimeRange = new(midnight.AddMinutes(-15).Ticks, midnight.AddMinutes(5).Ticks)
            };
            await restored.RestoreAsync(legacy);
            Assert.Null(restored.Session.Error);
            Assert.NotNull(restored.Source);
            Assert.Equal(legacy.TimeRange, restored.VisibleTimeRange);
            Assert.Null(restored.Notice);
            foreach (var width in ChartTimeframes.Choices)
            {
                chart.SetTimeframe(width);
                Assert.Equal((midnight + width.Width()).Ticks, chart.VisibleTimeRange!.EndUtcTicks);
                Assert.Equal(midnight, chart.Source!.Intervals[^1].StartUtc);
                Assert.Null(chart.Source.Intervals[^1].Values);
            }
        }
        finally { chart.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task ConfirmedQuietCoverageCanExtendOntoADateWithoutASelectedFile()
    {
        var path = Path.Combine(folder.FullName, "quiet.dbn.zst");
        ulong start = HistoryProjection.Nanos(Start);
        using (var file = new SyntheticMboFile(start, true, start + Day, "ESZ3"))
        {
            file.Row('T', price: 99, size: 2, eventTime: start, receiveTime: start);
            file.Row('N', eventTime: start + Day + HistoryProjection.Minute, receiveTime: ulong.MaxValue);
            File.WriteAllBytes(path, file.Compress());
        }
        picker.Paths = [path, Write(2)];
        var chart = Chart();
        try
        {
            await chart.OpenInputAsync();
            Assert.Null(chart.Session.Error);
            var request = new HistoryRequest("ESZ3", Start, Start.AddDays(3), SourcePaths: picker.Paths);
            var shared = await new LocalMarketData(Cache).GetBarsAsync(request, ChartTimeframe.M1.Width(),
                TestContext.Current.CancellationToken);
            chart.SetTimeframe(ChartTimeframe.M1);
            Assert.True(shared.Rows[1440].IsKnownQuiet);
            Assert.Equal(shared.Rows[1440], chart.Source!.Intervals[1440]);
            Assert.Equal(0, chart.Source.Intervals[1440].Volume);
            Assert.Null(chart.Source.Intervals[1440].Values);
            Assert.Equal(TradeCoverageStatus.Missing, chart.Source.Intervals[1441].Coverage);
        }
        finally { chart.Close(); }
    }

    [AvaloniaFact]
    public async Task DamageDuringContractPromptIdentifiesTheFailedRecording()
    {
        var damaged = Write(1, multiple: true);
        picker.Paths = [Write(0), damaged];
        var session = new CsvViewerSession(picker, () => null, (choices, _) =>
        {
            File.WriteAllBytes(damaged, [1, 2, 3]);
            return Task.FromResult<RecordedContract?>(choices.Single(c => c.Symbol == "ESZ3"));
        }, new(Cache));
        try
        {
            await session.OpenAsync();
            Assert.Null(session.Source);
            Assert.Contains(damaged, session.Error);
            Assert.DoesNotContain(picker.Paths[0], session.Error);
        }
        finally { session.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VerifiedSingleRecordingRetainsItsSavedYearButRejectsContradictoryDefinitions(bool empty)
    {
        picker.Paths = [Write(0, empty: empty)];
        var definition = Path.Combine(folder.FullName, "ES.definition.dbn");
        void Define(ushort year) => SyntheticDefinition.Write(definition, "ESZ3", 7,
            year, 12, HistoryProjection.Nanos(Start.AddHours(-1)), 250_000_000);
        var chart = Chart();
        var restored = Chart();
        var conflict = Chart();
        try
        {
            Define(2023);
            await chart.OpenInputAsync();
            var state = chart.Capture();
            Assert.Equal(2023, state.InputContractYear);
            File.Delete(definition);
            await restored.RestoreAsync(state);
            Assert.Null(restored.Session.Error);
            Assert.Equal(chart.Source!.Instrument, restored.Source!.Instrument);
            Define(2033);
            await conflict.RestoreAsync(state);
            Assert.Null(conflict.Source);
            Assert.Contains(picker.Paths[0], conflict.Session.Error);
            Assert.Same(state.Input, conflict.Capture().Input);
        }
        finally { chart.Close(); restored.Close(); conflict.Close(); }
    }

    [AvaloniaFact]
    public async Task SingleFileClockPreservesEveryReplayBoundaryAndSwitchesWidthsWithoutTheOriginal()
    {
        var stop = TestContext.Current.CancellationToken;
        ulong start = HistoryProjection.Nanos(Start);
        var path = Path.Combine(folder.FullName, "blocks.dbn.zst");
        using (var file = new SyntheticMboFile(start, true, start + Day, "ESZ3"))
        {
            file.Row('T', price: 99, size: 2, eventTime: start, receiveTime: start);
            for (ulong i = 1; i < 4096; i++)
                file.Row('N', eventTime: start + i, receiveTime: start + i);
            // The first event of block two crosses several boundaries at once.
            ulong next = start + 2 * HistoryProjection.Minute;
            file.Row('T', price: 101, size: 3, eventTime: next, receiveTime: next);
            file.Row('T', price: 100, size: 5, eventTime: next - 1, receiveTime: next + 1);
            File.WriteAllBytes(path, file.Compress());
        }
        picker.Paths = [path];
        var chart = Chart();
        var restored = Chart();
        try
        {
            await chart.OpenInputAsync();
            Assert.Null(chart.Session.Error);
            var timeline = chart.Source!.Day!;
            var state = chart.Capture();
            using (var stream = File.OpenRead(path))
            {
                var sequential = RecordedDay.Import(new DatabentoMboReader(stream), Start, state.Input!.Sha256, stop);
                for (int i = 0; i < RecordedDay.IntervalCount; i++)
                {
                    var from = Start + i * RecordedDay.Width;
                    Assert.Equal(sequential.SelectRange(from, from + RecordedDay.Width),
                        timeline.SelectRange(from, from + RecordedDay.Width));
                }
            }
            Assert.Equal(4096, timeline.SelectRange(Start, Start.AddMinutes(2)).ThroughRecord);
            File.Delete(path);
            new LocalMarketData(Cache).RegisterFile(Write(0, price: 999), stop);
            foreach (var width in ChartTimeframes.Choices)
            {
                chart.SetTimeframe(width);
                Assert.Equal(width.Width(), chart.Dataset!.Interval);
                Assert.Equal(10, chart.Dataset.Bars.Sum(b => b.Volume));
                Assert.Equal(101, chart.Dataset.Bars.Max(b => b.High));
            }
            await restored.RestoreAsync(state);
            Assert.Null(restored.Source);
            Assert.Contains(path, restored.Session.Error);
            Assert.Equal(state.Input, restored.Capture().Input);
        }
        finally { chart.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithdrawingOnePaneDuringSharedPreparationLeavesPeerAndAcceptedStudiesIntact(bool close)
    {
        var stop = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(15);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var path = Write(3);
        int prepared = 0;
        var library = new LocalMarketData(Cache, progress =>
        {
            if (progress.Path != path) return;
            if (progress.Stage == "prepared") Interlocked.Increment(ref prepared);
            if (progress.Stage != "decode") return;
            reached.TrySetResult();
            if (!resume.Wait(timeout, stop)) throw new TimeoutException();
        });
        var chart = new ChartDocument(Guid.NewGuid(), picker: picker, historyCache: library);
        var peer = new ChartDocument(Guid.NewGuid(), picker: picker, historyCache: library);
        try
        {
            picker.Paths = [Write(0), Write(1)];
            await chart.OpenInputAsync();
            var study = chart.Studies.Add(VwapDefinition.Id);
            await chart.Studies.Pending;
            var original = chart.Source;
            var result = Assert.IsType<VwapResult>(study.Result);
            picker.Paths = [path];
            var pending = chart.OpenInputAsync();
            await reached.Task.WaitAsync(timeout, stop);
            var other = peer.OpenInputAsync();
            try
            {
                await Task.Run(() => Assert.True(SpinWait.SpinUntil(() => library.MemoryUsage.SharedWaits > 0, timeout)), stop);
                if (close) chart.Close();
                else chart.Session.CancelImport();
                await pending.WaitAsync(timeout, stop);
            }
            finally { resume.Set(); }
            await other.WaitAsync(timeout, stop);
            Assert.Equal(1, prepared);
            Assert.True(peer.CanPick);
            Assert.Equal(path, peer.Session.InputReference!.Path);
            if (close) Assert.Null(chart.Source);
            else
            {
                Assert.Same(original, chart.Source);
                Assert.Same(result, study.Result);
                picker.Paths = [path, Write(4, partial: true)];
                await chart.OpenInputAsync();
                Assert.NotNull(chart.Session.Error);
                Assert.Same(original, chart.Source);
                Assert.Same(result, study.Result);
            }
        }
        finally { resume.Set(); chart.Close(); peer.Close(); }
    }
}
