using TauTick.Adapters.Databento;
using TauTick.MarketData;

namespace TauTick.ReplayInspector.Tests;

public sealed class RecordedDayTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
    private const long Price = 99_000_000_000;

    private async Task<(RecordedDay Day, bool Hit)> Open(DbnInspectorSource source)
    {
        using var input = source.OpenStream();
        return await new RecordedDayCache(directory).OpenAsync(input, source.Symbol, default);
    }

    [Fact]
    public async Task FreshAndCachedBarsMatchAllHistoricalIntervalsAndHitOnlyReadsCompressedBytesOnce()
    {
        var (day, hit) = await Open(InspectorSource.Fixture);
        Assert.False(hit);
        using var file = InspectorSource.Fixture.OpenStream();
        using var session = new MarketDataSession(new DatabentoMboReader(file, "SYN"));
        session.RunToEnd();
        var reference = session.ReadTimeBars(RecordedDay.Width, day.StartUtc, day.StartUtc.AddDays(1));
        Assert.Equal(reference.Bars, day.Bars);
        Assert.Equal(5758, day.Bars.Count(b => b.Volume is null));
        Assert.Equal(2, day.Bars.Count(b => b.Values is not null));

        using var hashOnly = new DecodeProbe(FixtureBytes(), () => throw new InvalidOperationException("Second decode"));
        var (cached, cacheHit) = await new RecordedDayCache(directory).OpenAsync(hashOnly, "SYN", TestContext.Current.CancellationToken);
        Assert.True(cacheHit);
        Assert.Equal(day.Bars, cached.Bars);
        Assert.Equal(day.BoundaryRecords, cached.BoundaryRecords);
        Assert.Equal(day.Revision, cached.Revision);

        string old = Assert.Single(Directory.GetFiles(directory));
        File.Move(old, Path.Combine(directory, "v0-" + Path.GetFileName(old)[3..]));
        Assert.False((await Open(InspectorSource.Fixture)).Hit);
        var replacement = await Open(InspectorSource.Trades);
        Assert.False(replacement.Hit);
        Assert.NotEqual(day.Revision, replacement.Day.Revision);
    }

    private static byte[] FixtureBytes()
    {
        using var input = InspectorSource.Fixture.OpenStream();
        using var bytes = new MemoryStream();
        input.CopyTo(bytes);
        return bytes.ToArray();
    }

    // Hashing is asynchronous. DBN decoding reads synchronously after the revision check.
    private sealed class DecodeProbe(byte[] bytes, Action onDecode) : MemoryStream(bytes, 0, bytes.Length, writable: false, publiclyVisible: true)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            onDecode();
            return base.Read(buffer, offset, count);
        }
        public override int Read(Span<byte> buffer)
        {
            onDecode();
            return base.Read(buffer);
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int count = Math.Min(buffer.Length, (int)(Length - Position));
            GetBuffer().AsMemory((int)Position, count).CopyTo(buffer);
            Position += count;
            return ValueTask.FromResult(count);
        }
    }

    [Fact]
    public async Task CanceledLoadLeavesNoCacheAndReplacedSourceCannotReplayOldSelection()
    {
        using var canceled = new CancellationTokenSource();
        using var input = new DecodeProbe(FixtureBytes(), canceled.Cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new RecordedDayCache(directory).OpenAsync(input, "SYN", canceled.Token));
        Assert.False(Directory.Exists(directory) && Directory.GetFiles(directory).Length != 0);
        var (day, _) = await Open(InspectorSource.Fixture);
        Assert.Throws<InvalidDataException>(() => new InspectorRecording(InspectorSource.Trades, default, 2,
            TimeSpan.Zero, day.Select(day.Bars.First(b => b.Values is not null).StartUtc)));
    }

    [Fact]
    public async Task ReplayRestoresUninterruptedBookAndPublishesOnlyAtClosingRecord()
    {
        var (day, _) = await Open(InspectorSource.Fixture);
        var bars = day.Bars.Where(b => b.Values is not null).ToArray();
        var selection = day.Select(bars[1].StartUtc);
        Assert.Equal(new TimeSpan(12, 0, 15), selection.StartUtc.TimeOfDay);
        Assert.Equal((6L, 10L), (selection.BeforeRecord, selection.ThroughRecord));

        using var uninterrupted = new InspectorRecording(InspectorSource.Fixture, default, 2, TimeSpan.Zero);
        using var replay = new InspectorRecording(InspectorSource.Fixture, default, 2, TimeSpan.Zero, selection);
        while (uninterrupted.Capture(Price).Cursor?.Record != selection.BeforeRecord) uninterrupted.Step();
        var start = replay.Capture(Price);
        var expected = uninterrupted.Capture(Price);
        Assert.Equal(expected with { Candle = start.Candle }, start);
        Assert.Null(start.Candle!.Values);
        Assert.Null(start.Signal);
        replay.Step();
        var publication = replay.Capture(Price);
        var marker = Assert.IsType<PublishedTrade>(publication.Signal);
        Assert.Equal((7L, 9L, 101_000_000_000L, 3u),
            (marker.Print.Position.Record, marker.VisibleAt.Record, marker.Print.PriceNanos, marker.Print.Quantity));
        Assert.Equal(3, publication.Candle!.Volume);
        replay.Step();
        var end = replay.Capture(Price);
        uninterrupted.Step();
        uninterrupted.Step();
        Assert.Equal(uninterrupted.Capture(Price) with { Signal = marker, Ended = true }, end);
        replay.Step();
        Assert.Equal(end, replay.Capture(Price));

        using var quietSignal = new InspectorRecording(InspectorSource.Fixture, default, 2, TimeSpan.Zero, day.Select(bars[0].StartUtc));
        while (!quietSignal.Ended) quietSignal.Step();
        Assert.Equal(6, quietSignal.Capture(Price).Cursor!.Value.Record);
        Assert.Null(quietSignal.Capture(Price).Signal);
    }

    [Fact]
    public async Task PlaybackAndSteppingStopAtTheSamePublishedFrame()
    {
        var (day, _) = await Open(InspectorSource.Fixture);
        var selection = day.Select(day.StartUtc.AddHours(12).AddSeconds(15));
        var run = new InspectorRun(InspectorSource.Fixture, Price, selection);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => run.Read().Frame is not null, TimeSpan.FromSeconds(5)));
            Assert.Equal(selection.BeforeRecord, run.Read().Frame!.Cursor!.Value.Record);
            run.Play(true);
            Assert.True(SpinWait.SpinUntil(() => run.Read().Frame?.Ended == true, TimeSpan.FromSeconds(5)));
            using var steps = new InspectorRecording(InspectorSource.Fixture, default, 2, TimeSpan.Zero, selection);
            while (!steps.Ended) steps.Step();
            Assert.Equal(steps.Capture(Price), run.Read().Frame);
            Assert.False(run.Read().Playing);
        }
        finally { await run.StopAsync(); }
    }

    [Fact]
    public void IndividualPrintsAtTiedExchangeTimesQualifyOnlyAfterPublication()
    {
        var midnight = new DateTimeOffset(2023, 11, 14, 0, 0, 0, TimeSpan.Zero);
        ulong from = (ulong)(midnight - DateTimeOffset.UnixEpoch).Ticks * 100;
        var updates = new[]
        {
            Print(1, 0, 2, false), Print(2, 0, 2, true),
            Print(3, 15_000_000_000, 3, false), Print(4, 15_000_000_000, 4, false),
            Print(5, 15_000_000_000, 1, true), Print(6, 30_000_000_000, 8, true)
        };
        InMemoryOrderBookSource Source() => new("SYN", 7, updates);
        var day = RecordedDay.Import(Source(), midnight, "synthetic", TestContext.Current.CancellationToken);
        using var first = MarketDataSession.ForCursorInspection(Source());
        var opening = new IntervalReplay(first, day.Select(midnight), default);
        Assert.Null(first.LastComplete);
        opening.Step();
        Assert.True(opening.Ended);
        Assert.Equal(4, opening.Candle.Volume);
        Assert.Null(opening.Signal);
        using var next = MarketDataSession.ForCursorInspection(Source());
        var interval = new IntervalReplay(next, day.Select(midnight.AddSeconds(15)), default);
        Assert.Null(interval.Signal);
        Assert.Null(interval.Candle.Volume);
        interval.Step();
        Assert.True(interval.Ended);
        Assert.Equal(3, interval.Signal!.Print.Position.Record);
        Assert.Equal(5, interval.Signal.VisibleAt.Record);
        Assert.Equal(8, interval.Candle.Volume);
        Assert.Equal(1u, next.LatestTrade!.Print.Quantity);

        OrderBookUpdate Print(long record, ulong offset, uint quantity, bool closes)
        {
            var position = new ReplayPosition(record, from + offset, from + offset, (uint)record, false, false);
            var trade = new TradePrint(7, position, 101_000_000_000L, quantity, OrderSide.None);
            return new(7, position, OrderAction.Trade, OrderSide.None, 0, trade.PriceNanos, quantity, closes, false, trade);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
}
