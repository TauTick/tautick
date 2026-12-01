using System.Collections.Immutable;
using TauTick.MarketData;
using TauTick.Studies;

namespace TauTick.Desktop.Workspace;

internal sealed record ReplayVwapValue(VwapResult? Result, string? Error = null);

/// <summary>One timeframe's worker-owned calculations. Charts can share a calculation when
/// their convention and anchor match. Binding and presentation still belong to each chart.</summary>
internal sealed class ReplayStudies
{
    private readonly Dictionary<VwapSettings, ReplayVwap> calculations = [];
    private ImmutableHashSet<VwapSettings> configured = [];
    internal ImmutableDictionary<VwapSettings, ReplayVwapValue> Results { get; private set; } =
        ImmutableDictionary<VwapSettings, ReplayVwapValue>.Empty;

    internal void Update(ImmutableHashSet<VwapSettings> requested, IReadOnlyList<Bar> priced,
        int? firstChanged, CancellationToken token)
    {
        bool reconfigured = !ReferenceEquals(configured, requested);
        if (!reconfigured && firstChanged is null) return;
        if (reconfigured)
        {
            foreach (var removed in configured.Except(requested))
            {
                calculations.Remove(removed);
                Results = Results.Remove(removed);
            }
            configured = requested;
        }
        foreach (var settings in requested)
        {
            var start = firstChanged;
            if (!calculations.TryGetValue(settings, out var calculation))
            {
                calculations.Add(settings, calculation = new ReplayVwap(settings));
                start = 0;
            }
            if (start is null) continue;
            Results = Results.SetItem(settings, Calculate(calculation, priced, start.Value, token));
        }
    }

    internal static ReplayVwapValue Calculate(ReplayVwap calculation, IReadOnlyList<Bar> priced, int start, CancellationToken token)
    {
        try { return new(calculation.Update(priced, start, token)); }
        catch (OverflowException) { return new(null, "Numeric limit exceeded; no VWAP values published."); }
    }
}
