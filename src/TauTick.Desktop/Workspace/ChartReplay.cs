using System.Collections.Immutable;
using TauTick.Adapters.Databento;
using TauTick.MarketData;
using TauTick.Studies;

namespace TauTick.Desktop.Workspace;

internal enum PlaybackState { Preparing, Stepping, Playing, Paused, Stopped, Ended, Failed }

internal sealed record ReplayFrame(PlaybackState State, DateTimeOffset Clock, ReplayPosition? Cursor,
    DepthStatus Depth, BookLevel? Bid, BookLevel? Ask, BarDataset? Dataset, IReadOnlyList<TimeBarInterval>? Intervals = null, string? Error = null, FootprintSeries? Footprints = null, Guid Generation = default, string? Revision = null)
{
    internal ImmutableDictionary<VwapSettings, ReplayVwapValue> Vwaps { get; init; } =
        ImmutableDictionary<VwapSettings, ReplayVwapValue>.Empty;
    internal ImmutableDictionary<long, ReplayPriceHistory> Prices { get; init; } = ImmutableDictionary<long, ReplayPriceHistory>.Empty;
    internal string? PriceError { get; init; }
    internal bool ShowOverview { get; init; }
    internal static ReplayFrame PreparingAt(DateTimeOffset clock) =>
        new(PlaybackState.Preparing, clock, null, DepthStatus.MissingInitialization, null, null, null);
    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
    internal static string LocalClock(DateTimeOffset utc, bool compact = false)
    {
        var ny = TimeZoneInfo.ConvertTime(utc, NewYork);
        var zone = NewYork.IsDaylightSavingTime(ny) ? "EDT" : "EST";
        return compact ? $"{ny:HH:mm:ss} {zone}" : $"{ny:yyyy-MM-dd HH:mm:ss.fff} {zone}";
    }
}

/// <summary>One verified snapshot, reader, book and clock. Decoded lookahead stays private.
/// All timeframe projections are committed under the same lock at complete-event boundaries.</summary>
internal sealed partial class ChartReplay : IDisposable
{
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly WorkspaceSource source;
    private readonly RecordedInterval range;
    private readonly TimeProvider time;
    private Dictionary<ChartTimeframe, Projection> views = [];
    private ImmutableDictionary<ChartTimeframe, ImmutableHashSet<VwapSettings>> studySettings;
    private Task? configuringStudies;
    internal Task StudyConfiguration { get { lock (gate) return configuringStudies ?? Task.CompletedTask; } }
    private Dictionary<ChartTimeframe, ReplayFrame>? opening;
    private ReplayFrame state;
    private long started;
    private TimeSpan elapsed;
    private TaskCompletionSource? step;
    private bool disposed, initialized;
    // The timer samples continuous playback. Terminal states also wake an idle view.
    internal event Action<ChartReplay>? FrameAvailable;
    internal Guid Generation { get; } = Guid.NewGuid();
    internal Task Completion { get; }
    internal Task Ready => ready.Task;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal IReadOnlyDictionary<ChartTimeframe, ReplayFrame>? PreparedAll { get { lock (gate) return opening; } }
    internal ReplayFrame? Prepared { get { lock (gate) return opening?.GetValueOrDefault(source.Timeframe); } }
    private bool HasNextStep => !disposed && step is null && state.State is (PlaybackState.Playing or PlaybackState.Paused) &&
        (state.Cursor?.Record ?? 0) < range.ThroughRecord;
    internal bool CanStep { get { lock (gate) return HasNextStep; } }

    internal ChartReplay(WorkspaceSource source, string path, RecordedInterval range, TimeProvider? time = null,
        bool autoPlay = true, DateTimeOffset? seek = null, long? exactRecord = null)
        : this(source, [path], range, time, autoPlay, seek, exactRecord) { }

    internal ChartReplay(WorkspaceSource source, IReadOnlyList<string> paths, RecordedInterval range, TimeProvider? time = null,
        bool autoPlay = true, DateTimeOffset? seek = null, long? exactRecord = null,
        ImmutableDictionary<ChartTimeframe, ImmutableHashSet<VwapSettings>>? studies = null,
        ImmutableHashSet<long>? prices = null, bool verifyRange = false)
    {
        this.source = source; this.range = range; this.time = time ?? TimeProvider.System;
        studySettings = studies ?? ImmutableDictionary<ChartTimeframe, ImmutableHashSet<VwapSettings>>.Empty;
        requestedPrices = prices ?? ImmutableHashSet<long>.Empty;
        state = ReplayFrame.PreparingAt(range.StartUtc) with { Generation = Generation, Revision = range.Revision };
        Completion = Task.Run(() => Run(paths, autoPlay, seek, exactRecord, verifyRange));
    }

    private async Task Run(IReadOnlyList<string> paths, bool autoPlay, DateTimeOffset? seek, long? exactRecord,
        bool verifyRange)
    {
        var token = lifetime.Token;
        try
        {
            if (verifyRange)
            {
                source.Day!.PrepareBoundaries(token);
                if (source.Day.SelectRange(range.StartUtc, range.EndUtc) != range)
                    throw new InvalidDataException("Saved replay boundaries differ from the recording. Select the range again.");
            }
            using var wake = time.CreateTimer(_ => { lock (gate) Monitor.PulseAll(gate); }, null,
                Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            var snapshot = priceSource = CsvInputSnapshot.CreateTemporaryFile();
            await CsvInputSnapshot.CopyVerifiedRecordingAsync(paths, range.Revision, snapshot, token).ConfigureAwait(false);
            await snapshot.FlushAsync(token).ConfigureAwait(false);
            using var input = new ReplaySnapshotReader(snapshot.SafeFileHandle);
            using var session = MarketDataSession.ForReplayGroup(new DatabentoMboReader(input, source.Instrument.Symbol,
                cancellation: token, instrumentId: range.InstrumentId), source.Day!.StartUtc);
            var replay = new IntervalReplay(session, range, token);
            var executions = new EventExecutions();
            session.TradePublished += executions.Add;
            if (EligibleAt(session, range) > range.StartUtc)
                throw new InvalidDataException("The opening event is ahead of the selected interval's clock.");
            views = ChartTimeframes.Choices.ToDictionary(t => t, t => new Projection(source.WithTimeframe(t), range));
            lock (gate)
            {
                state = state with { Prices = SeedPrices(requestedPrices, session) };
                Commit(session, executions, range.StartUtc, true);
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
                if (next) { executions.Clear(); replay.Step(); }
                var due = EligibleAt(session, range);
                lock (gate)
                {
                    decodedWork = (session.RecordsRead, session.AppliedUpdates);
                    if (preparing)
                    {
                        bool include = next && (exactRecord is { } exact ? session.LastComplete!.Value.Record <= exact
                            : seek.HasValue && due <= target);
                        if (include)
                        {
                            if (due > target)
                                throw new InvalidDataException("Saved replay cursor is ahead of the playback clock.");
                            Commit(session, executions, due);
                            continue;
                        }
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
                        state = state with { State = PlaybackState.Ended, Clock = range.EndUtc };
                        break;
                    }
                    WaitUntil(due, wake, token);
                    Commit(session, executions, due);
                    if (step is not null)
                    {
                        elapsed = (due > state.Clock ? due : state.Clock) - range.StartUtc;
                        state = state with { State = PlaybackState.Paused, Clock = range.StartUtc + elapsed };
                        step.SetResult();
                        step = null;
                    }
                }
            }
            FrameAvailable?.Invoke(this);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { ready.TrySetCanceled(token); }
        catch (Exception ex)
        {
            lock (gate)
            {
                PauseClock();
                state = state with { State = PlaybackState.Failed,
                    Error = ex is InvalidDataException ? ex.Message : "Could not read the recording for replay." };
            }
            ready.TrySetException(ex);
            FrameAvailable?.Invoke(this);
        }
        finally
        {
            lock (gate) { step?.TrySetResult(); step = null; }
        }
    }

    private static DateTimeOffset EligibleAt(MarketDataSession session, RecordedInterval range) =>
        session.ExchangeWatermark is { } nanos
            ? DateTimeOffset.UnixEpoch.AddTicks((long)(nanos / 100) + (nanos % 100 == 0 ? 0 : 1)) : range.StartUtc;

    // Matching member copies use the group's verification. A differing recovery copy must be valid
    // in its own right before restore can replace it with a newer shared boundary.
    internal static string? VerifyMemberCopy(ReplaySetup setup, WorkspaceSource source, Stream snapshot, CancellationToken stop)
    {
        if (source.Day is not { } day) return null;
        try
        {
            if (setup.Selection is not null) day.PrepareBoundaries(stop);
            var range = setup.VerifySelection(day);
            if (range is null || setup.Cursor is not { } cursor) return null;
            snapshot.Position = 0;
            using var session = MarketDataSession.ForCursorInspection(new DatabentoMboReader(snapshot,
                source.Instrument.Symbol, cancellation: stop, instrumentId: day.InstrumentId));
            while ((session.LastComplete?.Record ?? 0) < cursor.Record && session.Step())
                stop.ThrowIfCancellationRequested();
            if (session.LastComplete != cursor || EligibleAt(session, range) > setup.Clock)
                return "The chart's saved replay cursor or clock does not match the recording. Its setup is retained.";
            return null;
        }
        catch (InvalidDataException ex) { return ex.Message; }
    }

    private void Commit(MarketDataSession session, EventExecutions executions, DateTimeOffset due, bool all = false)
    {
        foreach (var (timeframe, view) in views)
            view.Update(session, all, studySettings.GetValueOrDefault(timeframe, ImmutableHashSet<VwapSettings>.Empty), lifetime.Token);
        initialized = true;
        publishedWork = (session.RecordsRead, session.AppliedUpdates);
        state = state with { Cursor = session.LastComplete, Bid = session.BestBid, Ask = session.BestAsk, Depth = session.Status,
            Prices = all ? state.Prices : executions.Observe(state.Prices, session, PriceClock(due)) };
    }

    internal void ConfigureStudies(ImmutableDictionary<ChartTimeframe, ImmutableHashSet<VwapSettings>> settings)
    {
        lock (gate)
        {
            studySettings = settings;
            if (disposed || !initialized) return;
            // The UI can still be showing an older cursor. Seed any new conventions and
            // anchors at the committed cursor, even when playback is waiting or has ended.
            configuringStudies ??= Task.Run(PrepareCommittedStudies);
        }
    }
    private void PrepareCommittedStudies()
    {
        lock (gate)
        {
            try
            {
                if (disposed) return;
                foreach (var (timeframe, view) in views)
                    view.ConfigureStudies(studySettings.GetValueOrDefault(timeframe, ImmutableHashSet<VwapSettings>.Empty), lifetime.Token);
            }
            finally { configuringStudies = null; }
        }
    }
    private TimeSpan Elapsed => elapsed + (state.State == PlaybackState.Playing ? time.GetElapsedTime(started) : TimeSpan.Zero);
    private void WaitUntil(DateTimeOffset due, ITimer wake, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (step is not null) return;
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
            if (!initialized || state.State == PlaybackState.Preparing) return ChartTimeframes.Choices.ToDictionary(t => t, _ => state);
            var clock = state.State == PlaybackState.Playing ? range.StartUtc + TimeSpan.FromTicks(
                Math.Min((range.EndUtc - range.StartUtc).Ticks, Elapsed.Ticks)) : state.Clock;
            return Frames(state.State, clock);
        }
    }
    internal ReplayFrame Snapshot() => SnapshotAll()[source.Timeframe];
    internal bool Pause()
    {
        lock (gate)
        {
            PauseClock();
            Monitor.PulseAll(gate);
            return !disposed && state.State == PlaybackState.Paused;
        }
    }
    private void PauseClock()
    {
        if (state.State != PlaybackState.Playing) return;
        elapsed = TimeSpan.FromTicks(Math.Min((range.EndUtc - range.StartUtc).Ticks, Elapsed.Ticks));
        state = state with { State = PlaybackState.Paused, Clock = range.StartUtc + elapsed };
    }
    internal void Resume()
    {
        lock (gate)
        {
            if (state.State != PlaybackState.Paused || Completion.IsCompleted) return;
            started = time.GetTimestamp();
            state = state with { State = PlaybackState.Playing };
            Monitor.PulseAll(gate);
        }
    }
    internal bool TryPauseForStep()
    {
        lock (gate)
        {
            if (!HasNextStep) return false;
            PauseClock();
            return true;
        }
    }
    internal Task? RequestStep()
    {
        lock (gate)
        {
            if (!HasNextStep) return null;
            PauseClock();
            step = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Monitor.PulseAll(gate);
            return step.Task;
        }
    }
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true; FrameAvailable = null; lifetime.Cancel(); Monitor.PulseAll(gate);
            pricePreparation?.Cancel();
            _ = Task.WhenAll(Completion, PriceConfiguration).ContinueWith(_ =>
            {
                priceSource?.Dispose();
                lifetime.Dispose();
            }, TaskScheduler.Default);
        }
    }

    private sealed class Projection
    {
        private readonly WorkspaceSource source;
        private readonly TimeBarInterval[] bars;
        private readonly PriceLevels[] levels;
        private readonly List<Bar> priced = [];
        private readonly ReplayStudies studies = new();
        private static readonly IComparer<Bar> ByStart = Comparer<Bar>.Create((a, b) => a.StartUtc.CompareTo(b.StartUtc));
        private BarDataset? dataset;
        private bool pricesChanged;
        private ReplayFrame? cached;
        private bool dirty = true;
        internal Projection(WorkspaceSource source, RecordedInterval range)
        {
            this.source = source;
            var width = source.Timeframe.Width();
            // Allocate by interval count, preserving the member's original UTC alignment.
            var visibleTicks = Math.Max(0, (range.EndUtc - source.Intervals[0].StartUtc).Ticks);
            bars = new TimeBarInterval[(int)((visibleTicks + width.Ticks - 1) / width.Ticks)];
            levels = new PriceLevels[bars.Length];
        }
        internal void Update(MarketDataSession session, bool all, ImmutableHashSet<VwapSettings> requested, CancellationToken token)
        {
            var width = source.Timeframe.Width();
            var changes = session.CursorChanges(source.Timeframe);
            var first = source.Intervals[0].StartUtc;
            ulong origin = checked((ulong)(first - DateTimeOffset.UnixEpoch).Ticks * 100);
            ulong widthNanos = (ulong)width.Ticks * 100;
            int begin = all ? 0 : (int)((Math.Max(origin, changes.Start) - origin) / widthNanos);
            int end = all ? bars.Length : changes.End <= origin ? 0 : (int)Math.Min((ulong)bars.Length,
                (changes.End - origin + widthNanos - 1) / widthNanos);
            int? firstChanged = null;
            for (int i = begin; i < end; i++)
            {
                var start = first + i * width;
                ulong nanos = checked((ulong)(start - DateTimeOffset.UnixEpoch).Ticks * 100);
                if (!all && (nanos >= changes.End || nanos + (ulong)width.Ticks * 100 <= changes.Start)) continue;
                var bar = session.ReadCursorBar(source.Timeframe, start);
                if (all || bars[i] != bar)
                {
                    var previous = bars[i]?.Values;
                    if (previous != bar.Values)
                    {
                        var index = priced.BinarySearch((bar.Values ?? previous)!, ByStart);
                        if (index < 0)
                        {
                            index = ~index;
                            priced.Insert(index, bar.Values!);
                        }
                        else if (bar.Values is null) priced.RemoveAt(index);
                        else priced[index] = bar.Values;
                        firstChanged ??= index;
                        pricesChanged = true;
                    }
                    bars[i] = bar; levels[i] = session.ReadCursorLevels(source.Timeframe, start); dirty = true;
                }
            }
            studies.Update(requested, priced, firstChanged, token);
        }
        internal void ConfigureStudies(ImmutableHashSet<VwapSettings> requested, CancellationToken token) =>
            studies.Update(requested, priced, firstChanged: null, token);

        internal ReplayFrame Frame(ReplayFrame state)
        {
            if (dirty || cached is null)
            {
                if (pricesChanged)
                {
                    dataset = priced.Count == 0 ? null : new(source.Instrument, source.Source, priced);
                    pricesChanged = false;
                }
                cached = state with { Intervals = Array.AsReadOnly((TimeBarInterval[])bars.Clone()),
                    Dataset = dataset,
                    Footprints = new(source.Day!.Revision, source.Instrument.Symbol, source.Day.InstrumentId,
                        source.Intervals[0].StartUtc, source.Timeframe.Width(), state.Cursor, levels.ToImmutableArray()) };
                dirty = false;
            }
            if (cached.Footprints!.AsOf != state.Cursor) cached = cached with { Footprints = cached.Footprints.WithCursor(state.Cursor) };
            return state with { Dataset = cached.Dataset, Intervals = cached.Intervals, Footprints = cached.Footprints,
                Vwaps = studies.Results };
        }
    }
}
