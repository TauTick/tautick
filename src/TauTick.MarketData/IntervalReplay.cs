namespace TauTick.MarketData;

/// <summary>Forward replay of one selected interval on a fresh cursor inspection session.
/// The caller verifies the source revision and owns the session.</summary>
public sealed class IntervalReplay
{
    private readonly MarketDataSession session;
    private readonly RecordedInterval interval;
    public PublishedTrade? Signal { get; private set; }
    public bool Ended { get; private set; }
    public TimeBarInterval Candle => session.ReadCursorBar(interval.StartUtc);

    public IntervalReplay(MarketDataSession session, RecordedInterval interval, CancellationToken stop)
    {
        this.session = session;
        this.interval = interval;
        if (session.InstrumentId != interval.InstrumentId)
            throw new InvalidDataException("The interval belongs to a different contract.");
        while ((session.LastComplete?.Record ?? 0) < interval.BeforeRecord && session.Step())
            stop.ThrowIfCancellationRequested();
        if ((session.LastComplete?.Record ?? 0) != interval.BeforeRecord)
            throw new InvalidDataException("The interval start is not a completed record.");
        Ended = interval.ThroughRecord == interval.BeforeRecord;
        session.TradePublished += InspectPrint;
    }

    private void InspectPrint(PublishedTrade trade)
    {
        if (Signal is null && trade.Print.Quantity >= 3 && interval.Contains(trade.Print))
            Signal = trade;
    }

    public void Step()
    {
        if (Ended) return;
        if (!session.Step() || session.LastComplete!.Value.Record > interval.ThroughRecord)
            throw new InvalidDataException("The interval end is not a completed record.");
        Ended = session.LastComplete!.Value.Record == interval.ThroughRecord;
    }
}
