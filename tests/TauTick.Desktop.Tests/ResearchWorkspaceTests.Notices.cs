using TauTick.Adapters.Databento;
using TauTick.Adapters.Databento.Tests;
using TauTick.Desktop.Research;
using TauTick.MarketData;
using TauTick.Runtime;

namespace TauTick.Desktop.Tests;

public sealed partial class ResearchWorkspaceTests
{
    private const byte ChannelLoss = SyntheticMboFile.Gap | SyntheticMboFile.Last;

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task NoticeBoundarySurvivesTiesReopenAndRecovery(bool nearEnd, bool recover)
    {
        ulong t = HistoryProjection.Nanos(Edge), end = t + HistoryProjection.Minute;
        ulong tie = nearEnd ? end - 1 : t + 15_000_000_000;
        using var file = new SyntheticMboFile(t, false, end + HistoryProjection.Minute, Symbol);
        file.Row('R', eventTime: t, receiveTime: t);
        file.Row('T', 'A', price: 99, size: 2, eventTime: tie, receiveTime: tie);
        file.Row('N', instrument: 8, flags: ChannelLoss, eventTime: tie, receiveTime: tie);
        file.Row('N', instrument: 8, channel: 1, flags: ChannelLoss, eventTime: tie, receiveTime: tie);
        file.Row('N', instrument: 8, flags: ChannelLoss, eventTime: tie, receiveTime: tie);
        if (recover) file.Row('R', eventTime: tie, receiveTime: tie);
        file.Row('N', instrument: 8, flags: ChannelLoss, eventTime: end, receiveTime: end);
        file.Row('T', 'B', price: 101, size: 9, eventTime: end, receiveTime: end);
        var input = (await SingleRecording(file)).Input;
        var plan = new ReplayPlan(input, Edge, Edge + M1, [S15, M1], 1);
        using var live = new ReplayGroup(plan);
        await live.Advance(Edge, stop: Stop);
        var trade = await live.Advance(Edge, ReplayMove.Event, stop: Stop);
        Assert.Equal(2, trade.Cursor!.Position.Record);
        Assert.Null(trade.Notice);
        Assert.False(trade.Finished);
        var first = await live.Advance(trade.Clock, ReplayMove.Event, stop: Stop);
        var second = await live.Advance(first.Clock, ReplayMove.Event, stop: Stop);
        Assert.Equal(3, first.Notice!.Position.Record);
        Assert.Equal(5, second.Notice!.Position.Record);
        Assert.False(first.Finished);
        Assert.Equal(nearEnd && !recover, second.Finished);
        foreach (var frame in new[] { first, second })
        {
            Assert.Equal(trade.Cursor, frame.Cursor);
            Assert.Equal(trade.Clock, frame.Clock);
            Assert.Equal(trade.Latest, frame.Latest);
            Assert.Equal(trade.Charts[1].Candles, frame.Charts[1].Candles);
            Assert.Equal(DepthStatus.Gap, frame.Depth!.Status);
        }
        var afterSecond = second.Finished ? second : await live.Advance(second.Clock, ReplayMove.Event, stop: Stop);
        var final = recover ? afterSecond : second;
        Assert.Equal(recover ? 6 : 2, final.Cursor!.Position.Record);
        Assert.Equal(recover ? DepthStatus.Available : DepthStatus.Gap, final.Depth!.Status);
        if (recover) Assert.Null(final.Notice);
        Assert.Equal(nearEnd, final.Finished);
        using var timed = new ReplayGroup(plan);
        var direct = await timed.Advance(trade.Clock, stop: Stop);
        Assert.Equal(final.Cursor, direct.Cursor);
        Assert.Equal(final.Notice, direct.Notice);
        Assert.Equal(final.Finished, direct.Finished);
        Assert.Equal(2, (await timed.Advance(plan.End, stop: Stop)).Charts[1].Candles[0].Volume);
        var heat = ReplayGroup.Heatmap(input, Edge, plan.End, Stop);
        var column = heat[nearEnd ? 59 : 15];
        Assert.True(column.HasGap);
        Assert.Equal(final.Depth.Status, column.Depth.Status);
        Assert.False(heat[nearEnd ? 58 : 14].HasGap);
        if (!nearEnd) Assert.Equal(!recover, heat[16].HasGap);

        foreach (var (name, frame, next) in new[] { ("trade", trade, first), ("first", first, second), ("second", second, afterSecond) })
        {
            await Journal.SaveExact(plan, frame, name, "", null, null, Stop);
            var mark = Journal.Entries[0];
            var reopened = await Journal.Reopen(mark, null, Stop);
            using var back = new ReplayGroup(plan with { Input = reopened, ReadAhead = 97 });
            var restored = await back.Advance(mark.ReplayClock!.Value, exact: new(mark.Event!.SegmentOrdinal, mark.Event.Position),
                notice: mark.Notice, stop: Stop);
            Assert.Equal(frame.Cursor, restored.Cursor);
            Assert.Equal(frame.Notice, restored.Notice);
            Assert.Equal(frame.Depth!.Status, restored.Depth!.Status);
            Assert.Equal(frame.Finished, restored.Finished);
            if (restored.Finished) continue;
            var step = await back.Advance(restored.Clock, ReplayMove.Event, stop: Stop);
            Assert.Equal(next.Cursor, step.Cursor);
            Assert.Equal(next.Notice, step.Notice);
            Assert.Equal(next.Finished, step.Finished);
            Assert.Equal(next.Clock, step.Clock);
        }
    }

    [Fact]
    public async Task NoticeBoundaryBeforeFirstMatchingRowRetainsEachSourceRecordAcrossMidnight()
    {
        RegisterPair();
        ulong t = HistoryProjection.Nanos(Edge);
        using var file = new SyntheticMboFile(t, false, t + HistoryProjection.Minute, Symbol);
        for (byte i = 0; i < 4; i++)
            file.Row('N', instrument: 8, channel: (byte)(i == 0 ? 1 : 0), flags: ChannelLoss, eventTime: t, receiveTime: t);
        file.Row('R', eventTime: t, receiveTime: t);
        File.WriteAllBytes(Second, file.Compress());
        history.Library.RegisterFile(Second, Stop);
        var input = (await View()).Input;
        var updates = ResearchInputs.Read(input.Source!, null, Edge + M1, Stop).Where(u => u.Segment == 1);
        Assert.Equal([2L, 3L, 4L, 5L], updates.Select(u => u.Update.Position.Record));
        var plan = new ReplayPlan(input, Edge - M1, Edge + M1, [M1], 1);
        using var live = new ReplayGroup(plan);
        var previous = await live.Advance(Edge.AddTicks(-1), stop: Stop);
        Assert.Equal(8, previous.Depth!.Bids.Single().Quantity);
        foreach (int record in new[] { 2, 3, 4 })
        {
            var gap = await live.Advance(Edge, ReplayMove.Event, stop: Stop);
            Assert.Equal(previous.Cursor, gap.Cursor);
            Assert.Equal(1, gap.Notice!.Segment);
            Assert.Equal(record, gap.Notice.Position.Record);
            Assert.Equal(DepthStatus.Gap, gap.Depth!.Status);
            var mark = await Journal.SaveExact(plan, gap, $"notice {record}", "", null, null, Stop);
            Assert.Contains($"loss notice in segment 2, record {record}", ResearchWindow.BookmarkTime(mark));
            using var back = new ReplayGroup(plan with { Input = await Journal.Reopen(mark, null, Stop) });
            var restored = await back.Advance(Edge, exact: gap.Cursor, notice: mark.Notice, stop: Stop);
            Assert.Equal(gap.Notice, restored.Notice);
        }
        var clear = await live.Advance(Edge, ReplayMove.Event, stop: Stop);
        Assert.Equal(5, clear.Cursor!.Position.Record);
        Assert.Null(clear.Notice);
        Assert.Equal(DepthStatus.Available, clear.Depth!.Status);
    }

    [Fact]
    public async Task NoticeBoundaryBeforeAnyCompletionCanResumeWithoutConsumingTheNextTie()
    {
        ulong t = HistoryProjection.Nanos(Edge);
        using var file = new SyntheticMboFile(t, false, t + HistoryProjection.Minute, Symbol);
        file.Row('N', instrument: 8, flags: ChannelLoss, eventTime: t + 1, receiveTime: t + 1);
        file.Row('N', instrument: 8, flags: ChannelLoss, eventTime: t + 1, receiveTime: t + 1);
        file.Row('R', eventTime: t + 1, receiveTime: t + 1);
        var input = (await SingleRecording(file)).Input;
        var plan = new ReplayPlan(input, Edge, Edge + M1, [M1], 1);
        using var live = new ReplayGroup(plan);
        var first = await live.Advance(Edge, ReplayMove.Event, stop: Stop);
        Assert.Null(first.Cursor);
        Assert.Equal(1, first.Notice!.Position.Record);
        using var back = new ReplayGroup(plan);
        var gap = await back.Advance(first.Clock, notice: first.Notice, stop: Stop);
        Assert.Null(gap.Cursor);
        Assert.Equal(first.Notice, gap.Notice);
        var second = await back.Advance(first.Clock, ReplayMove.Event, stop: Stop);
        Assert.Equal(2, second.Notice!.Position.Record);
        var clear = await back.Advance(first.Clock, ReplayMove.Event, stop: Stop);
        Assert.Equal(3, clear.Cursor!.Position.Record);
        Assert.Equal(DepthStatus.Available, clear.Depth!.Status);
    }

    [Fact]
    public async Task NoticeBoundaryNeverPublishesPendingTradesOrStopsTradeAndCandleSteps()
    {
        ulong t = HistoryProjection.Nanos(Edge), tie = t + 15_000_000_000;
        using var file = new SyntheticMboFile(t, false, t + HistoryProjection.Minute, Symbol);
        file.Row('R', eventTime: t, receiveTime: t);
        file.Row('T', 'A', price: 99, size: 3, flags: 0, eventTime: tie, receiveTime: tie);
        file.Row('N', instrument: 8, flags: ChannelLoss, eventTime: tie, receiveTime: tie);
        file.Row('N', flags: SyntheticMboFile.Gap, eventTime: tie, receiveTime: tie);
        file.Row('N', eventTime: tie, receiveTime: tie);
        var input = (await SingleRecording(file)).Input;
        var plan = new ReplayPlan(input, Edge, Edge + M1, [S15, M1], 1);
        foreach (var move in new[] { ReplayMove.Event, ReplayMove.Trade, ReplayMove.Candle })
        {
            using var group = new ReplayGroup(plan);
            var first = await group.Advance(Edge, stop: Stop);
            var step = await group.Advance(Edge, move, stop: Stop);
            if (move == ReplayMove.Event)
            {
                foreach (int record in new[] { 3, 4 })
                {
                    Assert.Equal(record, step.Notice!.Position.Record);
                    Assert.Equal(first.Cursor, step.Cursor);
                    Assert.Null(step.Latest);
                    Assert.All(step.Charts, c => Assert.All(c.Candles, bar => Assert.Null(bar.Values)));
                    step = await group.Advance(step.Clock, move, stop: Stop);
                }
            }
            Assert.Equal(5, step.Cursor!.Position.Record);
            Assert.Null(step.Notice);
            Assert.Equal(3, step.Charts[1].Candles[0].Volume);
        }
    }
}
