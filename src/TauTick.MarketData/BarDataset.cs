using System.Collections.ObjectModel;

namespace TauTick.MarketData;

/// <summary>A nonempty, owned snapshot of one instrument and one fixed bar interval.</summary>
public sealed class BarDataset
{
    private readonly ReadOnlyCollection<Bar> _bars;

    public BarDataset(InstrumentIdentity instrument, DataSourceIdentity source, IEnumerable<Bar> bars)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(bars);
        var owned = bars.ToArray();
        if (owned.Length == 0)
            throw new ArgumentException("A dataset must contain at least one bar.", nameof(bars));

        var hasGaps = false;
        for (var i = 0; i < owned.Length; i++)
        {
            if (owned[i] is null)
                throw new ArgumentException($"Bar at index {i} is null.", nameof(bars));
            if (owned[i].Interval != owned[0].Interval)
                throw new ArgumentException($"Bar at index {i} has a different interval.", nameof(bars));
            if (i == 0)
                continue;
            if (owned[i].StartUtc <= owned[i - 1].StartUtc)
                throw new ArgumentException($"Bar starts must be unique and increasing (index {i}).", nameof(bars));
            if (owned[i].StartUtc < owned[i - 1].EndUtc)
                throw new ArgumentException($"Bar intervals must not overlap (index {i}).", nameof(bars));
            hasGaps |= owned[i].StartUtc > owned[i - 1].EndUtc;
        }

        Instrument = instrument;
        Source = source;
        _bars = Array.AsReadOnly(owned);
        Coverage = new BarCoverage(owned[0].StartUtc, owned[^1].EndUtc, hasGaps);
    }

    private BarDataset(BarDataset snapshot, string sourceName)
    {
        Instrument = snapshot.Instrument;
        var source = snapshot.Source;
        Source = new(source.Provider, source.Dataset, source.Schema, sourceName, source.InstrumentId);
        _bars = snapshot._bars;
        Coverage = snapshot.Coverage;
    }

    /// <summary>Share the immutable bars and coverage when displaying a verified copy under its own filename.</summary>
    public BarDataset WithSourceName(string sourceName) =>
        Source.SourceName == sourceName ? this : new(this, sourceName);

    public InstrumentIdentity Instrument { get; }
    public DataSourceIdentity Source { get; }
    public IReadOnlyList<Bar> Bars => _bars;
    public bool ContainsStart(long utcTicks)
    {
        int lo = 0, hi = _bars.Count - 1;
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            long start = _bars[mid].StartUtc.Ticks;
            if (start == utcTicks) return true;
            if (start < utcTicks) lo = mid + 1;
            else hi = mid - 1;
        }
        return false;
    }
    public TimeSpan Interval => _bars[0].Interval;
    public BarCoverage Coverage { get; }
}
