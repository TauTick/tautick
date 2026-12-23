using System.Collections.Immutable;

namespace TauTick.MarketData;

/// <summary>Owned ascending price levels. A replay writer shares unchanged tree nodes with published frames.</summary>
public sealed class PriceLevels
{
    private static readonly IComparer<FootprintLevel> ByPrice = Comparer<FootprintLevel>.Create(
        (left, right) => left.PriceNanos.CompareTo(right.PriceNanos));
    public static PriceLevels Empty { get; } = new(ImmutableList<FootprintLevel>.Empty, null, 0, 0, 1);
    private readonly ImmutableList<FootprintLevel> rows;
    public IReadOnlyList<FootprintLevel> Rows => rows;
    public decimal? MinimumSpacing { get; }
    public long MaximumSideVolume { get; }
    public long MaximumUnknown { get; }
    /// <summary>One for exact prices, otherwise each row represents a half-open price band.</summary>
    public long RowNanos { get; }

    private PriceLevels(ImmutableList<FootprintLevel> rows, decimal? spacing, long side, long unknown, long rowNanos) =>
        (this.rows, MinimumSpacing, MaximumSideVolume, MaximumUnknown, RowNanos) = (rows, spacing, side, unknown, rowNanos);

    internal PriceLevels Add(FootprintLevel addition, long rowNanos = 1)
    {
        if (rows.Count != 0 && RowNanos != rowNanos) throw new ArgumentException("Cannot mix price groupings within a bar.");
        int index = rows.BinarySearch(addition, ByPrice);
        var level = addition;
        var spacing = MinimumSpacing;
        ImmutableList<FootprintLevel> next;
        if (index >= 0)
        {
            var prior = rows[index];
            level = new(level.PriceNanos, checked(prior.BuyVolume + level.BuyVolume),
                checked(prior.SellVolume + level.SellVolume), checked(prior.UnknownVolume + level.UnknownVolume));
            next = rows.SetItem(index, level);
        }
        else
        {
            index = ~index;
            if (index > 0) IncludeSpacing(rows[index - 1].PriceNanos, level.PriceNanos);
            if (index < rows.Count) IncludeSpacing(level.PriceNanos, rows[index].PriceNanos);
            next = rows.Insert(index, level);
        }
        return new(next, spacing, Math.Max(MaximumSideVolume, Math.Max(level.BuyVolume, level.SellVolume)),
            Math.Max(MaximumUnknown, level.UnknownVolume), rowNanos);

        void IncludeSpacing(long low, long high) =>
            spacing = Math.Min(spacing ?? decimal.MaxValue, ((decimal)high - low) / 1_000_000_000m);
    }
}

/// <summary>Immutable levels on a regular UTC grid, identified by recording, contract and completed cursor.</summary>
public sealed class FootprintSeries(string revision, string symbol, uint instrumentId, DateTimeOffset startUtc,
    TimeSpan interval, ReplayPosition? asOf, ImmutableArray<PriceLevels> bars)
{
    public string Revision { get; } = revision;
    public string Symbol { get; } = symbol;
    public uint InstrumentId { get; } = instrumentId;
    public ReplayPosition? AsOf { get; } = asOf;
    public DateTimeOffset StartUtc { get; } = startUtc;
    public TimeSpan Interval { get; } = interval;
    public ImmutableArray<PriceLevels> Bars { get; } = bars;

    public FootprintSeries WithCursor(ReplayPosition? cursor) =>
        new(Revision, Symbol, InstrumentId, StartUtc, Interval, cursor, Bars);

    public PriceLevels At(DateTimeOffset barStart)
    {
        long offset = (barStart - StartUtc).Ticks;
        if (offset < 0 || offset % Interval.Ticks != 0 || offset / Interval.Ticks >= Bars.Length)
            return PriceLevels.Empty;
        return Bars[(int)(offset / Interval.Ticks)];
    }

    /// <summary>Roll up a full UTC day of compatible minutes, retaining the original price and side.</summary>
    public FootprintSeries Rollup(ChartTimeframe timeframe, CancellationToken stop = default)
    {
        if (Interval != TimeSpan.FromMinutes(1) || StartUtc.TimeOfDay != TimeSpan.Zero || Bars.Length != 1440)
            throw new InvalidOperationException("Expected a complete UTC minute grid.");
        if (timeframe == ChartTimeframe.M1) return this;
        var width = timeframe.Width();
        var result = ImmutableArray.CreateBuilder<PriceLevels>((int)(TimeSpan.TicksPerDay / width.Ticks));
        foreach (var group in Bars.Chunk((int)width.TotalMinutes))
        {
            var combined = PriceLevels.Empty;
            foreach (var minute in group)
            {
                stop.ThrowIfCancellationRequested();
                foreach (var level in minute.Rows)
                    combined = combined.Add(level, minute.RowNanos);
            }
            result.Add(combined);
        }
        return new(Revision, Symbol, InstrumentId, StartUtc, width, AsOf, result.MoveToImmutable());
    }
}
