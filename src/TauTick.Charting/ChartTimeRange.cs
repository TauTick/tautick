namespace TauTick.Charting;

/// <summary>UTC time coordinates saved by a chart host; does not change bar boundaries or aggregation.</summary>
public sealed record ChartTimeRange(long StartUtcTicks, long EndUtcTicks);

/// <summary>Price limits at the chart's lower and upper price grid bounds, inside its headroom.</summary>
public readonly record struct ChartPriceRange(decimal Low, decimal High);
