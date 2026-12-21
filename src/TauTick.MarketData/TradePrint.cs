namespace TauTick.MarketData;

/// <summary>One executed print, independently of any provider fill attribution.
/// Prices are billionths; timestamps and quality remain in the original source position.</summary>
public sealed record TradePrint(uint InstrumentId, ReplayPosition Position, long PriceNanos,
    uint Quantity, OrderSide AggressorSide);

/// <summary>Source-confirmed exchange-time coverage [StartNanoseconds, EndNanoseconds).
/// Publish at the enclosing completed event, never from a read-buffer boundary.</summary>
public sealed record TradeCoverageRange
{
    public TradeCoverageRange(ulong startNanoseconds, ulong endNanoseconds)
    {
        if (endNanoseconds <= startNanoseconds || endNanoseconds == ulong.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(endNanoseconds));
        StartNanoseconds = startNanoseconds;
        EndNanoseconds = endNanoseconds;
    }

    public ulong StartNanoseconds { get; }
    public ulong EndNanoseconds { get; }
}

/// <summary>An owned print with its visibility boundary, which may follow its execution record.</summary>
public sealed record PublishedTrade(TradePrint Print, ReplayPosition VisibleAt)
{
    /// <summary>Qualifies both records when reading multiple recordings.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public HistoryOrigin? Origin { get; init; }
}
