using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using TauTick.Adapters.Databento;
using TauTick.Adapters.Databento.Tests;
using TauTick.Desktop.Research;
using TauTick.MarketData;
using TauTick.Runtime;

namespace TauTick.Desktop.Tests;

public sealed partial class ResearchWorkspaceTests
{
    [Theory]
    [InlineData(60)]
    [InlineData(-330)]
    public async Task EquivalentOffsetSeeksAndRetriesPreserveThePublication(int minutes)
    {
        var offset = TimeSpan.FromMinutes(minutes);
        var plan = new ReplayPlan((await View()).Input, Edge - M1, Edge + M1, [M1, S15], 1);
        using var replay = new ReplayGroup(plan);
        var before = await replay.Advance(Edge.AddTicks(-1), stop: Stop);
        var same = await replay.Advance(before.Clock.ToOffset(offset), stop: Stop);
        var retry = await replay.Advance(before.Clock, stop: Stop);
        foreach (var frame in new[] { same, retry })
        {
            Assert.Equal(before.Cursor, frame.Cursor);
            Assert.Equal(before.Latest, frame.Latest);
            Assert.Equal(before.Depth!.Bids, frame.Depth!.Bids);
            Assert.Equal(before.Charts[0].Candles, frame.Charts[0].Candles);
            Assert.True(before.Clock.EqualsExact(frame.Clock));
        }

        var shifted = plan with { Start = plan.Start.ToOffset(offset), End = plan.End.ToOffset(offset) };
        var raw = new ResearchReplay(shifted.Input.Source!, shifted.Start, shifted.End, shifted.Widths, 1);
        Assert.Equal(plan.Start, raw.Snapshot(plan.Start, false).Charts[0].Candles[0].StartUtc);
        using var other = new ReplayGroup(shifted);
        var next = await other.Advance(before.Clock.ToOffset(offset), stop: Stop);
        Assert.Equal(before.Cursor, next.Cursor);
        Assert.Equal(before.Charts[0].Candles, next.Charts[0].Candles);
        var mark = await Journal.SaveExact(shifted, next, "offset", "", null, null, Stop);
        Assert.True(plan.Start.EqualsExact(mark.Start));
        Assert.True(plan.End.EqualsExact(mark.End!.Value));
        Assert.True(before.Clock.EqualsExact(mark.ReplayClock!.Value));
        var stepped = await other.Advance(next.Clock, ReplayMove.Event, stop: Stop);
        Assert.Equal(1, stepped.Cursor!.Segment);
        Assert.Equal(1, stepped.Cursor.Position.Record);
    }

    [Fact]
    public async Task EquivalentOffsetHeatmapsPreserveDepthAndGaps()
    {
        var input = (await View()).Input;
        var start = Edge.AddSeconds(-1);
        var end = Edge.AddSeconds(6);
        var expected = ReplayGroup.Heatmap(input, start, end, Stop);
        Assert.Contains(expected, row => row.Depth.Bids.Count > 0);
        Assert.Contains(expected, row => row.HasGap);
        foreach (var offset in new[] { TimeSpan.FromHours(-1), TimeSpan.FromHours(1) })
        {
            Assert.Equal(HistoryProjection.Nanos(start), HistoryProjection.Nanos(start.ToOffset(offset)));
            var rows = ReplayGroup.Heatmap(input, start.ToOffset(offset), end.ToOffset(offset), Stop);
            Assert.Equal(expected.Count, rows.Count);
            foreach (var (a, b) in expected.Zip(rows))
            {
                Assert.Equal(a.Depth.Bids, b.Depth.Bids);
                Assert.Equal(a.Peak.Bids, b.Peak.Bids);
                Assert.Equal(a.HasGap, b.HasGap);
                Assert.True(a.Start.EqualsExact(b.Start) && a.End.EqualsExact(b.End));
            }
        }
    }

    [Theory]
    [InlineData(60)]
    [InlineData(-60)]
    public async Task EquivalentOffsetCandleStepsOnlyRevealTheNextClosedMinute(int minutes)
    {
        var offset = TimeSpan.FromMinutes(minutes);
        BarDataset data = new(new(Symbol, "GLBX", InstrumentKind.GenericSymbol), new("DB", "GLBX", "csv", "x", "7"),
            [new(Edge, M1, 10, 14, 8, 11, 20), new(Edge + M1, M1, 11, 19, 9, 17, 40)]);
        using var replay = new ReplayGroup(new(new(data.Instrument, Minutes: data),
            Edge.ToOffset(offset), (Edge + M1 + M1).ToOffset(offset), [M1]));
        var before = await replay.Advance((Edge + S15).ToOffset(offset), stop: Stop);
        var next = await replay.Advance(before.Clock, ReplayMove.Candle, stop: Stop);
        Assert.Equal(data.Bars[0], next.Charts[0].Candles[0].Values);
        Assert.Null(next.Charts[0].Candles[1].Values);
        Assert.True((Edge + S15).EqualsExact(before.Clock));
        Assert.True((Edge + M1).EqualsExact(next.Clock));
        Assert.False(next.Finished);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplayEndRestoresTiedTradesAndTrailingNoticeIndividually(bool trailingNotice)
    {
        ulong start = HistoryProjection.Nanos(Edge);
        ulong end = start + HistoryProjection.Minute;
        using var recording = new SyntheticMboFile(start, false, end + HistoryProjection.Minute, Symbol);
        recording.Row('R', eventTime: start, receiveTime: start);
        recording.Row('T', 'A', price: 99, size: 2, eventTime: end - 1, receiveTime: end - 1);
        recording.Row('T', 'B', price: 100, size: 3, eventTime: end - 1, receiveTime: end - 1);
        if (trailingNotice)
            recording.Row('N', instrument: 8, flags: SyntheticMboFile.Gap | SyntheticMboFile.Last,
                eventTime: end - 1, receiveTime: end - 1);
        recording.Row('T', 'A', price: 101, size: 9, eventTime: end, receiveTime: end);
        File.WriteAllBytes(Second, recording.Compress());
        history.Library.RegisterFile(Second, Stop);
        var range = new HistoryRequest(Symbol, Edge, Edge + M1, SourcePath: Second);
        var input = (await history.Browse(range, M1, Stop).LastAsync(Stop)).Input;
        var plan = new ReplayPlan(input, Edge, Edge + M1, [S15, M1], 1);
        using var live = new ReplayGroup(plan);
        await live.Advance(Edge, stop: Stop);
        var first = await live.Advance(Edge, ReplayMove.Event, stop: Stop);
        var second = await live.Advance(first.Clock, ReplayMove.Event, stop: Stop);
        var last = await live.Advance(plan.End, stop: Stop);
        Assert.False(first.Finished);
        Assert.Equal(2, first.Charts[1].Candles[0].Volume);
        Assert.Equal(5, second.Charts[1].Candles[0].Volume);
        Assert.Null(second.Notice);
        Assert.Equal(!trailingNotice, second.Finished);
        Assert.True(last.Finished);
        Assert.Equal(second.Cursor, last.Cursor);
        Assert.Equal(trailingNotice, last.Notice != null);
        foreach (var (name, frame, following) in new[] { ("first", first, second), ("second", second, last), ("end", last, last) })
        {
            Assert.Equal(plan.End, frame.Clock);
            await Journal.SaveExact(plan, frame, name, "", null, null, Stop);
            var mark = Journal.Entries[0];
            var reopened = await Journal.Reopen(mark, null, Stop);
            using var back = new ReplayGroup(plan with { Input = reopened, ReadAhead = 32 });
            var restored = await back.Advance(mark.ReplayClock!.Value, exact: new(mark.Event!.SegmentOrdinal, mark.Event.Position),
                notice: mark.Notice, stop: Stop);
            Assert.Equal(frame.Cursor, restored.Cursor);
            Assert.Equal(frame.Notice, restored.Notice);
            Assert.Equal(frame.Depth!.Status, restored.Depth!.Status);
            Assert.Equal(frame.Finished, restored.Finished);
            Assert.Equal(frame.Charts[1].Candles, restored.Charts[1].Candles);
            if (restored.Finished) continue;
            var step = await back.Advance(restored.Clock, ReplayMove.Event, stop: Stop);
            Assert.Equal(following.Cursor, step.Cursor);
            Assert.Equal(following.Notice, step.Notice);
            Assert.Equal(following.Finished, step.Finished);
        }
    }

    [AvaloniaFact]
    public async Task ReplayEndBookmarkReopensWithPlaybackAndStepControlsDisabled()
    {
        var plan = new ReplayPlan((await View()).Input, Edge - M1, Edge + M1, [S15, M1]);
        using var live = new ReplayGroup(plan);
        var end = await live.Advance(plan.End, stop: Stop);
        Assert.True(end.Finished);
        await Journal.SaveExact(plan, end, "end", "", null, null, Stop);
        var mark = Journal.Entries.Single();
        var input = await Journal.Reopen(mark, null, Stop);
        var window = new ReplayWindow(plan with { Input = input }, mark.ReplayClock!.Value, mark, Journal, null, () => { });
        try
        {
            window.Show();
            var cancel = window.FindControl<Button>("CancelSeek")!;
            for (int i = 0; i < 1000 && cancel.IsEnabled; i++) await Task.Delay(10, Stop);
            Assert.False(cancel.IsEnabled, window.FindControl<TextBlock>("Feedback")!.Text);
            Assert.Contains($"record {end.Cursor!.Position.Record} ", window.FindControl<TextBlock>("Clock")!.Text);
            Assert.True(window.FindControl<Button>("Seek")!.IsEnabled);
            foreach (var id in new[] { "Play", "Step", "Trade", "Candle" })
                Assert.False(window.FindControl<Button>(id)!.IsEnabled, id);
        }
        finally { window.Close(); }
    }
}
