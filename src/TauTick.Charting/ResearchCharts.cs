using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using TauTick.MarketData;

namespace TauTick.Charting;

public sealed partial class BarChart
{
    private IReadOnlyList<LiquidityColumn> liquidity = [];
    private ChartViewport? candleFit;
    private bool hasDepthPrices;
    private long largest;
    private static readonly IBrush GapBrush = Brush.Parse("#77AC708D").ToImmutable();

    public void SetLiquidity(IReadOnlyList<LiquidityColumn> columns)
    {
        VerifyAccess();
        liquidity = columns;
        largest = 0;
        long low = long.MaxValue, high = long.MinValue;
        foreach (var level in columns.SelectMany(c => c.Peak.Bids.Concat(c.Peak.Asks)))
        {
            largest = Math.Max(largest, level.Quantity);
            low = Math.Min(low, level.PriceNanos);
            high = Math.Max(high, level.PriceNanos);
        }
        hasDepthPrices = low <= high;
        if (candleFit is { } fit && _viewport != null)
        {
            decimal min = low / 1e9m, max = high / 1e9m;
            _fittedViewport = hasDepthPrices ? new(fit.StartTicks, fit.EndTicks,
                _dataset == null ? min : Math.Min(min, fit.Low),
                _dataset == null ? max : Math.Max(max, fit.High)) : fit;
            _viewport = _viewport.WithPrices(ManualPriceRange, _fittedViewport);
        }
        InvalidateLayout();
    }

    private void DrawLiquidity(DrawingContext context, ChartLayout layout)
    {
        var map = layout.Coordinates;
        foreach (var column in liquidity)
        {
            double left = map.X(column.Start.Ticks), right = map.X(column.End.Ticks);
            if (right < layout.Plot.Left || left > layout.Plot.Right) continue;
            double width = Math.Max(1, right - left);
            if (column.HasGap)
                context.DrawRectangle(GapBrush, null, new Rect(left, layout.Plot.Top, width, layout.Plot.Height));
            foreach (var bid in column.Peak.Bids) Draw(bid, ChartPalette.Rising);
            foreach (var ask in column.Peak.Asks) Draw(ask, ChartPalette.Falling);
            void Draw(BookLevel level, IBrush brush)
            {
                double y = map.Y(level.PriceNanos / 1_000_000_000m);
                if (y < layout.Plot.Top || y > layout.Plot.Bottom) return;
                using var opacity = context.PushOpacity(0.13 + 0.63 * Math.Sqrt((double)level.Quantity / largest));
                context.DrawRectangle(brush, null, new Rect(left, y - 2, width, 4));
            }
        }
    }
}

public sealed record ActivityView(ActivitySeries Series, int First, int Count)
{
    public IReadOnlyList<ActivityBar> Bars => Series.Bars;
}

/// <summary>Ordinal x coordinates, independent of fixed-width BarDataset and its UTC axis.</summary>
public sealed class ActivityChart : Control
{
    private static readonly IBrush Uncertain = Brush.Parse("#C18EEA").ToImmutable();
    public ActivityView View { get; private set; } = new(new([], []), 0, 0);
    public event Action<ActivityBar>? Inspected;

    public void Show(ActivitySeries values) => Restore(new(values, 0, values.Bars.Count));

    public void Restore(ActivityView view)
    {
        VerifyAccess();
        if (view.First < 0 || view.Count < Math.Min(1, view.Bars.Count) || view.First > view.Bars.Count - view.Count)
            throw new ArgumentOutOfRangeException(nameof(view));
        View = view;
        InvalidateVisual();
    }

    private int Index(double x) => View.First + (int)(x * View.Count / Math.Max(1, Bounds.Width - 92));

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var (series, first, count) = View;
        int i = Index(e.GetPosition(this).X);
        if (i >= first && i < first + count) Inspected?.Invoke(series.Bars[i]);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        var (series, first, count) = View;
        var bars = series.Bars;
        if (count == 0) return;
        int target = Index(e.GetPosition(this).X);
        int next = Math.Clamp(count + (e.Delta.Y < 0 ? 1 : -1) * Math.Max(1, count / 4), 1, bars.Count);
        first = Math.Clamp(target - (int)((double)(target - first) * next / count), 0, bars.Count - next);
        Restore(new(series, first, next));
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        var (series, first, count) = View;
        context.DrawRectangle(ChartPalette.Background, null, new Rect(Bounds.Size));
        if (count == 0 || Bounds.Width < 120 || Bounds.Height < 80) return;
        var visible = series.Bars.Skip(first).Take(count).ToArray();
        decimal low = visible.Min(b => b.Low), high = visible.Max(b => b.High);
        double width = (Bounds.Width - 92) / count;
        double Y(decimal price) => 16 + (high == low ? 0.5 : (double)((high - price) / (high - low))) * (Bounds.Height - 64);
        context.DrawText(ChartPalette.Text(high.ToString()), new(Bounds.Width - 88, 8));
        context.DrawText(ChartPalette.Text(low.ToString()), new(Bounds.Width - 88, Bounds.Height - 54));
        for (int i = 0; i < count; i++)
        {
            var bar = visible[i];
            double x = (i + 0.5) * width;
            var color = bar.Close >= bar.Open ? ChartPalette.Rising : ChartPalette.Falling;
            context.DrawLine(new Pen(color), new(x, Y(bar.High)), new(x, Y(bar.Low)));
            context.DrawRectangle(color, null, new Rect(x - width * .26, Math.Min(Y(bar.Open), Y(bar.Close)),
                Math.Max(1, width * .52), Math.Max(1, Math.Abs(Y(bar.Open) - Y(bar.Close)))));
            if (bar.Coverage != TradeCoverageStatus.Complete)
                context.DrawRectangle(Uncertain, null, new Rect(x - width / 2, Bounds.Height - 42, Math.Max(width, 1), 3));
            if (bar.Partial) context.DrawEllipse(ChartPalette.Doji, null, new(x, Bounds.Height - 31), 3, 3);
            if (i % Math.Max(1, (int)Math.Ceiling(80 / width)) == 0)
                context.DrawText(ChartPalette.Text($"#{first + i + 1}"), new(x, Bounds.Height - 21));
        }
    }
}
