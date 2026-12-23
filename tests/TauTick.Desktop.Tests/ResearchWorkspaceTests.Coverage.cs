using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Microsoft.Data.Sqlite;
using TauTick.Adapters.Databento;
using TauTick.Adapters.Databento.Tests;
using TauTick.Charting;
using TauTick.Desktop.Research;
using TauTick.MarketData;
using TauTick.Runtime;

namespace TauTick.Desktop.Tests;

public sealed partial class ResearchWorkspaceTests
{
    private async Task<HistoryView> SingleRecording(SyntheticMboFile file, int minutes = 1)
    {
        File.WriteAllBytes(Second, file.Compress());
        history.Library.RegisterFile(Second, Stop);
        return await history.Browse(new(Symbol, Edge, Edge.AddMinutes(minutes), SourcePath: Second), M1, Stop).LastAsync(Stop);
    }

    [AvaloniaFact]
    public async Task UnchangedPreviewKeepsExactTieAndMovedPreviewRoundsToNearestTick()
    {
        ulong t = HistoryProjection.Nanos(Edge), tie = t + 11_000_000_037;
        using var file = new SyntheticMboFile(t, true, t + HistoryProjection.Minute, Symbol);
        file.Row('R', eventTime: t, receiveTime: t);
        file.Row('T', 'A', price: 99, size: 2, eventTime: tie, receiveTime: tie);
        file.Row('T', 'B', price: 100, size: 3, eventTime: tie, receiveTime: tie);
        var view = await SingleRecording(file);
        var window = new ReplayWindow(new(view.Input, Edge, Edge + M1, [S15, M1]), Edge, null, Journal, null, () => { });
        T Find<T>(string id) where T : Control => window.FindControl<T>(id)!;
        async Task<string?> Move(string? id = null)
        {
            if (id != null) Find<Button>(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 1000 && Find<Button>("CancelSeek").IsEnabled; i++) await Task.Delay(10, Stop);
            Assert.False(Find<Button>("CancelSeek").IsEnabled, Find<TextBlock>("Feedback").Text);
            return Find<TextBlock>("Clock").Text;
        }
        try
        {
            window.Show();
            Assert.Contains("record 1 ", await Move());
            var shown = await Move("Step");
            Assert.Contains("record 2 ", shown);
            Assert.Contains("11.0000001", Find<TextBlock>("Preview").Text);
            Assert.Equal(shown, await Move("Confirm"));
            Assert.Contains("record 3 ", await Move("Step"));
            var slider = Find<Slider>("Playhead");
            slider.Value = 0;
            Assert.Contains("record 1 ", await Move("Confirm"));
            slider.Value = 110_000_001d / M1.Ticks;
            Assert.Contains("record 3 ", await Move("Confirm"));
        }
        finally { window.Close(); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DiscoveringChannelPreservesBothTimedAndUntimedPublicationFloors(bool known, bool snapshot)
    {
        var noon = Edge.AddHours(12);
        ulong t = HistoryProjection.Nanos(noon);
        using var file = new SyntheticMboFile(t, false, t + HistoryProjection.Minute, Symbol);
        if (known) file.Row('N', eventTime: t - 11_000_000_000, receiveTime: t);
        const byte gap = SyntheticMboFile.Gap | SyntheticMboFile.Last;
        file.Row('N', instrument: 8, flags: gap, eventTime: t - 10_000_000_000, receiveTime: t);
        file.Row('N', instrument: 8, flags: snapshot ? (byte)(gap | SyntheticMboFile.Snapshot) : gap,
            eventTime: snapshot ? t - 9_000_000_000 : ulong.MaxValue, receiveTime: t + 1);
        file.Row('N', instrument: 8, flags: gap, eventTime: t - 6_000_000_000, receiveTime: t + 2);
        file.Row('T', 'B', price: 100, size: 2, eventTime: t - 5_000_000_000, receiveTime: t + 3);
        File.WriteAllBytes(Second, file.Compress());
        history.Library.RegisterFile(Second, Stop);
        var view = await history.Browse(new(Symbol, noon - M1, noon + M1, SourcePath: Second), M1, Stop).LastAsync(Stop);
        using var replay = new ReplayGroup(new(view.Input, noon - M1, noon + M1, [M1, S15], 1));
        var early = await replay.Advance(noon.AddTicks(-1), stop: Stop);
        Assert.Null(early.Latest);
        Assert.All(early.Charts, series => Assert.All(series.Candles, c => Assert.Null(c.Values)));
        var published = await replay.Advance(noon, stop: Stop);
        Assert.Equal(2u, published.Latest!.Print.Quantity);
        Assert.False(published.Charts[0].Candles[0].IsClosed);
        Assert.Equal(2, published.Charts[0].Candles[0].Volume);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PartialTickEvidenceConstrainsTheOverviewDrillPinAndReopenedJournal(bool midRecording)
    {
        const string crude = "CLZ2023";
        ulong t = HistoryProjection.Nanos(Edge);
        using var a = new SyntheticMboFile(t - HistoryProjection.Day, true, t, crude);
        a.Row('T', 'A', price: 100, size: 1, eventTime: t - 100, receiveTime: t - 100);
        File.WriteAllBytes(First, a.Compress());
        using var b = new SyntheticMboFile(t, true, t + HistoryProjection.Minute, crude);
        b.Row('T', 'B', price: 100.02m, size: 2, eventTime: t, receiveTime: t);
        b.Row('T', 'A', price: 100.04m, size: 3, eventTime: t + 100, receiveTime: t + 100);
        File.WriteAllBytes(Second, b.Compress());
        history.Library.RegisterFolder(root, Stop);
        var request = new HistoryRequest(crude, Edge - M1, Edge + M1);
        var old = await history.Browse(request, M1, Stop).LastAsync(Stop);
        var draft = old.Input.WithTickSize(0.1m);
        SyntheticDefinition.Write(Path.Combine(root, "crude.definition.dbn.zst"), crude, 7, 2023, 12,
            midRecording ? t + 50 : t, 10_000_000);
        await Assert.ThrowsAsync<InvalidDataException>(() => history.Prepare(old with { Input = draft },
            DetailKind.Footprint, Edge, Edge + M1, draft.RowSize(2), Stop));
        await Assert.ThrowsAsync<InvalidDataException>(() => history.Activity(draft, Edge, Edge + M1,
            TimeOnly.MinValue, ActivityKind.Range, 1, draft.TickNanos, 1, Stop));
        await Assert.ThrowsAsync<InvalidDataException>(() => Journal.Save(draft, Edge, null, "wrong", "", null, null, Stop));
        Assert.Empty(Journal.Entries);
        var view = await history.Browse(request, M1, Stop).LastAsync(Stop);
        Assert.Null(view.Input.Instrument.TickSize);
        Assert.Throws<ArgumentException>(() => view.Input.WithTickSize(0.1m));
        var drill = await history.Inspect(view.Input, Edge, Edge + M1, S15, Stop);
        Assert.Throws<ArgumentException>(() => drill.Input.WithTickSize(0.1m));
        await Assert.ThrowsAsync<ArgumentException>(() => history.Activity(drill.Input, Edge, Edge + M1,
            TimeOnly.MinValue, ActivityKind.Range, 1, 100_000_000, 1, Stop));
        var input = drill.Input.WithTickSize(0.01m);
        var series = await history.Activity(input, Edge, Edge + M1, TimeOnly.MinValue,
            ActivityKind.Range, 1, input.TickNanos, 1, Stop);
        Assert.False(Assert.Single(series.Bars).Partial);
        var detail = await history.Prepare(drill, DetailKind.Footprint, Edge, Edge + M1, input.RowSize(2), Stop);
        Assert.Equal(2, detail.Levels![Edge].Rows.Count());
        var mark = await Journal.Save(input, Edge, Edge + M1, "verified", "", null, null, Stop);
        Assert.Null(mark.Dataset!.Segments[0].Instrument.TickSize);
        Assert.Equal(midRecording ? null : 0.01m, mark.Dataset.Segments[1].Instrument.TickSize);
        var restored = await Journal.Reopen(mark, null, Stop);
        Assert.Equal(10_000_000, restored.TickNanos);
        Assert.Throws<ArgumentException>(() => restored.WithTickSize(0.1m));
        await history.Library.PinAsync("two days", view.Input.Request(view.Start, view.End), M1, Stop);
        var pin = await history.Browse(history.Library.Pins().Single().Request(), M1, Stop).LastAsync(Stop);
        Assert.Throws<ArgumentException>(() => pin.Input.WithTickSize(0.1m));
    }

    [Fact]
    public async Task CancelingCsvInspectionOrReplayDoesNotPublishOrAdvance()
    {
        BarDataset data = new(new(Symbol, "GLBX", InstrumentKind.GenericSymbol), new("DB", "GLBX", "csv", "x", "7"),
            [new(Edge, M1, 10, 14, 8, 11, 20)]);
        var input = new ResearchInput(data.Instrument, Minutes: data);
        var canceled = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => history.Inspect(input, Edge, Edge.AddMonths(1), M1, canceled));
        using var replay = new ReplayGroup(new(input, Edge, Edge + M1, [M1]));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => replay.Advance(Edge + M1, stop: canceled));
        Assert.Null((await replay.Advance(Edge + S15, stop: Stop)).Charts[0].Candles[0].Values);
        Assert.Equal(data.Bars[0], (await replay.Advance(Edge + M1, stop: Stop)).Charts[0].Candles[0].Values);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChannelNoticeInsideAnEventInvalidatesDepthBeforePublishingTheTrade(bool selectedInstrument)
    {
        ulong t = HistoryProjection.Nanos(Edge);
        const ulong second = 1_000_000_000;
        using var file = new SyntheticMboFile(t, false, t + HistoryProjection.Minute, Symbol);
        file.Row('R', eventTime: t, receiveTime: t);
        file.Row('A', 'B', 1, 99, 15, eventTime: t, receiveTime: t);
        file.Row('T', 'B', price: 100, size: 2, flags: 0, eventTime: t + second, receiveTime: t + second);
        file.Row('N', instrument: selectedInstrument ? 7u : 8u, flags: selectedInstrument
            ? SyntheticMboFile.Gap : (byte)(SyntheticMboFile.Gap | SyntheticMboFile.Last),
            eventTime: t + 2 * second, receiveTime: t + 2 * second);
        file.Row('N', eventTime: t + 5 * second, receiveTime: t + 5 * second);
        file.Row('R', eventTime: t + 6 * second, receiveTime: t + 6 * second);
        var view = await SingleRecording(file);
        var plan = new ReplayPlan(view.Input, Edge, Edge + M1, [S15, M1], 1);
        using var live = new ReplayGroup(plan);
        var before = await live.Advance(Edge.AddSeconds(1), stop: Stop);
        Assert.Equal(15, Assert.Single(before.Depth!.Bids).Quantity);
        var gap = await live.Advance(Edge.AddSeconds(3), stop: Stop);
        Assert.Equal(before.Cursor, gap.Cursor);
        Assert.Equal(4, gap.Notice!.Position.Record);
        Assert.Equal(DepthStatus.Gap, gap.Depth!.Status);
        Assert.Empty(gap.Depth.Bids);
        Assert.Null(gap.Latest);
        Assert.All(gap.Charts, c => Assert.Null(c.Candles[0].Values));
        var mark = await Journal.SaveExact(plan, gap, "notice", "", null, null, Stop);
        Assert.Equal(0, mark.Observation!.VisibleTradeCount);
        using var restored = new ReplayGroup(plan with { Input = await Journal.Reopen(mark, null, Stop) });
        var frame = await restored.Advance(mark.ReplayClock!.Value,
            exact: new(mark.Event!.SegmentOrdinal, mark.Event.Position), notice: mark.Notice, stop: Stop);
        Assert.Equal(gap.Cursor, frame.Cursor);
        Assert.Equal(gap.Notice, frame.Notice);
        Assert.Equal(DepthStatus.Gap, frame.Depth!.Status);
        var next = await restored.Advance(frame.Clock, ReplayMove.Event, stop: Stop);
        Assert.Equal(5, next.Cursor!.Position.Record);
        Assert.Equal(2, next.Charts[0].Candles[0].Volume);
        Assert.Equal(DepthStatus.Gap, next.Depth!.Status);
        var clear = await restored.Advance(next.Clock, ReplayMove.Event, stop: Stop);
        Assert.Equal(DepthStatus.Available, clear.Depth!.Status);
        var heat = ReplayGroup.Heatmap(view.Input, Edge, Edge.AddSeconds(7), Stop);
        Assert.All(heat.Skip(2).Take(4), c => { Assert.True(c.HasGap); Assert.Empty(c.Peak.Bids); });
        Assert.False(heat[6].HasGap);
    }

    [Fact]
    public async Task HeatmapIncludesTheOpeningBookWhenTheExtractBeginsInsideAColumn()
    {
        ulong t = HistoryProjection.Nanos(Edge);
        using var file = new SyntheticMboFile(t + 500_000_000, true, t + HistoryProjection.Minute, Symbol);
        file.Row('R', eventTime: t + 98_000_000, receiveTime: t + 500_000_000);
        file.Row('A', 'B', 1, 99, 15, eventTime: t + 100_000_000, receiveTime: t + 500_000_001);
        file.Row('C', 'B', 1, 99, 15, eventTime: t + 700_000_000, receiveTime: t + 700_000_000);
        var input = (await SingleRecording(file)).Input;
        using var group = new ReplayGroup(new(input, Edge, Edge + M1, [M1]));
        var during = await group.Advance(Edge.AddMilliseconds(600), stop: Stop);
        var whole = Assert.Single(ReplayGroup.Heatmap(input, Edge, Edge.AddSeconds(1), Stop));
        var tail = Assert.Single(ReplayGroup.Heatmap(input, Edge.AddMilliseconds(500), Edge.AddSeconds(1), Stop));
        Assert.Equal(15, Assert.Single(during.Depth!.Bids).Quantity);
        Assert.Equal(during.Depth.Bids, whole.Peak.Bids);
        Assert.Equal(tail.Peak.Bids, whole.Peak.Bids);
        Assert.Empty(whole.Depth.Bids);
        Assert.True(whole.HasGap);
        Assert.False(tail.HasGap);
    }

    [Fact]
    public async Task RelocatedCaptureReusesVerifiedDefinitionsForTheSameRecordingOnly()
    {
        const string crude = "CLZ3";
        ulong t = HistoryProjection.Nanos(Edge);
        var folder = Directory.CreateDirectory(Path.Combine(root, "origin")).FullName;
        var path = Path.Combine(folder, "crude.dbn.zst");
        using var file = new SyntheticMboFile(t, true, t + HistoryProjection.Minute, crude);
        file.Row('T', 'B', price: 99.01m, size: 7, eventTime: t, receiveTime: t);
        File.WriteAllBytes(path, file.Compress());
        SyntheticDefinition.Write(Path.Combine(folder, "crude.definition.dbn.zst"), crude, 7, 2023, 12,
            t - HistoryProjection.Day, 10_000_000);
        history.Library.RegisterFolder(folder, Stop);
        var input = (await history.Browse(new(crude, Edge, Edge + M1), M1, Stop).LastAsync(Stop)).Input;
        var chart = await Journal.Save(input, Edge, Edge + M1, "original", "", null, null, Stop);
        var moved = Path.Combine(root, "new.dbn.zst");
        File.Move(path, moved);
        Directory.Delete(folder, true);
        history.Library.RegisterFile(moved, Stop);
        var verified = await Journal.Reopen(chart, null, Stop);
        var plan = new ReplayPlan(verified, Edge, Edge + M1, [S15, M1], 1, verified.RowSize(4));
        using var replay = new ReplayGroup(plan);
        var frame = await replay.Advance(Edge, stop: Stop);
        var exact = await Journal.SaveExact(plan, frame, "recapture", "", null, null, Stop);
        Assert.Null(exact.SuppliedTickNanos);
        Assert.NotEmpty(exact.Dataset!.Definitions);
        Assert.Equal(chart.Dataset!.ComputeId(), exact.Dataset.ComputeId());
        var again = await Journal.Reopen(Journal.Entries.First(), null, Stop);
        Assert.Equal(0.01m, again.Instrument.TickSize);
        Assert.Equal(40_000_000, again.RowSize(4));
        var other = (await View()).Input;
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            history.Library.CaptureDatasetAsync(other.Request(Edge, Edge + M1), null, Stop, exact.Dataset));
    }

    [Theory]
    [InlineData(Symbol, 0)]
    [InlineData("CLZ3", 1)]
    [InlineData("CLZ3", 2)]
    public async Task RelocatedMultiDayReplayRecapturesWithItsOwnDefinitions(string symbol, int localDefinitions)
    {
        ulong t = HistoryProjection.Nanos(Edge);
        ulong received = t - 2 * HistoryProjection.Day;
        using var a = new SyntheticMboFile(t - HistoryProjection.Day, true, t, symbol);
        a.Row('T', 'A', price: 99.1m, size: 2, eventTime: t - 100, receiveTime: t - 100);
        using var b = new SyntheticMboFile(t, true, t + HistoryProjection.Minute, symbol);
        b.Row('T', 'B', price: 99.2m, size: 3, eventTime: t, receiveTime: t);
        b.Row('T', 'B', price: 99.3m, size: 4, eventTime: t, receiveTime: t);
        File.WriteAllBytes(First, a.Compress());
        File.WriteAllBytes(Second, b.Compress());
        SyntheticDefinition.Write(Path.Combine(root, "origin.definition.dbn.zst"), symbol, 7, 2023, 12, received, 100_000_000);
        history.Library.RegisterFolder(root, Stop);
        var view = await history.Browse(Request with { Symbol = symbol }, M1, Stop).LastAsync(Stop);
        var mark = await Journal.Save(view.Input, view.Start, view.End, "interval", "", null, null, Stop);

        var folder = Directory.CreateDirectory(Path.Combine(root, "moved")).FullName;
        File.Move(First, Path.Combine(folder, "a.dbn.zst"));
        File.Move(Second, Path.Combine(folder, "b.dbn.zst"));
        for (int i = 0; i < localDefinitions; i++)
            SyntheticDefinition.Write(Path.Combine(folder, $"{i}.definition.dbn.zst"), symbol, 7, 2023, 12,
                received, (i + 1) * 10_000_000);
        var relocated = new LocalMarketData(Path.Combine(root, "fresh-cache"));
        relocated.RegisterFolder(folder, Stop);
        var journal = new ResearchJournal(relocated, new(Path.Combine(root, "research.db")));
        var input = await journal.Reopen(journal.Entries.Single(), null, Stop);
        Assert.Equal(0.1m, input.Instrument.TickSize);
        var plan = new ReplayPlan(input, view.Start, view.End, [S15, M1], 1, input.RowSize(2));
        using var replay = new ReplayGroup(plan);
        var before = await replay.Advance(Edge.AddTicks(-1), stop: Stop);
        var firstTie = await replay.Advance(before.Clock, ReplayMove.Event, stop: Stop);
        Assert.Equal((1, 1L), (firstTie.Cursor!.Segment, firstTie.Cursor.Position.Record));
        await journal.SaveExact(plan, firstTie, "first tie", "after moving both files", null, null, Stop);
        var exact = journal.Entries.Single(m => m.Event != null);
        Assert.Equal(mark.Dataset!.ComputeId(), exact.Dataset!.ComputeId());
        Assert.Equal(5, exact.Observation!.VisibleTradeVolume);
        var again = await journal.Reopen(exact, null, Stop);
        Assert.Equal(200_000_000, again.RowSize(2));
        using var restored = new ReplayGroup(plan with { Input = again });
        var saved = await restored.Advance(exact.ReplayClock!.Value,
            exact: new(exact.Event!.SegmentOrdinal, exact.Event.Position), stop: Stop);
        Assert.Equal(firstTie.Cursor, saved.Cursor);
        Assert.Equal(firstTie.Charts[1].Candles, saved.Charts[1].Candles);
        var next = await restored.Advance(saved.Clock, ReplayMove.Event, stop: Stop);
        Assert.Equal(2, next.Cursor!.Position.Record);
        Assert.Equal(7, next.Charts[1].Candles[1].Volume);

        var request = input.Request(view.Start, view.End);
        var wrongTick = await Assert.ThrowsAsync<InvalidDataException>(() => relocated.CaptureDatasetAsync(
            request with { ExpectedTickSize = 0.01m }, null, Stop, mark.Dataset));
        Assert.Contains("Tick size conflicts", wrongTick.Message);
        var segments = mark.Dataset.Segments.ToArray();
        segments[0] = segments[0] with { Revision = new string('A', 64) };
        var wrongDay = await Assert.ThrowsAsync<InvalidDataException>(() => relocated.CaptureDatasetAsync(
            request, null, Stop, mark.Dataset with { Segments = segments }));
        Assert.Contains("different recording selection", wrongDay.Message);
    }

    [AvaloniaFact]
    public async Task LoadedFootprintExplainsCrowdedRowsUntilThePriceScaleFits()
    {
        var window = new ResearchWindow(root);
        T Find<T>(string id) where T : Control => window.FindControl<T>(id)!;
        try
        {
            window.Show();
            await FinishWork(window);
            Find<TextBox>("PathEntry").Text = root;
            await FinishWork(window, "Register");
            Find<TextBox>("PeriodFrom").Text = "2023-11-13 23:59";
            Find<TextBox>("PeriodTo").Text = "2023-11-14 00:01";
            await FinishWork(window, "Browse");
            window.UpdateLayout();
            var chart = Assert.Single(Assert.IsType<Grid>(Find<Grid>("Plot").Children[0]).Children.OfType<BarChart>());
            Assert.True(chart.TryRestorePriceRange(new(80, 120)));
            Find<ComboBox>("Kind").SelectedIndex = (int)DetailKind.Footprint;
            await FinishWork(window, "LoadDetail");
            var hint = Find<TextBlock>("DetailHint");
            Assert.NotNull(chart.PreparedLayout);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
            Assert.True(chart.CrowdedFootprintRows);
            Assert.Contains("Stretch the price axis", hint.Text);
            var time = chart.VisibleTimeRange;
            await FinishWork(window, "ToggleRows");
            Assert.DoesNotContain("Stretch", hint.Text);
            await FinishWork(window, "ToggleRows");
            Assert.True(chart.TryRestorePriceRange(new(99.9m, 101.1m)));
            Assert.NotNull(chart.PreparedLayout);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
            Assert.True(chart.ShowingFootprints);
            Assert.DoesNotContain("Stretch", hint.Text);
            Assert.Equal(time, chart.VisibleTimeRange);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task RefreshingOneMinutePreservesTapeOrderAcrossRecordingsAndLatePrints()
    {
        ulong t = HistoryProjection.Nanos(Edge), next = t + HistoryProjection.Minute;
        using var file = new SyntheticMboFile(t, true, t + 2 * HistoryProjection.Minute, Symbol);
        file.Row('T', 'A', price: 99, size: 2, eventTime: next, receiveTime: next);
        file.Row('T', 'B', price: 100, size: 3, eventTime: next - 100, receiveTime: next + 100);
        File.WriteAllBytes(Second, file.Compress());
        var window = new ResearchWindow(root);
        T Find<T>(string id) where T : Control => window.FindControl<T>(id)!;
        string[] Tape() => Find<ListBox>("Tape").Items.Select(item => item!.ToString()!).ToArray();
        try
        {
            window.Show();
            await FinishWork(window);
            Find<TextBox>("PathEntry").Text = root;
            await FinishWork(window, "Register");
            Find<TextBox>("PeriodFrom").Text = "2023-11-13 23:59";
            Find<TextBox>("PeriodTo").Text = "2023-11-14 00:02";
            await FinishWork(window, "Browse");
            await FinishWork(window, "LoadDetail");
            var combined = Tape();
            Assert.Collection(combined,
                first => Assert.Contains("first.dbn.zst   record 3", first),
                second => Assert.Contains("second.dbn.zst   record 1", second),
                late => Assert.Contains("second.dbn.zst   record 2", late));
            Find<TextBox>("From").Text = "2023-11-14 00:00";
            Find<TextBox>("Until").Text = "2023-11-14 00:01";
            await FinishWork(window, "Unload");
            Assert.Equal(combined[..2], Tape());
            await FinishWork(window, "LoadDetail");
            Assert.Equal(combined, Tape());
            var list = Find<ListBox>("Tape");
            list.SelectedIndex = 1;
            var tape = list.ItemsSource;
            await FinishWork(window, "ToggleRows");
            Assert.Same(tape, list.ItemsSource);
            Assert.Equal(1, list.SelectedIndex);
            Find<ComboBox>("Kind").SelectedIndex = (int)DetailKind.Footprint;
            await FinishWork(window, "LoadDetail");
            var mixed = Tape();
            Assert.Contains("Bid 0 × Ask 3", mixed[0]);
            Assert.Equal(combined, mixed[1..]);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ClippedGroupsFallBackWithoutMovingAnyCandlesUntilLabelsFit()
    {
        ulong t = HistoryProjection.Nanos(Edge);
        using var file = new SyntheticMboFile(t, true, t + 2 * HistoryProjection.Minute, Symbol);
        file.Row('T', 'A', price: 101, size: 1, eventTime: t, receiveTime: t);
        t += HistoryProjection.Minute;
        for (int j = 0; j <= 10; j++)
            file.Row('T', 'A', price: 100 + j, size: 1, eventTime: t, receiveTime: t);
        var view = await SingleRecording(file, 2);
        var detail = await history.Prepare(view, DetailKind.Footprint, view.Start, view.End, 1_000_000_000, Stop);
        var series = new FootprintSeries("groups", Symbol, 7, Edge, M1, null,
            [detail.Levels![Edge], detail.Levels[Edge + M1]]);
        var data = new BarDataset(view.Input.Instrument, view.Input.Identity, [.. view.Rows.Select(r => r.Values!)]);
        var fit = ChartViewport.Fit(data);
        var small = ChartLayout.Create(data, fit, new(640, 320), 1)!;
        var before = small.Candles.ToArray();
        var compact = FootprintLayout.Create(small, data, M1, series, view.Rows, true, true);
        Assert.True(compact.Crowded);
        Assert.False(compact.Showing);
        Assert.Empty(compact.Rows);
        Assert.Equal(before, small.Candles);
        var large = ChartLayout.Create(data, fit, new(640, 800), 1)!;
        var expanded = FootprintLayout.Create(large, data, M1, series, view.Rows, true, false);
        Assert.Equal(12, expanded.Rows.Count);
        foreach (var (a, b) in expanded.Rows.Skip(1).Zip(expanded.Rows.Skip(2)))
            Assert.True(b.BidCell.Bottom <= a.BidCell.Top);
    }

    [AvaloniaFact]
    public async Task FitTargetsTheVisibleActivityChartAndRestoresPickingOnlyOnTimeBars()
    {
        var window = new ResearchWindow(root);
        T Find<T>(string id) where T : Control => window.FindControl<T>(id)!;
        try
        {
            window.Show();
            await FinishWork(window);
            Find<TextBox>("PathEntry").Text = root;
            await FinishWork(window, "Register");
            Find<TextBox>("PeriodFrom").Text = "2023-11-13 23:59";
            Find<TextBox>("PeriodTo").Text = "2023-11-14 00:01";
            await FinishWork(window, "Browse");
            var children = Assert.IsType<Grid>(Find<Grid>("Plot").Children[0]).Children;
            var chart = Assert.Single(children.OfType<BarChart>());
            var activity = Assert.Single(children.OfType<ActivityChart>());
            var range = new ChartTimeRange((Edge - M1).Ticks, Edge.Ticks);
            var price = new ChartPriceRange(93, 107);
            Assert.True(chart.TryRestoreTimeRange(range));
            Assert.True(chart.TryRestorePriceRange(price));
            await FinishWork(window, "Pick");
            Assert.True(chart.PickingBars);
            Find<TextBox>("SizeInput").Text = "1";
            await FinishWork(window, "TickBars");
            Assert.True(activity.IsVisible, Find<TextBlock>("Status").Text);
            Assert.False(chart.PickingBars);
            Assert.False(Find<Button>("Pick").IsEnabled);
            Assert.Equal(3, activity.View.Count);
            activity.Restore(new(activity.View.Series, 1, 1));
            await FinishWork(window, "Fit");
            Assert.Equal(0, activity.View.First);
            Assert.Equal(3, activity.View.Count);
            await FinishWork(window, "TimeBars");
            Assert.True(Find<Button>("Pick").IsEnabled);
            Assert.Equal(range, chart.VisibleTimeRange);
            Assert.Equal(price, chart.ManualPriceRange);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DamagedObservationsLeaveOtherBookmarksAndTheCatalogUsable()
    {
        var db = Path.Combine(root, "research.sqlite");
        var library = new LocalMarketData(Path.Combine(root, "history"));
        library.RegisterFile(Second, Stop);
        var input = ResearchInput.From((await library.GetBarsAsync(new(Symbol, Edge, Edge + M1), M1, Stop)).Source);
        var journal = new ResearchJournal(library, new(db));
        foreach (var name in new[] { "bad checksum", "intact", "later version", "broken json" })
            await journal.Save(input, Edge, Edge + M1, name, "retained note", null, null, Stop);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE research_bookmarks SET digest=zeroblob(32) WHERE name='bad checksum';
                UPDATE research_bookmarks SET version=2 WHERE name='later version';
                UPDATE research_bookmarks SET payload=X'7B', digest=$hash WHERE name='broken json';
                """;
            command.Parameters.AddWithValue("$hash", System.Security.Cryptography.SHA256.HashData("{"u8));
            command.ExecuteNonQuery();
        }
        var window = new ResearchWindow(root);
        T Find<T>(string id) where T : Control => window.FindControl<T>(id)!;
        try
        {
            window.Show();
            await FinishWork(window);
            Assert.Equal(Symbol, Find<ComboBox>("Contract").SelectedItem);
            Assert.Equal("intact", Assert.Single(Find<ListBox>("Marks").Items));
            Assert.Contains("retained note", Find<TextBlock>("Annotation").Text);
            foreach (var name in new[] { "bad checksum", "later version", "broken json" })
                Assert.Contains(name, Find<TextBlock>("JournalWarning").Text);
            await FinishWork(window, "Refresh");
            Find<TextBox>("PeriodTo").Text = "2023-11-14 00:01";
            await FinishWork(window, "Browse");
            Assert.Contains("1 priced", Find<TextBlock>("Summary").Text);
            Find<TextBox>("MarkName").Text = "new note";
            await FinishWork(window, "SavePoint");
            Assert.Equal(["new note", "intact"], Find<ListBox>("Marks").Items.Cast<string>());
            Assert.Contains("bad checksum", Find<TextBlock>("JournalWarning").Text);
            File.WriteAllText(db, "unreadable database");
            await FinishWork(window, "Refresh");
            Assert.Equal(Symbol, Find<ComboBox>("Contract").SelectedItem);
            Assert.Contains("Journal unavailable", Find<TextBlock>("JournalWarning").Text);
            Assert.Empty(Find<ListBox>("Marks").Items);
            Assert.True(string.IsNullOrEmpty(Find<TextBlock>("Annotation").Text));
        }
        finally { window.Close(); }
    }

    private static async Task FinishWork(ResearchWindow window, string? action = null)
    {
        if (action != null) window.FindControl<Button>(action)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var cancel = window.FindControl<Button>("CancelWork")!;
        for (int i = 0; i < 1000 && cancel.IsEnabled; i++) await Task.Delay(10, Stop);
        Assert.False(cancel.IsEnabled, window.FindControl<TextBlock>("Status")!.Text);
    }
}
