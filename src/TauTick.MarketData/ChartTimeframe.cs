namespace TauTick.MarketData;

/// <summary>UTC-aligned timeframes available for a recorded workspace chart.</summary>
// Keep the numeric values in previously saved workspaces stable.
public enum ChartTimeframe { M5 = 0, M1, M30, H1, H4, M15 }

public static class ChartTimeframes
{
    public static IReadOnlyList<ChartTimeframe> Choices { get; } = Array.AsReadOnly(
        new[] { ChartTimeframe.M1, ChartTimeframe.M5, ChartTimeframe.M15, ChartTimeframe.M30, ChartTimeframe.H1, ChartTimeframe.H4 });

    public static TimeSpan Width(this ChartTimeframe timeframe) => timeframe switch
    {
        ChartTimeframe.M1 => TimeSpan.FromMinutes(1),
        ChartTimeframe.M5 => FiveMinuteBars.Width,
        ChartTimeframe.M15 => TimeSpan.FromMinutes(15),
        ChartTimeframe.M30 => TimeSpan.FromMinutes(30),
        ChartTimeframe.H1 => TimeSpan.FromHours(1),
        ChartTimeframe.H4 => TimeSpan.FromHours(4),
        _ => throw new ArgumentOutOfRangeException(nameof(timeframe))
    };

    internal static bool Supports(TimeSpan width) => Choices.Any(choice => choice.Width() == width);

    public static IReadOnlyList<TimeBarInterval> Project(this ChartTimeframe timeframe, RecordedDay day)
    {
        var width = timeframe.Width();
        int count = (int)(width / RecordedDay.Width);
        return day.Bars.Chunk(count).Select((group, i) =>
        {
            var start = group[0].StartUtc;
            var priced = group.Select(b => b.Values).OfType<Bar>().ToArray();
            Bar? values = priced.Length == 0 ? null : new Bar(start, width, priced[0].Open,
                priced.Max(b => b.High), priced.Min(b => b.Low), priced[^1].Close, priced.Sum(b => b.Volume));
            var coverage = group.All(b => b.Coverage == TradeCoverageStatus.Complete) ? TradeCoverageStatus.Complete
                : group.All(b => b.Coverage == TradeCoverageStatus.Missing) ? TradeCoverageStatus.Missing : TradeCoverageStatus.Partial;
            // A trade in the event crossing the parent end is still on time.
            long? correction = group.Max(b => b.CorrectionRecord);
            long? closedAt = day.ClosingRecords[(i + 1) * count];
            return new TimeBarInterval(start, width, values, coverage, group[^1].IsClosed,
                timeframe == ChartTimeframe.M5 ? day.FiveMinuteCorrections[i] : correction > closedAt ? correction : null);
        }).ToArray();
    }
}
