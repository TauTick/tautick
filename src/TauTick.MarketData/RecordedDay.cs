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
    public IReadOnlyList<long> BoundaryRecords { get; }

    public RecordedDay(string revision, string symbol, uint instrumentId, DateTimeOffset startUtc,
        IReadOnlyList<TimeBarInterval> bars, IReadOnlyList<long> boundaryRecords,
        ulong? exchangeWatermark = null, IReadOnlyList<long?>? fiveMinuteCorrections = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(revision);
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);
        if (startUtc.Offset != TimeSpan.Zero || startUtc.TimeOfDay != TimeSpan.Zero ||
            bars?.Count != IntervalCount || boundaryRecords?.Count != IntervalCount + 1)
            throw new ArgumentException("Expected one complete 15-second UTC day grid.");
        var intervals = bars.ToArray();
        var records = boundaryRecords.ToArray();
        for (int i = 0; i < intervals.Length; i++)
        {
            var bar = intervals[i];
            if (bar is null || bar.StartUtc != startUtc + i * Width || bar.StartUtc.Offset != TimeSpan.Zero ||
                bar.Interval != Width || !Enum.IsDefined(bar.Coverage) ||
                bar.Values is { } values && (values.StartUtc != bar.StartUtc || values.Interval != Width) ||
                records[i] < 0 || records[i] > records[i + 1])
                throw new ArgumentException($"Invalid day interval or cursor at index {i}.");
        }
        (Revision, Symbol, InstrumentId, StartUtc) = (revision, symbol, instrumentId, startUtc);
        Bars = Array.AsReadOnly(intervals);
        BoundaryRecords = Array.AsReadOnly(records);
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
        var cursor = new SourceEventCursor(instrumentId);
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
        while (recording.TryRead(out var update))
        {
            stop.ThrowIfCancellationRequested();
            bool complete = cursor.Advance(update);
            publication.Apply(update, complete);
            if (!complete) continue;
            while (next < records.Length && publication.Watermark >= edge)
            {
                records[next++] = previous;
                edge = checked(edge + 15_000_000_000);
            }
            previous = update.Position.Record;
            previousWatermark = publication.Watermark;
        }
        stop.ThrowIfCancellationRequested();
        if (cursor.InsideEvent)
            throw new InvalidDataException($"Recording ends inside an unfinished event at record {recording.RecordsRead}.");
        Array.Fill(records, previous, next, records.Length - next);
        var bars = Enumerable.Range(0, IntervalCount).Select(i => candles.Read(midnight + i * Width)).ToArray();
        return new(revision, symbol, instrumentId, midnight, bars, records, publication.Watermark, corrections);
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

    public RecordedInterval SelectRange(DateTimeOffset start, DateTimeOffset end)
    {
        if (start.Offset != TimeSpan.Zero || end.Offset != TimeSpan.Zero ||
            start < StartUtc || end > StartUtc.AddDays(1) || start >= end ||
            start.Ticks % Width.Ticks != 0 || end.Ticks % Width.Ticks != 0)
            throw new ArgumentOutOfRangeException(nameof(start), "Select aligned boundaries inside the recorded day.");
        int first = (int)((start - StartUtc).Ticks / Width.Ticks);
        int after = (int)((end - StartUtc).Ticks / Width.Ticks);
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
