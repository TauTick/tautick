namespace TauTick.MarketData;

/// <summary>The clock advances at every completed event, including those without prints.
/// ConfirmedThrough clips the day's merged monotone coverage independently of the watermark.</summary>
public readonly record struct HistoryClock(ReplayPosition Position, ulong Watermark, ulong ConfirmedThrough);

/// <summary>Execution fields needed for candle projection, in publication order.</summary>
public readonly record struct CandlePrint(ulong EventNanoseconds, long Record, long PriceNanos, uint Quantity);

/// <summary>OHLCV after a trade publication. The previous watermark tests closure at any parent width.</summary>
public readonly record struct CandleVersion(ulong Start, long Record, ulong PreviousWatermark,
    long Open, long High, long Low, long Close, long Volume, ulong FirstTime, ulong LastTime);

/// <summary>A trailing channel notice only advances exchange time at the next completed event.</summary>
public sealed record HistoryBoundary(long FirstCompletion, ulong TrailingNoticeTime)
{
    // Missing on earlier clocks that could omit channel notices before the first event.
    public ulong? FirstWatermark { get; init; }
}

public sealed record CandleSegment(HistoryOrigin? Origin, HistoryClock Clock, HistoryBoundary Boundary,
    IEnumerable<CandleVersion> Versions);

/// <summary>Completed-event projection for sources that publish coverage in exchange-time order.</summary>
public static class HistoryProjection
{
    public const ulong Minute = 60_000_000_000;
    public const ulong FifteenSeconds = Minute / 4;
    public const ulong Day = 1440 * Minute;
    public static ulong Nanos(DateTimeOffset utc) => checked((ulong)(utc.UtcTicks - DateTimeOffset.UnixEpoch.Ticks) * 100);

    public static ulong ExchangeClock(ReplayPosition position) =>
        position.IsSnapshot || position.EventNanoseconds == ulong.MaxValue ? 0 : position.EventNanoseconds;

    public static (ulong From, ulong To) Range(HistoryRequest request, TimeSpan? interval)
    {
        if (request.StartUtc.Offset != TimeSpan.Zero || request.EndUtc.Offset != TimeSpan.Zero
            || request.StartUtc < DateTimeOffset.UnixEpoch || request.EndUtc <= request.StartUtc
            || request.AsOfRecord < 0 || request.AsOf?.Record < 0
            || request.SourcePaths != null && (request.SourcePaths.Count == 0 || request.SourcePath != null
                || request.AsOf != null || request.AsOfRecord != null)
            || request.AsOf != null && request.ThroughDay != null
            || request.ThroughDay < DateOnly.FromDateTime(request.EndUtc.AddTicks(-1).Date)
            || (request.AsOfRecord != null || request.SourcePath != null)
                && (request.EndUtc.AddTicks(-1).Date != request.StartUtc.Date
                    || request.AsOf != null || request.ThroughDay != null))
            throw new ArgumentException("Expected a nonempty UTC range and one compatible source or cursor selection.");
        ulong from = Nanos(request.StartUtc), to = Nanos(request.EndUtc);
        if (interval is not { } width)
            return (from, to);
        if (width != RecordedDay.Width && !ChartTimeframes.Supports(width) && width != TimeSpan.FromMinutes(15))
            throw new ArgumentOutOfRangeException(nameof(interval));
        // Preserve complete UTC-aligned candles at both edges of an arbitrary viewport.
        ulong step = (ulong)width.Ticks * 100;
        return (from - from % step, checked(to + (step - to % step) % step));
    }

    /// <summary>First completed publication per exchange interval. A later recording can
    /// contribute a print even when its coverage starts after the requested range.</summary>
    public static bool HasVisiblePrints(IReadOnlyDictionary<ulong, long> firstPrint, long record,
        ulong from, ulong to, ulong width = Minute) => firstPrint.Any(pair => pair.Key < to && pair.Key + width > from
            && pair.Value <= record);

    public static (IReadOnlyList<TradeCoverageRange> Coverage, HistoryBoundary Boundary) Build(IOrderBookSource source,
        Action<HistoryClock>? clock, Action<PublishedTrade>? trade, Action<CandleVersion>? minute,
        CancellationToken cancellation, Dictionary<ulong, long>? firstPrint = null,
        Dictionary<ulong, long>? firstPrint15 = null, Dictionary<ulong, long>? firstCorrection15 = null)
    {
        var cursor = new SourceEventCursor(source.InstrumentId);
        var pending = new List<TradePrint>();
        var minutes = new Dictionary<ulong, Candle>();
        var coverage = new List<TradeCoverageRange>();
        long firstCompletion = 0;
        ulong watermark = 0, pendingTime = 0, confirmed = 0, firstWatermark = 0;
        while (source.TryRead(out var update))
        {
            cancellation.ThrowIfCancellationRequested();
            if (update.Trade is { } print)
            {
                if (pending.Count == 1_048_576)
                    throw new InvalidDataException("Too many trades in one unfinished event.");
                pending.Add(print);
            }
            pendingTime = Math.Max(pendingTime, ExchangeClock(update.Position));
            if (!cursor.Advance(update))
            {
                if (update.TradeCoverage != null)
                    throw new InvalidDataException("Expected coverage on the closing record.");
                continue;
            }

            if (firstCompletion == 0)
                firstCompletion = update.Position.Record;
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
            if (update.Position.Record == firstCompletion) firstWatermark = watermark;
            pendingTime = 0;
            clock?.Invoke(new(update.Position, watermark, confirmed));
            foreach (var item in pending)
            {
                trade?.Invoke(new(item, update.Position));
                ulong time = item.Position.EventNanoseconds;
                ulong start = time - time % Minute;
                if (firstPrint != null && firstPrint.TryAdd(start, update.Position.Record) && firstPrint.Count > 65_536)
                    throw new InvalidDataException("Too many distinct exchange minutes in one recording.");
                ulong quarter = time - time % FifteenSeconds;
                firstPrint15?.TryAdd(quarter, update.Position.Record);
                // Once closed locally, every later publication for this interval
                // is a correction. The crossing event itself is still on time.
                if (previous >= quarter + FifteenSeconds)
                    firstCorrection15?.TryAdd(quarter, update.Position.Record);
                if (minute == null)
                    continue;
                if (!minutes.TryGetValue(start, out var candle))
                {
                    if (minutes.Count == 65_536)
                        throw new InvalidDataException("Too many distinct exchange minutes in one recording.");
                    minutes.Add(start, candle = new Candle());
                }
                candle.Apply(new(time, update.Position.Record, item.PriceNanos, item.Quantity));
                minute(candle.Version(start, previous));
            }
            pending.Clear();
        }
        if (cursor.InsideEvent)
            throw new InvalidDataException("Recording ends inside an unfinished event.");
        return (coverage.AsReadOnly(), new(firstCompletion, pendingTime) { FirstWatermark = firstWatermark });
    }

    internal sealed class Candle
    {
        private ulong first = ulong.MaxValue, last;
        private long open, high = long.MinValue, low = long.MaxValue, close, volume;
        public long Record { get; private set; }

        public void Apply(CandlePrint print)
        {
            ulong time = print.EventNanoseconds;
            long price = print.PriceNanos;
            // Input is in source order. The first tie opens and the last tie closes.
            if (time < first)
                (first, open) = (time, price);
            if (time >= last)
                (last, close) = (time, price);
            high = Math.Max(high, price);
            low = Math.Min(low, price);
            volume = checked(volume + print.Quantity);
            Record = print.Record;
        }

        public CandleVersion Version(ulong start, ulong previous) =>
            new(start, Record, previous, open, high, low, close, volume, first, last);
    }

    /// <summary>One contribution per priced interval in the selected exchange day.
    /// The watermark is monotone, so only the last visible publication in each bucket
    /// needs a clock lookup. Its own event may close the interval without correcting it.</summary>
    public static CandleVersion[] FifteenSecondVersions(IEnumerable<PublishedTrade> visibleTrades,
        Func<long, HistoryClock> clockAt) =>
        FifteenSecondVersions(visibleTrades.Select(t => new CandlePrint(t.Print.Position.EventNanoseconds,
            t.VisibleAt.Record, t.Print.PriceNanos, t.Print.Quantity)), (_, record) => clockAt(record - 1).Watermark);

    /// <summary>The sparse index tests local closure at the last visible publication.
    /// For this width the interval end is a sufficient lower bound on the previous
    /// watermark. Bars also considers watermarks and notices from earlier recordings.</summary>
    public static CandleVersion[] FifteenSecondVersions(IEnumerable<CandlePrint> trades, HistoryClock clock,
        ulong from, ulong to, IReadOnlyDictionary<ulong, long> firstCorrection) =>
        FifteenSecondVersions(trades.Where(t => t.Record <= clock.Position.Record
            && t.EventNanoseconds >= from && t.EventNanoseconds < to), (start, record) =>
            firstCorrection.TryGetValue(start, out long first) && record >= first ? start + FifteenSeconds : 0);

    private static CandleVersion[] FifteenSecondVersions(IEnumerable<CandlePrint> visibleTrades,
        Func<ulong, long, ulong> previousWatermark)
    {
        var candles = new Dictionary<ulong, Candle>();
        foreach (var trade in visibleTrades)
        {
            ulong time = trade.EventNanoseconds;
            ulong start = time - time % FifteenSeconds;
            if (!candles.TryGetValue(start, out var candle))
                candles.Add(start, candle = new Candle());
            candle.Apply(trade);
        }
        return candles.Select(pair => pair.Value.Version(pair.Key, previousWatermark(pair.Key, pair.Value.Record))).ToArray();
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

    public static IReadOnlyList<TradeCoverageRange> MergeCoverage(IEnumerable<TradeCoverageRange> ranges)
        => Array.AsReadOnly(SessionTradeHistory.MergeCoverage(ranges));

    // The accumulator holds one exchange day. Each recording supplies cumulative versions
    // of its own contribution only, so a change of revision never requires rewriting a neighbor.
    public static IEnumerable<TimeBarInterval> Bars(IReadOnlyList<CandleSegment> segments,
        IReadOnlyList<TradeCoverageRange> coverage, ulong from, ulong to, TimeSpan interval)
    {
        ulong width = (ulong)interval.Ticks * 100;
        ulong watermark = 0, pendingTime = 0;
        ulong step = Math.Min(width, Minute);
        var contributions = new Dictionary<ulong, CandleVersion>();
        var corrections = new Dictionary<ulong, (int Segment, long Record)>();
        var sources = new Dictionary<ulong, BarContributors>();
        for (int i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            BarContributors? single = null;
            // The first event publishes the preceding recording's trailing notice.
            // Only later events can correct a candle closed by that publication.
            // Older minute files may predate the clock's initial channel notices.
            ulong afterFirst = Math.Max(Math.Max(watermark, pendingTime), segment.Boundary.FirstWatermark ?? 0);
            var latest = new Dictionary<ulong, CandleVersion>();
            foreach (var row in segment.Versions)
                if (row.Record <= segment.Clock.Position.Record && row.Start >= from && row.Start < to)
                    latest[row.Start] = row;

            foreach (var (start, row) in latest)
            {
                // The first requested edge is the anchor, also for an overnight session.
                ulong parent = start - (start - from) % width;
                if (segments.Count > 1)
                {
                    if (!sources.TryGetValue(parent, out var previousSources))
                        sources[parent] = single ??= new([i]);
                    else if (previousSources.Segments[^1] != i)
                        sources[parent] = new([.. previousSources.Segments, i]);
                }
                // The latest print has the greatest pre-publication watermark. A newer
                // recording always wins over a higher record number in an older one.
                ulong preceding = row.Record == segment.Boundary.FirstCompletion ? watermark : afterFirst;
                if (Math.Max(preceding, row.PreviousWatermark) >= parent + width
                    && (!corrections.TryGetValue(parent, out var previous) || previous.Segment < i
                        || previous.Record < row.Record))
                    corrections[parent] = (i, row.Record);

                contributions[start] = contributions.TryGetValue(start, out var earlier) ? Merge(earlier, row) : row;
            }
            if (segment.Clock.Position.Record != 0)
            {
                watermark = Math.Max(afterFirst, segment.Clock.Watermark);
                pendingTime = segment.Boundary.TrailingNoticeTime;
            }
        }

        var ranges = coverage.Where(r => r.EndNanoseconds > from && r.StartNanoseconds < to).ToArray();
        for (ulong start = from; start < to; start += width)
        {
            var utc = DateTimeOffset.UnixEpoch.AddTicks((long)(start / 100));
            Bar? values = null;
            for (ulong child = start; child < start + width; child += step)
            {
                if (!contributions.TryGetValue(child, out var row))
                    continue;
                const decimal scale = 1_000_000_000m;
                values = new Bar(utc, interval, values?.Open ?? row.Open / scale,
                    Math.Max(values?.High ?? decimal.MinValue, row.High / scale),
                    Math.Min(values?.Low ?? decimal.MaxValue, row.Low / scale), row.Close / scale,
                    checked((values?.Volume ?? 0) + row.Volume));
            }
            bool corrected = corrections.TryGetValue(start, out var correction);
            yield return new(utc, interval, values, SessionTradeHistory.Coverage(ranges, start, start + width),
                watermark >= start + width, corrected ? correction.Record : null)
            {
                Contributors = sources.GetValueOrDefault(start),
                CorrectionOrigin = corrected ? segments[correction.Segment].Origin : null
            };
        }
    }

    private static CandleVersion Merge(CandleVersion earlier, CandleVersion later) => later with
    {
        Open = earlier.FirstTime <= later.FirstTime ? earlier.Open : later.Open,
        Close = earlier.LastTime > later.LastTime ? earlier.Close : later.Close,
        FirstTime = Math.Min(earlier.FirstTime, later.FirstTime),
        LastTime = Math.Max(earlier.LastTime, later.LastTime),
        High = Math.Max(earlier.High, later.High),
        Low = Math.Min(earlier.Low, later.Low),
        Volume = checked(earlier.Volume + later.Volume)
    };
}
