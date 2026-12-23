using System.Threading.Channels;
using TauTick.Adapters.Databento;
using TauTick.MarketData;

namespace TauTick.Runtime;

public enum ReplayMove { Clock, Event, Trade, Candle }

public sealed record ReplayPlan(ResearchInput Input, DateTimeOffset Start, DateTimeOffset End,
    TimeSpan[] Widths, int ReadAhead = 0, long RowNanos = 0, int Speed = 1)
{
    internal ReplayPlan InUtc() => this with { Start = Start.ToUniversalTime(), End = End.ToUniversalTime() };
}

/// <summary>One serialized consumer per group. Construct a candidate group for a reverse or
/// exact seek. Replace the old group only after the new frame is accepted.</summary>
public sealed class ReplayGroup : IDisposable
{
    private enum ReaderStatus { Ready, Advancing, Closed }
    private ReaderStatus status;
    private readonly ReplayPlan plan;
    private readonly ResearchReplay? state;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Channel<RecordingUpdate>? buffer;
    private readonly Task? producer;
    private bool staged;
    private bool exhausted;
    private DateTimeOffset clock;
    private static int reserved;
    private int capacity;
    public const int MaximumRecords = 65536;
    // Leave room for an independent seek candidate while one maximum-size reader is paused.
    private const int SharedLimit = 2 * MaximumRecords;
    public int Capacity => capacity;
    public int Speed => plan.Speed;

    public ReplayGroup(ReplayPlan plan)
    {
        plan = plan.InUtc();
        if (plan.Start >= plan.End || plan.Widths.Length == 0 || plan.ReadAhead is < 0 or > MaximumRecords)
            throw new ArgumentException("Invalid replay interval, chart widths or read-ahead.");
        this.plan = plan;
        clock = plan.Start;
        if (plan.Input.Source is not { } source) return;
        state = new(source, plan.Start, plan.End, plan.Widths, plan.RowNanos);
        int requested = plan.ReadAhead == 0 ? Math.Clamp(plan.Speed, 1, 16) * 1024 : plan.ReadAhead;
        int used;
        do
        {
            used = Volatile.Read(ref reserved);
            capacity = Math.Min(SharedLimit - used, requested);
            if (capacity <= 0) throw new InvalidOperationException("Replay buffer full. Reduce read-ahead or close another group.");
        } while (Interlocked.CompareExchange(ref reserved, used + capacity, used) != used);
        buffer = Channel.CreateBounded<RecordingUpdate>(new BoundedChannelOptions(capacity)
            { SingleWriter = true, SingleReader = true });
        producer = Task.Run(() => Produce(source, lifetime.Token));
    }

    private async Task Produce(HistorySource source, CancellationToken stop)
    {
        try
        {
            ulong end = HistoryProjection.Nanos(plan.End);
            // Until the first completion following a gap the exact cursor can still be
            // in a previous run, even with no visible lead-in.
            foreach (var item in ResearchInputs.Read(source, null, plan.End, stop))
            {
                await buffer!.Writer.WriteAsync(item, stop);
                if (HistoryProjection.ExchangeClock(item.Update.Position) >= end) break;
            }
            buffer!.Writer.TryComplete();
        }
        catch (Exception e) { buffer!.Writer.TryComplete(e); }
    }

    private async ValueTask<bool> Stage(CancellationToken stop)
    {
        if (staged || exhausted) return staged;
        var reader = buffer!.Reader;
        while (await reader.WaitToReadAsync(stop).ConfigureAwait(false))
        {
            while (reader.TryRead(out var item))
            {
                stop.ThrowIfCancellationRequested();
                bool boundary = state!.Stage(item);
                if (state.NextTime >= HistoryProjection.Nanos(plan.End))
                {
                    exhausted = true;
                    return false;
                }
                if (boundary) return staged = true;
            }
        }
        state!.CheckEnd();
        exhausted = true;
        return false;
    }

    /// <summary>Wait for each advance before issuing the next. If an MBO read fails or is
    /// canceled after it starts, this reader closes. Rebuild a new group at the last
    /// accepted frame's clock, cursor and notice before resuming.</summary>
    public async Task<ResearchFrame> Advance(DateTimeOffset target, ReplayMove move = ReplayMove.Clock,
        EventAddress? exact = null, EventAddress? notice = null, CancellationToken stop = default)
    {
        var prior = Interlocked.CompareExchange(ref status, ReaderStatus.Advancing, ReaderStatus.Ready);
        ObjectDisposedException.ThrowIf(prior == ReaderStatus.Closed, this);
        if (prior == ReaderStatus.Advancing)
            throw new InvalidOperationException("Wait for the current replay advance to finish.");

        bool consuming = false;
        try
        {
            stop.ThrowIfCancellationRequested();
            target = target.ToUniversalTime();
            if (target < clock || target > plan.End) throw new ArgumentOutOfRangeException(nameof(target));
            consuming = state != null;
            var frame = await ReadFrame(target, move, exact, notice, stop).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(status == ReaderStatus.Closed, this);
            clock = frame.Clock;
            return frame;
        }
        catch when (consuming)
        {
            // Staging consumes the channel and commits mutate the book and candles.
            // Neither can be rewound by retaining the old clock.
            Dispose();
            throw;
        }
        finally
        {
            Interlocked.CompareExchange(ref status, ReaderStatus.Ready, ReaderStatus.Advancing);
        }
    }

    private async Task<ResearchFrame> ReadFrame(DateTimeOffset target, ReplayMove move,
        EventAddress? exact, EventAddress? notice, CancellationToken stop)
    {
        if (move == ReplayMove.Candle)
        {
            long width = plan.Widths[0].Ticks;
            // Floor the exact observation to the grid. A stepped or restored
            // event can still be in the candle just before the displayed clock.
            var position = state == null ? clock : HistoryWorkspace.Utc(state.ObservationNanoseconds(clock));
            // A warmup publication can round up to Start from the preceding candle.
            if (position < plan.Start) position = plan.Start;
            target = new(Math.Min(plan.End.UtcTicks, (position.UtcTicks / width + 1) * width), TimeSpan.Zero);
        }

        bool restoring = exact != null || notice != null;
        if (plan.Input.Minutes is { } minutes)
        {
            if (move is ReplayMove.Trade or ReplayMove.Event || restoring)
                throw new InvalidOperationException("Candle-only replay has no intrabar events.");
            var series = plan.Widths.Select(w => new ReplaySeries(w,
                ResearchBars.Candles(minutes, plan.Start, plan.End, w, target, stop), [])).ToArray();
            return new(target, null, null, null, series, target >= plan.End, false);
        }

        ulong start = HistoryProjection.Nanos(plan.Start);
        ulong limit = HistoryProjection.Nanos(target);
        bool stepping = move != ReplayMove.Clock || restoring;
        while (await Stage(stop).ConfigureAwait(false))
        {
            ulong time = state!.NextTime;
            if (!stepping && time > limit) break;
            // An exact notice belongs after its saved completion and before
            // the next one, even when both completions have the same clock.
            if (notice != null && state.Cursor == exact && (!state.NextIsNotice || time > limit))
                throw new InvalidDataException("Saved channel gap does not match the verified recording.");
            bool isNotice = state.NextIsNotice;
            state.Commit();
            staged = false;
            // Warmup builds the opening state. Only an exact restore can stop on
            // a publication before Start, even if its display clock rounds up.
            if (!stepping || (!restoring && time < start)) continue;
            if (restoring)
            {
                if (state.Cursor != exact || state.NoticeAt(limit) != notice) continue;
            }
            else if (move != ReplayMove.Event && (isNotice || (move == ReplayMove.Trade ? !state.HasTrade : time < limit)))
                continue;
            // A saved clock may lie in a quiet span or a gap after this exact publication.
            var eligible = HistoryWorkspace.EligibleAt(time);
            var requested = restoring ? target : clock;
            var position = requested > eligible ? requested : eligible;
            // A rounded end clock may still have another event or notice.
            bool finished = position == plan.End && !await Stage(stop).ConfigureAwait(false);
            return state.Snapshot(position, finished);
        }
        if (notice != null)
            throw new InvalidDataException("Saved channel gap does not match the verified recording.");
        if (exact != null) throw new InvalidDataException("Saved event not found within this replay interval.");
        var destination = stepping ? plan.End : target;
        return state!.Snapshot(destination, destination == plan.End);
    }

    public static IReadOnlyList<LiquidityColumn> Heatmap(ResearchInput input, DateTimeOffset start,
        DateTimeOffset end, CancellationToken stop)
    {
        var source = input.Source ?? throw new InvalidOperationException("MBO data unavailable for this interval.");
        start = start.ToUniversalTime();
        end = end.ToUniversalTime();
        var state = new ResearchReplay(source, start, end, [], 0);
        var interval = TimeSpan.FromTicks(Math.Max(TimeSpan.TicksPerSecond, (end - start).Ticks / 2048));
        return state.Heatmap(ResearchInputs.Read(source, start, end, stop), start, end, interval, stop).ToArray();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref status, ReaderStatus.Closed) == ReaderStatus.Closed) return;
        lifetime.Cancel();
        if (producer != null)
        {
            // Cancellation releases a producer blocked on a full channel.
            _ = producer.ContinueWith(_ => lifetime.Dispose(), TaskScheduler.Default);
            Interlocked.Add(ref reserved, -Interlocked.Exchange(ref capacity, 0));
        }
        else lifetime.Dispose();
    }
}
