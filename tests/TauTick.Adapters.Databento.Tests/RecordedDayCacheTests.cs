namespace TauTick.Adapters.Databento.Tests;

public sealed class RecordedDayCacheTests
{
    [Theory]
    [InlineData("SYN", null)]
    [InlineData(null, "SYN")]
    public async Task SingleContractHasOneCacheEntryWithOrWithoutExplicitSymbol(string? first, string? second)
    {
        using var source = new SyntheticMboFile(singleContract: true);
        source.Row('T', price: 100, size: 3);
        using var stream = new MemoryStream(source.Compress());
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var cache = new RecordedDayCache(directory.FullName);
            var imported = await cache.OpenAsync(stream, first, TestContext.Current.CancellationToken);
            var reopened = await cache.OpenAsync(stream, second, TestContext.Current.CancellationToken);
            Assert.False(imported.CacheHit);
            Assert.True(reopened.CacheHit);
            Assert.Equal(imported.Day.Bars, reopened.Day.Bars);
            Assert.Single(directory.EnumerateFiles());
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                cache.OpenAsync(stream, "OTHER", TestContext.Current.CancellationToken));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task CachedNamedContractCannotSatisfyAnAmbiguousBlankRequest()
    {
        using var source = new SyntheticMboFile();
        using var stream = new MemoryStream(source.Compress());
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var cache = new RecordedDayCache(directory.FullName);
            await cache.OpenAsync(stream, "SYN", TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                cache.OpenAsync(stream, null, TestContext.Current.CancellationToken));
        }
        finally { directory.Delete(true); }
    }
}
