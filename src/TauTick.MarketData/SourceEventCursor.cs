namespace TauTick.MarketData;

/// <summary>Tracks event boundaries in the normalized stream for one instrument.</summary>
internal sealed class SourceEventCursor(uint instrumentId)
{
    private long lastRecord;
    public bool InsideEvent { get; private set; }
    public ReplayPosition? LastComplete { get; private set; }

    public bool Advance(in OrderBookUpdate update)
    {
        if (update.InstrumentId != instrumentId || update.Position.Record <= lastRecord)
            throw new ArgumentException("Expected this instrument and a strictly increasing source position.", nameof(update));

        lastRecord = update.Position.Record;
        // A channel notice occupies a source record but neither opens nor closes this instrument's event.
        if (update.Action == OrderAction.GapNotice)
            return false;

        InsideEvent = !update.EndsEvent;
        if (update.EndsEvent)
            LastComplete = update.Position;
        return update.EndsEvent;
    }
}
