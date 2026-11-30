namespace TauTick.MarketData;

/// <summary>Incremental exchange-time buckets for the forward-only inspector. A late
/// record can revisit any bucket. Only a completed event publishes a new observation.</summary>
internal sealed class CursorCandleIndex(TimeSpan interval, ulong from = 0, ulong to = ulong.MaxValue, bool footprints = false)
{
    private readonly ulong width = checked((ulong)interval.Ticks * 100);
    private readonly Dictionary<ulong, Bucket> buckets = [];
    // Disjoint, non-adjacent half-open ranges, sorted by both start and end.
    private readonly List<(ulong Start, ulong End)> coverage = [];
    private ulong watermark;
    private ulong currentTime = ulong.MaxValue;
    private TimeBarInterval? current;
    // Half-open exchange times whose prices, coverage or closed state may have changed
    // at the last completed event. Consumers clip this bound to their displayed period.
    public (ulong Start, ulong End) Changes { get; private set; }
    public TimeBarInterval? Current => currentTime == ulong.MaxValue ? null : current ??= At(Start(currentTime));

    public TimeBarInterval Read(DateTimeOffset start)
    {
        if (start.Offset != TimeSpan.Zero || start < DateTimeOffset.UnixEpoch || start.Ticks % interval.Ticks != 0)
            throw new ArgumentException("Expected a UTC-aligned cursor interval.", nameof(start));
        return At(checked((ulong)(start - DateTimeOffset.UnixEpoch).Ticks * 100));
    }

    public PriceLevels ReadLevels(DateTimeOffset start)
    {
        if (!footprints) throw new InvalidOperationException("Footprint collection is disabled.");
        if (start.Offset != TimeSpan.Zero || start < DateTimeOffset.UnixEpoch || start.Ticks % interval.Ticks != 0)
            throw new ArgumentException("Expected a UTC-aligned footprint interval.", nameof(start));
        return buckets.TryGetValue(checked((ulong)(start - DateTimeOffset.UnixEpoch).Ticks * 100), out var bucket)
            ? bucket.Levels : PriceLevels.Empty;
    }

    public void Publish(ReplayPosition cursor, List<TradePrint> trades, List<TradeCoverageRange> ranges,
        ulong previousWatermark, ulong watermark)
    {
        ulong first = ulong.MaxValue, end = 0;
        if (Start(previousWatermark) < Start(watermark))
        {
            first = Start(previousWatermark);
            end = Start(watermark);
        }
        foreach (var trade in trades)
        {
            if (trade.Position.EventNanoseconds < from || trade.Position.EventNanoseconds >= to)
                continue;
            ulong start = Start(trade.Position.EventNanoseconds);
            first = Math.Min(first, start);
            end = Math.Max(end, End(start));
            if (!buckets.TryGetValue(start, out var bucket))
                buckets.Add(start, bucket = new Bucket(interval));
            if (footprints) bucket.Levels = bucket.Levels.Add(FootprintLevel.From(trade));
            bucket.Add(trade, start, previousWatermark >= End(start) ? cursor.Record : null);
        }
        foreach (var range in ranges)
        {
            ulong start = Math.Max(from, range.StartNanoseconds);
            ulong stop = Math.Min(to, range.EndNanoseconds);
            if (start >= stop) continue;
            first = Math.Min(first, start);
            end = Math.Max(end, stop);
            Include(start, stop);
        }
        Changes = first < end ? (first, end) : default;

        current = null;
        currentTime = cursor.EventNanoseconds;
        this.watermark = watermark;
    }

    private TimeBarInterval At(ulong from)
    {
        ulong to = End(from);
        buckets.TryGetValue(from, out var current);
        return new TimeBarInterval(Utc(from), interval, current?.Values, CoverageAt(from, to),
            watermark >= to, current?.Correction);
    }

    private ulong Start(ulong time) => time - time % width;
    // MaxValue is reserved for missing clock values and cannot be an observed watermark.
    private ulong End(ulong start) => start > ulong.MaxValue - width ? ulong.MaxValue : start + width;
    private static DateTimeOffset Utc(ulong start) => DateTimeOffset.UnixEpoch.AddTicks((long)(start / 100));

    private sealed class Bucket(TimeSpan interval)
    {
        public PriceLevels Levels { get; set; } = PriceLevels.Empty;
        public Bar? Values { get; private set; }
        public long? Correction { get; private set; }
        private ulong earliest, latest;

        public void Add(TradePrint trade, ulong start, long? correction)
        {
            decimal price = trade.PriceNanos / 1_000_000_000m;
            ulong time = trade.Position.EventNanoseconds;
            if (Values is not { } prior)
            {
                Values = new Bar(Utc(start), interval, price, price, price, price, trade.Quantity);
                earliest = latest = time;
            }
            else
            {
                // For equal exchange times the first print keeps the open; the later
                // source record sets the close. Prints arrive in source order.
                Values = new Bar(prior.StartUtc, interval, time < earliest ? price : prior.Open,
                    Math.Max(prior.High, price), Math.Min(prior.Low, price), time >= latest ? price : prior.Close,
                    checked(prior.Volume + trade.Quantity));
                earliest = Math.Min(earliest, time);
                latest = Math.Max(latest, time);
            }
            if (correction.HasValue) Correction = correction;
        }
    }

    private int FirstEndingAtOrAfter(ulong time)
    {
        int lo = 0, hi = coverage.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (coverage[mid].End < time) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private void Include(ulong start, ulong end)
    {
        int first = FirstEndingAtOrAfter(start);
        if (first == coverage.Count || coverage[first].Start > end)
        {
            coverage.Insert(first, (start, end));
            return;
        }
        start = Math.Min(start, coverage[first].Start);
        end = Math.Max(end, coverage[first].End);
        int next = first + 1;
        while (next < coverage.Count && coverage[next].Start <= end)
            end = Math.Max(end, coverage[next++].End);
        coverage[first] = (start, end);
        coverage.RemoveRange(first + 1, next - first - 1);
    }

    private TradeCoverageStatus CoverageAt(ulong from, ulong to)
    {
        int i = FirstEndingAtOrAfter(from + 1);
        if (i == coverage.Count || coverage[i].Start >= to) return TradeCoverageStatus.Missing;
        return coverage[i].Start <= from && coverage[i].End >= to
            ? TradeCoverageStatus.Complete : TradeCoverageStatus.Partial;
    }
}
