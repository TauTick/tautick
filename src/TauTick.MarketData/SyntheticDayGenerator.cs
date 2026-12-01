namespace TauTick.MarketData;

internal static class SyntheticDayGenerator
{
    // Version 1. The initial book and the integer draw order are part of the persisted recipe contract.
    internal static IEnumerable<OrderBookUpdate> Generate(int seed, DateOnly date)
    {
        ulong randomState = ((ulong)(uint)seed << 32) | (uint)date.DayNumber;
        ulong midnight = (ulong)(date.DayNumber - SyntheticRecipe.Epoch.DayNumber) * SyntheticRecipe.NanosecondsPerDay;
        ulong coveredThrough = midnight;
        long record = 0;
        uint sequence = 1;
        int bidTicks = 399;
        const long tick = SyntheticRecipe.TickNanos;
        const uint instrument = SyntheticRecipe.InstrumentId;

        yield return new(instrument, Position(midnight, snapshot: true), OrderAction.Clear, OrderSide.None, 0, 0, 0, false, false);
        yield return new(instrument, Position(midnight, snapshot: true), OrderAction.Add, OrderSide.Bid, 1, bidTicks * tick, 12, false, false);
        yield return new(instrument, Position(midnight, snapshot: true), OrderAction.Add, OrderSide.Ask, 2, (bidTicks + 1) * tick, 16, true, false);

        for (int i = 0; i < RecordedDay.IntervalCount; i++)
        {
            ulong start = midnight + (ulong)i * 15_000_000_000;
            for (int j = 0; j < 2; j++)
            {
                ulong time = start + (j == 0 ? 2_000_000_037UL : 10_000_000_037UL);
                sequence++;
                var aggressor = Draw(2) == 0 ? OrderSide.Bid : OrderSide.Ask;
                long price = (aggressor == OrderSide.Bid ? bidTicks + 1 : bidTicks) * tick;
                uint size = 1 + Draw(6);
                var position = Position(time);
                var print = new TradePrint(instrument, position, price, size, aggressor);
                yield return new(instrument, position, OrderAction.Trade, aggressor, 0, price, size, false, false, print);

                // Refresh both quotes after the execution and publish the three records together.
                bidTicks = Math.Clamp(bidTicks + (int)Draw(3) - 1, 320, 480);
                yield return new(instrument, Position(time), OrderAction.Modify, OrderSide.Bid, 1,
                    bidTicks * tick, 8 + Draw(24), false, false);
                yield return new(instrument, Position(time), OrderAction.Modify, OrderSide.Ask, 2,
                    (bidTicks + 1) * tick, 8 + Draw(24), true, false, TradeCoverage: new(coveredThrough, time + 1));
                coveredThrough = time + 1;
            }
        }

        ulong end = midnight + SyntheticRecipe.NanosecondsPerDay;
        var close = new ReplayPosition(++record, end - 1, end - 1, ++sequence, false, false);
        yield return new(instrument, close, OrderAction.None, OrderSide.None, 0, 0, 0, true, false,
            TradeCoverage: new(coveredThrough, end));

        ReplayPosition Position(ulong time, bool snapshot = false) =>
            new(++record, time, time + 300, sequence, snapshot, false);

        // SplitMix64, with explicit modulo-2^64 arithmetic independent of the runtime's Random implementation.
        uint Draw(uint bound)
        {
            unchecked
            {
                ulong value = randomState += 0x9E3779B97F4A7C15UL;
                value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
                value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
                return (uint)((value ^ (value >> 31)) % bound);
            }
        }
    }
}
