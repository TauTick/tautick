using System.Text.Json.Serialization;

namespace TauTick.Charting;

/// <summary>UTC time coordinates saved by a chart host; does not change bar boundaries or aggregation.</summary>
public sealed record ChartTimeRange([property: JsonRequired] long StartUtcTicks, [property: JsonRequired] long EndUtcTicks)
{
    public bool IsValidFor(TimeSpan interval) =>
        StartUtcTicks >= 0 && EndUtcTicks <= DateTimeOffset.MaxValue.Ticks && EndUtcTicks > StartUtcTicks &&
        EndUtcTicks - StartUtcTicks >= interval.Ticks;
}

/// <summary>The chart's price range before adding display headroom at either end.</summary>
public readonly record struct ChartPriceRange(decimal Low, decimal High)
{
    internal decimal Offset(decimal origin, decimal spans)
    {
        try { return origin + (High - Low) * spans; }
        catch (OverflowException)
        {
            // Opposite decimal extremes can span more than decimal.MaxValue.
            var result = (double)origin + ((double)High - (double)Low) * (double)spans;
            if (result >= (double)decimal.MaxValue) return decimal.MaxValue;
            if (result <= (double)decimal.MinValue) return decimal.MinValue;
            return (decimal)result;
        }
    }
}
