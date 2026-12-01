using System.Collections;
using TauTick.MarketData;

namespace TauTick.Charting.Tests;

public sealed class ChartCoordinateTests
{
    [Fact]
    public void CoordinatesRespectOhlcAndIntervalCentersIncludingTheGap()
    {
        var data = ChartFixtures.Cases();
        var viewport = ChartViewport.Fit(data);
        var coordinates = new ChartCoordinates(viewport, 10, 20, 500, 200);
        Assert.Equal(97, viewport.Low);
        Assert.Equal(105, viewport.High);
        Assert.Equal(10, coordinates.X(data.Coverage.StartUtc.Ticks));
        Assert.Equal(510, coordinates.X(data.Coverage.EndUtc.Ticks));
        Assert.Equal(new double[] { 60, 160, 260, 460 }, data.Bars.Select(coordinates.CenterX));
        Assert.Equal(36, coordinates.Y(105), 10);
        Assert.Equal(204, coordinates.Y(97), 10);
        Assert.Equal(120, coordinates.Y(101), 10);
        Assert.Equal(101.25m, coordinates.PriceAt(coordinates.Y(101.28m), 0.25m));
        Assert.Equal(100.123456789m, coordinates.PriceAt(coordinates.Y(100.123456789m), null));
        Assert.Equal(96.5m, coordinates.PriceAt(coordinates.Y(96.5m), 0.25m));
    }

    [Theory]
    [InlineData(0, 1, 0, 1)]
    [InlineData(1, 2, 1, 2)]
    [InlineData(3, 4, 3, 3)]
    [InlineData(3, 5, 3, 4)]
    [InlineData(-3, 0, 0, 0)]
    [InlineData(5, 7, 4, 4)]
    public void VisibleRangeUsesHalfOpenIntersection(int start, int end, int first, int last)
    {
        var data = ChartFixtures.Cases();
        Assert.Equal(new VisibleBarRange(first, last), VisibleBarRange.Find(data.Bars,
            ChartFixtures.Start.AddMinutes(start).Ticks, ChartFixtures.Start.AddMinutes(end).Ticks));
    }

    [Fact]
    public void PartialIntervalsStayVisibleAndLargeHistoriesUseLogarithmicLookup()
    {
        var bars = new CountingBars(ChartFixtures.History(100_000).Bars);
        var start = ChartFixtures.Start.AddMinutes(50_000).AddSeconds(30);
        var end = start.AddMinutes(1_000);
        var range = VisibleBarRange.Find(bars, start.Ticks, end.Ticks);
        Assert.Equal(new VisibleBarRange(50_000, 51_001), range);
        Assert.InRange(bars.Reads, 1, 36);
    }

    [Fact]
    public void SubMicrosecondIntervalsUseRelativeTicksEvenAtTheEndOfTheCalendar()
    {
        var start = DateTimeOffset.MaxValue.AddTicks(-10);
        var data = ChartFixtures.Dataset(new(start, TimeSpan.FromTicks(1), 0, 1, -1, 0, 0),
            new(start.AddTicks(2), TimeSpan.FromTicks(1), 0, 1, -1, 0, 0));
        var coordinates = new ChartCoordinates(ChartViewport.Fit(data), 0, 0, 300, 100);
        Assert.Equal(50, coordinates.CenterX(data.Bars[0]));
        Assert.Equal(250, coordinates.CenterX(data.Bars[1]));
        Assert.Equal(300, coordinates.X(start.AddTicks(3).Ticks));
    }

    [Fact]
    public void FlatNegativeTinyAndExtremePricesRemainFiniteAndDistinct()
    {
        var flat = new ChartViewport(0, 1, -10, -10);
        Assert.Equal(0.5, flat.PriceFraction(-10));
        foreach (var (low, high) in new[] { (0m, 0.0000000000000000000000000001m),
                     (decimal.MaxValue - 2, decimal.MaxValue), (decimal.MinValue, decimal.MaxValue) })
        {
            var viewport = new ChartViewport(0, 1, low, high);
            Assert.Equal(0, viewport.PriceFraction(low));
            Assert.Equal(1, viewport.PriceFraction(high));
            var ticks = PriceTicks.Create(viewport, 6);
            Assert.InRange(ticks.Count, 1, 10);
            Assert.All(ticks, tick => Assert.InRange(tick, low, high));
        }
        var adjacent = new ChartViewport(0, 1, decimal.MaxValue - 2, decimal.MaxValue);
        Assert.Equal(0.5, adjacent.PriceFraction(decimal.MaxValue - 1));
    }

    [Theory]
    [InlineData("0.25", "7350.03")]
    [InlineData("0.01", "-10.006")]
    [InlineData("0.5", "70000000000000000000000000.03")]
    public void InstrumentGridAdaptsToSpanAndStaysAnchoredAcrossPans(string tickText, string offsetText)
    {
        var tick = decimal.Parse(tickText, System.Globalization.CultureInfo.InvariantCulture);
        var offset = decimal.Parse(offsetText, System.Globalization.CultureInfo.InvariantCulture);
        foreach (var shift in new[] { 0m, tick / 2, -tick / 2 })
        foreach (var (span, expectedStep) in new[] { (4 * tick, tick), (16 * tick, 5 * tick), (4 * tick, tick) })
        {
            var low = offset + shift;
            var grid = PriceTicks.Create(new(0, 1, low, low + span), 4, tick);
            Assert.InRange(grid.Count, 3, 5);
            Assert.All(grid, price => Assert.Equal(0, price % tick));
            Assert.All(grid.Zip(grid.Skip(1)), pair => Assert.Equal(expectedStep, pair.Second - pair.First));
        }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(8)]
    [InlineData(15)]
    public void FractionalTicksAtDecimalExtremaUseTheRepresentableLattice(int intervals)
    {
        var max = decimal.MaxValue;
        Assert.Equal([max - 3, max - 2, max - 1],
            PriceTicks.Create(new(0, 1, max - 3, max - 1), intervals, 0.25m));
        Assert.Equal([-max + 1, -max + 2, -max + 3],
            PriceTicks.Create(new(0, 1, -max + 1, -max + 3), intervals, 0.25m));
    }

    [Fact]
    public void NarrowViewCrossingAPrecisionBoundaryRetainsItsRepresentableTick()
    {
        const decimal lastTenth = 7922816251426433759354395033.5m;
        Assert.Equal([lastTenth], PriceTicks.Create(new(0, 1, lastTenth, decimal.Ceiling(lastTenth)), 4, 0.3m));
    }

    [Fact]
    public void SubTickViewportOnlyShowsActualLatticeLevels()
    {
        Assert.Empty(PriceTicks.Create(new(0, 1, 100.05m, 100.10m), 8, 0.25m));
        Assert.Equal([100.25m], PriceTicks.Create(new(0, 1, 100.24m, 100.26m), 8, 0.25m));
        Assert.Equal([-1.5m], PriceTicks.Create(new(0, 1, -1.5m, -1.5m), 8, 0.5m));
        var extreme = PriceTicks.Create(new(0, 1, decimal.MinValue, decimal.MaxValue), 10, 0.03m);
        Assert.InRange(extreme.Count, 1, 11);
        Assert.All(extreme, price => Assert.Equal(0m, price % 0.03m));
    }

    private sealed class CountingBars(IReadOnlyList<Bar> bars) : IReadOnlyList<Bar>
    {
        public int Reads { get; private set; }
        public int Count => bars.Count;
        public Bar this[int index] { get { Reads++; return bars[index]; } }
        public IEnumerator<Bar> GetEnumerator() => throw new InvalidOperationException("Lookup must not scan history.");
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
