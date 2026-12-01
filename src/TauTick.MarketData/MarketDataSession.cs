namespace TauTick.MarketData;

/// <summary>Sequential replay for one contract. The session takes ownership of the source.
/// Advance, observe, and close it on a single calling thread.</summary>
public sealed class MarketDataSession : IDisposable
{
    private readonly IOrderBookSource source;
    private readonly RestingOrderBook book;
    private readonly SessionTradeHistory? trades;
    private readonly CursorCandleIndex? candleIndex;
    private Dictionary<ChartTimeframe, CursorCandleIndex>? chartIndexes;
    private SessionState state;

    public MarketDataSession(IOrderBookSource source, bool retainTradeHistory = true)
        : this(source, retainTradeHistory, null) { }

    /// <summary>Stream the latest trade and 15-second candle at each completed position.
    /// Retains interval aggregates and coverage for late events, without retaining historical cursors.</summary>
    public static MarketDataSession ForCursorInspection(IOrderBookSource source, TimeSpan? interval = null)
    {
        var width = interval ?? RecordedDay.Width;
        if (width != RecordedDay.Width && !ChartTimeframes.Supports(width))
            throw new ArgumentOutOfRangeException(nameof(interval));
        return new(source, false, new CursorCandleIndex(width));
    }

    public static MarketDataSession ForChartReplay(IOrderBookSource source, ChartTimeframe timeframe, DateTimeOffset midnight)
    {
        ulong start = checked((ulong)(midnight - DateTimeOffset.UnixEpoch).Ticks * 100);
        return new(source, false, new CursorCandleIndex(timeframe.Width(), start,
            checked(start + (ulong)TimeSpan.TicksPerDay * 100), footprints: true));
    }

    /// <summary>One book and event stream with independent aggregates for each supported chart interval.</summary>
    public static MarketDataSession ForReplayGroup(IOrderBookSource source, DateTimeOffset midnight)
    {
        ulong start = checked((ulong)(midnight - DateTimeOffset.UnixEpoch).Ticks * 100);
        var indexes = ChartTimeframes.Choices.ToDictionary(t => t, t => new CursorCandleIndex(t.Width(), start,
            checked(start + (ulong)TimeSpan.TicksPerDay * 100), footprints: true));
        var session = new MarketDataSession(source, false, indexes[ChartTimeframe.M1]);
        session.chartIndexes = indexes;
        session.trades!.AdditionalIndexes = indexes.Where(p => p.Key != ChartTimeframe.M1).Select(p => p.Value).ToArray();
        return session;
    }

    public TimeBarInterval ReadCursorBar(ChartTimeframe timeframe, DateTimeOffset startUtc) => chartIndexes![timeframe].Read(startUtc);
    public PriceLevels ReadCursorLevels(ChartTimeframe timeframe, DateTimeOffset startUtc) => chartIndexes![timeframe].ReadLevels(startUtc);
    public (ulong Start, ulong End) CursorChanges(ChartTimeframe timeframe) => chartIndexes![timeframe].Changes;

    public PriceLevels ReadCursorLevels(DateTimeOffset startUtc) => (candleIndex
        ?? throw new InvalidOperationException("Expected a chart replay session.")).ReadLevels(startUtc);

    private MarketDataSession(IOrderBookSource source, bool retainHistory, CursorCandleIndex? candleIndex)
    {
        this.source = source;
        this.candleIndex = candleIndex;
        Symbol = source.Symbol;
        book = new(source.InstrumentId);
        if (retainHistory || candleIndex is not null)
            trades = new(Symbol, source.InstrumentId, candleIndex, SessionId);
    }

    /// <summary>Identifies results from this session instance, including after replay advances.</summary>
    public Guid SessionId { get; } = Guid.NewGuid();
    public string Symbol { get; }
    public uint InstrumentId => book.InstrumentId;
    public long RecordsRead { get; private set; }
    public long AppliedUpdates { get; private set; }
    public ReplayPosition? LastComplete => book.LastComplete;
    public DepthStatus Status => book.Status;
    public BookLevel? BestBid => book.BestBid;
    public BookLevel? BestAsk => book.BestAsk;
    public long? QuantityAt(OrderSide side, long priceNanos) => book.QuantityAt(side, priceNanos);

    public bool TradeHistoryEnabled => trades is not null && candleIndex is null;
    public PublishedTrade? LatestTrade => (trades ?? throw new InvalidOperationException("Trade publication is disabled.")).LatestTrade;
    public TimeBarInterval? CursorCandle => (candleIndex
        ?? throw new InvalidOperationException("Open a cursor inspection session to read the current candle.")).Current;
    public TimeBarInterval ReadCursorBar(DateTimeOffset startUtc) => (candleIndex
        ?? throw new InvalidOperationException("Open a cursor inspection session to read a selected candle.")).Read(startUtc);

    /// <summary>Half-open nanosecond bounds affected by the most recent cursor inspection step.
    /// An empty bound has End less than or equal to Start.</summary>
    public (ulong Start, ulong End) CursorBarChanges => (candleIndex
        ?? throw new InvalidOperationException("Open a cursor inspection session to track changed candles.")).Changes;

    public ulong? ExchangeWatermark => TradePublication.Watermark;
    private SessionTradeHistory TradePublication => trades ?? throw new InvalidOperationException("Trade publication is disabled.");

    /// <summary>Individual prints, in source order, after all values of the event have been committed.</summary>
    public event Action<PublishedTrade> TradePublished
    {
        add => TradePublication.TradePublished += value;
        remove => TradePublication.TradePublished -= value;
    }

    public IReadOnlyList<PublishedTrade> ReadTrades(long? asOfRecord = null) => TradeHistory.ReadTrades(asOfRecord);

    /// <summary>Read owned bars at or before a completed cursor. Future cursors are rejected.
    /// Rollups use this session's compatible minute series, including quiet and missing minutes.</summary>
    public TimeBarSeries ReadTimeBars(TimeSpan interval, DateTimeOffset startUtc, DateTimeOffset endUtc,
        long? asOfRecord = null, bool rollupFromMinutes = false) =>
        TradeHistory.ReadBars(interval, startUtc, endUtc, asOfRecord, rollupFromMinutes);

    /// <summary>Read the executed quantities by price and aggressor for one aligned time bar
    /// at the same completed cursor as its OHLCV and coverage.</summary>
    public TimeBarFootprint ReadFootprint(TimeSpan interval, DateTimeOffset startUtc, long? asOfRecord = null) =>
        TradeHistory.ReadFootprint(interval, startUtc, asOfRecord);

    private SessionTradeHistory TradeHistory => TradeHistoryEnabled ? trades!
        : throw new InvalidOperationException("This session was opened without trade history.");

    /// <summary>Observers run synchronously at the closing record, before another update can
    /// be read. Copy any values needed after replay advances. An observer failure ends replay.</summary>
    public event Action<ReplayPosition>? EventCompleted;

    /// <returns>True after publishing one complete event. False at EOF, where Status
    /// also accounts for any unfinished event or trailing gap.</returns>
    public bool Step()
    {
        EnsureNotAdvancing();
        ObjectDisposedException.ThrowIf(state == SessionState.Closed, this);
        if (state == SessionState.Ended)
            return false;

        state = SessionState.Advancing;
        try
        {
            while (source.TryRead(out var update))
            {
                bool complete = book.Apply(update);
                AppliedUpdates++;
                if (complete) RecordsRead = source.RecordsRead;
                trades?.Apply(update, complete);
                if (complete)
                {
                    EventCompleted?.Invoke(update.Position);
                    state = SessionState.Ready;
                    return true;
                }
            }
            RecordsRead = source.RecordsRead;
        }
        catch
        {
            state = SessionState.Closed;
            source.Dispose();
            throw;
        }

        state = SessionState.Ended;
        source.Dispose();
        return false;
    }

    /// <summary>Publish every remaining completed event and leave the terminal state readable.</summary>
    public void RunToEnd()
    {
        while (Step()) { }
    }

    public void Dispose()
    {
        EnsureNotAdvancing();
        bool ownsSource = state == SessionState.Ready;
        state = SessionState.Closed;
        if (ownsSource)
            source.Dispose();
    }

    private void EnsureNotAdvancing()
    {
        if (state == SessionState.Advancing)
            throw new InvalidOperationException("Cannot advance or close the session during a replay step.");
    }

    private enum SessionState { Ready, Advancing, Ended, Closed }
}
