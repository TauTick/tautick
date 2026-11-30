namespace TauTick.MarketData;

/// <summary>Executed quantities by aggressor at one exact price in billionths of a price unit.</summary>
public readonly record struct FootprintLevel(long PriceNanos, long BuyVolume, long SellVolume, long UnknownVolume)
{
    internal static FootprintLevel From(TradePrint trade) => new(trade.PriceNanos,
        trade.AggressorSide == OrderSide.Bid ? trade.Quantity : 0,
        trade.AggressorSide == OrderSide.Ask ? trade.Quantity : 0,
        trade.AggressorSide == OrderSide.None ? trade.Quantity : 0);
}

/// <summary>One cursor-visible time bar and its observed price levels in ascending price order.</summary>
public sealed record TimeBarFootprint(Guid SessionId, string Symbol, uint InstrumentId, ReplayPosition? AsOf,
    TimeBarInterval Bar, IReadOnlyList<FootprintLevel> Levels);
