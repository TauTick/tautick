namespace TauTick.MarketData;

public readonly record struct BookLevel(long PriceNanos, long Quantity);
public enum DepthStatus { MissingInitialization, Available, IncompleteEvent, Gap, InconsistentOrder }

/// <summary>One sequential writer. Consumers query the same book synchronously after a
/// complete event. No event history or full-depth copies are retained.</summary>
public sealed class RestingOrderBook(uint instrumentId)
{
    private readonly Dictionary<ulong, RestingOrder> orders = [];
    private readonly SortedDictionary<long, long> bids = new(Comparer<long>.Create((a, b) => b.CompareTo(a)));
    private readonly SortedDictionary<long, long> asks = [];
    private DepthStatus validity = DepthStatus.MissingInitialization;
    private SourceEventCursor cursor = new(instrumentId);

    internal void NextRecording(bool continuous)
    {
        if (cursor.InsideEvent) throw new InvalidDataException("Recording ends inside an event.");
        cursor = new(InstrumentId);
        if (!continuous) Reset(DepthStatus.Gap);
    }

    public DepthSample Sample(int levels = 10)
    {
        BookLevel[] Top(SortedDictionary<long, long> values) =>
            values.Take(levels).Select(pair => new BookLevel(pair.Key, pair.Value)).ToArray();
        return Status != DepthStatus.Available ? new(Status, [], []) : new(Status, Top(bids), Top(asks));
    }

    public uint InstrumentId { get; } = instrumentId;
    public ReplayPosition? LastComplete => cursor.LastComplete;
    public DepthStatus Status => cursor.InsideEvent ? DepthStatus.IncompleteEvent : validity;
    public BookLevel? BestBid => Best(bids);
    public BookLevel? BestAsk => Best(asks);

    public long? QuantityAt(OrderSide side, long priceNanos) =>
        Status == DepthStatus.Available ? Levels(side).GetValueOrDefault(priceNanos) : null;

    /// <returns>True only at the end of an event, including an event with unavailable depth.</returns>
    public bool Apply(in OrderBookUpdate update)
    {
        bool complete = cursor.Advance(update);
        if (update.Action == OrderAction.GapNotice || update.HasGap)
            Reset(DepthStatus.Gap);
        else if (update.Action == OrderAction.Clear)
            Reset(DepthStatus.Available);
        else if (validity == DepthStatus.Available && !ApplyToOrders(update))
            Reset(DepthStatus.InconsistentOrder);

        return complete;
    }

    private bool ApplyToOrders(in OrderBookUpdate update)
    {
        if (update.Action is OrderAction.Trade or OrderAction.Fill or OrderAction.None)
            return true;
        if (update.Side is not (OrderSide.Bid or OrderSide.Ask) || update.Quantity == 0)
            return false;

        var replacement = new RestingOrder(update.Side, update.PriceNanos, update.Quantity);
        switch (update.Action)
        {
            case OrderAction.Add:
                if (!orders.TryAdd(update.OrderId, replacement))
                    return false;
                Adjust(replacement, replacement.Quantity);
                break;
            case OrderAction.Modify:
                if (!orders.TryGetValue(update.OrderId, out var previous))
                    return false;
                Adjust(previous, -(long)previous.Quantity);
                orders[update.OrderId] = replacement;
                Adjust(replacement, replacement.Quantity);
                break;
            case OrderAction.Cancel:
                if (!orders.TryGetValue(update.OrderId, out var resting) || update.Quantity > resting.Quantity
                    || resting.Side != update.Side || resting.Price != update.PriceNanos)
                    return false;
                Adjust(resting, -(long)update.Quantity);
                if (update.Quantity == resting.Quantity)
                    orders.Remove(update.OrderId);
                else
                    orders[update.OrderId] = resting with { Quantity = resting.Quantity - update.Quantity };
                break;
            default:
                return false;
        }
        return true;
    }

    private void Reset(DepthStatus status)
    {
        orders.Clear();
        bids.Clear();
        asks.Clear();
        validity = status;
    }

    private void Adjust(RestingOrder order, long delta)
    {
        var levels = Levels(order.Side);
        long total = checked(levels.GetValueOrDefault(order.Price) + delta);
        if (total == 0)
            levels.Remove(order.Price);
        else
            levels[order.Price] = total;
    }

    private SortedDictionary<long, long> Levels(OrderSide side) => side switch
    {
        OrderSide.Bid => bids,
        OrderSide.Ask => asks,
        _ => throw new ArgumentOutOfRangeException(nameof(side))
    };

    private BookLevel? Best(SortedDictionary<long, long> levels)
    {
        if (Status != DepthStatus.Available || levels.Count == 0)
            return null;
        var best = levels.First();
        return new BookLevel(best.Key, best.Value);
    }

    private readonly record struct RestingOrder(OrderSide Side, long Price, uint Quantity);
}
