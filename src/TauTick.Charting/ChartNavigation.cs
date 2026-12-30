using System.Globalization;
using TauTick.MarketData;

namespace TauTick.Charting;

/// <summary>Viewport transformations in relative UTC ticks and decimal prices.</summary>
internal static class ChartNavigation
{
    public static ChartViewport Zoom(ChartViewport viewport, ChartViewport bounds, TimeSpan interval, double fraction, double factor)
    {
        if (!double.IsFinite(fraction) || !double.IsFinite(factor) || factor <= 0) return viewport;
        var current = viewport.EndTicks - viewport.StartTicks;
        var minimum = interval.Ticks;
        var maximum = bounds.EndTicks - bounds.StartTicks;
        var span = factor >= (double)maximum / current ? maximum
            : factor <= (double)minimum / current ? minimum
            : (long)Math.Clamp(decimal.Round(current * (decimal)factor), minimum, maximum);
        // Do relative arithmetic in decimal so a single tick near year 9999 is not lost.
        var start = viewport.StartTicks + (current - span) * (decimal)Math.Clamp(fraction, 0, 1);
        return Range(viewport, bounds, start, span);
    }

    public static ChartViewport Pan(ChartViewport viewport, ChartViewport bounds, double fraction)
    {
        if (!double.IsFinite(fraction)) return viewport;
        var span = viewport.EndTicks - viewport.StartTicks;
        var coverage = bounds.EndTicks - bounds.StartTicks;
        var bound = (double)coverage / span;
        var start = viewport.StartTicks + span * (decimal)Math.Clamp(fraction, -bound, bound);
        return Range(viewport, bounds, start, Math.Min(span, coverage));
    }

    // A flat snapshot has no market range. Start manual navigation with one display unit.
    private static ChartPriceRange MovablePrices(ChartViewport view)
    {
        if (view.Low < view.High) return new(view.Low, view.High);
        var price = view.Low;
        if (price == decimal.MaxValue) return new(price - 1, price);
        if (price == decimal.MinValue) return new(price, price + 1);
        var low = price - 0.5m;
        var high = price + 0.5m;
        return low < high ? new(low, high) : new(price - 1, price + 1);
    }

    public static ChartViewport ScalePrice(ChartViewport view, double factor)
    {
        if (!double.IsFinite(factor) || factor <= 0 || factor == 1) return view;
        var range = MovablePrices(view);
        var scale = (decimal)Math.Clamp(factor, 1.0 / 1024, 1024);
        decimal low, high;
        do
        {
            var growth = (scale - 1) / 2;
            low = Offset(range.Low, range, -growth);
            high = Offset(range.High, range, growth);
            // At decimal resolution, back off until the two grid bounds are distinct.
            scale = Math.Min(1, scale * 2);
        } while (low == high);
        return view.Low == low && view.High == high ? view : new(view.StartTicks, view.EndTicks, low, high, true);
    }

    public static ChartViewport PanPrice(ChartViewport view, double fraction)
    {
        if (!double.IsFinite(fraction) || fraction == 0) return view;
        var range = MovablePrices(view);
        var shift = (decimal)Math.Clamp(fraction, -1e20, 1e20);
        var low = Offset(range.Low, range, shift);
        var high = Offset(range.High, range, shift);
        if (high == decimal.MaxValue) low = Offset(high, range, -1);
        if (low == decimal.MinValue) high = Offset(low, range, 1);
        return high <= low || (view.Low == low && view.High == high) ? view
            : new(view.StartTicks, view.EndTicks, low, high, true);
    }

    private static decimal Offset(decimal origin, ChartPriceRange range, decimal spans)
    {
        try { return origin + (range.High - range.Low) * spans; }
        catch (OverflowException)
        {
            // Opposite decimal extremes can span more than decimal.MaxValue.
            var result = (double)origin + ((double)range.High - (double)range.Low) * (double)spans;
            if (result >= (double)decimal.MaxValue) return decimal.MaxValue;
            if (result <= (double)decimal.MinValue) return decimal.MinValue;
            return (decimal)result;
        }
    }

    private static ChartViewport Range(ChartViewport viewport, ChartViewport bounds, decimal start, long span)
    {
        var first = (long)Math.Clamp(decimal.Round(start), bounds.StartTicks,
            bounds.EndTicks - span);
        return first == viewport.StartTicks && first + span == viewport.EndTicks ? viewport
            : viewport.WithTime(first, first + span);
    }
}

internal static class BarInspection
{
    /// <summary>
    /// Finds the actual half-open interval under X in O(log n). Comparing in drawing coordinates
    /// makes an exact rendered boundary belong to the next bar, without rounding a time into a gap.
    /// </summary>
    public static int Find(IReadOnlyList<Bar> bars, ChartCoordinates coordinates, double x)
        => Find(bars, coordinates, x, b => b.StartUtc.Ticks, b => b.EndUtc.Ticks);

    public static int Find<T>(IReadOnlyList<T> intervals, ChartCoordinates coordinates, double x,
        Func<T, long> start, Func<T, long> end)
    {
        if (!double.IsFinite(x) || x < coordinates.Left || x >= coordinates.Left + coordinates.Width) return -1;
        var left = 0;
        var right = intervals.Count;
        while (left < right)
        {
            var middle = left + (right - left) / 2;
            if (coordinates.X(start(intervals[middle])) <= x) left = middle + 1;
            else right = middle;
        }
        var index = left - 1;
        return index >= 0 && x < coordinates.X(end(intervals[index])) ? index : -1;
    }

    public static string Format(Bar bar, DisplayTimeZone? zone = null) => string.Create(CultureInfo.InvariantCulture,
        $"{(zone ?? DisplayTimeZone.Utc).Format(bar.StartUtc, "yyyy-MM-dd HH:mm:ss.fffffff")}\nO {bar.Open}   H {bar.High}\nL {bar.Low}   C {bar.Close}\nV {bar.Volume}");
}
