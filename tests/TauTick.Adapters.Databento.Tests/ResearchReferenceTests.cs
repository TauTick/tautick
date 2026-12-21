using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TauTick.MarketData;
using TauTick.Replay;
using static TauTick.Adapters.Databento.Tests.SyntheticMboFile;

namespace TauTick.Adapters.Databento.Tests;

public sealed class ResearchReferenceTests : IDisposable
{
    private const ulong Edge = 1_699_920_000_000_000_000;
    private const ulong Minute = HistoryProjection.Minute;
    private readonly string root = Directory.CreateTempSubdirectory("tau-research-").FullName;
    private string Inputs => Path.Combine(root, "inputs");
    private string Cache => Path.Combine(root, "cache");
    private string Store => Path.Combine(root, "research.sqlite");
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly DateTimeOffset Midnight = DateTimeOffset.FromUnixTimeSeconds((long)(Edge / 1_000_000_000));
    private static HistoryRequest Selection(string symbol = "ESZ2023") => new(symbol, Midnight.AddMinutes(-1), Midnight.AddMinutes(5));
    public void Dispose() => Directory.Delete(root, true);

    private LocalMarketData Create(string symbol = "ESZ2023")
    {
        Directory.CreateDirectory(Inputs);
        using (var file = new SyntheticMboFile(Edge - HistoryProjection.Day, symbol: symbol))
        {
            file.Row('T', price: 100, size: 4, eventTime: Edge - 1, receiveTime: Edge - 1);
            File.WriteAllBytes(Path.Combine(Inputs, "z.dbn.zst"), file.Compress());
        }
        using (var file = new SyntheticMboFile(Edge, symbol: symbol))
        {
            file.Row('N', eventTime: Edge, receiveTime: Edge);
            file.Row('T', price: 99, size: 2, flags: 0, eventTime: Edge - 1, receiveTime: Edge + 1);
            file.Row('T', price: 101, size: 3, flags: 0, eventTime: Edge - 1, receiveTime: Edge + 1);
            file.Row('N', eventTime: Edge, receiveTime: Edge + 1);
            file.Row('T', price: 102, size: 11, eventTime: Edge - 1, receiveTime: Edge + 1);
            file.Row('N', eventTime: Edge + 2 * Minute, receiveTime: Edge + 2 * Minute);
            file.Row('N', flags: Gap | Last, eventTime: Edge + 3 * Minute, receiveTime: Edge + 3 * Minute);
            file.Row('T', price: 106, size: 2, eventTime: Edge + 4 * Minute, receiveTime: Edge + 4 * Minute);
            File.WriteAllBytes(Path.Combine(Inputs, "a.dbn.zst"), file.Compress());
        }
        var reader = new LocalMarketData(Cache);
        reader.RegisterFolder(Inputs, Token);
        return reader;
    }

    [Theory]
    [InlineData(0, 1, 4)]
    [InlineData(1, 1, 4)]
    [InlineData(1, 4, 9)]
    [InlineData(1, 5, 20)]
    public async Task RelocationRebuildPreservesExactEventTradesBothCandlesAndOrigins(int segment, long record, long volume)
    {
        var reader = Create();
        var reference = await reader.CaptureResearchAsync(Selection(), segment, record, "visible volume", Token);
        Assert.Equal(volume, reference.Observation.VisibleTradeVolume);
        var store = new ResearchReferenceStore(Store);
        store.Save("event", reference, Token);
        var full = await reader.GetBarsAsync(Selection(), TimeSpan.FromMinutes(1), Token);
        var originalQuery = Selection() with { AsOf = new(full.Source.Segments[segment].Origin, record,
            full.Source.Cursor.FirstDay) };
        var before = await reader.GetTradesAsync(originalQuery, Token);
        var candles = new List<HistoryBatch<TimeBarInterval>>();
        foreach (var width in new[] { TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(1) })
            candles.Add(await reader.GetBarsAsync(originalQuery, width, Token));
        string moved = Path.Combine(root, "moved");
        Directory.Move(Inputs, moved);
        File.Move(Path.Combine(moved, "z.dbn.zst"), Path.Combine(moved, "renamed.bin"));
        Directory.Delete(Cache, true);
        reader = new LocalMarketData(Cache);
        var reopened = await reader.ReopenResearchAsync(store.Read("event"), Directory.GetFiles(moved), Token);
        Assert.Equal(reference.Event, reopened.Reference.Event);
        Assert.Equal(reference.Observation, reopened.Reference.Observation);
        var after = await reopened.GetTradesAsync(Token);
        var ordinary = await reader.GetTradesAsync(Selection() with { AsOf = reopened.LocalCursor }, Token);
        Assert.Equal(Trades(after), Trades(ordinary));
        Assert.Equal(Trades(before), Trades(after));
        Assert.Equal(before.Source.Coverage, after.Source.Coverage);
        for (int i = 0; i < candles.Count; i++)
        {
            var bars = await reopened.GetBarsAsync(i == 0 ? TimeSpan.FromSeconds(15) : TimeSpan.FromMinutes(1), Token);
            Assert.Equal(Bars(candles[i]), Bars(bars));
        }
        var cached = await reopened.GetTradesAsync(Token);
        Assert.Equal(0, cached.Source.OriginalBytesRead);
        Assert.NotEqual(before.Source.Cursor.SelectionRevision, reopened.LocalCursor.SelectionRevision);
        Assert.Equal(reference.Dataset.ComputeId(), (await reader.ReopenResearchAsync(reference, Directory.GetFiles(moved), Token)).Reference.Dataset.ComputeId());
    }

    private static string[] Trades(HistoryBatch<PublishedTrade> batch) => batch.Rows.Select(t => JsonSerializer.Serialize(new
    { t.Print, t.VisibleAt, Revision = t.Origin?.Revision ?? batch.Source.Revision })).ToArray();
    private static string[] Bars(HistoryBatch<TimeBarInterval> batch) => batch.Rows.Select(b => JsonSerializer.Serialize(
        b with { CorrectionOrigin = b.CorrectionRecord.HasValue ? new("", b.CorrectionOrigin?.Revision ?? batch.Source.Revision) : null })).ToArray();

    [Fact]
    public async Task MissingAndDamagedNonFinalInputsNeverSubstituteAndRestorationNeedsNoReferenceEdit()
    {
        var reader = Create();
        var reference = await reader.CaptureResearchAsync(Selection(), 1, 4, "offline observation", Token);
        var store = new ResearchReferenceStore(Store);
        store.Save("saved", reference, Token);
        string first = Path.Combine(Inputs, "z.dbn.zst");
        byte[] bytes = File.ReadAllBytes(first);
        var stamp = File.GetLastWriteTimeUtc(first);
        var changed = bytes.ToArray(); changed[^1] ^= 1;
        File.WriteAllBytes(first, changed); File.SetLastWriteTimeUtc(first, stamp);
        var failure = await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReopenResearchAsync(reference, Directory.GetFiles(Inputs), Token));
        Assert.Contains(reference.Dataset.Segments[0].Revision, failure.Message);
        File.Delete(first); Directory.Delete(Cache, true);
        var offline = store.Read("saved");
        Assert.Equal(reference.Event, offline.Event);
        Assert.Equal(reference.Observation, offline.Observation);
        Assert.Equal(reference.Dataset.ComputeId(), offline.Dataset.ComputeId());
        failure = await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReopenResearchAsync(offline, Directory.GetFiles(Inputs), Token));
        Assert.Contains("segment 0", failure.Message);
        File.WriteAllBytes(Path.Combine(Inputs, "restored-copy"), bytes);
        await reader.ReopenResearchAsync(offline, Directory.GetFiles(Inputs), Token);
    }

    [Fact]
    public async Task EverySelectedRevisionIsRequiredEvenAfterSavedEvent()
    {
        var reader = Create();
        var reference = await reader.CaptureResearchAsync(Selection(), 0, 1, "before second input", Token);
        File.Delete(Path.Combine(Inputs, "a.dbn.zst"));
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReopenResearchAsync(reference, Directory.GetFiles(Inputs), Token));
        Assert.Contains(reference.Dataset.Segments[1].Revision, ex.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(999)]
    public async Task RejectsNonCompletedPositions(long record)
    {
        var reader = Create();
        var expected = record == 999 ? typeof(ArgumentOutOfRangeException) : typeof(InvalidDataException);
        await Assert.ThrowsAsync(expected, () => reader.CaptureResearchAsync(Selection(), 1, record, "invalid", Token));
        var valid = await reader.CaptureResearchAsync(Selection(), 1, 4, "valid", Token);
        var changed = valid with { Event = valid.Event with { Position = valid.Event.Position with { Record = record } } };
        await Assert.ThrowsAsync(expected, () => reader.ReopenResearchAsync(changed, Directory.GetFiles(Inputs), Token));
    }

    [Fact]
    public async Task RejectsInvalidSegmentsAndMismatchedInspectionClocks()
    {
        var reader = Create();
        foreach (int ordinal in new[] { -2, 2 })
            await Assert.ThrowsAsync<InvalidDataException>(() => reader.CaptureResearchAsync(Selection(), ordinal, 4, "invalid", Token));
        var reference = await reader.CaptureResearchAsync(Selection(), 1, 4, "valid", Token);
        var changed = reference with { Event = reference.Event with
        { Position = reference.Event.Position with { ReceiveNanoseconds = reference.Event.Position.ReceiveNanoseconds + 1 } } };
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReopenResearchAsync(changed, Directory.GetFiles(Inputs), Token));
        var later = await reader.CaptureResearchAsync(Selection(), 1, 5, "later", Token);
        Assert.Equal(reference.Event.DatasetId, later.Event.DatasetId);
        Assert.NotEqual(reference.Observation.VisibleTradeVolume, later.Observation.VisibleTradeVolume);
    }

    [Fact]
    public async Task DefinitionsTravelAsEvidenceAndDeclaredYearIsExplicit()
    {
        var reader = Create("ESZ3");
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.CaptureResearchAsync(Selection("ESZ3"), 1, 4, "unresolved", Token));
        var declared = await reader.CaptureResearchAsync(Selection("ESZ3"), 1, 4, "declared", Token, 2023);
        Assert.Equal(2023, declared.Dataset.DeclaredContractYear);
        SyntheticDefinition.Write(Path.Combine(Inputs, "instrument.definition.dbn.zst"), "ESZ3", 7, 2023, 12,
            Edge - HistoryProjection.Day, 250_000_000);
        var reference = await reader.CaptureResearchAsync(Selection("ESZ3"), 1, 4, "definition", Token);
        Assert.Single(reference.Dataset.Definitions);
        Assert.NotEqual(declared.Dataset.ComputeId(), reference.Dataset.ComputeId());
        File.Delete(Path.Combine(Inputs, "instrument.definition.dbn.zst"));
        Directory.Delete(Cache, true);
        await reader.ReopenResearchAsync(reference, Directory.GetFiles(Inputs), Token);
    }

    [Fact]
    public async Task StoreIsAppendOnlyAndReportsUnsupportedVersionsAndFailedWrites()
    {
        var reference = await Create().CaptureResearchAsync(Selection(), 1, 4, "committed", Token);
        var store = new ResearchReferenceStore(Store);
        store.Save("one", reference, Token);
        Assert.Throws<SqliteException>(() => store.Save("one", reference, Token));
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => store.Save("two", reference, canceled.Token));
        Assert.Equal(reference.Event, store.Read("one").Event);
        Assert.Throws<KeyNotFoundException>(() => store.Read("two"));
        Assert.Throws<NotSupportedException>(() => store.Save("unsupported", reference with { Version = 99 }, Token));
        Assert.Throws<NotSupportedException>(() => store.Save("unsupported", reference with { Dataset = reference.Dataset with { Version = 99 } }, Token));
        Assert.ThrowsAny<Exception>(() => new ResearchReferenceStore(Inputs).Save("failed", reference, Token));
        using var db = new SqliteConnection($"Data Source={Store};Pooling=False"); db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TRIGGER reject_write BEFORE INSERT ON research_references
            WHEN NEW.name='failed-insert' BEGIN SELECT RAISE(ABORT,'simulated write failure'); END;
            """;
        command.ExecuteNonQuery();
        Assert.Throws<SqliteException>(() => store.Save("failed-insert", reference, Token));
        Assert.Equal(reference.Observation, store.Read("one").Observation);
        Assert.Throws<KeyNotFoundException>(() => store.Read("failed-insert"));
        command.CommandText = "UPDATE research_references SET version=99 WHERE name='one'"; command.ExecuteNonQuery();
        Assert.Throws<NotSupportedException>(() => store.Read("one"));
        command.CommandText = "UPDATE research_references SET version=1,payload=zeroblob(128) WHERE name='one'";
        command.ExecuteNonQuery();
        Assert.Throws<InvalidDataException>(() => store.Read("one"));
    }

    [Fact]
    public async Task CliReopensInFreshProcessAfterDeletingCatalogAndRenamingFiles()
    {
        Create();
        var saved = await Cli("save", Store, "one", Cache, "ESZ2023", "2023-11-13T23:59Z", "2023-11-14T00:05Z", "1", "4", "CLI reference");
        Assert.Equal(0, saved.Code);
        var original = await Cli("reopen", Store, "one", Cache, Inputs);
        Assert.Equal(0, original.Code);
        var moved = Path.Combine(root, "elsewhere"); Directory.Move(Inputs, moved);
        File.Move(Path.Combine(moved, "z.dbn.zst"), Path.Combine(moved, "first-renamed.dbn.zst"));
        Directory.Delete(Cache, true);
        var reopened = await Cli("reopen", Store, "one", Cache, moved);
        Assert.True(reopened.Code == 0, reopened.Log);
        string Normalize(string text) => text.Replace(Inputs, "INPUT").Replace(moved, "INPUT").Replace("first-renamed.dbn.zst", "z.dbn.zst");
        var beforeRows = original.Output.Split('\n')[..^2];
        var afterRows = reopened.Output.Split('\n')[..^2];
        Assert.Equal(Normalize(string.Join('\n', beforeRows)), Normalize(string.Join('\n', afterRows)));
        Directory.Delete(moved, true); Directory.Delete(Cache, true);
        Assert.Equal(saved.Output, (await Cli("inspect", Store, "one")).Output);
    }

    [Fact]
    public async Task KilledWriterRollsBackWithoutLosingCommittedReference()
    {
        var reference = await Create().CaptureResearchAsync(Selection(), 1, 4, "committed before crash", Token);
        var store = new ResearchReferenceStore(Store);
        store.Save("one", reference, Token);
        string ready = Path.Combine(root, "ready");
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(typeof(ResearchReferenceTests).Assembly.Location);
        start.ArgumentList.Add("-method");
        start.ArgumentList.Add("TauTick.Adapters.Databento.Tests.ResearchReferenceTests.CrashWriterProcess");
        start.Environment["TAU47_CRASH_STORE"] = Store;
        start.Environment["TAU47_CRASH_READY"] = ready;
        using var child = Process.Start(start)!;
        var output = child.StandardOutput.ReadToEndAsync(Token);
        var error = child.StandardError.ReadToEndAsync(Token);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            while (!File.Exists(ready) && !child.HasExited) await Task.Delay(20, timeout.Token);
            Assert.False(child.HasExited, child.HasExited ? await output + await error : null);
            Assert.True(File.Exists(Store + "-journal"));
            child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync(Token);
            // A fresh CLI process recovers the hot journal before reading the durable prefix.
            var reopened = await Cli("inspect", Store, "one");
            Assert.True(reopened.Code == 0, reopened.Log);
            Assert.Equal(reference.Event, store.Read("one").Event);
            Assert.Throws<KeyNotFoundException>(() => store.Read("uncommitted"));
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync(Token);
        }
    }

    [Fact]
    public async Task CrashWriterProcess()
    {
        if (Environment.GetEnvironmentVariable("TAU47_CRASH_STORE") is not { } path) return;
        using var db = new SqliteConnection($"Data Source={path};Pooling=False"); db.Open();
        using var setup = db.CreateCommand();
        setup.CommandText = "PRAGMA journal_mode=DELETE; PRAGMA synchronous=EXTRA; PRAGMA cache_size=1";
        setup.ExecuteNonQuery();
        using var tx = db.BeginTransaction();
        using var command = db.CreateCommand(); command.Transaction = tx;
        command.CommandText = """
            UPDATE research_references SET payload=zeroblob(1048576) WHERE name='one';
            INSERT INTO research_references VALUES ('uncommitted',1,zeroblob(1048576),zeroblob(32));
            """;
        command.ExecuteNonQuery();
        File.WriteAllText(Environment.GetEnvironmentVariable("TAU47_CRASH_READY")!, "uncommitted pages spilled");
        await Task.Delay(Timeout.Infinite, Token);
    }

    internal static async Task<(int Code, string Output, string Log)> Cli(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(typeof(ReplayCommand).Assembly.Location); start.ArgumentList.Add("research");
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(Token); var stderr = process.StandardError.ReadToEndAsync(Token);
        await process.WaitForExitAsync(Token);
        return (process.ExitCode, await stdout, await stderr);
    }
}
