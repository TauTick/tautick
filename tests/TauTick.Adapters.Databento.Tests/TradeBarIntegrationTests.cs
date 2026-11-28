using TauTick.MarketData;
using static TauTick.Adapters.Databento.Tests.SyntheticMboFile;

namespace TauTick.Adapters.Databento.Tests;

public sealed class TradeBarIntegrationTests
{
    private const ulong Origin = 1_699_963_200_000_000_000; // 2023-11-14 00:00 UTC
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeSeconds((long)(Origin / 1_000_000_000));

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(1024)]
    public void PrintsAreCountedOnceAndCompletedCursorsSurviveBufferBoundaries(int bufferRecords)
    {
        using var file = new SyntheticMboFile(Origin);
        file.Row('R', flags: Last | Snapshot, eventTime: Origin);
        file.Row('T', 'B', price: 100, size: 2, eventTime: Origin + 14_999_999_999);
        file.Row('T', 'B', price: 101, size: 3, flags: 0, eventTime: Origin + 15_000_000_000);
        file.Row('F', 'A', price: 101, size: 1, flags: 0, eventTime: Origin + 15_000_000_000);
        file.Row('F', 'A', price: 101, size: 2, flags: 0, eventTime: Origin + 15_000_000_000);
        file.Row('N', instrument: 8, eventTime: Origin + 15_000_000_000);
        file.Row('N', eventTime: Origin + 15_000_000_000);
        file.Row('T', price: 99, size: 1, eventTime: Origin + 15_000_000_000);
        file.Row('T', price: 98, size: 4, flags: 0, eventTime: Origin + 16_000_000_000); // EOF interior
        byte[] bytes = file.Compress();
        using var input = new MemoryStream(bytes);
        using var recording = new MarketDataSession(new DatabentoMboReader(input, "SYN", bufferRecords));
        var observations = new List<TimeBarInterval[]>();
        recording.EventCompleted += _ => observations.Add(Bars(recording));
        recording.RunToEnd();
        Assert.Equal(4, observations.Count);
        Assert.Equal(2, observations[1][0].Volume);
        Assert.Equal(3, observations[2][1].Volume);
        Assert.Equal(4, observations[3][1].Volume);
        Assert.Equal(99, observations[3][1].Values!.Low);
        Assert.Equal(3, recording.ReadTrades().Count);
        Assert.Equal([2L, 3, 8], recording.ReadTrades().Select(t => t.Print.Position.Record));
        Assert.Equal([2L, 7, 8], recording.ReadTrades().Select(t => t.VisibleAt.Record));
        Assert.Equal(OrderSide.Bid, recording.ReadTrades()[1].Print.AggressorSide);
        Assert.Equal(OrderSide.None, recording.ReadTrades()[2].Print.AggressorSide);
        Assert.Equal(Origin + 14_999_999_999, recording.ReadTrades()[0].Print.Position.EventNanoseconds);
        Assert.Equal(Time, recording.ReadTrades()[0].Print.Position.ReceiveNanoseconds);
        Assert.Equal(observations[2], Bars(recording, 7));
        Assert.False(Bars(recording)[1].IsClosed);

        using var memory = new MarketDataSession(new InMemoryOrderBookSource("SYN", 7, ReadNormalized(bytes)));
        var memoryObservations = new List<TimeBarInterval[]>();
        memory.EventCompleted += _ => memoryObservations.Add(Bars(memory));
        memory.RunToEnd();
        Assert.Equal(recording.ReadTrades(), memory.ReadTrades());
        for (int i = 0; i < observations.Count; i++)
            Assert.Equal(observations[i], memoryObservations[i]);
    }

    [Fact]
    public void ChannelGapLeavesMissingTradeCoverageEvenAfterDepthReinitializes()
    {
        using var file = new SyntheticMboFile(Origin);
        file.Row('R', eventTime: Origin);
        file.Row('N', eventTime: Origin + 60_000_000_000);
        file.Row('N', flags: Last | Gap, instrument: 8, eventTime: Origin + 90_000_000_000);
        file.Row('R', eventTime: Origin + 120_000_000_000);
        file.Row('N', eventTime: Origin + 180_000_000_000);
        using var input = new MemoryStream(file.Compress());
        using var session = new MarketDataSession(new DatabentoMboReader(input, "SYN"));
        session.RunToEnd();
        var bars = session.ReadTimeBars(TimeSpan.FromMinutes(1), Start, Start.AddMinutes(3)).Bars;
        Assert.True(bars[0].IsKnownQuiet);
        Assert.Equal(TradeCoverageStatus.Missing, bars[1].Coverage);
        Assert.Null(bars[1].Volume);
        Assert.True(bars[2].IsKnownQuiet);
        Assert.Equal(DepthStatus.Available, session.Status);
    }

    [Theory]
    [InlineData(true, false, 50)]
    [InlineData(false, false, 50)]
    [InlineData(true, true, 50)]
    [InlineData(false, true, 50)]
    [InlineData(false, false, 70)]
    [InlineData(false, true, 70)]
    public void GapSurvivesSnapshotOrOlderEventUntilANewBoundary(bool snapshot, bool pendingBeforeGap, int lateSecond)
    {
        using var file = new SyntheticMboFile(Origin);
        file.Row('R', eventTime: Origin);
        file.Row('N', eventTime: Origin + 60_000_000_000);
        if (pendingBeforeGap)
            file.Row('N', flags: 0, eventTime: Origin + 80_000_000_000);
        file.Row('N', flags: Last | Gap, instrument: 8, eventTime: Origin + 90_000_000_000);
        if (snapshot)
            file.Row('R', flags: Last | Snapshot, eventTime: Origin + 120_000_000_000);
        else
            file.Row('T', price: 100, size: 1, eventTime: Origin + (ulong)lateSecond * 1_000_000_000);
        file.Row('N', eventTime: Origin + 180_000_000_000);
        file.Row('N', eventTime: Origin + 300_000_000_000);
        using var input = new MemoryStream(file.Compress());
        using var session = new MarketDataSession(new DatabentoMboReader(input, "SYN", bufferRecords: 1));
        session.RunToEnd();
        var bars = session.ReadTimeBars(TimeSpan.FromMinutes(1), Start, Start.AddMinutes(5)).Bars;
        foreach (var bar in bars.Skip(1).Take(2))
        {
            Assert.Equal(TradeCoverageStatus.Missing, bar.Coverage);
            Assert.False(bar.IsComplete);
            Assert.False(bar.IsKnownQuiet);
            if (bar.Values is null)
                Assert.Null(bar.Volume);
            else
                Assert.Equal(1, bar.Volume); // An observed late print does not certify the interval.
        }
        Assert.True(bars[3].IsKnownQuiet);
        Assert.True(bars[4].IsComplete);
        var direct = session.ReadTimeBars(TimeSpan.FromMinutes(5), Start, Start.AddMinutes(5));
        var rolled = session.ReadTimeBars(TimeSpan.FromMinutes(5), Start, Start.AddMinutes(5), rollupFromMinutes: true);
        Assert.Equal(direct.Bars, rolled.Bars);
        Assert.False(rolled.Bars[0].IsComplete);
        Assert.True(session.ReadTimeBars(TimeSpan.FromMinutes(1), Start, Start.AddMinutes(1), 2).Bars[0].IsKnownQuiet);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(1024, true)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(1024, false)]
    public void InitialCoverageHonorsEarlierGapsOnTheSelectedChannel(int bufferRecords, bool sameChannel)
    {
        using var file = new SyntheticMboFile(Origin);
        file.Row('N', flags: Last | Gap, instrument: 8, channel: sameChannel ? (byte)0 : (byte)1,
            eventTime: Origin + 30_000_000_000);
        file.Row('T', price: 100, size: 1, eventTime: Origin + 70_000_000_000);
        file.Row('N', eventTime: Origin + 300_000_000_000);
        using var input = new MemoryStream(file.Compress());
        using var session = new MarketDataSession(new DatabentoMboReader(input, "SYN", bufferRecords));
        session.RunToEnd();
        var minutes = session.ReadTimeBars(TimeSpan.FromMinutes(1), Start, Start.AddMinutes(5)).Bars;
        Assert.Equal(sameChannel ? TradeCoverageStatus.Missing : TradeCoverageStatus.Complete, minutes[0].Coverage);
        Assert.Equal(!sameChannel, minutes[0].IsKnownQuiet);
        Assert.Equal(sameChannel ? (long?)null : 0L, minutes[0].Volume);
        Assert.True(minutes[2].IsComplete);
        Assert.Equal(2, Assert.Single(session.ReadTrades()).Print.Position.Record);
        var direct = session.ReadTimeBars(TimeSpan.FromMinutes(5), Start, Start.AddMinutes(5));
        var rolled = session.ReadTimeBars(TimeSpan.FromMinutes(5), Start, Start.AddMinutes(5), rollupFromMinutes: true);
        Assert.Equal(direct.Bars, rolled.Bars);
        Assert.Equal(!sameChannel, rolled.Bars[0].IsComplete);
    }

    private static TimeBarInterval[] Bars(MarketDataSession session, long? cursor = null) =>
        session.ReadTimeBars(TimeSpan.FromSeconds(15), Start, Start.AddSeconds(30), cursor).Bars.ToArray();

    private static IEnumerable<OrderBookUpdate> ReadNormalized(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        using var reader = new DatabentoMboReader(input, "SYN");
        while (reader.TryRead(out var update))
            yield return update;
    }
}
