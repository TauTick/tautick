using System.Numerics;
using TauTick.MarketData;

namespace TauTick.Charting;

/// <summary>Presentation coordinates only; no Avalonia types or market aggregation.</summary>
internal sealed record ChartViewport
{
    public ChartViewport(long startTicks, long endTicks, decimal low, decimal high, bool manualPrice = false)
    {
        if (startTicks < 0 || endTicks > DateTimeOffset.MaxValue.Ticks || endTicks <= startTicks)
            throw new ArgumentOutOfRangeException(nameof(endTicks));
        if (high < low)
            throw new ArgumentOutOfRangeException(nameof(high));
        StartTicks = startTicks;
        EndTicks = endTicks;
        Low = low;
        High = high;
        IsPriceManual = manualPrice;
    }

    public long StartTicks { get; }
    public long EndTicks { get; }
    public decimal Low { get; }
    public decimal High { get; }
    public bool IsPriceManual { get; }
    public ChartPriceRange? ManualPriceRange => IsPriceManual ? new(Low, High) : null;

    public ChartViewport WithTime(long start, long end) => new(start, end, Low, High, IsPriceManual);
    public ChartViewport WithPrices(ChartPriceRange? manual, ChartViewport fit) => manual is { } range
        ? new(StartTicks, EndTicks, range.Low, range.High, true)
        : new(StartTicks, EndTicks, fit.Low, fit.High);

    public double PriceSpan => Difference(High, Low);

    public static ChartViewport Fit(BarDataset dataset)
    {
        var low = dataset.Bars[0].Low;
        var high = dataset.Bars[0].High;
        foreach (var bar in dataset.Bars)
        {
            low = Math.Min(low, bar.Low);
            high = Math.Max(high, bar.High);
        }
        return new(dataset.Coverage.StartUtc.Ticks, dataset.Coverage.EndUtc.Ticks, low, high);
    }

    public double TimeFraction(long ticks) => (double)(ticks - StartTicks) / (EndTicks - StartTicks);

    // Subtract in decimal BEFORE converting: adjacent prices near a large offset must stay distinct.
    // Opposite decimal extremes can overflow subtraction, but their double difference is finite.
    private static double Difference(decimal a, decimal b)
    {
        try { return (double)(a - b); }
        catch (OverflowException) { return (double)a - (double)b; }
    }

    public double PriceFraction(decimal price) => Low == High ? 0.5 : Difference(price, Low) / Difference(High, Low);
}

internal static class PriceTicks
{
    public static IReadOnlyList<decimal> Create(ChartPriceRange range, int intervals, decimal? tickSize = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(intervals, 1);
        if (tickSize is <= 0) throw new ArgumentOutOfRangeException(nameof(tickSize));
        if (tickSize is null && range.Low == range.High) return [range.Low];
        // Use exact integer units for the lattice. Both a range across the two
        // decimal extrema and the tick index at a large offset can overflow decimal.
        var tick = tickSize ?? 0.0000000000000000000000000001m;
        byte scale = Math.Max(tick.Scale, Math.Max(range.Low.Scale, range.High.Scale));
        var low = Units(range.Low, scale);
        var high = Units(range.High, scale);
        var span = high - low;
        // Find the finest decimal quantum representable across the viewport.
        // At decimal.MaxValue a quarter-tick axis must advance in whole units.
        var magnitude = BigInteger.Max(BigInteger.Abs(low), BigInteger.Abs(high));
        var quantum = BigInteger.One;
        byte priceScale = scale;
        while (magnitude > MaxCoefficient * quantum)
        {
            quantum *= 10;
            priceScale--;
        }
        var increment = Units(tick, scale);
        var commonStep = CommonStep(increment, quantum);
        var previousStep = commonStep;
        for (var decade = commonStep; ; decade *= 10)
        {
            foreach (int multiple in Multiples)
            {
                var step = decade * multiple;
                if (step * intervals < span)
                {
                    previousStep = step;
                    continue;
                }
                var first = FirstLevel(low, step);
                if (first > high)
                {
                    // A compact plot can straddle two coarse levels. Keep one
                    // aligned label from the preceding spacing when it fits.
                    var single = FirstLevel(low, previousStep);
                    if (single <= high) return [Price(single / quantum, priceScale)];
                    // A narrow range may cross a decimal precision boundary.
                    // Try its finer representable portion before leaving it blank.
                    while (quantum > 1)
                    {
                        quantum /= 10;
                        priceScale++;
                        var limit = MaxCoefficient * quantum;
                        single = FirstLevel(BigInteger.Max(low, -limit), CommonStep(increment, quantum));
                        if (single <= BigInteger.Min(high, limit)) return [Price(single / quantum, priceScale)];
                    }
                    return [];
                }
                var levels = new List<decimal>();
                for (var value = first; value <= high; value += step)
                    levels.Add(Price(value / quantum, priceScale));
                return levels;
            }
        }
    }

    private static BigInteger CommonStep(BigInteger increment, BigInteger quantum) =>
        increment / BigInteger.GreatestCommonDivisor(increment, quantum) * quantum;

    private static BigInteger FirstLevel(BigInteger low, BigInteger step)
    {
        var remainder = low % step;
        return low + (remainder > 0 ? step - remainder : -remainder);
    }

    private static readonly int[] Multiples = [1, 2, 5];
    private static readonly BigInteger MaxCoefficient = new(decimal.MaxValue);

    private static BigInteger Units(decimal price, byte scale)
    {
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(price, bits);
        var coefficient = new decimal(bits[0], bits[1], bits[2], price < 0, 0);
        return new BigInteger(coefficient) * BigInteger.Pow(10, scale - price.Scale);
    }

    private static decimal Price(BigInteger units, byte scale)
    {
        Span<int> bits = stackalloc int[4];
        decimal.GetBits((decimal)BigInteger.Abs(units), bits);
        return new decimal(bits[0], bits[1], bits[2], units.Sign < 0, scale);
    }
}

internal readonly record struct VisibleBarRange(int Start, int End)
{
    public int Count => End - Start;

    /// <summary>Intersects [start, end). Binary searches retain partly visible intervals and gaps.</summary>
    public static VisibleBarRange Find(IReadOnlyList<Bar> bars, long start, long end)
    {
        if (end <= start) throw new ArgumentOutOfRangeException(nameof(end));
        var left = 0;
        var right = bars.Count;
        while (left < right)
        {
            var middle = left + (right - left) / 2;
            if (bars[middle].EndUtc.Ticks <= start) left = middle + 1;
            else right = middle;
        }
        var first = left;
        right = bars.Count;
        while (left < right)
        {
            var middle = left + (right - left) / 2;
            if (bars[middle].StartUtc.Ticks < end) left = middle + 1;
            else right = middle;
        }
        return new(first, left);
    }
}

internal readonly record struct ChartCoordinates(ChartViewport Viewport, double Left, double Top, double Width, double Height,
    double Scaling = 1)
{
    public double X(long ticks) => Left + Viewport.TimeFraction(ticks) * Width;
    public double CenterX(Bar bar) => Left + ((bar.StartUtc.Ticks - Viewport.StartTicks) + bar.Interval.Ticks / 2.0)
        / (Viewport.EndTicks - Viewport.StartTicks) * Width;
    // Eight percent headroom at each end. A flat dataset sits in the center without invented prices.
    public const double PriceHeightFraction = 0.84;
    private const double PriceBottom = 0.92;
    public double Y(decimal price) => Top + (PriceBottom - PriceHeightFraction * Viewport.PriceFraction(price)) * Height;
    public double PriceFractionAt(double y) => (PriceBottom - (y - Top) / Height) / PriceHeightFraction;

    // At fractional scaling, even whole pixels can be repeating fractions in
    // logical coordinates. Recover pixel units before converting to decimal,
    // retaining any subpixel position, then divide only once.
    private decimal Pixels(double logical) => (decimal)(logical * Scaling);
    public decimal TimeFractionAt(double x, double origin = 0) => (Pixels(x) - Pixels(origin) - Pixels(Left)) / Pixels(Width);
    public decimal PriceAnchorFractionAt(double y, double origin = 0)
    {
        var height = Pixels(Height);
        var fromTop = Pixels(y) - Pixels(origin) - Pixels(Top);
        return ((decimal)PriceBottom * height - fromTop) / ((decimal)PriceHeightFraction * height);
    }

    public ChartPriceRange VisiblePrices(double inset)
    {
        var range = new ChartPriceRange(Viewport.Low, Viewport.High);
        var lower = (decimal)PriceFractionAt(Top + Height - inset);
        return new(range.Offset(range.Low, lower), range.Offset(range.High, -lower));
    }

    public decimal? PriceAt(double y, decimal? tick)
    {
        if (Height <= 0 || !double.IsFinite(y)) return null;
        try
        {
            var fraction = (decimal)PriceFractionAt(y);
            var price = Viewport.Low + fraction * (Viewport.High - Viewport.Low);
            var increment = tick ?? 0.000000001m;
            return decimal.Round(price / increment, 0, MidpointRounding.AwayFromZero) * increment;
        }
        catch (OverflowException) { return null; }
    }
    public double IntervalWidth(TimeSpan interval) => (double)interval.Ticks / (Viewport.EndTicks - Viewport.StartTicks) * Width;
}
