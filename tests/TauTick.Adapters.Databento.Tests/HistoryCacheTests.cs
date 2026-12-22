namespace TauTick.Adapters.Databento.Tests;

public sealed class HistoryCacheTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PendingBlockAllowsUnrelatedReadsAndReleasesAndSurvivesPressure()
    {
        var cache = new HistoryCache();
        using var started = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        using var first = new HistoryLease();
        using var second = new HistoryLease();
        var loading = Task.Run(() => cache.AcquireBlock("slow", 16, bytes =>
        {
            started.Set();
            Assert.True(resume.Wait(TimeSpan.FromSeconds(15), Token));
            bytes[0] = 42;
        }, first, clock: false, scan: true), Token);
        Assert.True(started.Wait(TimeSpan.FromSeconds(10), Token));
        try
        {
            var pending = cache.Usage;
            Assert.True(pending.ActiveBytes > 0);
            Assert.Equal(0, pending.BlockReads);
            using (var other = new HistoryLease())
            {
                var ready = cache.AcquireBlock("other", 16, b => b[0] = 1, other, clock: false, scan: true);
                Assert.Equal(1, ready[0]);
            }
            cache.Configure(new(MemoryBytes: 0));
            Assert.Equal(pending.ActiveBytes, cache.Usage.ResidentBytes);
        }
        finally { resume.Set(); }
        var joined = cache.AcquireBlock("slow", 16, _ => Assert.Fail("Duplicate fill"), second, clock: false, scan: false);
        Assert.Same(await loading, joined);
        first.Dispose();
        Assert.Equal(42, joined[0]);
        Assert.Equal(2, cache.Usage.BlockReads);
        Assert.True(cache.Usage.ActiveBytes > 0);
        second.Dispose();
        Assert.Equal(0, cache.Usage.ResidentBytes);
        Assert.Equal(0, cache.Usage.ActiveBytes);
    }

    [Fact]
    public void ScanReusesOnlyReleasedPayloadsAndPreservesShortReads()
    {
        var cache = new HistoryCache();
        const int length = 1024;
        cache.Configure(new(MemoryBytes: 6 * length));
        byte[] Read(string key, HistoryLease lease, bool scan = true) =>
            cache.AcquireBlock(key, length, b => b[0] = (byte)key[0], lease, clock: false, scan);
        using var one = new HistoryLease();
        using var two = new HistoryLease();
        var original = Read("first", one);
        Assert.Same(original, Read("first", two));
        one.Dispose();
        using var next = new HistoryLease();
        var other = Read("second", next);
        Assert.NotSame(original, other);
        Assert.Equal((byte)'f', original[0]);
        using var shortRead = new HistoryLease();
        Assert.Same(original, Read("first", shortRead, scan: false));
        two.Dispose();
        shortRead.Dispose();
        next.Dispose();
        for (int i = 0; i < 10; i++)
        {
            using var scan = new HistoryLease();
            Assert.Same(other, Read(i.ToString(), scan));
        }
        using (var again = new HistoryLease())
            Assert.Same(original, Read("first", again, scan: false));
        Assert.Equal(0, cache.Usage.ActiveBytes);
        cache.ReleaseUnused();
        Assert.Equal(0, cache.Usage.ResidentBytes);
    }

    [Fact]
    public void FailedFillDropsItsReservationAndAllowsIndependentRetry()
    {
        var cache = new HistoryCache();
        using var lease = new HistoryLease();
        Assert.Throws<InvalidDataException>(() => cache.AcquireBlock("key", 32,
            _ => throw new InvalidDataException(), lease, clock: false, scan: true));
        Assert.Equal(0, cache.Usage.ActiveBytes);
        Assert.Equal(0, cache.Usage.ResidentBytes);
        Assert.Equal(0, cache.Usage.BlockReads);
        Assert.Equal(7, cache.AcquireBlock("key", 32, b => b[0] = 7, lease, clock: false, scan: true)[0]);
        Assert.Equal(1, cache.Usage.BlockReads);
    }
}
