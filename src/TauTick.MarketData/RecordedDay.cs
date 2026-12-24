using System.Collections.Immutable;

namespace TauTick.MarketData;

/// <summary>The final historical bars and the completed record immediately preceding each
/// watermark crossing, including the exclusive end of the UTC day.</summary>
public sealed class RecordedDay
{
    public const int IntervalCount = 5760;
    public static readonly TimeSpan Width = TimeSpan.FromSeconds(15);
    public string Revision { get; }
    public string Symbol { get; }
    public uint InstrumentId { get; }
    public DateTimeOffset StartUtc { get; }
    public IReadOnlyList<TimeBarInterval> Bars { get; }
    public ulong? ExchangeWatermark { get; }
    public IReadOnlyList<long?> FiveMinuteCorrections { get; }
    public IReadOnlyList<long?> ClosingRecords { get; }
    public IReadOnlyList<long> BoundaryRecords { get; }
    // Either an event crossed the last boundary or the final slot retains the last completed cursor.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasCompletedEvents => ClosingRecords[^1].HasValue || BoundaryRecords[^1] > 0;

    public RecordedDay(string revision, string symbol, uint instrumentId, DateTimeOffset startUtc,
        IReadOnlyList<TimeBarInterval> bars, IReadOnlyList<long> boundaryRecords,
        ulong? exchangeWatermark = null, IReadOnlyList<long?>? fiveMinuteCorrections = null, IReadOnlyList<long?>? closingRecords = null)
    {
        Timeline = new(revision, symbol, instrumentId, startUtc, boundaryRecords);
        if (bars?.Count != IntervalCount)
            throw new ArgumentException("Expected one complete 15-second UTC day grid.");
        var intervals = bars.ToArray();
        for (int i = 0; i < intervals.Length; i++)
        {
            var bar = intervals[i];
            if (bar is null || bar.StartUtc != startUtc + i * Width || bar.StartUtc.Offset != TimeSpan.Zero ||
                bar.Interval != Width || !Enum.IsDefined(bar.Coverage) ||
                bar.Values is { } values && (values.StartUtc != bar.StartUtc || values.Interval != Width))
                throw new ArgumentException($"Invalid day interval at index {i}.");
        }
        (Revision, Symbol, InstrumentId, StartUtc) = (revision, symbol, instrumentId, startUtc);
        Bars = Array.AsReadOnly(intervals);
        BoundaryRecords = Timeline.BoundaryRecords;
        if (closingRecords is not null && closingRecords.Count != IntervalCount + 1)
            throw new ArgumentException("Expected one crossing cursor per day boundary.");
        ClosingRecords = Array.AsReadOnly(closingRecords?.ToArray() ?? new long?[IntervalCount + 1]);
        ExchangeWatermark = exchangeWatermark;
        int count = (int)(TimeSpan.FromDays(1) / FiveMinuteBars.Width);
        if (fiveMinuteCorrections is not null && fiveMinuteCorrections.Count != count)
            throw new ArgumentException("Expected one correction position per M5 interval.");
        FiveMinuteCorrections = Array.AsReadOnly(fiveMinuteCorrections?.ToArray() ?? new long?[count]);
    }

    public static RecordedDay Import(IOrderBookSource source, DateTimeOffset midnight, string revision, CancellationToken stop)
    {
        using var recording = source;
        var symbol = recording.Symbol;
        uint instrumentId = recording.InstrumentId;
        var closingRecords = new long?[IntervalCount + 1];
        var records = new long[IntervalCount + 1];
        int next = 0;
        long previous = 0;
        ulong edge = checked((ulong)(midnight - DateTimeOffset.UnixEpoch).Ticks * 100);
        ulong midnightNs = edge;
        var candles = new CursorCandleIndex(Width, midnightNs, checked(midnightNs + (ulong)TimeSpan.TicksPerDay * 100));
        var publication = new SessionTradeHistory(symbol, instrumentId, candles);
        ulong m5Width = (ulong)FiveMinuteBars.Width.Ticks * 100;
        ulong? previousWatermark = null;
        var corrections = new long?[(int)(TimeSpan.FromDays(1) / FiveMinuteBars.Width)];
        publication.TradePublished += trade =>
        {
            ulong time = trade.Print.Position.EventNanoseconds;
            if (time < midnightNs) return;
            ulong index = (time - midnightNs) / m5Width;
            if (index < (ulong)corrections.Length && previousWatermark >= midnightNs + (index + 1) * m5Width)
                corrections[index] = trade.VisibleAt.Record;
        };
        StreamEvents(recording, publication, stop, position =>
        {
            while (next < records.Length && publication.Watermark >= edge)
            {
                closingRecords[next] = position.Record;
                records[next++] = previous;
                edge = checked(edge + 15_000_000_000);
            }
            previous = position.Record;
            previousWatermark = publication.Watermark;
        });
        Array.Fill(records, previous, next, records.Length - next);
        var bars = Enumerable.Range(0, IntervalCount).Select(i => candles.Read(midnight + i * Width)).ToArray();
        return new(revision, symbol, instrumentId, midnight, bars, records, publication.Watermark, corrections, closingRecords);
    }

    public FootprintSeries PrepareFootprints(IOrderBookSource source, string revision, CancellationToken stop) =>
        Timeline.PrepareFootprints(source, revision, stop);

    internal static ReplayPosition? StreamEvents(IOrderBookSource recording, SessionTradeHistory publication,
        CancellationToken stop, Action<ReplayPosition>? completed = null)
    {
        var cursor = new SourceEventCursor(recording.InstrumentId);
        while (recording.TryRead(out var update))
        {
            stop.ThrowIfCancellationRequested();
            bool complete = cursor.Advance(update);
            publication.Apply(update, complete);
            if (complete) completed?.Invoke(update.Position);
        }
        stop.ThrowIfCancellationRequested();
        if (cursor.InsideEvent)
            throw new InvalidDataException($"Recording ends inside an unfinished event at record {recording.RecordsRead}.");
        return cursor.LastComplete;
    }

    public BarDataset? Project(InstrumentIdentity instrument, DataSourceIdentity source) =>
        new TimeBarSeries(Symbol, InstrumentId, null, Width, Bars).ToBarDataset(instrument, source);

    public RecordedInterval Select(DateTimeOffset start)
    {
        long ticks = (start - StartUtc).Ticks;
        if (ticks < 0 || ticks >= TimeSpan.TicksPerDay || ticks % Width.Ticks != 0)
            throw new ArgumentOutOfRangeException(nameof(start));
        int i = (int)(ticks / Width.Ticks);
        if (Bars[i].Values is null) throw new ArgumentException("Select a priced interval.", nameof(start));
        return SelectRange(start, start + Width);
    }

    private RecordingTimeline Timeline { get; }

    public RecordedInterval SelectRange(DateTimeOffset start, DateTimeOffset end) => Timeline.SelectRange(start, end);
}

/// <summary>Single-recording replay and footprint input, independent of historical candles.</summary>
public sealed class RecordingTimeline
{
    public string Revision { get; }
    public string Symbol { get; }
    public uint InstrumentId { get; }
    public DateTimeOffset StartUtc { get; }
    private readonly Func<CancellationToken, IReadOnlyList<long>>? readBoundaries;
    private IReadOnlyList<long>? boundaries;
    internal IReadOnlyList<long> BoundaryRecords => boundaries ?? PrepareBoundaries(default);
    public bool HasBoundaries => Volatile.Read(ref boundaries) != null;

    private RecordingTimeline(string revision, string symbol, uint instrumentId, DateTimeOffset startUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(revision);
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);
        if (startUtc.Offset != TimeSpan.Zero || startUtc.TimeOfDay != TimeSpan.Zero)
            throw new ArgumentException("Expected UTC midnight.", nameof(startUtc));
        (Revision, Symbol, InstrumentId, StartUtc) = (revision, symbol, instrumentId, startUtc);
    }

    public RecordingTimeline(string revision, string symbol, uint instrumentId, DateTimeOffset startUtc,
        IReadOnlyList<long> boundaryRecords) : this(revision, symbol, instrumentId, startUtc) =>
        boundaries = Validate(boundaryRecords);

    public RecordingTimeline(string revision, string symbol, uint instrumentId, DateTimeOffset startUtc,
        Func<CancellationToken, IReadOnlyList<long>> readBoundaries) : this(revision, symbol, instrumentId, startUtc) =>
        this.readBoundaries = readBoundaries ?? throw new ArgumentNullException(nameof(readBoundaries));

    /// <summary>Call on a worker before interactive range selection. A failed read can be retried.</summary>
    public IReadOnlyList<long> PrepareBoundaries(CancellationToken cancellation)
    {
        if (Volatile.Read(ref boundaries) is { } ready) return ready;
        var records = Validate(readBoundaries!(cancellation));
        return Interlocked.CompareExchange(ref boundaries, records, null) ?? records;
    }

    private static IReadOnlyList<long> Validate(IReadOnlyList<long> boundaryRecords)
    {
        if (boundaryRecords?.Count != RecordedDay.IntervalCount + 1)
            throw new ArgumentException("Expected one complete 15-second UTC day grid.");
        var records = boundaryRecords.ToArray();
        for (int i = 0; i < records.Length - 1; i++)
            if (records[i] < 0 || records[i] > records[i + 1])
                throw new ArgumentException($"Invalid day cursor at index {i}.");
        return Array.AsReadOnly(records);
    }

    /// <summary>Second streaming pass on the verified recording. Only minute aggregates survive the read.</summary>
    public FootprintSeries PrepareFootprints(IOrderBookSource source, string revision, CancellationToken stop)
    {
        using var recording = source;
        if (Revision != revision || Symbol != source.Symbol || InstrumentId != source.InstrumentId)
            throw new InvalidDataException("Footprint input differs from the accepted recording or contract.");
        var width = TimeSpan.FromMinutes(1);
        ulong start = checked((ulong)(StartUtc - DateTimeOffset.UnixEpoch).Ticks * 100);
        var minutes = new CursorCandleIndex(width, start, checked(start + (ulong)TimeSpan.TicksPerDay * 100), footprints: true);
        var publication = new SessionTradeHistory(Symbol, InstrumentId, minutes);
        var cursor = RecordedDay.StreamEvents(source, publication, stop);
        var levels = Enumerable.Range(0, 1440).Select(i => minutes.ReadLevels(StartUtc + i * width)).ToImmutableArray();
        return new(Revision, Symbol, InstrumentId, StartUtc, width, cursor, levels);
    }

    public bool IsAlignedRange(DateTimeOffset start, DateTimeOffset end) =>
        start.Offset == TimeSpan.Zero && end.Offset == TimeSpan.Zero &&
        start >= StartUtc && end <= StartUtc.AddDays(1) && start < end &&
        start.Ticks % RecordedDay.Width.Ticks == 0 && end.Ticks % RecordedDay.Width.Ticks == 0;

    public RecordedInterval SelectRange(DateTimeOffset start, DateTimeOffset end)
    {
        if (!IsAlignedRange(start, end))
            throw new ArgumentOutOfRangeException(nameof(start), "Select aligned boundaries inside the recorded day.");
        int first = (int)((start - StartUtc).Ticks / RecordedDay.Width.Ticks);
        int after = (int)((end - StartUtc).Ticks / RecordedDay.Width.Ticks);
        return new(Revision, InstrumentId, start, end, BoundaryRecords[first], BoundaryRecords[after]);
    }
}

public sealed record RecordedInterval(string Revision, uint InstrumentId, DateTimeOffset StartUtc, DateTimeOffset EndUtc,
    long BeforeRecord, long ThroughRecord)
{
    public bool Contains(TradePrint print)
    {
        ulong from = checked((ulong)(StartUtc - DateTimeOffset.UnixEpoch).Ticks * 100);
        ulong to = checked((ulong)(EndUtc - DateTimeOffset.UnixEpoch).Ticks * 100);
        return print.InstrumentId == InstrumentId && print.Position.EventNanoseconds >= from && print.Position.EventNanoseconds < to;
    }
}
