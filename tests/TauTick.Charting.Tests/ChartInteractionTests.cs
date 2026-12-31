using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TauTick.Charting.Studies;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TauTick.MarketData;

namespace TauTick.Charting.Tests;

public sealed class ChartInteractionTests
{
    [AvaloniaTheory]
    [InlineData(4)]
    [InlineData(11)]
    public void NarrowDayChartKeepsItsRulerAndGesturesAcrossFractionalTimeLabels(int stepsOut)
    {
        var date = new DateOnly(2028, 3, 30);
        var recipe = SyntheticRecipe.Create(date, date, 314);
        var midnight = new DateTimeOffset(date, TimeOnly.MinValue, TimeSpan.Zero);
        var day = RecordedDay.Import(recipe.OpenDay(date), midnight, recipe.DayRevision(date), TestContext.Current.CancellationToken);
        var bars = ChartTimeframe.M1.Project(day).Select(i => i.Values).OfType<Bar>().ToArray();
        Assert.Equal(1440, bars.Length);
        var chart = new BarChart();
        chart.SetDataset(ChartFixtures.Dataset(bars));
        using var host = new Host(chart, width: 184);
        var fit = chart.VisibleTimeRange;
        var plot = chart.PreparedLayout!.Plot;
        Assert.Equal(90, plot.Width);
        for (int step = 0; step < stepsOut; step++)
        {
            var previous = chart.VisibleTimeRange!;
            host.Window.MouseWheel(plot.Center, new(0, -1));
            var layout = Assert.IsType<ChartLayout>(chart.PreparedLayout);
            Assert.Equal(plot, layout.Plot);
            Assert.NotEmpty(layout.Times);
            Assert.NotEmpty(layout.Candles);
            Assert.True(chart.VisibleTimeRange!.StartUtcTicks < previous.StartUtcTicks);
        }
        var zoomedOut = chart.VisibleTimeRange!;
        host.Window.MouseWheel(plot.Center, new(0, 1));
        Assert.True(chart.VisibleTimeRange!.StartUtcTicks > zoomedOut.StartUtcTicks);
        DoubleClick(chart, plot.Center);
        Assert.Equal(fit, chart.VisibleTimeRange);
        Assert.Null(chart.ManualPriceRange);
    }

    [AvaloniaTheory]
    [InlineData(103.127)]
    [InlineData(105.503)]
    [InlineData(96.52)]
    public void FractionalWheelReversalsHoldTheExactCandleAndUnroundedPrice(double price)
    {
        var data = ChartFixtures.Cases();
        var chart = new BarChart();
        chart.SetDataset(data);
        using var host = new Host(chart);
        Assert.Equal(ChartWheelMode.ZoomXY, chart.WheelMode);
        var bar = data.Bars[1];
        var original = chart.PreparedLayout!.Coordinates;
        var point = new Point(original.CenterX(bar), original.Y((decimal)price));
        for (int i = 0; i < 6; i++)
        foreach (var delta in new[] { 0.125, 3.5, -0.5, -5.25, 2.125 })
        {
            var before = chart.Viewport!;
            host.Window.MouseWheel(point, new(0, delta));
            var after = chart.PreparedLayout!.Coordinates;
            Assert.Equal(delta > 0, after.Viewport.PriceSpan < before.PriceSpan);
            Assert.Equal(delta > 0, after.Viewport.EndTicks - after.Viewport.StartTicks < before.EndTicks - before.StartTicks);
            Assert.Equal(point.X, after.CenterX(bar), 5);
            Assert.Equal(point.Y, after.Y((decimal)price), 7);
            Assert.Same(bar, chart.InspectedBar);
        }
        Assert.Equal(original.Viewport.PriceSpan, chart.Viewport!.PriceSpan, 8);
        Assert.Same(data, chart.Dataset);
    }

    [AvaloniaTheory]
    [InlineData(ChartWheelMode.ZoomXY)]
    [InlineData(ChartWheelMode.Zoom)]
    [InlineData(ChartWheelMode.Scroll)]
    public void WheelUsesTheCurrentRegionAndControlOverridesEveryPlotMode(ChartWheelMode mode)
    {
        var chart = new BarChart { WheelMode = mode };
        chart.SetDataset(ChartFixtures.History(120));
        using var host = new Host(chart);
        var plot = chart.PreparedLayout!.Plot;
        var point = plot.TopLeft + new Vector(plot.Width * 0.25, plot.Height * 0.32);
        var time = new Point(point.X, plot.Bottom + 8);
        var price = new Point(plot.Right + 10, point.Y);
        var fit = chart.Viewport!;
        static long Span(ChartViewport view) => view.EndTicks - view.StartTicks;
        static decimal Anchor(ChartViewport view) => view.StartTicks + Span(view) * 0.25m;

        host.Window.MouseWheel(point, new(0, 0.5));
        var first = chart.Viewport!;
        if (mode == ChartWheelMode.Scroll)
        {
            Assert.Equal(Span(fit), Span(first));
            Assert.True(first.StartTicks < fit.StartTicks);
        }
        else
        {
            Assert.True(Span(first) < Span(fit));
            Assert.InRange(Math.Abs(Anchor(fit) - Anchor(first)), 0, 1);
        }
        Assert.Equal(mode == ChartWheelMode.ZoomXY, first.IsPriceManual);
        // Change target without sending any intervening pointer-move events.
        host.Window.MouseWheel(price, new(0, 1));
        var stretched = chart.Viewport!;
        Assert.Equal((first.StartTicks, first.EndTicks), (stretched.StartTicks, stretched.EndTicks));
        Assert.True(stretched.PriceSpan < first.PriceSpan);
        Assert.Equal(first.Low + first.High, stretched.Low + stretched.High, 10);
        Assert.Null(chart.InspectionPosition);
        host.Window.MouseWheel(time, new(0, -2));
        var wider = chart.Viewport!;
        Assert.True(Span(wider) > Span(first));
        Assert.InRange(Math.Abs(Anchor(first) - Anchor(wider)), 0, 1);
        Assert.Equal(stretched.ManualPriceRange, wider.ManualPriceRange);
        host.Window.MouseWheel(point, new(0, 1), RawInputModifiers.Control);
        var control = chart.Viewport!;
        Assert.True(Span(control) < Span(wider));
        Assert.InRange(Math.Abs(Anchor(wider) - Anchor(control)), 0, 1);
        Assert.Equal(stretched.ManualPriceRange, control.ManualPriceRange);
        Assert.Equal(point, chart.InspectionPosition);
        host.Window.MouseWheel(price, new(0, -1));
        Assert.Equal(first.PriceSpan, chart.Viewport!.PriceSpan, 8);
        Assert.Equal(mode, chart.WheelMode);
    }

    [AvaloniaFact]
    public void DeepZoomKeepsTheGeneratedFootprintUnderThePointerInBothDirections()
    {
        var date = new DateOnly(2028, 3, 30);
        var recipe = SyntheticRecipe.Create(date, date, 314);
        var midnight = new DateTimeOffset(date, TimeOnly.MinValue, TimeSpan.Zero);
        var stop = TestContext.Current.CancellationToken;
        var day = RecordedDay.Import(recipe.OpenDay(date), midnight, recipe.DayRevision(date), stop);
        var intervals = ChartTimeframe.M1.Project(day);
        var template = ChartFixtures.Cases();
        var data = new BarDataset(template.Instrument, template.Source, intervals.Select(i => i.Values).OfType<Bar>());
        var chart = new BarChart();
        chart.SetDataset(data);
        chart.SetIntervals(intervals);
        chart.SetFootprints(true, day.PrepareFootprints(recipe.OpenDay(date), day.Revision, stop));
        using var host = new Host(chart, width: 1054, height: 566);
        var candle = data.Bars[139];
        var pointer = new Point(107, 192);
        Assert.Equal(midnight.AddMinutes(139), candle.StartUtc);
        foreach (var (count, delta) in new[] { (210, 1), (40, -1) })
        for (int step = 1; step <= count; step++)
        {
            host.Window.MouseWheel(pointer, new(0, delta));
            var map = chart.PreparedLayout!.Coordinates;
            Assert.Equal(pointer.X, map.CenterX(candle), 5);
            Assert.Equal(pointer.Y, map.Y(97), 6);
            if (chart.ShowingFootprints) Assert.Contains("Bid 11 × Ask 0", chart.InspectionReadout);
        }
    }

    [AvaloniaTheory]
    [InlineData(453, 515, 99, 0)]
    [InlineData(453.1875, 496.625, 99.25, 0)]
    [InlineData(165, 74, 105, 500)]
    public void FractionalScalingKeepsPhysicalPixelsAndSubpixelsUnderThePointer(double x, double y, double price, int top)
    {
        const double scale = 1.5;
        var chart = new BarChart { Margin = new Thickness(0, top / scale, 0, 0) };
        var data = ChartFixtures.Cases();
        chart.SetDataset(data);
        using var host = new Host(chart);
        host.Window.SetRenderScaling(scale);
        host.Window.Width = 1581 / scale;
        host.Window.Height = (799 + top) / scale;
        host.Refresh();
        var plot = chart.PreparedLayout!.Plot;
        Assert.Equal(1440, plot.Width * scale, 8);
        Assert.Equal(700, plot.Height * scale, 8);
        var point = new Point(x / scale, (y + top) / scale);
        var instant = ChartFixtures.Start.Ticks + (long)Math.Round((x - 21) * (5 * ChartFixtures.Minute.Ticks) / 1440);
        var bar = data.Bars.Single(b => b.StartUtc.Ticks <= instant && instant < b.EndUtc.Ticks);
        for (int step = 0; step < 200; step++)
        {
            host.Window.MouseWheel(point, new(0, 1));
            var map = chart.PreparedLayout!.Coordinates;
            Assert.Equal(x, map.X(instant) * scale, 5);
            Assert.Equal(y, map.Y((decimal)price) * scale, 6);
            Assert.Same(bar, chart.InspectedBar);
        }
    }

    [AvaloniaTheory]
    [InlineData(1, 1060, 566, 336, 332, 0)]
    [InlineData(1.5, 1587, 799, 503, 466, 0)]
    [InlineData(1.5, 336, 799, 86, 466, 500)]
    public void DeepZoomKeepsTheUnroundedInstantAndPriceUntilTheDisplayLimit(
        double scale, int width, int height, int x, int y, int left)
    {
        const long duration = 3_000_000_000_000_000_000;
        var interval = TimeSpan.FromTicks(1);
        var start = DateTimeOffset.MinValue;
        var chart = new BarChart { Margin = new Thickness(left / scale, 0, 0, 0) };
        chart.SetDataset(ChartFixtures.Dataset(
            new(start, interval, 95, 95, 95, 95, 1),
            new(start.AddTicks(duration / 3), interval, 100, 100, 100, 100, 1),
            new(start.AddTicks(duration - 1), interval, 110, 110, 110, 110, 1)));
        using var host = new Host(chart);
        host.Window.SetRenderScaling(scale);
        host.Window.Width = (width + left) / scale;
        host.Window.Height = height / scale;
        host.Refresh();
        var point = new Point((x + left) / scale, y / scale);
        for (int i = 0; i < 200; i++)
        {
            host.Window.MouseWheel(point, new(0, 1));
            var map = chart.PreparedLayout!.Coordinates;
            // The projected instant can move at most half a UTC tick when the start is rounded.
            Assert.InRange(Math.Abs(map.X(duration / 3) - x / scale), 0, map.IntervalWidth(interval) / 2 + 1e-9);
            Assert.Equal(point.Y, map.Y(100), 6);
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void WheelReversalLeavesTheSmallestPriceRangeOnTheAxisAndPlot(bool axis)
    {
        var chart = new BarChart();
        chart.SetDataset(ChartFixtures.Cases());
        using var host = new Host(chart, width: 1060, height: 566);
        var pointer = axis ? new Point(1010, 262) : new Point(304, 127);
        var fit = chart.VisibleTimeRange;
        for (int i = 0; i < 340; i++) host.Window.MouseWheel(pointer, new(0, 1));
        var deep = chart.Viewport!;
        Assert.True(deep.PriceSpan < 1e-24);
        for (int i = 0; i < 50; i++)
        {
            var prior = chart.Viewport!;
            host.Window.MouseWheel(pointer, new(0, -1));
            Assert.True(chart.Viewport!.PriceSpan > prior.PriceSpan);
        }
        if (axis) Assert.Equal(fit, chart.VisibleTimeRange);
        else Assert.True(chart.Viewport!.EndTicks - chart.Viewport.StartTicks > deep.EndTicks - deep.StartTicks);
    }

    [AvaloniaFact]
    public void WheelAnchorsFollowPointerChangesPanRestoreCalendarBoundsAndReset()
    {
        var chart = new BarChart();
        chart.SetDataset(ChartFixtures.Cases());
        using var host = new Host(chart, width: 1060, height: 566);
        var a = new Point(336, 332);
        var b = new Point(658, 192);
        void Check(Point point)
        {
            var before = chart.PreparedLayout!.Coordinates;
            var time = before.TimeFractionAt(point.X);
            var price = before.PriceAnchorFractionAt(point.Y);
            decimal AtX(ChartViewport view) => view.StartTicks + (view.EndTicks - view.StartTicks) * time;
            decimal AtY(ChartViewport view) => view.Low + (view.High - view.Low) * price;
            host.Window.MouseWheel(point, new(0, 0.5));
            Assert.InRange(Math.Abs(AtX(before.Viewport) - AtX(chart.Viewport!)), 0, 1);
            Assert.Equal(AtY(before.Viewport), AtY(chart.Viewport!), 20);
        }

        Check(a);
        Check(b);
        Drag(host.Window, b, new(75, -45));
        Check(b);
        host.Window.MouseWheel(new Point(1020, 110), new(0, -1));
        Check(b);
        chart.WheelMode = ChartWheelMode.Scroll;
        host.Window.MouseWheel(b, new(0, -1));
        chart.WheelMode = ChartWheelMode.ZoomXY;
        Check(b);
        Assert.True(chart.TryRestorePriceRange(new(110, 150)));
        Check(b);
        Assert.True(chart.TryRestoreTimeRange(new(1, ChartFixtures.Minute.Ticks * 10)));
        host.Window.MouseWheel(b, new(0, -3));
        Assert.Equal(0, chart.Viewport!.StartTicks);
        Check(b);
        chart.FitToData();
        Check(b);
    }

    [AvaloniaFact]
    public void SingleTickRulerCanZoomOutAndBackToOneBar()
    {
        var chart = new BarChart();
        chart.SetDataset(ChartFixtures.Dataset(new Bar(ChartFixtures.Start, TimeSpan.FromTicks(1), 100, 101, 99, 100, 0)));
        using var host = new Host(chart);
        var plot = chart.PreparedLayout!.Plot;
        var point = new Point(plot.Center.X, plot.Bottom + 10);
        long Span() => chart.Viewport!.EndTicks - chart.Viewport.StartTicks;
        for (int i = 0; i < 50; i++) host.Window.MouseWheel(point, new(0, -1));
        Assert.True(Span() > 1);
        for (int i = 0; i < 60; i++) host.Window.MouseWheel(point, new(0, 1));
        Assert.Equal(1, Span());
        host.Window.MouseWheel(point, new(0, -0.125));
        Assert.True(Span() > 1);
        Assert.Null(chart.ManualPriceRange);
    }

    [AvaloniaTheory]
    [InlineData(1, 10, 1)]
    [InlineData(20, 80, 0.125)]
    [InlineData(39, 10, 1)]
    [InlineData(600000000, 80, 0.125)]
    public void ScrollAccumulatesBothDirectionsWithoutChangingSpanOrPrices(long span, int count, double delta)
    {
        var chart = new BarChart { WheelMode = ChartWheelMode.Scroll };
        chart.SetDataset(ChartFixtures.Dataset(new Bar(ChartFixtures.Start, TimeSpan.FromTicks(span), 100, 101, 99, 100, 1)));
        using var host = new Host(chart);
        var point = chart.PreparedLayout!.Plot.Center;
        var fit = chart.Viewport!;
        host.Window.MouseWheel(point, new(0, -10));
        var later = chart.Viewport!;
        Assert.Equal(fit.WithTime(fit.StartTicks + span, fit.EndTicks + span), later);
        chart.FitToData();

        void Scroll(int steps, double amount)
        {
            for (int i = 0; i < steps; i++) host.Window.MouseWheel(point, new(0, amount));
        }
        Scroll(count, -delta);
        Assert.Equal(later, chart.Viewport);
        Scroll(2 * count, delta);
        Assert.Equal(fit.WithTime(fit.StartTicks - span, fit.EndTicks - span), chart.Viewport);
        Scroll(count, -delta);
        Assert.Equal(fit, chart.Viewport);
    }

    [AvaloniaFact]
    public void PartialScrollReversesAndStartsFreshAfterOtherGesturesOrViewportChanges()
    {
        var chart = new BarChart { WheelMode = ChartWheelMode.Scroll };
        var data = ChartFixtures.Dataset(new Bar(ChartFixtures.Start, TimeSpan.FromTicks(1), 100, 101, 99, 100, 1));
        chart.SetDataset(data);
        using var host = new Host(chart);
        var plot = chart.PreparedLayout!.Plot;
        var point = plot.Center;
        var first = chart.Viewport!.StartTicks;
        void Wheel(double delta) => host.Window.MouseWheel(point, new(0, delta));

        Wheel(-4);
        Wheel(6);
        Assert.Equal(first, chart.Viewport!.StartTicks);
        Wheel(4);
        Assert.Equal(first - 1, chart.Viewport.StartTicks);

        void CheckReset(Action interrupt)
        {
            chart.FitToData();
            Wheel(-4);
            interrupt();
            var view = chart.Viewport!;
            Wheel(-2);
            Assert.Equal(view, chart.Viewport);
            Wheel(-4);
            Assert.Equal(view.WithTime(view.StartTicks + 1, view.EndTicks + 1), chart.Viewport);
        }
        CheckReset(chart.FitToData);
        CheckReset(() => chart.TryRestoreTimeRange(new(first + 100, first + 101)));
        CheckReset(() => chart.TryRestorePriceRange(new(80, 120)));
        CheckReset(() => chart.SetDataset(data, null, preserveNavigation: true));
        CheckReset(() => { chart.WheelMode = ChartWheelMode.Zoom; chart.WheelMode = ChartWheelMode.Scroll; });
        CheckReset(() => host.Window.MouseWheel(point, new(0, 1), RawInputModifiers.Control));
        CheckReset(() => host.Window.MouseWheel(new(point.X, plot.Bottom + 8), new(0, 1)));
        CheckReset(() => host.Window.MouseWheel(new(plot.Right + 8, point.Y), new(0, 1)));
        CheckReset(() => Drag(host.Window, point, new(10, 0)));

        foreach (var edge in new[] { 0L, DateTimeOffset.MaxValue.Ticks - 1 })
        {
            Assert.True(chart.TryRestoreTimeRange(new(edge, edge + 1)));
            int direction = edge == 0 ? 1 : -1;
            Wheel(24 * direction);
            Assert.Equal(edge, chart.Viewport.StartTicks);
            Wheel(-6 * direction);
            Assert.Equal(edge + direction, chart.Viewport.StartTicks);
        }
    }

    [AvaloniaFact]
    public void FullPriceGridUsesTheHeadroomAndStaysClearOfTheTimeRulerAndReservedStudy()
    {
        var data = ChartFixtures.Cases();
        var chart = new BarChart();
        chart.SetDataset(data);
        var study = new ClickStudy { ReservedHeight = 120 };
        chart.SetStudies([new(Guid.NewGuid(), data, study)]);
        using var host = new Host(chart);
        host.Window.Height = 940;
        host.Refresh();
        var layout = chart.PreparedLayout!;
        var plot = layout.Plot;
        Assert.Contains(layout.Prices, label => label.Coordinate < layout.Coordinates.Y(105));
        Assert.Contains(layout.Prices, label => label.Coordinate > layout.Coordinates.Y(97));
        Assert.All(layout.Prices, label =>
        {
            var price = decimal.Parse(label.Value, System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(0, price % 0.25m);
            Assert.Equal(layout.Coordinates.Y(price), label.Coordinate);
        });
        AssertPriceLabelsFit(layout);
        var reserved = new Point(plot.Center.X, chart.Bounds.Height - 20);
        host.Window.MouseWheel(reserved, new(0, 1));
        Assert.Same(layout, chart.PreparedLayout);
        Assert.True(plot.Bottom + 54 <= chart.Bounds.Height - study.ReservedHeight);
    }

    [AvaloniaFact]
    public void RoundingAtDecimalLimitsKeepsPriceLabelsSeparateAndInsideThePlot()
    {
        var data = ChartFixtures.Cases();
        var fit = ChartViewport.Fit(data);
        const decimal quantum = 0.0000000000000000000000000001m;
        foreach (var range in new ChartPriceRange[]
        {
            new(0, quantum), new(-quantum, 0),
            new(decimal.MaxValue - 1, decimal.MaxValue), new(decimal.MinValue, decimal.MinValue + 5),
            new(decimal.MaxValue - 5, decimal.MaxValue), new(decimal.MinValue, decimal.MinValue + 3)
        })
        {
            var view = fit.WithPrices(range, fit);
            foreach (var height in new[] { 100, 135, 142, 190, 224, 600 })
            {
                var layout = ChartLayout.Create(data, view, new Size(480, height), 1, fit)!;
                if (height == 600) Assert.NotEmpty(layout.Prices);
                AssertPriceLabelsFit(layout);
            }
        }
    }

    [AvaloniaFact]
    public void DeepZoomWithoutAnInstrumentTickKeepsWrappedPriceLabelsSeparate()
    {
        var data = ChartFixtures.Dataset(ChartFixtures.Cases().Bars.ToArray());
        var chart = new BarChart();
        chart.SetDataset(data);
        using var host = new Host(chart, width: 480);
        host.Window.Height = 142;
        host.Refresh();
        for (int step = 0; step < 329; step++)
        {
            host.Window.MouseWheel(new Point(130, 34), new(0, 1));
            AssertPriceLabelsFit(chart.PreparedLayout!);
        }
        Assert.Single(chart.PreparedLayout!.Prices);
    }

    private static void AssertPriceLabelsFit(ChartLayout layout)
    {
        Assert.All(layout.Prices, label =>
            Assert.InRange(label.Origin.Y, layout.Plot.Top, layout.Plot.Bottom - label.Text.Height));
        Assert.All(layout.Prices.Zip(layout.Prices.Skip(1)), pair =>
            Assert.True(pair.Second.Origin.Y + pair.Second.Text.Height < pair.First.Origin.Y));
    }

    [AvaloniaFact]
    public void FlatPriceZoomCreatesAReversibleScaleAndAnUnpricedFrameStillZoomsInTime()
    {
        var chart = new BarChart();
        var data = ChartFixtures.Dataset(ChartFixtures.Cases().Bars[^1]);
        chart.SetDataset(data);
        using var host = new Host(chart);
        var point = chart.PreparedLayout!.Plot.Center;
        host.Window.MouseWheel(point, new(0, -0.5));
        Assert.NotNull(chart.ManualPriceRange);
        Assert.Equal(point.Y, chart.PreparedLayout!.Coordinates.Y(100), 8);
        var wider = chart.VisibleTimeRange!;
        chart.SetEmptyTimeRange(wider, data.Interval);
        host.Window.MouseWheel(point, new(0, 0.25));
        Assert.NotEqual(wider, chart.VisibleTimeRange);
        Assert.Null(chart.ManualPriceRange);
        Assert.Empty(chart.PreparedLayout!.Prices);
    }

    [AvaloniaFact]
    public void RestoredBlankTimeWindowRemainsNavigableAndInvalidRangesAreIgnored()
    {
        var chart = new BarChart();
        var data = ChartFixtures.Cases();
        chart.SetDataset(data);
        using var host = new Host(chart);
        var fit = chart.VisibleTimeRange!;
        var blank = new ChartTimeRange(ChartFixtures.Start.AddDays(1).Ticks, ChartFixtures.Start.AddDays(2).Ticks);
        Assert.True(chart.TryRestoreTimeRange(blank));
        Assert.Empty(chart.PreparedLayout!.Candles);
        Assert.False(chart.TryRestoreTimeRange(new(long.MinValue, long.MaxValue)));
        Assert.False(chart.TryRestoreTimeRange(new(0, DateTimeOffset.MaxValue.Ticks + 1)));
        Assert.False(chart.TryRestoreTimeRange(new(0, data.Interval.Ticks - 1)));
        Assert.False(chart.TryRestoreTimeRange(new(123, 123)));
        Assert.Equal(blank, chart.VisibleTimeRange);
        Drag(host.Window, chart.PreparedLayout.Plot.Center, new(40, 25));
        Assert.True(chart.VisibleTimeRange!.StartUtcTicks < blank.StartUtcTicks);
        var manual = chart.ManualPriceRange;
        Assert.NotNull(manual);
        Assert.True(chart.TryRestoreTimeRange(fit));
        Assert.Equal(manual, chart.ManualPriceRange);
        chart.FitToData();
        Assert.Null(chart.ManualPriceRange);
    }

    [AvaloniaFact]
    public void RepeatedWheelZoomHoldsUtcInsideAMonthGapAndInspectsTheExactLastCandle()
    {
        var start = ChartFixtures.Start;
        var last = new Bar(start.AddDays(29), ChartFixtures.Minute, 112.25m, 114, 110, 113, 42);
        var chart = new BarChart();
        chart.SetDataset(ChartFixtures.Dataset(new(start, ChartFixtures.Minute, 99, 99, 99, 99, 0), last));
        using var host = new Host(chart);
        var plot = chart.PreparedLayout!.Plot;
        var point = new Point(plot.Left + plot.Width * 0.37, plot.Center.Y);
        decimal AtPointer() => chart.Viewport!.StartTicks + 0.37m * (chart.Viewport.EndTicks - chart.Viewport.StartTicks);
        foreach (var delta in new[] { 4, 8, 15, -3, 10, -5 })
        {
            var before = AtPointer();
            host.Window.MouseWheel(point, new(0, delta));
            Assert.InRange(Math.Abs(AtPointer() - before), 0, 1);
            Assert.Null(chart.InspectedBar);
            Assert.Empty(chart.PreparedLayout!.Candles);
        }
        Assert.True(chart.TryRestoreTimeRange(new(last.StartUtc.AddMinutes(-3).Ticks, last.EndUtc.Ticks)));
        var x = chart.PreparedLayout!.Coordinates.CenterX(last);
        host.Window.MouseMove(new(x, point.Y));
        Assert.Same(last, chart.InspectedBar);
        Assert.Contains("O 112.25   H 114\nL 110   C 113\nV 42", chart.InspectionReadout);
        chart.FitToData();
        Assert.Equal(new ChartTimeRange(start.Ticks, last.EndUtc.Ticks), chart.VisibleTimeRange);
    }

    [AvaloniaFact]
    public void SetDatasetInputPanZoomResetReplaceAndClearUseTheRealControl()
    {
        var chart = new BarChart();
        var data = ChartFixtures.History(100);
        chart.SetDataset(data);
        using var host = new Host(chart);
        var fit = chart.Viewport!;
        var plot = chart.PreparedLayout!.Plot;
        var pointer = new Point(plot.X + plot.Width * 0.3, plot.Center.Y);
        var before = fit.StartTicks + (decimal)0.3 * (fit.EndTicks - fit.StartTicks);
        host.Window.MouseWheel(pointer, new(0, 5));
        var zoomed = chart.Viewport!;
        var after = zoomed.StartTicks + (decimal)0.3 * (zoomed.EndTicks - zoomed.StartTicks);
        Assert.InRange(Math.Abs(after - before), 0, 1);
        Assert.True(zoomed.EndTicks - zoomed.StartTicks < fit.EndTicks - fit.StartTicks);
        Assert.True(zoomed.Low > fit.Low && zoomed.High < fit.High);
        host.Window.MouseDown(pointer, MouseButton.Left);
        Assert.True(chart.IsDragging);
        host.Window.MouseMove(pointer + new Vector(-100, 0), RawInputModifiers.LeftMouseButton);
        Assert.True(chart.Viewport!.StartTicks > zoomed.StartTicks);
        host.Window.MouseUp(pointer + new Vector(-100, 0), MouseButton.Left);
        Assert.False(chart.IsDragging);
        // A native double click is represented by the routed click-count contract.
        DoubleClick(chart, pointer);
        Assert.Same(fit, chart.Viewport);
        Assert.Same(data, chart.Dataset);
        Assert.NotNull(chart.InspectedBar);
        chart.SetDataset(ChartFixtures.Cases());
        Assert.Null(chart.InspectedBar);
        Assert.Null(chart.InspectionPosition);
        Assert.Equal(ChartFixtures.Start.Ticks, chart.Viewport!.StartTicks);
        host.Window.MouseMove(pointer);
        Assert.NotNull(chart.InspectedBar);
        chart.ClearDataset();
        Assert.Null(chart.Viewport);
        Assert.Null(chart.InspectedBar);
        host.Window.MouseWheel(pointer, new(0, 100));
        host.Window.MouseDown(pointer, MouseButton.Left);
        host.Window.MouseMove(pointer, RawInputModifiers.LeftMouseButton);
        host.Window.MouseUp(pointer, MouseButton.Left);
        Assert.False(chart.IsDragging);
        Assert.Null(chart.PreparedLayout);
    }

    [AvaloniaFact]
    public void DayFitIncludesEmptyEdgesAndOnlyClicksSelectPricedIntervals()
    {
        var data = ChartFixtures.Cases();
        var chart = new BarChart();
        var midnight = new DateTimeOffset(ChartFixtures.Start.UtcDateTime.Date, TimeSpan.Zero);
        var day = new ChartTimeRange(midnight.Ticks, midnight.AddDays(1).Ticks);
        chart.SetDataset(data, day);
        using var host = new Host(chart);
        Assert.Equal(day, chart.VisibleTimeRange);
        Assert.True(chart.TryRestoreTimeRange(new(data.Coverage.StartUtc.Ticks, data.Coverage.EndUtc.Ticks)));
        var layout = chart.PreparedLayout!;
        var selected = new List<TauTick.MarketData.Bar>();
        chart.BarClicked += selected.Add;
        var candle = new Point(layout.Coordinates.CenterX(data.Bars[0]), layout.Plot.Center.Y);
        var gap = new Point(layout.Coordinates.X(ChartFixtures.Start.AddMinutes(3).Ticks), candle.Y);
        host.Window.MouseDown(candle, MouseButton.Left);
        host.Window.MouseUp(candle, MouseButton.Left);
        host.Window.MouseDown(gap, MouseButton.Left);
        host.Window.MouseUp(gap, MouseButton.Left);
        host.Window.MouseDown(candle, MouseButton.Left);
        host.Window.MouseMove(candle + new Vector(70, 0), RawInputModifiers.LeftMouseButton);
        host.Window.MouseUp(candle + new Vector(70, 0), MouseButton.Left);
        Assert.Same(data.Bars[0], Assert.Single(selected));
        chart.FitToData();
        Assert.Equal(day, chart.VisibleTimeRange);
    }

    [AvaloniaFact]
    public void EmptyDayHasNavigableTimeAxisAndNoPriceTicks()
    {
        var chart = new BarChart();
        var start = ChartFixtures.Start.UtcDateTime.Date.Ticks;
        var day = new ChartTimeRange(start, start + TimeSpan.TicksPerDay);
        chart.SetEmptyTimeRange(day, TimeSpan.FromSeconds(15));
        using var host = new Host(chart);
        Assert.Equal(day, chart.VisibleTimeRange);
        var layout = chart.PreparedLayout!;
        Assert.NotEmpty(layout.Times);
        Assert.Empty(layout.Candles);
        Assert.Empty(layout.Prices);
        var point = layout.Plot.Center;
        host.Window.MouseWheel(point, new(0, 5));
        var zoomed = chart.VisibleTimeRange!;
        Assert.True(zoomed.EndUtcTicks - zoomed.StartUtcTicks < TimeSpan.TicksPerDay);
        host.Window.MouseDown(point, MouseButton.Left);
        host.Window.MouseMove(point + new Vector(80, 0), RawInputModifiers.LeftMouseButton);
        host.Window.MouseUp(point + new Vector(80, 0), MouseButton.Left);
        Assert.True(chart.VisibleTimeRange!.StartUtcTicks < zoomed.StartUtcTicks);
        Assert.Null(chart.InspectedBar);
        chart.FitToData();
        Assert.Equal(day, chart.VisibleTimeRange);
        chart.ClearDataset();
        Assert.Null(chart.VisibleTimeRange);
    }

    [AvaloniaFact]
    public void PointerInspectsQuietPartialAndMissingCoverageWithoutPrices()
    {
        var chart = new BarChart();
        var start = ChartFixtures.Start;
        var width = TimeSpan.FromMinutes(5);
        chart.SetEmptyTimeRange(new(start.Ticks, (start + width * 3).Ticks), width);
        chart.SetIntervals([
            new(start, width, null, TradeCoverageStatus.Complete, true, null),
            new(start + width, width, null, TradeCoverageStatus.Partial, false, null),
            new(start + width * 2, width, null, TradeCoverageStatus.Missing, false, null)]);
        using var host = new Host(chart);
        var layout = chart.PreparedLayout!;
        void Hover(int i) => host.Window.MouseMove(new(layout.Coordinates.X((start + i * width).AddMinutes(1).Ticks), layout.Plot.Center.Y));
        Hover(0);
        Assert.Contains("V 0\nQuiet · complete coverage", chart.InspectionReadout);
        Hover(1);
        Assert.Contains("V unknown\nPartial coverage", chart.InspectionReadout);
        Hover(2);
        Assert.Contains("V unknown\nMissing coverage", chart.InspectionReadout);
    }

    [AvaloniaFact]
    public void InspectionReusesGeometryAndHonorsGapBoundariesExitAndExactReadout()
    {
        var chart = new BarChart();
        var data = ChartFixtures.Cases();
        chart.SetDataset(data);
        using var host = new Host(chart);
        var prepared = chart.PreparedLayout!;
        Point At(int minute) => new(prepared.Coordinates.X(ChartFixtures.Start.AddMinutes(minute).Ticks), prepared.Plot.Center.Y);
        using var target = new RenderTargetBitmap(new(900, 500), new(96, 96));
        for (var i = 0; i < 50; i++)
        {
            host.Window.MouseMove(At(0) + new Vector(i, 0));
            target.Render(chart);
            Assert.Same(prepared, chart.PreparedLayout);
            Assert.Same(prepared.Candles, chart.PreparedLayout!.Candles);
            Assert.Same(prepared.Times, chart.PreparedLayout.Times);
        }
        Assert.Same(data.Bars[0], chart.InspectedBar);
        Assert.Equal("2025-09-22 09:30:00.0000000 UTC\nO 100   H 105\nL 98   C 103\nV 12", chart.InspectionReadout);
        host.Window.MouseMove(At(1));
        Assert.Same(data.Bars[1], chart.InspectedBar);
        host.Window.MouseMove(At(3));
        Assert.Null(chart.InspectedBar);
        Assert.NotNull(chart.InspectionPosition); // Crosshair remains in an empty interval.
        host.Window.MouseMove(At(4));
        Assert.Same(data.Bars[3], chart.InspectedBar);
        Assert.EndsWith("V 0", chart.InspectionReadout);
        host.Window.MouseMove(new(prepared.Plot.Right + 10, prepared.Plot.Center.Y));
        Assert.Null(chart.InspectionPosition);
        Assert.Null(chart.InspectionReadout);
        Assert.Same(prepared, chart.PreparedLayout);
    }

    [AvaloniaTheory]
    [InlineData("release")]
    [InlineData("loss")]
    [InlineData("clear")]
    [InlineData("replace")]
    [InlineData("detach")]
    [InlineData("resize")]
    [InlineData("scale")]
    public void CaptureIsReleasedAndStateCannotLeakAcrossLifecycleChanges(string action)
    {
        var chart = new BarChart();
        chart.SetDataset(ChartFixtures.History(100));
        using var host = new Host(chart);
        var point = chart.PreparedLayout!.Plot.Center;
        host.Window.MouseWheel(point, new(0, 5));
        var pointer = Press(chart, point);
        Assert.Same(chart, pointer.Captured);
        Assert.True(chart.IsDragging);
        switch (action)
        {
            case "release":
                chart.RaiseEvent(new PointerReleasedEventArgs(chart, pointer, chart, point, 0,
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
                break;
            case "loss": pointer.Capture(null); break;
            case "clear": chart.ClearDataset(); break;
            case "replace": chart.SetDataset(ChartFixtures.Cases()); break;
            case "detach": host.Window.Content = null; break;
            case "resize": host.Window.Width = 600; host.Refresh(); break;
            case "scale": host.Window.SetRenderScaling(2); break;
        }
        Assert.False(chart.IsDragging);
        Assert.Null(pointer.Captured);
        if (action != "release") Assert.Null(chart.InspectedBar);
    }

    [AvaloniaFact]
    public void DragContinuesBeyondPlotAndReleaseOutsideHidesInspection()
    {
        var chart = new BarChart();
        var data = ChartFixtures.History(100);
        chart.SetDataset(data);
        using var host = new Host(chart);
        var point = chart.PreparedLayout!.Plot.Center;
        host.Window.MouseWheel(point, new(0, 5));
        host.Window.MouseDown(point, MouseButton.Left);
        host.Window.MouseMove(new(-2000, point.Y), RawInputModifiers.LeftMouseButton);
        Assert.True(chart.IsDragging);
        Assert.True(chart.Viewport!.StartTicks > data.Coverage.EndUtc.Ticks);
        Assert.Empty(chart.PreparedLayout!.Candles);
        Assert.Null(chart.InspectionPosition);
        host.Window.MouseUp(new(-2000, point.Y), MouseButton.Left);
        Assert.False(chart.IsDragging);
        Assert.Null(chart.InspectedBar);
    }

    [AvaloniaFact]
    public void ResizedAndScaledInputUsesLogicalCoordinatesAndOutsideGesturesDoNothing()
    {
        var chart = new BarChart();
        var data = ChartFixtures.Cases();
        chart.SetDataset(data);
        using var host = new Host(chart);
        foreach (var scale in new[] { 1.0, 1.25, 2.0 })
        {
            host.Window.SetRenderScaling(scale);
            host.Window.Width = 650 + scale * 50;
            host.Refresh();
            var layout = chart.PreparedLayout!;
            var point = new Point(layout.Coordinates.CenterX(data.Bars[1]), layout.Plot.Center.Y);
            host.Window.MouseMove(point);
            Assert.Same(data.Bars[1], chart.InspectedBar);
            var viewport = chart.Viewport;
            var outside = new Point(layout.Plot.Right + 5, layout.Plot.Bottom + 5);
            host.Window.MouseWheel(outside, new(0, 5));
            host.Window.MouseDown(outside, MouseButton.Left);
            host.Window.MouseMove(outside + new Vector(40, 0), RawInputModifiers.LeftMouseButton);
            host.Window.MouseUp(outside, MouseButton.Left);
            Assert.Same(viewport, chart.Viewport);
            Assert.False(chart.IsDragging);
        }
    }

    [AvaloniaFact]
    public void IndependentAxesUseSharedGeometryAndPriceResetPreservesPointedTime()
    {
        var data = ChartFixtures.Cases();
        var chart = new BarChart();
        chart.SetDataset(data);
        using var host = new Host(chart);
        var layout = chart.PreparedLayout!;
        var fit = chart.Viewport!;
        var candle = layout.Candles[1];
        var plot = layout.Plot;
        var price = new Point(plot.Right + 10, plot.Center.Y);
        var time = new Point(plot.Center.X, plot.Bottom + 10);
        host.Window.MouseMove(price);
        Assert.Equal(StandardCursorType.SizeNorthSouth.ToString(), chart.Cursor!.ToString());
        Drag(host.Window, price, new(0, -160));
        Assert.Equal(fit.PriceSpan / 2, chart.Viewport!.PriceSpan, 10);
        var stretch = chart.PreparedLayout!;
        Assert.Equal(candle.X, stretch.Candles[1].X);
        Assert.Equal((candle.LowY - candle.HighY) * 2, stretch.Candles[1].LowY - stretch.Candles[1].HighY, 8);
        Assert.All(stretch.Prices, label => Assert.Equal(stretch.Coordinates.Y(decimal.Parse(label.Value,
            System.Globalization.CultureInfo.InvariantCulture)), label.Coordinate));
        // Some native platforms classify a quick second drag as a double-click on press.
        var secondPress = Press(chart, price, clickCount: 2);
        chart.RaiseEvent(new PointerReleasedEventArgs(chart, secondPress, chart, price + new Vector(0, 160), 0,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        var manual = chart.ManualPriceRange;
        Assert.Equal(new ChartPriceRange(fit.Low, fit.High), manual);
        host.Window.MouseMove(time);
        Assert.Equal(StandardCursorType.SizeWestEast.ToString(), chart.Cursor!.ToString());
        Drag(host.Window, time, new(-160, 0));
        var previous = chart.Viewport!;
        Assert.Equal((fit.EndTicks - fit.StartTicks) / 2, previous.EndTicks - previous.StartTicks);
        Drag(host.Window, time, new(160, 0));
        Assert.Equal((fit.StartTicks, fit.EndTicks), (chart.Viewport!.StartTicks, chart.Viewport.EndTicks));
        Assert.Equal(manual, chart.ManualPriceRange);
        Drag(host.Window, time, new(-160, 0));
        var pointed = plot.TopLeft + new Vector(plot.Width * 0.25, plot.Height / 2);
        host.Window.MouseWheel(pointed, new(0, 1), RawInputModifiers.Control);
        var zoomed = chart.Viewport!;
        Assert.InRange(Math.Abs((zoomed.StartTicks - previous.StartTicks) + 0.25m *
            ((zoomed.EndTicks - zoomed.StartTicks) - (previous.EndTicks - previous.StartTicks))), 0, 1);
        Assert.Equal(manual, chart.ManualPriceRange);
        var range = chart.VisibleTimeRange;
        DoubleClick(chart, price);
        Assert.Null(chart.ManualPriceRange);
        Assert.Equal(range, chart.VisibleTimeRange);
        chart.FitToData();
        Assert.Same(fit, chart.Viewport);
    }

    [AvaloniaFact]
    public async Task PlotDragMovesWickWithPointerAndOnlyACompletedClickSelectsAStudyOrBar()
    {
        var data = ChartFixtures.Cases();
        var chart = new BarChart();
        chart.SetDataset(data);
        using var host = new Host(chart);
        host.Window.MouseWheel(chart.PreparedLayout!.Plot.Center, new(0, 3), RawInputModifiers.Control);
        var study = new ClickStudy();
        chart.SetStudies([new(Guid.NewGuid(), data, study)]);
        var layout = chart.PreparedLayout!;
        var bar = data.Bars[1];
        var wick = new Point(layout.Coordinates.CenterX(bar), layout.Coordinates.Y(bar.High));
        var delta = new Vector(45, 25);
        var selected = new List<Bar>();
        chart.BarClicked += selected.Add;
        Drag(host.Window, wick, delta);
        Assert.Equal(0, study.Clicks);
        Assert.Empty(selected);
        var moved = chart.PreparedLayout!;
        Assert.Equal(wick.X + delta.X, moved.Coordinates.CenterX(bar), 5);
        Assert.Equal(wick.Y + delta.Y, moved.Coordinates.Y(bar.High), 6);
        Assert.Equal(wick + delta, chart.InspectionPosition);
        Assert.Same(bar, chart.InspectedBar);
        using var bitmap = new RenderTargetBitmap(new(900, 500), new(96, 96));
        bitmap.Render(chart);
        Assert.Equal(moved.Coordinates.Y(bar.High), study.Context!.PriceY(bar.High));
        host.Window.MouseDown(wick + delta, MouseButton.Left);
        host.Window.MouseUp(wick + delta, MouseButton.Left);
        Assert.Equal(0, study.Clicks);
        await ObserveClickWindow(host.Window);
        Assert.Equal(1, study.Clicks);
        Assert.Empty(selected);
        chart.PickingBars = true;
        host.Window.MouseDown(wick + delta, MouseButton.Left);
        host.Window.MouseUp(wick + delta, MouseButton.Left);
        Assert.Same(bar, Assert.Single(selected));
        Assert.Equal(1, study.Clicks);
    }

    [AvaloniaFact]
    public async Task NavigationNextToASingleClickSelectsExactlyOnce()
    {
        using var drag = new ClickTarget();
        using var wheel = new ClickTarget();
        using var fit = new ClickTarget();
        using var resize = new ClickTarget(zoom: false);
        using var scale = new ClickTarget(zoom: false);
        using var delayed = new ClickTarget();

        // Start each observation after its gesture, as the deadlines differ.
        // The windows share a dispatcher, so all six intervals can overlap.
        drag.Click();
        Drag(drag.Window, drag.Point, new(0, 15));
        var afterDrag = drag.ObserveSelections();
        wheel.Click();
        wheel.Window.MouseWheel(wheel.Point, new(0, 1));
        var afterWheel = wheel.ObserveSelections();
        fit.Click();
        fit.Chart.FitToData();
        var afterFit = fit.ObserveSelections();
        resize.Click();
        resize.Window.Width = 110;
        resize.Refresh();
        Assert.Null(resize.Chart.PreparedLayout);
        var afterResize = resize.ObserveSelections();
        scale.Click();
        scale.Window.SetRenderScaling(2);
        scale.Refresh();
        var afterScale = scale.ObserveSelections();
        Drag(delayed.Window, delayed.Point, new(0, 15));
        delayed.Click();
        var afterClick = delayed.ObserveSelections();

        Assert.Same(drag.Original, Assert.Single(await afterDrag));
        Assert.NotNull(drag.Chart.ManualPriceRange);
        Assert.NotEqual(drag.Fitted, drag.Chart.VisibleTimeRange);
        Assert.Same(wheel.Original, Assert.Single(await afterWheel));
        Assert.NotEqual(wheel.Fitted, wheel.Chart.VisibleTimeRange);
        Assert.Same(fit.Original, Assert.Single(await afterFit));
        Assert.Equal(fit.Fitted, fit.Chart.VisibleTimeRange);
        Assert.Same(resize.Original, Assert.Single(await afterResize));
        Assert.Same(scale.Original, Assert.Single(await afterScale));
        Assert.Same(delayed.Original, Assert.Single(await afterClick));
        Assert.NotNull(delayed.Chart.ManualPriceRange);
        Assert.NotEqual(delayed.Fitted, delayed.Chart.VisibleTimeRange);
    }

    // The full interval catches a missing or late selection and a second dispatch.
    private static Task ObserveClickWindow(Window window) =>
        Task.Delay(window.GetPlatformSettings()!.GetDoubleTapTime(PointerType.Mouse) + TimeSpan.FromMilliseconds(100),
            TestContext.Current.CancellationToken);

    private sealed class ClickTarget : IDisposable
    {
        private readonly Host host;
        private readonly List<Bar> selected = [];
        public Bar Original { get; }
        public BarChart Chart { get; } = new();
        public Window Window => host.Window;
        public Point Point { get; }
        public ChartTimeRange Fitted { get; }

        public ClickTarget(bool zoom = true)
        {
            var data = ChartFixtures.Cases();
            Chart.SetDataset(data);
            host = new Host(Chart);
            Fitted = Chart.VisibleTimeRange!;
            if (zoom) Window.MouseWheel(Chart.PreparedLayout!.Plot.Center, new(0, 2));
            var layout = Chart.PreparedLayout!;
            Original = data.Bars[1];
            Point = new(layout.Coordinates.CenterX(Original), layout.Plot.Center.Y);
            Chart.BarClicked += selected.Add;
        }

        public void Click()
        {
            Window.MouseDown(Point, MouseButton.Left);
            Window.MouseUp(Point, MouseButton.Left);
            Assert.Empty(selected);
        }

        public async Task<Bar[]> ObserveSelections()
        {
            await ObserveClickWindow(Window);
            return [.. selected];
        }

        public void Refresh() => host.Refresh();
        public void Dispose() => host.Dispose();
    }

    [AvaloniaFact]
    public void DragStartedOnUnpricedFrameKeepsPanningTimeWhenFirstPricesArrive()
    {
        var chart = new BarChart();
        var data = ChartFixtures.Cases();
        var range = new ChartTimeRange(data.Coverage.StartUtc.Ticks, data.Coverage.EndUtc.Ticks);
        chart.SetEmptyTimeRange(range, data.Interval);
        using var host = new Host(chart);
        var center = chart.PreparedLayout!.Plot.Center;
        host.Window.MouseWheel(center, new(0, 2));
        host.Window.MouseDown(center, MouseButton.Left);
        host.Window.MouseMove(center + new Vector(20, 1), RawInputModifiers.LeftMouseButton);
        var beforeFrame = chart.VisibleTimeRange!;

        chart.SetDataset(data, range, preserveNavigation: true);
        var end = center + new Vector(24, 1);
        host.Window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        host.Window.MouseUp(end, MouseButton.Left);
        Assert.False(chart.IsDragging);
        Assert.True(chart.VisibleTimeRange!.StartUtcTicks < beforeFrame.StartUtcTicks);
        Assert.Null(chart.ManualPriceRange);
        var layout = chart.PreparedLayout!;
        Assert.NotEmpty(layout.Candles);
        Assert.All(layout.Candles, candle =>
        {
            Assert.InRange(candle.HighY, layout.Plot.Top, layout.Plot.Bottom);
            Assert.InRange(candle.LowY, layout.Plot.Top, layout.Plot.Bottom);
        });

        Drag(host.Window, center, new(0, 30));
        Assert.NotNull(chart.ManualPriceRange);
    }

    [AvaloniaFact]
    public void DepthOnlyPriceAxisScalesAndResetsWithoutLosingTimeZoom()
    {
        var chart = new BarChart();
        var start = DateTimeOffset.UnixEpoch;
        var end = start.AddSeconds(45);
        var range = new ChartTimeRange(start.Ticks, end.Ticks);
        chart.SetEmptyTimeRange(range, TimeSpan.FromSeconds(15));
        using var host = new Host(chart);
        var book = new DepthSample(DepthStatus.Available, [new(99_000_000_000, 12)], []);
        chart.SetLiquidity([new(start, end, book, false, book)]);
        var plot = chart.PreparedLayout!.Plot;
        var axis = new Point(plot.Right + 10, plot.Center.Y);
        host.Window.MouseWheel(plot.Center, new(0, 3), RawInputModifiers.Control);
        var zoom = chart.VisibleTimeRange;
        Assert.NotEqual(range, zoom);
        Assert.Null(chart.Dataset);
        Assert.Single(chart.PreparedLayout!.Prices);
        Drag(host.Window, axis, new(0, 160));
        Assert.Equal(new ChartPriceRange(98, 100), chart.ManualPriceRange);
        Assert.Equal(zoom, chart.VisibleTimeRange);
        Drag(host.Window, plot.Center, new(0, 40));
        Assert.True(chart.ManualPriceRange!.Value.Low > 98);
        DoubleClick(chart, axis);
        Assert.Null(chart.ManualPriceRange);
        Assert.Equal(zoom, chart.VisibleTimeRange);
        Assert.Equal(99m, chart.Viewport!.Low);
        Assert.Equal(99m, chart.Viewport.High);
        chart.SetLiquidity([]);
        Drag(host.Window, axis, new(0, 80));
        Assert.Null(chart.ManualPriceRange);
    }

    [AvaloniaFact]
    public void ReplayFramesRetainManualPricesThroughUnpricedAndFlatSnapshots()
    {
        var chart = new BarChart();
        var data = ChartFixtures.Cases();
        var flat = ChartFixtures.Dataset(data.Bars[^1]);
        var range = new ChartTimeRange(data.Coverage.StartUtc.Ticks, data.Coverage.EndUtc.Ticks);
        chart.SetDataset(flat, range);
        using var host = new Host(chart);
        var plot = chart.PreparedLayout!.Plot;
        Assert.Single(chart.PreparedLayout.Prices);
        Drag(host.Window, plot.Center, new(0, 36));
        Assert.True(chart.PreparedLayout.Coordinates.Y(flat.Bars[0].Close) > plot.Center.Y);
        var manual = chart.ManualPriceRange;
        Assert.NotNull(manual);
        chart.SetEmptyTimeRange(range, data.Interval, preserveNavigation: true);
        Assert.Empty(chart.PreparedLayout!.Prices);
        var price = new Point(plot.Right + 15, plot.Center.Y);
        host.Window.MouseDown(price, MouseButton.Left);
        Assert.False(chart.IsDragging);
        host.Window.MouseUp(price, MouseButton.Left);
        chart.SetDataset(data, range, preserveNavigation: true);
        Assert.Equal(manual, chart.ManualPriceRange);
        DoubleClick(chart, price);
        Assert.Equal(ChartViewport.Fit(data), chart.Viewport);
        chart.SetDataset(flat, range, preserveNavigation: true);
        Assert.Equal(flat.Bars[0].Close, chart.Viewport!.Low);
        Assert.Equal(chart.Viewport.Low, chart.Viewport.High);
    }

    private static void Drag(Window window, Point origin, Vector delta)
    {
        window.MouseDown(origin, MouseButton.Left);
        window.MouseMove(origin + delta, RawInputModifiers.LeftMouseButton);
        window.MouseUp(origin + delta, MouseButton.Left);
    }

    private sealed class ClickStudy : IStudyRenderer
    {
        public double ReservedHeight { get; init; }
        public StudyDrawingContext? Context { get; private set; }
        public int Clicks { get; private set; }
        public void Draw(DrawingContext drawing, StudyDrawingContext context) => Context = context;
        public bool PointerPressed(Point point, StudyDrawingContext context) { Clicks++; return true; }
        public void Dispose() { }
    }

    private static void DoubleClick(BarChart chart, Point point)
    {
        for (var count = 1; count <= 2; count++)
        {
            var pointer = Press(chart, point, count);
            chart.RaiseEvent(new PointerReleasedEventArgs(chart, pointer, chart, point, 0,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        }
    }

    private static Pointer Press(BarChart chart, Point point, int clickCount = 1)
    {
        var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        chart.RaiseEvent(new PointerPressedEventArgs(chart, pointer, chart, point, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, clickCount));
        return pointer;
    }

    private sealed class Host : IDisposable
    {
        public Window Window { get; }
        public Host(BarChart chart, double width = 900, double height = 500)
        {
            Window = new Window { Width = width, Height = height, Content = chart };
            Window.Show();
            Refresh();
        }
        public void Refresh()
        {
            Dispatcher.UIThread.RunJobs();
            Window.UpdateLayout();
            using var frame = Window.CaptureRenderedFrame();
        }
        public void Dispose() => Window.Close();
    }
}
