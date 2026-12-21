namespace TauTick.MarketData;

/// <summary>Single-writer, in-memory publication history. Queries allocate owned results;
/// unfinished events never enter history. No provider interpretation belongs here.</summary>
internal sealed class SessionTradeHistory(string symbol, uint instrumentId, CursorCandleIndex? candleIndex,
    Guid sessionId = default)
{
    private readonly List<TradePrint> pendingTrades = [];
    private readonly List<TradeCoverageRange> pendingCoverage = [];
    private readonly List<CompletedEvent> events = [];
    private ulong? pendingTime;
    private bool hasWatermark;
    private ulong watermark;
    internal IReadOnlyList<CursorCandleIndex> AdditionalIndexes { get; set; } = [];
    public PublishedTrade? LatestTrade { get; private set; }

    public ulong? Watermark => hasWatermark ? watermark : null;
    public event Action<PublishedTrade>? TradePublished;

    public void Apply(in OrderBookUpdate update, bool complete)
    {
        if (update.Trade is { } trade)
        {
            if (trade.InstrumentId != instrumentId || trade.Position != update.Position
                || trade.Quantity == 0 || trade.PriceNanos == long.MaxValue
                || trade.Position.EventNanoseconds == ulong.MaxValue)
                throw new ArgumentException("Invalid normalized trade print.", nameof(update));
            pendingTrades.Add(trade);
        }
        if (update.TradeCoverage is { } coverage)
            pendingCoverage.Add(coverage);
        if (!update.Position.IsSnapshot && update.Position.EventNanoseconds != ulong.MaxValue)
            pendingTime = Math.Max(pendingTime ?? 0, update.Position.EventNanoseconds);
        if (!complete)
            return;

        ulong previous = watermark;
        hasWatermark |= pendingTime.HasValue || pendingCoverage.Count > 0;
        watermark = Math.Max(watermark, pendingTime ?? 0);
        foreach (var range in pendingCoverage)
            watermark = Math.Max(watermark, range.EndNanoseconds);
        if (candleIndex is null)
            events.Add(new CompletedEvent(update.Position, previous, watermark,
                pendingTrades.ToArray(), pendingCoverage.ToArray()));
        else
            candleIndex.Publish(update.Position, pendingTrades, pendingCoverage, previous, watermark);
        foreach (var index in AdditionalIndexes)
            index.Publish(update.Position, pendingTrades, pendingCoverage, previous, watermark);
        if (pendingTrades.Count > 0)
            LatestTrade = new PublishedTrade(pendingTrades[^1], update.Position);
        if (TradePublished is { } publish)
            foreach (var print in pendingTrades)
                publish(new PublishedTrade(print, update.Position));
        pendingTrades.Clear();
        pendingCoverage.Clear();
        pendingTime = null;
    }

    public IReadOnlyList<PublishedTrade> ReadTrades(long? asOfRecord)
    {
        var visible = VisibleEvents(asOfRecord);
        return Array.AsReadOnly(visible.SelectMany(e => e.Trades.Select(t => new PublishedTrade(t, e.Position))).ToArray());
    }

    public TimeBarFootprint ReadFootprint(TimeSpan interval, DateTimeOffset startUtc, long? asOfRecord)
    {
        var levels = new SortedDictionary<long, FootprintLevel>();
        void AddLevelVolume(TradePrint trade)
        {
            if (!levels.TryGetValue(trade.PriceNanos, out var level))
                level = new FootprintLevel(trade.PriceNanos, 0, 0, 0);
            levels[trade.PriceNanos] = trade.AggressorSide switch
            {
                OrderSide.Bid => level with { BuyVolume = checked(level.BuyVolume + trade.Quantity) },
                OrderSide.Ask => level with { SellVolume = checked(level.SellVolume + trade.Quantity) },
                _ => level with { UnknownVolume = checked(level.UnknownVolume + trade.Quantity) }
            };
        }

        var series = ReadBars(interval, startUtc, startUtc + interval, asOfRecord, rollupFromMinutes: false,
            collectTrade: AddLevelVolume);
        return new TimeBarFootprint(series.SessionId, series.Symbol, series.InstrumentId, series.AsOf, series.Bars[0],
            Array.AsReadOnly(levels.Values.ToArray()));
    }

    public TimeBarSeries ReadBars(TimeSpan interval, DateTimeOffset startUtc, DateTimeOffset endUtc,
        long? asOfRecord, bool rollupFromMinutes, Action<TradePrint>? collectTrade = null)
    {
        if (interval != RecordedDay.Width && interval != TimeSpan.FromMinutes(15) && !ChartTimeframes.Supports(interval))
            throw new ArgumentOutOfRangeException(nameof(interval));
        if (startUtc.Offset != TimeSpan.Zero || endUtc.Offset != TimeSpan.Zero
            || startUtc < DateTimeOffset.UnixEpoch || endUtc <= startUtc
            || startUtc.Ticks % interval.Ticks != 0 || endUtc.Ticks % interval.Ticks != 0)
            throw new ArgumentException("Request aligned, nonempty UTC intervals after the Unix epoch.");
        if (rollupFromMinutes && interval < TimeSpan.FromMinutes(5))
            throw new ArgumentException("Minute rollups require an interval of at least five minutes.");
        var visible = VisibleEvents(asOfRecord);
        ulong through = visible.Count == 0 ? 0 : visible[^1].Watermark;
        var ranges = MergeCoverage(visible.SelectMany(e => e.Coverage));
        ulong rangeStart = Nanoseconds(startUtc), rangeEnd = Nanoseconds(endUtc);
        var trades = visible.SelectMany(e => e.Trades.Select(t => (Trade: t, Event: e)))
            .Where(t => t.Trade.Position.EventNanoseconds >= rangeStart && t.Trade.Position.EventNanoseconds < rangeEnd)
            .OrderBy(t => t.Trade.Position.EventNanoseconds).ThenBy(t => t.Trade.Position.Record).ToArray();
        TimeSpan inputInterval = rollupFromMinutes ? TimeSpan.FromMinutes(1) : interval;
        var bars = new List<TimeBarInterval>();
        int tradeIndex = 0;
        for (var start = startUtc; start < endUtc; start += inputInterval)
        {
            ulong from = Nanoseconds(start), to = Nanoseconds(start + inputInterval);
            Bar? values = null;
            long? correction = null;
            while (tradeIndex < trades.Length && trades[tradeIndex].Trade.Position.EventNanoseconds < to)
            {
                var (trade, publication) = trades[tradeIndex++];
                collectTrade?.Invoke(trade);
                decimal price = trade.PriceNanos / 1_000_000_000m;
                values = values is null ? new Bar(start, inputInterval, price, price, price, price, trade.Quantity)
                    : new Bar(start, inputInterval, values.Open, Math.Max(values.High, price),
                        Math.Min(values.Low, price), price, checked(values.Volume + trade.Quantity));
                // For rollups, correction means the target interval had already closed.
                ulong targetEnd = Nanoseconds(new DateTimeOffset(start.Ticks - start.Ticks % interval.Ticks,
                    TimeSpan.Zero) + interval);
                if (publication.PreviousWatermark >= targetEnd)
                    correction = Math.Max(correction ?? 0, publication.Position.Record);
            }
            bars.Add(new TimeBarInterval(start, inputInterval, values, Coverage(ranges, from, to),
                through >= to, correction));
        }
        if (rollupFromMinutes)
            bars = Rollup(bars, interval);
        return new TimeBarSeries(symbol, instrumentId, visible.Count == 0 ? null : visible[^1].Position, interval, bars)
            { SessionId = sessionId };
    }

    private List<CompletedEvent> VisibleEvents(long? asOfRecord)
    {
        long last = events.Count == 0 ? 0 : events[^1].Position.Record;
        long requested = asOfRecord ?? last;
        if (requested < 0 || requested > last)
            throw new ArgumentOutOfRangeException(nameof(asOfRecord), "Cannot query beyond the published cursor.");
        return events.TakeWhile(e => e.Position.Record <= requested).ToList();
    }

    internal static TradeCoverageStatus Coverage(TradeCoverageRange[] ranges, ulong from, ulong to)
    {
        ulong coveredThrough = from;
        bool any = false, hole = false;
        foreach (var range in ranges)
        {
            if (range.EndNanoseconds <= from || range.StartNanoseconds >= to)
                continue;
            any = true;
            if (range.StartNanoseconds > coveredThrough)
                hole = true;
            coveredThrough = Math.Max(coveredThrough, range.EndNanoseconds);
        }
        return !hole && coveredThrough >= to ? TradeCoverageStatus.Complete
            : any ? TradeCoverageStatus.Partial : TradeCoverageStatus.Missing;
    }

    internal static TradeCoverageRange[] MergeCoverage(IEnumerable<TradeCoverageRange> ranges)
    {
        var merged = new List<TradeCoverageRange>();
        foreach (var range in ranges.OrderBy(r => r.StartNanoseconds))
        {
            if (merged.Count > 0 && range.StartNanoseconds <= merged[^1].EndNanoseconds)
                merged[^1] = new TradeCoverageRange(merged[^1].StartNanoseconds,
                    Math.Max(merged[^1].EndNanoseconds, range.EndNanoseconds));
            else
                merged.Add(range);
        }
        return merged.ToArray();
    }

    private static List<TimeBarInterval> Rollup(List<TimeBarInterval> minutes, TimeSpan interval)
    {
        var result = new List<TimeBarInterval>();
        foreach (var group in minutes.Chunk((int)interval.TotalMinutes))
        {
            var priced = group.Where(b => b.Values is not null).Select(b => b.Values!).ToArray();
            Bar? values = priced.Length == 0 ? null : new Bar(group[0].StartUtc, interval,
                priced[0].Open, priced.Max(b => b.High), priced.Min(b => b.Low), priced[^1].Close,
                priced.Aggregate(0L, (sum, b) => checked(sum + b.Volume)));
            var coverage = group.All(b => b.Coverage == TradeCoverageStatus.Complete) ? TradeCoverageStatus.Complete
                : group.All(b => b.Coverage == TradeCoverageStatus.Missing) ? TradeCoverageStatus.Missing : TradeCoverageStatus.Partial;
            result.Add(new TimeBarInterval(group[0].StartUtc, interval, values, coverage,
                group.All(b => b.IsClosed), group.Max(b => b.CorrectionRecord)));
        }
        return result;
    }

    private static ulong Nanoseconds(DateTimeOffset time) => checked((ulong)(time.Ticks - DateTimeOffset.UnixEpoch.Ticks) * 100);
    private sealed record CompletedEvent(ReplayPosition Position, ulong PreviousWatermark, ulong Watermark,
        TradePrint[] Trades, TradeCoverageRange[] Coverage);
}
