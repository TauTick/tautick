namespace TauTick.MarketData;

/// <summary>A forward-only cursor over normalized updates for one contract, in source order.</summary>
public interface IOrderBookSource : IDisposable
{
    string Symbol { get; }
    uint InstrumentId { get; }

    /// <summary>One-based source position, including records skipped while selecting the instrument.
    /// Zero before the first read. A read reaching EOF can also advance this position.</summary>
    long RecordsRead { get; }

    bool TryRead(out OrderBookUpdate update);
}
