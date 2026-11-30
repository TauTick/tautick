using TauTick.MarketData;

namespace TauTick.SyntheticData;

/// <summary>One invented time bar with all three aggressor sides and a separate fill attribution.</summary>
public static class SyntheticFootprint
{
    public static DateTimeOffset StartUtc { get; } = new(2025, 1, 1, 12, 0, 0, TimeSpan.Zero);
    public static TimeSpan Interval { get; } = TimeSpan.FromSeconds(15);

    public static InMemoryOrderBookSource CreateSource()
    {
        const uint instrumentId = 7;
        const long priceUnit = 1_000_000_000;
        ulong start = (ulong)(StartUtc - DateTimeOffset.UnixEpoch).Ticks * 100;
        ReplayPosition Position(uint record) => new(record, start + record, start + record, record, false, false);

        OrderBookUpdate Execution(uint record, long price, uint quantity, OrderSide side)
        {
            var print = new TradePrint(instrumentId, Position(record), price * priceUnit, quantity, side);
            return new(instrumentId, print.Position, OrderAction.Trade, side, 0, print.PriceNanos,
                quantity, true, false, print);
        }

        return new InMemoryOrderBookSource("SYN", instrumentId, [
            Execution(1, 101, 1, OrderSide.None),
            Execution(2, 100, 2, OrderSide.Bid),
            Execution(3, 100, 3, OrderSide.Ask) with { EndsEvent = false },
            new(instrumentId, Position(4), OrderAction.Fill, OrderSide.Bid, 1, 100 * priceUnit, 3, true, false,
                TradeCoverage: new(start, start + (ulong)Interval.Ticks * 100))
        ]);
    }
}
