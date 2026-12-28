using TauTick.Adapters.Databento.Tests;
using TauTick.MarketData;
using TauTick.Runtime;

namespace TauTick.Desktop.Tests;

public sealed partial class ResearchWorkspaceTests
{
    // The single recording is open before the first frame returns. The next
    // origin lookup is made by the consumer committing the staged trade.
    private sealed class ObservedSegments(IReadOnlyList<HistorySegment> items) : IReadOnlyList<HistorySegment>
    {
        public Action? OnNextRead { get; set; }
        public int Count => items.Count;
        public HistorySegment this[int index]
        {
            get
            {
                var action = OnNextRead;
                OnNextRead = null;
                action?.Invoke();
                return items[index];
            }
        }
        public IEnumerator<HistorySegment> GetEnumerator() => items.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private async Task<(ReplayPlan Plan, ObservedSegments Segments)> InterruptibleReplay()
    {
        ulong t = HistoryProjection.Nanos(Edge);
        using var file = new SyntheticMboFile(t, true, t + HistoryProjection.Minute, Symbol);
        file.Row('R', eventTime: t, receiveTime: t);
        for (ulong i = 1; i <= 8; i++)
        {
            ulong time = t + i * 100_000;
            file.Row('T', 'A', price: 99, size: 1, eventTime: time, receiveTime: time);
        }
        var input = (await SingleRecording(file)).Input;
        var source = input.Source!;
        var segments = new ObservedSegments(source.Segments);
        return (new(input with { Source = source with { Segments = segments } }, Edge, Edge + M1, [S15, M1], 1), segments);
    }

    [Theory]
    [InlineData(ReplayMove.Clock)]
    [InlineData(ReplayMove.Event)]
    public async Task InterruptedAdvanceCannotExposeFutureTradesOnRetry(ReplayMove move)
    {
        var (plan, segments) = await InterruptibleReplay();
        using var replay = new ReplayGroup(plan);
        var accepted = await replay.Advance(Edge, stop: Stop);
        Assert.Equal(1, accepted.Cursor!.Position.Record);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        segments.OnNextRead = cancel.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => replay.Advance(plan.End, move, stop: cancel.Token));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => replay.Advance(accepted.Clock, stop: Stop));
        Assert.Equal(0, replay.Capacity);
        Assert.Null(accepted.Latest);
        Assert.All(accepted.Charts, c => Assert.Null(c.Candles[0].Values));

        using var rebuilt = new ReplayGroup(plan);
        var restored = await rebuilt.Advance(accepted.Clock, exact: accepted.Cursor, notice: accepted.Notice, stop: Stop);
        Assert.Equal(accepted.Cursor, restored.Cursor);
        Assert.Null(restored.Latest);
        Assert.All(restored.Charts, c => Assert.Null(c.Candles[0].Values));
        var next = await rebuilt.Advance(restored.Clock, ReplayMove.Event, stop: Stop);
        Assert.Equal(2, next.Cursor!.Position.Record);
        Assert.All(next.Charts, c => Assert.Equal(1, c.Candles[0].Volume));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedExactSeekClosesReaderAndReconstructionRestoresTheAcceptedTie(bool wrongNotice)
    {
        RegisterPair();
        var plan = new ReplayPlan((await View()).Input, Edge - M1, Edge + M1, [M1, S15], 1, 1);
        using var replay = new ReplayGroup(plan);
        await replay.Advance(Edge.AddSeconds(-1), stop: Stop);
        var first = await replay.Advance(Edge, ReplayMove.Event, stop: Stop);
        Assert.Equal(1, first.Cursor!.Position.Record);
        using var baseline = new ReplayGroup(plan);
        var second = await baseline.Advance(Edge, stop: Stop);
        Assert.Equal(3, second.Cursor!.Position.Record);
        Assert.Equal(first.Clock, second.Clock);

        var target = wrongNotice ? second.Cursor : second.Cursor with { Segment = 99 };
        await Assert.ThrowsAsync<InvalidDataException>(() => replay.Advance(Edge, exact: target,
            notice: wrongNotice ? second.Cursor : null, stop: Stop));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => replay.Advance(first.Clock, stop: Stop));
        Assert.Equal(0, replay.Capacity);

        using var rebuilt = new ReplayGroup(plan);
        var restored = await rebuilt.Advance(first.Clock, exact: first.Cursor, notice: first.Notice, stop: Stop);
        Assert.Equal(first.Cursor, restored.Cursor);
        Assert.Equal(8, restored.Depth!.Bids.Single().Quantity);
        Assert.Null(restored.Charts[0].Candles[1].Values);
        var next = await rebuilt.Advance(restored.Clock, ReplayMove.Event, stop: Stop);
        Assert.Equal(second.Cursor, next.Cursor);
        Assert.Equal(3, next.Depth!.Bids.Single().Quantity);
        Assert.Equal(second.Charts[1].Candles, next.Charts[1].Candles);
    }

    [Fact]
    public async Task PreflightAndOverlappingRequestsDoNotDisturbTheActiveAdvance()
    {
        var (plan, segments) = await InterruptibleReplay();
        using var replay = new ReplayGroup(plan);
        await replay.Advance(Edge, stop: Stop);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => replay.Advance(plan.End, stop: new(true)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => replay.Advance(plan.End.AddTicks(1), stop: Stop));
        Task<ResearchFrame>? overlap = null;
        segments.OnNextRead = () => overlap = replay.Advance(Edge, stop: Stop);
        var next = await replay.Advance(Edge, ReplayMove.Event, stop: Stop);
        Assert.NotNull(overlap);
        await Assert.ThrowsAsync<InvalidOperationException>(() => overlap);
        Assert.Equal(2, next.Cursor!.Position.Record);
        Assert.Equal(3, (await replay.Advance(next.Clock, ReplayMove.Event, stop: Stop)).Cursor!.Position.Record);
        Assert.Equal(1, replay.Capacity);
    }
}
