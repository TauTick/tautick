using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using TauTick.MarketData;
using ZstdSharp;

namespace TauTick.Adapters.Databento.Tests;

public sealed partial class CacheMaintenanceTests
{
    private HistoryRequest SecondDay => Range with { StartUtc = Midnight, SourcePath = second };

    private void Execute(string sql)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(cache, "history.sqlite"), Pooling = false
        }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    // Fail COMMIT after the rename, not the INSERT before it.
    private void FailCommit(string series) => Execute($"""
        CREATE TABLE parent(id INTEGER PRIMARY KEY);
        CREATE TABLE fault(id INTEGER REFERENCES parent(id) DEFERRABLE INITIALLY DEFERRED);
        CREATE TRIGGER reject_commit AFTER INSERT ON entries WHEN NEW.series='{series}'
        BEGIN INSERT INTO fault VALUES(1); END
        """);

    // Like a compatible earlier writer, encode identical rows with a different
    // compressed block and index. A deterministic rebuild would hide rollback bugs.
    private byte[] RepackMinute(CacheItem minute)
    {
        var path = Target(minute);
        var original = File.ReadAllBytes(path);
        int trailer = Block.Size + 4;
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(^4)));
        using var decoder = new Decompressor();
        using var encoder = new Compressor(-50);
        var block = encoder.Wrap(decoder.Unwrap(original.AsSpan(32, original.Length - 32 - trailer))).ToArray();
        var index = original[^trailer..];
        BinaryPrimitives.WriteInt32LittleEndian(index.AsSpan(8), block.Length);
        SHA256.HashData(block).CopyTo(index, 32);
        byte[] repacked = [.. minute.Key.Header, .. block, .. index];
        Assert.NotEqual(original, repacked);
        File.WriteAllBytes(path, repacked);
        var digest = SHA256.HashData([.. minute.Key.Header, .. index]);
        Execute($"UPDATE entries SET digest=X'{Convert.ToHexString(digest)}' WHERE name='{minute.Name}'");
        return repacked;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CommitFailurePreservesThePriorGenerationForOfflineReads(bool writerFirst)
    {
        var rows = (await library.GetBarsAsync(SecondDay, M1, Stop)).Rows;
        var minute = library.PreviewCache(b, cancellation: Stop).Items.Single(i => i.Series == "m1");
        var prior = RepackMinute(minute);
        var preview = library.PreviewCache(b, cancellation: Stop);
        Assert.All(library.ManageCache(preview, CacheAction.CheckIntegrity, Stop),
            result => Assert.Equal(CacheOutcome.Verified, result.Outcome));
        long baseline = library.DiskUsage().Bytes;
        FailCommit("m1");
        var results = library.ManageCache(preview, CacheAction.Rebuild, Stop);
        Assert.Contains(results, r => r.Item?.Series == "m1" && r.Outcome == CacheOutcome.Failed);
        Execute("DROP TRIGGER reject_commit");
        File.Delete(second);
        var restart = new LocalMarketData(cache);
        if (writerFirst) restart.ConfigureCache(new(), Stop);
        var offline = await restart.GetBarsAsync(SecondDay, M1, Stop);
        Assert.Equal(rows, offline.Rows);
        Assert.Equal(0, offline.Source.OriginalBytesRead);
        Assert.Equal(prior, File.ReadAllBytes(Target(minute)));
        Assert.Equal(baseline, restart.ConfigureCache(new(), Stop).Bytes);
        Assert.Empty(Directory.GetFiles(cache, "*.retired"));
    }

    [Fact]
    public async Task ReplacementRecoveryWaitsForReadersAndNeverOverwritesAnUnknownOccupant()
    {
        var rows = (await library.GetBarsAsync(SecondDay, M1, Stop)).Rows;
        var minute = library.PreviewCache(b, cancellation: Stop).Items.Single(i => i.Series == "m1");
        var prior = RepackMinute(minute);
        FailCommit("m1");
        var results = library.ManageCache(library.PreviewCache(b, cancellation: Stop), CacheAction.Rebuild, Stop);
        Assert.Contains(results, r => r.Item?.Series == "m1" && r.Outcome == CacheOutcome.Failed);
        Execute("DROP TRIGGER reject_commit");
        string target = Target(minute);
        string backup = Assert.Single(Directory.GetFiles(cache, "*.retired"));
        var restart = new LocalMarketData(cache);
        using (File.OpenHandle(target + ".use", FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite))
        {
            long total = restart.DiskUsage().Bytes;
            Assert.Equal(total, restart.ConfigureCache(new(), Stop).Bytes);
            Assert.Equal(prior, File.ReadAllBytes(backup));
            Assert.False(restart.PreviewCache(b, cancellation: Stop).Items.Single(i => i.Series == "m1").CanRebuild);
        }
        File.Delete(target);
        File.Copy(first, target);
        byte[] occupant = File.ReadAllBytes(target);
        restart.ConfigureCache(new(), Stop);
        Assert.Equal(occupant, File.ReadAllBytes(target));
        Assert.Equal(prior, File.ReadAllBytes(backup));
        // A failed check of an unrelated occupant must not quarantine the backup.
        var check = restart.ManageCache(restart.PreviewCache(b, cancellation: Stop), CacheAction.CheckIntegrity, Stop);
        Assert.Contains(check, r => r.Item?.Series == "m1" && r.Outcome == CacheOutcome.Skipped);
        File.Move(target, Path.Combine(root.FullName, "moved-aside"));
        File.Delete(second);
        Assert.Equal(rows, (await new LocalMarketData(cache).GetBarsAsync(SecondDay, M1, Stop)).Rows);
        Assert.Equal(prior, File.ReadAllBytes(target));
    }

    [Fact]
    public async Task FailedRebuildOfOnlyClearedClockCanRetryFromReadOnlyPreview()
    {
        using var quiet = new SyntheticMboFile(Edge, true, symbol: Symbol);
        quiet.Row('N', eventTime: Edge, receiveTime: Edge);
        File.WriteAllBytes(second, quiet.Compress());
        library.RescanFolders(Stop);
        Assert.Null(Assert.Single((await library.GetBarsAsync(SecondDay, M1, Stop)).Rows).Values);
        var original = library.PreviewCache(b, cancellation: Stop);
        long bytes = Assert.Single(original.Items).Bytes;
        Assert.Equal(CacheOutcome.Cleared, Assert.Single(library.ManageCache(original, CacheAction.Clear, Stop)).Outcome);
        FailCommit("clock");
        var failed = library.ManageCache(library.PreviewCache(b, cancellation: Stop), CacheAction.Rebuild, Stop);
        Assert.Contains(failed, r => r.Item?.Series == "clock" && r.Outcome == CacheOutcome.Failed);
        Execute("DROP TRIGGER reject_commit");
        var restart = new LocalMarketData(cache);
        var before = Directory.GetFiles(cache).ToDictionary(p => p, File.ReadAllBytes);
        var preview = restart.PreviewCache(b, cancellation: Stop);
        var item = Assert.Single(preview.Items);
        Assert.True(item.CanRebuild, item.Protection);
        Assert.True(item.Interrupted);
        Assert.False(item.CanClear);
        Assert.Equal(0, preview.ReclaimableBytes);
        Assert.All(before, pair => Assert.Equal(pair.Value, File.ReadAllBytes(pair.Key)));
        var target = Target(item);
        using (File.OpenHandle(target + ".use", FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite))
        {
            var busy = restart.ManageCache(preview, CacheAction.Rebuild, Stop);
            Assert.Contains(busy, r => r.Item == item && r.Outcome == CacheOutcome.Skipped);
            Assert.Equal(before[target], File.ReadAllBytes(target));
        }
        Assert.Contains(restart.ManageCache(preview, CacheAction.CheckIntegrity, Stop),
            r => r.Item == item && r.Outcome == CacheOutcome.Skipped && r.Detail.Contains("interrupted"));
        Assert.Contains(restart.ManageCache(preview, CacheAction.Rebuild, Stop), r => r.Outcome == CacheOutcome.Rebuilt);
        Assert.Equal(bytes, restart.DiskUsage().Bytes);
        Assert.All(restart.ManageCache(restart.PreviewCache(b, cancellation: Stop), CacheAction.CheckIntegrity, Stop),
            result => Assert.Equal(CacheOutcome.Verified, result.Outcome));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OneContractCannotCertifyARejectedMultiContractRecording(bool unfinished)
    {
        const string other = "NQZ2023";
        void Write(bool invalid)
        {
            using var sample = new SyntheticMboFile(Edge, symbol: Symbol, other: other);
            for (ulong i = 0; i < 5; i++)
                sample.Row('T', price: 100, size: 2, eventTime: Edge + i, receiveTime: Edge + i);
            sample.Row(invalid && !unfinished ? 'X' : 'T', instrument: 8, price: 200, size: 1,
                eventTime: Edge + 5, receiveTime: Edge + 5, flags: invalid && unfinished ? (byte)0 : SyntheticMboFile.Last);
            File.WriteAllBytes(second, sample.Compress());
            library.RescanFolders(Stop);
        }
        Write(false);
        var nq = SecondDay with { Symbol = other };
        var esRows = (await library.GetBarsAsync(SecondDay, M1, Stop)).Rows;
        var nqRows = (await library.GetBarsAsync(nq, M1, Stop)).Rows;
        var prior = library.PreviewCache(b, cancellation: Stop);
        Assert.Equal(4, prior.Items.Count);
        Write(true);
        Assert.Contains(library.ManageCache(prior, CacheAction.CheckIntegrity, Stop),
            r => r.Outcome == CacheOutcome.Unreadable && r.Detail.Contains(unfinished ? "unfinished event" : "record 6"));
        foreach (var request in new[] { SecondDay, nq, SecondDay })
        {
            var restart = new LocalMarketData(cache);
            await Assert.ThrowsAsync<InvalidDataException>(() => restart.GetBarsAsync(request, M1, Stop));
            Assert.Equal(prior.Recordings, restart.PreviewCache(b, cancellation: Stop).Recordings);
            foreach (string symbol in new[] { Symbol, other })
                Assert.NotEqual(RecordingAvailability.Verified, restart.Discover(symbol, Stop).Single(i => i.Path == second).Availability);
        }
        Write(false);
        var restored = new LocalMarketData(cache);
        var results = restored.ManageCache(restored.PreviewCache(b, cancellation: Stop), CacheAction.Rebuild, Stop);
        Assert.Equal(4, results.Count(r => r.Outcome == CacheOutcome.Rebuilt));
        foreach (var (request, rows) in new[] { (SecondDay, esRows), (nq, nqRows) })
        {
            var warm = await restored.GetBarsAsync(request, M1, Stop);
            Assert.Equal(rows, warm.Rows);
            Assert.Equal(0, warm.Source.OriginalBytesRead);
        }
    }

    [Theory]
    [InlineData("decode")]
    [InlineData("publish")]
    public async Task KilledOrdinaryWriterLeavesAccountedStagingWithoutAcceptingReplacement(string stage)
    {
        await library.GetBarsAsync(SecondDay, M1, Stop);
        long baseline = library.DiskUsage().Bytes;
        var prior = library.PreviewCache(b, cancellation: Stop);
        WriteSecond(9);
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(typeof(CacheMaintenanceTests).Assembly.Location);
        start.ArgumentList.Add("-method");
        start.ArgumentList.Add(typeof(CacheWriterProcessTests).FullName + "." + nameof(CacheWriterProcessTests.InterruptedWriterProcess));
        start.Environment["TAU57_TEST_CACHE"] = cache;
        start.Environment["TAU57_TEST_INPUT"] = second;
        start.Environment["TAU57_TEST_STAGE"] = stage;
        using var child = Process.Start(start)!;
        var output = child.StandardOutput.ReadToEndAsync(Stop);
        var error = child.StandardError.ReadToEndAsync(Stop);
        try
        {
            await child.WaitForExitAsync(Stop).WaitAsync(TimeSpan.FromSeconds(30), Stop);
            Assert.True(child.ExitCode == 57, await output + await error);
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
        }
        var files = Directory.GetFiles(cache, "*.tmp");
        Assert.Equal(2, files.Length);
        Assert.All(files, file => Assert.True(new FileInfo(file).Length >= 32));
        var restart = new LocalMarketData(cache);
        Assert.Equal(prior.Recordings, restart.PreviewCache(b, cancellation: Stop).Recordings);
        Assert.Equal(baseline + files.Sum(file => new FileInfo(file).Length), restart.DiskUsage().Bytes);
        Assert.Equal(baseline, restart.ConfigureCache(new(), Stop).Bytes);
        Assert.Empty(Directory.GetFiles(cache, "*.tmp"));
        Assert.Equal(prior.Recordings, restart.PreviewCache(b, cancellation: Stop).Recordings);
    }
}

// Do not create a second disposable fixture in a process that exits without unwinding.
public sealed class CacheWriterProcessTests
{
    [Fact]
    public async Task InterruptedWriterProcess()
    {
        if (Environment.GetEnvironmentVariable("TAU57_TEST_CACHE") is not { } store) return;
        string? stage = Environment.GetEnvironmentVariable("TAU57_TEST_STAGE");
        var client = new LocalMarketData(store, p =>
        {
            if (p.Stage == stage) Environment.Exit(57);
        });
        var start = DateTimeOffset.FromUnixTimeSeconds(1_699_920_000);
        var request = new HistoryRequest("ESZ2023", start, start.AddMinutes(1),
            SourcePath: Environment.GetEnvironmentVariable("TAU57_TEST_INPUT"));
        await client.GetBarsAsync(request, TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
    }
}
