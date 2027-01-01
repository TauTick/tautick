using System.Globalization;
using TauTick.MarketData;

namespace TauTick.Charting;

/// <summary>Viewport transformations in relative UTC ticks and decimal prices.</summary>
internal static class ChartNavigation
{
    internal readonly record struct Anchor(decimal Fraction, decimal Value);

    public static Anchor TimeAnchor(ChartViewport view, decimal fraction) =>
        new(fraction, view.StartTicks + (view.EndTicks - view.StartTicks) * fraction);

    public static ChartViewport Zoom(ChartViewport viewport, TimeSpan interval, double fraction, double factor)
    {
        if (!double.IsFinite(fraction)) return viewport;
        return Zoom(viewport, interval, TimeAnchor(viewport, (decimal)Math.Clamp(fraction, 0, 1)), factor);
    }

    public static ChartViewport Zoom(ChartViewport viewport, TimeSpan interval, Anchor anchor, double factor)
    {
        if (!double.IsFinite(factor) || factor <= 0 || factor == 1) return viewport;
        var current = viewport.EndTicks - viewport.StartTicks;
        var minimum = interval.Ticks;
        var maximum = DateTimeOffset.MaxValue.Ticks;
        var span = factor >= (double)maximum / current ? maximum
            : factor <= (double)minimum / current ? minimum
            : (long)Math.Clamp(decimal.Round(current * (decimal)factor), minimum, maximum);
        // A wheel step at one tick must still be able to widen the view.
        if (span == current) span = Math.Clamp(current + Math.Sign(factor - 1), minimum, maximum);
        if (span == current) return viewport;
        return Range(viewport, anchor.Value - span * anchor.Fraction, span);
    }

    public static ChartViewport Pan(ChartViewport viewport, double fraction)
    {
        if (!double.IsFinite(fraction)) return viewport;
        var span = viewport.EndTicks - viewport.StartTicks;
        var maximum = DateTimeOffset.MaxValue.Ticks;
        if (Math.Abs(fraction) >= (double)maximum / span)
            return Range(viewport, fraction < 0 ? 0 : maximum - span, span);
        return Range(viewport, viewport.StartTicks + span * (decimal)fraction, span);
    }

    public static (ChartViewport View, decimal Remainder) Scroll(ChartViewport view, decimal delta, decimal remainder)
    {
        var span = view.EndTicks - view.StartTicks;
        // Keep sub-tick movement between events, but discard any overshoot at
        // a calendar edge so reversing the wheel takes effect immediately.
        var shift = Math.Clamp(remainder - delta * span / 10, -view.StartTicks, DateTimeOffset.MaxValue.Ticks - view.EndTicks);
        var next = Range(view, view.StartTicks + shift, span);
        return (next, shift - (next.StartTicks - view.StartTicks));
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

    public static Anchor PriceAnchor(ChartViewport view, decimal fraction)
    {
        var range = MovablePrices(view);
        return new(fraction, range.Offset(range.Low, fraction));
    }

    public static ChartViewport ScalePrice(ChartViewport view, double factor, double fraction = 0.5)
    {
        if (!double.IsFinite(fraction)) return view;
        return ScalePrice(view, factor, PriceAnchor(view, (decimal)Math.Clamp(fraction, -1, 2)));
    }

    public static ChartViewport ScalePrice(ChartViewport view, double factor, Anchor anchor)
    {
        if (!double.IsFinite(factor) || factor <= 0) return view;
        var scale = (decimal)Math.Clamp(factor, 1e-8, 1e8);
        if (scale == 1) return view;
        var range = MovablePrices(view);
        // Fractions in the plot's headroom can lie just outside [0, 1].
        while (true)
        {
            var low = range.Offset(anchor.Value, -anchor.Fraction * scale);
            var high = range.Offset(anchor.Value, (1 - anchor.Fraction) * scale);
            if (scale > 1)
            {
                if (high == decimal.MaxValue) low = range.Offset(high, -scale);
                if (low == decimal.MinValue) high = range.Offset(low, scale);
            }
            if (low < high)
            {
                var result = new ChartViewport(view.StartTicks, view.EndTicks, low, high, true);
                if (view.Low == view.High) return result;
                if (scale < 1) return result.PriceSpan < view.PriceSpan ? result : view;
                if (result.PriceSpan > view.PriceSpan) return result;
            }
            if (scale > 1) return WidenPrice(view, anchor.Fraction);
            // Back off a large inward gesture that collapsed both ends to one price.
            scale *= 2;
            if (scale >= 1) return view;
        }
    }

    // At decimal resolution move the farther edge by one representable price
    // unit. A centered price-axis zoom can move both edges symmetrically.
    private static ChartViewport WidenPrice(ChartViewport view, decimal fraction)
    {
        var low = view.Low;
        var high = view.High;
        if (low > decimal.MinValue && (fraction >= 0.5m || view.High == decimal.MaxValue))
            low = NextPrice(low, -1);
        if (high < decimal.MaxValue && (fraction <= 0.5m || view.Low == decimal.MinValue))
            high = NextPrice(high, 1);
        return low == view.Low && high == view.High ? view : new(view.StartTicks, view.EndTicks, low, high, true);
    }

    private static decimal NextPrice(decimal price, int direction)
    {
        var step = direction * 0.0000000000000000000000000001m;
        while (price + step == price) step *= 10;
        return price + step;
    }

    public static ChartViewport PanPrice(ChartViewport view, double fraction)
    {
        if (!double.IsFinite(fraction) || fraction == 0) return view;
        var range = MovablePrices(view);
        var shift = (decimal)Math.Clamp(fraction, -1e20, 1e20);
        var low = range.Offset(range.Low, shift);
        var high = range.Offset(range.High, shift);
        if (high == decimal.MaxValue) low = range.Offset(high, -1);
        if (low == decimal.MinValue) high = range.Offset(low, 1);
        return high <= low || (view.Low == low && view.High == high) ? view
            : new(view.StartTicks, view.EndTicks, low, high, true);
    }

    private static ChartViewport Range(ChartViewport viewport, decimal start, long span)
    {
        var first = (long)Math.Clamp(decimal.Round(start), 0, DateTimeOffset.MaxValue.Ticks - span);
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
