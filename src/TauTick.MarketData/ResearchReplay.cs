namespace TauTick.MarketData;

public sealed record DepthSample(DepthStatus Status, IReadOnlyList<BookLevel> Bids, IReadOnlyList<BookLevel> Asks);
public sealed record LiquidityColumn(DateTimeOffset Start, DateTimeOffset End, DepthSample Depth, bool HasGap, DepthSample Peak);
public sealed record EventAddress(int Segment, ReplayPosition Position);
public readonly record struct RecordingUpdate(int Segment, OrderBookUpdate Update, bool Continuous);
public sealed record ReplaySeries(TimeSpan Width, IReadOnlyList<TimeBarInterval> Candles, PriceLevels[] Levels);
public sealed record ResearchFrame(DateTimeOffset Clock, EventAddress? Cursor, PublishedTrade? Latest,
    DepthSample? Depth, IReadOnlyList<ReplaySeries> Charts, bool Finished, bool InGap)
{
    // The completed event is unchanged when a later, possibly tied, notice invalidates depth.
    public EventAddress? Notice { get; init; }
}

/// <summary>Single writer. Lookahead belongs to the input, never to the committed book or aggregations.</summary>
public sealed class ResearchReplay
{
    private readonly IReadOnlyList<HistorySegment> segments;
    private readonly ulong[] runEnds;
    private readonly RestingOrderBook book;
    private readonly List<OrderBookUpdate> pending = [];
    private readonly List<TradeCoverageRange> coverage = [];
    private readonly Grid[] grids;
    private readonly long row;
    private int segment = -1;
    private BarContributors? contributor;
    private ulong watermark;
    private ulong publishedTime;
    private ulong publicationFloor;
    private ulong? gapFrom;
    private EventAddress? gapNotice;
    private ulong pendingTime;
    private bool discontinuity;

    public ResearchReplay(HistorySource source, DateTimeOffset start, DateTimeOffset end,
        IReadOnlyList<TimeSpan> widths, long rowNanos)
    {
        segments = source.Segments;
        start = start.ToUniversalTime();
        end = end.ToUniversalTime();
        runEnds = new ulong[segments.Count];
        for (int i = segments.Count - 1; i >= 0; i--)
        {
            var input = segments[i];
            // Without a declared end only the observed prefix is supported. Include
            // the first representable clock tick at the last completed exchange event.
            ulong through = Math.Max(input.DeclaredStart, input.ExchangeWatermark);
            runEnds[i] = i + 1 < segments.Count && input.DeclaredEnd == segments[i + 1].DeclaredStart
                ? runEnds[i + 1] : input.DeclaredEnd ?? checked((through + 99) / 100 * 100 + 1);
        }
        book = new(source.InstrumentId);
        grids = widths.Select(w => new Grid(start, end, w)).ToArray();
        row = rowNanos;
    }

    public EventAddress? Cursor { get; private set; }
    public PublishedTrade? Latest { get; private set; }
    public bool HasTrade { get; private set; }
    public ulong NextTime => Math.Max(publicationFloor, Math.Max(watermark, pendingTime));
    public EventAddress Next => new(nextSegment, pending[^1].Position);
    public bool NextIsNotice { get; private set; }
    private int nextSegment;

    /// <summary>Returns true at a completed event or a loss notice. Commit that
    /// boundary before staging another row. Staging alone never changes visible depth.</summary>
    public bool Stage(RecordingUpdate item)
    {
        var update = item.Update;
        if (nextSegment != item.Segment)
        {
            if (pending.Any(u => u.Action != OrderAction.GapNotice))
                throw new InvalidDataException("Recording ends inside an unfinished event.");
            discontinuity |= pending.Count != 0 || !item.Continuous || item.Segment != segment + 1;
            pending.Clear();
        }
        nextSegment = item.Segment;
        // Each notice has its own replay position. Consecutive resets need
        // only one entry in the batch eventually applied to the book.
        if (update.Action == OrderAction.GapNotice && pending.Count != 0 && pending[^1].Action == OrderAction.GapNotice)
            pending[^1] = update;
        else
        {
            if (pending.Count == 1_048_576) throw new InvalidDataException("Unfinished event exceeds the replay limit.");
            pending.Add(update);
        }
        // A late print can precede the receive interval. It cannot establish an
        // earlier clock for a subsequent snapshot or an untimed book update.
        // Neither the day boundary nor the start floor closes a trade bar.
        ulong start = segments[item.Segment].DeclaredStart;
        ulong floor = update.Position.IsSnapshot || update.Position.EventNanoseconds == ulong.MaxValue
            ? start : start / HistoryProjection.Day * HistoryProjection.Day;
        publicationFloor = Math.Max(publicationFloor, floor);
        pendingTime = Math.Max(pendingTime, Math.Max(HistoryProjection.ExchangeClock(update.Position),
            update.TradeCoverage?.EndNanoseconds ?? 0));
        NextIsNotice = update.Action == OrderAction.GapNotice || update.HasGap && !update.EndsEvent;
        return NextIsNotice || update.EndsEvent;
    }

    public void CheckEnd()
    {
        if (pending.Any(u => u.Action != OrderAction.GapNotice))
            throw new InvalidDataException("Recording ends inside an unfinished event.");
    }

    public void Commit()
    {
        publishedTime = NextTime;
        HasTrade = false;
        if (NextIsNotice)
        {
            // A loss can interrupt a trade. Only the book's availability changes
            // until the selected instrument publishes a complete event.
            gapFrom = publishedTime;
            gapNotice = Next;
            return;
        }
        if (nextSegment != segment)
        {
            if (segment >= 0) book.NextRecording(!discontinuity);
            segment = nextSegment;
            if (segments.Count > 1) contributor = new([segment]);
        }
        foreach (var update in pending)
        {
            book.Apply(update);
            if (update.TradeCoverage is { } range)
            {
                if (coverage.Count != 0 && coverage[^1].EndNanoseconds == range.StartNanoseconds)
                    coverage[^1] = new(coverage[^1].StartNanoseconds, range.EndNanoseconds);
                else coverage.Add(range);
            }
            if (update.Trade is not { } print || grids.Length == 0) continue;
            HasTrade = true;
            Latest = new(print, pending[^1].Position) { Origin = segments[segment].Origin };
            foreach (var grid in grids) grid.Add(Latest, watermark, row, contributor);
        }
        Cursor = Next;
        watermark = Math.Max(watermark, pendingTime);
        pending.Clear();
        pendingTime = 0;
        gapFrom = null;
        gapNotice = null;
        discontinuity = false;
    }

    public bool InGap(ulong time) => segment < 0 || time < segments[segment].DeclaredStart || time >= runEnds[segment];

    public EventAddress? NoticeAt(ulong time) => time >= gapFrom ? gapNotice : null;

    private bool MissingDepth(ulong time) => InGap(time) || time >= gapFrom;

    public DepthSample Depth(ulong time) => MissingDepth(time) ? new(DepthStatus.Gap, [], []) : book.Sample();
    /// <summary>Observe each publication before display sampling. A transient order that
    /// leaves before the column closes still contributes to its peak at that price.</summary>
    public IEnumerable<LiquidityColumn> Heatmap(IEnumerable<RecordingUpdate> updates, DateTimeOffset start,
        DateTimeOffset end, TimeSpan interval, CancellationToken stop)
    {
        if (interval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
        using var rows = updates.GetEnumerator();
        bool staged = false, done = false;
        for (var left = start; left < end; left += interval)
        {
            stop.ThrowIfCancellationRequested();
            var right = left + interval > end ? end : left + interval;
            var bids = new Dictionary<long, long>();
            var asks = new Dictionary<long, long>();
            bool gap = false, opened = false;
            ulong from = HistoryProjection.Nanos(left), through = HistoryProjection.Nanos(right);
            ulong observed = from;
            while (!done)
            {
                while (!staged && rows.MoveNext()) staged = Stage(rows.Current);
                if (!staged) { CheckEnd(); done = true; break; }
                ulong time = NextTime;
                if (time >= through) break;
                if (time >= from)
                {
                    if (!opened && time > from) Include(Depth(from));
                    IncludeUntil(time);
                    opened = true;
                }
                Commit();
                staged = false;
                if (opened) Include(Depth(time));
            }
            if (!opened) Include(Depth(from));
            IncludeUntil(through);
            var sample = Depth(through - 1);
            Include(sample);
            yield return new(left, right, sample, gap, new(sample.Status, Levels(bids), Levels(asks)));

            // An exchange-time add can precede the extract. Its resting size
            // becomes observable at the declared start, even with no event there.
            void IncludeUntil(ulong limit)
            {
                if (limit <= observed) return;
                if (segment >= 0)
                {
                    ulong opening = segments[segment].DeclaredStart;
                    if (observed < opening && opening < limit) Include(Depth(opening));
                }
                // A clear in the next recording can recover before the next sample.
                gap |= MissingDepth(limit - 1);
                observed = limit;
            }

            void Include(DepthSample value)
            {
                gap |= value.Status != DepthStatus.Available;
                foreach (var b in value.Bids) bids[b.PriceNanos] = Math.Max(bids.GetValueOrDefault(b.PriceNanos), b.Quantity);
                foreach (var a in value.Asks) asks[a.PriceNanos] = Math.Max(asks.GetValueOrDefault(a.PriceNanos), a.Quantity);
            }
            static BookLevel[] Levels(Dictionary<long, long> values) =>
                values.Select(v => new BookLevel(v.Key, v.Value)).ToArray();
        }
    }

    /// <summary>The 100 ns display ceiling can land on the next candle or
    /// recording boundary. Keep the exact publication until the clock advances
    /// beyond that tick or an intervening notice is observed.</summary>
    public ulong ObservationNanoseconds(DateTimeOffset time)
    {
        ulong clock = HistoryProjection.Nanos(time);
        if (Cursor == null && gapNotice == null || clock < publishedTime || clock - publishedTime >= 100)
            return clock;
        return publishedTime;
    }

    public ResearchFrame Snapshot(DateTimeOffset time, bool finished)
    {
        var ranges = SessionTradeHistory.MergeCoverage(coverage);
        ulong observed = ObservationNanoseconds(time);
        return new(time, Cursor, Latest, Depth(observed),
            grids.Select(g => g.Read(ranges, watermark)).ToArray(), finished, InGap(observed))
        { Notice = NoticeAt(observed) };
    }

    private sealed class Grid
    {
        private readonly TimeSpan width;
        private readonly ulong step;
        private readonly ulong from;
        private readonly Bucket?[] buckets;

        private sealed class Bucket
        {
            public HistoryProjection.Candle Candle { get; } = new();
            public PriceLevels Levels = PriceLevels.Empty;
            public PublishedTrade? Correction;
            public BarContributors? Contributors;
        }

        public Grid(DateTimeOffset start, DateTimeOffset end, TimeSpan width)
        {
            this.width = width;
            (from, ulong to) = HistoryProjection.Range(new("grid", start, end), width);
            step = (ulong)width.Ticks * 100;
            buckets = new Bucket[(to - from) / step];
        }

        public void Add(PublishedTrade trade, ulong previous, long row, BarContributors? source)
        {
            var p = trade.Print;
            ulong time = p.Position.EventNanoseconds;
            if (time < from || (time - from) / step >= (ulong)buckets.Length) return;
            var bucket = buckets[(time - from) / step] ??= new();
            if (source != null)
            {
                if (bucket.Contributors == null) bucket.Contributors = source;
                else if (bucket.Contributors.Segments[^1] != source.Segments[0])
                    bucket.Contributors = new([.. bucket.Contributors.Segments, source.Segments[0]]);
            }
            bucket.Candle.Apply(new(time, trade.VisibleAt.Record, p.PriceNanos, p.Quantity));
            if (row > 0) bucket.Levels = bucket.Levels.AddPrint(p, row);
            if (previous >= time - time % step + step) bucket.Correction = trade;
        }

        public ReplaySeries Read(TradeCoverageRange[] ranges, ulong through)
        {
            var bars = new TimeBarInterval[buckets.Length];
            var levels = new PriceLevels[bars.Length];
            for (int i = 0; i < bars.Length; i++)
            {
                ulong start = from + (ulong)i * step;
                var utc = DateTimeOffset.UnixEpoch.AddTicks((long)(start / 100));
                var bucket = buckets[i];
                var version = bucket?.Candle.Version(start, 0);
                const decimal scale = 1_000_000_000m;
                Bar? values = version is not { } v ? null : new(utc, width, v.Open / scale, v.High / scale,
                    v.Low / scale, v.Close / scale, v.Volume);
                bars[i] = new(utc, width, values, SessionTradeHistory.Coverage(ranges, start, start + step),
                    through >= start + step, bucket?.Correction?.VisibleAt.Record)
                { CorrectionOrigin = bucket?.Correction?.Origin, Contributors = bucket?.Contributors };
                levels[i] = bucket?.Levels ?? PriceLevels.Empty;
            }
            return new(width, bars, levels);
        }
    }
}
