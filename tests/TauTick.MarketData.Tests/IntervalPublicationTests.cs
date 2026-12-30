namespace TauTick.MarketData.Tests;

public sealed class IntervalPublicationTests
{
    [Fact]
    public void IndividualPrintsAtTiedExchangeTimesQualifyOnlyAfterPublication()
    {
        var midnight = new DateTimeOffset(2023, 11, 14, 0, 0, 0, TimeSpan.Zero);
        ulong from = (ulong)(midnight - DateTimeOffset.UnixEpoch).Ticks * 100;
        var updates = new[]
        {
            Print(1, 0, 2, false), Print(2, 0, 2, true),
            Print(3, 15_000_000_000, 3, false), Print(4, 15_000_000_000, 4, false),
            Print(5, 15_000_000_000, 1, true), Print(6, 30_000_000_000, 8, true)
        };
        InMemoryOrderBookSource Source() => new("SYN", 7, updates);
        var day = RecordedDay.Import(Source(), midnight, "synthetic", TestContext.Current.CancellationToken);
        using var first = MarketDataSession.ForCursorInspection(Source());
        var opening = new IntervalReplay(first, day.Select(midnight), default);
        Assert.Null(first.LastComplete);
        opening.Step();
        Assert.True(opening.Ended);
        Assert.Equal(4, opening.Candle.Volume);
        Assert.Null(opening.Signal);
        using var next = MarketDataSession.ForCursorInspection(Source());
        var interval = new IntervalReplay(next, day.Select(midnight.AddSeconds(15)), default);
        Assert.Null(interval.Signal);
        Assert.Null(interval.Candle.Volume);
        interval.Step();
        Assert.True(interval.Ended);
        Assert.Equal(3, interval.Signal!.Print.Position.Record);
        Assert.Equal(5, interval.Signal.VisibleAt.Record);
        Assert.Equal(8, interval.Candle.Volume);
        Assert.Equal(1u, next.LatestTrade!.Print.Quantity);

        OrderBookUpdate Print(long record, ulong offset, uint quantity, bool closes)
        {
            var position = new ReplayPosition(record, from + offset, from + offset, (uint)record, false, false);
            var trade = new TradePrint(7, position, 101_000_000_000L, quantity, OrderSide.None);
            return new(7, position, OrderAction.Trade, OrderSide.None, 0, trade.PriceNanos, quantity, closes, false, trade);
        }
    }
}
