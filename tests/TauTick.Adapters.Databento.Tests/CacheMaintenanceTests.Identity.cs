using System.Security.Cryptography;

namespace TauTick.Adapters.Databento.Tests;

public sealed partial class CacheMaintenanceTests
{
    [Fact]
    public async Task FirstCheckOfNewCopyReportsSharedFileWithDamagedRevision()
    {
        await library.GetBarsAsync(SecondDay, M1, Stop);
        var minute = library.PreviewCache(b, cancellation: Stop).Items.Single(i => i.Series == "m1");
        var original = FileSnapshot.Read(Target(minute));
        string corrupt = (minute.Revision[0] == '0' ? "1" : "0") + minute.Revision[1..];
        Execute($"UPDATE entries SET revision='{corrupt}' WHERE series='m1'");
        string folder = root.CreateSubdirectory("copy").FullName;
        var copy = Path.Combine(folder, "copy.dbn.zst");
        File.Copy(second, copy);
        library.AddFolder(folder, Stop);
        Assert.Empty(library.PreviewCache(folder, cancellation: Stop).Items);

        for (int attempt = 0; attempt < 2; attempt++)
        {
            var preview = library.PreviewCache(folder, cancellation: Stop);
            var results = library.ManageCache(preview, CacheAction.CheckIntegrity, Stop);
            Assert.Equal(2, results.Count(r => r.Outcome == CacheOutcome.Verified));
            var damaged = Assert.Single(results, r => r.Outcome == CacheOutcome.Damaged);
            Assert.Equal(copy, damaged.Path);
            Assert.Equal(minute.Name, damaged.Item!.FileName);
            Assert.False(damaged.Item.CanClear || damaged.Item.CanRebuild);
        }
        Assert.Equal(original, FileSnapshot.Read(Target(minute)));
    }

    [Theory]
    [InlineData("digest")]
    [InlineData("coverage_hash")]
    public async Task TextChecksumProtectsOnlyTheDisputedFile(string field)
    {
        await library.GetBarsAsync(Range, M1, Stop);
        var stale = library.PreviewCache(b, cancellation: Stop);
        var minute = stale.Items.Single(i => i.Series == "m1");
        var original = FileSnapshot.Read(Target(minute));
        var total = library.DiskUsage().Bytes;
        Execute($"UPDATE entries SET {field}=CAST({field} AS TEXT) WHERE name='{minute.Name}'");
        var restart = new LocalMarketData(cache);
        foreach (var scope in new[] { restart.PreviewCache(b, cancellation: Stop), restart.PreviewCache(cancellation: Stop) })
        {
            var damaged = Assert.Single(scope.Items, i => i.Damaged);
            Assert.Equal(minute.Name, damaged.FileName);
            Assert.False(damaged.CanClear || damaged.CanRebuild);
            Assert.Contains("checksum", damaged.Protection);
            Assert.Equal(minute.Bytes, damaged.Bytes);
            var results = restart.ManageCache(scope, CacheAction.CheckIntegrity, Stop);
            Assert.Contains(results, r => r.Item == damaged && r.Outcome == CacheOutcome.Damaged && r.Detail.Contains("backup"));
            Assert.DoesNotContain(results, r => r.Outcome == CacheOutcome.Failed);
        }
        Assert.Equal(total, restart.DiskUsage().Bytes);
        Assert.False(restart.Discover(Symbol, Stop).Single(i => i.Path == second).MinutesCached);
        await Assert.ThrowsAnyAsync<IOException>(() => restart.GetBarsAsync(SecondDay, M1, Stop));
        var healthy = restart.PreviewCache(a, cancellation: Stop);
        Assert.Equal(2, restart.ManageCache(healthy, CacheAction.Rebuild, Stop).Count(r => r.Outcome == CacheOutcome.Rebuilt));
        var clear = restart.ManageCache(stale, CacheAction.Clear, Stop);
        Assert.Contains(clear, r => r.Item == minute && r.Outcome == CacheOutcome.Skipped);
        var all = restart.PreviewCache(cancellation: Stop);
        var rebuild = restart.ManageCache(all, CacheAction.Rebuild, Stop);
        Assert.Equal(3, rebuild.Count(r => r.Outcome == CacheOutcome.Rebuilt));
        Assert.Equal(minute.Name, Assert.Single(rebuild, r => r.Outcome == CacheOutcome.Skipped).Item!.FileName);
        Assert.Equal(minute.Bytes, restart.ConfigureCache(new(DiskBytes: minute.Bytes), Stop).Bytes);
        Assert.Equal(original, FileSnapshot.Read(Target(minute)));
    }

    [Fact]
    public async Task MalformedBackupDigestIsChargedWithoutBlockingOtherRebuilds()
    {
        await library.GetBarsAsync(SecondDay, M1, Stop);
        var preview = library.PreviewCache(b, cancellation: Stop);
        var minute = preview.Items.Single(i => i.Series == "m1");
        var id = Guid.NewGuid();
        var backup = Path.Combine(cache, $"history-{id:D}.retired");
        File.Copy(Target(minute), backup);
        var before = FileSnapshot.Read(backup);
        Execute($"""
            INSERT INTO retired VALUES ('{id:D}');
            INSERT INTO retired_evidence SELECT '{id:D}',name,CAST(digest AS TEXT) FROM entries WHERE series='m1'
            """);
        Assert.Equal(preview.ReclaimableBytes + minute.Bytes, library.DiskUsage().Bytes);
        Assert.Equal(2, library.ManageCache(preview, CacheAction.Rebuild, Stop).Count(r => r.Outcome == CacheOutcome.Rebuilt));
        Assert.Equal(before, FileSnapshot.Read(backup));
        Assert.Equal(preview.ReclaimableBytes + minute.Bytes, library.DiskUsage().Bytes);
    }

    [Fact]
    public async Task UnidentifiedFileIsProtectedAndNamesOnlyTheCachePathForRecovery()
    {
        var expected = (await library.GetBarsAsync(SecondDay, M1, Stop)).Rows;
        var stale = library.PreviewCache(b, cancellation: Stop);
        var minute = stale.Items.Single(i => i.Series == "m1");
        var path = Target(minute);
        File.WriteAllBytes(path, []);
        void AssertRecovery(string? detail)
        {
            Assert.Contains(path, detail);
            Assert.Contains("derived cache", detail);
            Assert.Contains("move", detail);
            Assert.Contains("original", detail);
            Assert.DoesNotContain(second, detail);
        }
        var check = library.ManageCache(stale, CacheAction.CheckIntegrity, Stop);
        AssertRecovery(Assert.Single(check, r => r.Outcome == CacheOutcome.Damaged).Detail);
        var preview = library.PreviewCache(b, cancellation: Stop);
        var damaged = Assert.Single(preview.Items, i => i.Damaged);
        Assert.False(damaged.CanClear || damaged.CanRebuild);
        AssertRecovery(damaged.Protection);
        var retry = library.ManageCache(preview, CacheAction.Rebuild, Stop);
        AssertRecovery(Assert.Single(retry, r => r.Outcome == CacheOutcome.Skipped).Detail);
        var failure = await Assert.ThrowsAsync<InvalidDataException>(() => library.GetBarsAsync(SecondDay, M1, Stop));
        Assert.Contains(damaged.Protection!, failure.Message);
        Assert.Empty(File.ReadAllBytes(path));
        File.Move(path, Path.Combine(root.FullName, minute.Name));
        var recovered = library.ManageCache(library.PreviewCache(b, cancellation: Stop), CacheAction.Rebuild, Stop);
        Assert.Equal(2, recovered.Count(r => r.Outcome == CacheOutcome.Rebuilt));
        var warm = await new LocalMarketData(cache).GetBarsAsync(SecondDay, M1, Stop);
        Assert.Equal(expected, warm.Rows);
        Assert.Equal(0, warm.Source.OriginalBytesRead);
    }

    [Fact]
    public async Task WholeLibraryIncludesLegacyFilesThatLostTheirOnlyPath()
    {
        // The format-one writer retained the entries but only the latest
        // verification at a path. No mapping survives for the previous revision.
        string revision = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(second)));
        WriteSecond(9);
        await library.GetBarsAsync(SecondDay, M1, Stop);
        foreach (var series in new[] { "clock", "m1" })
        {
            string name = new FileKey(revision, Symbol, 7, series).LegacyName;
            byte[] binary = [.. Convert.FromHexString(name[..64]), 0, 0, 0, 0];
            File.WriteAllBytes(Path.Combine(cache, name), binary);
            Execute($"""
                INSERT INTO entries VALUES ('{name}','{revision}','{Symbol}',7,'{series}',
                    X'{Convert.ToHexString(SHA256.HashData(binary))}','[]',zeroblob(32),0)
                """);
        }
        UsePreviousCatalog();
        var restart = new LocalMarketData(cache);
        var db = Path.Combine(cache, "history.sqlite");
        var before = File.ReadAllBytes(db);
        var all = restart.PreviewCache(cancellation: Stop);
        Assert.Equal(before, File.ReadAllBytes(db));
        Assert.Equal(4, all.Items.Count);
        Assert.Equal(2, restart.PreviewCache(b, cancellation: Stop).Items.Count);
        Assert.Equal(2, restart.PreviewCache(recordings: [second], cancellation: Stop).Items.Count);
        Assert.Empty(restart.PreviewCache(recordings: [], cancellation: Stop).Items);
        Assert.Empty(restart.PreviewCache(a, cancellation: Stop).Items);
        Assert.Equal(restart.DiskUsage().Bytes, all.ReclaimableBytes);
        var detached = all.Items.Where(i => i.Paths.Count == 0).ToArray();
        Assert.Equal(2, detached.Length);
        Assert.All(detached, i => Assert.True(i.Legacy && i.CanClear && !i.CanRebuild));
        var check = restart.ManageCache(all, CacheAction.CheckIntegrity, Stop);
        Assert.Equal(2, check.Count(r => r.Item?.Legacy == true && r.Outcome == CacheOutcome.Skipped));

        Execute($"INSERT INTO pin_files VALUES ('test','{detached[0].Name}')");
        using (File.OpenHandle(Target(detached[1]) + ".use", FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite))
        {
            var results = restart.ManageCache(all, CacheAction.Clear, Stop);
            Assert.Equal(2, results.Count(r => r.Outcome == CacheOutcome.Skipped));
            Assert.All(detached, i => Assert.True(File.Exists(Target(i))));
            Assert.Equal(0, restart.PreviewCache(cancellation: Stop).ReclaimableBytes);
        }
        Execute("DELETE FROM pin_files");
        var reopened = new LocalMarketData(cache);
        var remaining = reopened.PreviewCache(cancellation: Stop);
        Assert.Equal(72, remaining.ReclaimableBytes);
        Assert.Equal(2, reopened.ManageCache(remaining, CacheAction.Clear, Stop).Count(r => r.Outcome == CacheOutcome.Cleared));
        Assert.Equal(0, reopened.DiskUsage().Bytes);
        Assert.DoesNotContain(reopened.PreviewCache(cancellation: Stop).Items, i => i.Legacy);
    }

    [Fact]
    public async Task CurrentSeriesWithoutAnyRegistrationsCanBeCheckedAndClearedButNotRebuilt()
    {
        await library.GetBarsAsync(SecondDay, M1, Stop);
        Execute("DELETE FROM recordings; DELETE FROM recording_revisions; DELETE FROM previous_recordings; DELETE FROM folder_scans");
        var restart = new LocalMarketData(cache);
        var preview = restart.PreviewCache(cancellation: Stop);
        Assert.Empty(preview.Recordings);
        Assert.Equal(2, preview.Items.Count);
        Assert.All(preview.Items, i => Assert.True(i.Paths.Count == 0 && i.CanClear && !i.CanRebuild));
        Assert.Empty(restart.PreviewCache(b, cancellation: Stop).Items);
        Assert.Empty(restart.PreviewCache(recordings: [second], cancellation: Stop).Items);
        var checks = restart.ManageCache(preview, CacheAction.CheckIntegrity, Stop);
        Assert.Equal(2, checks.Count(r => r.Outcome == CacheOutcome.Verified && r.Path == ""));
        Assert.Equal(2, restart.ManageCache(preview, CacheAction.Rebuild, Stop).Count(r => r.Outcome == CacheOutcome.Skipped));
        Assert.Equal(2, restart.ManageCache(preview, CacheAction.Clear, Stop).Count(r => r.Outcome == CacheOutcome.Cleared));
        Assert.Equal(0, new LocalMarketData(cache).DiskUsage().Bytes);
    }

    [Fact]
    public async Task ADisputedPinRemainsChargedAndProtected()
    {
        await library.PinAsync("test", SecondDay, M1, Stop);
        var before = library.DiskUsage();
        Assert.True(before.PinnedBytes > 0);
        Execute("UPDATE entries SET instrument=6 WHERE series='m1'");
        var restart = new LocalMarketData(cache);
        Assert.Equal(before, restart.DiskUsage());
        var all = restart.PreviewCache(cancellation: Stop);
        Assert.True(all.Items.Single(i => i.Series == "m1").Damaged);
        Assert.Equal(0, all.ReclaimableBytes);
        Assert.DoesNotContain(restart.ManageCache(all, CacheAction.Clear, Stop), r => r.Outcome == CacheOutcome.Cleared);
        Assert.Equal(before, restart.DiskUsage());
        Assert.Equal("test", Assert.Single(restart.Pins()).Name);
    }

    [Fact]
    public async Task PendingReplacementWaitsForCatalogIdentityRecovery()
    {
        var bars = (await library.GetBarsAsync(SecondDay, M1, Stop)).Rows;
        var minute = library.PreviewCache(b, cancellation: Stop).Items.Single(i => i.Series == "m1");
        var prior = RepackMinute(minute);
        FailCommit("m1");
        Assert.Contains(library.ManageCache(library.PreviewCache(b, cancellation: Stop), CacheAction.Rebuild, Stop),
            r => r.Outcome == CacheOutcome.Failed);
        Execute("DROP TRIGGER reject_commit; UPDATE entries SET instrument=6 WHERE series='m1'");
        var pending = FileSnapshot.Read(Target(minute));
        var restart = new LocalMarketData(cache);
        restart.ConfigureCache(new(), Stop);
        var all = restart.PreviewCache(b, cancellation: Stop);
        Assert.True(all.Items.Single(i => i.Series == "m1").Damaged);
        Assert.Contains(restart.ManageCache(all, CacheAction.Rebuild, Stop), r => r.Outcome == CacheOutcome.Rebuilt);
        Assert.Equal(pending, FileSnapshot.Read(Target(minute)));
        Assert.Equal(prior, File.ReadAllBytes(Assert.Single(Directory.GetFiles(cache, "*.retired"))));
        Execute("UPDATE entries SET instrument=7 WHERE series='m1'");
        File.Delete(second);
        Assert.Equal(bars, (await new LocalMarketData(cache).GetBarsAsync(SecondDay, M1, Stop)).Rows);
        Assert.Equal(prior, File.ReadAllBytes(Target(minute)));
    }

    [Theory]
    [InlineData("cleared_entries")]
    [InlineData("publishing")]
    public async Task DamagedClearedOrPendingIdentityCannotAuthorizeRecovery(string table)
    {
        await library.GetBarsAsync(SecondDay, M1, Stop);
        var all = library.PreviewCache(b, cancellation: Stop);
        var minute = all.Items.Single(i => i.Series == "m1");
        library.ManageCache(all, CacheAction.Clear, Stop);
        FailCommit("m1");
        Assert.Contains(library.ManageCache(library.PreviewCache(b, cancellation: Stop), CacheAction.Rebuild, Stop),
            r => r.Outcome == CacheOutcome.Failed);
        Execute("DROP TRIGGER reject_commit");
        var pending = FileSnapshot.Read(Target(minute));
        var stale = library.PreviewCache(b, cancellation: Stop);
        Execute($"UPDATE {table} SET instrument=6 WHERE series='m1'");
        var restart = new LocalMarketData(cache);
        Assert.Contains(restart.ManageCache(stale, CacheAction.CheckIntegrity, Stop),
            r => r.Item?.Series == "m1" && r.Outcome == CacheOutcome.Damaged);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var broken = restart.PreviewCache(b, cancellation: Stop).Items.Single(i => i.Series == "m1");
            Assert.True(broken.Damaged && !broken.CanRebuild && !broken.CanClear);
            restart.ConfigureCache(new(), Stop);
            Assert.Equal(pending, FileSnapshot.Read(Target(minute)));
        }
        Execute($"UPDATE {table} SET instrument=7 WHERE series='m1'");
        var restored = new LocalMarketData(cache);
        Assert.Contains(restored.ManageCache(restored.PreviewCache(b, cancellation: Stop), CacheAction.Rebuild, Stop),
            r => r.Item?.Series == "m1" && r.Outcome == CacheOutcome.Rebuilt);
    }

    [Fact]
    public async Task InvalidCatalogInstrumentIsReportedProtectedAndExcludedFromReads()
    {
        await library.GetBarsAsync(SecondDay, M1, Stop);
        var baseline = library.DiskUsage().Bytes;
        Execute("UPDATE entries SET instrument=6 WHERE series='m1'");
        var restart = new LocalMarketData(cache);
        var preview = restart.PreviewCache(b, cancellation: Stop);
        var minute = Assert.Single(preview.Items, i => i.Series == "m1");
        var original = FileSnapshot.Read(Target(minute));
        Assert.True(minute.Damaged);
        Assert.Contains("catalog identity", minute.Protection);
        Assert.False(minute.CanClear || minute.CanRebuild);
        Assert.Equal(baseline, preview.ReclaimableBytes + minute.Bytes);
        Assert.Equal(baseline, restart.DiskUsage().Bytes);
        Assert.Empty(restart.PreviewCache(a, cancellation: Stop).Items);
        Assert.Equal(2, restart.PreviewCache(recordings: [second], cancellation: Stop).Items.Count);
        var results = restart.ManageCache(preview, CacheAction.CheckIntegrity, Stop);
        Assert.Equal(2, results.Count(r => r.Outcome == CacheOutcome.Verified));
        Assert.Contains(results, r => r.Item == minute && r.Outcome == CacheOutcome.Damaged && r.Detail.Contains("backup"));
        Assert.False(restart.Discover(Symbol, Stop).Single(i => i.Path == second).MinutesCached);
        var failure = await Assert.ThrowsAnyAsync<IOException>(() => restart.GetBarsAsync(SecondDay, M1, Stop));
        Assert.Contains("catalog identity", failure.Message);
        var rebuilt = restart.ManageCache(preview, CacheAction.Rebuild, Stop);
        Assert.Contains(rebuilt, r => r.Item?.Series == "clock" && r.Outcome == CacheOutcome.Rebuilt);
        Assert.Contains(rebuilt, r => r.Item == minute && r.Outcome == CacheOutcome.Skipped);
        Assert.Equal(minute.Bytes, restart.ConfigureCache(new(DiskBytes: minute.Bytes), Stop).Bytes);
        Assert.Equal(original, FileSnapshot.Read(Target(minute)));
        var remaining = new LocalMarketData(cache).PreviewCache(cancellation: Stop);
        Assert.True(Assert.Single(remaining.Items).Damaged);
        Assert.Equal(0, remaining.ReclaimableBytes);
    }

    [Theory]
    [InlineData(CacheAction.Clear)]
    [InlineData(CacheAction.CheckIntegrity)]
    [InlineData(CacheAction.Rebuild)]
    public async Task RecheckCatalogIdentityEvenIfThePreviewedRowIdDidNotChange(CacheAction action)
    {
        await library.GetBarsAsync(SecondDay, M1, Stop);
        var preview = library.PreviewCache(recordings: [second], cancellation: Stop);
        var minute = preview.Items.Single(i => i.Series == "m1");
        var original = FileSnapshot.Read(Target(minute));
        Execute("UPDATE entries SET instrument=6 WHERE series='m1'");
        var results = new LocalMarketData(cache).ManageCache(preview, action, Stop);
        var result = Assert.Single(results, r => r.Item == minute);
        Assert.Equal(action == CacheAction.CheckIntegrity ? CacheOutcome.Damaged : CacheOutcome.Skipped, result.Outcome);
        Assert.Contains("catalog identity", result.Detail);
        Assert.Equal(original, FileSnapshot.Read(Target(minute)));
        Assert.True(library.PreviewCache(b, cancellation: Stop).Items.Single(i => i.Series == "m1").Damaged);
    }

    [Fact]
    public async Task EvictionRechecksTheCatalogIdentityUnderItsWriteLock()
    {
        await library.GetBarsAsync(SecondDay, M1, Stop);
        var minute = library.PreviewCache(b, cancellation: Stop).Items.Single(i => i.Series == "m1");
        using var catalog = new HistoryCatalog(cache);
        var allocate = catalog.Allocator(new(DiskBytes: 0), Stop);
        Execute("UPDATE entries SET instrument=6 WHERE series='m1'");
        Assert.False(allocate(0));
        Assert.True(File.Exists(Target(minute)));
        Assert.Equal(minute.Bytes, new LocalMarketData(cache).DiskUsage().Bytes);
    }

    [Theory]
    [InlineData("name='../outside.bin'")]
    [InlineData("series='../other'")]
    [InlineData("instrument=4294967303")]
    [InlineData("revision='bad'")]
    public async Task InvalidEntryCannotBecomeAReclaimableInterruptedPublication(string corruption)
    {
        await library.GetBarsAsync(SecondDay, M1, Stop);
        var minute = library.PreviewCache(b, cancellation: Stop).Items.Single(i => i.Series == "m1");
        var outside = Path.Combine(root.FullName, "outside.bin");
        File.Copy(Target(minute), outside);
        var before = FileSnapshot.Read(Target(minute));
        Execute($"UPDATE entries SET {corruption} WHERE series='m1'");
        var restart = new LocalMarketData(cache);
        var all = restart.PreviewCache(cancellation: Stop);
        Assert.Equal(2, all.Items.Count);
        var damaged = Assert.Single(all.Items, i => i.Damaged);
        Assert.Contains(restart.PreviewCache(recordings: [second], cancellation: Stop).Items, i => i.Damaged);
        Assert.Empty(restart.PreviewCache(a, cancellation: Stop).Items);
        Assert.False(damaged.CanClear || damaged.CanRebuild);
        Assert.Contains(restart.ManageCache(all, CacheAction.CheckIntegrity, Stop), r => r.Outcome == CacheOutcome.Damaged);
        Assert.Contains(restart.ManageCache(all, CacheAction.Rebuild, Stop), r => r.Outcome == CacheOutcome.Rebuilt);
        restart.ConfigureCache(new(), Stop);
        Assert.Equal(before, FileSnapshot.Read(Target(minute)));
        Assert.True(File.Exists(outside));
    }
}
