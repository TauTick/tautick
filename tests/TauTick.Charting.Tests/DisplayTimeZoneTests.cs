using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using TauTick.MarketData;
using TauTick.SyntheticData;

namespace TauTick.Charting.Tests;

public sealed class DisplayTimeZoneTests
{
    [AvaloniaTheory]
    [InlineData(3, 12, 6, "01:00 EST", "03:00 EDT")]
    [InlineData(11, 5, 5, "01:00 EDT", "01:00 EST")]
    public void NewYorkLabelsFollowEachInstantAcrossTheTransition(int month, int day, int hour,
        string before, string after)
    {
        var zone = Assert.IsType<DisplayTimeZone>(DisplayTimeZone.NewYork);
        var start = new DateTimeOffset(2023, month, day, hour, 0, 0, TimeSpan.Zero);
        var view = new ChartViewport(start.Ticks, start.AddHours(4).Ticks, 99, 101);
        var utc = ChartLayout.Create(null, view, new(900, 500), 1)!;
        var local = ChartLayout.Create(null, view, new(900, 500), 1, displayZone: zone)!;
        Assert.Equal(utc.Times.Select(t => t.Coordinate), local.Times.Select(t => t.Coordinate));
        Assert.EndsWith(before, local.Times[0].Value);
        Assert.EndsWith(after, local.Times[1].Value);
        Assert.Equal(local.Coordinates.X(start.AddHours(1).Ticks), local.Times[1].Coordinate);
        Assert.Equal(before, zone.Format(start, "HH:mm"));
        Assert.Equal(after, zone.Format(start.AddHours(1), "HH:mm"));
    }

    [AvaloniaTheory]
    [InlineData(0, "2023-11-14", "12:00", "UTC")]
    [InlineData(null, "2023-11-14", "07:00", "EST")]
    [InlineData(-210, "2023-11-14", "08:30", "UTC−03:30")]
    [InlineData(345, "2023-11-14", "17:45", "UTC+05:45")]
    [InlineData(840, "2023-11-15", "02:00", "UTC+14:00")]
    public void AxisAndExistingInspectionRelabelWithoutMovingBars(int? minutes, string date, string time, string suffix)
    {
        var zone = minutes is { } offset ? DisplayTimeZone.FixedOffset(offset) : DisplayTimeZone.NewYork!;
        var start = new DateTimeOffset(2023, 11, 14, 12, 0, 0, TimeSpan.Zero);
        var data = ChartFixtures.Dataset(new Bar(start, ChartFixtures.Minute, 100, 101, 99, 100, 7));
        var chart = new BarChart();
        chart.SetDataset(data, new(start.AddMinutes(-3).Ticks, start.AddMinutes(3).Ticks));
        var host = new Window { Width = 900, Height = 500, Content = chart };
        try
        {
            host.Show();
            chart.SetVisibleTimeRange(start, start.AddMinutes(2));
            Assert.True(chart.TryRestorePriceRange(new(96, 105)));
            var layout = chart.PreparedLayout!;
            host.MouseMove(new(layout.Candles[0].X, layout.Plot.Center.Y));
            using var rendered = host.CaptureRenderedFrame();
            Assert.Contains("12:00:00.0000000 UTC", chart.InspectionReadout);
            chart.DisplayZone = zone;
            var relabeled = chart.PreparedLayout!;
            Assert.Same(data, chart.Dataset);
            Assert.Same(data.Bars[0], chart.InspectedBar);
            Assert.Equal(layout.Coordinates, relabeled.Coordinates);
            Assert.Equal(layout.Candles, relabeled.Candles);
            Assert.Equal(layout.Times[0].Coordinate, relabeled.Times[0].Coordinate);
            Assert.StartsWith($"{date}\n{time}", relabeled.Times[0].Value);
            Assert.True(relabeled.Zone.Width <= host.Width - relabeled.Plot.Right - 8);
            Assert.Contains($"{date} {time}:00.0000000 {suffix}", chart.InspectionReadout);
            if (minutes.HasValue)
                Assert.Equal($"{time} {suffix}", zone.Format(start.AddMonths(-4), "HH:mm"));
        }
        finally { host.Close(); }
    }

    [AvaloniaFact]
    public void RelabelingKeepsTheSameFootprintRowAndPriceMarkerUnderThePointer()
    {
        var start = SyntheticFootprint.StartUtc;
        var stop = TestContext.Current.CancellationToken;
        var day = RecordedDay.Import(SyntheticFootprint.CreateSource(), new DateTimeOffset(start.UtcDateTime.Date), "fixture", stop);
        var intervals = ChartTimeframe.M1.Project(day);
        var bars = ChartFixtures.Dataset(intervals.Select(i => i.Values).OfType<Bar>().ToArray());
        var chart = new BarChart();
        chart.SetDataset(bars, new(start.Ticks, start.AddMinutes(2).Ticks));
        chart.SetIntervals(intervals);
        chart.SetFootprints(true, day.PrepareFootprints(SyntheticFootprint.CreateSource(), day.Revision, stop));
        chart.SetPriceMarker((start.AddSeconds(30), 100));
        var host = new Window { Width = 900, Height = 500, Content = chart };
        try
        {
            host.Show();
            var before = chart.PreparedLayout!;
            var point = chart.MarkerPoint(before)!.Value;
            host.MouseMove(point);
            Assert.True(chart.ShowingFootprints);
            Assert.Contains("Bid 3 × Ask 2", chart.InspectionReadout);
            chart.DisplayZone = DisplayTimeZone.FixedOffset(345);
            var after = chart.PreparedLayout!;
            Assert.Equal(point, chart.MarkerPoint(after));
            Assert.Equal(before.Candles, after.Candles);
            Assert.True(chart.ShowingFootprints);
            Assert.Contains("17:45:00.0000000 UTC+05:45", chart.InspectionReadout);
            Assert.Contains("Bid 3 × Ask 2", chart.InspectionReadout);
        }
        finally { host.Close(); }
    }

    [AvaloniaFact]
    public void UnpricedIntervalAndUnalignedTicksKeepTheirPrecisionInTheSelectedZone()
    {
        var chart = new BarChart { DisplayZone = DisplayTimeZone.FixedOffset(345) };
        var start = ChartFixtures.Start.AddTicks(1);
        var width = TimeSpan.FromSeconds(61);
        chart.SetEmptyTimeRange(new(start.Ticks, (start + width).Ticks), width);
        chart.SetIntervals([new(start, width, null, TradeCoverageStatus.Complete, true, null)]);
        var host = new Window { Width = 240, Height = 300, Content = chart };
        try
        {
            host.Show();
            var layout = chart.PreparedLayout!;
            Assert.Equal("2025-09-22\n15:15:00.0000001", Assert.Single(layout.Times).Value);
            host.MouseMove(layout.Plot.Center);
            Assert.Contains("15:15:00.0000001 UTC+05:45\nV 0", chart.InspectionReadout);
            chart.DisplayZone = DisplayTimeZone.NewYork!;
            Assert.Contains("05:30:00.0000001 EDT\nV 0", chart.InspectionReadout);
        }
        finally { host.Close(); }
    }
}
