namespace TauTick.MarketData;

/// <summary>UTC-aligned overview from ordered source bars. Absent input contributes no price or volume.</summary>
public static class FiveMinuteBars
{
    public static readonly TimeSpan Width = TimeSpan.FromMinutes(5);

    public static DateTimeOffset StartOf(DateTimeOffset instant) =>
        new(instant.UtcTicks - instant.UtcTicks % Width.Ticks, TimeSpan.Zero);

    public static IReadOnlyList<TimeBarInterval> FromMinutes(BarDataset data)
    {
        if (data.Interval != TimeSpan.FromMinutes(1)) throw new ArgumentException("Expected one-minute bars.");
        return data.Bars.GroupBy(b => StartOf(b.StartUtc))
            .Select(group => new TimeBarInterval(group.Key, Width, Aggregate(group.Key, group),
                group.Count() == 5 ? TradeCoverageStatus.Complete : TradeCoverageStatus.Partial,
                group.Key + Width <= data.Coverage.EndUtc, null)).ToArray();
    }

    public static IReadOnlyList<TimeBarInterval> FromDay(RecordedDay day) =>
        day.Bars.Chunk((int)(Width / RecordedDay.Width)).Select((group, index) =>
        {
            var start = group[0].StartUtc;
            var coverage = group.All(b => b.Coverage == TradeCoverageStatus.Complete) ? TradeCoverageStatus.Complete
                : group.All(b => b.Coverage == TradeCoverageStatus.Missing) ? TradeCoverageStatus.Missing : TradeCoverageStatus.Partial;
            return new TimeBarInterval(start, Width, Aggregate(start, group.Select(b => b.Values).OfType<Bar>()),
                coverage, group[^1].IsClosed, day.FiveMinuteCorrections[index]);
        }).ToArray();

    private static Bar? Aggregate(DateTimeOffset start, IEnumerable<Bar> ordered)
    {
        Bar? result = null;
        foreach (var bar in ordered)
            result = result is null ? new(start, Width, bar.Open, bar.High, bar.Low, bar.Close, bar.Volume)
                : new(start, Width, result.Open, Math.Max(result.High, bar.High), Math.Min(result.Low, bar.Low),
                    bar.Close, checked(result.Volume + bar.Volume));
        return result;
    }
}
