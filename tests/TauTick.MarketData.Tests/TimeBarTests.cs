namespace TauTick.MarketData.Tests;

/// <summary>Invented trades and explicit source coverage; no downloaded market data.</summary>
public sealed class TimeBarTests
{
    private static readonly DateTimeOffset Start = new(2025, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly ulong Origin = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
    private static readonly TimeSpan FifteenSeconds = TimeSpan.FromSeconds(15);

    [Fact]
    public void EdgePrintsPublishAtSeparateCursorsAndHistoricalQueriesDoNotSeeAhead()
    {
        using var session = Session([
            Print(1, 14_999_999_999, 100, 2, coverage: new(Origin, Origin + 14_999_999_999)),
            Print(2, 15_000_000_000, 101, 3, complete: false),
            Update(3, 15_000_000_000) with { TradeCoverage = new(Origin + 14_999_999_999, Origin + 15_000_000_000) },
            Print(4, 15_000_000_000, 99, 1)
        ]);
        Assert.Empty(session.ReadTrades());
        Assert.True(session.Step());
        var first = Bars(session);
        Assert.Equal(2, first.Bars[0].Volume);
        Assert.False(first.Bars[0].IsClosed);
        Assert.True(session.Step());
        var edge = Bars(session);
        Assert.True(edge.Bars[0].IsComplete);
        Assert.Equal(3, edge.Bars[1].Volume);
        Assert.Equal(101, edge.Bars[1].Values!.Low);
        Assert.Equal(3, session.ReadTrades()[1].VisibleAt.Record);
        Assert.Single(session.ReadTrades(2)); // Interior event position rounds down.
        Assert.Throws<ArgumentOutOfRangeException>(() => session.ReadTrades(4));
        Assert.True(session.Step());
        Assert.Equal(4, Bars(session).Bars[1].Volume);
        Assert.Equal(99, Bars(session).Bars[1].Values!.Low);
        Assert.Equal(edge.Bars, Bars(session, 3).Bars);
        Assert.Equal(3, edge.Bars[1].Volume); // Owned snapshot survives advancement.
        Assert.Equal([1L, 2, 4], session.ReadTrades().Select(t => t.Print.Position.Record));
        Assert.False(session.Step());
        Assert.False(Bars(session).Bars[1].IsClosed);
    }

    [Theory]
    [InlineData(5, false)]
    [InlineData(15, false)]
    [InlineData(5, true)]
    [InlineData(15, true)]
    public void RollupsMatchDirectBarsWithLeadingQuietMinutesAndMissingCoverage(int minutes, bool gap)
    {
        ulong end = (ulong)minutes * 60_000_000_000;
        using var session = Session([
            Update(1, 60_000_000_000) with { TradeCoverage = new(Origin, Origin + 60_000_000_000) },
            Print(2, 70_000_000_000, 100, 2),
            Print(3, 80_000_000_000, 105, 3),
            Print(4, 140_000_000_000, 99, 4),
            Update(5, end) with { TradeCoverage = new(Origin + (gap ? 120_000_000_000UL : 60_000_000_000UL), Origin + end) }
        ]);
        session.RunToEnd();
        var interval = TimeSpan.FromMinutes(minutes);
        var direct = session.ReadTimeBars(interval, Start, Start + interval);
        var rolled = session.ReadTimeBars(interval, Start, Start + interval, rollupFromMinutes: true);
        Assert.Equal(direct.Bars, rolled.Bars);
        var bar = Assert.Single(rolled.Bars);
        Assert.Equal(new Bar(Start, interval, 100, 105, 99, 99, 9), bar.Values);
        Assert.Equal(!gap, bar.IsComplete);
        Assert.Equal(gap ? TradeCoverageStatus.Partial : TradeCoverageStatus.Complete, bar.Coverage);
        var minuteBars = session.ReadTimeBars(TimeSpan.FromMinutes(1), Start, Start.AddMinutes(minutes));
        Assert.True(minuteBars.Bars[0].IsKnownQuiet);
        Assert.Equal(0, minuteBars.Bars[0].Volume);
        Assert.Null(minuteBars.Bars[0].Values);
    }

    [Fact]
    public void LatePrintCorrectsClosedBarsAtItsOwnCursorAndUsesExchangeOrderForOpenAndClose()
    {
        using var session = Session([
            Print(1, 10_000_000_000, 100, 2),
            Update(2, 900_000_000_000) with { TradeCoverage = new(Origin, Origin + 900_000_000_000) },
            Print(3, 5_000_000_000, 99, 3),
            Print(4, 70_000_000_000, 102, 1)
        ]);
        session.Step();
        session.Step();
        var before = Bars(session);
        Assert.True(before.Bars[0].IsComplete);
        session.RunToEnd();
        var corrected = Bars(session);
        Assert.Equal(3, corrected.Bars[0].CorrectionRecord);
        Assert.Equal(new Bar(Start, FifteenSeconds, 99, 100, 99, 100, 5), corrected.Bars[0].Values);
        Assert.Equal(before.Bars, Bars(session, 2).Bars);
        Assert.Null(before.Bars[0].CorrectionRecord);
        foreach (int minutes in new[] { 5, 15 })
        {
            var direct = session.ReadTimeBars(TimeSpan.FromMinutes(minutes), Start, Start.AddMinutes(minutes));
            var rolled = session.ReadTimeBars(TimeSpan.FromMinutes(minutes), Start, Start.AddMinutes(minutes), rollupFromMinutes: true);
            Assert.Equal(direct.Bars, rolled.Bars);
            Assert.Equal(4, rolled.Bars[0].CorrectionRecord);
        }
    }

    [Fact]
    public void UnfinishedEventsAndSnapshotTimestampsCannotPublishTradesCoverageOrFinalization()
    {
        using var session = Session([
            Print(1, 1, 100, 2),
            Update(2, 900_000_000_000) with { Position = new(2, Origin + 900_000_000_000, Origin, 2, true, false) },
            Print(3, 20_000_000_000, 101, 5, complete: false, coverage: new(Origin, Origin + 60_000_000_000))
        ]);
        session.RunToEnd();
        Assert.Single(session.ReadTrades());
        Assert.Equal(2, session.LastComplete!.Value.Record);
        var bars = Bars(session);
        Assert.False(bars.Bars[0].IsClosed);
        Assert.Equal(TradeCoverageStatus.Missing, bars.Bars[0].Coverage);
        Assert.Null(bars.Bars[1].Volume);
        Assert.Null(bars.Bars[1].Values);
    }

    [Fact]
    public void ExplicitCoverageCanCloseAnEntireQuietIntervalWithoutInventingPrices()
    {
        using var session = Session([Update(1, 0) with { TradeCoverage = new(Origin, Origin + 60_000_000_000) }]);
        session.RunToEnd();
        var bars = session.ReadTimeBars(TimeSpan.FromMinutes(1), Start, Start.AddMinutes(2));
        Assert.True(bars.Bars[0].IsComplete);
        Assert.True(bars.Bars[0].IsKnownQuiet);
        Assert.Null(bars.Bars[0].Values);
        Assert.Equal(0, bars.Bars[0].Volume);
        Assert.Null(bars.Bars[1].Volume);
        Assert.False(bars.Bars[1].IsComplete);
    }

    private static TimeBarSeries Bars(MarketDataSession session, long? cursor = null) =>
        session.ReadTimeBars(FifteenSeconds, Start, Start.AddSeconds(30), cursor);

    [Fact]
    public void IndexedCursorCandlesMatchHistoricalQueriesThroughLatePrintsAndCoverageChanges()
    {
        TradeCoverageRange Range(ulong from, ulong to) => new(Origin + from, Origin + to);
        OrderBookUpdate[] inputs =
        [
            Print(1, 10, 100, 2, coverage: Range(0, 4)),
            Print(2, 10, 101, 1, complete: false),
            Print(3, 2, 98, 3, coverage: Range(8, 15_000_000_000)),
            Update(4, 15_000_000_000) with { TradeCoverage = Range(15_000_000_000, 30_000_000_000) },
            Print(5, 10, 102, 5, coverage: Range(3, 9)), // late print and out-of-order bridge
            Update(6, 17_000_000_000), // previously confirmed quiet interval
            Update(7, 40_000_000_000), // interval with no coverage
            Print(8, 1, 97, 1, complete: false),
            Update(9, 0) with { Position = new(9, ulong.MaxValue, Origin, 9, false, false) },
            Update(10, 1),
            Print(11, 0, 50, 20, complete: false) // unpublished at EOF
        ];
        using var reference = Session(inputs);
        using var indexed = MarketDataSession.ForCursorInspection(new InMemoryOrderBookSource("SYN", 7, inputs));
        Assert.Null(indexed.CursorCandle);
        Assert.False(indexed.TradeHistoryEnabled);
        while (reference.Step())
        {
            Assert.True(indexed.Step());
            Assert.Equal(reference.LatestTrade, indexed.LatestTrade);
            ulong time = reference.LastComplete!.Value.EventNanoseconds;
            if (time == ulong.MaxValue) Assert.Null(indexed.CursorCandle);
            else
            {
                ulong from = time - time % 15_000_000_000;
                var start = DateTimeOffset.UnixEpoch.AddTicks((long)(from / 100));
                var expected = reference.ReadTimeBars(FifteenSeconds, start, start + FifteenSeconds).Bars[0];
                Assert.Equal(expected, indexed.CursorCandle);
            }
        }
        var last = indexed.CursorCandle;
        Assert.False(indexed.Step());
        Assert.Same(last, indexed.CursorCandle);
        Assert.Equal(8, indexed.LatestTrade!.Print.Position.Record);
    }

    [Fact]
    public void TradeObserverCanQueryTheClosingCursorDuringPublication()
    {
        using var session = Session([Update(2, 0), Print(7, 1, 101, 3, complete: false), Update(9, 1)]);
        var observed = new List<PublishedTrade>();
        session.TradePublished += trade =>
        {
            Assert.Equal(trade.VisibleAt, session.LastComplete);
            Assert.Equal(9, session.RecordsRead);
            Assert.Equal(3, session.AppliedUpdates);
            Assert.Equal(trade, Assert.Single(session.ReadTrades(session.RecordsRead)));
            observed.Add(trade);
        };
        session.RunToEnd();
        Assert.Equal(7, Assert.Single(observed).Print.Position.Record);
    }

    [Fact]
    public void BookOnlyCallersCanDisableHistoryAndDatasetProjectionPreservesIdentity()
    {
        using var bookOnly = new MarketDataSession(new InMemoryOrderBookSource("SYN", 7,
            [Print(1, 0, 100, 1)]), retainTradeHistory: false);
        bookOnly.RunToEnd();
        Assert.False(bookOnly.TradeHistoryEnabled);
        Assert.Throws<InvalidOperationException>(() => bookOnly.ReadTrades());
        using var session = Session([Print(1, 0, 100, 1)]);
        session.RunToEnd();
        var source = new DataSourceIdentity("Synthetic", "Test", "trades", "fixture", "7");
        var instrument = new InstrumentIdentity("SYN", "TEST", InstrumentKind.GenericSymbol);
        var dataset = Bars(session).ToBarDataset(instrument, source)!;
        Assert.Equal(instrument, dataset.Instrument);
        Assert.Equal(source, dataset.Source);
        Assert.Equal(100, Assert.Single(dataset.Bars).Open);
        Assert.Throws<ArgumentException>(() => Bars(session).ToBarDataset(
            new InstrumentIdentity("OTHER", "TEST", InstrumentKind.GenericSymbol), source));
    }
    private static MarketDataSession Session(IEnumerable<OrderBookUpdate> updates) =>
        new(new InMemoryOrderBookSource("SYN", 7, updates));
    private static OrderBookUpdate Update(long record, ulong time) =>
        new(7, new(record, Origin + time, Origin + time + 1_000, (uint)record, false, false),
            OrderAction.None, OrderSide.None, 0, 0, 0, true, false);
    private static OrderBookUpdate Print(long record, ulong time, int price, uint quantity,
        bool complete = true, TradeCoverageRange? coverage = null)
    {
        var update = Update(record, time);
        return update with { EndsEvent = complete, TradeCoverage = coverage,
            Trade = new(7, update.Position, price * 1_000_000_000L, quantity, OrderSide.None) };
    }
}
