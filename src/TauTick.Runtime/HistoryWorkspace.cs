using System.Runtime.CompilerServices;
using TauTick.Adapters.Databento;
using TauTick.MarketData;

namespace TauTick.Runtime;

public sealed record ResearchInput(InstrumentIdentity Instrument, HistorySource? Source = null,
    BarDataset? Minutes = null, string? CsvRevision = null)
{
    public long? SuppliedTickNanos { get; private init; }
    internal ResearchDataset? VerifiedDataset { get; init; }

    public ResearchInput WithTickSize(decimal? size)
    {
        if (size == null) return this;
        if ((Instrument.TickSize ?? Source?.TickConstraint) is { } known && size != known)
            throw new ArgumentException(FormattableString.Invariant($"The selected recordings for {Instrument.Symbol} require a tick size of {known:G29}."));
        long nanos = ToNanos(size.Value);
        return Instrument.TickSize == null ? this with { SuppliedTickNanos = nanos } : this;
    }

    private static long ToNanos(decimal size)
    {
        if (size <= 0 || size > long.MaxValue / 1e9m || size * 1e9m % 1 != 0)
            throw new ArgumentException("Enter a positive tick size in whole billionths.");
        return (long)(size * 1e9m);
    }

    internal decimal? TickSize => Instrument.TickSize ?? SuppliedTickNanos / 1e9m;
    private long? KnownTickNanos => TickSize is { } known ? ToNanos(known) : null;
    public long TickNanos => KnownTickNanos ?? throw new ArgumentException($"Supply the tick size for {Instrument.Symbol}.");

    public long RowSize(int grouping) => ResearchBars.RowSize(grouping, KnownTickNanos);

    public HistoryRequest Request(DateTimeOffset start, DateTimeOffset end) => new(Instrument.Symbol, start, end,
        AsOf: Source?.Cursor ?? throw new InvalidOperationException("Candle-only source. Executions and depth unavailable."))
        { ResolveContract = true, PinName = Source.PinName, IncludeTrailingNotices = !Source.IsCursorLimited };

    public static ResearchInput From(HistorySource source)
    {
        FuturesContract.TryResolve(source.Symbol, null, out var instrument);
        return new(source.Contract ?? instrument, source);
    }

    public DataSourceIdentity Identity => Minutes?.Source ?? new("Databento", "GLBX.MDP3", "mbo/dbn",
        Source!.Path, Source.InstrumentId.ToString());
}

public sealed record HistoryView(ResearchInput Input, IReadOnlyList<TimeBarInterval> Rows, bool Provisional = false)
{
    public DateTimeOffset Start => Rows[0].StartUtc;
    public DateTimeOffset End => Rows[^1].StartUtc + Width;
    public TimeSpan Width => Rows[0].Interval;
}

public sealed class HistoryWorkspace(LocalMarketData library)
{
    public LocalMarketData Library => library;

    /// <summary>Each preview is a coherent prefix. Never append across an unverified seam:
    /// later publications can revise any earlier candle. Only the final query is authoritative.</summary>
    public async IAsyncEnumerable<HistoryView> Browse(HistoryRequest request, TimeSpan width,
        [EnumeratorCancellation] CancellationToken stop = default)
    {
        request = request with { ResolveContract = true };
        if (request.AsOf == null && request.SourcePath == null && request.AsOfRecord == null &&
            request.StartUtc.UtcDateTime.Date < request.EndUtc.AddTicks(-1).UtcDateTime.Date)
        {
            var days = library.Discover(request.Symbol, stop)
                .Where(r => request.SourcePaths == null || request.SourcePaths.Contains(r.Path,
                    OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal))
                .GroupBy(r => DateOnly.FromDateTime(Utc(r.DeclaredStart).Date))
                .Where(g => g.Key >= DateOnly.FromDateTime(request.StartUtc.Date) &&
                    g.Key < DateOnly.FromDateTime(request.EndUtc.AddTicks(-1).Date))
                .OrderBy(g => g.Key).ToArray();
            for (int n = 1; n <= days.Length; n *= 2)
            {
                stop.ThrowIfCancellationRequested();
                var last = days[n - 1].Key;
                var prefix = request with
                {
                    EndUtc = new(last.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
                    ThroughDay = last,
                    SourcePaths = request.SourcePaths == null ? null : days.Take(n).SelectMany(g => g.Select(r => r.Path)).ToArray()
                };
                HistoryBatch<TimeBarInterval> preview;
                try
                {
                    preview = await library.GetBarsAsync(prefix, width, stop);
                }
                catch (Exception error) when (error is InvalidDataException or IOException)
                {
                    // A later day may disambiguate mappings or eliminate an
                    // unavailable candidate. Only the complete selection can fail the load.
                    break;
                }
                stop.ThrowIfCancellationRequested();
                yield return new(ResearchInput.From(preview.Source), preview.Rows, true);
            }
        }
        stop.ThrowIfCancellationRequested();
        var result = await library.GetBarsAsync(request, width, stop);
        yield return new(ResearchInput.From(result.Source), result.Rows);
    }

    public async Task<HistoryView> Inspect(ResearchInput input, DateTimeOffset start, DateTimeOffset end,
        TimeSpan width, CancellationToken stop)
    {
        if (end <= start) throw new ArgumentException("Choose a nonempty interval.");
        if (input.Minutes is { } minutes)
            return new(input, ResearchBars.Candles(minutes, start, end, width, stop: stop));
        var batch = await library.GetBarsAsync(input.Request(start, end), width, stop);
        var inspected = input.VerifiedDataset == null
            ? ResearchInput.From(batch.Source).WithTickSize(input.SuppliedTickNanos / 1e9m)
            : input with { Source = batch.Source with { Contract = input.Instrument, TickConstraint = input.Source?.TickConstraint } };
        return new(inspected, batch.Rows);
    }

    public async Task<DetailSlice> Prepare(HistoryView view, DetailKind kind, DateTimeOffset start,
        DateTimeOffset end, long rowNanos, CancellationToken stop)
    {
        var request = view.Input.Request(start, end);
        if (start < view.Start || end > view.End || end <= start) throw new ArgumentException("Select within the chart.");
        if (kind == DetailKind.Depth)
            return new(kind, start, end, Depth: ReplayGroup.Heatmap(view.Input, start, end, stop))
                { DepthSource = view.Input };
        if (kind == DetailKind.Footprint)
        {
            start = start.AddTicks(-(start.Ticks % view.Width.Ticks));
            end = end.AddTicks((view.Width.Ticks - end.Ticks % view.Width.Ticks) % view.Width.Ticks);
            request = view.Input.Request(start, end) with
            {
                ExpectedTickSize = rowNanos > 1 && view.Input.VerifiedDataset == null ? view.Input.TickSize : null
            };
        }
        if (kind == DetailKind.Trades)
        {
            var batch = await library.GetTradesAsync(request, stop);
            return new(kind, start, end, Trades: batch.Rows, Coverage: batch.Source.Coverage);
        }
        var levels = new Dictionary<DateTimeOffset, PriceLevels>();
        IReadOnlyList<TradeCoverageRange> coverage = [];
        await foreach (var batch in library.StreamTradesAsync(request, cancellation: stop))
        {
            coverage = batch.Source.Coverage;
            ResearchBars.AddFootprints(levels, batch.Rows, view.Width, rowNanos, stop);
        }
        return new(kind, start, end, Levels: levels, Coverage: coverage);
    }

    public async Task<ActivitySeries> Activity(ResearchInput input, DateTimeOffset start,
        DateTimeOffset end, TimeOnly anchor, ActivityKind kind, int size, long tick, int grouping, CancellationToken stop)
    {
        input = input.WithTickSize(tick / 1e9m);
        var session = ResearchBars.SessionStart(start, anchor);
        var request = input.Request(session, end) with { ExpectedTickSize = input.VerifiedDataset == null ? input.TickSize : null };
        var trades = await library.GetTradesAsync(request, stop);
        return ResearchBars.Activity(trades, start, end, anchor, kind, size, input.TickNanos, grouping, stop);
    }

    public static DateTimeOffset Utc(ulong nanos) => DateTimeOffset.UnixEpoch.AddTicks(checked((long)(nanos / 100)));

    public static DateTimeOffset EligibleAt(ulong nanos) =>
        DateTimeOffset.UnixEpoch.AddTicks(checked((long)(nanos / 100)) + (nanos % 100 == 0 ? 0 : 1));
}

public enum DetailKind { Trades, Footprint, Depth }

public sealed record DetailSlice(DetailKind Kind, DateTimeOffset Start, DateTimeOffset End,
    IReadOnlyList<PublishedTrade>? Trades = null, IReadOnlyDictionary<DateTimeOffset, PriceLevels>? Levels = null,
    IReadOnlyList<LiquidityColumn>? Depth = null, IReadOnlyList<TradeCoverageRange>? Coverage = null)
{
    internal ResearchInput? DepthSource { get; init; }

    // Slices partition exchange time. Each slice already follows source order,
    // but late prints can interleave slices, even within a completed event.
    public static IReadOnlyList<PublishedTrade> Executions(HistorySource source, IEnumerable<DetailSlice> detail,
        CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        var inputs = detail.Select(d => d.Trades).OfType<IReadOnlyList<PublishedTrade>>().Where(t => t.Count > 0).ToArray();
        if (inputs.Length == 0) return [];
        if (inputs.Length == 1) return inputs[0];
        var segments = source.Segments.Select((s, i) => (s.Origin, i)).ToDictionary(p => p.Origin, p => p.i);
        var queue = new PriorityQueue<(IReadOnlyList<PublishedTrade> Rows, int Index), (int Segment, long Record)>();
        void Enqueue(IReadOnlyList<PublishedTrade> rows, int index)
        {
            if (index >= rows.Count) return;
            var trade = rows[index];
            queue.Enqueue((rows, index), (trade.Origin == null ? 0 : segments[trade.Origin], trade.Print.Position.Record));
        }
        foreach (var input in inputs) Enqueue(input, 0);
        var ordered = new PublishedTrade[inputs.Sum(t => t.Count)];
        int index = 0;
        while (queue.TryDequeue(out var next, out _))
        {
            stop.ThrowIfCancellationRequested();
            ordered[index++] = next.Rows[next.Index];
            Enqueue(next.Rows, next.Index + 1);
        }
        return ordered;
    }

    public IEnumerable<DetailSlice> Remove(DetailKind kind, DateTimeOffset start, DateTimeOffset end,
        CancellationToken stop = default)
    {
        if (kind != Kind || start >= End || end <= Start) { yield return this; yield break; }
        if (Start < start) yield return Clip(Start, start, stop);
        if (End > end) yield return Clip(end, End, stop);
    }

    private DetailSlice Clip(DateTimeOffset start, DateTimeOffset end, CancellationToken stop) => this with
    {
        Start = start, End = end,
        Trades = Trades?.Where(t =>
        {
            stop.ThrowIfCancellationRequested();
            return t.Print.Position.EventNanoseconds >= HistoryProjection.Nanos(start) &&
                t.Print.Position.EventNanoseconds < HistoryProjection.Nanos(end);
        }).ToArray(),
        Levels = Levels?.Where(p => p.Key >= start && p.Key < end).ToDictionary(),
        // A peak and a close cannot be sliced by changing their timestamps. Rebuild
        // only the cut edges, retaining all fully contained prepared columns.
        Depth = Depth?.Where(d => d.Start < end && d.End > start).SelectMany(d =>
            d.Start >= start && d.End <= end ? new[] { d } :
            ReplayGroup.Heatmap(DepthSource ?? throw new InvalidOperationException("Missing depth source."),
                d.Start < start ? start : d.Start, d.End > end ? end : d.End, stop)).ToArray()
    };
}
