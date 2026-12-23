namespace TauTick.MarketData;

public enum ActivityKind { Tick, Range }

public sealed record ActivitySession(DateTimeOffset Start, TradeCoverageStatus? Warmup, TradeCoverageStatus Selection);
public sealed record ActivitySeries(IReadOnlyList<ActivityBar> Bars, IReadOnlyList<ActivitySession> Sessions);

/// <summary>Ordinal bars retain exact print identities. Two bars can start in one event.</summary>
public sealed record ActivityBar(DateTimeOffset Session, PublishedTrade First, PublishedTrade Last,
    decimal Open, decimal High, decimal Low, decimal Close, long Volume, int Prints,
    bool Partial, PriceLevels Levels)
{
    public ulong LatestExchangeNanoseconds { get; init; }
    public TradeCoverageStatus Coverage { get; init; }
}

public static class ResearchBars
{
    private const decimal Scale = 1_000_000_000m;

    // One row per observed price, including executions off the nominal tick grid.
    public static long RowSize(int rowTicks, long? tickNanos)
    {
        if (rowTicks < 1) throw new ArgumentOutOfRangeException(nameof(rowTicks));
        if (rowTicks == 1) return 1;
        if (tickNanos is null or <= 0)
            throw new ArgumentException("Supply the contract tick size before saving, or set ticks per row to 1 for exact prices.");
        return checked(rowTicks * tickNanos.Value);
    }

    public static PriceLevels AddPrint(this PriceLevels levels, TradePrint print, long rowNanos)
    {
        if (rowNanos <= 0) throw new ArgumentOutOfRangeException(nameof(rowNanos));
        var level = FootprintLevel.From(print);
        // Mathematical floor also for negative futures prices.
        long price = checked((long)(decimal.Floor((decimal)level.PriceNanos / rowNanos) * rowNanos));
        return levels.Add(level with { PriceNanos = price }, rowNanos);
    }

    public static void AddFootprints(Dictionary<DateTimeOffset, PriceLevels> levels, IEnumerable<PublishedTrade> trades,
        TimeSpan width, long rowNanos, CancellationToken stop = default)
    {
        ulong step = checked((ulong)width.Ticks * 100);
        foreach (var trade in trades)
        {
            stop.ThrowIfCancellationRequested();
            ulong time = trade.Print.Position.EventNanoseconds;
            var key = DateTimeOffset.UnixEpoch.AddTicks((long)((time - time % step) / 100));
            levels[key] = levels.GetValueOrDefault(key, PriceLevels.Empty).AddPrint(trade.Print, rowNanos);
        }
    }

    public static DateTimeOffset SessionStart(DateTimeOffset time, TimeOnly anchor)
    {
        var start = new DateTimeOffset(time.UtcDateTime.Date.Add(anchor.ToTimeSpan()), TimeSpan.Zero);
        return start > time ? start.AddDays(-1) : start;
    }

    /// <summary>Fixed UTC sessions. Consume prints in publication order within each session.
    /// No print splitting, synthetic gap bars or reuse of the threshold-crossing print.</summary>
    public static ActivitySeries Activity(HistoryBatch<PublishedTrade> trades,
        DateTimeOffset from, DateTimeOffset until, TimeOnly anchor,
        ActivityKind kind, int size, long tickNanos, int rowTicks, CancellationToken stop = default)
    {
        if (size <= 0 || tickNanos <= 0 || rowTicks <= 0) throw new ArgumentOutOfRangeException(nameof(size));
        long rowNanos = RowSize(rowTicks, tickNanos);
        var sessions = new Dictionary<DateTimeOffset, List<ActivityBar>>();
        foreach (var trade in trades.Rows)
        {
            stop.ThrowIfCancellationRequested();
            var print = trade.Print;
            var start = SessionStart(DateTimeOffset.UnixEpoch.AddTicks((long)(print.Position.EventNanoseconds / 100)), anchor);
            if (!sessions.TryGetValue(start, out var bars)) sessions[start] = bars = [];
            decimal price = print.PriceNanos / Scale;
            if (bars.Count == 0 || !bars[^1].Partial)
                bars.Add(new(start, trade, trade, price, price, price, price, 0, 0, true, PriceLevels.Empty));
            var bar = bars[^1];
            var high = Math.Max(price, bar.High);
            var low = Math.Min(price, bar.Low);
            bars[^1] = bar with
            {
                Last = trade, High = high, Low = low, Close = price,
                LatestExchangeNanoseconds = Math.Max(bar.LatestExchangeNanoseconds, print.Position.EventNanoseconds),
                Volume = checked(bar.Volume + print.Quantity), Prints = bar.Prints + 1,
                Partial = kind == ActivityKind.Tick ? bar.Prints + 1 < size : (high - low) * Scale < (decimal)size * tickNanos,
                Levels = bar.Levels.AddPrint(print, rowNanos)
            };
        }

        var visible = new List<ActivityBar>();
        var evidence = new List<ActivitySession>();
        var ranges = trades.Source.Coverage.ToArray();
        for (var session = SessionStart(from, anchor); session < until; session = session.AddDays(1))
        {
            stop.ThrowIfCancellationRequested();
            ulong open = HistoryProjection.Nanos(session);
            ulong selected = Math.Max(open, HistoryProjection.Nanos(from));
            ulong end = Math.Min(open + HistoryProjection.Day, HistoryProjection.Nanos(until));
            evidence.Add(new(session, open == selected ? null : SessionTradeHistory.Coverage(ranges, open, selected),
                SessionTradeHistory.Coverage(ranges, selected, end)));
            if (!sessions.TryGetValue(session, out var bars)) continue;

            // Coverage ranges are merged. Only the first span can prove a continuous
            // prefix. A later print with an earlier exchange time cannot repair a gap.
            var first = ranges.FirstOrDefault(r => r.EndNanoseconds > open);
            ulong through = open;
            foreach (var bar in bars)
            {
                stop.ThrowIfCancellationRequested();
                through = bar.Partial ? end : Math.Max(through, bar.LatestExchangeNanoseconds + 1);
                if (bar.LatestExchangeNanoseconds < selected) continue;
                var coverage = first == null || first.StartNanoseconds >= through ? TradeCoverageStatus.Missing :
                    first.StartNanoseconds <= open && first.EndNanoseconds >= through ? TradeCoverageStatus.Complete :
                    TradeCoverageStatus.Partial;
                visible.Add(bar with { Coverage = coverage });
            }
        }
        return new(visible, evidence);
    }

    /// <summary>Only fully published input candles participate. Missing minutes remain missing.</summary>
    public static TimeBarInterval[] Candles(BarDataset minutes, DateTimeOffset start, DateTimeOffset end,
        TimeSpan width, DateTimeOffset? through = null, CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        if (width < minutes.Interval || width.Ticks % minutes.Interval.Ticks != 0)
            throw new ArgumentException("Cannot infer finer detail from candles.");
        // Historical drill-down includes both intersecting parent bars in full.
        // In replay a source minute still has to close before it can enter that grid.
        var first = start.UtcTicks / width.Ticks;
        var last = (end.UtcTicks - 1) / width.Ticks;
        // The dataset is immutable and ordered. Seek to the first whole interval
        // and consume only its visible prefix, without indexing the file on every move.
        var bars = minutes.Bars;
        int index = 0, upper = bars.Count;
        while (index < upper)
        {
            int mid = index + (upper - index) / 2;
            if (bars[mid].StartUtc.UtcTicks / width.Ticks < first) index = mid + 1;
            else upper = mid;
        }
        var rows = new List<TimeBarInterval>();
        for (long key = first; key <= last; key++)
        {
            stop.ThrowIfCancellationRequested();
            var time = new DateTimeOffset(key * width.Ticks, TimeSpan.Zero);
            int begin = index;
            decimal high = decimal.MinValue, low = decimal.MaxValue;
            long volume = 0;
            while (index < bars.Count && bars[index].StartUtc.UtcTicks / width.Ticks == key &&
                (through == null || bars[index].EndUtc <= through))
            {
                stop.ThrowIfCancellationRequested();
                var bar = bars[index++];
                high = Math.Max(high, bar.High);
                low = Math.Min(low, bar.Low);
                volume = checked(volume + bar.Volume);
            }
            int count = index - begin;
            Bar? values = count == 0 ? null : new(time, width, bars[begin].Open, high, low, bars[index - 1].Close, volume);
            rows.Add(new(time, width, values, count == 0 ? TradeCoverageStatus.Missing :
                count == width.Ticks / minutes.Interval.Ticks ? TradeCoverageStatus.Complete : TradeCoverageStatus.Partial,
                through == null || time + width <= through, null));
        }
        stop.ThrowIfCancellationRequested();
        return rows.ToArray();
    }
}
