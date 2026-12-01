using System.Collections.Immutable;

namespace TauTick.MarketData;

public readonly record struct RestingQuantity(long? Bid, long? Offer)
{
    internal static RestingQuantity At(MarketDataSession session, long price) =>
        new(session.QuantityAt(OrderSide.Bid, price), session.QuantityAt(OrderSide.Ask, price));
}

public sealed record PriceHistoryRow(ReplayPosition Cursor, DateTimeOffset PlaybackClock,
    RestingQuantity Before, RestingQuantity After, long Executed);

/// <summary>Resting quantities and the newest qualifying completed events since the range opened.</summary>
public sealed record ReplayPriceHistory(RestingQuantity Current, ImmutableList<PriceHistoryRow> Rows, long Omitted)
{
    public const int Capacity = 100;
    public static ReplayPriceHistory Seed(MarketDataSession session, long price) =>
        new(RestingQuantity.At(session, price), ImmutableList<PriceHistoryRow>.Empty, 0);

    internal ReplayPriceHistory Observe(MarketDataSession session, long price, long executed, DateTimeOffset clock)
    {
        var after = RestingQuantity.At(session, price);
        if (after == Current && executed == 0) return this;
        var row = new PriceHistoryRow(session.LastComplete!.Value, clock, Current, after, executed);
        bool full = Rows.Count == Capacity;
        return new(after, (full ? Rows.RemoveAt(0) : Rows).Add(row), full ? Omitted + 1 : Omitted);
    }
}

// A worker can decode an event before a new price has joined. Keep its published
// prints by price until the entire event (book, charts and watches) becomes visible.
public sealed class EventExecutions
{
    private readonly Dictionary<long, long> totals = [];
    public void Add(PublishedTrade trade)
    {
        var price = trade.Print.PriceNanos;
        totals[price] = checked(totals.GetValueOrDefault(price) + trade.Print.Quantity);
    }
    public void Clear() => totals.Clear();
    public ImmutableDictionary<long, ReplayPriceHistory> Observe(ImmutableDictionary<long, ReplayPriceHistory> prices,
        MarketDataSession session, DateTimeOffset clock)
    {
        var result = prices;
        foreach (var (price, history) in prices)
        {
            var next = history.Observe(session, price, totals.GetValueOrDefault(price), clock);
            if (!ReferenceEquals(next, history)) result = result.SetItem(price, next);
        }
        return result;
    }
}
