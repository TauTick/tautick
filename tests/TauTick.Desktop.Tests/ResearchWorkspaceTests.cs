using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using TauTick.Desktop.Research;
using TauTick.Charting;
using TauTick.Adapters.Databento;
using TauTick.Adapters.Databento.Tests;
using TauTick.MarketData;
using TauTick.Runtime;

namespace TauTick.Desktop.Tests;

public sealed partial class ResearchWorkspaceTests : IDisposable
{
    private static CancellationToken Stop => TestContext.Current.CancellationToken;
    private static readonly DateTimeOffset Edge = new(2023, 11, 14, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan M1 = TimeSpan.FromMinutes(1), S15 = TimeSpan.FromSeconds(15);
    private readonly string root = Directory.CreateTempSubdirectory("tau-research-").FullName;
    private const string Symbol = "ESZ2023";
    private readonly HistoryWorkspace history;
    private string First => Path.Combine(root, "first.dbn.zst");
    private string Second => Path.Combine(root, "second.dbn.zst");
    private ResearchJournal Journal => new(history.Library, new(Path.Combine(root, "research.db")));
    private static HistoryRequest Request => new(Symbol, Edge - M1, Edge + M1);

    public ResearchWorkspaceTests() => history = new(new(Path.Combine(root, "cache")));

    // A window registers these files in its own library. Headless history readers
    // use RegisterPair. Single-recording and CSV cases supply their own input.
    private void WritePair()
    {
        ulong edge = HistoryProjection.Nanos(Edge);
        using var a = new SyntheticMboFile(edge - HistoryProjection.Day, true, edge, Symbol);
        ulong t = edge - 5_000_000_000;
        a.Row('R', eventTime: t, receiveTime: t);
        a.Row('A', 'B', 1, 100, 8, eventTime: t, receiveTime: t);
        a.Row('T', 'B', price: 100, size: 2, eventTime: t, receiveTime: t);
        File.WriteAllBytes(First, a.Compress());
        using var b = new SyntheticMboFile(edge, true, edge + HistoryProjection.Day, Symbol);
        b.Row('T', 'A', price: 100.25m, size: 3, eventTime: t, receiveTime: edge);
        b.Row('T', 'N', price: 101, size: 4, flags: 0, eventTime: edge, receiveTime: edge);
        b.Row('C', 'B', 1, 100, 5, eventTime: edge, receiveTime: edge);
        b.Row('N', flags: SyntheticMboFile.Gap | SyntheticMboFile.Last, eventTime: edge + 2_000_000_000, receiveTime: edge + 2_000_000_000);
        b.Row('R', eventTime: edge + 3_000_000_000, receiveTime: edge + 3_000_000_000);
        b.Row('N', eventTime: edge + HistoryProjection.Minute, receiveTime: edge + HistoryProjection.Minute);
        File.WriteAllBytes(Second, b.Compress());
    }

    private void RegisterPair()
    {
        WritePair();
        history.Library.RegisterFolder(root, Stop);
    }

    private async Task<HistoryView> View() => await history.Browse(Request, M1, Stop).LastAsync(Stop);
    public void Dispose() => Directory.Delete(root, true);

    private static Task FinishWork(ResearchWindow window, string? action = null)
    {
        if (action != null) window.FindControl<Button>(action)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        return WaitForIdle(window, "CancelWork", "Status");
    }

    private static Task FinishSeek(ReplayWindow window) => WaitForIdle(window, "CancelSeek", "Feedback");

    private static async Task WaitForIdle(Window window, string name, string status)
    {
        var cancel = window.FindControl<Button>(name)!;
        await WaitUntil(cancel, () => !cancel.IsEnabled);
        Assert.False(cancel.IsEnabled, window.FindControl<TextBlock>(status)!.Text);
    }

    private static async Task WaitUntil(Control control, Func<bool> ready)
    {
        if (ready()) return;
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (ready()) finished.TrySetResult();
        }

        control.PropertyChanged += Changed;
        try { await finished.Task.WaitAsync(TimeSpan.FromSeconds(10), Stop); }
        finally { control.PropertyChanged -= Changed; }
    }

    // Cancel enables the next command immediately. Observe the async void handler's
    // lifetime too, so the assertions run after the old worker has returned to the UI.
    private sealed class TrackedClick(SynchronizationContext ui) : SynchronizationContext
    {
        private readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int pending;

        public override void Post(SendOrPostCallback d, object? state) => ui.Post(d, state);
        public override void OperationStarted() => pending++;
        public override void OperationCompleted()
        {
            if (--pending == 0) finished.TrySetResult();
        }

        public static Task Start(Button button)
        {
            var ui = Current!;
            var click = new TrackedClick(ui);
            SetSynchronizationContext(click);
            try { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
            finally { SetSynchronizationContext(ui); }
            return click.finished.Task.WaitAsync(TimeSpan.FromSeconds(10), Stop);
        }
    }

    [Fact]
    public async Task PrefixReplacedByCorrectedMonthAndNarrowDetailKeepsOriginalSelection()
    {
        RegisterPair();
        var views = await history.Browse(Request, M1, Stop).ToArrayAsync(Stop);
        Assert.True(views[0].Provisional);
        Assert.Equal(2, views[0].Rows[0].Volume);
        var final = views[^1];
        Assert.Equal(5, final.Rows[0].Volume);
        Assert.True((await View()).Input.Source!.CacheHit);
        Assert.DoesNotContain(history.Library.Discover(Symbol, Stop), f => f.ExecutionsCached);
        var competing = Path.Combine(root, "0.dbn.zst");
        File.Copy(First, competing);
        history.Library.RegisterFile(competing, Stop);
        var detail = await history.Prepare(final, DetailKind.Footprint, Edge - M1, Edge, 1_000_000_000, Stop);
        var level = Assert.Single(detail.Levels![Edge - M1].Rows);
        Assert.Equal((2L, 3L), (level.BuyVolume, level.SellVolume));
        var trades = await history.Prepare(final, DetailKind.Trades, Edge - M1, Edge + M1, 1, Stop);
        Assert.Equal([First, Second, Second], trades.Trades!.Select(x => x.Origin!.Path));
        Assert.Single(Assert.Single(trades.Remove(DetailKind.Trades, Edge - M1, Edge, Stop)).Trades!);
        var close = await history.Inspect(final.Input, Edge - S15, Edge + S15, S15, Stop);
        Assert.Equal([5L, 4L], close.Rows.Select(b => b.Volume!.Value));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            history.Prepare(final, DetailKind.Depth, Edge, Edge + M1, 1, cancel.Token));
    }

    [Fact]
    public async Task AmbiguousPrefixDefersToTheOnlyCompatibleMultiDayMapping()
    {
        RegisterPair();
        ulong edge = HistoryProjection.Nanos(Edge);
        using var other = new SyntheticMboFile(edge - HistoryProjection.Day, false, edge, "OTHER", Symbol);
        other.Row('T', 'A', price: 999, size: 77, instrument: 8, eventTime: edge - 100, receiveTime: edge - 100);
        var competitor = Path.Combine(root, "other.dbn.zst");
        File.WriteAllBytes(competitor, other.Compress());
        history.Library.RegisterFile(competitor, Stop);

        var firstDay = Request with { EndUtc = Edge, ThroughDay = DateOnly.FromDateTime(Edge.AddDays(-1).Date) };
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            history.Browse(firstDay, M1, Stop).LastAsync(Stop).AsTask());
        Assert.Contains("Incompatible mappings", error.Message);
        var view = Assert.Single(await history.Browse(Request, M1, Stop).ToArrayAsync(Stop));
        Assert.False(view.Provisional);
        Assert.Equal(7u, view.Input.Source!.InstrumentId);
        Assert.Equal([First, Second], view.Input.Source.Segments.Select(s => s.Origin.Path));
        Assert.Equal(5, view.Rows[0].Volume);
    }

    [Fact]
    public async Task TiedPublicationsRestoreExactBookAndAllTimeframesWithoutLeakingBufferedTrade()
    {
        RegisterPair();
        var view = await View();
        var plan = new ReplayPlan(view.Input, Edge - M1, Edge + M1, [M1, S15], 32, 1);
        using var group = new ReplayGroup(plan);
        var a = await group.Advance(Edge.AddSeconds(-1), stop: Stop);
        Assert.Equal(8, a.Depth!.Bids.Single().Quantity);
        var b = await group.Advance(a.Clock, ReplayMove.Trade, stop: Stop);
        Assert.Equal(1, b.Cursor!.Position.Record);
        Assert.Equal(5, b.Charts[0].Candles[0].Volume);
        Assert.Null(b.Charts[0].Candles[1].Values);
        var c = await group.Advance(b.Clock, ReplayMove.Event, stop: Stop);
        Assert.Equal(3, c.Cursor!.Position.Record);
        Assert.Equal(3, c.Depth!.Bids.Single().Quantity);
        Assert.Equal(4, c.Charts[1].Levels[4].Rows.Single().UnknownVolume);
        Assert.Equal(8, b.Depth!.Bids.Single().Quantity);
        for (int i = 0; i < 3; i++)
        {
            using var seek = new ReplayGroup(plan with { ReadAhead = i + 1 });
            var restored = await seek.Advance(Edge, exact: b.Cursor, stop: Stop);
            Assert.Equal(b.Cursor, restored.Cursor);
            Assert.Equal(b.Depth.Bids, restored.Depth!.Bids);
            var next = await seek.Advance(Edge, stop: Stop);
            Assert.Equal(c.Cursor, next.Cursor);
            Assert.Equal(c.Charts[1].Candles, next.Charts[1].Candles);
        }
        var heat = ReplayGroup.Heatmap(view.Input, Edge.AddSeconds(-1), Edge.AddSeconds(4), Stop);
        Assert.Equal(8, heat[0].Depth.Bids.Single().Quantity);
        Assert.Equal(3, heat[1].Depth.Bids.Single().Quantity);
        Assert.True(heat[3].HasGap);
        Assert.False(heat[4].HasGap);
        Assert.Empty(heat[4].Depth.Bids);
    }

    [Fact]
    public async Task OfflineAnnotationAndVerifiedRelocationKeepInstantSeparateFromEvent()
    {
        RegisterPair();
        var view = await View();
        var plan = new ReplayPlan(view.Input, Edge - M1, Edge + M1, [M1]);
        using var group = new ReplayGroup(plan);
        var frame = await group.Advance(Edge, stop: Stop);
        var exact = frame.Cursor!;
        await Journal.SaveExact(plan, frame, "tie", "reload", 101, null, Stop);
        await Journal.Save(view.Input, Edge, null, "point", "no event", null, null, Stop);
        var moved = Path.Combine(root, "moved.dbn.zst");
        File.Move(Second, moved);
        var marks = Journal.Entries;
        Assert.Null(marks[0].Event);
        Assert.Equal("reload", marks[1].Note);
        Assert.Equal(101, marks[1].Price);
        await Assert.ThrowsAsync<InvalidDataException>(() => Journal.Reopen(marks[1], null, Stop));
        history.Library.RegisterFile(moved, Stop);
        var input = await Journal.Reopen(marks[1], null, Stop);
        using var replay = new ReplayGroup(new(input, Edge - M1, Edge + M1, [M1]));
        Assert.Equal(exact, (await replay.Advance(Edge, exact: exact, stop: Stop)).Cursor);
        File.Copy(First, moved, true);
        await Assert.ThrowsAsync<InvalidDataException>(() => Journal.Reopen(marks[1], null, Stop));
    }

    [Fact]
    public async Task OrdinalBarsUseSessionPrefixAndNeverSplitPrints()
    {
        RegisterPair();
        var input = (await View()).Input;
        var tick = (await history.Activity(input, Edge - S15, Edge + S15, TimeOnly.MinValue,
            ActivityKind.Tick, 2, 250_000_000, 4, Stop)).Bars;
        Assert.Equal([false, true], tick.Select(b => b.Partial));
        Assert.Equal(5, tick[0].Volume);
        Assert.Single(tick[0].Levels.Rows);
        var range = (await history.Activity(input, Edge - S15, Edge + S15, new(17, 0),
            ActivityKind.Range, 3, 250_000_000, 1, Stop)).Bars;
        Assert.False(Assert.Single(range).Partial);
        Assert.Equal(9, range[0].Volume);
        var singles = (await history.Activity(input, Edge - S15, Edge + S15, new(17, 0),
            ActivityKind.Tick, 1, 250_000_000, 1, Stop)).Bars;
        Assert.Equal(3, singles.Count);
        Assert.Equal(singles[0].First.Print.Position.EventNanoseconds, singles[1].First.Print.Position.EventNanoseconds);
    }

    [Fact]
    public async Task ActivityThresholdAndSessionCoverageAreIndependentAcrossWarmupAndGaps()
    {
        var noon = Edge.AddHours(12);
        ulong t = HistoryProjection.Nanos(noon), minute = HistoryProjection.Minute;
        using var recording = new SyntheticMboFile(t, true, t + 4 * minute, Symbol);
        void Pair(ulong time)
        {
            recording.Row('T', 'B', price: 100, size: 2, eventTime: time, receiveTime: time);
            recording.Row('T', 'A', price: 100.25m, size: 3, eventTime: time + 1, receiveTime: time + 1);
        }
        Pair(t);
        recording.Row('N', eventTime: t + minute, receiveTime: t + minute);
        recording.Row('N', flags: SyntheticMboFile.Gap | SyntheticMboFile.Last,
            eventTime: t + minute + 1_000_000_000, receiveTime: t + minute + 1_000_000_000);
        Pair(t + 2 * minute);
        Pair(t + 3 * minute);
        recording.Row('N', eventTime: t + 4 * minute, receiveTime: t + 4 * minute);
        File.WriteAllBytes(Second, recording.Compress());
        history.Library.RegisterFile(Second, Stop);
        var view = await history.Browse(new(Symbol, noon, noon + 4 * M1, SourcePath: Second), M1, Stop).LastAsync(Stop);
        foreach (var kind in new[] { ActivityKind.Tick, ActivityKind.Range })
        {
            Task<ActivitySeries> Build(TimeOnly anchor, int minutes) => history.Activity(view.Input, noon,
                noon.AddMinutes(minutes), anchor, kind, kind == ActivityKind.Tick ? 2 : 1, 250_000_000, 1, Stop);
            var missing = await Build(TimeOnly.MinValue, 1);
            Assert.Equal(new ActivitySession(Edge, TradeCoverageStatus.Missing, TradeCoverageStatus.Complete),
                Assert.Single(missing.Sessions));
            var closed = Assert.Single(missing.Bars);
            Assert.False(closed.Partial);
            Assert.Equal(TradeCoverageStatus.Partial, closed.Coverage);

            var gap = await Build(new(12, 0), 4);
            Assert.Equal(new ActivitySession(noon, null, TradeCoverageStatus.Partial), Assert.Single(gap.Sessions));
            Assert.All(gap.Bars, b => Assert.False(b.Partial));
            Assert.Equal([TradeCoverageStatus.Complete, TradeCoverageStatus.Partial, TradeCoverageStatus.Partial],
                gap.Bars.Select(b => b.Coverage));
            var reset = await Build(new(12, 3), 4);
            Assert.Equal(2, reset.Sessions.Count);
            Assert.Equal(TradeCoverageStatus.Complete, reset.Bars[^1].Coverage);
        }
    }

    [Fact]
    public async Task OneTickGroupingRetainsOffGridExecutionPricesInBothActivityTypes()
    {
        RegisterPair();
        ulong t = HistoryProjection.Nanos(Edge);
        using var recording = new SyntheticMboFile(t, true, t + HistoryProjection.Minute, Symbol);
        recording.Row('T', 'B', price: 99.10m, size: 2, eventTime: t, receiveTime: t);
        File.WriteAllBytes(Second, recording.Compress());
        history.Library.RegisterFile(Second, Stop);
        var view = await View();
        var detail = await history.Prepare(view, DetailKind.Footprint, Edge, Edge + M1, view.Input.RowSize(1), Stop);
        var exact = Assert.Single(detail.Levels![Edge].Rows);
        Assert.Equal(99_100_000_000, exact.PriceNanos);
        foreach (var kind in new[] { ActivityKind.Tick, ActivityKind.Range })
        {
            var bar = Assert.Single((await history.Activity(view.Input, Edge, Edge + M1, TimeOnly.MinValue,
                kind, 1, view.Input.TickNanos, 1, Stop)).Bars);
            Assert.Equal(99.10m, bar.Low);
            Assert.Equal(exact, Assert.Single(bar.Levels.Rows));
            var grouped = Assert.Single((await history.Activity(view.Input, Edge, Edge + M1, TimeOnly.MinValue,
                kind, 1, view.Input.TickNanos, 4, Stop)).Bars);
            Assert.Equal(99_000_000_000, Assert.Single(grouped.Levels.Rows).PriceNanos);
        }
    }

    [Fact]
    public async Task CandleStepAfterRoundedEventAndExactRestoreStopsAtTheFirstBoundaryPublication()
    {
        ulong t = HistoryProjection.Nanos(Edge);
        ulong boundary = t + HistoryProjection.FifteenSeconds;
        using var recording = new SyntheticMboFile(t, true, t + HistoryProjection.Minute, Symbol);
        recording.Row('R', eventTime: t, receiveTime: t);
        recording.Row('T', 'B', price: 99, size: 2, eventTime: boundary - 1, receiveTime: boundary);
        recording.Row('T', 'A', price: 100, size: 3, eventTime: boundary, receiveTime: boundary);
        recording.Row('T', 'A', price: 101, size: 4, eventTime: boundary, receiveTime: boundary);
        recording.Row('N', eventTime: boundary + HistoryProjection.FifteenSeconds, receiveTime: t + HistoryProjection.Minute);
        File.WriteAllBytes(Second, recording.Compress());
        history.Library.RegisterFile(Second, Stop);
        var view = await history.Browse(new(Symbol, Edge, Edge + M1, SourcePath: Second), M1, Stop).LastAsync(Stop);
        var plan = new ReplayPlan(view.Input, Edge, Edge + M1, [S15, M1], 1);
        using var live = new ReplayGroup(plan);
        await live.Advance(Edge, stop: Stop);
        var before = await live.Advance(Edge, ReplayMove.Event, stop: Stop);
        Assert.Equal(Edge + S15, before.Clock);
        Assert.Equal(2, before.Cursor!.Position.Record);
        Assert.False(before.Charts[0].Candles[0].IsClosed);
        var saved = await Journal.SaveExact(plan, before, "rounded", "", null, null, Stop);
        var input = await Journal.Reopen(saved, null, Stop);
        using var restored = new ReplayGroup(plan with { Input = input, ReadAhead = 16 });
        var address = new EventAddress(saved.Event!.SegmentOrdinal, saved.Event.Position);
        var again = await restored.Advance(saved.ReplayClock!.Value, exact: address, stop: Stop);
        Assert.Equal(before.Cursor, again.Cursor);
        foreach (var group in new[] { live, restored })
        {
            var next = await group.Advance(before.Clock, ReplayMove.Candle, stop: Stop);
            Assert.Equal(3, next.Cursor!.Position.Record);
            Assert.Equal(before.Clock, next.Clock);
            Assert.True(next.Charts[0].Candles[0].IsClosed);
            Assert.Equal(3, next.Charts[0].Candles[1].Volume);
            Assert.Equal(5, next.Charts[1].Candles[0].Volume);
            var later = await group.Advance(next.Clock, ReplayMove.Candle, stop: Stop);
            Assert.Equal(5, later.Cursor!.Position.Record);
            Assert.Equal(7, later.Charts[0].Candles[1].Volume);
        }
    }

    [Fact]
    public async Task RoundedClockKeepsTheLastEligibleBookUntilTheNextDisplayTick()
    {
        RegisterPair();
        ulong t = HistoryProjection.Nanos(Edge);
        ulong last = t + HistoryProjection.Minute - 49;
        using var recording = new SyntheticMboFile(t, true, t + HistoryProjection.Minute, Symbol);
        recording.Row('R', eventTime: t, receiveTime: t);
        recording.Row('A', 'B', 1, 99, 10, eventTime: last, receiveTime: last);
        File.WriteAllBytes(Second, recording.Compress());
        history.Library.RegisterFile(Second, Stop);
        var view = await View();
        var plan = new ReplayPlan(view.Input, Edge, Edge + M1, [M1, S15]);
        using var replay = new ReplayGroup(plan);
        var open = await replay.Advance(Edge, stop: Stop);
        Assert.Empty(open.Depth!.Bids);
        var stepped = await replay.Advance(Edge, ReplayMove.Event, stop: Stop);
        Assert.Equal(plan.End, stepped.Clock);
        Assert.Equal(last, stepped.Cursor!.Position.EventNanoseconds);
        Assert.False(stepped.InGap);
        Assert.Equal(new BookLevel(99_000_000_000, 10), Assert.Single(stepped.Depth!.Bids));
        Assert.Equal(ReplayGroup.Heatmap(view.Input, Edge, plan.End, Stop)[^1].Depth.Bids, stepped.Depth.Bids);
        using var seek = new ReplayGroup(plan);
        Assert.Equal(stepped.Depth.Bids, (await seek.Advance(plan.End, stop: Stop)).Depth!.Bids);
        var mark = await Journal.SaveExact(plan, stepped, "last", "", null, null, Stop);
        var input = await Journal.Reopen(mark, null, Stop);
        using var back = new ReplayGroup(plan with { Input = input, End = plan.End + M1 });
        var restored = await back.Advance(mark.ReplayClock!.Value, exact: stepped.Cursor, stop: Stop);
        Assert.Equal(stepped.Depth.Bids, restored.Depth!.Bids);
        Assert.False(restored.InGap);
        var after = await back.Advance(mark.ReplayClock!.Value.AddTicks(1), stop: Stop);
        Assert.True(after.InGap);
        Assert.Empty(after.Depth!.Bids);
    }

    [Fact]
    public async Task ReceiveClockBeyondReplayEndDoesNotHideSnapshotsTiesOrRecovery()
    {
        var library = new LocalMarketData(Path.Combine(root, "fixture"));
        library.RegisterFile(Path.Combine(AppContext.BaseDirectory, "Fixtures", "replay-price-history.mbo.dbn.zst"), Stop);
        var start = Edge.AddHours(12);
        var input = ResearchInput.From((await library.GetBarsAsync(new(Symbol, start, start + M1), M1, Stop)).Source);
        var plan = new ReplayPlan(input, start, start + M1, [S15, M1], 1, 1);
        using var replay = new ReplayGroup(plan);
        var first = await replay.Advance(start, stop: Stop);
        Assert.Equal(4, first.Cursor!.Position.Record);
        var tied = await replay.Advance(start, ReplayMove.Event, stop: Stop);
        Assert.Equal(5, tied.Cursor!.Position.Record);
        Assert.Contains(new BookLevel(99_000_000_000, 12), tied.Depth!.Bids);
        var journal = new ResearchJournal(library, new(Path.Combine(root, "fixture.db")));
        var mark = await journal.SaveExact(plan, tied, "first", "", null, null, Stop);
        using var reopened = new ReplayGroup(plan with { Input = await journal.Reopen(mark, null, Stop) });
        var same = await reopened.Advance(mark.ReplayClock!.Value, exact: tied.Cursor, stop: Stop);
        Assert.Equal(tied.Cursor, same.Cursor);
        var next = await reopened.Advance(same.Clock, ReplayMove.Event, stop: Stop);
        Assert.Equal(6, next.Cursor!.Position.Record);
        Assert.Equal(start.AddSeconds(1).AddTicks(1), next.Clock);
        using var byTime = new ReplayGroup(plan);
        Assert.Equal(first.Cursor, (await byTime.Advance(next.Clock.AddTicks(-1), stop: Stop)).Cursor);
        Assert.Equal(next.Cursor, (await byTime.Advance(next.Clock, stop: Stop)).Cursor);
        Assert.Equal(tied.Cursor.Position.EventNanoseconds, next.Cursor.Position.EventNanoseconds);
        Assert.DoesNotContain(new BookLevel(99_000_000_000, 12), next.Depth!.Bids);
        var two = await reopened.Advance(start.AddSeconds(2), stop: Stop);
        Assert.Equal(9, two.Cursor!.Position.Record);
        var prints = await reopened.Advance(two.Clock, ReplayMove.Trade, stop: Stop);
        Assert.Equal(22, prints.Cursor!.Position.Record);
        var observed = await journal.SaveExact(plan, prints, "trades", "", null, null, Stop);
        Assert.True(observed.Observation!.VisibleTradeCount > 0);
        Assert.Equal(8, observed.Observation.VisibleTradeVolume);
        Assert.All(prints.Charts, chart => Assert.Equal(observed.Observation.VisibleTradeVolume, chart.Candles[0].Volume));
        var gap = await reopened.Advance(start.AddSeconds(6), stop: Stop);
        Assert.Equal(DepthStatus.Gap, gap.Depth!.Status);
        var recovered = await reopened.Advance(start.AddSeconds(8), stop: Stop);
        Assert.Equal(30, recovered.Cursor!.Position.Record);
        Assert.Equal("Exchange time unavailable", ReplayWindow.ExchangeTime(recovered.Cursor.Position));
        Assert.Equal(DepthStatus.Available, recovered.Depth!.Status);
        var last = await reopened.Advance(recovered.Clock, ReplayMove.Event, stop: Stop);
        Assert.Equal(31, last.Cursor!.Position.Record);
        Assert.Equal(plan.End, last.Clock);
        Assert.Equal(recovered.Cursor, (await byTime.Advance(last.Clock.AddTicks(-1), stop: Stop)).Cursor);
        Assert.Equal(last.Cursor, (await byTime.Advance(last.Clock, stop: Stop)).Cursor);
        var heat = ReplayGroup.Heatmap(input, start, plan.End, Stop);
        Assert.Contains(new BookLevel(99_000_000_000, 12), heat[1].Peak.Bids);
        Assert.Equal(last.Depth!.Bids, heat[^1].Depth.Bids);
        Assert.EndsWith("Depth unavailable · Gap", ResearchWindow.DepthLine(heat[5]));
        Assert.Contains("Ask empty", ResearchWindow.DepthLine(heat[^1]));
    }

    [Fact]
    public async Task OpeningSnapshotCannotCloseThePreviousMinuteOrAppearBeforeItsExtract()
    {
        RegisterPair();
        var opening = Edge.AddSeconds(12);
        ulong t = HistoryProjection.Nanos(opening);
        using var recording = new SyntheticMboFile(t, true, t + 5_000_000_000, Symbol);
        recording.Row('R', flags: SyntheticMboFile.Last | SyntheticMboFile.Snapshot,
            eventTime: ulong.MaxValue, receiveTime: t);
        File.WriteAllBytes(Second, recording.Compress());
        history.Library.RegisterFile(Second, Stop);
        var view = await View();
        using var replay = new ReplayGroup(new(view.Input, Edge - M1, Edge + M1, [M1]));
        var early = await replay.Advance(Edge, stop: Stop);
        Assert.True(early.InGap);
        Assert.Equal(0, early.Cursor!.Segment);
        var initialized = await replay.Advance(opening, stop: Stop);
        Assert.Equal(DepthStatus.Available, initialized.Depth!.Status);
        Assert.True(initialized.Cursor!.Position.IsSnapshot);
        Assert.False(initialized.Charts[0].Candles[0].IsClosed);
        Assert.Equal(view.Rows[0].IsClosed, initialized.Charts[0].Candles[0].IsClosed);
    }

    [Fact]
    public async Task BookInitializationWithoutAnExchangeClockWaitsForTheExtractEvenAfterALateTrade()
    {
        var opening = Edge.AddHours(12);
        ulong t = HistoryProjection.Nanos(opening);
        foreach (bool snapshot in new[] { true, false })
        {
            using var recording = new SyntheticMboFile(t, true, t + HistoryProjection.Minute, Symbol);
            recording.Row('T', 'A', price: 100, size: 7, eventTime: t - 10_000_000_000, receiveTime: t);
            byte flags = SyntheticMboFile.Last;
            if (snapshot) flags |= SyntheticMboFile.Snapshot;
            ulong time = snapshot ? t - 5_000_000_000 : ulong.MaxValue;
            recording.Row('R', flags: flags, eventTime: time, receiveTime: t);
            recording.Row('A', 'B', 1, 99, 12, flags: flags, eventTime: time, receiveTime: t);
            File.WriteAllBytes(Second, recording.Compress());
            history.Library.RegisterFile(Second, Stop);
            var request = new HistoryRequest(Symbol, opening - M1, opening + M1, SourcePath: Second);
            var view = await history.Browse(request, M1, Stop).LastAsync(Stop);
            using var replay = new ReplayGroup(new(view.Input, view.Start, view.End, [M1]));
            var before = await replay.Advance(opening.AddTicks(-1), stop: Stop);
            Assert.Equal(1, before.Cursor!.Position.Record);
            Assert.Equal(7, before.Charts[0].Candles[0].Volume);
            Assert.True(before.InGap);
            Assert.Empty(before.Depth!.Bids);
            var clear = await replay.Advance(before.Clock, ReplayMove.Event, stop: Stop);
            Assert.Equal(opening, clear.Clock);
            Assert.Empty(clear.Depth!.Bids);
            var after = await replay.Advance(opening, stop: Stop);
            Assert.False(after.Charts[0].Candles[0].IsClosed);
            Assert.Equal(new BookLevel(99_000_000_000, 12), Assert.Single(after.Depth!.Bids));
            var heat = ReplayGroup.Heatmap(view.Input, view.Start, opening.AddSeconds(1), Stop);
            Assert.All(heat.SkipLast(1), column =>
            {
                Assert.True(column.HasGap);
                Assert.Empty(column.Peak.Bids);
                Assert.Empty(column.Depth.Bids);
            });
            Assert.Equal(after.Depth.Bids, heat[^1].Depth.Bids);
        }
    }

    [Fact]
    public async Task ExplicitHistoryCursorAlsoLimitsRawReplayAndHeatmap()
    {
        RegisterPair();
        var view = await View();
        var cursor = view.Input.Source!.Cursor with { Record = 1 };
        var limited = await history.Browse(Request with { AsOf = cursor }, M1, Stop).LastAsync(Stop);
        using var replay = new ReplayGroup(new(limited.Input, Edge - M1, Edge + M1, [M1]));
        var end = await replay.Advance(Edge + M1, stop: Stop);
        Assert.Equal(1, end.Cursor!.Position.Record);
        Assert.Null(end.Charts[0].Candles[1].Values);
        Assert.Equal(8, end.Depth!.Bids.Single().Quantity);
        var heat = ReplayGroup.Heatmap(limited.Input, Edge, Edge.AddSeconds(1), Stop);
        Assert.Equal(8, Assert.Single(heat).Depth.Bids.Single().Quantity);
        await Journal.Save(limited.Input, Edge, null, "limited", "", null, null, Stop);
        var mark = Assert.Single(Journal.Entries);
        Assert.Null(mark.Event);
        var restored = await Journal.Reopen(mark, null, Stop);
        Assert.Equal(1, restored.Source!.Cursor.Record);
        using var again = new ReplayGroup(new(restored, Edge - M1, Edge + M1, [M1]));
        Assert.Equal(end.Cursor, (await again.Advance(Edge, stop: Stop)).Cursor);
    }

    [Fact]
    public async Task SingleRecordingUsesVerifiedTickAndRejectsADraftThatConflictsAtSave()
    {
        const string crude = "CLZ3";
        ulong t = HistoryProjection.Nanos(Edge);
        using var recording = new SyntheticMboFile(t, true, t + HistoryProjection.Minute, crude);
        recording.Row('T', 'B', price: 71.01m, size: 2, eventTime: t, receiveTime: t);
        string path = Path.Combine(root, "crude.dbn.zst");
        File.WriteAllBytes(path, recording.Compress());
        history.Library.RegisterFile(path, Stop);
        var request = new HistoryRequest(crude, Edge, Edge + M1);
        var draft = (await history.Browse(request, M1, Stop).LastAsync(Stop)).Input.WithTickSize(0.1m);
        Assert.Null(draft.Instrument.TickSize);
        SyntheticDefinition.Write(Path.Combine(root, "crude.definition.dbn.zst"), crude, 7, 2023, 12,
            t - HistoryProjection.Day, 10_000_000);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            Journal.Save(draft, Edge, null, "wrong", "", null, 2023, Stop));
        Assert.Contains("Tick size", error.Message);
        Assert.Empty(Journal.Entries);
        var view = await history.Browse(request, M1, Stop).LastAsync(Stop);
        Assert.Equal(0.01m, view.Input.Instrument.TickSize);
        Assert.Equal(2023, view.Input.Instrument.ContractMonth!.Value.Year);
        Assert.Throws<ArgumentException>(() => view.Input.WithTickSize(0.1m));
        var mark = await Journal.Save(view.Input, Edge, null, "verified", "", null, null, Stop);
        Assert.Null(mark.SuppliedTickNanos);
        var verified = await Journal.Reopen(mark, null, Stop);
        Assert.Equal(10_000_000, verified.TickNanos);
        await history.Library.PinAsync("crude", view.Input.Request(Edge, Edge + M1), M1, Stop);
        File.Move(path, path + ".offline");
        var restarted = new HistoryWorkspace(new(Path.Combine(root, "cache")));
        var pinned = await restarted.Browse(restarted.Library.Pins().Single().Request(), M1, Stop).LastAsync(Stop);
        Assert.Equal(view.Input.Instrument, pinned.Input.Instrument);
    }

    [Fact]
    public async Task PinsAtOneCursorKeepDistinctVerifiedTicksAcrossRestartAndDrillDown()
    {
        const string symbol = "CLZ2023";
        ulong t = HistoryProjection.Nanos(Edge);
        using var file = new SyntheticMboFile(t, true, t + HistoryProjection.Minute, symbol);
        file.Row('T', 'B', price: 99.1m, size: 2, eventTime: t, receiveTime: t);
        string path = Path.Combine(root, "cl.dbn.zst");
        string definition = Path.Combine(root, "cl.definition.dbn.zst");
        File.WriteAllBytes(path, file.Compress());
        history.Library.RegisterFile(path, Stop);
        var request = new HistoryRequest(symbol, Edge, Edge + M1);
        async Task<HistoryView> LoadAndPin(string name, long tick)
        {
            SyntheticDefinition.Write(definition, symbol, 7, 2023, 12, t - HistoryProjection.Day, tick);
            var view = await history.Browse(request, M1, Stop).LastAsync(Stop);
            Assert.Equal(tick, view.Input.TickNanos);
            await history.Library.PinAsync(name, view.Input.Request(view.Start, view.End), M1, Stop);
            return view;
        }
        var first = await LoadAndPin("A", 10_000_000);
        var second = await LoadAndPin("B", 100_000_000);
        Assert.Equal(first.Input.Source!.Cursor, second.Input.Source!.Cursor);
        var restarted = new HistoryWorkspace(new(Path.Combine(root, "cache")));
        foreach (var width in new[] { M1, S15 })
            Assert.Equal(second.Input.Instrument, (await restarted.Inspect(second.Input, Edge, Edge + M1, width, Stop)).Input.Instrument);
        var pins = restarted.Library.Pins();
        Assert.Equal(["A", "B"], pins.Select(p => p.Name));
        foreach (var pin in pins)
        {
            var expected = pin.Name == "A" ? first.Input.Instrument : second.Input.Instrument;
            var pinned = await restarted.Browse(pin.Request(), M1, Stop).LastAsync(Stop);
            Assert.Equal(expected, pinned.Input.Instrument);
            foreach (var width in new[] { M1, S15 })
                Assert.Equal(expected, (await restarted.Inspect(pinned.Input, Edge, Edge + S15, width, Stop)).Input.Instrument);
        }
        File.Delete(definition);
        File.Delete(path);
        foreach (var pin in pins)
        {
            var pinned = await restarted.Browse(pin.Request(), M1, Stop).LastAsync(Stop);
            Assert.Equal(pin.Name == "A" ? 0.01m : 0.1m, pinned.Input.Instrument.TickSize);
            Assert.NotNull(pinned.Input.Source!.Warning);
        }
    }

    [Fact]
    public async Task PinsDistinguishTheEntireRecordingFromItsLastPublicationAtTheSameCursor()
    {
        ulong t = HistoryProjection.Nanos(Edge);
        using var recording = new SyntheticMboFile(t, false, t + HistoryProjection.Minute, Symbol);
        recording.Row('R', eventTime: t, receiveTime: t);
        recording.Row('A', 'B', 1, 99, 10, eventTime: t, receiveTime: t);
        recording.Row('N', instrument: 8, flags: SyntheticMboFile.Gap | SyntheticMboFile.Last,
            eventTime: t + 5_000_000_000, receiveTime: t + 5_000_000_000);
        File.WriteAllBytes(Second, recording.Compress());
        history.Library.RegisterFile(Second, Stop);
        var request = new HistoryRequest(Symbol, Edge, Edge + M1, SourcePath: Second);
        foreach (bool limited in new[] { false, true })
        {
            var view = await history.Browse(request with { AsOfRecord = limited ? 2 : null }, M1, Stop).LastAsync(Stop);
            Assert.Equal(limited, view.Input.Source!.IsCursorLimited);
            var pin = await history.Library.PinAsync(limited ? "limited" : "full", view.Input.Request(Edge, Edge + M1), M1, Stop);
            Assert.Equal(2, pin.Cursor.Record);
            Assert.Equal(!limited, pin.IncludeTrailingNotices);
        }
        var restarted = new HistoryWorkspace(new(Path.Combine(root, "cache")));
        var pins = restarted.Library.Pins();
        Assert.Equal(2, pins.Count);
        Assert.Equal(pins[0].Cursor, pins[1].Cursor);
        foreach (var pin in pins)
        {
            bool limited = pin.Name == "limited";
            var view = await restarted.Browse(pin.Request(), M1, Stop).LastAsync(Stop);
            var fine = await restarted.Inspect(view.Input, Edge, Edge + M1, S15, Stop);
            Assert.Equal(limited, fine.Input.Source!.IsCursorLimited);
            var heat = ReplayGroup.Heatmap(fine.Input, Edge, Edge + M1, Stop);
            Assert.Equal(limited ? 0 : 55, heat.Count(h => h.HasGap));
            var mark = await Journal.Save(fine.Input, Edge, Edge + M1, pin.Name, "", null, null, Stop);
            var input = await Journal.Reopen(mark, null, Stop);
            using var replay = new ReplayGroup(new(input, Edge, Edge + M1, [M1]));
            var beforeEnd = await replay.Advance(Edge.AddSeconds(59), stop: Stop);
            Assert.False(beforeEnd.InGap);
            Assert.Equal(limited ? DepthStatus.Available : DepthStatus.Gap, beforeEnd.Depth!.Status);
            Assert.True((await replay.Advance(Edge + M1, stop: Stop)).InGap);
        }
        var earlier = pins[0].Request() with { AsOf = pins[0].Cursor with { Record = 1 } };
        var partial = await restarted.Browse(earlier, M1, Stop).LastAsync(Stop);
        Assert.True(partial.Input.Source!.IsCursorLimited);
        Assert.All(ReplayGroup.Heatmap(partial.Input, Edge, Edge + M1, Stop), h => Assert.Empty(h.Depth.Bids));
    }

    [Fact]
    public async Task TerminalChannelNoticeInvalidatesOnlyEligibleDepthAndDoesNotAdvanceTheCursor()
    {
        ulong t = HistoryProjection.Nanos(Edge);
        using var recording = new SyntheticMboFile(t, false, t + HistoryProjection.Minute, Symbol);
        recording.Row('R', eventTime: t, receiveTime: t);
        recording.Row('A', 'B', 1, 100, 10, eventTime: t, receiveTime: t);
        recording.Row('T', 'A', price: 101, size: 2, eventTime: t, receiveTime: t);
        recording.Row('N', instrument: 8, flags: SyntheticMboFile.Gap | SyntheticMboFile.Last,
            eventTime: t + 5_000_000_000, receiveTime: t + 5_000_000_000);
        File.WriteAllBytes(Second, recording.Compress());
        history.Library.RegisterFile(Second, Stop);
        var range = new HistoryRequest(Symbol, Edge, Edge + M1, SourcePath: Second);
        var input = (await history.Browse(range, M1, Stop).LastAsync(Stop)).Input;
        using var replay = new ReplayGroup(new(input, Edge, Edge + M1, [M1]));
        var before = await replay.Advance(Edge.AddSeconds(4), stop: Stop);
        Assert.Equal(10, before.Depth!.Bids.Single().Quantity);
        var after = await replay.Advance(Edge.AddSeconds(50), stop: Stop);
        Assert.Equal(3, after.Cursor!.Position.Record);
        Assert.Equal(before.Cursor, after.Cursor);
        Assert.Equal(DepthStatus.Gap, after.Depth!.Status);
        Assert.Empty(after.Depth.Bids);
        Assert.False(after.Charts.Single().Candles[0].IsClosed);
        using var restore = new ReplayGroup(new(input, Edge, Edge + M1, [M1]));
        Assert.Equal(DepthStatus.Gap, (await restore.Advance(after.Clock, exact: after.Cursor, notice: after.Notice, stop: Stop)).Depth!.Status);
        var end = Edge.AddSeconds(5);
        using var shorter = new ReplayGroup(new(input, Edge, end, [M1]));
        var last = await shorter.Advance(end, stop: Stop);
        Assert.Null(last.Notice);
        Assert.Equal(before.Depth.Bids, last.Depth!.Bids);
        Assert.Equal(ReplayGroup.Heatmap(input, Edge, end, Stop)[^1].Depth.Bids, last.Depth.Bids);
        var heat = ReplayGroup.Heatmap(input, Edge, Edge + M1, Stop);
        Assert.All(heat.Take(5), c => Assert.False(c.HasGap));
        Assert.All(heat.Skip(5), c => Assert.True(c.HasGap));
        var explicitInput = (await history.Browse(range with { AsOfRecord = 3 }, M1, Stop).LastAsync(Stop)).Input;
        using var limited = new ReplayGroup(new(explicitInput, Edge, Edge + M1, [M1]));
        Assert.Equal(before.Depth.Bids, (await limited.Advance(after.Clock, stop: Stop)).Depth!.Bids);
        Assert.All(ReplayGroup.Heatmap(explicitInput, Edge, Edge + M1, Stop), c => Assert.False(c.HasGap));
    }

    [Fact]
    public async Task ReopeningAtMidnightDoesNotConsumeANoticeBeyondTheSavedInterval()
    {
        RegisterPair();
        ulong t = HistoryProjection.Nanos(Edge);
        using var recording = new SyntheticMboFile(t, false, t + HistoryProjection.Minute, Symbol);
        recording.Row('N', instrument: 8, flags: SyntheticMboFile.Gap | SyntheticMboFile.Last, eventTime: t, receiveTime: t);
        recording.Row('R', eventTime: t + 5_000_000_000, receiveTime: t + 5_000_000_000);
        File.WriteAllBytes(Second, recording.Compress());
        history.Library.RegisterFile(Second, Stop);
        var view = await View();
        var plan = new ReplayPlan(view.Input, Edge - M1, Edge, [M1]);
        using var original = new ReplayGroup(plan);
        var frame = await original.Advance(Edge, stop: Stop);
        Assert.Null(frame.Notice);
        Assert.Equal(8, frame.Depth!.Bids.Single().Quantity);
        await Journal.SaveExact(plan, frame, "midnight", "", null, null, Stop);
        var mark = Journal.Entries.Single();
        var verified = await Journal.Reopen(mark, null, Stop);
        using var back = new ReplayGroup(new(verified, Edge - M1, Edge + M1, [M1], 1));
        var paused = await back.Advance(mark.ReplayClock!.Value, exact: new(mark.Event!.SegmentOrdinal, mark.Event.Position),
            notice: mark.Notice, stop: Stop);
        Assert.Equal(frame.Cursor, paused.Cursor);
        Assert.Equal(frame.Clock, paused.Clock);
        Assert.Null(paused.Notice);
        Assert.Equal(frame.Depth.Bids, paused.Depth!.Bids);
        var gap = await back.Advance(Edge.AddSeconds(1), stop: Stop);
        Assert.Equal(1, gap.Notice!.Position.Record);
        Assert.Equal(DepthStatus.Gap, gap.Depth!.Status);
    }

    [Fact]
    public async Task TiedChannelNoticeIsAnIndependentExactBookmarkBoundary()
    {
        RegisterPair();
        ulong t = HistoryProjection.Nanos(Edge);
        using var recording = new SyntheticMboFile(t, false, t + HistoryProjection.Minute, Symbol);
        recording.Row('N', eventTime: t, receiveTime: t);
        recording.Row('N', instrument: 8, flags: SyntheticMboFile.Gap | SyntheticMboFile.Last, eventTime: t, receiveTime: t);
        File.WriteAllBytes(Second, recording.Compress());
        history.Library.RegisterFile(Second, Stop);
        var view = await View();
        var plan = new ReplayPlan(view.Input, Edge - M1, Edge + M1, [M1, S15]);
        using var replay = new ReplayGroup(plan);
        var warm = await replay.Advance(Edge.AddSeconds(-1), stop: Stop);
        var before = await replay.Advance(warm.Clock, ReplayMove.Event, stop: Stop);
        var after = await replay.Advance(Edge, stop: Stop);
        Assert.Equal(before.Clock, after.Clock);
        Assert.Equal(before.Cursor, after.Cursor);
        Assert.Null(before.Notice);
        Assert.Equal(2, after.Notice!.Position.Record);
        Assert.Equal(8, before.Depth!.Bids.Single().Quantity);
        Assert.Equal(DepthStatus.Gap, after.Depth!.Status);
        foreach (var frame in new[] { before, after })
        {
            await Journal.SaveExact(plan, frame, frame.Depth!.Status.ToString(), "", null, null, Stop);
            var mark = Journal.Entries[0];
            var input = await Journal.Reopen(mark, null, Stop);
            using var back = new ReplayGroup(plan with { Input = input, ReadAhead = 1 });
            var restored = await back.Advance(mark.ReplayClock!.Value, exact: new(mark.Event!.SegmentOrdinal, mark.Event.Position),
                notice: mark.Notice, stop: Stop);
            Assert.Equal(frame.Cursor, restored.Cursor);
            Assert.Equal(frame.Notice, restored.Notice);
            Assert.Equal(frame.Depth.Status, restored.Depth!.Status);
            Assert.Equal(frame.Depth.Bids, restored.Depth.Bids);
        }
    }

    [Fact]
    public async Task InitialSameChannelNoticeInvalidatesCarriedOrdersBeforeTheFirstSelectedEvent()
    {
        RegisterPair();
        ulong t = HistoryProjection.Nanos(Edge);
        using var recording = new SyntheticMboFile(t, false, t + HistoryProjection.Minute, Symbol);
        void Notice(byte channel, ulong at) => recording.Row('N', instrument: 8, channel: channel,
            flags: SyntheticMboFile.Gap | SyntheticMboFile.Last, eventTime: at, receiveTime: at);
        Notice(1, t);
        Notice(0, t + 1_000_000_000);
        Notice(0, t + 2_000_000_000);
        recording.Row('N', eventTime: t + 5_000_000_000, receiveTime: t + 5_000_000_000);
        recording.Row('R', eventTime: t + 7_000_000_000, receiveTime: t + 7_000_000_000);
        File.WriteAllBytes(Second, recording.Compress());
        history.Library.RegisterFile(Second, Stop);
        var view = await View();
        using var replay = new ReplayGroup(new(view.Input, Edge - M1, Edge + M1, [M1]));
        var open = await replay.Advance(Edge, stop: Stop);
        Assert.Equal(8, open.Depth!.Bids.Single().Quantity);
        Assert.Null(open.Notice);
        var gap = await replay.Advance(Edge.AddSeconds(1), stop: Stop);
        Assert.Equal(open.Cursor, gap.Cursor);
        Assert.Equal(2, gap.Notice!.Position.Record);
        Assert.Equal(DepthStatus.Gap, gap.Depth!.Status);
        var after = await replay.Advance(Edge.AddSeconds(6), stop: Stop);
        Assert.Equal(DepthStatus.Gap, after.Depth!.Status);
        var recovered = await replay.Advance(Edge.AddSeconds(7), stop: Stop);
        Assert.Equal(DepthStatus.Available, recovered.Depth!.Status);
        Assert.Empty(recovered.Depth.Bids);
        var heat = ReplayGroup.Heatmap(view.Input, Edge, Edge.AddSeconds(8), Stop);
        Assert.False(heat[0].HasGap);
        Assert.All(heat.Skip(1).Take(6), c => { Assert.True(c.HasGap); Assert.Empty(c.Depth.Bids); });
        Assert.False(heat[7].HasGap);
    }

    [Fact]
    public async Task InitialNoticesInvalidateAtFirstAndPublishAtMaximumAcrossHistoryBookAndReplay()
    {
        RegisterPair();
        ulong t = HistoryProjection.Nanos(Edge);
        using var recording = new SyntheticMboFile(t, false, t + 2 * HistoryProjection.Minute, Symbol);
        void Notice(int seconds, byte channel = 0) => recording.Row('N', instrument: 8, channel: channel,
            flags: SyntheticMboFile.Gap | SyntheticMboFile.Last, eventTime: t + (ulong)seconds * 1_000_000_000,
            receiveTime: t + 90_000_000_000);
        Notice(1);
        Notice(61);
        Notice(12);
        Notice(89, 1);
        recording.Row('R', eventTime: t + 2_000_000_000, receiveTime: t + 90_000_000_001);
        recording.Row('T', 'B', price: 99, size: 2, eventTime: t + 3_000_000_000, receiveTime: t + 90_000_000_002);
        File.WriteAllBytes(Second, recording.Compress());
        history.Library.RegisterFile(Second, Stop);
        var view = await history.Browse(Request with { EndUtc = Edge + M1 + M1 }, M1, Stop).LastAsync(Stop);
        Assert.True(view.Rows[1].IsClosed);
        Assert.Equal(6, view.Rows[1].CorrectionRecord);
        var fine = await history.Inspect(view.Input, Edge, Edge + M1, S15, Stop);
        Assert.Equal(6, fine.Rows[0].CorrectionRecord);
        using var replay = new ReplayGroup(new(view.Input, Edge, Edge + M1 + M1, [M1, S15], 1));
        var open = await replay.Advance(Edge, stop: Stop);
        Assert.Equal(8, open.Depth!.Bids.Single().Quantity);
        var gap = await replay.Advance(Edge.AddSeconds(5), stop: Stop);
        Assert.Equal(open.Cursor, gap.Cursor);
        Assert.Equal(1, gap.Notice!.Position.Record);
        Assert.Equal(DepthStatus.Gap, gap.Depth!.Status);
        Assert.Null(gap.Charts[0].Candles[0].Values);
        Assert.False(gap.Charts[0].Candles[0].IsClosed);
        var recovered = await replay.Advance(Edge.AddSeconds(61), stop: Stop);
        Assert.Equal(6, recovered.Cursor!.Position.Record);
        Assert.Equal(DepthStatus.Available, recovered.Depth!.Status);
        Assert.Equal(view.Rows[1], recovered.Charts[0].Candles[0]);
        Assert.Equal(fine.Rows[0], recovered.Charts[1].Candles[0]);
        var heat = ReplayGroup.Heatmap(view.Input, Edge, Edge.AddSeconds(62), Stop);
        Assert.False(heat[0].HasGap);
        Assert.All(heat.Skip(1).Take(60), c => Assert.True(c.HasGap));
        // A further loss is eligible at second 61, tied with the recovery clear.
        Assert.True(heat[^1].HasGap);
        Assert.Equal(DepthStatus.Available, heat[^1].Depth.Status);
    }

    [Fact]
    public async Task UndeclaredTailCannotExtendAnObservedBookToMidnight()
    {
        RegisterPair();
        ulong t = HistoryProjection.Nanos(Edge);
        using var recording = new SyntheticMboFile(t, true, null, Symbol);
        recording.Row('R', eventTime: t, receiveTime: t);
        recording.Row('A', 'B', 1, 100, 8, eventTime: t + 2_000_000_000, receiveTime: t + 2_000_000_000);
        File.WriteAllBytes(Second, recording.Compress());
        history.Library.RegisterFile(Second, Stop);
        var view = await View();
        using var replay = new ReplayGroup(new(view.Input, Edge, Edge + M1, [M1]));
        var last = await replay.Advance(Edge.AddSeconds(2), stop: Stop);
        Assert.Equal(8, last.Depth!.Bids.Single().Quantity);
        var gap = await replay.Advance(Edge.AddSeconds(59), stop: Stop);
        Assert.True(gap.InGap);
        Assert.Empty(gap.Depth!.Bids);
        var heat = ReplayGroup.Heatmap(view.Input, Edge, Edge + M1, Stop);
        Assert.Equal(8, heat[2].Peak.Bids.Single().Quantity);
        Assert.True(heat[2].HasGap);
        Assert.True(heat[^1].HasGap);
        Assert.Empty(heat[^1].Peak.Bids);
    }

    [Fact]
    public async Task DrillDownCarriesCurrentCacheAndOfflineWarningForTheSameSelection()
    {
        RegisterPair();
        var view = await View();
        await history.Inspect(view.Input, Edge - S15, Edge + S15, S15, Stop);
        File.Move(Second, Second + ".offline");
        var offline = await history.Inspect(view.Input, Edge - S15, Edge + S15, S15, Stop);
        Assert.True(offline.Input.Source!.CacheHit);
        Assert.Contains("unavailable", offline.Input.Source.Warning);
        Assert.Equal(view.Input.Source!.Cursor, offline.Input.Source.Cursor);
        Assert.False(offline.Input.Source.IsCursorLimited);
    }

    [Fact]
    public async Task ExactCaptureKeepsQuietClockAndCursorAcrossMissingDayWithoutLeadIn()
    {
        RegisterPair();
        var day = Edge.AddDays(1);
        ulong t = HistoryProjection.Nanos(day);
        using var recording = new SyntheticMboFile(t, true, t + HistoryProjection.Day, Symbol);
        recording.Row('R', eventTime: t + 30_000_000_000, receiveTime: t + 30_000_000_000);
        var path = Path.Combine(root, "third.dbn.zst");
        File.WriteAllBytes(path, recording.Compress());
        history.Library.RegisterFile(path, Stop);
        var range = Request with { EndUtc = day + M1, SourcePaths = [First, path] };
        var view = await history.Browse(range, M1, Stop).LastAsync(Stop);
        var plan = new ReplayPlan(view.Input, range.StartUtc, range.EndUtc, [M1]);
        using var replay = new ReplayGroup(plan);
        foreach (var time in new[] { Edge + S15, day.AddSeconds(10) })
        {
            var gap = await replay.Advance(time, stop: Stop);
            Assert.True(gap.InGap);
            Assert.Equal(0, gap.Cursor!.Segment);
            var mark = await Journal.SaveExact(plan, gap, time.ToString("O"), "", null, null, Stop);
            var verified = await Journal.Reopen(mark, null, Stop);
            using var back = new ReplayGroup(new(verified, mark.Start, range.EndUtc, [M1]));
            var paused = await back.Advance(mark.ReplayClock!.Value, exact: gap.Cursor, stop: Stop);
            Assert.Equal(time, paused.Clock);
            Assert.Equal(gap.Cursor, paused.Cursor);
            Assert.Equal(DepthStatus.Gap, paused.Depth!.Status);
            var after = await back.Advance(time, ReplayMove.Event, stop: Stop);
            Assert.Equal(1, after.Cursor!.Segment);
            Assert.Equal(DepthStatus.Available, after.Depth!.Status);
        }
    }

    [Fact]
    public async Task PartialDepthUnloadRebuildsTheRetainedPeakAndClose()
    {
        RegisterPair();
        var view = await View();
        var start = Edge.AddMilliseconds(-500);
        var end = Edge.AddMilliseconds(500);
        var slice = await history.Prepare(view, DetailKind.Depth, start, end, 1, Stop);
        Assert.Equal(3, Assert.Single(slice.Depth!).Depth.Bids.Single().Quantity);
        var sides = slice.Remove(DetailKind.Depth, Edge.AddMilliseconds(-300), Edge.AddMilliseconds(300), Stop).ToArray();
        Assert.Equal(2, sides.Length);
        var left = Assert.Single(sides[0].Depth!);
        var right = Assert.Single(sides[1].Depth!);
        Assert.Equal(8, left.Depth.Bids.Single().Quantity);
        Assert.Equal(3, right.Peak.Bids.Single().Quantity);
        Assert.Equal(3, right.Depth.Bids.Single().Quantity);
    }

    [Fact]
    public async Task HeatmapMarksUncoveredTimeEvenWhenClearRecoversWithinTheColumn()
    {
        ulong t = HistoryProjection.Nanos(Edge);
        using var first = new SyntheticMboFile(t - HistoryProjection.Day, true, t - 250_000_000, Symbol);
        first.Row('R', eventTime: t - 400_000_000, receiveTime: t - 400_000_000);
        using var second = new SyntheticMboFile(t, true, t + HistoryProjection.Day, Symbol);
        second.Row('R', eventTime: t, receiveTime: t);
        File.WriteAllBytes(First, first.Compress());
        File.WriteAllBytes(Second, second.Compress());
        history.Library.RegisterFolder(root, Stop);
        var view = await View();
        var column = Assert.Single(ReplayGroup.Heatmap(view.Input, Edge.AddMilliseconds(-400), Edge.AddMilliseconds(600), Stop));
        Assert.Equal(DepthStatus.Available, column.Depth.Status);
        Assert.True(column.HasGap);
    }

    [Fact]
    public async Task HistoricalCsvRollupIncludesBothEdgesButReplayHonorsCloseTime()
    {
        var width = TimeSpan.FromMinutes(5);
        BarDataset data = new(new(Symbol, "GLBX", InstrumentKind.GenericSymbol), new("DB", "GLBX", "csv", "x", "7"),
            Enumerable.Range(0, 5).Select(i => new Bar(Edge.AddMinutes(i), M1, 10, 14, 8, 11, 1)).ToArray());
        var input = new ResearchInput(data.Instrument, Minutes: data);
        var view = await history.Inspect(input, Edge.AddMinutes(2), Edge.AddMinutes(4), width, Stop);
        var bar = Assert.Single(view.Rows);
        Assert.Equal(TradeCoverageStatus.Complete, bar.Coverage);
        Assert.Equal(5, bar.Volume);
        var detail = await history.Inspect(input, view.Start, view.End, M1, Stop);
        Assert.Equal(bar.Volume, detail.Rows.Sum(b => b.Volume));
        using var replay = new ReplayGroup(new(input, view.Start, view.End, [width]));
        var frame = await replay.Advance(Edge.AddMinutes(2), stop: Stop);
        Assert.Equal(2, frame.Charts[0].Candles[0].Volume);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CandleOnlyPublishesAtClose(bool cancelFirst)
    {
        BarDataset data = new(new(Symbol, "GLBX", InstrumentKind.GenericSymbol), new("DB", "GLBX", "csv", "x", "7"),
            [new(Edge, M1, 10, 14, 8, 11, 20)]);
        var input = new ResearchInput(data.Instrument, Minutes: data);
        using var group = new ReplayGroup(new(input, Edge, Edge + M1, [M1]));
        if (cancelFirst)
        {
            var canceled = new CancellationToken(canceled: true);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => history.Inspect(input, Edge, Edge.AddMonths(1), M1, canceled));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => group.Advance(Edge + M1, stop: canceled));
        }
        var early = await group.Advance(Edge + S15, stop: Stop);
        Assert.Null(early.Charts[0].Candles[0].Values);
        Assert.Null(early.Depth);
        Assert.Null(early.Latest);
        var close = cancelFirst
            ? await group.Advance(Edge + M1, stop: Stop)
            : await group.Advance(early.Clock, ReplayMove.Candle, stop: Stop);
        Assert.Equal(data.Bars[0], close.Charts[0].Candles[0].Values);
    }

    [Fact]
    public async Task GapAcrossMissingDayCannotCarryRestingOrdersAndClearRestoresDepth()
    {
        RegisterPair();
        ulong third = HistoryProjection.Nanos(Edge.AddDays(1));
        using var recording = new SyntheticMboFile(third, true, third + HistoryProjection.Day, Symbol);
        recording.Row('N', eventTime: third, receiveTime: third);
        recording.Row('R', eventTime: third + 20, receiveTime: third + 20);
        recording.Row('A', 'A', 1, 101, 12, eventTime: third + 30, receiveTime: third + 30);
        recording.Row('C', 'A', 1, 101, 12, eventTime: third + 40, receiveTime: third + 40);
        var path = Path.Combine(root, "third.dbn.zst");
        File.WriteAllBytes(path, recording.Compress());
        history.Library.RegisterFile(path, Stop);
        var range = Request with { EndUtc = Edge.AddDays(1) + M1, SourcePaths = [First, path] };
        var view = await history.Browse(range, M1, Stop).LastAsync(Stop);
        Assert.Equal(TradeCoverageStatus.Missing, view.Rows[1].Coverage);
        using var replay = new ReplayGroup(new(view.Input, range.StartUtc, range.EndUtc, [M1], 1));
        var gap = await replay.Advance(Edge.AddHours(12), stop: Stop);
        Assert.True(gap.InGap);
        Assert.Empty(gap.Depth!.Bids);
        var missing = await replay.Advance(gap.Clock, ReplayMove.Event, stop: Stop);
        Assert.Equal(DepthStatus.Gap, missing.Depth!.Status);
        var recovered = await replay.Advance(missing.Clock, ReplayMove.Event, stop: Stop);
        Assert.Equal(DepthStatus.Available, recovered.Depth!.Status);
        var column = Assert.Single(ReplayGroup.Heatmap(view.Input, Edge.AddDays(1), Edge.AddDays(1).AddSeconds(1), Stop));
        Assert.Empty(column.Depth.Asks);
        Assert.True(column.HasGap);
        Assert.Equal(12, Assert.Single(column.Peak.Asks).Quantity);
    }

    [AvaloniaFact]
    public async Task ZeroLeadExactRestoreKeepsTheInspectedMinuteBeforeTheRoundedClock()
    {
        ulong t = HistoryProjection.Nanos(Edge);
        ulong boundary = t + HistoryProjection.Minute;
        using var recording = new SyntheticMboFile(t, true, t + 2 * HistoryProjection.Minute, Symbol);
        recording.Row('R', eventTime: t, receiveTime: t);
        recording.Row('T', 'A', price: 99, size: 2, eventTime: t + 1, receiveTime: t + 1);
        recording.Row('T', 'B', price: 100, size: 6, eventTime: boundary - 1, receiveTime: boundary);
        recording.Row('T', 'A', price: 101, size: 9, eventTime: boundary, receiveTime: boundary);
        File.WriteAllBytes(Second, recording.Compress());
        var library = new LocalMarketData(Path.Combine(root, "history"));
        library.RegisterFile(Second, Stop);
        var journal = new ResearchJournal(library, new(Path.Combine(root, "research.sqlite")));
        var input = ResearchInput.From((await library.GetBarsAsync(new(Symbol, Edge, Edge + M1), M1, Stop)).Source);
        var plan = new ReplayPlan(input, Edge.AddSeconds(3), Edge + M1 + M1, [S15, M1]);
        using var live = new ReplayGroup(plan);
        var initial = await live.Advance(plan.Start, stop: Stop);
        var before = await live.Advance(initial.Clock, ReplayMove.Event, stop: Stop);
        Assert.Equal(Edge + M1, before.Clock);
        var saved = await journal.SaveExact(plan, before, "edge", "visible", null, null, Stop);
        Assert.Equal(plan.Start, saved.Start);
        Assert.Equal(plan.End, saved.End);
        Assert.Equal(Edge, saved.Dataset!.StartUtc);
        Assert.Equal(before.Clock, saved.ReplayClock);
        Assert.Equal(2, saved.Observation!.VisibleTradeCount);
        Assert.Equal(8, saved.Observation.VisibleTradeVolume);
        var window = new ResearchWindow(root);
        try
        {
            window.Show();
            await FinishWork(window);
            Assert.Contains("volume 8", window.FindControl<TextBlock>("Annotation")!.Text);
            window.FindControl<TextBox>("Lead")!.Text = "0";
            await FinishWork(window, "OpenMark");
            var group = Assert.Single(window.OwnedWindows.OfType<ReplayWindow>());
            await FinishSeek(group);
            Assert.Contains("record 3 ", group.FindControl<TextBlock>("Clock")!.Text);
            foreach (var (id, series) in new[] { "Fast", "Slow" }.Zip(before.Charts))
                Assert.Equal(series.Candles.Select(c => c.Values).OfType<Bar>(), group.FindControl<BarChart>(id)!.Dataset!.Bars);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task OfflineJournalAndReplayTitleDistinguishSubsecondEndpoints()
    {
        RegisterPair();
        var input = (await View()).Input;
        var journal = new ResearchJournal(history.Library, new(Path.Combine(root, "research.sqlite")));
        var from = Edge.AddTicks(1_201_000);
        var to = Edge.AddTicks(5_502_001);
        var mark = await journal.Save(input, from, to, "short", "fractional", 99.01m, null, Stop);
        File.Delete(First);
        File.Delete(Second);
        var original = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("sl-SI");
        var window = new ResearchWindow(root);
        var replay = new ReplayWindow(new(input, from - M1, to, [S15, M1]), from, mark, journal, null, () => { });
        try
        {
            window.Show();
            await FinishWork(window);
            const string interval = "2023-11-14 00:00:00.1201Z – 2023-11-14 00:00:00.5502001Z";
            Assert.Contains(interval, window.FindControl<TextBlock>("Annotation")!.Text);
            Assert.Contains(interval, replay.FindControl<TextBlock>("BookmarkText")!.Text);
            Assert.Contains("Price 99.01", window.FindControl<TextBlock>("Annotation")!.Text);
            Assert.Contains("price 99.01", replay.FindControl<TextBlock>("BookmarkText")!.Text);
        }
        finally { CultureInfo.CurrentCulture = original; replay.Close(); window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PausingDuringAdvanceRetainsThePresentedTieAndResumesAtTheNextRecord(bool drag)
    {
        RegisterPair();
        var input = (await View()).Input;
        var plan = new ReplayPlan(input, Edge - M1, Edge + M1, [S15, M1], 1);
        using var live = new ReplayGroup(plan);
        var earlier = await live.Advance(Edge.AddSeconds(-1), stop: Stop);
        var tie = await live.Advance(earlier.Clock, ReplayMove.Event, stop: Stop);
        Assert.Equal(1, tie.Cursor!.Position.Record);
        var mark = await Journal.SaveExact(plan, tie, "tie", "", null, null, Stop);
        var window = new ReplayWindow(plan, tie.Clock, mark, Journal, null, () => { });
        T Find<T>(string id) where T : Control => window.FindControl<T>(id)!;
        void Click(string id) => Find<Button>(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try
        {
            window.Show();
            await FinishSeek(window);
            var shown = Find<TextBlock>("Clock").Text;
            Assert.Contains("record 1 ", shown);
            window.UpdateLayout();
            var slider = Find<Slider>("Playhead");
            var point = slider.TranslatePoint(new(slider.Bounds.Width * .7, slider.Bounds.Height / 2), window)!.Value;
            Task? playback = null;
            void Play() => playback = TrackedClick.Start(Find<Button>("Play"));
            if (drag)
            {
                // Start on the same input dispatch. Headless MouseDown drains pending UI work first.
                window.AddHandler(InputElement.PointerPressedEvent, (_, _) => Play(), RoutingStrategies.Tunnel);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }
            else
            {
                Play();
                Click("Pause");
            }
            Assert.True(Find<Button>("Step").IsEnabled);
            Assert.NotNull(playback);
            await playback;
            Assert.Equal(shown, Find<TextBlock>("Clock").Text);
            Click("Step");
            await FinishSeek(window);
            Assert.Contains("record 3 ", Find<TextBlock>("Clock").Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ChangingSpeedThenCancelingPlaybackResumesAtLastPresentedEvent()
    {
        RegisterPair();
        ulong t = HistoryProjection.Nanos(Edge);
        using var recording = new SyntheticMboFile(t, true, t + HistoryProjection.Day, Symbol);
        for (ulong i = 0; i < 600; i++)
            recording.Row('N', eventTime: t + i * 100_000_000, receiveTime: t + i * 100_000_000);
        File.WriteAllBytes(Second, recording.Compress());
        history.Library.RegisterFile(Second, Stop);
        var view = await View();
        var window = new ReplayWindow(new(view.Input, Edge, Edge + M1, [S15, M1]), Edge, null, Journal, null, () => { });
        T Find<T>(string id) where T : Control => window.FindControl<T>(id)!;
        void Click(string id) => Find<Button>(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        long Record() => long.Parse(Find<TextBlock>("Clock").Text!.Split("record ")[1].Split(' ')[0]);
        try
        {
            window.Show();
            await FinishSeek(window);
            Assert.Equal(1, Record());
            Find<ComboBox>("Speed").SelectedIndex = 1;
            var playback = TrackedClick.Start(Find<Button>("Play"));
            await WaitUntil(Find<TextBlock>("Clock"), () => Record() >= 3);
            Click("CancelSeek");
            long shown = Record();
            Assert.InRange(shown, 3, 599);
            Click("Step");
            await FinishSeek(window);
            await playback;
            Assert.Equal(shown + 1, Record());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task GroupedFootprintIntersectsAFittedViewportAboveTheGroupLowerBound()
    {
        ulong t = HistoryProjection.Nanos(Edge);
        using var recording = new SyntheticMboFile(t, true, t + HistoryProjection.Minute, Symbol);
        recording.Row('T', 'A', price: 100.50m, size: 7, eventTime: t, receiveTime: t);
        recording.Row('T', 'B', price: 100.75m, size: 9, eventTime: t, receiveTime: t);
        File.WriteAllBytes(Second, recording.Compress());
        history.Library.RegisterFile(Second, Stop);
        var view = await history.Browse(new(Symbol, Edge, Edge + M1), M1, Stop).LastAsync(Stop);
        var detail = await history.Prepare(view, DetailKind.Footprint, Edge, Edge + M1, 1_000_000_000, Stop);
        var levels = detail.Levels![Edge];
        var source = view.Input.Source!;
        var series = new FootprintSeries(source.Revision, source.Symbol, source.InstrumentId, Edge, M1, null, [levels]);
        var data = new BarDataset(view.Input.Instrument, view.Input.Identity, [view.Rows.Single().Values!]);
        var fit = ChartViewport.Fit(data);
        Assert.Equal(100.50m, fit.Low);
        var layout = ChartLayout.Create(data, fit, new(640, 380), 1)!;
        var render = FootprintLayout.Create(layout, data, M1, series, view.Rows, false, false);
        var row = Assert.Single(render.Rows);
        Assert.Equal((100_000_000_000L, 7L, 9L), (row.Level.PriceNanos, row.Level.SellVolume, row.Level.BuyVolume));
        Assert.InRange(row.Y, layout.Plot.Top, layout.Plot.Bottom);
        Assert.Equal(fit, layout.Coordinates.Viewport);
        var outside = ChartLayout.Create(data, fit.WithPrices(new(101, 102), fit), new(640, 380), 1)!;
        Assert.Empty(FootprintLayout.Create(outside, data, M1, series, view.Rows, true, true).Rows);
    }

    [AvaloniaFact]
    public async Task BackRestoresZoomedActivityBarsAndUnderlyingTimeView()
    {
        RegisterPair();
        var view = await View();
        var drill = await history.Inspect(view.Input, Edge, Edge + M1, S15, Stop);
        var values = await history.Activity(view.Input, view.Start, view.End, new(17, 0),
            ActivityKind.Tick, 1, 250_000_000, 1, Stop);
        var pane = new ResearchPane(1);
        var window = new Window { Width = 800, Height = 450, Content = pane.Container };
        try
        {
            window.Show();
            pane.Open(view);
            pane.Chart.TryRestorePriceRange(new(95, 105));
            pane.ShowActivity(values, "1 Tick · 17:00 UTC");
            window.UpdateLayout();
            window.MouseWheel(new(500, 200), new(0, 1));
            var saved = pane.Activity.View;
            Assert.True(saved.First > 0 && saved.Count < values.Bars.Count);
            pane.Open(drill);
            Assert.True(pane.Chart.IsVisible);
            Assert.Empty(pane.Activity.View.Bars);
            pane.Back();
            Assert.True(pane.Activity.IsVisible);
            Assert.False(pane.Chart.IsVisible);
            Assert.Equal(saved, pane.Activity.View);
            Assert.Same(values, pane.Activity.View.Series);
            Assert.Contains("1 Tick", pane.Container.Children.OfType<TextBlock>().Single().Text);
            pane.TimeBars();
            Assert.True(pane.Chart.IsVisible);
            Assert.Same(view, pane.View);
            Assert.Equal(new ChartPriceRange(95, 105), pane.Chart.ManualPriceRange);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task PartialFootprintDoesNotMoveOrShrinkTheNeighboringCandle()
    {
        RegisterPair();
        var view = await View();
        var detail = await history.Prepare(view, DetailKind.Footprint, Edge, Edge + M1, 1, Stop);
        var source = view.Input.Source!;
        var series = new FootprintSeries(source.Revision, source.Symbol, source.InstrumentId,
            view.Start, M1, null, [PriceLevels.Empty, detail.Levels![Edge]]);
        var data = new BarDataset(view.Input.Instrument, view.Input.Identity, [.. view.Rows.Select(r => r.Values!)]);
        var layout = ChartLayout.Create(data, ChartViewport.Fit(data), new(800, 450), 1)!;
        var before = layout.Candles.ToArray();
        var render = FootprintLayout.Create(layout, data, M1, series, view.Rows, false, false);
        Assert.Equal(Edge, Assert.Single(render.Rows).Start);
        Assert.Equal(before[0], layout.Candles[0]);
        Assert.NotEqual(before[1], layout.Candles[1]);
    }

    [AvaloniaFact]
    public async Task ProgressiveReplacementPreservesFirstRangeClickAndManualPriceNavigation()
    {
        RegisterPair();
        var views = await history.Browse(Request, M1, Stop).ToArrayAsync(Stop);
        var window = new ResearchWindow(root);
        T Find<T>(string id) where T : Control => window.FindControl<T>(id)!;
        try
        {
            window.Show();
            await FinishWork(window);
            window.PublishHistory(views[0], false, Request.EndUtc);
            window.UpdateLayout();
            var chart = Assert.Single(Assert.IsType<Grid>(Find<Grid>("Plot").Children[0]).Children.OfType<BarChart>());
            void Pick(int index)
            {
                var layout = chart.PreparedLayout!;
                var x = layout.Coordinates.CenterX(chart.Dataset!.Bars[index]);
                var point = chart.TranslatePoint(new(x, layout.Plot.Center.Y), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }
            Assert.True(chart.TryRestorePriceRange(new(95, 105)));
            Find<Button>("Pick").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pick(0);
            Assert.Equal("Pick the last candle.", Find<TextBlock>("Status").Text);
            window.PublishHistory(views[^1], true, Request.EndUtc);
            window.UpdateLayout();
            Assert.True(chart.PickingBars);
            Assert.Equal(new ChartPriceRange(95, 105), chart.ManualPriceRange);
            Pick(1);
            Assert.False(chart.PickingBars);
            Assert.Equal("2023-11-13 23:59:00", Find<TextBox>("From").Text);
            Assert.Equal("2023-11-14 00:01:00", Find<TextBox>("Until").Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task LoadingTheSecondPinKeepsItSelectedForUnpin()
    {
        WritePair();
        var library = new LocalMarketData(Path.Combine(root, "history"));
        library.RegisterFile(Second, Stop);
        var request = new HistoryRequest(Symbol, Edge, Edge + M1, SourcePath: Second) { ResolveContract = true };
        await library.PinAsync("A", request, M1, Stop);
        await library.PinAsync("B", request, M1, Stop);
        var window = new ResearchWindow(root);
        var pins = window.FindControl<ComboBox>("Pins")!;
        try
        {
            window.Show();
            await FinishWork(window);
            pins.SelectedIndex = 1;
            await FinishWork(window, "ReadPin");
            Assert.Equal(1, pins.SelectedIndex);
            Assert.Contains("tick 0.25", pins.SelectedItem!.ToString());
            await FinishWork(window, "Unpin");
            Assert.Equal("A", Assert.Single(library.Pins()).Name);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ResearchFieldsRejectGroupingBeforePreparingOrSaving()
    {
        WritePair();
        const string crude = "CLZ2023";
        ulong t = HistoryProjection.Nanos(Edge);
        using var recording = new SyntheticMboFile(t, true, t + HistoryProjection.Minute, crude);
        recording.Row('T', 'A', price: 99.01m, size: 2, eventTime: t, receiveTime: t);
        recording.Row('T', 'B', price: 99.09m, size: 3, eventTime: t, receiveTime: t);
        File.WriteAllBytes(Path.Combine(root, "crude.dbn.zst"), recording.Compress());
        var window = new ResearchWindow(root);
        T Find<T>(string id) where T : Control => window.FindControl<T>(id)!;
        try
        {
            window.Show();
            await FinishWork(window);
            Find<TextBox>("PathEntry").Text = root;
            await FinishWork(window, "Register");
            Find<ComboBox>("Contract").SelectedItem = crude;
            Find<TextBox>("PeriodFrom").Text = "2023-11-14 00:00";
            Find<TextBox>("PeriodTo").Text = "2023-11-14 00:01";
            await FinishWork(window, "Browse");
            Assert.True(string.IsNullOrEmpty(Find<TextBox>("Tick").Text));
            Find<TextBox>("Tick").Text = "0,01";
            Find<TextBox>("Grouping").Text = "4";
            Find<ComboBox>("Kind").SelectedIndex = 1;
            await FinishWork(window, "LoadDetail");
            Assert.Contains("decimal point", Find<TextBlock>("Status").Text);
            Assert.False(Find<ListBox>("Tape").IsVisible);
            Find<TextBox>("Tick").Text = "0.01";
            await FinishWork(window, "LoadDetail");
            Assert.Equal(2, Find<ListBox>("Tape").Items.Count);
            Find<TextBox>("MarkName").Text = "point";
            Find<TextBox>("Price").Text = "100,25";
            await FinishWork(window, "SavePoint");
            Assert.Contains("decimal point", Find<TextBlock>("Status").Text);
            Assert.Empty(Find<ListBox>("Marks").Items);
            Find<TextBox>("Price").Text = "100.25";
            await FinishWork(window, "SavePoint");
            await FinishWork(window, "Replay");
            var group = Assert.Single(window.OwnedWindows.OfType<ReplayWindow>());
            await FinishSeek(group);
            group.FindControl<TextBox>("NameEntry")!.Text = "exact";
            var price = group.FindControl<TextBox>("PriceEntry")!;
            var capture = group.FindControl<Button>("Capture")!;
            price.Text = "100,25";
            capture.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await FinishSeek(group);
            Assert.Contains("decimal point", group.FindControl<TextBlock>("Feedback")!.Text);
            Assert.Single(Find<ListBox>("Marks").Items);
            price.Text = "-0.000000001";
            capture.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await FinishSeek(group);
            var journal = new ResearchReferenceStore(Path.Combine(root, "research.sqlite"));
            Assert.Equal([-0.000000001m, 100.25m], journal.ReadBookmarks().Entries.Select(m => m.Price!.Value));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ReopeningAndRecapturingUsesTheSavedContractsTickEvenWithAnotherChartActive()
    {
        RegisterPair();
        const string crude = "CLZ2023";
        ulong t = HistoryProjection.Nanos(Edge);
        using var recording = new SyntheticMboFile(t, true, t + HistoryProjection.Minute, crude);
        recording.Row('R', eventTime: t, receiveTime: t);
        recording.Row('T', 'A', price: 71.01m, size: 7, eventTime: t, receiveTime: t);
        recording.Row('T', 'B', price: 71.09m, size: 9, eventTime: t, receiveTime: t);
        File.WriteAllBytes(Path.Combine(root, "crude.dbn.zst"), recording.Compress());
        var window = new ResearchWindow(root);
        T Find<T>(string id) where T : Control => window.FindControl<T>(id)!;
        try
        {
            window.Show();
            await FinishWork(window);
            Find<TextBox>("PathEntry").Text = root;
            await FinishWork(window, "Register");
            Find<ComboBox>("Contract").SelectedItem = crude;
            Find<TextBox>("PeriodTo").Text = "2023-11-14 00:01";
            await FinishWork(window, "Browse");
            Find<TextBox>("Tick").Text = "0.01";
            Find<TextBox>("Grouping").Text = "4";
            Find<ComboBox>("Target").SelectedIndex = 0;
            await FinishWork(window, "Drill");
            Assert.Equal("0.01", Find<TextBox>("Tick").Text);
            await FinishWork(window, "Back");
            Assert.Equal("0.01", Find<TextBox>("Tick").Text);
            Find<TextBox>("Lead").Text = "0";
            Find<TextBox>("MarkName").Text = "crude";
            await FinishWork(window, "SavePoint");
            Find<ComboBox>("Contract").SelectedItem = Symbol;
            Find<TextBox>("PeriodFrom").Text = "2023-11-13 23:59";
            Find<TextBox>("PeriodTo").Text = "2023-11-14 00:01";
            await FinishWork(window, "Browse");
            Assert.Equal("0.25", Find<TextBox>("Tick").Text);
            await FinishWork(window, "OpenMark");
            var group = Assert.Single(window.OwnedWindows.OfType<ReplayWindow>());
            await FinishSeek(group);
            Assert.Equal(crude, group.FindControl<BarChart>("Fast")!.Dataset!.Instrument.Symbol);
            group.FindControl<TextBox>("NameEntry")!.Text = "exact";
            group.FindControl<Button>("Capture")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await FinishSeek(group);
            var journal = new ResearchJournal(new(Path.Combine(root, "history")), new(Path.Combine(root, "research.sqlite")));
            var entries = journal.Entries;
            Assert.Equal(["exact", "crude"], entries.Select(e => e.Name));
            foreach (var mark in entries)
            {
                var input = await journal.Reopen(mark, null, Stop);
                Assert.Equal(40_000_000, input.RowSize(4));
                using var replay = new ReplayGroup(new(input, Edge, Edge + M1, [M1], 1, input.RowSize(4)));
                var frame = await replay.Advance(Edge, stop: Stop);
                Assert.Equal(2, frame.Charts[0].Levels[0].Rows.Count);
            }
            var unknown = await journal.Reopen(entries[0] with { SuppliedTickNanos = null }, null, Stop);
            Assert.Throws<ArgumentException>(() => unknown.RowSize(4));
            Assert.Equal(1, unknown.RowSize(1));
            Assert.Throws<ArgumentException>(() => unknown.WithTickSize(0.0000000001m));
            var known = (await View()).Input;
            Assert.Throws<ArgumentException>(() => known.WithTickSize(0.01m));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task OrdinaryBookmarkOpensPausedAtConfiguredLeadInWithoutMovingTheMark()
    {
        WritePair();
        var window = new ResearchWindow(root);
        T Find<T>(string id) where T : Control => window.FindControl<T>(id)!;
        try
        {
            window.Show();
            await FinishWork(window);
            Find<TextBox>("PathEntry").Text = root;
            await FinishWork(window, "Register");
            Find<TextBox>("PeriodFrom").Text = "2023-11-13 23:50";
            Find<TextBox>("PeriodTo").Text = "2023-11-14 00:01";
            await FinishWork(window, "Browse");
            Find<TextBox>("From").Text = "2023-11-14 00:00";
            Find<TextBox>("MarkName").Text = "midnight";
            await FinishWork(window, "SavePoint");
            foreach (var (lead, expected) in new[] { ("5", "2023-11-13 23:55:00"), ("0", "2023-11-14 00:00:00") })
            {
                Find<TextBox>("Lead").Text = lead;
                await FinishWork(window, "OpenMark");
                var group = Assert.Single(window.OwnedWindows.OfType<ReplayWindow>());
                await FinishSeek(group);
                Assert.StartsWith(expected, group.FindControl<TextBlock>("Clock")!.Text);
                Assert.False(group.FindControl<Button>("Pause")!.IsEnabled);
                Assert.Contains("2023-11-14 00:00:00", Find<TextBlock>("Annotation").Text);
                group.Close();
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void EmptyAndFlatChartsUsePreparedLiquidityPricesWithoutChangingTimeOrManualScale()
    {
        var chart = new BarChart();
        var range = new ChartTimeRange(Edge.Ticks, (Edge + M1).Ticks);
        chart.Measure(new(780, 400));
        chart.Arrange(new(0, 0, 780, 400));
        var sample = new DepthSample(DepthStatus.Available, [new(99_000_000_000, 6)],
            [new(101_000_000_000, 5), new(102_000_000_000, 1)]);
        foreach (bool empty in new[] { true, false })
        {
            if (empty) chart.SetEmptyTimeRange(range, M1);
            else chart.SetDataset(new(new(Symbol, "GLBX", InstrumentKind.GenericSymbol), new("DB", "GLBX", "csv", "x", "7"),
                [new(Edge, M1, 100, 100, 100, 100, 1)]), range);
            chart.SetPriceMarker((Edge + S15, 97));
            Assert.Null(chart.MarkerPoint(chart.PreparedLayout!));
            chart.SetPriceMarker((Edge + S15, 100));
            Assert.Equal(!empty, chart.MarkerPoint(chart.PreparedLayout!).HasValue);
            chart.SetLiquidity([new(Edge, Edge + M1, sample, false, sample)]);
            var layout = chart.PreparedLayout!;
            Assert.NotEmpty(layout.Prices);
            Assert.True(layout.Coordinates.Y(99) > layout.Coordinates.Y(101));
            Assert.True(layout.Coordinates.Y(101) > layout.Coordinates.Y(102));
            Assert.Equal(range, chart.VisibleTimeRange);
            Assert.True(chart.TryRestorePriceRange(new(95, 105)));
            chart.SetLiquidity([]);
            Assert.Equal(new ChartPriceRange(95, 105), chart.ManualPriceRange);
            chart.SetPriceMarker((Edge + S15, 97));
            Assert.Equal(chart.PreparedLayout!.Coordinates.Y(97), chart.MarkerPoint(chart.PreparedLayout!)!.Value.Y);
        }
    }

    [AvaloniaFact]
    public async Task InspectingAnotherSourceKeepsBothChoicesAndFollowsTheLastAdditionOnRefresh()
    {
        WritePair();
        var window = new ResearchWindow(root);
        T Find<T>(string id) where T : Control => window.FindControl<T>(id)!;
        try
        {
            window.Show();
            await FinishWork(window);
            Find<TextBox>("PathEntry").Text = root;
            await FinishWork(window, "Register");
            var list = Find<ListBox>("Sources");
            var inventory = Find<TextBlock>("Inventory");
            Assert.Contains(First, inventory.Text);
            list.SelectedItems!.Add(list.Items[1]);
            Assert.Contains(Second, inventory.Text);
            list.SelectedItems.Remove(list.Items[0]);
            list.SelectedItems.Add(list.Items[0]);
            Assert.Contains(First, inventory.Text);
            await FinishWork(window, "Browse");
            Assert.Contains("Loaded", inventory.Text);
            Assert.Contains(First, inventory.Text);
            Assert.Equal(2, list.SelectedItems.Count);
            list.SelectedItems.Clear();
            Assert.Empty(inventory.Text!);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task LoadedRevisionAndCacheIndicatorsFollowTheInspectedContract()
    {
        WritePair();
        ulong t = HistoryProjection.Nanos(Edge);
        using var recording = new SyntheticMboFile(t, false, t + HistoryProjection.Day, Symbol, "NQZ2023");
        recording.Row('T', 'A', price: 99, size: 2, eventTime: t, receiveTime: t);
        recording.Row('T', 'A', price: 100, size: 4, instrument: 8, eventTime: t, receiveTime: t);
        File.WriteAllBytes(Second, recording.Compress());
        File.Delete(First);
        var window = new ResearchWindow(root);
        T Find<T>(string id) where T : Control => window.FindControl<T>(id)!;
        string Text() => Find<TextBlock>("Inventory").Text!;
        try
        {
            window.Show();
            await FinishWork(window);
            Find<TextBox>("PathEntry").Text = root;
            await FinishWork(window, "Register");
            await FinishWork(window, "Browse");
            Assert.Contains("Loaded", Text());
            Assert.Contains("trades no", Text());
            await FinishWork(window, "LoadDetail");
            Assert.Contains("trades yes", Text());
            Find<ComboBox>("Contract").SelectedIndex = 1;
            Assert.DoesNotContain("Loaded", Text());
            Find<ComboBox>("Contract").SelectedIndex = 0;
            Assert.Contains("Loaded", Text());
            recording.Row('N', eventTime: t + 1, receiveTime: t + 1);
            File.WriteAllBytes(Second, recording.Compress());
            await FinishWork(window, "Register");
            Assert.DoesNotContain("Loaded", Text());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DesktopCancellationAndBackKeepTheAcceptedChartAndItsNavigation()
    {
        WritePair();
        var window = new ResearchWindow(root);
        T Find<T>(string id) where T : Control => window.FindControl<T>(id)!;
        void Click(string id) => Find<Button>(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        try
        {
            window.Show();
            await FinishWork(window);
            Find<TextBox>("PathEntry").Text = root;
            await FinishWork(window, "Register");
            Find<TextBox>("PeriodFrom").Text = "2023-11-13 23:59";
            Find<TextBox>("PeriodTo").Text = "2023-11-14 00:01";
            await FinishWork(window, "Browse");
            var plot = Find<Grid>("Plot");
            var chart = Assert.Single(Assert.IsType<Grid>(plot.Children[0]).Children.OfType<BarChart>());
            var overview = Assert.IsType<BarDataset>(chart.Dataset);
            var range = new ChartTimeRange((Edge - M1).Ticks, Edge.Ticks);
            Assert.True(chart.TryRestoreTimeRange(range));
            var marker = (Edge.AddSeconds(-30), 100m);
            chart.SetPriceMarker(marker);
            Find<TabControl>("Tools").SelectedIndex = 1;
            Find<ComboBox>("Target").SelectedIndex = 0;
            var drill = TrackedClick.Start(Find<Button>("Drill"));
            Assert.True(Find<Button>("CancelWork").IsEnabled);
            Click("CancelWork");
            await drill;
            Assert.False(Find<Button>("CancelWork").IsEnabled);
            Assert.Contains("Canceled", Find<TextBlock>("Status").Text);
            Assert.Same(overview, chart.Dataset);
            Assert.Equal(range, chart.VisibleTimeRange);
            Assert.Equal(marker, chart.PriceMarker);
            await FinishWork(window, "Drill");
            Assert.Equal(S15, chart.Dataset!.Interval);
            Assert.Null(chart.PriceMarker);
            chart.SetPriceMarker((Edge, 101m));
            Click("Back");
            Assert.Equal(M1, chart.Dataset!.Interval);
            Assert.Equal(range, chart.VisibleTimeRange);
            Assert.Equal(marker, chart.PriceMarker);
            window.UpdateLayout();
            Assert.NotNull(chart.MarkerPoint(chart.PreparedLayout!));
            var load = TrackedClick.Start(Find<Button>("LoadDetail"));
            Assert.True(Find<Button>("CancelWork").IsEnabled);
            await FinishWork(window, "Unload");
            await load;
            var tape = Find<ListBox>("Tape");
            Assert.False(tape.IsVisible);
            Assert.Empty(tape.Items);
        }
        finally { window.Close(); }
    }
}
