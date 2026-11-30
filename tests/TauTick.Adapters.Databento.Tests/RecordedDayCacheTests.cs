using DatabentoDotNet.Dbn;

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

    [Theory]
    [InlineData(7, 1)]
    [InlineData(7, -1)]
    [InlineData(8, 1)]
    public async Task AnUndeclaredEndCannotCacheRecordsFromAnotherDate(uint instrument, int otherDay)
    {
        const ulong day = 86_400_000_000_000;
        ulong other = otherDay > 0 ? SyntheticMboFile.Time + day : SyntheticMboFile.Time - day;
        using var file = new SyntheticMboFile();
        file.Row('R', flags: SyntheticMboFile.Snapshot | SyntheticMboFile.Last, eventTime: SyntheticMboFile.Time - day);
        file.Row('T', size: 10, price: 100);
        file.Row('T', size: 7, price: 100, instrument: instrument, receiveTime: other);
        using var stream = new MemoryStream(file.Compress());
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var cache = new RecordedDayCache(dir.FullName);
            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                cache.OpenAsync(stream, "SYN", TestContext.Current.CancellationToken));
            Assert.Contains("single UTC day", error.Message);
            Assert.Contains("record 3", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(dir.EnumerateFiles());
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task FlaggedReceiveTimeOnAnotherContractCannotBoundDefinitionLookup()
    {
        var stop = TestContext.Current.CancellationToken;
        using var source = new SyntheticMboFile();
        source.Row('T', price: 100, size: 2, receiveTime: SyntheticMboFile.Time - 2);
        source.Row('T', price: 110, size: 1, instrument: 8,
            flags: SyntheticMboFile.Last | (byte)FlagSet.BadTsRecv);
        using var input = new MemoryStream(source.Compress());
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var cache = new RecordedDayCache(dir.FullName);
            foreach (var hit in new[] { false, true })
            {
                var (recording, cacheHit) = await cache.OpenRecordingAsync(input, "SYN", stop);
                Assert.Equal(hit, cacheHit);
                Assert.Equal(SyntheticMboFile.Time, recording.LastFileIndexNanoseconds);
                Assert.False(recording.AllRecordsIndexed);
                var window = FuturesContract.RecordingWindow(SyntheticMboFile.Time, null, recording);
                Assert.Equal(DbnTime.ToInstant(SyntheticMboFile.Time - 2), window.Start);
                Assert.Equal(new DateTimeOffset(2023, 11, 15, 0, 0, 0, TimeSpan.Zero), window.End.ToDateTimeOffset());
                var declared = FuturesContract.RecordingWindow(SyntheticMboFile.Time - 2, SyntheticMboFile.Time, recording);
                Assert.Equal(DbnTime.ToInstant(SyntheticMboFile.Time + 1), declared.End);
            }
        }
        finally { dir.Delete(true); }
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
            var stop = TestContext.Current.CancellationToken;
            await cache.OpenAsync(stream, "SYN", stop);
            foreach (uint id in new uint[] { 7, 8 })
            {
                var imported = await cache.OpenAsync(stream, null, stop, id);
                Assert.Equal(id, imported.Day.InstrumentId);
                Assert.False(imported.CacheHit);
                Assert.True((await cache.OpenAsync(stream, null, stop, id)).CacheHit);
            }
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                cache.OpenAsync(stream, null, TestContext.Current.CancellationToken));
        }
        finally { directory.Delete(true); }
    }
}
