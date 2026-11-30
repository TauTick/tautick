namespace TauTick.MarketData.Tests;

public sealed class MarketDataSessionTests
{
    [Theory]
    [InlineData(42, 2)] // Repeats the channel notice.
    [InlineData(42, 1)] // Moves backwards.
    [InlineData(43, 3)] // Changes the selected instrument.
    public void ReplayAndDayImportEnforceSourceOrderAcrossChannelNotices(uint instrumentId, long record)
    {
        InMemoryOrderBookSource Open() => new("SYN", 42,
        [
            Update(2, OrderAction.GapNotice, endsEvent: false),
            Update(record, OrderAction.Clear) with { InstrumentId = instrumentId }
        ]);
        using var session = MarketDataSession.ForCursorInspection(Open());
        Assert.Throws<ArgumentException>(() => session.Step());
        Assert.Throws<ArgumentException>(() =>
            RecordedDay.Import(Open(), DateTimeOffset.UnixEpoch, "synthetic", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void StepAndRunPublishTheSameCompletedEventsToBothObservers()
    {
        OrderBookUpdate[] updates =
        [
            Update(1, OrderAction.None),
            Update(2, OrderAction.Clear, endsEvent: false),
            Update(3, OrderAction.Add, endsEvent: false),
            Update(4, OrderAction.None),
            Update(5, OrderAction.None) with { HasGap = true },
            Update(6, OrderAction.Clear),
            Update(7, OrderAction.Add, endsEvent: false)
        ];

        var stepped = Replay(step: true);
        Assert.Equal(stepped, Replay(step: false));
        Assert.Equal([1L, 4, 5, 6], stepped.Select(row => row.Position.Record));
        Assert.Equal([DepthStatus.MissingInitialization, DepthStatus.Available, DepthStatus.Gap, DepthStatus.Available],
            stepped.Select(row => row.Depth));
        Assert.Equal([null, 7L, null, 0L], stepped.Select(row => row.BidQuantity));
        Assert.Equal([null, new BookLevel(50, 7), null, null], stepped.Select(row => row.BestBid));

        Observation[] Replay(bool step)
        {
            using var session = new MarketDataSession(new InMemoryOrderBookSource("SYN", 42, updates));
            var first = new List<Observation>();
            var second = new List<Observation>();
            session.EventCompleted += position => first.Add(Observe(position));
            session.EventCompleted += position => second.Add(Observe(position));
            if (step)
            {
                foreach (long record in new long[] { 1, 4, 5, 6 })
                {
                    Assert.True(session.Step());
                    Assert.Equal(record, session.LastComplete?.Record);
                    Assert.Equal(record, session.RecordsRead);
                }
                Assert.False(session.Step());
            }
            else
            {
                session.RunToEnd();
            }
            Assert.False(session.Step());
            Assert.Equal(first.ToArray(), second.ToArray());
            Assert.Equal(7, session.AppliedUpdates);
            Assert.Equal(7, session.RecordsRead);
            Assert.Equal(6, session.LastComplete?.Record);
            Assert.Equal(DepthStatus.IncompleteEvent, session.Status);
            Assert.Null(session.QuantityAt(OrderSide.Bid, 50));
            return first.ToArray();

            Observation Observe(ReplayPosition position) =>
                new(position, session.Status, session.BestBid, session.QuantityAt(OrderSide.Bid, 50));
        }
    }

    [Fact]
    public void SimulatedFeedPublishesCompleteEventsBeforeALaterSourceErrorInTheSameBatch()
    {
        var source = new InMemoryOrderBookSource("SYN", 42, Updates());
        using var session = new MarketDataSession(new SimulatedLiveSource(source, 4, TimeSpan.Zero, default));
        Assert.True(session.Step());
        Assert.Equal(2, session.LastComplete!.Value.Record);
        Assert.Equal(7, session.BestBid!.Value.Quantity);
        Assert.Throws<InvalidDataException>(() => session.Step());

        static IEnumerable<OrderBookUpdate> Updates()
        {
            yield return Update(1, OrderAction.Clear, endsEvent: false);
            yield return Update(2, OrderAction.Add);
            throw new InvalidDataException("Invalid third record.");
        }
    }

    [Fact]
    public void ObserversCannotAdvanceOrCloseTheSessionDuringPublication()
    {
        using var session = new MarketDataSession(new InMemoryOrderBookSource("SYN", 42,
            [Update(1, OrderAction.Clear), Update(2, OrderAction.Add)]));
        session.EventCompleted += _ =>
        {
            Assert.Throws<InvalidOperationException>(() => session.Step());
            Assert.Throws<InvalidOperationException>(session.RunToEnd);
            Assert.Throws<InvalidOperationException>(session.Dispose);
        };
        var positions = new List<long>();
        session.EventCompleted += position => positions.Add(position.Record);
        session.RunToEnd();
        Assert.Equal([1L, 2L], positions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASourceOrObserverFailureClosesTheSession(bool failObserver)
    {
        bool released = false;
        using var session = new MarketDataSession(new InMemoryOrderBookSource("SYN", 42, Updates()));
        if (failObserver)
            session.EventCompleted += _ => throw new InvalidDataException("observer failure");
        Assert.Throws<InvalidDataException>(session.RunToEnd);
        Assert.True(released);
        Assert.Throws<ObjectDisposedException>(() => session.Step());

        IEnumerable<OrderBookUpdate> Updates()
        {
            try
            {
                yield return Update(1, OrderAction.Clear);
                throw new InvalidDataException("source failure");
            }
            finally
            {
                released = true;
            }
        }
    }

    [Fact]
    public void ClosingBetweenStepsReleasesTheCursorWithoutReadingAhead()
    {
        bool released = false;
        using var session = new MarketDataSession(new InMemoryOrderBookSource("SYN", 42, Updates()));
        Assert.True(session.Step());
        Assert.False(released);
        session.Dispose();
        Assert.True(released);
        Assert.Throws<ObjectDisposedException>(session.RunToEnd);

        IEnumerable<OrderBookUpdate> Updates()
        {
            try
            {
                yield return Update(1, OrderAction.Clear);
                throw new InvalidOperationException("Unexpected read past the first event.");
            }
            finally
            {
                released = true;
            }
        }
    }

    private sealed record Observation(ReplayPosition Position, DepthStatus Depth, BookLevel? BestBid, long? BidQuantity);

    private static OrderBookUpdate Update(long record, OrderAction action, bool endsEvent = true) =>
        new(42, new ReplayPosition(record, 101, 202, 1, false, false), action, OrderSide.Bid, 5, 50, 7,
            endsEvent, HasGap: false);
}
