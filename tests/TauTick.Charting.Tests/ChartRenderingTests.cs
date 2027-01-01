using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using SkiaSharp;
using TauTick.Charting.Studies;
using TauTick.MarketData;
using TauTick.Studies;
using TauTick.SyntheticData;

namespace TauTick.Charting.Tests;

public sealed class ChartRenderingTests
{
    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public void DenseColumnsKeepIntrabarExtremesAndZoomRestoresIndividualCandles(double scale)
    {
        var start = ChartFixtures.Start;
        var data = ChartFixtures.Dataset(Enumerable.Range(0, 10000).Select(i =>
            new Bar(start.AddMinutes(i), TimeSpan.FromMinutes(1), 100, i == 2 ? 300 : 101,
                i == 3 ? 5 : 99, 100, 1)).ToArray());
        var fit = ChartViewport.Fit(data);
        var layout = ChartLayout.Create(data, fit, new(400, 300), scale)!;
        Assert.InRange(layout.Candles.Length, 1, (int)Math.Ceiling(layout.Plot.Width * scale) + 1);
        Assert.Equal(layout.Coordinates.Y(300), layout.Candles[0].HighY);
        Assert.Equal(layout.Coordinates.Y(5), layout.Candles[0].LowY);
        var zoom = new ChartViewport(start.Ticks, start.AddMinutes(6).Ticks, fit.Low, fit.High);
        var detail = ChartLayout.Create(data, zoom, new(400, 300), scale)!;
        Assert.Equal(6, detail.Candles.Length);
        Assert.Equal(detail.Coordinates.Y(300), detail.Candles[2].HighY);
        Assert.Equal(detail.Coordinates.Y(5), detail.Candles[3].LowY);
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public void FootprintLayoutUsesHysteresisAndShapesOnlyVisibleExactPrices(double scale)
    {
        var start = SyntheticFootprint.StartUtc;
        var stop = TestContext.Current.CancellationToken;
        var day = RecordedDay.Import(SyntheticFootprint.CreateSource(), new DateTimeOffset(start.UtcDateTime.Date), "fixture", stop);
        var minutes = day.PrepareFootprints(SyntheticFootprint.CreateSource(), day.Revision, stop);
        var intervals = ChartTimeframe.M1.Project(day);
        var identity = ChartFixtures.Cases();
        var data = new BarDataset(identity.Instrument, identity.Source, intervals.Select(b => b.Values).OfType<Bar>());
        var viewport = new ChartViewport(start.Ticks, start.AddMinutes(2).Ticks, 100, 101);
        FootprintLayout Layout(double slot, ChartViewport view, FootprintLayout previous)
        {
            var layout = ChartLayout.Create(data, view, new(94 + slot * 2, 500), scale)!;
            return FootprintLayout.Create(layout, data, data.Interval, minutes, intervals, previous.CloseZoom, previous.Showing);
        }

        var compact = Layout(93, viewport, FootprintLayout.Compact);
        Assert.False(compact.CloseZoom);
        var wide = Layout(100, viewport, compact);
        Assert.True(wide.Showing);
        var rows = wide.Rows;
        Assert.Equal(2, rows.Count);
        Assert.Equal((3L, 2L), (rows[0].Level.SellVolume, rows[0].Level.BuyVolume));
        Assert.True(rows[0].BidCell.Right < rows[0].AskCell.Left);
        Assert.Equal(1, wide.Hit(start, rows[1].Y)!.Level.UnknownVolume);
        Assert.Null(wide.Hit(start, (rows[1].Y + rows[0].Y) / 2));
        Assert.True(Layout(93, viewport, wide).Showing);
        Assert.False(Layout(75, viewport, wide).Showing);
        Assert.True(Layout(100, viewport.WithPrices(new(95, 105), viewport), wide).Crowded);
        var clipped = Layout(100, viewport.WithPrices(new(99.9m, 100.1m), viewport), wide);
        Assert.Equal(100_000_000_000, Assert.Single(clipped.Rows).Level.PriceNanos);
    }

    [AvaloniaTheory]
    [InlineData(610000000L, 150000000L, "09:30:15")]
    [InlineData(11000000L, 1000000L, "09:30:00.1000000")]
    [InlineData(610000000L, 150000001L, "09:30:15.0000001")]
    public void UnalignedFallbackTimeLabelsPreserveTheActualTick(long intervalTicks, long startOffsetTicks, string expectedTime)
    {
        var start = ChartFixtures.Start.AddTicks(startOffsetTicks);
        var data = ChartFixtures.Dataset(new TauTick.MarketData.Bar(start, TimeSpan.FromTicks(intervalTicks), 100, 101, 99, 100, 0));
        var layout = Assert.IsType<ChartLayout>(ChartLayout.Create(data, ChartViewport.Fit(data), new(240, 300), 1));
        var label = Assert.Single(layout.Times);
        Assert.Equal(layout.Coordinates.X(start.Ticks), label.Coordinate);
        Assert.Equal($"2025-09-22\n{expectedTime}", label.Value);
        Assert.True(label.Origin.X + label.Text.Width <= layout.Plot.Right);
    }

    [AvaloniaTheory]
    [InlineData(164, 1)]
    [InlineData(184, 2)]
    [InlineData(200, 1.25)]
    public void NarrowRulerKeepsTheUnalignedInstantAndItsDisplayZone(double width, double scale)
    {
        var data = ChartFixtures.Unaligned();
        var start = data.Coverage.StartUtc;
        foreach (var zone in new[] { DisplayTimeZone.Utc, DisplayTimeZone.FixedOffset(345), DisplayTimeZone.NewYork! })
        {
            var layout = Assert.IsType<ChartLayout>(ChartLayout.Create(data, ChartViewport.Fit(data),
                new(width, 300), scale, displayZone: zone));
            var label = Assert.Single(layout.Times);
            Assert.Equal(layout.Coordinates.X(start.Ticks), label.Coordinate);
            Assert.Equal(zone.Time(start, "yyyy-MM-dd\nHH:mm:ss.fffffff"), label.Value.Replace("\n.", "."));
            Assert.Equal(ChartPalette.Text(zone.LabelAt(start)).Width, layout.Zone.Width);
            Assert.InRange(label.Origin.X, layout.Plot.Left, layout.Plot.Right - label.Text.Width);
            Assert.InRange(label.Origin.Y, layout.Plot.Bottom, 300 - label.Text.Height);
        }
    }

    [AvaloniaTheory]
    [InlineData(null, "7300.10", "7304.20")]
    [InlineData("0.01", "7300.10", "7304.20")]
    [InlineData("0.25", "7300.02", "7301.10")]
    public void CompactHeightRetainsAnAlignedPriceLabel(string? increment, string lowText, string highText)
    {
        static decimal Parse(string text) => decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        var low = Parse(lowText);
        var high = Parse(highText);
        decimal? tick = increment is null ? null : Parse(increment);
        var data = new TauTick.MarketData.BarDataset(new("SYN", "Synthetic", TauTick.MarketData.InstrumentKind.GenericSymbol,
            tickSize: tick), ChartFixtures.Cases().Source, [new(ChartFixtures.Start, ChartFixtures.Minute, low, high, low, high, 1)]);
        var layout = ChartLayout.Create(data, ChartViewport.Fit(data), new(800, 145), 1)!;
        Assert.NotEmpty(layout.Prices);
        Assert.All(layout.Prices, label =>
        {
            var price = Parse(label.Value);
            Assert.InRange(price, low, high);
            if (tick.HasValue) Assert.Equal(0m, price % tick.Value);
            Assert.Equal(layout.Coordinates.Y(price), label.Coordinate);
            Assert.InRange(label.Origin.Y, layout.Plot.Top, layout.Plot.Bottom - label.Text.Height);
            Assert.InRange(label.Origin.X, layout.Plot.Right, 800 - label.Text.Width);
        });
        Assert.All(layout.Prices.Zip(layout.Prices.Skip(1)), pair =>
            Assert.True(pair.Second.Origin.Y + pair.Second.Text.Height < pair.First.Origin.Y));
    }

    [AvaloniaFact]
    public void DisplayScaleNotificationsRebuildDevicePixelGeometryWithoutChangingIntervals()
    {
        var chart = new BarChart();
        var data = ChartFixtures.Cases();
        chart.SetDataset(data);
        var window = new Window { Width = 900, Height = 500, Content = chart };
        try
        {
            window.Show();
            var original = Assert.IsType<ChartLayout>(chart.PreparedLayout);
            foreach (var scale in new[] { 2.0, 1.25, 1.0 })
            {
                window.SetRenderScaling(scale);
                var scaled = Assert.IsType<ChartLayout>(chart.PreparedLayout);
                Assert.NotSame(original, scaled);
                Assert.Equal(1 / scale, scaled.Pixel);
                Assert.Equal(1 / scale, scaled.Candles[2].Body.Height, 10);
                Assert.Same(data, chart.Dataset);
                Assert.Equal(original.Coordinates.Viewport.StartTicks, chart.Viewport!.StartTicks);
                Assert.Equal(original.Coordinates.Viewport.EndTicks, chart.Viewport.EndTicks);
                Assert.All(scaled.Times, label => Assert.InRange(label.Origin.X, scaled.Plot.Left, scaled.Plot.Right));
                original = scaled;
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void LayoutHasExactBodiesWicksAxesAndScaleAwareDoji()
    {
        var data = ChartFixtures.Cases();
        var viewport = ChartViewport.Fit(data);
        var layout = Assert.IsType<ChartLayout>(ChartLayout.Create(data, viewport, new(900, 500), 2));
        Assert.Equal(new[] { 1, -1, 0, 0 }, layout.Candles.Select(c => c.Direction));
        for (var i = 0; i < data.Bars.Count; i++)
        {
            var candle = layout.Candles[i];
            var bar = data.Bars[i];
            Assert.Equal(layout.Coordinates.Y(bar.High), candle.HighY);
            Assert.Equal(layout.Coordinates.Y(bar.Low), candle.LowY);
            if (bar.Open != bar.Close)
            {
                Assert.Equal(layout.Coordinates.Y(Math.Max(bar.Open, bar.Close)), candle.Body.Top, 10);
                Assert.Equal(layout.Coordinates.Y(Math.Min(bar.Open, bar.Close)), candle.Body.Bottom, 10);
            }
            else Assert.Equal(0.5, candle.Body.Height);
        }
        Assert.NotEmpty(layout.Times);
        Assert.All(layout.Prices, tick => Assert.Matches(@"^-?\d+\.\d{2}$", tick.Value));
        Assert.All(layout.Times, tick => Assert.Contains("2025-09-22", tick.Value));
        Assert.All(layout.Prices, tick => Assert.InRange(tick.Coordinate, layout.Plot.Top, layout.Plot.Bottom));
        var single = ChartFixtures.Dataset(data.Bars[3]);
        var flat = Assert.IsType<ChartLayout>(ChartLayout.Create(single, ChartViewport.Fit(single), new(900, 500), 1));
        Assert.Single(flat.Prices);
        Assert.Equal("100", flat.Prices[0].Value);
        Assert.InRange(Math.Abs(flat.Plot.Center.Y - flat.Candles[0].Body.Center.Y), 0, 1);
    }

    [AvaloniaTheory]
    [InlineData(40, 1)]
    [InlineData(100, 2)]
    public void QuarterTickLabelsAndBodyWidthsFollowIndependentAxes(int intervalWidth, double scale)
    {
        var data = ChartFixtures.Cases();
        var fit = ChartViewport.Fit(data);
        var view = new ChartViewport(fit.StartTicks, fit.EndTicks, 7350, 7351, true);
        var size = new Size(94 + 5 * intervalWidth, 450);
        var layout = ChartLayout.Create(data, view, size, scale, fit)!;
        Assert.Equal(["7350.00", "7350.25", "7350.50", "7350.75", "7351.00"], layout.Prices.Select(p => p.Value));
        Assert.All(layout.Candles, c => Assert.Equal(0.7 * intervalWidth, c.Body.Width, 8));
        Assert.All(layout.Candles.Zip(layout.Candles.Skip(1)), pair => Assert.True(pair.First.Body.Right < pair.Second.Body.Left));
        var coarse = ChartLayout.Create(data, new(fit.StartTicks, fit.EndTicks, 7300, 7400), size, scale, fit)!;
        Assert.Equal(layout.Candles.Select(c => (c.X, c.Body.Width)), coarse.Candles.Select(c => (c.X, c.Body.Width)));
        Assert.All(coarse.Prices.Zip(coarse.Prices.Skip(1)), pair =>
            Assert.True(pair.Second.Origin.Y + pair.Second.Text.Height < pair.First.Origin.Y));
    }

    [AvaloniaFact]
    public void ReplacementClearingResizeAndBoundedViewportInvalidatePreparedContent()
    {
        var chart = new BarChart();
        Arrange(chart, 900, 500);
        Assert.Null(chart.PreparedLayout);
        var first = ChartFixtures.Cases();
        chart.SetDataset(first);
        var initial = Assert.IsType<ChartLayout>(chart.PreparedLayout);
        Assert.Same(initial, chart.PreparedLayout);
        chart.SetVisibleTimeRange(ChartFixtures.Start.AddMinutes(1), ChartFixtures.Start.AddMinutes(3));
        var bounded = Assert.IsType<ChartLayout>(chart.PreparedLayout);
        Assert.Equal(2, bounded.Candles.Length);
        Arrange(chart, 600, 320);
        var resized = Assert.IsType<ChartLayout>(chart.PreparedLayout);
        Assert.True(resized.Plot.Width < bounded.Plot.Width);
        Assert.True(resized.Plot.Height < bounded.Plot.Height);
        chart.SetDataset(ChartFixtures.Dataset(first.Bars[3]));
        Assert.Single(Assert.IsType<ChartLayout>(chart.PreparedLayout).Candles);
        Assert.Equal(first.Bars[3].StartUtc.Ticks, chart.Viewport!.StartTicks);
        chart.ClearDataset();
        Assert.Null(chart.PreparedLayout);
        Assert.Null(chart.Viewport);
        chart.SetDataset(first);
        Arrange(chart, 20, 20);
        Assert.Null(chart.PreparedLayout);
        Arrange(chart, 900, 500);
        Assert.Equal(4, Assert.IsType<ChartLayout>(chart.PreparedLayout).Candles.Length);
    }

    [AvaloniaTheory]
    [InlineData(142, 0, 5)]
    [InlineData(129, 0, 5)]
    [InlineData(125, 3, 7)]
    public void OffscreenCandlesAtTheDecimalLimitLeaveThePriceGridVisible(int height, int low, int high)
    {
        var chart = new BarChart();
        chart.SetDataset(ChartFixtures.Cases());
        var window = new Window { Width = 480, Height = height, Content = chart };
        try
        {
            window.Show();
            Assert.True(chart.TryRestorePriceRange(new(decimal.MinValue + low, decimal.MinValue + high)));
            var price = AssertCompactPriceGrid(window, chart.PreparedLayout!, 20);
            Assert.Equal(0, price % 0.25m);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void CompactOneTickChartKeepsBothGridLinesOnFitAndRestore()
    {
        var fixture = ChartFixtures.Cases();
        var chart = new BarChart();
        chart.SetDataset(new BarDataset(fixture.Instrument, fixture.Source,
            [new(ChartFixtures.Start, ChartFixtures.Minute, 100m, 100.25m, 100m, 100.25m, 10)]));
        var window = new Window { Width = 480, Height = 160, Content = chart };
        try
        {
            window.Show();
            AssertBothLevels();
            Assert.True(chart.TryRestorePriceRange(new(100.05m, 100.20m)));
            Assert.Empty(chart.PreparedLayout!.Prices);
            Assert.True(chart.TryRestorePriceRange(new(100m, 100.25m)));
            AssertBothLevels();
        }
        finally { window.Close(); }

        void AssertBothLevels()
        {
            var layout = chart.PreparedLayout!;
            Assert.Equal(["100.00", "100.25"], layout.Prices.Select(label => label.Value));
            using var pixels = Capture(window);
            var background = SKColor.Parse("101820");
            Assert.Equal(background, pixels.GetPixel(20, 50));
            foreach (var label in layout.Prices)
            {
                var price = decimal.Parse(label.Value, System.Globalization.CultureInfo.InvariantCulture);
                Assert.Equal(layout.Coordinates.Y(price), label.Coordinate);
                Assert.InRange(label.Origin.Y, layout.Plot.Top, layout.Plot.Bottom - label.Text.Height);
                Assert.NotEqual(background, pixels.GetPixel(20, (int)label.Coordinate));
            }
        }
    }

    [AvaloniaFact]
    public void CompactPlotKeepsAWrappedPriceAndItsGridLineDuringDeepZoom()
    {
        var chart = new BarChart();
        chart.SetDataset(ChartFixtures.Dataset(ChartFixtures.Cases().Bars.ToArray()));
        var window = new Window { Width = 480, Height = 112, Content = chart };
        try
        {
            window.Show();
            for (int step = 0; step < 230; step++) window.MouseWheel(new(130, 34), new(0, 1));
            window.MouseMove(new(2, 2));
            // Sample to the right of the candle body.
            AssertCompactPriceGrid(window, chart.PreparedLayout!, 380);
        }
        finally { window.Close(); }
    }

    private static decimal AssertCompactPriceGrid(Window window, ChartLayout layout, int x)
    {
        var label = Assert.Single(layout.Prices);
        var price = decimal.Parse(label.Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(layout.Coordinates.Y(price), label.Coordinate);
        Assert.InRange(label.Origin.Y, layout.Plot.Top, layout.Plot.Bottom - label.Text.Height);
        Assert.InRange(label.Origin.X, layout.Plot.Right, window.Width - label.Text.Width);
        using var pixels = Capture(window);
        var background = SKColor.Parse("101820");
        Assert.Equal(background, pixels.GetPixel(x, 20));
        Assert.NotEqual(background, pixels.GetPixel(x, (int)label.Coordinate));
        return price;
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ComposedChartSurvivesDeepZoomReversalResetAndRestoreWithOrWithoutVwap(bool study)
    {
        var interval = TimeSpan.FromMinutes(5);
        var data = ChartFixtures.Dataset(
            new(ChartFixtures.Start, interval, 100, 105, 97, 99, 579),
            new(ChartFixtures.Start.AddMinutes(10), interval, 100, 102, 98, 100, 0));
        var chart = new BarChart();
        chart.SetDataset(data);
        using var vwap = new VwapRenderer(data, VwapDefinition.Calculate(data, new()), "#F4CF78", 2);
        if (study) chart.SetStudies([new(Guid.NewGuid(), data, vwap)]);
        var window = new Window { Width = 740, Height = 142, Content = chart };
        try
        {
            window.Show();
            var fit = chart.Viewport;
            var pointer = new Point(130, 85);
            for (int step = 0; step < 240; step++) window.MouseWheel(pointer, new(0, 1));
            AssertGrid();
            var zoomed = chart.Viewport!;
            window.MouseWheel(pointer, new(0, -1));
            Assert.True(chart.Viewport!.PriceSpan > zoomed.PriceSpan);
            AssertGrid();
            for (int i = 0; i < 2; i++)
            {
                window.MouseDown(pointer, MouseButton.Left);
                window.MouseUp(pointer, MouseButton.Left);
            }
            Assert.Equal(fit, chart.Viewport);
            AssertGrid();
            Assert.True(chart.TryRestorePriceRange(new(decimal.MinValue, decimal.MinValue + 5)));
            AssertGrid();
        }
        finally { window.Close(); }

        void AssertGrid()
        {
            window.MouseMove(new(2, 2));
            using var pixels = Capture(window);
            var background = SKColor.Parse("101820");
            Assert.Equal(background, pixels.GetPixel(2, 2));
            var label = Assert.Single(chart.PreparedLayout!.Prices);
            Assert.NotEqual(background, pixels.GetPixel(20, (int)label.Coordinate));
        }
    }

    [AvaloniaFact]
    public void VwapCrossesAtItsProjectedTimeAndRestartsWithADotAfterAGap()
    {
        static Bar Flat(int minute, decimal price) =>
            new(ChartFixtures.Start.AddMinutes(minute), ChartFixtures.Minute, price, price, price, price, 1);
        var data = ChartFixtures.Dataset(Flat(0, 110), Flat(1, 80), Flat(3, 110));
        var result = VwapDefinition.Calculate(data, new());
        using var vwap = new VwapRenderer(data, result, "#CC55DD", 4);
        var chart = new BarChart();
        chart.SetDataset(data);
        chart.SetStudies([new(Guid.NewGuid(), data, vwap)]);
        var window = new Window { Width = 480, Height = 300, Content = chart };
        try
        {
            window.Show();
            // The first segment goes from 110 to 95. It reaches 100 two thirds of the way across.
            var color = SKColor.Parse("CC55DD");
            Assert.True(chart.TryRestorePriceRange(new(94, 106)));
            var map = chart.PreparedLayout!.Coordinates;
            var x = map.X(ChartFixtures.Start.AddSeconds(70).Ticks);
            using var normal = Capture(window);
            AssertPixelNear(normal, new(x, map.Y(100)), color);
            AssertPixelNear(normal, new(map.CenterX(data.Bars[2]), map.Y(100)), color);
            var gapX = map.X(ChartFixtures.Start.AddSeconds(150).Ticks);
            Assert.NotEqual(color, normal.GetPixel((int)gapX, (int)map.Y(97.5m)));

            const decimal step = 0.00000000000000000000000001m;
            Assert.True(chart.TryRestorePriceRange(new(100 - step, 100 + step)));
            var plot = chart.PreparedLayout!.Plot;
            using var deep = Capture(window);
            AssertPixelNear(deep, new(x, plot.Top + 4), color);
            AssertPixelNear(deep, new(x, plot.Bottom - 4), color);
            AssertPixelNear(deep, new(map.CenterX(data.Bars[2]), plot.Center.Y), color);
            Assert.Equal(new decimal?[] { 110, 95, 100 }, result.Values);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void DeepZoomKeepsTheVisibleOpenAndCloseEdgesOfACandle()
    {
        var chart = new BarChart();
        chart.SetDataset(ChartFixtures.Dataset(ChartFixtures.Cases().Bars[0]));
        var window = new Window { Width = 480, Height = 300, Content = chart };
        try
        {
            window.Show();
            const decimal step = 0.00000000000000000000000001m;
            foreach (var price in new[] { 100m, 103m })
            {
                Assert.True(chart.TryRestorePriceRange(new(price - step, price + step)));
                var middle = chart.PreparedLayout!.Plot.Center;
                using var frame = Capture(window);
                int x = (int)middle.X - 30;
                Assert.Equal(price == 100, IsCandle(frame.GetPixel(x, (int)middle.Y - 4)));
                Assert.Equal(price == 103, IsCandle(frame.GetPixel(x, (int)middle.Y + 4)));
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void DeepFootprintZoomKeepsTheRowAndTheVisibleEndOfItsWick()
    {
        var stop = TestContext.Current.CancellationToken;
        var start = SyntheticFootprint.StartUtc;
        var day = RecordedDay.Import(SyntheticFootprint.CreateSource(), new DateTimeOffset(start.UtcDateTime.Date), "fixture", stop);
        var intervals = ChartTimeframe.M1.Project(day);
        var identity = ChartFixtures.Cases();
        var chart = new BarChart();
        chart.SetDataset(new(identity.Instrument, identity.Source, intervals.Select(b => b.Values).OfType<Bar>()));
        chart.SetIntervals(intervals);
        chart.SetFootprints(true, day.PrepareFootprints(SyntheticFootprint.CreateSource(), day.Revision, stop));
        var window = new Window { Width = 480, Height = 300, Content = chart };
        try
        {
            window.Show();
            const decimal step = 0.00000000000000000000000001m;
            Assert.True(chart.TryRestorePriceRange(new(100 - step, 100 + step)));
            var layout = chart.PreparedLayout!;
            var candle = Assert.Single(layout.Candles);
            Assert.True(chart.ShowingFootprints);
            using var pixels = Capture(window);
            AssertPixelNear(pixels, new(candle.X, layout.Plot.Top + 4), SKColor.Parse("FF7285"));
            window.MouseMove(layout.Plot.Center);
            Assert.Contains("Bid 3 × Ask 2", chart.InspectionReadout);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void OffscreenTimeSelectionOrLiquidityCannotBlankAOneTickWindow(bool selection)
    {
        var start = ChartFixtures.Start;
        var chart = new BarChart();
        chart.SetEmptyTimeRange(new(start.Ticks, start.Ticks + 1), TimeSpan.FromTicks(1));
        if (selection) chart.HighlightRange(new(0, start.Ticks));
        else
        {
            var sample = new DepthSample(DepthStatus.Available, [new(100_000_000_000, 1)], []);
            chart.SetLiquidity([new(DateTimeOffset.MinValue, start, sample, true, sample)]);
        }
        var window = new Window { Width = 480, Height = 300, Content = chart };
        try
        {
            window.Show();
            using var pixels = Capture(window);
            Assert.Equal(SKColor.Parse("101820"), pixels.GetPixel(20, 20));
        }
        finally { window.Close(); }
    }

    private static SKBitmap Capture(Window window)
    {
        using var frame = window.CaptureRenderedFrame();
        return Decode(frame!);
    }

    [AvaloniaFact]
    public void SoftwareRasterContainsBodiesWicksDojiGapAndNoStaleCandlesAfterClear()
    {
        var chart = new BarChart();
        chart.SetDataset(ChartFixtures.Cases());
        var window = new Window { Width = 900, Height = 500, Content = chart };
        try
        {
            window.Show();
            Arrange(chart, 900, 500);
            var layout = Assert.IsType<ChartLayout>(chart.PreparedLayout);
            using var pixels = Raster(chart);
            Assert.True(layout.Candles[0].Body.Width > 48);
            AssertPixelNear(pixels, layout.Candles[0].Body.Center + new Vector(24, 0), SKColor.Parse("45D6B0"));
            AssertPixelNear(pixels, layout.Candles[0].Body.Center, SKColor.Parse("45D6B0"));
            AssertPixelNear(pixels, layout.Candles[1].Body.Center, SKColor.Parse("FF7285"));
            AssertPixelNear(pixels, layout.Candles[2].Body.Center, SKColor.Parse("F4CF78"));
            var wick = layout.Candles[0];
            AssertPixelNear(pixels, new(wick.X, (wick.HighY + wick.Body.Top) / 2), SKColor.Parse("45D6B0"));
            var gapX = layout.Coordinates.X(ChartFixtures.Start.AddMinutes(3).AddSeconds(30).Ticks);
            for (var y = (int)layout.Plot.Top; y < layout.Plot.Bottom; y++)
                Assert.False(IsCandle(pixels.GetPixel((int)gapX, y)));
            chart.SetVisibleTimeRange(ChartFixtures.Start.AddSeconds(30), ChartFixtures.Start.AddSeconds(90));
            var clipped = chart.PreparedLayout!;
            using var edges = Raster(chart);
            Assert.True(clipped.Candles[0].Body.Left < clipped.Plot.Left);
            Assert.True(clipped.Candles[1].Body.Right > clipped.Plot.Right);
            foreach (var (candle, edge, outside) in new[] {
                (clipped.Candles[0], clipped.Plot.Left + 2, clipped.Plot.Left - 2),
                (clipped.Candles[1], clipped.Plot.Right - 2, clipped.Plot.Right + 2) })
            {
                int y = (int)candle.Body.Center.Y;
                Assert.True(IsCandle(edges.GetPixel((int)edge, y)));
                Assert.False(IsCandle(edges.GetPixel((int)outside, y)));
            }
            chart.ClearDataset();
            using var cleared = Raster(chart);
            Assert.Equal(SKColor.Parse("101820"), cleared.GetPixel((int)wick.Body.Center.X, (int)wick.Body.Center.Y));
            chart.SetDataset(ChartFixtures.Dataset(new TauTick.MarketData.Bar(ChartFixtures.Start.AddDays(1), ChartFixtures.Minute, -10, -10, -10, -10, 0)));
            using var replaced = Raster(chart);
            AssertPixelNear(replaced, Assert.IsType<ChartLayout>(chart.PreparedLayout).Candles[0].Body.Center, SKColor.Parse("F4CF78"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void SingleCandleShadingStaysWithinItsProjectedRangeInANarrowPane()
    {
        var chart = new BarChart();
        var day = ChartFixtures.Start.Date;
        var start = day.AddHours(7).AddMinutes(20);
        var end = start.AddMinutes(5);
        chart.SetEmptyTimeRange(new(day.Ticks, day.AddDays(1).Ticks), TimeSpan.FromMinutes(5));
        var window = new Window { Width = 306, Height = 500, Content = chart };
        try
        {
            window.Show();
            Arrange(chart, 306, 500);
            var layout = Assert.IsType<ChartLayout>(chart.PreparedLayout);
            double left = layout.Coordinates.X(start.Ticks), right = layout.Coordinates.X(end.Ticks);
            Assert.InRange(right - left, 0.5, 1);
            using var before = Raster(chart);
            chart.HighlightRange(new(start.Ticks, end.Ticks));
            using var highlighted = Raster(chart);
            int y = (int)layout.Plot.Top + 5;
            var shaded = Enumerable.Range((int)layout.Plot.Left, (int)layout.Plot.Width)
                .Where(x => highlighted.GetPixel(x, y) != before.GetPixel(x, y)).ToArray();
            Assert.NotEmpty(shaded);
            Assert.All(shaded, x => Assert.True(x < right && x + 1 > left, $"Pixel {x} outside [{left}, {right})."));
        }
        finally { window.Close(); }
    }

    private static bool IsCandle(SKColor color) => color.Green > 100 && color.Red < 100
        || color.Red > 200 && color.Blue < 170;

    private static void AssertPixelNear(SKBitmap bitmap, Point point, SKColor color)
    {
        // A one-device-pixel stroke can straddle pixels; allow the adjacent pixel and antialiasing.
        var found = false;
        for (var x = (int)point.X - 1; x <= (int)point.X + 1; x++)
        for (var y = (int)point.Y - 1; y <= (int)point.Y + 1; y++)
        {
            var actual = bitmap.GetPixel(x, y);
            found |= Math.Abs(actual.Red - color.Red) < 70 && Math.Abs(actual.Green - color.Green) < 70
                && Math.Abs(actual.Blue - color.Blue) < 70;
        }
        Assert.True(found, $"Expected {color} near {point}.");
    }

    private static SKBitmap Raster(BarChart chart)
    {
        using var target = new RenderTargetBitmap(new(900, 500), new(96, 96));
        target.Render(chart);
        return Decode(target);
    }

    private static SKBitmap Decode(Bitmap target)
    {
        using var stream = new MemoryStream();
        target.Save(stream, PngBitmapEncoderOptions.Default);
        stream.Position = 0;
        return SKBitmap.Decode(stream);
    }

    private static void Arrange(BarChart chart, double width, double height)
    {
        chart.Measure(new(width, height));
        chart.Arrange(new(0, 0, width, height));
    }
}
