using System.Collections.Immutable;
using TauTick.Adapters.Databento;
using TauTick.MarketData;

namespace TauTick.Desktop.Workspace;

internal enum PlaybackState { Preparing, Playing, Paused, Stopped, Ended, Failed }

internal sealed record ReplayFrame(PlaybackState State, DateTimeOffset Clock, ReplayPosition? Cursor,
    DepthStatus Depth, BookLevel? Bid, BookLevel? Ask, BarDataset? Dataset, IReadOnlyList<TimeBarInterval>? Intervals = null, string? Error = null, FootprintSeries? Footprints = null)
{
    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
    internal static string LocalClock(DateTimeOffset utc)
    {
        var ny = TimeZoneInfo.ConvertTime(utc, NewYork);
        return $"{ny:yyyy-MM-dd HH:mm:ss.fff} {(NewYork.IsDaylightSavingTime(ny) ? "EDT" : "EST")}";
    }
}

/// <summary>One forward reader per selection. The worker may decode one private event ahead.
/// Its book and changed candles become observable together, only once exchange time is due.</summary>
internal sealed class ChartReplay : IDisposable
{
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly WorkspaceSource source;
    private readonly RecordedInterval range;
    private readonly TimeProvider time;
    private TimeBarInterval[] intervals = [];
    private PriceLevels[] levels = [];
    private bool pricesChanged;
    private ReplayFrame frame;
    private long started;
    private TimeSpan elapsed;
    private bool dirty;
    private bool disposed;
    internal ReplayFrame? Prepared { get { lock (gate) return prepared; } }
    private ReplayFrame? prepared;
    internal Task Completion { get; }

    internal ChartReplay(WorkspaceSource source, string path, RecordedInterval range, TimeProvider? time = null)
    {
        this.source = source;
        this.range = range;
        this.time = time ?? TimeProvider.System;
        frame = new(PlaybackState.Preparing, range.StartUtc, null, DepthStatus.MissingInitialization, null, null, null);
        Completion = Task.Run(() => Run(path));
    }

    private async Task Run(string path)
    {
        var token = lifetime.Token;
        try
        {
            using var wake = time.CreateTimer(_ => { lock (gate) Monitor.PulseAll(gate); },
                null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            await using var snapshot = CsvInputSnapshot.CreateTemporaryFile();
            await CsvInputSnapshot.CopyVerifiedRecordingAsync(path, range.Revision, snapshot, token).ConfigureAwait(false);
            using var session = MarketDataSession.ForChartReplay(new DatabentoMboReader(snapshot, source.Instrument.Symbol,
                cancellation: token, instrumentId: range.InstrumentId), source.Timeframe, source.Day!.StartUtc);
            var replay = new IntervalReplay(session, range, token);
            var firstBar = source.Intervals[0].StartUtc;
            var width = source.Timeframe.Width();
            var from = checked((ulong)(firstBar - DateTimeOffset.UnixEpoch).Ticks * 100);
            var to = checked((ulong)(range.EndUtc - DateTimeOffset.UnixEpoch).Ticks * 100);
            var widthNanos = (ulong)width.Ticks * 100;
            intervals = new TimeBarInterval[(int)(((range.EndUtc - firstBar).Ticks + width.Ticks - 1) / width.Ticks)];
            levels = new PriceLevels[intervals.Length];
            for (int i = 0; i < intervals.Length; i++)
            {
                intervals[i] = session.ReadCursorBar(firstBar + i * width);
                levels[i] = session.ReadCursorLevels(intervals[i].StartUtc);
            }
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                dirty = pricesChanged = true;
                frame = frame with { Cursor = session.LastComplete, Bid = session.BestBid, Ask = session.BestAsk, Depth = session.Status };
                prepared = Snapshot() with { State = PlaybackState.Stopped };
                started = time.GetTimestamp();
                frame = frame with { State = PlaybackState.Playing };
            }
            while (!replay.Ended)
            {
                token.ThrowIfCancellationRequested();
                replay.Step();
                // Exchange time has nanosecond precision. A fractional playback tick is due on the next tick.
                var due = session.ExchangeWatermark is { } nanos
                    ? DateTimeOffset.UnixEpoch.AddTicks((long)(nanos / 100) + (nanos % 100 == 0 ? 0 : 1)) : range.StartUtc;
                lock (gate)
                {
                    WaitUntil(due, wake, token);
                    var changes = session.CursorBarChanges;
                    ulong first = Math.Max(from, changes.Start), end = Math.Min(to, changes.End);
                    if (first < end)
                    {
                        int last = (int)((end - 1 - from) / widthNanos);
                        for (int i = (int)((first - from) / widthNanos); i <= last; i++)
                        {
                            var prior = intervals[i];
                            var next = session.ReadCursorBar(prior.StartUtc);
                            if (prior == next) continue;
                            intervals[i] = next;
                            levels[i] = session.ReadCursorLevels(prior.StartUtc);
                            dirty = true;
                            pricesChanged |= prior.Values != next.Values;
                        }
                    }
                    cursor = session.LastComplete;
                    bid = session.BestBid;
                    ask = session.BestAsk;
                    depth = session.Status;
                    hasEvent = true;
                }
            }
            lock (gate)
            {
                WaitUntil(range.EndUtc, wake, token);
                frame = Snapshot() with { State = PlaybackState.Ended, Clock = range.EndUtc };
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            lock (gate) frame = Snapshot() with { State = PlaybackState.Failed,
                Error = ex is InvalidDataException ? ex.Message : "Could not read the recording for replay." };
        }
    }

    // Committed worker values; building an immutable chart dataset is limited to presentation reads.
    private ReplayPosition? cursor;
    private BookLevel? bid, ask;
    private DepthStatus depth;
    private bool hasEvent;

    private TimeSpan Elapsed => elapsed + (frame.State == PlaybackState.Playing ? time.GetElapsedTime(started) : TimeSpan.Zero);

    private void WaitUntil(DateTimeOffset due, ITimer wake, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (frame.State == PlaybackState.Paused) { Monitor.Wait(gate); continue; }
            var remaining = due - range.StartUtc - Elapsed;
            if (remaining <= TimeSpan.Zero) return;
            wake.Change(TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds)), Timeout.InfiniteTimeSpan);
            Monitor.Wait(gate);
        }
    }

    internal ReplayFrame Snapshot()
    {
        lock (gate)
        {
            if (dirty)
            {
                frame = frame with { Intervals = Array.AsReadOnly((TimeBarInterval[])intervals.Clone()) };
                if (pricesChanged)
                {
                    var priced = intervals.Select(i => i.Values).OfType<Bar>().ToArray();
                    frame = frame with { Dataset = priced.Length == 0 ? null : new(source.Instrument, source.Source, priced) };
                    frame = frame with { Footprints = new(source.Day!.Revision, source.Instrument.Symbol,
                        source.Day.InstrumentId, intervals[0].StartUtc, source.Timeframe.Width(), hasEvent ? cursor : frame.Cursor,
                        levels.ToImmutableArray()) };
                    pricesChanged = false;
                }
                dirty = false;
            }
            if (hasEvent) frame = frame with { Cursor = cursor, Bid = bid, Ask = ask, Depth = depth };
            if (frame.Footprints is { } detail && detail.AsOf != frame.Cursor)
                frame = frame with { Footprints = detail.WithCursor(frame.Cursor) };
            if (frame.State == PlaybackState.Playing)
                frame = frame with { Clock = range.StartUtc + TimeSpan.FromTicks(Math.Min((range.EndUtc - range.StartUtc).Ticks, Elapsed.Ticks)) };
            return frame;
        }
    }

    internal void Pause()
    {
        lock (gate)
        {
            if (frame.State != PlaybackState.Playing) return;
            elapsed = Elapsed;
            frame = frame with { State = PlaybackState.Paused, Clock = range.StartUtc +
                TimeSpan.FromTicks(Math.Min((range.EndUtc - range.StartUtc).Ticks, elapsed.Ticks)) };
            Monitor.PulseAll(gate);
        }
    }

    internal void Resume()
    {
        lock (gate)
        {
            if (frame.State != PlaybackState.Paused) return;
            started = time.GetTimestamp();
            frame = frame with { State = PlaybackState.Playing };
            Monitor.PulseAll(gate);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            lifetime.Cancel();
            Monitor.PulseAll(gate);
        }
        _ = Completion.ContinueWith(_ => lifetime.Dispose(), TaskScheduler.Default);
    }
}
