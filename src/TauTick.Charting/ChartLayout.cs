using System.Globalization;
using Avalonia;
using Avalonia.Media;
using TauTick.MarketData;

namespace TauTick.Charting;

internal readonly record struct AxisLabel(FormattedText Text, Point Origin, double Coordinate, string Value);
internal readonly record struct CandleGeometry(double X, double HighY, double LowY, Rect Body, int Direction);

/// <summary>Prepared geometry and shaped labels for the current data, viewport, display zone, size and DPI.</summary>
internal sealed class ChartLayout
{
    private static readonly long[] TimeSteps =
    [
        1, 2, 5, 10, 20, 50, 100, 200, 500, 1_000, 2_000, 5_000,
        10_000, 20_000, 50_000, 100_000, 200_000, 500_000, 1_000_000, 2_000_000, 5_000_000,
        TimeSpan.TicksPerSecond, 2 * TimeSpan.TicksPerSecond, 5 * TimeSpan.TicksPerSecond,
        10 * TimeSpan.TicksPerSecond, 15 * TimeSpan.TicksPerSecond, 30 * TimeSpan.TicksPerSecond,
        TimeSpan.TicksPerMinute, 2 * TimeSpan.TicksPerMinute, 5 * TimeSpan.TicksPerMinute,
        10 * TimeSpan.TicksPerMinute, 15 * TimeSpan.TicksPerMinute, 30 * TimeSpan.TicksPerMinute,
        TimeSpan.TicksPerHour, 2 * TimeSpan.TicksPerHour, 4 * TimeSpan.TicksPerHour,
        8 * TimeSpan.TicksPerHour, 12 * TimeSpan.TicksPerHour, TimeSpan.TicksPerDay,
        2 * TimeSpan.TicksPerDay, 7 * TimeSpan.TicksPerDay, 30 * TimeSpan.TicksPerDay,
        90 * TimeSpan.TicksPerDay, 365 * TimeSpan.TicksPerDay
    ];

    private ChartLayout(Rect plot, ChartCoordinates coordinates, VisibleBarRange visible,
        CandleGeometry[] candles, AxisLabel[] prices, AxisLabel[] times, FormattedText zone, double pixel)
    {
        Plot = plot;
        Coordinates = coordinates;
        Visible = visible;
        Candles = candles;
        Prices = prices;
        Times = times;
        Zone = zone;
        Pixel = pixel;
        RisingPen = new Pen(ChartPalette.Rising, pixel).ToImmutable();
        FallingPen = new Pen(ChartPalette.Falling, pixel).ToImmutable();
        DojiPen = new Pen(ChartPalette.Doji, pixel).ToImmutable();
    }

    public Rect Plot { get; }
    public ChartCoordinates Coordinates { get; }
    public VisibleBarRange Visible { get; }
    public CandleGeometry[] Candles { get; }
    public AxisLabel[] Prices { get; }
    public AxisLabel[] Times { get; }
    public FormattedText Zone { get; }
    public double Pixel { get; }
    public IPen RisingPen { get; }
    public IPen FallingPen { get; }
    public IPen DojiPen { get; }

    public static ChartLayout? Create(BarDataset? dataset, ChartViewport viewport, Size size, double scaling,
        ChartViewport? fitted = null, bool hasDepthPrices = false, DisplayTimeZone? displayZone = null)
    {
        if (!double.IsFinite(size.Width) || !double.IsFinite(size.Height) || size.Width < 120 || size.Height < 100)
            return null;
        var tick = dataset?.Instrument.TickSize;
        var format = "G29";
        if (tick is { } increment)
        {
            int digits = increment.Scale;
            while (digits > 0 && decimal.Round(increment, digits - 1) == increment) digits--;
            format = $"F{digits}";
        }
        string PriceText(decimal price) => price.ToString(format, CultureInfo.InvariantCulture);
        // Keep the gutter stable during price navigation, including fixed decimal places.
        fitted ??= viewport;
        double LabelWidth(decimal price) => ChartPalette.Text(PriceText(price)).Width;
        bool priced = dataset != null || hasDepthPrices;
        var gutter = priced ? Math.Max(80, Math.Max(LabelWidth(fitted.Low), LabelWidth(fitted.High)) + 32) : 80;
        var plot = new Rect(14, 12, Math.Max(0, size.Width - gutter - 14), size.Height - 66);
        if (plot.Width < 70) return null;
        var coordinates = new ChartCoordinates(viewport, plot.X, plot.Y, plot.Width, plot.Height);
        var prices = priced ? CreatePriceLabels(coordinates, plot, gutter, tick, PriceText) : [];
        var times = CreateTimeLabels(viewport, coordinates, plot, displayZone ?? DisplayTimeZone.Utc, out var zone);
        if (times.Length == 0) return null; // Show the small-control message instead of an unreadable time axis.
        var bars = dataset?.Bars ?? Array.Empty<Bar>();
        var visible = VisibleBarRange.Find(bars, viewport.StartTicks, viewport.EndTicks);
        var pixel = 1 / (double.IsFinite(scaling) && scaling > 0 ? scaling : 1);
        double slot = coordinates.IntervalWidth(dataset?.Interval ?? TimeSpan.Zero);
        var width = Math.Max(pixel, slot * 0.7);
        // Group geometry only. Inspection and studies still address the original bars.
        var dense = slot < pixel;
        var candles = new CandleGeometry[dense ? Math.Min(visible.Count, (int)Math.Ceiling(plot.Width / pixel) + 2) : visible.Count];
        int count = 0;
        for (var i = visible.Start; i < visible.End; i++)
        {
            var bar = bars[i];
            var x = coordinates.CenterX(bar);
            var high = bar.High;
            var low = bar.Low;
            if (dense)
            {
                var column = Math.Floor(x / pixel);
                x = (column + 0.5) * pixel;
                while (i + 1 < visible.End && Math.Floor(coordinates.CenterX(bars[i + 1]) / pixel) == column)
                {
                    var next = bars[++i];
                    high = Math.Max(high, next.High);
                    low = Math.Min(low, next.Low);
                }
            }
            var openY = coordinates.Y(bar.Open);
            var closeY = coordinates.Y(bars[i].Close);
            var height = Math.Max(pixel, Math.Abs(openY - closeY));
            var top = (openY + closeY - height) / 2;
            // A minimum-height body must cover a complete device pixel, including a flat doji.
            if (height == pixel) top = Math.Floor(top / pixel) * pixel;
            var body = new Rect(x - width / 2, top, width, height);
            candles[count++] = new(x, coordinates.Y(high), coordinates.Y(low), body, bars[i].Close.CompareTo(bar.Open));
        }
        Array.Resize(ref candles, count);
        return new(plot, coordinates, visible, candles, prices, times, zone, pixel);
    }

    private static AxisLabel[] CreatePriceLabels(ChartCoordinates coordinates, Rect plot, double gutter,
        decimal? tick, Func<decimal, string> format)
    {
        int Intervals(double labelHeight) =>
            Math.Max(1, (int)(plot.Height * ChartCoordinates.PriceHeightFraction / (labelHeight + 10)));

        int count = Intervals(ChartPalette.Text("0").Height);
        while (true)
        {
            var prices = PriceTicks.Create(coordinates.Viewport, count, tick).Select(price =>
            {
                var value = format(price);
                var text = ChartPalette.Text(value);
                text.MaxTextWidth = gutter - 10;
                var y = coordinates.Y(price);
                return new AxisLabel(text, new Point(plot.Right + 8, y - text.Height / 2), y, value);
            }).ToArray();
            if (prices.Length < 2) return prices;
            // Manual navigation can produce labels longer than the fitted values.
            // Account for wrapping without changing the horizontal transform.
            int readable = Intervals(prices.Max(label => label.Text.Height));
            if (readable >= count) return prices;
            count = readable;
        }
    }

    private static AxisLabel[] CreateTimeLabels(ChartViewport viewport, ChartCoordinates coordinates, Rect plot,
        DisplayTimeZone zone, out FormattedText corner)
    {
        corner = ChartPalette.Text(zone.Label);
        var span = viewport.EndTicks - viewport.StartTicks;
        var target = span / Math.Max(1, (int)(plot.Width / 155));
        var step = TimeSteps.FirstOrDefault(value => value >= target);
        if (step == 0) step = target; // Multi-year histories, still bounded by label count.
        var first = viewport.StartTicks + (step - viewport.StartTicks % step) % step;
        if (first > viewport.EndTicks) first = viewport.StartTicks;
        var labels = new List<AxisLabel>();
        var lastRight = double.NegativeInfinity;
        for (var ticks = first; ticks <= viewport.EndTicks; ticks += step)
        {
            // Fallback starts and long-history steps need not align to a minute or second.
            // The label must preserve the instant at its coordinate, regardless of tick spacing.
            var format = step < TimeSpan.TicksPerSecond || ticks % TimeSpan.TicksPerSecond != 0 ? "yyyy-MM-dd\nHH:mm:ss.fffffff"
                : step < TimeSpan.TicksPerMinute || ticks % TimeSpan.TicksPerMinute != 0 ? "yyyy-MM-dd\nHH:mm:ss" : "yyyy-MM-dd\nHH:mm";
            var instant = new DateTimeOffset(ticks, TimeSpan.Zero);
            var value = zone == DisplayTimeZone.NewYork ? zone.Format(instant, format) : zone.Time(instant, format);
            var text = ChartPalette.Text(value);
            // In a one-label plot keep the subsecond time intact and put EST/EDT in the gutter.
            if (zone == DisplayTimeZone.NewYork && text.Width > plot.Width && labels.Count == 0)
            {
                corner = ChartPalette.Text(zone.LabelAt(instant));
                value = zone.Time(instant, format);
                text = ChartPalette.Text(value);
            }
            var x = coordinates.X(ticks);
            var left = Math.Clamp(x - text.Width / 2, plot.Left, Math.Max(plot.Left, plot.Right - text.Width));
            if (text.Width <= plot.Width && left >= lastRight + 12)
            {
                labels.Add(new(text, new Point(left, plot.Bottom + 10), x, value));
                lastRight = left + text.Width;
            }
        }
        return labels.ToArray();
    }
}

internal static class ChartPalette
{
    public static readonly IBrush Background = Brush.Parse("#101820").ToImmutable();
    public static readonly IBrush Rising = Brush.Parse("#45D6B0").ToImmutable();
    public static readonly IBrush Falling = Brush.Parse("#FF7285").ToImmutable();
    public static readonly IBrush Doji = Brush.Parse("#F4CF78").ToImmutable();
    public static readonly IBrush Foreground = Brush.Parse("#C7D3DF").ToImmutable();
    public static readonly IPen Grid = new Pen(Brush.Parse("#293641"), 1).ToImmutable();
    public static readonly IPen Crosshair = new Pen(Brush.Parse("#8197A9"), 1).ToImmutable();
    public static FormattedText Text(string value) => new(value, CultureInfo.InvariantCulture,
        FlowDirection.LeftToRight, Typeface.Default, 12, Foreground);
}
