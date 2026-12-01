namespace TauTick.MarketData.Tests;

public sealed class SyntheticRecipeTests
{
    private static readonly DateOnly LeapDay = new(2028, 2, 29);
    private const long Tick = SyntheticRecipe.TickNanos;

    [Fact]
    public void VersionOneLeapDayPublishesTheOpeningBookAndTwoHandCheckedTrades()
    {
        var recipe = SyntheticRecipe.Create(LeapDay, LeapDay);
        using var session = MarketDataSession.ForCursorInspection(recipe.OpenDay(LeapDay));
        ulong midnight = (ulong)(new DateTimeOffset(2028, 2, 29, 0, 0, 0, TimeSpan.Zero) - DateTimeOffset.UnixEpoch).Ticks * 100;
        Assert.True(session.Step());
        Assert.Equal(new ReplayPosition(3, midnight, midnight + 300, 1, true, false), session.LastComplete);
        Assert.Equal(DepthStatus.Available, session.Status);
        Assert.Equal(new BookLevel(399 * Tick, 12), session.BestBid);
        Assert.Equal(new BookLevel(400 * Tick, 16), session.BestAsk);
        Assert.Null(session.LatestTrade);

        Assert.True(session.Step());
        var first = session.LatestTrade!;
        Assert.Equal((4L, 6L, 400 * Tick, 5u, OrderSide.Bid),
            (first.Print.Position.Record, first.VisibleAt.Record, first.Print.PriceNanos, first.Print.Quantity, first.Print.AggressorSide));
        Assert.Equal(midnight + 2_000_000_037, first.Print.Position.EventNanoseconds);
        Assert.Equal(16L, session.QuantityAt(OrderSide.Bid, 399 * Tick));
        Assert.Equal(11L, session.QuantityAt(OrderSide.Ask, 400 * Tick));
        Assert.Equal(5, session.CursorCandle!.Volume);
        Assert.Equal(TradeCoverageStatus.Partial, session.CursorCandle.Coverage);

        Assert.True(session.Step());
        Assert.Equal((7L, 9L, 399 * Tick, 2u, OrderSide.Ask),
            (session.LatestTrade!.Print.Position.Record, session.LastComplete!.Value.Record, session.LatestTrade.Print.PriceNanos,
                session.LatestTrade.Print.Quantity, session.LatestTrade.Print.AggressorSide));
        Assert.Equal(20L, session.QuantityAt(OrderSide.Bid, 399 * Tick));
        Assert.Equal(14L, session.QuantityAt(OrderSide.Ask, 400 * Tick));
        var bar = session.CursorCandle!.Values!;
        Assert.Equal((100m, 100m, 99.75m, 99.75m, 7L), (bar.Open, bar.High, bar.Low, bar.Close, bar.Volume));
    }

    [Fact]
    public void DayRecordsAreIndependentOfOpenOrderAndRangeAndChangeWithSeed()
    {
        var recipe = SyntheticRecipe.Create(LeapDay.AddDays(-89), LeapDay);
        var solo = SyntheticRecipe.Create(LeapDay, LeapDay);
        var otherSeed = SyntheticRecipe.Create(LeapDay, LeapDay, -34);
        using var lateFirst = recipe.OpenDay(LeapDay);
        var original = new List<OrderBookUpdate>();
        while (lateFirst.TryRead(out var update)) original.Add(update);
        using (var earlier = recipe.OpenDay(recipe.FirstDay))
            while (earlier.TryRead(out _)) { }
        using var lateAgain = recipe.OpenDay(LeapDay);
        using var sameDay = solo.OpenDay(LeapDay);
        using var changed = otherSeed.OpenDay(LeapDay);
        bool differentTrade = false;
        foreach (var expected in original)
        {
            Assert.True(lateAgain.TryRead(out var repeated));
            Assert.True(sameDay.TryRead(out var single));
            Assert.True(changed.TryRead(out var other));
            Assert.Equal(lateAgain.RecordsRead, expected.Position.Record);
            Assert.Equal(expected, repeated);
            Assert.Equal(expected, single);
            if (expected.Trade is { } print && (print.PriceNanos != other.Trade!.PriceNanos || print.Quantity != other.Trade.Quantity))
                differentTrade = true;
        }
        Assert.False(lateAgain.TryRead(out _));
        Assert.False(sameDay.TryRead(out _));
        Assert.False(changed.TryRead(out _));
        Assert.Equal(34_564, lateFirst.RecordsRead);
        Assert.True(differentTrade);
        Assert.Equal(recipe.DayRevision(LeapDay), solo.DayRevision(LeapDay));
        Assert.NotEqual(recipe.DayRevision(LeapDay), recipe.DayRevision(recipe.FirstDay));
        Assert.NotEqual(recipe.DayRevision(LeapDay), otherSeed.DayRevision(LeapDay));
    }

    [Theory]
    [InlineData(1970, 1, 1)]
    [InlineData(2028, 2, 29)]
    [InlineData(2554, 7, 20)]
    public void WholeDayPublishesCompleteUtcCoverageAndTickAlignedPrices(int year, int month, int day)
    {
        var date = new DateOnly(year, month, day);
        var recipe = SyntheticRecipe.Create(date, date);
        var midnight = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var result = RecordedDay.Import(recipe.OpenDay(date), midnight, recipe.DayRevision(date), TestContext.Current.CancellationToken);
        Assert.Equal(3, result.BoundaryRecords[0]);
        Assert.Equal(34_563, result.BoundaryRecords[^1]);
        Assert.Equal(34_564, result.ClosingRecords[^1]);
        Assert.Equal(midnight, result.Bars[0].StartUtc);
        Assert.Equal(midnight.AddDays(1), result.Bars[^1].StartUtc + RecordedDay.Width);
        Assert.All(result.Bars, bar =>
        {
            Assert.True(bar.IsComplete);
            Assert.InRange(bar.Volume!.Value, 2L, 12L);
            Assert.All(new[] { bar.Values!.Open, bar.Values.High, bar.Values.Low, bar.Values.Close },
                price => Assert.Equal(0m, price % 0.25m));
        });
    }

    [Fact]
    public void InvalidOrUnsupportedRecipesAndExcludedDaysAreRejectedBeforeOpening()
    {
        Assert.Throws<ArgumentException>(() => SyntheticRecipe.Create(LeapDay, LeapDay.AddDays(-1)));
        Assert.Throws<ArgumentException>(() => SyntheticRecipe.Create(new(1969, 12, 31), LeapDay));
        Assert.Throws<ArgumentException>(() => SyntheticRecipe.Create(LeapDay, new(2554, 7, 21)));
        Assert.Throws<ArgumentException>(() => new SyntheticRecipe(2, 34, SyntheticRecipe.Symbol, LeapDay, LeapDay));
        Assert.Throws<ArgumentException>(() => new SyntheticRecipe(1, 34, "ES", LeapDay, LeapDay));
        var recipe = SyntheticRecipe.Create(LeapDay, LeapDay);
        Assert.Throws<ArgumentOutOfRangeException>(() => recipe.OpenDay(LeapDay.AddDays(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => recipe.OpenDay(LeapDay.AddDays(1)));
    }
}
