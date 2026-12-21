namespace TauTick.MarketData;

/// <summary>The clock advances at every completed event, including those without prints.
/// ConfirmedThrough clips the day's merged monotone coverage independently of the watermark.</summary>
public readonly record struct HistoryClock(ReplayPosition Position, ulong Watermark, ulong ConfirmedThrough);

/// <summary>OHLCV after a trade publication. The previous watermark tests closure at any parent width.</summary>
public readonly record struct MinuteVersion(ulong Start, long Record, ulong PreviousWatermark,
    long Open, long High, long Low, long Close, long Volume);

/// <summary>Single UTC day projection for sources that publish coverage in exchange-time order.</summary>
public static class HistoryProjection
{
    public const ulong Minute = 60_000_000_000;
    public const ulong Day = 1440 * Minute;
    public static ulong Nanos(DateTimeOffset utc) => checked((ulong)(utc.Ticks - DateTimeOffset.UnixEpoch.Ticks) * 100);

    public static (ulong From, ulong To) Range(HistoryRequest request, TimeSpan? interval)
    {
        if (request.StartUtc.Offset != TimeSpan.Zero || request.EndUtc.Offset != TimeSpan.Zero
            || request.StartUtc < DateTimeOffset.UnixEpoch || request.EndUtc <= request.StartUtc
            || request.EndUtc.AddTicks(-1).Date != request.StartUtc.Date || request.AsOfRecord < 0)
            throw new ArgumentException("Expected a nonempty UTC range within one day and a nonnegative cursor.");
        ulong from = Nanos(request.StartUtc), to = Nanos(request.EndUtc);
        if (interval is not { } width)
            return (from, to);
        if (!ChartTimeframes.Supports(width) && width != TimeSpan.FromMinutes(15))
            throw new ArgumentOutOfRangeException(nameof(interval));
        // Preserve complete UTC-aligned candles at both edges of an arbitrary viewport.
        ulong step = (ulong)width.Ticks * 100;
        return (from - from % step, checked(to + (step - to % step) % step));
    }

    public static IReadOnlyList<TradeCoverageRange> Build(IOrderBookSource source, ulong dayStart,
        Action<HistoryClock>? clock, Action<PublishedTrade>? trade, Action<MinuteVersion>? minute,
        CancellationToken cancellation)
    {
        var cursor = new SourceEventCursor(source.InstrumentId);
        var pending = new List<TradePrint>();
        var minutes = new Dictionary<ulong, Candle>();
        var coverage = new List<TradeCoverageRange>();
        ulong watermark = 0, pendingTime = 0, confirmed = 0;
        while (source.TryRead(out var update))
        {
            cancellation.ThrowIfCancellationRequested();
            if (update.Trade is { } print)
            {
                if (pending.Count == 1_048_576)
                    throw new InvalidDataException("Too many trades in one unfinished event.");
                pending.Add(print);
            }
            if (!update.Position.IsSnapshot && update.Position.EventNanoseconds != ulong.MaxValue)
                pendingTime = Math.Max(pendingTime, update.Position.EventNanoseconds);
            if (!cursor.Advance(update))
            {
                if (update.TradeCoverage != null)
                    throw new InvalidDataException("Expected coverage on the closing record.");
                continue;
            }

            ulong previous = watermark;
            if (update.TradeCoverage is { } range)
            {
                if (range.StartNanoseconds < confirmed)
                    throw new InvalidDataException("Expected ordered, non-overlapping coverage.");
                if (coverage.Count != 0 && range.StartNanoseconds == confirmed)
                    coverage[^1] = new(coverage[^1].StartNanoseconds, range.EndNanoseconds);
                else
                {
                    if (coverage.Count == 65_536)
                        throw new InvalidDataException("Too many coverage gaps in one recording.");
                    coverage.Add(range);
                }
                confirmed = range.EndNanoseconds;
            }
            watermark = Math.Max(watermark, Math.Max(pendingTime, confirmed));
            pendingTime = 0;
            clock?.Invoke(new(update.Position, watermark, confirmed));
            foreach (var item in pending)
            {
                trade?.Invoke(new(item, update.Position));
                ulong time = item.Position.EventNanoseconds;
                if (minute == null || time < dayStart || time - dayStart >= Day)
                    continue;
                ulong start = time - time % Minute;
                if (!minutes.TryGetValue(start, out var candle))
                    minutes.Add(start, candle = new Candle());
                minute(candle.Apply(start, item, update.Position.Record, previous));
            }
            pending.Clear();
        }
        if (cursor.InsideEvent)
            throw new InvalidDataException("Recording ends inside an unfinished event.");
        return coverage.AsReadOnly();
    }

    private sealed class Candle
    {
        private ulong first = ulong.MaxValue, last;
        private long open, high = long.MinValue, low = long.MaxValue, close, volume;

        public MinuteVersion Apply(ulong start, TradePrint print, long record, ulong previous)
        {
            ulong time = print.Position.EventNanoseconds;
            long price = print.PriceNanos;
            // Input is in source order. The first tie opens and the last tie closes.
            if (time < first)
                (first, open) = (time, price);
            if (time >= last)
                (last, close) = (time, price);
            high = Math.Max(high, price);
            low = Math.Min(low, price);
            volume = checked(volume + print.Quantity);
            return new(start, record, previous, open, high, low, close, volume);
        }
    }

    public static IReadOnlyList<TradeCoverageRange> VisibleCoverage(IEnumerable<TradeCoverageRange> ranges,
        HistoryClock clock, ulong from, ulong to) =>
        Array.AsReadOnly(ranges.Where(r => r.StartNanoseconds < Math.Min(to, clock.ConfirmedThrough)
                && r.EndNanoseconds > from && from < clock.ConfirmedThrough)
            .Select(r => new TradeCoverageRange(Math.Max(from, r.StartNanoseconds),
                Math.Min(Math.Min(to, clock.ConfirmedThrough), r.EndNanoseconds))).ToArray());

    public static IEnumerable<PublishedTrade> Trades(IEnumerable<PublishedTrade> rows, HistoryClock clock,
        ulong from, ulong to) => rows.Where(row => row.VisibleAt.Record <= clock.Position.Record
            && row.Print.Position.EventNanoseconds >= from && row.Print.Position.EventNanoseconds < to);

    public static IEnumerable<TimeBarInterval> Bars(IEnumerable<MinuteVersion> rows, HistoryClock clock,
        IReadOnlyList<TradeCoverageRange> coverage, ulong from, ulong to, TimeSpan interval)
    {
        var latest = new Dictionary<ulong, MinuteVersion>();
        foreach (var row in rows)
            if (row.Record <= clock.Position.Record && row.Start >= from && row.Start < to)
                latest[row.Start] = row;

        ulong width = (ulong)interval.Ticks * 100;
        var ranges = coverage.ToArray();
        for (ulong start = from; start < to; start += width)
        {
            var utc = DateTimeOffset.UnixEpoch.AddTicks((long)(start / 100));
            Bar? values = null;
            long? correction = null;
            for (ulong m = start; m < start + width; m += Minute)
            {
                if (!latest.TryGetValue(m, out var row))
                    continue;
                const decimal scale = 1_000_000_000m;
                values = new Bar(utc, interval, values?.Open ?? row.Open / scale,
                    Math.Max(values?.High ?? decimal.MinValue, row.High / scale),
                    Math.Min(values?.Low ?? decimal.MaxValue, row.Low / scale), row.Close / scale,
                    checked((values?.Volume ?? 0) + row.Volume));
                // Watermarks are monotone. If any print corrected this parent, the latest one did too.
                if (row.PreviousWatermark >= start + width)
                    correction = Math.Max(correction ?? 0, row.Record);
            }
            yield return new(utc, interval, values, SessionTradeHistory.Coverage(ranges, start, start + width),
                clock.Watermark >= start + width, correction);
        }
    }
}
