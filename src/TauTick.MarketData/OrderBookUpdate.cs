namespace TauTick.MarketData;

public enum OrderAction { Add, Modify, Cancel, Clear, Trade, Fill, None, GapNotice }
public enum OrderSide { None, Bid, Ask }

/// <summary>Source order within one recording. Timestamps are Unix nanoseconds.</summary>
public readonly record struct ReplayPosition(long Record, ulong EventNanoseconds, ulong ReceiveNanoseconds,
    uint Sequence, bool IsSnapshot, bool ReceiveTimeUnreliable);

/// <summary>One ordered record. Publish only after EndsEvent for this instrument.
/// Price is in billionths of a price unit. A modify supplies the new quantity,
/// while a cancel supplies the amount removed. A GapNotice invalidates this book
/// when a source-level discontinuity is reported outside its own event stream.</summary>
public readonly record struct OrderBookUpdate(uint InstrumentId, ReplayPosition Position,
    OrderAction Action, OrderSide Side, ulong OrderId, long PriceNanos, uint Quantity,
    bool EndsEvent, bool HasGap, TradePrint? Trade = null, TradeCoverageRange? TradeCoverage = null);
