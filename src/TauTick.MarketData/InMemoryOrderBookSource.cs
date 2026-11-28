namespace TauTick.MarketData;

/// <summary>Replays the supplied contract's normalized updates in enumeration order, preserving
/// their original record positions. Each source instance owns a single enumerator.</summary>
public sealed class InMemoryOrderBookSource(string symbol, uint instrumentId, IEnumerable<OrderBookUpdate> updates)
    : IOrderBookSource
{
    private readonly IEnumerator<OrderBookUpdate> cursor = updates.GetEnumerator();

    public string Symbol { get; } = symbol;
    public uint InstrumentId { get; } = instrumentId;
    public long RecordsRead { get; private set; }

    public bool TryRead(out OrderBookUpdate update)
    {
        if (cursor.MoveNext())
        {
            update = cursor.Current;
            RecordsRead = update.Position.Record;
            return true;
        }
        update = default;
        return false;
    }

    public void Dispose() => cursor.Dispose();
}
