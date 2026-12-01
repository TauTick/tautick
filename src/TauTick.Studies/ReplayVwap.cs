using System.Collections.Immutable;
using TauTick.MarketData;

namespace TauTick.Studies;

/// <summary>Worker-owned accumulation for one convention and anchor on one forward replay.
/// Each published result retains its values when the forming bar or an earlier bar changes.</summary>
public sealed class ReplayVwap
{
    private readonly VwapSettings settings;
    private readonly List<VwapTotals> checkpoints = [];
    private readonly ImmutableList<decimal?>.Builder values = ImmutableList.CreateBuilder<decimal?>();
    private int anchorIndex = -1;

    public ReplayVwap(VwapSettings settings)
    {
        if (!Enum.IsDefined(settings.Price)) throw new ArgumentException("Unknown price convention.", nameof(settings));
        this.settings = settings;
    }

    /// <summary>Bars are priced bars in UTC order. The caller supplies the first changed or inserted
    /// index (the new count for a truncated suffix). A missing anchor waits for its first trade.</summary>
    public VwapResult? Update(IReadOnlyList<Bar> bars, int firstChanged, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(firstChanged);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(firstChanged, bars.Count);
        // A prior overflow or cancellation may have left a shorter valid prefix.
        var start = Math.Min(firstChanged, checkpoints.Count);
        if (anchorIndex >= start) anchorIndex = -1;
        checkpoints.RemoveRange(start, checkpoints.Count - start);
        values.RemoveRange(start, values.Count - start);
        if (bars.Count == 0) return null;
        var anchor = settings.AnchorUtcTicks ?? bars[0].StartUtc.Ticks;
        var totals = start == 0 ? default : checkpoints[start - 1];
        for (var i = start; i < bars.Count; ++i)
        {
            token.ThrowIfCancellationRequested();
            var bar = bars[i];
            if (bar.StartUtc.Ticks == anchor) anchorIndex = i;
            if (anchorIndex >= 0) totals = totals.Add(bar, settings.Price);
            var value = totals.Value;
            checkpoints.Add(totals);
            values.Add(value);
        }
        return anchorIndex < 0 ? null : new(values.ToImmutable(), anchor, settings.Price);
    }
}
