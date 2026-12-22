using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TauTick.MarketData;
using TauTick.Replay;
using static TauTick.Adapters.Databento.Tests.SyntheticMboFile;

namespace TauTick.Adapters.Databento.Tests;

public sealed class LocalHistoryTests : IDisposable
{
    private const ulong Origin = 1_699_920_000_000_000_000;
    private const ulong Minute = HistoryProjection.Minute;
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeSeconds((long)(Origin / 1_000_000_000));
    private static readonly TimeSpan M1 = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan S15 = TimeSpan.FromSeconds(15);
    private static readonly HistoryRequest Request = new("SYN", Start, Start.AddMinutes(15));
    private readonly string root = Directory.CreateTempSubdirectory("tau-history-").FullName;
    private string Original => Path.Combine(root, "first.mbo.dbn.zst");
    private string Cache => Path.Combine(root, "cache");
    private readonly List<HistoryProgress> progress = [];

    public void Dispose() => Directory.Delete(root, true);

    private static byte[] Recording(int price = 100)
    {
        using var file = new SyntheticMboFile(Origin);
        file.Row('R', flags: Last | Snapshot, eventTime: Origin);
        file.Row('T', 'B', price: price, size: 2, flags: 0, eventTime: Origin + Minute - 1);
        file.Row('T', 'A', price: 102, size: 3, eventTime: Origin + Minute - 1);
        file.Row('T', price: 104, size: 1, eventTime: Origin + Minute);
        file.Row('N', eventTime: Origin + 3 * Minute);
        file.Row('T', price: 99, size: 7, flags: 0, eventTime: Origin + 1);
        file.Row('F', price: 99, size: 7, eventTime: Origin + 3 * Minute);
        file.Row('N', flags: Last | Gap, instrument: 8, eventTime: Origin + 4 * Minute);
        file.Row('N', eventTime: Origin + 4 * Minute);
        file.Row('N', eventTime: Origin + 5 * Minute);
        file.Row('T', price: 106, size: 1, eventTime: Origin + Minute - 1);
        file.Row('N', eventTime: Origin + 6 * Minute + 1);
        return file.Compress();
    }

    private LocalMarketData Register(byte[]? input = null)
    {
        File.WriteAllBytes(Original, input ?? Recording());
        var library = new LocalMarketData(Cache, progress.Add);
        library.RegisterFolder(root, TestContext.Current.CancellationToken);
        return library;
    }

    [Fact]
    public async Task RegistrationLeavesBoundsUnknownAndNeverDecodesUnselectedBody()
    {
        using var other = new SyntheticMboFile(Origin + HistoryProjection.Day, end: Origin + 2 * HistoryProjection.Day);
        string second = Path.Combine(root, "second.dbn.zst");
        File.WriteAllBytes(second, other.Compress(partialRecord: true));
        var library = Register();
        var headers = library.RegisterFolder(root, TestContext.Current.CancellationToken);
        Assert.Equal(2, headers.Count);
        Assert.Null(headers.Single(x => x.Path == Original).DeclaredEnd);
        Assert.Equal(Origin + 2 * HistoryProjection.Day, headers.Single(x => x.Path == second).DeclaredEnd);
        Assert.All(progress, p => Assert.Equal("register", p.Stage));
        Assert.Empty(Directory.GetFiles(Cache, "*.bin"));
        await library.GetBarsAsync(Request, M1, TestContext.Current.CancellationToken);
        Assert.All(progress.Where(p => p.Stage != "register"), p => Assert.Equal(Original, p.Path));
        Assert.Empty(Directory.GetFiles(Cache, "*.trades.bin"));
    }

    [Fact]
    public async Task EveryCursorAndRollupMatchesTheSessionAcrossBatchSizes()
    {
        var token = TestContext.Current.CancellationToken;
        var library = Register();
        using var input = File.OpenRead(Original);
        using var session = new MarketDataSession(new DatabentoMboReader(input, "SYN"));
        session.RunToEnd();
        for (long cursor = 0; cursor <= session.LastComplete!.Value.Record; cursor++)
        {
            var query = Request with { AsOfRecord = cursor };
            var trades = await library.GetTradesAsync(query, token);
            Assert.Equal(session.ReadTrades(cursor), trades.Rows);
            foreach (int size in new[] { 1, 3, 64 })
                await Compare(trades, library.StreamTradesAsync(query, size, token), size);

            foreach (var width in new[] { S15, M1, 5 * M1, 15 * M1 })
            {
                var actual = await library.GetBarsAsync(query, width, token);
                var expected = session.ReadTimeBars(width, Start, Request.EndUtc, cursor);
                Assert.Equal(expected.AsOf, actual.Source.AsOf);
                Assert.Equal(expected.AsOf, trades.Source.AsOf);
                Assert.Equal(expected.Bars, actual.Rows);
                Assert.Equal(actual.Source.Coverage, trades.Source.Coverage);
                foreach (int size in new[] { 1, 4, 32 })
                    await Compare(actual, library.StreamBarsAsync(query, width, size, token), size);
            }
        }
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            library.GetTradesAsync(Request with { AsOfRecord = 13 }, token));
    }

    private static async Task Compare<T>(HistoryBatch<T> expected, IAsyncEnumerable<HistoryBatch<T>> batches, int size)
    {
        var all = new List<T>();
        int count = 0;
        await foreach (var batch in batches)
        {
            Assert.InRange(batch.Rows.Count, 0, size);
            Assert.Equal(expected.Source.AsOf, batch.Source.AsOf);
            Assert.Equal(expected.Source.Cursor, batch.Source.Cursor);
            Assert.Equal(expected.Source.Coverage, batch.Source.Coverage);
            Assert.Equal(expected.Source.Revision, batch.Source.Revision);
            all.AddRange(batch.Rows);
            count++;
        }
        Assert.True(count >= 1);
        Assert.Equal(expected.Rows, all);
    }

    [Fact]
    public async Task QuarterMinuteEdgesAndCorrectionsMatchReplayInsideAnOpenMinute()
    {
        var token = TestContext.Current.CancellationToken;
        const ulong edge = Origin + 15_000_000_000;
        using var file = new SyntheticMboFile(Origin);
        file.Row('T', price: 100, size: 2, eventTime: edge - 1);
        file.Row('N', eventTime: edge);
        file.Row('T', price: 101, size: 3, flags: 0, eventTime: edge);
        file.Row('F', price: 101, size: 3, eventTime: edge);
        file.Row('T', price: 99, size: 1, eventTime: edge);
        file.Row('T', price: 102, size: 5, flags: 0, eventTime: edge - 1);
        file.Row('N', eventTime: edge + 1);
        var reader = Register(file.Compress());
        var minute = Request with { EndUtc = Start + M1 };
        var parent = await reader.GetBarsAsync(minute, M1, token);
        Assert.False(parent.Rows[0].IsClosed);
        Assert.Null(parent.Rows[0].CorrectionRecord);
        using var input = File.OpenRead(Original);
        using var session = new MarketDataSession(new DatabentoMboReader(input, "SYN"));
        session.RunToEnd();
        var selection = minute with { StartUtc = Start + S15 - TimeSpan.FromTicks(1), EndUtc = Start + S15 + TimeSpan.FromTicks(1) };
        for (long cursor = 0; cursor <= 7; cursor++)
        {
            var query = selection with { AsOf = parent.Source.Cursor with { Record = cursor } };
            var detail = await reader.GetBarsAsync(query, S15, token);
            var expected = session.ReadTimeBars(S15, Start, Start + 2 * S15, cursor);
            Assert.Equal(expected.AsOf, detail.Source.AsOf);
            Assert.Equal(expected.Bars, detail.Rows);
            Assert.Equal(cursor >= 2, detail.Rows[0].IsClosed);
            Assert.Equal(cursor == 7 ? 7 : (long?)null, detail.Rows[0].CorrectionRecord);
            await Compare(detail, reader.StreamBarsAsync(query, S15, 1, token), 1);
        }
        var bars = (await reader.GetBarsAsync(selection, S15, token)).Rows;
        Assert.Equal(new Bar(Start, S15, 100, 102, 100, 102, 7), bars[0].Values);
        Assert.Equal(new Bar(Start + S15, S15, 101, 101, 99, 99, 4), bars[1].Values);
        Assert.Equal(TradeCoverageStatus.Partial, bars[1].Coverage);
        Assert.False(bars[1].IsClosed);
        await Compare(await reader.GetTradesAsync(minute, token), reader.StreamTradesAsync(minute, 1, token), 1);
    }

    [Fact]
    public async Task ColdQuarterQueryPublishesExecutionsOnlyWhenTheFirstPrintBecomesVisible()
    {
        var token = TestContext.Current.CancellationToken;
        var reader = Register();
        var first = Request with { EndUtc = Start + S15, AsOfRecord = 6 };
        var quiet = await reader.GetBarsAsync(first, S15, token);
        Assert.True(Assert.Single(quiet.Rows).IsKnownQuiet);
        Assert.Single(Directory.GetFiles(Cache, "*.clock.bin"));
        Assert.Empty(Directory.GetFiles(Cache, "*.trades.bin"));
        Assert.Empty(Directory.GetFiles(Cache, "*.m1.bin"));
        var corrected = await reader.GetBarsAsync(first with { AsOfRecord = 7 }, S15, token);
        Assert.Equal(7, Assert.Single(corrected.Rows).CorrectionRecord);
        Assert.Single(Directory.GetFiles(Cache, "*.trades.bin"));
        Assert.Empty(Directory.GetFiles(Cache, "*.tmp"));
    }

    [Fact]
    public async Task QuietQuarterAndUnpublishedCorrectionNeedNoOfflineExecutionFile()
    {
        var token = TestContext.Current.CancellationToken;
        var reader = Register();
        var overview = await reader.GetBarsAsync(Request, M1, token);
        var first = Request with { EndUtc = Start + S15, AsOf = overview.Source.Cursor };
        File.Delete(Original);
        var before = first with { AsOf = overview.Source.Cursor with { Record = 6 } };
        var quiet = Assert.Single((await reader.GetBarsAsync(before, S15, token)).Rows);
        Assert.True(quiet.IsKnownQuiet);
        Assert.Equal(0, quiet.Volume);
        Assert.Empty(Directory.GetFiles(Cache, "*.trades.bin"));
        var missing = await Assert.ThrowsAsync<IOException>(() => reader.GetBarsAsync(first, S15, token));
        Assert.Contains(Original, missing.Message);
        Assert.Equal(overview.Rows, (await reader.GetBarsAsync(Request, M1, token)).Rows);
        Assert.DoesNotContain(progress, p => p.Stage == "open-trades");
    }

    [Fact]
    public async Task TradeRangeReconstructsTheCandleWithExchangeTiesAndLateCorrections()
    {
        var token = TestContext.Current.CancellationToken;
        var library = Register();
        foreach (var cursor in new long[] { 3, 6, 7, 11 })
        {
            var query = Request with { EndUtc = Start + M1, AsOfRecord = cursor };
            var trades = await library.GetTradesAsync(query, token);
            var ordered = trades.Rows.Select(t => t.Print).OrderBy(p => p.Position.EventNanoseconds).ToArray();
            Assert.All(ordered, t => Assert.True(t.Position.EventNanoseconds < Origin + Minute));
            var prices = ordered.Select(t => t.PriceNanos / 1_000_000_000m).ToArray();
            var bar = Assert.Single((await library.GetBarsAsync(query, M1, token)).Rows);
            Assert.Equal(new Bar(Start, M1, prices[0], prices.Max(), prices.Min(), prices[^1],
                ordered.Sum(t => (long)t.Quantity)), bar.Values);
        }
        var range = Request with { StartUtc = Start.AddTicks(1), EndUtc = Start.AddMinutes(1).AddTicks(1) };
        Assert.Equal([2L, 3, 4, 11], (await library.GetTradesAsync(range, token)).Rows.Select(t => t.Print.Position.Record));
        Assert.Equal(2, (await library.GetBarsAsync(range, M1, token)).Rows.Count);
        var quiet = Request with { StartUtc = Start.AddMinutes(2), EndUtc = Start.AddMinutes(3) };
        Assert.Empty((await library.GetTradesAsync(quiet, token)).Rows);
        Assert.Empty((await library.GetTradesAsync(quiet with { AsOfRecord = 4 }, token)).Source.Coverage);
        Assert.Equal(new TradeCoverageRange(Origin + 2 * Minute, Origin + 3 * Minute),
            Assert.Single((await library.GetTradesAsync(quiet with { AsOfRecord = 5 }, token)).Source.Coverage));
    }

    [Fact]
    public async Task ReplacingASymbolicLinkTargetInvalidatesCachedCandles()
    {
        var token = TestContext.Current.CancellationToken;
        var target = Path.Combine(root, "recording");
        File.WriteAllBytes(target, Recording());
        try
        {
            File.CreateSymbolicLink(Original, target);
        }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows has not granted symbolic link creation.");
        }
        var library = new LocalMarketData(Cache);
        library.RegisterFolder(root, token);
        var first = await library.GetBarsAsync(Request, M1, token);
        var stamp = File.GetLastWriteTimeUtc(target);
        using var replacement = new SyntheticMboFile(Origin);
        replacement.Row('T', price: 99, size: 5120, eventTime: Origin);
        File.WriteAllBytes(target, replacement.Compress());
        File.SetLastWriteTimeUtc(target, stamp.AddMinutes(1));

        var changed = await new LocalMarketData(Cache).GetBarsAsync(Request, M1, token);
        Assert.False(changed.Source.CacheHit);
        Assert.NotEqual(first.Source.Revision, changed.Source.Revision);
        Assert.Equal(5120, changed.Rows[0].Volume);
        Assert.Equal(0, (await library.GetBarsAsync(Request, M1, token)).Source.OriginalBytesRead);
    }

    [Fact]
    public async Task TimestampReplacementAndInPlaceChangeAreDistinguished()
    {
        var token = TestContext.Current.CancellationToken;
        var library = Register();
        var initial = await library.GetTradesAsync(Request, token);
        var stamp = File.GetLastWriteTimeUtc(Original).AddMinutes(-1);
        File.SetLastWriteTimeUtc(Original, stamp);
        var touched = await library.GetTradesAsync(Request, token);
        Assert.Equal(initial.Rows, touched.Rows);
        Assert.True(touched.Source.CacheHit);
        Assert.True(touched.Source.OriginalBytesRead >= new FileInfo(Original).Length);
        var replacement = Enumerable.Range(101, 200).Select(Recording).First(b => b.Length == new FileInfo(Original).Length);
        File.WriteAllBytes(Original, replacement);
        File.SetLastWriteTimeUtc(Original, stamp);
        var changed = await library.GetTradesAsync(Request, token);
        Assert.True(changed.Source.OriginalBytesRead >= replacement.Length);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(replacement)), changed.Source.Revision);
        Assert.Contains("revision changed", changed.Source.Warning);
        Assert.NotEqual(initial.Source.Revision, changed.Source.Revision);
        Assert.NotEqual(initial.Rows[0], changed.Rows[0]);
        Assert.False(changed.Source.CacheHit);
        var forced = await library.GetTradesAsync(Request with { CheckIntegrity = true }, token);
        Assert.Equal(changed.Rows, forced.Rows);
        Assert.True(forced.Source.OriginalBytesRead >= replacement.Length);
        Assert.True(forced.Source.CacheHit);
        File.WriteAllBytes(Original, Recording(333));
        File.SetLastWriteTimeUtc(Original, stamp.AddMinutes(1));
        var latest = await library.GetTradesAsync(Request, token);
        Assert.Equal(333_000_000_000, latest.Rows[0].Print.PriceNanos);
        Assert.NotEqual(changed.Source.Revision, latest.Source.Revision);
    }

    // Rewrite after the metadata check, just before the worker opens the
    // original. This exercises the independent digest check during decode.
    private LocalMarketData ReplaceOnPrepare(byte[] replacement)
    {
        var stamp = File.GetLastWriteTimeUtc(Original);
        return new LocalMarketData(Cache, update =>
        {
            progress.Add(update);
            if (update.Stage != "prepare") return;
            File.WriteAllBytes(Original, replacement);
            File.SetLastWriteTimeUtc(Original, stamp);
        });
    }

    [Fact]
    public async Task DecodeMismatchForcesFreshProcessToReverifyBeforeServingCachedCandles()
    {
        var token = TestContext.Current.CancellationToken;
        var library = Register();
        var initial = await library.GetBarsAsync(Request, M1, token);
        long length = new FileInfo(Original).Length;
        int price = Enumerable.Range(107, 300).First(p => Recording(p).Length == length);
        var reader = ReplaceOnPrepare(Recording(price));
        var failed = await Assert.ThrowsAsync<InvalidDataException>(() => reader.GetTradesAsync(Request, token));
        Assert.Contains("changed during preparation", failed.Message);

        File.Move(Original, Original + ".away");
        var offline = await new LocalMarketData(Cache).GetBarsAsync(Request, M1, token);
        Assert.Equal(initial.Rows, offline.Rows);
        Assert.Equal(initial.Source.Revision, offline.Source.Revision);
        Assert.Contains("unavailable", offline.Source.Warning);
        File.Move(Original + ".away", Original);

        var (rows, report, _) = await Run("bars", Cache, "SYN", "2023-11-14T00:00Z", "2023-11-14T00:01Z");
        var source = report.GetProperty("source");
        Assert.False(source.GetProperty("CacheHit").GetBoolean());
        Assert.True(source.GetProperty("OriginalBytesRead").GetInt64() >= length);
        Assert.NotEqual(initial.Source.Revision, source.GetProperty("Revision").GetString());
        Assert.Contains("revision changed", source.GetProperty("Warning").GetString());
        var candle = JsonSerializer.Deserialize<JsonElement>(rows).GetProperty("rows")[0];
        Assert.Equal(price, candle.GetProperty("Values").GetProperty("High").GetInt32());
        var trades = await library.GetTradesAsync(Request, token);
        Assert.Equal(price * 1_000_000_000L, trades.Rows[0].Print.PriceNanos);
        Assert.Equal(0, (await library.GetBarsAsync(Request, M1, token)).Source.OriginalBytesRead);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnreadableReplacementHeaderDisablesCleanHits(bool explicitCheck)
    {
        var token = TestContext.Current.CancellationToken;
        var library = Register();
        var initial = await library.GetBarsAsync(Request, M1, token);
        var stamp = File.GetLastWriteTimeUtc(Original);
        byte[] valid = File.ReadAllBytes(Original);
        File.WriteAllBytes(Original, new byte[valid.Length]);
        File.SetLastWriteTimeUtc(Original, stamp);
        if (explicitCheck)
            await Assert.ThrowsAsync<ZstdSharp.ZstdException>(() =>
                library.GetBarsAsync(Request with { CheckIntegrity = true }, M1, token));
        else
            await Assert.ThrowsAsync<ZstdSharp.ZstdException>(() => library.GetTradesAsync(Request, token));
        await Assert.ThrowsAsync<ZstdSharp.ZstdException>(() =>
            new LocalMarketData(Cache).GetBarsAsync(Request, M1, token));

        File.WriteAllBytes(Original, valid);
        File.SetLastWriteTimeUtc(Original, stamp);
        var restored = await library.GetBarsAsync(Request, M1, token);
        Assert.True(restored.Source.OriginalBytesRead >= valid.Length);
        Assert.True(restored.Source.CacheHit);
        Assert.Equal(initial.Rows, restored.Rows);
        Assert.Equal(0, (await library.GetBarsAsync(Request, M1, token)).Source.OriginalBytesRead);
    }

    [Fact]
    public async Task OfflineUsesOnlyVerifiedSeriesAndKeepsDamagedEntriesUnavailable()
    {
        var token = TestContext.Current.CancellationToken;
        var library = Register();
        var first = await library.GetBarsAsync(Request, M1, token);
        File.Delete(Original);
        var offline = await new LocalMarketData(Cache).GetBarsAsync(Request, M1, token);
        Assert.Equal(first.Rows, offline.Rows);
        Assert.Equal(first.Source.VerifiedUtc, offline.Source.VerifiedUtc);
        Assert.Equal(first.Source.Revision, offline.Source.Revision);
        Assert.Contains("unavailable", offline.Source.Warning);
        var missing = await Assert.ThrowsAsync<IOException>(() => library.GetTradesAsync(Request, token));
        Assert.Contains(Original, missing.Message);
        Damage("m1", 32);
        var failed = await Assert.ThrowsAsync<InvalidDataException>(() => library.GetBarsAsync(Request, M1, token));
        Assert.Contains("Repair failed", failed.Message);
        Assert.Contains(Original, failed.Message);
        Assert.Single(progress, p => p.Stage == "repair");
        await Assert.ThrowsAsync<InvalidDataException>(() => library.GetBarsAsync(Request, M1, token));
    }

    [Theory]
    [InlineData("m1")]
    [InlineData("trades")]
    [InlineData("clock")]
    public async Task TemporaryLockDoesNotDisableOfflineReads(string series)
    {
        var token = TestContext.Current.CancellationToken;
        var library = Register();
        async Task<HistorySource> Load(LocalMarketData reader) => series == "trades"
            ? (await reader.GetTradesAsync(Request, token)).Source
            : (await reader.GetBarsAsync(Request, M1, token)).Source;

        var prepared = await Load(library);
        File.Delete(Original);
        var path = Assert.Single(Directory.GetFiles(Cache, $"*.{series}.bin"));
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            await Assert.ThrowsAnyAsync<IOException>(() => Load(library));

        var reopened = await Load(new LocalMarketData(Cache, progress.Add));
        Assert.True(reopened.CacheHit);
        Assert.Equal(prepared.Revision, reopened.Revision);
        Assert.Equal(0, reopened.OriginalBytesRead);
        Assert.Contains("unavailable", reopened.Warning);
        Assert.DoesNotContain(progress, p => p.Stage == "repair");
    }

    [Fact]
    public async Task MissingDerivedFileCanBeRestoredOfflineOrPreparedOnline()
    {
        var token = TestContext.Current.CancellationToken;
        var library = Register();
        var first = await library.GetTradesAsync(Request, token);
        string path = Assert.Single(Directory.GetFiles(Cache, "*.trades.bin"));
        File.Move(Original, Original + ".away");
        File.Move(path, path + ".away");
        var unavailable = await Assert.ThrowsAsync<InvalidDataException>(() => library.GetTradesAsync(Request, token));
        Assert.Contains(Original, unavailable.Message);
        File.Move(path + ".away", path);
        Assert.Equal(first.Rows, (await library.GetTradesAsync(Request, token)).Rows);

        File.Move(Original + ".away", Original);
        File.Delete(path);
        var restored = await library.GetTradesAsync(Request, token);
        Assert.Equal(first.Rows, restored.Rows);
        Assert.False(restored.Source.CacheHit);
        Assert.Contains("Repaired", restored.Source.Warning);
    }

    private void Damage(string series, long offset)
    {
        var path = Assert.Single(Directory.GetFiles(Cache, $"*.{series}.bin"));
        using var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite);
        file.Position = offset < 0 ? file.Length + offset : offset;
        int original = file.ReadByte();
        file.Position--;
        file.WriteByte((byte)(original ^ 1));
    }

    [Theory]
    [InlineData("trades", -40)]
    [InlineData("trades", 32)]
    [InlineData("clock", 0)]
    public async Task OneRepairRestoresIdenticalRows(string series, long offset)
    {
        var token = TestContext.Current.CancellationToken;
        var library = Register();
        var first = await library.GetTradesAsync(Request, token);
        Damage(series, offset);
        var repaired = await library.GetTradesAsync(Request, token);
        Assert.Equal(first.Rows, repaired.Rows);
        Assert.Contains("Repaired", repaired.Source.Warning);
        Assert.Single(progress, p => p.Stage == "repair");
        Assert.Equal(0, (await library.GetTradesAsync(Request, token)).Source.OriginalBytesRead);
    }

    [Fact]
    public async Task CompletedMinutesReadOnlyTheTailAndAnEarlierCursorStillSeesPriorVersions()
    {
        var token = TestContext.Current.CancellationToken;
        using var file = new SyntheticMboFile(Origin);
        for (int i = 0; i < 1536; i++)
            file.Row('T', price: 100 + i, size: 1, eventTime: Origin + (ulong)(i % 2) * Minute);
        file.Row('N', eventTime: Origin + 2 * Minute);
        file.Row('T', price: 99, size: 2, eventTime: Origin + 1);
        var library = Register(file.Compress());
        var full = await library.GetBarsAsync(Request, M1, token);
        var saved = Request with { AsOf = full.Source.Cursor };
        var cached = await new LocalMarketData(Cache).GetBarsAsync(saved, M1, token);
        Assert.Equal(full.Rows, cached.Rows);
        Assert.Equal(0, cached.Source.OriginalBytesRead);
        // 1,535 superseded versions, then two final versions straddling a block edge.
        Assert.Equal(2, Assert.Single(cached.Source.Segments).BlocksRead);
        Assert.Equal(1538, full.Rows[0].CorrectionRecord);
        Assert.Equal(770, full.Rows[0].Volume);
        Assert.DoesNotContain(progress, p => p.Stage == "open-trades");

        using var input = File.OpenRead(Original);
        using var session = new MarketDataSession(new DatabentoMboReader(input, "SYN"));
        session.RunToEnd();
        foreach (var record in new[] { 511, 512, 513, 1536, 1537, 1538 })
        {
            var query = Request with { AsOfRecord = record };
            foreach (var width in new[] { M1, 5 * M1 })
            {
                var snapshot = await library.GetBarsAsync(query, width, token);
                Assert.Equal(session.ReadTimeBars(width, Start, Request.EndUtc, record).Bars, snapshot.Rows);
                await Compare(snapshot, library.StreamBarsAsync(query, width, 3, token), 3);
            }
        }

        // Integrity checks still cover historical versions skipped at the final cursor.
        Damage("m1", 32);
        Assert.Equal(full.Rows, (await library.GetBarsAsync(saved, M1, token)).Rows);
        Assert.DoesNotContain(progress, p => p.Stage == "repair");
        // Old v2 entries have no tail pointer. They may fail after some
        // versions have reached the accumulator, then repair into a new layout.
        UseLegacyMetadata("m1");
        var repaired = await library.GetBarsAsync(saved, M1, token);
        Assert.Equal(full.Rows, repaired.Rows);
        Assert.Single(progress, p => p.Stage == "repair");

        UseLegacyMetadata("m1");
        var legacy = await library.GetBarsAsync(saved, M1, token);
        Assert.Equal(full.Rows, legacy.Rows);
        Assert.Equal(4, Assert.Single(legacy.Source.Segments).BlocksRead);
        Assert.Equal(0, legacy.Source.OriginalBytesRead);
        Damage("m1", -(4 + 4 * 64 + 1));
        var repacked = await library.GetBarsAsync(saved, M1, token);
        Assert.Equal(full.Rows, repacked.Rows);
        Assert.Equal(5, Assert.Single(repacked.Source.Segments).BlocksRead);

        Damage("m1", 32);
        var checkedRead = await library.GetBarsAsync(saved with { CheckIntegrity = true }, M1, token);
        Assert.Equal(full.Rows, checkedRead.Rows);
        Assert.Contains("Repaired", checkedRead.Source.Warning);
    }

    private void UseLegacyMetadata(string series)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(Cache, "history.sqlite"), Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT json_remove(coverage, '$.FirstCorrection15') FROM entries WHERE series='clock'";
        string metadata = series == "m1" ? "null" : (string)command.ExecuteScalar()!;
        command.CommandText = "UPDATE entries SET coverage=$data, coverage_hash=$digest WHERE series=$series";
        command.Parameters.AddWithValue("$series", series);
        command.Parameters.AddWithValue("$data", metadata);
        command.Parameters.AddWithValue("$digest", SHA256.HashData(Encoding.UTF8.GetBytes(metadata)));
        Assert.Equal(1, command.ExecuteNonQuery());
    }

    [Fact]
    public async Task EarlierClockBlockRequiredForCorrectionUsesTheSameRevisionRepair()
    {
        var token = TestContext.Current.CancellationToken;
        using var file = new SyntheticMboFile(Origin);
        file.Row('N', eventTime: Origin + 15_000_000_000);
        file.Row('T', price: 99, size: 2, eventTime: Origin + 1);
        for (int i = 0; i < 4096; i++)
            file.Row('N', eventTime: Origin + Minute);
        var reader = Register(file.Compress());
        var expected = await reader.GetBarsAsync(Request, S15, token);
        Assert.Equal(2, expected.Rows[0].CorrectionRecord);
        Damage("clock", 32);
        progress.Clear();
        var indexed = await new LocalMarketData(Cache, progress.Add).GetBarsAsync(Request, S15, token);
        Assert.Equal(expected.Rows, indexed.Rows);
        Assert.Single(progress, p => p.Stage == "open-clock");
        Assert.DoesNotContain(progress, p => p.Stage == "repair");

        // A v2 clock without the sparse correction index still needs the old block.
        UseLegacyMetadata("clock");
        var actual = await new LocalMarketData(Cache, progress.Add).GetBarsAsync(Request, S15, token);
        Assert.Equal(expected.Rows, actual.Rows);
        Assert.Equal(expected.Source.Cursor, actual.Source.Cursor);
        Assert.Contains("Repaired", actual.Source.Warning);
        Assert.Single(progress, p => p.Stage == "repair");
        File.Delete(Original);
        var cached = await reader.GetBarsAsync(Request, S15, token);
        Assert.Equal(expected.Rows, cached.Rows);
        Assert.Equal(0, cached.Source.OriginalBytesRead);
    }

    [Fact]
    public async Task AWindowSkipsUnrelatedDamagedBlockButFindsLatePrintAndCheckScansAll()
    {
        var token = TestContext.Current.CancellationToken;
        using var file = new SyntheticMboFile(Origin);
        for (int i = 0; i < 1024; i++)
            file.Row('T', price: 101, size: 1, eventTime: Origin + (i < 512 ? 0 : Minute * 10));
        file.Row('T', price: 102, size: 2, eventTime: Origin + Minute);
        file.Row('T', price: 103, size: 1, eventTime: Origin + 11 * Minute);
        var library = Register(file.Compress());
        await library.GetTradesAsync(Request, token);
        Damage("trades", 32);
        var query = Request with { StartUtc = Start + M1, EndUtc = Start + M1 + M1 };
        var result = await library.GetTradesAsync(query, token);
        Assert.Equal(1025, Assert.Single(result.Rows).Print.Position.Record);
        Assert.True(result.Source.CacheHit);
        Assert.Equal(0, result.Source.OriginalBytesRead);
        var repaired = await library.GetTradesAsync(query with { CheckIntegrity = true }, token);
        Assert.Contains("Repaired", repaired.Source.Warning);
    }

    [Fact]
    public async Task RepairAfterLastMatchingRowStillReportsTheFinalDiagnostics()
    {
        var token = TestContext.Current.CancellationToken;
        using var file = new SyntheticMboFile(Origin);
        for (int i = 0; i < 1024; i++)
            file.Row('T', price: 100, size: 1, eventTime: Origin + Minute + (ulong)i);
        // The last block overlaps the minute but contributes no rows.
        file.Row('T', price: 99, size: 1, eventTime: Origin);
        file.Row('T', price: 101, size: 1, eventTime: Origin + 2 * Minute);
        var library = Register(file.Compress());
        var query = Request with { StartUtc = Start + M1, EndUtc = Start.AddMinutes(2) };
        var first = await library.GetTradesAsync(query, token);
        Assert.Equal(1024, first.Rows.Count);
        const int lastByte = -(3 * 64 + 4 + 1);
        Damage("trades", lastByte);
        var snapshot = await library.GetTradesAsync(query, token);
        Assert.Equal(first.Rows, snapshot.Rows);
        Assert.False(snapshot.Source.CacheHit);
        Assert.Equal(new FileInfo(Original).Length, snapshot.Source.OriginalBytesRead);
        Assert.Contains("Repaired", snapshot.Source.Warning);

        Damage("trades", lastByte);
        var seen = new List<PublishedTrade>();
        HistorySource? final = null;
        await foreach (var batch in library.StreamTradesAsync(query, 256, token))
        {
            seen.AddRange(batch.Rows);
            final = batch.Source;
        }
        Assert.Equal(first.Rows, seen);
        Assert.Equal(snapshot.Source.OriginalBytesRead, final!.OriginalBytesRead);
        Assert.False(final.CacheHit);
        Assert.Contains("Repaired", final.Warning);

        Damage("trades", lastByte);
        var (_, report, _) = await Run("trades", Cache, "SYN", "2023-11-14T00:01Z", "2023-11-14T00:02Z", "--summary");
        var source = report.GetProperty("source");
        Assert.Equal(1024, report.GetProperty("count").GetInt32());
        Assert.False(source.GetProperty("CacheHit").GetBoolean());
        Assert.Equal(snapshot.Source.OriginalBytesRead, source.GetProperty("OriginalBytesRead").GetInt64());
        Assert.Contains("Repaired", source.GetProperty("Warning").GetString());
    }

    [Fact]
    public async Task RepairAfterTheFirstBatchDoesNotDuplicateRows()
    {
        var token = TestContext.Current.CancellationToken;
        using var file = new SyntheticMboFile(Origin);
        for (int i = 0; i < 600; i++)
            file.Row('T', price: 99, size: 2, eventTime: Origin + (ulong)i);
        var library = Register(file.Compress());
        var first = await library.GetTradesAsync(Request, token);
        Damage("trades", -(2 * 64 + 4 + 1)); // Last compressed byte before two index entries and count.
        var seen = new List<PublishedTrade>();
        await foreach (var batch in library.StreamTradesAsync(Request, 117, token))
            seen.AddRange(batch.Rows);
        Assert.Equal(first.Rows, seen);
        Assert.Single(progress, p => p.Stage == "repair");
    }

    [Fact]
    public async Task RepairRefusesNewBytesEvenIfTheirTimestampAndSizeMatch()
    {
        var token = TestContext.Current.CancellationToken;
        var library = Register();
        var original = await library.GetTradesAsync(Request, token);
        Damage("trades", 32);
        var replacement = Enumerable.Range(101, 200).Select(Recording).First(b => b.Length == new FileInfo(Original).Length);
        var reader = ReplaceOnPrepare(replacement);
        var failed = await Assert.ThrowsAsync<InvalidDataException>(() => reader.GetTradesAsync(Request, token));
        Assert.Contains(original.Source.Revision, failed.Message);
        Assert.Single(progress, p => p.Stage == "repair");
    }

    [Fact]
    public async Task AutomaticUsesStableTieAndExplicitSelectionKeepsItsOwnTrades()
    {
        var token = TestContext.Current.CancellationToken;
        string other = Path.Combine(root, "other.dbn.zst");
        File.WriteAllBytes(other, Recording(110));
        var library = Register();
        var automatic = await library.GetTradesAsync(Request, token);
        Assert.Equal(Original, automatic.Source.Path);
        Assert.Contains("Automatic trades", Assert.Single(automatic.Source.Segments).SelectionReason);
        Assert.All(progress.Where(p => p.Stage != "register"), p => Assert.Equal(Original, p.Path));
        var trades = await library.GetTradesAsync(Request with { SourcePath = other }, token);
        Assert.Equal(110_000_000_000, trades.Rows[0].Print.PriceNanos);
        Assert.Equal(100_000_000_000, automatic.Rows[0].Print.PriceNanos);
        Assert.Equal(automatic.Rows, (await library.GetTradesAsync(Request, token)).Rows);
    }

    [Fact]
    public async Task CancellationDiscardsStagingAndRetryWorks()
    {
        using var stop = new CancellationTokenSource();
        Register();
        var library = new LocalMarketData(Cache, p =>
        {
            if (p.Stage == "validate-m1")
                stop.Cancel();
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => library.GetBarsAsync(Request, M1, stop.Token));
        Assert.Empty(Directory.GetFiles(Cache, "*.tmp"));
        Assert.Empty(Directory.GetFiles(Cache, "*.bin"));
        var result = await new LocalMarketData(Cache).GetBarsAsync(Request, M1, TestContext.Current.CancellationToken);
        Assert.False(result.Source.CacheHit);
    }

    [Fact]
    public async Task DecodeMustMatchTheVerifiedRevision()
    {
        Register();
        var library = new LocalMarketData(Cache, p =>
        {
            if (p.Stage == "prepare")
                File.WriteAllBytes(Original, Recording(200));
        });
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            library.GetTradesAsync(Request, TestContext.Current.CancellationToken));
        Assert.Contains("changed during preparation", error.Message);
        Assert.Empty(Directory.GetFiles(Cache, "*.bin"));
    }

    [Fact]
    public async Task FreshProcessReadsOnlyOverlappingExecutionBlocksForSecondsAndNoneForMinutes()
    {
        const ulong edge = Origin + 15_000_000_000;
        using var file = new SyntheticMboFile(Origin);
        for (int i = 0; i < 1023; i++)
            file.Row('T', price: 90, size: 1, eventTime: Origin);
        // The tied trades straddle a 512-print block boundary and publish together.
        file.Row('T', price: 101, size: 3, flags: 0, eventTime: edge);
        file.Row('T', price: 99, size: 1, eventTime: edge);
        for (int i = 0; i < 1023; i++)
            file.Row('T', price: 110, size: 1, eventTime: Origin + Minute);
        Register(file.Compress());
        string[] window = ["bars", Cache, "SYN", "2023-11-14T00:00:15Z", "2023-11-14T00:00:30Z"];
        var overview = await HistoryCli.Run(window);
        string cursor = overview.Report.GetProperty("source").GetProperty("Cursor").GetRawText();
        string[] detail = [.. window, "--seconds", "15", "--cursor", cursor];
        var cold = await HistoryCli.Run(detail);
        Damage("trades", 32); // Non-overlapping first block must not be read.
        var warm = await HistoryCli.Run(detail);
        Assert.Equal(cold.Rows, warm.Rows);
        var source = warm.Report.GetProperty("source");
        Assert.Equal(cursor, source.GetProperty("Cursor").GetRawText());
        Assert.Equal(0, source.GetProperty("OriginalBytesRead").GetInt64());
        Assert.Equal(2, source.GetProperty("Segments")[0].GetProperty("BlocksRead").GetInt32());
        Assert.DoesNotContain("open-m1", warm.Log);
        var values = JsonSerializer.Deserialize<JsonElement>(warm.Rows).GetProperty("rows")[0].GetProperty("Values");
        Assert.Equal("00:00:15", values.GetProperty("Interval").GetString());
        Assert.Equal(101, values.GetProperty("Open").GetInt32());
        Assert.Equal(99, values.GetProperty("Close").GetInt32());
        Assert.Equal(4, values.GetProperty("Volume").GetInt64());
        var minute = await HistoryCli.Run([.. window, "--minutes", "15"]);
        Assert.DoesNotContain("open-trades", minute.Log);
        var row = JsonSerializer.Deserialize<JsonElement>(minute.Rows).GetProperty("rows")[0];
        Assert.Equal("00:15:00", row.GetProperty("Interval").GetString());
        Assert.Equal(2050, row.GetProperty("Volume").GetInt64());
    }

    [Theory]
    [InlineData("bars", "--seconds", "30")]
    [InlineData("bars", "--minutes", "1", "--seconds", "15")]
    [InlineData("bars", "--seconds", "15", "--minutes", "1")]
    [InlineData("trades", "--seconds", "15")]
    public async Task CliRejectsAmbiguousOrUnsupportedIntervals(string series, params string[] options)
    {
        var result = await HistoryCli.Execute([series, Cache, "SYN", "2023-11-14T00:00Z", "2023-11-14T00:01Z", .. options]);
        Assert.Equal(1, result.Code);
        Assert.Contains("--seconds 15", result.Log);
    }

    [Fact]
    public async Task SeparateProcessesReuseBothSeriesWithoutReadingOriginalOrOpeningTradesForBars()
    {
        File.WriteAllBytes(Original, Recording());
        await Run("register", Cache, root);
        foreach (string series in new[] { "bars", "trades" })
            await Run(series, Cache, "SYN", "2023-11-14T00:00Z", "2023-11-14T00:01Z");
        foreach (string series in new[] { "bars", "trades" })
        {
            string[] args = [series, Cache, "SYN", "2023-11-14T00:00Z", "2023-11-14T00:01Z"];
            var (rows, report, log) = await Run(args);
            Assert.Equal(firstRows[series], rows);
            Assert.Equal(series == "bars" ? 1 : 4, report.GetProperty("count").GetInt32());
            Assert.Equal(0, report.GetProperty("source").GetProperty("OriginalBytesRead").GetInt64());
            Assert.True(report.GetProperty("source").GetProperty("CacheHit").GetBoolean());
            Assert.DoesNotContain("verify ", log);
            if (series == "bars")
                Assert.DoesNotContain("open-trades", log);
        }
    }

    private readonly Dictionary<string, string> firstRows = [];

    private async Task<(string Rows, JsonElement Report, string Log)> Run(params string[] args)
    {
        var result = await HistoryCli.Run(args);
        firstRows.TryAdd(args[0], result.Rows);
        return result;
    }
}

internal static class HistoryCli
{
    internal static async Task<(string Rows, JsonElement Report, string Log)> Run(params string[] args)
    {
        var (code, output, log) = await Execute(args);
        Assert.True(code == 0, log);
        var lines = output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        string rows = string.Join('\n', lines[..^1]);
        return (rows, JsonSerializer.Deserialize<JsonElement>(lines[^1]), log);
    }

    internal static async Task<(int Code, string Output, string Log)> Execute(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(typeof(ReplayCommand).Assembly.Location);
        start.ArgumentList.Add("history");
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var token = TestContext.Current.CancellationToken;
        var stdout = process.StandardOutput.ReadToEndAsync(token);
        var stderr = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        return (process.ExitCode, await stdout, await stderr);
    }
}
