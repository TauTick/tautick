namespace TauTick.MarketData.Tests;

public sealed class RestingOrderBookTests
{
    [Fact]
    public void ReadableDepthIsSharedOnlyAtCompletedBoundariesAndUsesWideTotals()
    {
        var book = new RestingOrderBook(42);
        book.Apply(Update(1, OrderAction.Clear));
        book.Apply(Update(2, OrderAction.Add, 1, uint.MaxValue));
        Assert.False(book.Apply(Update(3, OrderAction.Add, 2, 9) with { EndsEvent = false }));
        Assert.Null(book.QuantityAt(OrderSide.Bid, -1));
        Assert.Null(book.BestBid);
        Assert.Equal(2, book.LastComplete?.Record);
        Assert.True(book.Apply(Update(4, OrderAction.None)));
        Assert.Equal(new BookLevel(-1, (long)uint.MaxValue + 9), book.BestBid);
        Assert.Equal(book.BestBid?.Quantity, book.QuantityAt(OrderSide.Bid, -1));
        Assert.Equal(0, book.QuantityAt(OrderSide.Ask, -1));
        Assert.Null(book.BestAsk);
    }

    [Fact]
    public void AConflictingUpdateInvalidatesTheBookUntilAClear()
    {
        var book = new RestingOrderBook(42);
        book.Apply(Update(1, OrderAction.Clear));
        book.Apply(Update(2, OrderAction.Add, 55, 2));
        book.Apply(Update(3, OrderAction.Cancel, 55, 3));
        Assert.Equal(DepthStatus.InconsistentOrder, book.Status);
        Assert.Null(book.QuantityAt(OrderSide.Bid, -1));
        book.Apply(Update(4, OrderAction.Add, 23, 1));
        Assert.Null(book.BestBid);
        book.Apply(Update(5, OrderAction.Clear));
        Assert.Equal(DepthStatus.Available, book.Status);
        Assert.Equal(0, book.QuantityAt(OrderSide.Bid, -1));
    }

    [Fact]
    public void RepeatedPositionsAndOtherInstrumentsCannotMutateThisBook()
    {
        var book = new RestingOrderBook(42);
        book.Apply(Update(1, OrderAction.Clear));
        var add = Update(2, OrderAction.Add, 4, 6);
        book.Apply(add);
        Assert.Throws<ArgumentException>(() => book.Apply(add));
        Assert.Throws<ArgumentException>(() => book.Apply(Update(3, OrderAction.Clear) with { InstrumentId = 41 }));
        Assert.Equal(6, book.BestBid?.Quantity);
        Assert.Equal(2, book.LastComplete?.Record);
    }

    private static OrderBookUpdate Update(long record, OrderAction action, ulong id = 0, uint size = 0)
        => new(42, new ReplayPosition(record, 101, 202, 1, false, false), action, OrderSide.Bid,
            id, -1, size, EndsEvent: true, HasGap: false);
}
