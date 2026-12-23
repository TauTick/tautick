using DatabentoDotNet.Dbn;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento.Tests;

public sealed class RecordedDayCacheTests
{
    [Fact]
    public async Task InitialChannelNoticeInvalidatesVersionEightReplayBoundaries()
    {
        const ulong start = 1_699_920_000_000_000_000;
        var stop = TestContext.Current.CancellationToken;
        using var fixture = new SyntheticMboFile(start);
        fixture.Row('N', flags: SyntheticMboFile.Gap | SyntheticMboFile.Last, instrument: 8,
            eventTime: start + HistoryProjection.Minute, receiveTime: start + HistoryProjection.Minute);
        fixture.Row('R', eventTime: start + 1, receiveTime: start + HistoryProjection.Minute + 1);
        fixture.Row('T', 'B', price: 99, size: 2, eventTime: start + 2, receiveTime: start + HistoryProjection.Minute + 2);
        using var input = new MemoryStream(fixture.Compress());
        var revision = await RecordedDayCache.IdentifyAsync(input, stop);
        using var source = new DatabentoMboReader(input, "SYN");
        var previous = new List<OrderBookUpdate>();
        while (source.TryRead(out var update))
            if (update.Action != OrderAction.GapNotice) previous.Add(update);
        var legacy = RecordedDay.Import(new InMemoryOrderBookSource("SYN", 7, previous), source.DayStartUtc, revision, stop);
        Assert.Equal(3, legacy.BoundaryRecords[4]);
        Assert.False(ChartTimeframe.M1.Project(legacy)[0].IsClosed);
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string key = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("SYN"u8));
            string oldPath = Path.Combine(directory.FullName, $"v8-{revision}-{key}.json");
            var old = new CachedRecording(legacy, source.LastFileIndexNanoseconds)
            {
                FirstSelectedEventNanoseconds = source.FirstSelectedEventNanoseconds,
                LastSelectedEventNanoseconds = source.LastSelectedEventNanoseconds
            };
            await File.WriteAllTextAsync(oldPath, System.Text.Json.JsonSerializer.Serialize(old), stop);
            foreach (bool expectedHit in new[] { false, true })
            {
                var (day, hit) = await new RecordedDayCache(directory.FullName).OpenAsync(input, "SYN", stop);
                Assert.Equal(expectedHit, hit);
                Assert.Equal(0, day.BoundaryRecords[4]);
                Assert.Equal(2, day.ClosingRecords[4]);
                var first = ChartTimeframe.M1.Project(day)[0];
                Assert.True(first.IsClosed);
                Assert.Equal(3, first.CorrectionRecord);
            }
            Assert.True(File.Exists(oldPath));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task ChangedBytesBetweenIdentificationAndDecodeCannotPublishUnderTheOldRevision()
    {
        using var first = new SyntheticMboFile(singleContract: true);
        using var second = new SyntheticMboFile(singleContract: true);
        first.Row('T', price: 99, size: 2);
        second.Row('T', price: 100, size: 3);
        using var input = new ReplaceOnRewind(second.Compress());
        input.Write(first.Compress());
        input.Seek(0, SeekOrigin.Begin);
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var cache = new RecordedDayCache(directory.FullName);
            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                cache.OpenAsync(input, "SYN", TestContext.Current.CancellationToken));
            Assert.Contains("changed", error.Message);
            Assert.Empty(directory.GetFiles());
        }
        finally { directory.Delete(true); }
    }

    private sealed class ReplaceOnRewind(byte[] replacement) : MemoryStream
    {
        public override long Position
        {
            get => base.Position;
            set
            {
                if (value == 0 && base.Position == Length)
                {
                    SetLength(0);
                    Write(replacement);
                }
                base.Position = value;
            }
        }
    }

    [Fact]
    public async Task CachedContractActivityExcludesSnapshotsAndAnotherInstrumentsGapWithoutChangingCoverage()
    {
        const ulong time = SyntheticMboFile.Time;
        using var file = new SyntheticMboFile();
        file.Row('R', flags: SyntheticMboFile.Snapshot | SyntheticMboFile.Last, eventTime: time - 500);
        file.Row('T', price: 99, size: 2, eventTime: time - 30);
        file.Row('N', instrument: 8, flags: SyntheticMboFile.Gap | SyntheticMboFile.Last, eventTime: time - 5);
        file.Row('T', price: 101, size: 1, eventTime: time - 10, flags: 0);
        file.Row('N', eventTime: time - 40);
        using var input = new MemoryStream(file.Compress());
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var cache = new RecordedDayCache(directory.FullName);
            foreach (bool expectedHit in new[] { false, true })
            {
                var (recording, hit) = await cache.OpenRecordingAsync(input, "SYN", TestContext.Current.CancellationToken);
                Assert.Equal(expectedHit, hit);
                Assert.Equal(time - 40, recording.FirstSelectedEventNanoseconds);
                Assert.Equal(time - 10, recording.LastSelectedEventNanoseconds);
                Assert.Equal(time - 5, recording.Day.ExchangeWatermark);
                Assert.Equal(time, recording.LastFileIndexNanoseconds);
            }
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task EarlierCacheIsRetainedAndRebuiltWithTheEventThatClosesEachParent()
    {
        const ulong start = 1_699_920_000_000_000_000;
        const ulong minute = 60_000_000_000;
        using var fixture = new SyntheticMboFile(start, singleContract: true);
        fixture.Row('T', 'B', price: 99, size: 1, eventTime: start);
        fixture.Row('N', eventTime: start + 2 * minute);
        fixture.Row('T', 'A', price: 100, size: 2, flags: 0, eventTime: start);
        fixture.Row('N', eventTime: start + 240 * minute);
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var input = new MemoryStream(fixture.Compress());
            var stop = TestContext.Current.CancellationToken;
            var revision = await RecordedDayCache.IdentifyAsync(input, stop);
            // V6 had the preceding boundary positions, but no crossing position for H4.
            string oldPath = Path.Combine(directory.FullName, $"v6-{revision}-single.json");
            var cache = new RecordedDayCache(directory.FullName);
            await cache.OpenAsync(input, null, stop);
            var current = Assert.Single(directory.GetFiles());
            var prior = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(current.FullName, stop))!;
            prior["Day"]!.AsObject().Remove("ClosingRecords");
            await File.WriteAllTextAsync(oldPath, prior.ToJsonString(), stop);
            current.Delete();
            foreach (bool expectedHit in new[] { false, true })
            {
                var (day, hit) = await cache.OpenAsync(input, null, stop);
                Assert.Equal(expectedHit, hit);
                Assert.Equal(4, ChartTimeframe.M1.Project(day)[0].CorrectionRecord);
                var h4 = ChartTimeframe.H4.Project(day)[0];
                Assert.True(h4.IsClosed);
                Assert.Null(h4.CorrectionRecord);
                Assert.Equal(3, h4.Volume);
            }
            Assert.True(File.Exists(oldPath));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task FreshAndCachedDayMatchEverySlotAndReplayBoundaryOfSequentialReplay()
    {
        const ulong midnight = 1_699_920_000_000_000_000; // 2023-11-14 UTC
        const ulong second = 1_000_000_000;
        using var file = new SyntheticMboFile(midnight);
        file.Row('R', flags: SyntheticMboFile.Last | SyntheticMboFile.Snapshot, eventTime: midnight + 3600 * second);
        file.Row('T', price: 100, size: 2, eventTime: midnight + 15 * second - 1);
        file.Row('T', price: 101, size: 3, flags: 0, eventTime: midnight + 15 * second);
        file.Row('F', price: 101, size: 1, flags: 0, eventTime: midnight + 15 * second);
        file.Row('F', price: 101, size: 2, eventTime: midnight + 15 * second);
        file.Row('T', price: 99, size: 1, eventTime: midnight + 15 * second);
        file.Row('N', eventTime: midnight + 60 * second);
        file.Row('N', instrument: 8, flags: SyntheticMboFile.Last | SyntheticMboFile.Gap, eventTime: midnight + 90 * second);
        file.Row('T', price: 97, size: 1, eventTime: midnight + 9 * second);
        file.Row('N', eventTime: midnight + 121 * second);
        file.Row('N', eventTime: midnight + 300 * second);
        file.Row('T', price: 102, size: 4, flags: 0, eventTime: midnight + 15 * second);
        file.Row('N', eventTime: midnight + 305 * second);
        file.Row('R', eventTime: midnight + 310 * second);
        file.Row('T', price: 98, size: 1, eventTime: midnight - second);
        file.Row('N', eventTime: midnight + 86_400 * second);
        file.Row('T', price: 105, size: 1, eventTime: midnight + 86_399 * second);
        // A trailing channel notice is neither a completed event nor a truncated one.
        file.Row('N', instrument: 8, flags: SyntheticMboFile.Last | SyntheticMboFile.Gap, eventTime: midnight + 86_401 * second);

        using var input = new MemoryStream(file.Compress());
        var reader = new DatabentoMboReader(input, "SYN", bufferRecords: 1);
        var start = reader.DayStartUtc;
        using var replay = new MarketDataSession(reader);
        var completed = new List<(long Record, ulong? Watermark)>();
        while (replay.Step())
        {
            long record = replay.LastComplete!.Value.Record;
            completed.Add((record, replay.ExchangeWatermark));
            if (record == 11) Assert.Equal(DepthStatus.Gap, replay.Status);
            if (record == 14) Assert.Equal(DepthStatus.Available, replay.Status);
        }
        var bars = replay.ReadTimeBars(RecordedDay.Width, start, start.AddDays(1)).Bars;
        var m5 = replay.ReadTimeBars(FiveMinuteBars.Width, start, start.AddDays(1)).Bars;
        var boundaries = Enumerable.Range(0, RecordedDay.IntervalCount + 1).Select(i =>
            completed.TakeWhile(e => e.Watermark is null || e.Watermark < midnight + (ulong)i * 15 * second)
                .LastOrDefault().Record).ToArray();

        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var cache = new RecordedDayCache(directory.FullName);
            foreach (bool expectedHit in new[] { false, true })
            {
                var (day, hit) = await cache.OpenAsync(input, "SYN", TestContext.Current.CancellationToken);
                Assert.Equal(expectedHit, hit);
                Assert.Equal((replay.Symbol, replay.InstrumentId, start), (day.Symbol, day.InstrumentId, day.StartUtc));
                Assert.Equal(replay.ExchangeWatermark, day.ExchangeWatermark);
                Assert.Equal(bars, day.Bars);
                Assert.Equal(boundaries, day.BoundaryRecords);
                Assert.Equal(m5.Select(bar => bar.CorrectionRecord), day.FiveMinuteCorrections);
                Assert.Equal(8, day.Bars[1].Volume); // Three prints at 15s, including the late event.
                Assert.Equal(13, day.Bars[1].CorrectionRecord);
                Assert.Equal(13, day.FiveMinuteCorrections[0]);
                Assert.Null(day.Bars[4].Volume);
                Assert.Equal(TradeCoverageStatus.Partial, day.Bars[8].Coverage);
                Assert.True(day.Bars[9].IsKnownQuiet); // Coverage resumes while depth is still unavailable.

                input.Position = 0;
                var minutes = day.PrepareFootprints(new DatabentoMboReader(input, "SYN"), day.Revision, TestContext.Current.CancellationToken);
                foreach (var timeframe in ChartTimeframes.Choices)
                {
                    var width = timeframe.Width();
                    var direct = replay.ReadTimeBars(width, start, start.AddDays(1));
                    var projected = timeframe.Project(day);
                    var detail = minutes.Rollup(timeframe, TestContext.Current.CancellationToken);
                    Assert.Equal(direct.Bars, projected);
                    Assert.Equal(direct.AsOf, detail.AsOf);
                    Assert.Equal(day.Revision, detail.Revision);
                    foreach (var bar in projected)
                    {
                        var rows = detail.At(bar.StartUtc).Rows;
                        if (bar.Values is null) Assert.Empty(rows);
                        else Assert.Equal(replay.ReadFootprint(width, bar.StartUtc).Levels, rows);
                    }
                }

                var range = day.SelectRange(start.AddSeconds(15), start.AddSeconds(60));
                Assert.Equal((2L, 6L), (range.BeforeRecord, range.ThroughRecord));
                input.Position = 0;
                using var session = MarketDataSession.ForCursorInspection(new DatabentoMboReader(input, "SYN"));
                var selected = new IntervalReplay(session, range, TestContext.Current.CancellationToken);
                Assert.Equal(boundaries[1], session.LastComplete?.Record);
                while (!selected.Ended) selected.Step();
                Assert.Equal(boundaries[4], session.LastComplete?.Record);
            }
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task ChannelNoticeInsideUnfinishedEventCannotPublishACacheEntry()
    {
        using var file = new SyntheticMboFile();
        file.Row('R');
        file.Row('T', price: 100, size: 1, flags: 0);
        file.Row('N', instrument: 8, flags: SyntheticMboFile.Last | SyntheticMboFile.Gap);
        using var input = new MemoryStream(file.Compress());
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                new RecordedDayCache(directory.FullName).OpenAsync(input, "SYN", TestContext.Current.CancellationToken));
            Assert.Contains("unfinished event at record 3", error.Message);
            Assert.Empty(directory.EnumerateFiles());
        }
        finally { directory.Delete(true); }
    }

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
