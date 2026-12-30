using TauTick.Adapters.Databento;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento.Tests;

public sealed class RecordedDayTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
    private static FileStream Depth() => File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", "depth.dbn.zst"));

    private async Task<(RecordedDay Day, bool Hit)> Open(string fixture = "depth")
    {
        using var input = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture + ".dbn.zst"));
        return await new RecordedDayCache(directory).OpenAsync(input, "SYN", default);
    }

    [Fact]
    public async Task FreshAndCachedBarsMatchAllHistoricalIntervalsAndHitOnlyReadsCompressedBytesOnce()
    {
        var (day, hit) = await Open();
        Assert.False(hit);
        using var file = Depth();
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
        Assert.False((await Open()).Hit);
        var replacement = await Open("trades");
        Assert.False(replacement.Hit);
        Assert.NotEqual(day.Revision, replacement.Day.Revision);
    }

    private static byte[] FixtureBytes()
    {
        using var input = Depth();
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
    public async Task CanceledLoadLeavesNoCache()
    {
        using var canceled = new CancellationTokenSource();
        using var input = new DecodeProbe(FixtureBytes(), canceled.Cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new RecordedDayCache(directory).OpenAsync(input, "SYN", canceled.Token));
        Assert.False(Directory.Exists(directory) && Directory.GetFiles(directory).Length != 0);
    }

    [Fact]
    public async Task ReplayRestoresUninterruptedBookAndPublishesOnlyAtClosingRecord()
    {
        var (day, _) = await Open();
        var bars = day.Bars.Where(b => b.Values is not null).ToArray();
        var selection = day.Select(bars[1].StartUtc);
        Assert.Equal(new TimeSpan(12, 0, 15), selection.StartUtc.TimeOfDay);
        Assert.Equal((6L, 10L), (selection.BeforeRecord, selection.ThroughRecord));

        using var file = Depth();
        using var session = MarketDataSession.ForCursorInspection(new DatabentoMboReader(file, "SYN"));
        var replay = new IntervalReplay(session, selection, TestContext.Current.CancellationToken);
        Assert.Equal(6, session.LastComplete!.Value.Record);
        Assert.Equal(7, session.QuantityAt(OrderSide.Bid, 99_000_000_000));
        Assert.Null(replay.Candle.Values);
        replay.Step();
        var trade = Assert.IsType<PublishedTrade>(session.LatestTrade);
        Assert.Equal((7L, 9L, 101_000_000_000L, 3u),
            (trade.Print.Position.Record, trade.VisibleAt.Record, trade.Print.PriceNanos, trade.Print.Quantity));
        Assert.Equal(3, replay.Candle.Volume);
        replay.Step();
        Assert.True(replay.Ended);
        Assert.Equal(bars[1].Values, replay.Candle.Values);
        using var referenceFile = Depth();
        using var reference = MarketDataSession.ForCursorInspection(new DatabentoMboReader(referenceFile, "SYN"));
        reference.RunToEnd();
        Assert.Equal(reference.LastComplete, session.LastComplete);
        Assert.Equal(reference.BestBid, session.BestBid);
        Assert.Equal(reference.BestAsk, session.BestAsk);
        Assert.Equal(reference.LatestTrade, session.LatestTrade);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }
}
