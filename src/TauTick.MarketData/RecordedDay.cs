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
    public IReadOnlyList<long> BoundaryRecords { get; }

    public RecordedDay(string revision, string symbol, uint instrumentId, DateTimeOffset startUtc,
        IReadOnlyList<TimeBarInterval> bars, IReadOnlyList<long> boundaryRecords)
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
    }

    public static RecordedDay Import(IOrderBookSource source, DateTimeOffset midnight, string revision, CancellationToken stop)
    {
        using var session = MarketDataSession.ForCursorInspection(source);
        var records = new long[IntervalCount + 1];
        int next = 0;
        long previous = 0;
        ulong edge = checked((ulong)(midnight - DateTimeOffset.UnixEpoch).Ticks * 100);
        while (session.Step())
        {
            stop.ThrowIfCancellationRequested();
            // Snapshots initialize the book without advancing the exchange watermark.
            while (next < records.Length && session.ExchangeWatermark >= edge)
            {
                records[next++] = previous;
                edge = checked(edge + 15_000_000_000);
            }
            previous = session.LastComplete!.Value.Record;
        }
        if (session.Status == DepthStatus.IncompleteEvent)
            throw new InvalidDataException($"Recording ends inside an unfinished event at record {session.RecordsRead}.");
        Array.Fill(records, previous, next, records.Length - next);
        var bars = Enumerable.Range(0, IntervalCount).Select(i => session.ReadCursorBar(midnight + i * Width)).ToArray();
        return new(revision, session.Symbol, session.InstrumentId, midnight, bars, records);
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
        return new(Revision, InstrumentId, Bars[i].StartUtc, Bars[i].StartUtc + Width, BoundaryRecords[i], BoundaryRecords[i + 1]);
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
