namespace TauTick.MarketData;

/// <summary>Incremental exchange-time buckets for the forward-only inspector. A late
/// record can revisit any bucket. Only a completed event publishes a new observation.</summary>
internal sealed class CursorCandleIndex
{
    private const ulong Width = 15_000_000_000;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);
    private readonly Dictionary<ulong, Bucket> buckets = [];
    // Disjoint, non-adjacent half-open ranges, sorted by both start and end.
    private readonly List<(ulong Start, ulong End)> coverage = [];
    private ulong watermark;
    private ulong currentTime = ulong.MaxValue;
    private TimeBarInterval? current;
    public TimeBarInterval? Current => currentTime == ulong.MaxValue ? null : current ??= At(Start(currentTime));

    public TimeBarInterval Read(DateTimeOffset start)
    {
        if (start.Offset != TimeSpan.Zero || start < DateTimeOffset.UnixEpoch || start.Ticks % Interval.Ticks != 0)
            throw new ArgumentException("Expected a UTC-aligned 15-second interval.", nameof(start));
        return At(checked((ulong)(start - DateTimeOffset.UnixEpoch).Ticks * 100));
    }

    public void Publish(ReplayPosition cursor, List<TradePrint> trades, List<TradeCoverageRange> ranges,
        ulong previousWatermark, ulong watermark)
    {
        foreach (var trade in trades)
        {
            ulong start = Start(trade.Position.EventNanoseconds);
            if (!buckets.TryGetValue(start, out var bucket))
                buckets.Add(start, bucket = new Bucket());
            bucket.Add(trade, start, previousWatermark >= End(start) ? cursor.Record : null);
        }
        foreach (var range in ranges)
            Include(range.StartNanoseconds, range.EndNanoseconds);

        current = null;
        currentTime = cursor.EventNanoseconds;
        this.watermark = watermark;
    }

    private TimeBarInterval At(ulong from)
    {
        ulong to = End(from);
        buckets.TryGetValue(from, out var current);
        return new TimeBarInterval(Utc(from), Interval, current?.Values, CoverageAt(from, to),
            watermark >= to, current?.Correction);
    }

    private static ulong Start(ulong time) => time - time % Width;
    // MaxValue is reserved for missing clock values and cannot be an observed watermark.
    private static ulong End(ulong start) => start > ulong.MaxValue - Width ? ulong.MaxValue : start + Width;
    private static DateTimeOffset Utc(ulong start) => DateTimeOffset.UnixEpoch.AddTicks((long)(start / 100));

    private sealed class Bucket
    {
        public Bar? Values { get; private set; }
        public long? Correction { get; private set; }
        private ulong earliest, latest;

        public void Add(TradePrint trade, ulong start, long? correction)
        {
            decimal price = trade.PriceNanos / 1_000_000_000m;
            ulong time = trade.Position.EventNanoseconds;
            if (Values is not { } prior)
            {
                Values = new Bar(Utc(start), Interval, price, price, price, price, trade.Quantity);
                earliest = latest = time;
            }
            else
            {
                // For equal exchange times the first print keeps the open; the later
                // source record sets the close. Prints arrive in source order.
                Values = new Bar(prior.StartUtc, Interval, time < earliest ? price : prior.Open,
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
