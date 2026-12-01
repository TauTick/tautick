using System.Collections.Immutable;
using TauTick.Adapters.Databento;
using TauTick.MarketData;

namespace TauTick.Desktop.Workspace;

internal enum PlaybackState { Preparing, Playing, Paused, Stopped, Ended, Failed }

internal sealed record ReplayFrame(PlaybackState State, DateTimeOffset Clock, ReplayPosition? Cursor,
    DepthStatus Depth, BookLevel? Bid, BookLevel? Ask, BarDataset? Dataset, IReadOnlyList<TimeBarInterval>? Intervals = null, string? Error = null, FootprintSeries? Footprints = null, Guid Generation = default, string? Revision = null)
{
    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
    internal static string LocalClock(DateTimeOffset utc)
    {
        var ny = TimeZoneInfo.ConvertTime(utc, NewYork);
        return $"{ny:yyyy-MM-dd HH:mm:ss.fff} {(NewYork.IsDaylightSavingTime(ny) ? "EDT" : "EST")}";
    }
}

/// <summary>One verified snapshot, reader, book and clock. Decoded lookahead stays private.
/// All timeframe projections are committed under the same lock at complete-event boundaries.</summary>
internal sealed class ChartReplay : IDisposable
{
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly WorkspaceSource source;
    private readonly RecordedInterval range;
    private readonly TimeProvider time;
    private readonly Dictionary<ChartTimeframe, Projection> views;
    private Dictionary<ChartTimeframe, ReplayFrame>? opening;
    private ReplayFrame state;
    private long started;
    private TimeSpan elapsed;
    private bool step, disposed, initialized;
    internal Guid Generation { get; } = Guid.NewGuid();
    internal Task Completion { get; }
    internal Task Ready => ready.Task;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal IReadOnlyDictionary<ChartTimeframe, ReplayFrame>? PreparedAll { get { lock (gate) return opening; } }
    internal ReplayFrame? Prepared { get { lock (gate) return opening?.GetValueOrDefault(source.Timeframe); } }

    internal ChartReplay(WorkspaceSource source, string path, RecordedInterval range, TimeProvider? time = null,
        bool autoPlay = true, DateTimeOffset? seek = null, long? exactRecord = null)
    {
        this.source = source; this.range = range; this.time = time ?? TimeProvider.System;
        views = ChartTimeframes.Choices.ToDictionary(t => t, t => new Projection(source.WithTimeframe(t), range));
        state = new(PlaybackState.Preparing, range.StartUtc, null, DepthStatus.MissingInitialization, null, null, null, Generation: Generation, Revision: range.Revision);
        Completion = Task.Run(() => Run(path, autoPlay, seek, exactRecord));
    }

    private async Task Run(string path, bool autoPlay, DateTimeOffset? seek, long? exactRecord)
    {
        var token = lifetime.Token;
        try
        {
            using var wake = time.CreateTimer(_ => { lock (gate) Monitor.PulseAll(gate); }, null,
                Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            await using var snapshot = CsvInputSnapshot.CreateTemporaryFile();
            await CsvInputSnapshot.CopyVerifiedRecordingAsync(path, range.Revision, snapshot, token).ConfigureAwait(false);
            using var session = MarketDataSession.ForReplayGroup(new DatabentoMboReader(snapshot, source.Instrument.Symbol,
                cancellation: token, instrumentId: range.InstrumentId), source.Day!.StartUtc);
            var replay = new IntervalReplay(session, range, token);
            lock (gate)
            {
                Commit(session, true);
                opening = Frames(PlaybackState.Stopped, range.StartUtc);
            }
            var target = seek ?? range.StartUtc;
            if (target < range.StartUtc || target > range.EndUtc || exactRecord is { } record &&
                (record < range.BeforeRecord || record > range.ThroughRecord))
                throw new InvalidDataException("Saved replay position is outside the selected interval.");
            bool preparing = true;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                bool next = !replay.Ended;
                if (next) replay.Step();
                var due = session.ExchangeWatermark is { } nanos
                    ? DateTimeOffset.UnixEpoch.AddTicks((long)(nanos / 100) + (nanos % 100 == 0 ? 0 : 1)) : range.StartUtc;
                lock (gate)
                {
                    if (preparing)
                    {
                        bool include = next && (exactRecord is { } exact ? session.LastComplete!.Value.Record <= exact
                            : seek.HasValue && due <= target);
                        if (include) { Commit(session); continue; }
                        if (exactRecord is { } saved && (state.Cursor?.Record ?? 0) != saved)
                            throw new InvalidDataException("Saved cursor is not a completed event boundary.");
                        elapsed = target - range.StartUtc;
                        started = time.GetTimestamp();
                        state = state with { State = autoPlay ? PlaybackState.Playing : PlaybackState.Paused, Clock = target };
                        preparing = false;
                        ready.TrySetResult();
                    }
                    if (!next)
                    {
                        WaitUntil(range.EndUtc, wake, token);
                        state = state with { State = step ? PlaybackState.Paused : PlaybackState.Ended,
                            Clock = range.EndUtc };
                        step = false;
                        return;
                    }
                    WaitUntil(due, wake, token);
                    Commit(session);
                    if (step)
                    {
                        elapsed = (due > state.Clock ? due : state.Clock) - range.StartUtc;
                        state = state with { State = PlaybackState.Paused, Clock = range.StartUtc + elapsed };
                        step = false;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { ready.TrySetCanceled(token); }
        catch (Exception ex)
        {
            lock (gate) state = state with { State = PlaybackState.Failed,
                Error = ex is InvalidDataException ? ex.Message : "Could not read the recording for replay." };
            ready.TrySetException(ex);
        }
    }

    private void Commit(MarketDataSession session, bool all = false)
    {
        foreach (var view in views.Values) view.Update(session, all);
        initialized = true;
        state = state with { Cursor = session.LastComplete, Bid = session.BestBid, Ask = session.BestAsk, Depth = session.Status };
    }
    private TimeSpan Elapsed => elapsed + (state.State == PlaybackState.Playing ? time.GetElapsedTime(started) : TimeSpan.Zero);
    private void WaitUntil(DateTimeOffset due, ITimer wake, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (step) return;
            if (state.State != PlaybackState.Playing) { Monitor.Wait(gate); continue; }
            var remaining = due - range.StartUtc - Elapsed;
            if (remaining <= TimeSpan.Zero) return;
            wake.Change(TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds)), Timeout.InfiniteTimeSpan);
            Monitor.Wait(gate);
        }
    }
    private Dictionary<ChartTimeframe, ReplayFrame> Frames(PlaybackState status, DateTimeOffset clock) =>
        views.ToDictionary(p => p.Key, p => p.Value.Frame(state with { State = status, Clock = clock }));
    internal IReadOnlyDictionary<ChartTimeframe, ReplayFrame> SnapshotAll()
    {
        lock (gate)
        {
            if (!initialized || state.State == PlaybackState.Preparing) return views.ToDictionary(p => p.Key, _ => state);
            var clock = state.State == PlaybackState.Playing ? range.StartUtc + TimeSpan.FromTicks(
                Math.Min((range.EndUtc - range.StartUtc).Ticks, Elapsed.Ticks)) : state.Clock;
            return Frames(state.State, clock);
        }
    }
    internal ReplayFrame Snapshot() => SnapshotAll()[source.Timeframe];
    internal void Pause()
    {
        lock (gate)
        {
            if (state.State != PlaybackState.Playing) return;
            elapsed = TimeSpan.FromTicks(Math.Min((range.EndUtc - range.StartUtc).Ticks, Elapsed.Ticks));
            state = state with { State = PlaybackState.Paused, Clock = range.StartUtc + elapsed };
            Monitor.PulseAll(gate);
        }
    }
    internal void Resume()
    {
        lock (gate)
        {
            if (state.State is not (PlaybackState.Paused or PlaybackState.Stopped) || Completion.IsCompleted) return;
            started = time.GetTimestamp(); state = state with { State = PlaybackState.Playing };
            Monitor.PulseAll(gate);
        }
    }
    internal void MarkStopped() { lock (gate) state = state with { State = PlaybackState.Stopped }; }
    internal void Step()
    {
        Pause();
        lock (gate)
        {
            if (state.State is not (PlaybackState.Paused or PlaybackState.Stopped) || Completion.IsCompleted) return;
            step = true; Monitor.PulseAll(gate);
        }
    }
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true; lifetime.Cancel(); Monitor.PulseAll(gate);
        }
        _ = Completion.ContinueWith(_ => lifetime.Dispose(), TaskScheduler.Default);
    }

    private sealed class Projection
    {
        private readonly WorkspaceSource source;
        private readonly TimeBarInterval[] bars;
        private readonly PriceLevels[] levels;
        private ReplayFrame? cached;
        private bool dirty = true;
        internal Projection(WorkspaceSource source, RecordedInterval range)
        {
            this.source = source;
            var width = source.Timeframe.Width();
            // Allocate by interval count, preserving the member's original UTC alignment.
            bars = new TimeBarInterval[(int)(((range.EndUtc - source.Intervals[0].StartUtc).Ticks + width.Ticks - 1) / width.Ticks)];
            levels = new PriceLevels[bars.Length];
        }
        internal void Update(MarketDataSession session, bool all)
        {
            var width = source.Timeframe.Width();
            var changes = session.CursorChanges(source.Timeframe);
            var first = source.Intervals[0].StartUtc;
            ulong origin = checked((ulong)(first - DateTimeOffset.UnixEpoch).Ticks * 100);
            ulong widthNanos = (ulong)width.Ticks * 100;
            int begin = all ? 0 : (int)((Math.Max(origin, changes.Start) - origin) / widthNanos);
            int end = all ? bars.Length : changes.End <= origin ? 0 : (int)Math.Min((ulong)bars.Length,
                (changes.End - origin + widthNanos - 1) / widthNanos);
            for (int i = begin; i < end; i++)
            {
                var start = first + i * width;
                ulong nanos = checked((ulong)(start - DateTimeOffset.UnixEpoch).Ticks * 100);
                if (!all && (nanos >= changes.End || nanos + (ulong)width.Ticks * 100 <= changes.Start)) continue;
                var bar = session.ReadCursorBar(source.Timeframe, start);
                if (all || bars[i] != bar)
                {
                    bars[i] = bar; levels[i] = session.ReadCursorLevels(source.Timeframe, start); dirty = true;
                }
            }
        }
        internal ReplayFrame Frame(ReplayFrame state)
        {
            if (dirty || cached is null)
            {
                var priced = bars.Select(b => b.Values).OfType<Bar>().ToArray();
                cached = state with { Intervals = Array.AsReadOnly((TimeBarInterval[])bars.Clone()),
                    Dataset = priced.Length == 0 ? null : new(source.Instrument, source.Source, priced),
                    Footprints = new(source.Day!.Revision, source.Instrument.Symbol, source.Day.InstrumentId,
                        bars[0].StartUtc, source.Timeframe.Width(), state.Cursor, levels.ToImmutableArray()) };
                dirty = false;
            }
            if (cached.Footprints!.AsOf != state.Cursor) cached = cached with { Footprints = cached.Footprints.WithCursor(state.Cursor) };
            return state with { Dataset = cached.Dataset, Intervals = cached.Intervals, Footprints = cached.Footprints };
        }
    }
}
