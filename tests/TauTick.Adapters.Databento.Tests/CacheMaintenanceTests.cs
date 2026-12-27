using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento.Tests;

public sealed partial class CacheMaintenanceTests : IDisposable
{
    private const string Symbol = "ESZ2023";
    private const ulong Edge = 1_699_920_000_000_000_000;
    private static readonly DateTimeOffset Midnight = DateTimeOffset.FromUnixTimeSeconds((long)(Edge / 1_000_000_000));
    private static readonly TimeSpan M1 = TimeSpan.FromMinutes(1);
    private static readonly HistoryRequest Range = new(Symbol, Midnight - M1, Midnight + M1);
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("tau-maintenance-");
    private readonly string a, b, first, second, cache;
    private readonly LocalMarketData library;
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public CacheMaintenanceTests()
    {
        a = root.CreateSubdirectory("one").FullName;
        b = root.CreateSubdirectory("two").FullName;
        first = Path.Combine(a, "first.dbn.zst");
        second = Path.Combine(b, "second.dbn.zst");
        cache = Path.Combine(root.FullName, "cache");
        library = new(cache);
        using var day = new SyntheticMboFile(Edge - HistoryProjection.Day, true, symbol: Symbol);
        day.Row('T', price: 100, size: 4, eventTime: Edge - 1, receiveTime: Edge - 1);
        File.WriteAllBytes(first, day.Compress());
        WriteSecond(3);
        library.AddFolder(a, Stop);
        library.AddFolder(b, Stop);
    }

    private void WriteSecond(uint size, bool differentHeader = false, bool truncated = false)
    {
        using var day = new SyntheticMboFile(Edge, true, end: differentHeader ? Edge + HistoryProjection.Minute : null, symbol: Symbol);
        day.Row('N', eventTime: Edge, receiveTime: Edge);
        day.Row('T', price: 101, size: size, eventTime: Edge - 1, receiveTime: Edge + 1);
        day.Row('T', price: 102, size: 1, eventTime: Edge, receiveTime: Edge + 2);
        File.WriteAllBytes(second, day.Compress(partialRecord: truncated));
    }

    public void Dispose() => root.Delete(true);
    private string Target(CacheItem item) => Path.Combine(cache, item.Name);

    // On the base revision, a header change retired the digest and header
    // without a per-path timestamp. Recreate that exact catalog shape.
    private void UsePreviousCatalog()
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(cache, "history.sqlite"), Pooling = false
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DROP TABLE recording_revisions; DROP TABLE cleared_entries; DROP TABLE staging; DROP TABLE replacing";
        command.ExecuteNonQuery();
    }

    // The old writer registered a successful hash and header before decoding,
    // then invalidated the stamp on failure. Only the digest of A survived in
    // previous_recordings, alongside the failed current verification of B.
    private Verification MigrateFailedImport(bool differentHeader)
    {
        using var malformed = new SyntheticMboFile(Edge, true, end: differentHeader ? Edge + HistoryProjection.Minute : null,
            symbol: Symbol);
        for (ulong i = 0; i < 5; i++)
            malformed.Row('T', price: 250, size: 2, eventTime: Edge + i, receiveTime: Edge + i);
        File.WriteAllBytes(second, malformed.Compress(partialRecord: true));
        using (var catalog = new HistoryCatalog(cache))
        {
            long observation = catalog.BeginObservation();
            var (header, stamp, _) = catalog.ScanHeader(second, observation, Stop);
            string revision = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(second)));
            catalog.Register(header, Verification.FromHash(stamp, revision, observation));
            catalog.RequireReverification(second, catalog.BeginObservation(), revision);
        }
        UsePreviousCatalog();
        using var upgraded = new HistoryCatalog(cache);
        return upgraded.RegisteredVerification(second)!;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectedSavedChartCannotReinstateAnInvalidatedFailedImport(bool differentHeader)
    {
        var bars = await library.GetBarsAsync(SecondDay, M1, Stop);
        var saved = File.ReadAllBytes(second);
        string revision = Convert.ToHexString(SHA256.HashData(saved));
        var failed = MigrateFailedImport(differentHeader);
        Assert.Null(failed.Stamp);
        var preview = library.PreviewCache(b, cancellation: Stop);
        var files = preview.Items.ToDictionary(Target, i => FileSnapshot.Read(Target(i)));
        var check = library.ManageCache(preview, CacheAction.CheckIntegrity, Stop);
        Assert.Contains("Truncated MBO record 6", Assert.Single(check, r => r.Outcome == CacheOutcome.Unreadable).Detail);

        var restart = new LocalMarketData(cache);
        var header = restart.ChartHeader(second, Stop);
        var error = Assert.Throws<InvalidDataException>(() =>
            restart.ReadChartHistory(Assert.Single(header.Contracts), [new(header, revision, saved.Length)], Stop));
        Assert.Contains("Recording changed", error.Message);
        var list = (await HistoryCli.Run("list", cache, Symbol)).Report;
        var current = list.EnumerateArray().Single(r => r.GetProperty("Path").GetString() == second);
        Assert.Equal("Changed", current.GetProperty("Availability").GetString());
        Assert.Equal(failed.VerifiedUtc, current.GetProperty("VerifiedUtc").GetDateTimeOffset());
        Assert.False(current.GetProperty("MinutesCached").GetBoolean());
        foreach (var (path, stamp) in files) Assert.Equal(stamp, FileSnapshot.Read(path));

        File.WriteAllBytes(second, saved);
        restart.RescanFolders(Stop);
        var recovered = new LocalMarketData(cache).PreviewCache(b, cancellation: Stop);
        Assert.Equal(revision, Assert.Single(recovered.Recordings).Revision);
        var results = restart.ManageCache(recovered, CacheAction.Rebuild, Stop);
        Assert.Equal(2, results.Count(r => r.Outcome == CacheOutcome.Rebuilt));
        var warm = await new LocalMarketData(cache).GetBarsAsync(SecondDay, M1, Stop);
        Assert.Equal(bars.Rows, warm.Rows);
        Assert.Equal(0, warm.Source.OriginalBytesRead);
    }

    [Fact]
    public async Task FailedImportCannotChooseBetweenTwoOlderRevisions()
    {
        await library.GetBarsAsync(SecondDay, M1, Stop);
        WriteSecond(9);
        await library.GetBarsAsync(SecondDay, M1, Stop);
        MigrateFailedImport(differentHeader: true);
        Assert.Contains(library.ManageCache(library.PreviewCache(b, cancellation: Stop), CacheAction.CheckIntegrity, Stop),
            r => r.Outcome == CacheOutcome.Unreadable);
        WriteSecond(3);
        library.RescanFolders(Stop);
        var recovered = library.PreviewCache(b, cancellation: Stop);
        Assert.True(Assert.Single(recovered.Recordings).AmbiguousHistory);
        var results = library.ManageCache(recovered, CacheAction.Rebuild, Stop);
        Assert.Contains(results, r => r.Outcome == CacheOutcome.Changed);
        Assert.DoesNotContain(results, r => r.Outcome == CacheOutcome.Rebuilt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpgradeUsesTheSolePriorDigestWithoutInventingItsTime(bool restore)
    {
        await library.GetBarsAsync(Range, M1, Stop);
        var original = Assert.Single(library.PreviewCache(b, cancellation: Stop).Recordings);
        WriteSecond(9, differentHeader: true);
        library.RescanFolders(Stop);
        UsePreviousCatalog();
        var db = Path.Combine(cache, "history.sqlite");
        var before = File.ReadAllBytes(db);
        var restart = new LocalMarketData(cache);
        var preview = restart.PreviewCache(b, cancellation: Stop);
        Assert.Equal(before, File.ReadAllBytes(db));
        var prior = Assert.Single(preview.Recordings);
        Assert.Equal(original.Revision, prior.Revision);
        Assert.Null(prior.VerifiedUtc);
        Assert.False(prior.AmbiguousHistory);
        var check = restart.ManageCache(preview, CacheAction.CheckIntegrity, Stop);
        Assert.Contains(check, r => r.Item == null && r.Outcome == CacheOutcome.Changed);
        restart.RescanFolders(Stop);
        var migrated = new LocalMarketData(cache).PreviewCache(b, cancellation: Stop);
        Assert.Equal(prior, Assert.Single(migrated.Recordings));
        Assert.Equal(2, restart.ManageCache(migrated, CacheAction.Rebuild, Stop).Count(r => r.Outcome == CacheOutcome.Skipped));
        if (restore)
        {
            WriteSecond(3);
            restart.RescanFolders(Stop);
            var ready = restart.PreviewCache(b, cancellation: Stop);
            Assert.Equal(2, restart.ManageCache(ready, CacheAction.Rebuild, Stop).Count(r => r.Outcome == CacheOutcome.Rebuilt));
        }
        else Assert.Equal(13, (await restart.GetBarsAsync(Range, M1, Stop)).Rows[0].Volume);
        var accepted = Assert.Single(new LocalMarketData(cache).PreviewCache(b, cancellation: Stop).Recordings);
        Assert.Equal(restore, prior.Revision == accepted.Revision);
        Assert.NotNull(accepted.VerifiedUtc);
    }

    [Fact]
    public async Task UpgradeWithSeveralUnorderedDigestsRequiresAnExplicitLoadEvenIfOneMatches()
    {
        await library.GetBarsAsync(Range, M1, Stop);
        WriteSecond(9);
        await library.GetBarsAsync(Range, M1, Stop);
        WriteSecond(5, differentHeader: true);
        library.RescanFolders(Stop);
        UsePreviousCatalog();
        WriteSecond(3);
        library.RescanFolders(Stop);
        var preview = library.PreviewCache(b, cancellation: Stop);
        Assert.Null(Assert.Single(preview.Recordings).Revision);
        Assert.True(preview.Recordings[0].AmbiguousHistory);
        Assert.Equal(4, preview.Items.Count);
        foreach (var action in new[] { CacheAction.CheckIntegrity, CacheAction.Rebuild })
        {
            var results = new LocalMarketData(cache).ManageCache(preview, action, Stop);
            var source = Assert.Single(results, r => r.Item == null);
            Assert.Equal(CacheOutcome.Changed, source.Outcome);
            Assert.Contains("multiple", source.Detail, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(results, r => r.Outcome == CacheOutcome.Rebuilt);
        }
        var accepted = await library.GetBarsAsync(Range, M1, Stop);
        Assert.Equal(7, accepted.Rows[0].Volume);
        var current = Assert.Single(library.PreviewCache(b, cancellation: Stop).Recordings);
        Assert.Equal(accepted.Source.Segments.Last().Origin.Revision, current.Revision);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task FailedReplacementDoesNotBecomeTheRecoveryIdentity(bool differentHeader, bool rescan)
    {
        var bars = await library.GetBarsAsync(Range, M1, Stop);
        var prior = library.PreviewCache(b, cancellation: Stop);
        var files = prior.Items.ToDictionary(Target, i => FileSnapshot.Read(Target(i)));
        WriteSecond(9, differentHeader, truncated: true);
        if (rescan) library.RescanFolders(Stop);
        await Assert.ThrowsAsync<InvalidDataException>(() => library.GetBarsAsync(Range, M1, Stop));
        var restart = new LocalMarketData(cache);
        var failed = restart.PreviewCache(b, cancellation: Stop);
        Assert.Equal(prior.Recordings, failed.Recordings);
        Assert.Contains(restart.ManageCache(failed, CacheAction.CheckIntegrity, Stop),
            r => r.Item == null && r.Outcome == CacheOutcome.Unreadable);
        restart.RescanFolders(Stop);
        Assert.Equal(prior.Recordings, restart.PreviewCache(b, cancellation: Stop).Recordings);
        Assert.NotEqual(RecordingAvailability.Verified, restart.Discover(Symbol, Stop).Single(i => i.Path == second).Availability);
        foreach (var (path, stamp) in files) Assert.Equal(stamp, FileSnapshot.Read(path));
        WriteSecond(3);
        restart.RescanFolders(Stop);
        restart = new LocalMarketData(cache);
        var restored = restart.PreviewCache(b, cancellation: Stop);
        Assert.Equal(prior.Recordings, restored.Recordings);
        var rebuilt = restart.ManageCache(restored, CacheAction.Rebuild, Stop);
        Assert.Equal(2, rebuilt.Count(r => r.Outcome == CacheOutcome.Rebuilt));
        var warm = await new LocalMarketData(cache).GetBarsAsync(Range, M1, Stop);
        Assert.Equal(bars.Rows, warm.Rows);
        Assert.Equal(0, warm.Source.OriginalBytesRead);
        WriteSecond(7, differentHeader);
        restart.RescanFolders(Stop);
        Assert.Equal(11, (await restart.GetBarsAsync(Range, M1, Stop)).Rows[0].Volume);
        Assert.NotEqual(prior.Recordings[0].Revision, restart.PreviewCache(b, cancellation: Stop).Recordings[0].Revision);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EarlierDecodeCannotReplaceOrInvalidateANewerRestoration(bool fail)
    {
        await library.GetBarsAsync(Range, M1, Stop);
        var prior = library.PreviewCache(b, cancellation: Stop);
        string restored = Path.Combine(root.FullName, "restored");
        File.Copy(second, restored);
        WriteSecond(9, truncated: fail);
        CacheRecording? accepted = null;
        var earlier = new LocalMarketData(cache, progress =>
        {
            if (progress.Stage != "decode" || progress.Path != second || accepted != null) return;
            Assert.Equal(prior.Recordings, library.PreviewCache(b, cancellation: Stop).Recordings);
            HistoryTestFiles.ReplaceWhileReaderPaused(restored, second);
            library.RescanFolders(Stop);
            // Stop after source verification. The earlier decoder owns the
            // writer, so block validation must wait until it has finished.
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(Stop);
            Assert.ThrowsAny<OperationCanceledException>(() =>
                library.ManageCache(prior, CacheAction.CheckIntegrity, stop.Token, result =>
                {
                    Assert.Equal(CacheOutcome.Verified, result.Outcome);
                    accepted = Assert.Single(library.PreviewCache(b, cancellation: Stop).Recordings);
                    stop.Cancel();
                }));
        });
        if (fail) await Assert.ThrowsAsync<InvalidDataException>(() => earlier.GetBarsAsync(Range, M1, Stop));
        else Assert.Equal(13, (await earlier.GetBarsAsync(Range, M1, Stop)).Rows[0].Volume);
        Assert.NotNull(accepted);
        var restart = new LocalMarketData(cache);
        Assert.Equal(accepted, Assert.Single(restart.PreviewCache(b, cancellation: Stop).Recordings));
        var current = restart.Discover(Symbol, Stop).Single(i => i.Path == second);
        Assert.Equal(RecordingAvailability.Verified, current.Availability);
        Assert.Equal(prior.Recordings[0].Revision, current.Revision);
        // A superseded but successfully prepared file remains owned and
        // manageable even though it cannot replace the restored identity.
        Assert.Equal(restart.DiskUsage().Bytes, restart.PreviewCache(cancellation: Stop).ReclaimableBytes);
        var warm = await restart.GetBarsAsync(Range, M1, Stop);
        Assert.Equal(7, warm.Rows[0].Volume);
        Assert.Equal(0, warm.Source.OriginalBytesRead);
    }

    [Fact]
    public async Task UnreadableReplacementThatDropsTheRequestedSymbolCannotBecomeTheBaseline()
    {
        await library.GetBarsAsync(Range, M1, Stop);
        var prior = library.PreviewCache(b, cancellation: Stop);
        using var malformed = new SyntheticMboFile(Edge, true, symbol: "NQZ2023");
        malformed.Row('T', price: 250, size: 2, eventTime: Edge, receiveTime: Edge);
        File.WriteAllBytes(second, malformed.Compress(partialRecord: true));
        var exact = Range with { StartUtc = Midnight, SourcePath = second };
        await Assert.ThrowsAsync<InvalidDataException>(() => library.GetBarsAsync(exact, M1, Stop));
        library.RescanFolders(Stop);
        Assert.Equal(prior.Recordings, new LocalMarketData(cache).PreviewCache(b, cancellation: Stop).Recordings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StalePreviewCannotAdoptAReplacementOrRevertANewerLoad(bool previouslyVerified)
    {
        if (previouslyVerified) await library.GetBarsAsync(Range, M1, Stop);
        var stale = library.PreviewCache(b, cancellation: Stop);
        var other = new LocalMarketData(cache);
        if (previouslyVerified)
        {
            WriteSecond(9);
            other.RescanFolders(Stop);
        }
        await other.GetBarsAsync(Range, M1, Stop);
        var accepted = Assert.Single(other.PreviewCache(b, cancellation: Stop).Recordings);
        Assert.NotEqual(accepted.Revision, Assert.Single(stale.Recordings).Revision);
        WriteSecond(previouslyVerified ? 3u : 9u);
        other.RescanFolders(Stop);

        var check = library.ManageCache(stale, CacheAction.CheckIntegrity, Stop);
        Assert.Contains(check, r => r.Item == null && r.Outcome == CacheOutcome.Changed);
        var current = new LocalMarketData(cache).Discover(Symbol, Stop).Single(i => i.Path == second);
        Assert.Equal(accepted.Revision, current.Revision);
        Assert.Equal(accepted.VerifiedUtc, current.VerifiedUtc);
        Assert.Equal(RecordingAvailability.Changed, current.Availability);
        Assert.False(current.MinutesCached);
    }

    [Fact]
    public void ANewerObservationDuringTheReadSupersedesTheInFlightCheck()
    {
        var preview = library.PreviewCache(b, cancellation: Stop);
        CacheRecording? accepted = null;
        var checking = new LocalMarketData(cache, update =>
        {
            if (update.Stage != "verify" || accepted != null) return;
            var inner = library.ManageCache(preview, CacheAction.CheckIntegrity, Stop);
            Assert.Equal(CacheOutcome.Verified, Assert.Single(inner).Outcome);
            accepted = Assert.Single(library.PreviewCache(b, cancellation: Stop).Recordings);
        });
        var result = Assert.Single(checking.ManageCache(preview, CacheAction.CheckIntegrity, Stop));
        Assert.Equal(CacheOutcome.Changed, result.Outcome);
        Assert.Contains("superseded", result.Detail);
        Assert.Equal(accepted, Assert.Single(library.PreviewCache(b, cancellation: Stop).Recordings));
    }

    [Fact]
    public async Task FirstCheckOfNewCopyChecksSharedBlocksAndQuarantinesDamageOnce()
    {
        await library.GetBarsAsync(Range, M1, Stop);
        string copy = Path.Combine(b, "copy.dbn.zst");
        File.Copy(first, copy);
        library.RescanFolders(Stop);
        var preview = library.PreviewCache(b, [copy], Stop);
        Assert.Empty(preview.Items);
        Assert.Null(preview.WorkCount(CacheAction.CheckIntegrity));
        var minute = library.PreviewCache(a, cancellation: Stop).Items.Single(i => i.Series == "m1");
        var data = File.ReadAllBytes(Target(minute));
        data[33] ^= 1;
        File.WriteAllBytes(Target(minute), data);

        var results = library.ManageCache(preview, CacheAction.CheckIntegrity, Stop);
        Assert.Equal(3, results.Count);
        Assert.All(results, r => Assert.Equal(copy, r.Path));
        Assert.Contains(results, r => r.Item == null && r.Outcome == CacheOutcome.Verified);
        Assert.Contains(results, r => r.Item?.Series == "clock" && r.Outcome == CacheOutcome.Verified);
        Assert.Contains(results, r => r.Item?.Series == "m1" && r.Outcome == CacheOutcome.Damaged);
        var restart = new LocalMarketData(cache);
        foreach (var item in restart.Discover(Symbol, Stop))
            Assert.Equal(item.Path == second, item.MinutesCached);
        var both = restart.PreviewCache(recordings: [first, copy], cancellation: Stop);
        Assert.Equal(4, both.WorkCount(CacheAction.CheckIntegrity));
        Assert.Equal(4, restart.ManageCache(both, CacheAction.CheckIntegrity, Stop).Count);
        Assert.All(restart.PreviewCache(b, [copy], Stop).Items, i => Assert.False(i.CanClear));
        Assert.Equal(data, File.ReadAllBytes(Target(minute)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedDecodeCannotBeVerifiedByCheckingItsDigestAgain(bool truncated)
    {
        using var malformed = new SyntheticMboFile(Edge, true, symbol: Symbol);
        for (int i = 0; i < 5; i++)
            malformed.Row('N', eventTime: Edge, receiveTime: Edge);
        if (!truncated) malformed.Row('N', flags: 0, eventTime: Edge, receiveTime: Edge);
        File.WriteAllBytes(second, malformed.Compress(partialRecord: truncated));
        library.RescanFolders(Stop);
        void Check()
        {
            var other = new LocalMarketData(cache);
            var preview = other.PreviewCache(b, cancellation: Stop);
            var result = Assert.Single(other.ManageCache(preview, CacheAction.CheckIntegrity, Stop));
            Assert.Equal(CacheOutcome.Unreadable, result.Outcome);
            Assert.Contains(truncated ? "Truncated MBO record 6" : "unfinished event", result.Detail);
            Assert.NotEqual(RecordingAvailability.Verified, other.Discover(Symbol, Stop).Single(i => i.Path == second).Availability);
        }
        Check();
        await Assert.ThrowsAsync<InvalidDataException>(() => library.GetBarsAsync(Range, M1, Stop));
        Check();
        WriteSecond(3);
        library.RescanFolders(Stop);
        Assert.Equal(7, (await library.GetBarsAsync(Range, M1, Stop)).Rows[0].Volume);
        var valid = library.PreviewCache(b, cancellation: Stop);
        Assert.All(library.ManageCache(valid, CacheAction.CheckIntegrity, Stop), r => Assert.Equal(CacheOutcome.Verified, r.Outcome));
    }

    [Fact]
    public void IntegrityReadsThePayloadOfEveryMappedInstrument()
    {
        using var sample = new SyntheticMboFile(Edge, symbol: Symbol);
        sample.Row('N', instrument: 7, eventTime: Edge, receiveTime: Edge);
        sample.Row('X', instrument: 8, eventTime: Edge, receiveTime: Edge);
        File.WriteAllBytes(second, sample.Compress());
        library.RescanFolders(Stop);
        var preview = library.PreviewCache(b, cancellation: Stop);
        var result = Assert.Single(library.ManageCache(preview, CacheAction.CheckIntegrity, Stop));
        Assert.Equal(CacheOutcome.Unreadable, result.Outcome);
        Assert.Contains("Unknown order action at record 2", result.Detail);
        Assert.Null(Assert.Single(library.PreviewCache(b, cancellation: Stop).Recordings).Revision);
    }

    [Fact]
    public async Task FormatOnePreviewNeedsNoMigrationAndClearKeepsTheCurrentFormat()
    {
        // The original catalog had just these two tables. Its index for an
        // empty series consists of the format-one identity and zero blocks.
        string old = root.CreateSubdirectory("v1").FullName;
        string db = Path.Combine(old, "history.sqlite");
        string revision = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(second)));
        var key = new FileKey(revision, Symbol, 7, "m1");
        var bytes = new byte[36];
        Convert.FromHexString(key.LegacyName[..64]).CopyTo(bytes, 0);
        string legacy = Path.Combine(old, key.LegacyName);
        File.WriteAllBytes(legacy, bytes);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE recordings (path TEXT PRIMARY KEY, day INTEGER, header TEXT, registered_stamp TEXT, verification TEXT);
                CREATE TABLE entries (name TEXT PRIMARY KEY, revision TEXT, symbol TEXT, instrument INTEGER, series TEXT,
                    digest BLOB, coverage TEXT, coverage_hash BLOB, damaged INTEGER DEFAULT 0);
                INSERT INTO recordings VALUES ($path, $day, $header, $stamp, $verification);
                INSERT INTO entries VALUES ($name, $revision, $symbol, 7, 'm1', $digest, '[]', $coverage, 0);
                """;
            var stamp = new { Length = new FileInfo(second).Length, ModifiedTicks = File.GetLastWriteTimeUtc(second).Ticks };
            command.Parameters.AddWithValue("$path", second);
            command.Parameters.AddWithValue("$day", (long)(Edge / HistoryProjection.Day));
            command.Parameters.AddWithValue("$header", JsonSerializer.Serialize(library.RegisterFile(second, Stop)));
            command.Parameters.AddWithValue("$stamp", JsonSerializer.Serialize(stamp));
            command.Parameters.AddWithValue("$verification", JsonSerializer.Serialize(new { Stamp = stamp, Revision = revision, VerifiedUtc = DateTimeOffset.UtcNow }));
            command.Parameters.AddWithValue("$name", key.LegacyName);
            command.Parameters.AddWithValue("$revision", revision);
            command.Parameters.AddWithValue("$symbol", Symbol);
            command.Parameters.AddWithValue("$digest", SHA256.HashData(bytes));
            command.Parameters.AddWithValue("$coverage", SHA256.HashData("[]"u8));
            command.ExecuteNonQuery();
        }
        var history = new LocalMarketData(old);
        var original = File.ReadAllBytes(db);
        var preview = history.PreviewCache(b, cancellation: Stop);
        Assert.Equal(original, File.ReadAllBytes(db));
        Assert.Equal(bytes.Length, preview.ReclaimableBytes);
        var item = Assert.Single(preview.Items);
        Assert.True(item.Legacy && item.CanClear);
        Assert.False(item.CanRebuild);
        Assert.Equal(history.DiskUsage().Bytes, history.PreviewCache(b, cancellation: Stop).ReclaimableBytes);
        Assert.Equal(CacheOutcome.Skipped, Assert.Single(history.ManageCache(preview, CacheAction.Rebuild, Stop)).Outcome);
        var results = history.ManageCache(preview, CacheAction.CheckIntegrity, Stop);
        Assert.Contains(results, r => r.Item != null && r.Outcome == CacheOutcome.Skipped && r.Detail.Contains("legacy"));
        await history.GetBarsAsync(Range with { StartUtc = Midnight }, M1, Stop);
        Assert.Equal(3, history.PreviewCache(b, cancellation: Stop).Items.Count);
        string current = Path.Combine(old, key.Name);
        var snapshot = FileSnapshot.Read(current);
        using (File.OpenHandle(legacy + ".use", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read))
        {
            Assert.Equal(CacheOutcome.Skipped, Assert.Single(history.ManageCache(preview, CacheAction.Clear, Stop)).Outcome);
            Assert.Equal(bytes, File.ReadAllBytes(legacy));
        }
        Assert.Equal(CacheOutcome.Cleared, Assert.Single(history.ManageCache(preview, CacheAction.Clear, Stop)).Outcome);
        Assert.False(File.Exists(legacy));
        Assert.Equal(snapshot, FileSnapshot.Read(current));
        Assert.Equal(2, history.PreviewCache(b, cancellation: Stop).Items.Count);
    }

    [Fact]
    public async Task PreviewIsReadOnlyAndClearAndRebuildKeepMidnightContributionsSeparate()
    {
        var before = await library.GetBarsAsync(Range, M1, Stop);
        Assert.Equal(7, before.Rows[0].Volume);
        string[] command = ["bars", cache, Symbol, "2023-11-13T23:59Z", "2023-11-14T00:01Z"];
        var baseline = await HistoryCli.Run(command);
        var original = Directory.GetFiles(cache).ToDictionary(p => p, File.ReadAllBytes);
        var preview = library.PreviewCache(b, [second], Stop);
        Assert.Empty(library.PreviewCache(b, [first], Stop).Items);
        Assert.Empty(library.PreviewCache(recordings: [], cancellation: Stop).Items);
        Assert.Equal(2, preview.Items.Count);
        Assert.Equal(["clock", "m1"], preview.Items.Select(i => i.Series));
        Assert.All(preview.Items, i => Assert.Equal([new DateOnly(2023, 11, 13), new(2023, 11, 14)], i.ExchangeDays));
        Assert.Equal(preview.Items.Sum(i => new FileInfo(Target(i)).Length), preview.ReclaimableBytes);
        Assert.Equal(original.Keys.Order(), Directory.GetFiles(cache).Order());
        foreach (var (path, bytes) in original) Assert.Equal(bytes, File.ReadAllBytes(path));
        var unrelated = library.PreviewCache(a, cancellation: Stop).Items.ToDictionary(Target, i => FileSnapshot.Read(Target(i)));
        Assert.All(library.ManageCache(preview, CacheAction.Clear, Stop), r => Assert.Equal(CacheOutcome.Cleared, r.Outcome));
        Assert.All(preview.Items, i => Assert.False(File.Exists(Target(i))));
        library.RescanFolders(Stop);
        Assert.Equal(2, library.FolderInventory(Stop).Count);
        var restart = new LocalMarketData(cache);
        var cleared = restart.PreviewCache(b, cancellation: Stop);
        Assert.Equal(2, cleared.Items.Count);
        Assert.All(cleared.Items, i => Assert.True(i.Cleared));
        var results = restart.ManageCache(cleared, CacheAction.Rebuild, Stop);
        Assert.Equal(2, results.Count(r => r.Outcome == CacheOutcome.Rebuilt));
        var reopened = await HistoryCli.Run(command);
        Assert.Equal(baseline.Rows, reopened.Rows);
        Assert.Equal(0, reopened.Report.GetProperty("source").GetProperty("OriginalBytesRead").GetInt64());
        var after = await new LocalMarketData(cache).GetBarsAsync(Range, M1, Stop);
        Assert.Equal(before.Rows, after.Rows);
        Assert.Equal(0, after.Source.OriginalBytesRead);
        foreach (var (path, snapshot) in unrelated) Assert.Equal(snapshot, FileSnapshot.Read(path));
    }

    [Fact]
    public async Task NewPinReaderAndVerifiedCopyVetoStaleClear()
    {
        await library.GetBarsAsync(Range, M1, Stop);
        var preview = library.PreviewCache(cancellation: Stop);
        await library.PinAsync("late", Range with { SourcePath = second, StartUtc = Midnight }, M1, Stop);
        await using (var stream = library.StreamBarsAsync(Range, M1, 1, Stop).GetAsyncEnumerator(Stop))
        {
            Assert.True(await stream.MoveNextAsync());
            var active = library.PreviewCache(cancellation: Stop);
            Assert.Equal(0, active.ReclaimableBytes);
            Assert.All(library.ManageCache(preview, CacheAction.Clear, Stop), r => Assert.Equal(CacheOutcome.Skipped, r.Outcome));
        }
        var copy = Path.Combine(b, "copy.dbn.zst");
        File.Copy(first, copy);
        library.RescanFolders(Stop);
        library.ManageCache(library.PreviewCache(b, [copy], Stop), CacheAction.CheckIntegrity, Stop);
        Assert.All(library.ManageCache(preview, CacheAction.Clear, Stop), r => Assert.Equal(CacheOutcome.Skipped, r.Outcome));
        Assert.All(library.PreviewCache(a, cancellation: Stop).Items, i => Assert.Contains("Shared", i.Protection));
        var both = library.PreviewCache(cancellation: Stop);
        Assert.Equal(4, both.Items.Count);
        Assert.Equal(2, both.Items.Count(i => i.Paths.Count == 2));
        Assert.Equal(2, both.Items.Count(i => i.Protection?.Contains("Pinned") == true));
        Assert.Equal(2, library.ManageCache(both, CacheAction.Clear, Stop).Count(r => r.Outcome == CacheOutcome.Cleared));
        Assert.Single(new LocalMarketData(cache).Pins());
        Assert.All(both.Items.Where(i => !i.CanClear), i => Assert.True(File.Exists(Target(i))));
        Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(copy));
    }

    [Fact]
    public async Task ForcedChecksBypassWarmBlocksAndKeepLastIdentityAcrossUnavailableOrChangedInputs()
    {
        await library.GetBarsAsync(Range, M1, Stop);
        var preview = library.PreviewCache(b, cancellation: Stop);
        var minute = preview.Items.Single(i => i.Series == "m1");
        string path = Target(minute);
        var bytes = File.ReadAllBytes(path);
        bytes[33] ^= 1;
        File.WriteAllBytes(path, bytes);
        var stages = new List<HistoryProgress>();
        var checking = new LocalMarketData(cache, stages.Add);
        var check = checking.ManageCache(preview, CacheAction.CheckIntegrity, Stop);
        Assert.Contains(stages, s => s.Stage == "verify" && s.Path == second);
        Assert.Contains(check, r => r.Outcome == CacheOutcome.Damaged && r.Item == minute);
        Assert.False(checking.Discover(Symbol, Stop).Single(i => i.Path == second).MinutesCached);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        var fresh = checking.PreviewCache(b, cancellation: Stop);
        Assert.Equal(2, checking.ManageCache(fresh, CacheAction.Rebuild, Stop).Count(r => r.Outcome == CacheOutcome.Rebuilt));
        var working = File.ReadAllBytes(path);
        WriteSecond(8);
        var changed = library.PreviewCache(b, cancellation: Stop);
        Assert.Contains(library.ManageCache(changed, CacheAction.CheckIntegrity, Stop), r => r.Outcome == CacheOutcome.Changed);
        Assert.Contains(library.ManageCache(changed, CacheAction.Rebuild, Stop), r => r.Outcome == CacheOutcome.Skipped);
        Assert.Equal(working, File.ReadAllBytes(path));
        var inventory = new LocalMarketData(cache).Discover(Symbol, Stop).Single(i => i.Path == second);
        Assert.Equal(minute.Revision, inventory.Revision);
        Assert.Equal(RecordingAvailability.Changed, inventory.Availability);
        Assert.False(inventory.MinutesCached);
        File.WriteAllBytes(second, [1, 2, 3]);
        Assert.Contains(library.ManageCache(changed, CacheAction.CheckIntegrity, Stop), r => r.Outcome == CacheOutcome.Unreadable);
        File.Delete(second);
        Assert.Contains(library.ManageCache(changed, CacheAction.CheckIntegrity, Stop), r => r.Outcome == CacheOutcome.Missing);
        WriteSecond(8);
        library.RescanFolders(Stop);
        Assert.Equal(12, (await new LocalMarketData(cache).GetBarsAsync(Range, M1, Stop)).Rows[0].Volume);
        Assert.Equal(working, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task RescanWithAnotherHeaderCannotDiscardTheLastDigestOrRebuildFromReplacementBytes()
    {
        await library.GetBarsAsync(Range, M1, Stop);
        var old = library.PreviewCache(b, cancellation: Stop);
        var before = old.Items.ToDictionary(Target, i => FileSnapshot.Read(Target(i)));
        using var replacement = new SyntheticMboFile(Edge, true, symbol: "NQZ2023");
        replacement.Row('T', price: 250, size: 2, eventTime: Edge, receiveTime: Edge);
        File.WriteAllBytes(second, replacement.Compress());
        library.RescanFolders(Stop);
        var current = new LocalMarketData(cache).PreviewCache(b, cancellation: Stop);
        Assert.Equal(old.Recordings, current.Recordings);
        Assert.Equal(2, current.Items.Count);
        var check = library.ManageCache(current, CacheAction.CheckIntegrity, Stop);
        Assert.Contains(check, r => r.Outcome == CacheOutcome.Changed);
        Assert.Equal(2, library.ManageCache(current, CacheAction.Rebuild, Stop).Count(r => r.Outcome == CacheOutcome.Skipped));
        foreach (var (path, snapshot) in before) Assert.Equal(snapshot, FileSnapshot.Read(path));
    }

    [Fact]
    public async Task RebuildNeverEvictsOtherDaysOrOpensUnpreparedFilesAndNeverOverwritesNewerGenerations()
    {
        await library.GetBarsAsync(Range, M1, Stop);
        await library.GetTradesAsync(Range, Stop);
        string extra = Path.Combine(b, "unprepared.dbn.zst");
        File.Copy(second, extra);
        library.RescanFolders(Stop);
        var preview = library.PreviewCache(cancellation: Stop);
        Assert.Equal(6, preview.Items.Count);
        var before = preview.Items.ToDictionary(Target, i => FileSnapshot.Read(Target(i)));
        var stages = new List<HistoryProgress>();
        var limited = new LocalMarketData(cache, stages.Add, new(DiskBytes: library.DiskUsage().Bytes));
        var failed = limited.ManageCache(preview, CacheAction.Rebuild, Stop);
        Assert.Equal(6, failed.Count(r => r.Outcome == CacheOutcome.Failed));
        Assert.DoesNotContain(stages, s => s.Path == extra);
        foreach (var (path, snapshot) in before) Assert.Equal(snapshot, FileSnapshot.Read(path));
        library.ConfigureCache(new(), Stop);
        var rebuilt = library.ManageCache(library.PreviewCache(a, cancellation: Stop), CacheAction.Rebuild, Stop);
        Assert.Equal(3, rebuilt.Count(r => r.Outcome == CacheOutcome.Rebuilt));
        var stale = library.ManageCache(preview, CacheAction.Clear, Stop);
        Assert.Equal(3, stale.Count(r => r.Outcome == CacheOutcome.Skipped && r.Path == first));
        Assert.Equal(3, stale.Count(r => r.Outcome == CacheOutcome.Cleared && r.Path == second));
        Assert.All(preview.Items.Where(i => i.Paths.Contains(first)), i => Assert.True(File.Exists(Target(i))));
    }

    [Fact]
    public async Task PinForThePriorMinuteProtectsItsNextDayCorrection()
    {
        var request = Range with { EndUtc = Midnight };
        var pin = await library.PinAsync("midnight", request, M1, Stop);
        var before = await library.GetBarsAsync(pin.Request(), M1, Stop);
        Assert.Equal(7, before.Rows[0].Volume);
        var later = library.PreviewCache(b, cancellation: Stop);
        Assert.Equal(2, later.Items.Count);
        Assert.All(later.Items, i => Assert.Contains("midnight", i.Protection));
        Assert.All(library.ManageCache(later, CacheAction.Clear, Stop), r => Assert.Equal(CacheOutcome.Skipped, r.Outcome));
        File.Delete(second);
        Assert.Equal(before.Rows, (await new LocalMarketData(cache).GetBarsAsync(pin.Request(), M1, Stop)).Rows);
    }

    [Fact]
    public void HeaderOnlyReplacementRequiresRescanBeforeVerification()
    {
        var preview = library.PreviewCache(b, cancellation: Stop);
        WriteSecond(9);
        var result = Assert.Single(library.ManageCache(preview, CacheAction.CheckIntegrity, Stop));
        Assert.Equal(CacheOutcome.Changed, result.Outcome);
        library.RescanFolders(Stop);
        var refreshed = library.PreviewCache(b, cancellation: Stop);
        Assert.Equal(CacheOutcome.Verified, Assert.Single(library.ManageCache(refreshed, CacheAction.CheckIntegrity, Stop)).Outcome);
        Assert.Empty(library.PreviewCache(b, cancellation: Stop).Items);
    }

    [Fact]
    public async Task ReaderJoiningDuringStagingProtectsThePriorGeneration()
    {
        await library.GetBarsAsync(Range, M1, Stop);
        var preview = library.PreviewCache(b, cancellation: Stop);
        using var lease = new HistoryLease();
        using var reader = new HistoryCatalog(cache);
        var rebuilding = new LocalMarketData(cache, update =>
        {
            if (update.Stage == "publish")
                foreach (var item in preview.Items) reader.Protect(item.Key, lease);
        });
        var results = rebuilding.ManageCache(preview, CacheAction.Rebuild, Stop);
        Assert.Equal(2, results.Count(r => r.Outcome == CacheOutcome.Skipped));
        Assert.All(preview.Items, i => Assert.Equal(i.Snapshot, FileSnapshot.Read(Target(i))));
        Assert.Empty(Directory.GetFiles(cache, "*.tmp"));
    }

    [Fact]
    public async Task OriginalAtAPreviouslyOwnedTargetSurvivesClearAndRebuild()
    {
        await library.GetBarsAsync(Range, M1, Stop);
        var preview = library.PreviewCache(b, cancellation: Stop);
        var item = preview.Items.Single(i => i.Series == "m1");
        var path = Target(item);
        File.Copy(first, path, overwrite: true);
        library.RegisterFile(path, Stop);
        Assert.Contains(library.ManageCache(preview, CacheAction.Clear, Stop),
            r => r.Item == item && r.Outcome == CacheOutcome.Skipped);
        var fresh = library.PreviewCache(b, cancellation: Stop);
        Assert.Contains(fresh.Items, i => i.Series == "m1" && i.Protection?.Contains("Registered") == true);
        foreach (var action in new[] { CacheAction.CheckIntegrity, CacheAction.Rebuild })
        {
            var result = Assert.Single(library.ManageCache(fresh, action, Stop), r => r.Item?.Series == "m1");
            Assert.Equal(CacheOutcome.Skipped, result.Outcome);
            Assert.DoesNotContain("move", result.Detail);
        }
        Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterruptedPublicationRetainsUsablePriorGeneration(bool cancel)
    {
        var bars = await library.GetBarsAsync(Range, M1, Stop);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        var preview = library.PreviewCache(a, cancellation: Stop);
        var before = preview.Items.ToDictionary(Target, i => FileSnapshot.Read(Target(i)));
        var interrupted = new LocalMarketData(cache, p =>
        {
            if (p.Stage != "publish") return;
            if (cancel) stop.Cancel();
            else
            {
                string staged = Assert.Single(Directory.GetFiles(cache, "*.tmp"));
                var data = File.ReadAllBytes(staged);
                data[32] ^= 1;
                File.WriteAllBytes(staged, data);
            }
        });
        if (cancel)
            Assert.ThrowsAny<OperationCanceledException>(() => interrupted.ManageCache(preview, CacheAction.Rebuild, stop.Token));
        else
            Assert.Equal(2, interrupted.ManageCache(preview, CacheAction.Rebuild, stop.Token).Count(r => r.Outcome == CacheOutcome.Failed));
        foreach (var (path, snapshot) in before) Assert.Equal(snapshot, FileSnapshot.Read(path));
        Assert.Empty(Directory.GetFiles(cache, "*.tmp"));
        Assert.Equal(bars.Rows, (await new LocalMarketData(cache).GetBarsAsync(Range, M1, Stop)).Rows);
    }
}
