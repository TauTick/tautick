using TauTick.Adapters.Databento.Tests;
using TauTick.MarketData;
using TauTick.Runtime;

namespace TauTick.Desktop.Tests;

public sealed partial class ResearchWorkspaceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WarmupEstablishesTheOpeningBookWithoutOfferingStepsInAQuietInterval(bool recover)
    {
        var start = Edge + M1;
        var end = start.AddSeconds(1);
        ulong t = HistoryProjection.Nanos(start), until = HistoryProjection.Nanos(end);
        using var file = new SyntheticMboFile(t - HistoryProjection.Minute, false, t + HistoryProjection.Minute, Symbol);
        file.Row('R', eventTime: t - 2000, receiveTime: t - 2000);
        file.Row('T', 'A', price: 98, size: 3, eventTime: t - 1500, receiveTime: t - 1500);
        file.Row('N', instrument: 8, flags: ChannelLoss, eventTime: t - 500, receiveTime: t - 500);
        if (recover)
        {
            file.Row('R', eventTime: t - 300, receiveTime: t - 300);
            file.Row('A', 'A', 14, 101, 4, eventTime: t - 1, receiveTime: t - 1);
        }
        file.Row('T', 'A', price: 110, size: 5, eventTime: until, receiveTime: until);
        var plan = new ReplayPlan((await SingleRecording(file, 2)).Input, start, end, [S15, M1], 1);
        using var seek = new ReplayGroup(plan);
        var opening = await seek.Advance(start, stop: Stop);
        Assert.Equal(recover ? 5 : 2, opening.Cursor!.Position.Record);
        if (recover) Assert.Equal(new BookLevel(101_000_000_000, 4), Assert.Single(opening.Depth!.Asks));
        else Assert.Equal(3, opening.Notice!.Position.Record);

        foreach (var move in new[] { ReplayMove.Event, ReplayMove.Trade, ReplayMove.Candle })
        {
            using var fresh = new ReplayGroup(plan);
            var step = await fresh.Advance(start, move, stop: Stop);
            Assert.True(step.Finished);
            Assert.Equal(end, step.Clock);
            Assert.Equal(opening.Cursor, step.Cursor);
            Assert.Equal(opening.Notice, step.Notice);
            Assert.Equal(opening.Latest, step.Latest);
            Assert.Equal(opening.Depth!.Status, step.Depth!.Status);
            Assert.Equal(opening.Depth.Asks, step.Depth.Asks);
            Assert.All(step.Charts, chart => Assert.Null(Assert.Single(chart.Candles).Values));
        }
    }

    [Theory]
    [InlineData(ReplayMove.Event)]
    [InlineData(ReplayMove.Trade)]
    public async Task WarmupStopsBeforeTheFirstEligibleTieAtTheRecordingDayBoundary(ReplayMove move)
    {
        RegisterPair();
        var input = (await View()).Input;
        var start = Edge.ToOffset(TimeSpan.FromHours(-7));
        using var fresh = new ReplayGroup(new(input, start, Edge + M1, [M1, S15], 1));
        var first = await fresh.Advance(start, move, stop: Stop);
        Assert.Equal(1, first.Cursor!.Segment);
        Assert.Equal(1, first.Cursor.Position.Record);
        Assert.True(first.Cursor.Position.EventNanoseconds < HistoryProjection.Nanos(Edge));
        Assert.True(Edge.EqualsExact(first.Clock));
        Assert.Equal(8, Assert.Single(first.Depth!.Bids).Quantity);
        var second = await fresh.Advance(first.Clock, move, stop: Stop);
        Assert.Equal(3, second.Cursor!.Position.Record);
        Assert.Equal(first.Clock, second.Clock);
        Assert.Equal(3, Assert.Single(second.Depth!.Bids).Quantity);
    }

    [Fact]
    public async Task WarmupUsesPublicationNanosecondsForNoticesAndLatePrintsAtStart()
    {
        var start = Edge + M1;
        ulong t = HistoryProjection.Nanos(start);
        using var file = new SyntheticMboFile(t - HistoryProjection.Minute, false, t + HistoryProjection.Minute, Symbol);
        file.Row('R', eventTime: t - 100, receiveTime: t - 100);
        file.Row('T', 'A', price: 98, size: 3, eventTime: t - 1, receiveTime: t - 1);
        file.Row('N', instrument: 8, flags: ChannelLoss, eventTime: t, receiveTime: t);
        file.Row('R', eventTime: t, receiveTime: t);
        file.Row('T', 'B', price: 99, size: 4, eventTime: t - 50, receiveTime: t + 1);
        file.Row('T', 'B', price: 100, size: 5, eventTime: t, receiveTime: t + 2);
        var plan = new ReplayPlan((await SingleRecording(file, 2)).Input, start, start + M1, [S15, M1], 1);
        using var events = new ReplayGroup(plan);
        var loss = await events.Advance(start, ReplayMove.Event, stop: Stop);
        Assert.Equal(start, loss.Clock);
        Assert.Equal(2, loss.Cursor!.Position.Record);
        Assert.Equal(3, loss.Notice!.Position.Record);
        Assert.Equal(DepthStatus.Gap, loss.Depth!.Status);
        var recovered = await events.Advance(start, ReplayMove.Event, stop: Stop);
        Assert.Equal(4, recovered.Cursor!.Position.Record);
        Assert.Equal(DepthStatus.Available, recovered.Depth!.Status);
        using var trades = new ReplayGroup(plan);
        var late = await trades.Advance(start, ReplayMove.Trade, stop: Stop);
        Assert.Equal(5, late.Cursor!.Position.Record);
        Assert.Equal(start, late.Clock);
        Assert.Null(late.Charts[0].Candles[0].Values);
        var next = await trades.Advance(start, ReplayMove.Trade, stop: Stop);
        Assert.Equal(6, next.Cursor!.Position.Record);
        Assert.Equal(5, next.Charts[0].Candles[0].Volume);
    }

    [Fact]
    public async Task WarmupBeforeTheFirstCandleCannotMoveItsStepOriginBeforeStart()
    {
        var start = Edge + M1;
        ulong t = HistoryProjection.Nanos(start), next = t + HistoryProjection.FifteenSeconds;
        using var file = new SyntheticMboFile(t - HistoryProjection.Minute, false, t + HistoryProjection.Minute, Symbol);
        file.Row('R', eventTime: t - 1, receiveTime: t - 1);
        file.Row('T', 'A', price: 99, size: 3, eventTime: t + 1, receiveTime: t + 1);
        file.Row('T', 'B', price: 100, size: 4, eventTime: next, receiveTime: next);
        var plan = new ReplayPlan((await SingleRecording(file, 2)).Input, start, start + M1, [S15, M1], 1);
        using var fresh = new ReplayGroup(plan);
        using var seek = new ReplayGroup(plan);
        var opening = await seek.Advance(start, stop: Stop);
        Assert.Equal(1, opening.Cursor!.Position.Record);
        var mark = await Journal.SaveExact(plan, opening, "opening", "", null, null, Stop);
        using var restored = new ReplayGroup(plan with { Input = await Journal.Reopen(mark, null, Stop) });
        var paused = await restored.Advance(mark.ReplayClock!.Value,
            exact: new(mark.Event!.SegmentOrdinal, mark.Event.Position), stop: Stop);
        Assert.Equal(opening.Cursor, paused.Cursor);
        Assert.Equal(start, paused.Clock);
        foreach (var group in new[] { fresh, seek, restored })
        {
            var step = await group.Advance(start, ReplayMove.Candle, stop: Stop);
            Assert.Equal(3, step.Cursor!.Position.Record);
            Assert.Equal(start + S15, step.Clock);
            Assert.Equal(7, step.Charts[1].Candles[0].Volume);
        }
    }
}
