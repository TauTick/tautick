using Microsoft.Data.Sqlite;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento.Tests;

public sealed class FolderDiscoveryTests : IDisposable
{
    private const ulong Start = 1_699_920_000_000_000_000;
    private const string Symbol = "ESZ2023";
    private static readonly DateTimeOffset Day = DateTimeOffset.FromUnixTimeSeconds((long)(Start / 1_000_000_000));
    private static readonly TimeSpan M1 = TimeSpan.FromMinutes(1);
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private readonly string root = Directory.CreateTempSubdirectory("tau-library-").FullName;
    private string Cache => Path.Combine(root, "history");
    private string A => Path.Combine(root, "first");
    private string B => Path.Combine(root, "second");
    private readonly List<HistoryProgress> log = [];
    private LocalMarketData Open() => new(Cache, log.Add, folderDatabase: Path.Combine(root, "folders.sqlite"));
    public void Dispose() => Directory.Delete(root, true);

    private static string Write(string folder, string name, int day, int price = 100, bool unknownEnd = false)
    {
        ulong start = Start + (ulong)day * HistoryProjection.Day;
        using var file = new SyntheticMboFile(start, true, unknownEnd ? null : start + HistoryProjection.Minute, Symbol);
        file.Row('T', price: price, size: 2, eventTime: start, receiveTime: start);
        string path = Path.Combine(Directory.CreateDirectory(folder).FullName, name + ".dbn.zst");
        File.WriteAllBytes(path, file.Compress());
        return path;
    }

    private SqliteConnection Catalog()
    {
        var db = new SqliteConnection($"Data Source={Path.Combine(Cache, "history.sqlite")};Pooling=False");
        db.Open();
        return db;
    }

    [Fact]
    public async Task CaseVariantsKeepTheRegisteredOriginAndOnlyRecheckLiveChangesOnWindows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Checks Windows case-insensitive paths and case-only renames.");
        var path = Write(A, "dÄy", 0);
        var folder = Path.Combine(root, "FIRST");
        var alias = Path.Combine(folder, "DäY.dbn.zst");
        var request = new HistoryRequest(Symbol, Day, Day + M1, SourcePath: path);
        var library = Open();
        library.ChartHeader(path, Token);
        Assert.Equal(new FileInfo(path).Length, Assert.Single(log, p => p.Stage == "register").Count);
        var cursor = (await library.GetBarsAsync(request, M1, Token)).Source.Cursor;
        var pin = await library.PinAsync("saved", request, M1, Token);
        var verified = Assert.Single(library.Discover(Symbol, Token));
        Assert.Equal(RecordingAvailability.Verified, verified.Availability);

        log.Clear();
        library.AddFolder(folder, Token);
        library.AddFolder(A, Token);
        Open().RescanFolders(Token);
        var item = Assert.Single(Assert.Single(Open().FolderInventory(Token)).Files);
        Assert.Equal(FileChange.Unchanged, item.Change);
        Assert.True(item.Verified);
        Assert.Equal(path, item.Header!.Path);
        Assert.Equal(path, Open().ChartHeader(alias, Token).Path);
        var alternate = await Open().GetBarsAsync(request with { SourcePath = alias }, M1, Token);
        Assert.Equal(cursor, alternate.Source.Cursor);
        Assert.Equal(0, alternate.Source.OriginalBytesRead);
        var selected = await Open().GetBarsAsync(request with { SourcePath = null, SourcePaths = [alias] }, M1, Token);
        Assert.Equal(0, selected.Source.OriginalBytesRead);
        Assert.DoesNotContain(log, p => p.Stage == "register");
        Assert.Equal(verified.VerifiedUtc, Assert.Single(Open().Discover(Symbol, Token)).VerifiedUtc);

        File.Move(path, path + ".tmp");
        File.Move(path + ".tmp", alias);
        library.RescanFolders(Token);
        var renamed = Assert.Single(Assert.Single(library.FolderInventory(Token)).Files);
        Assert.Equal(renamed.Change == FileChange.Changed ? new FileInfo(alias).Length : 0,
            log.Where(p => p.Stage == "register").Sum(p => p.Count));
        Assert.Equal(alias, renamed.Path);
        Assert.Equal(path, renamed.Header!.Path);
        Assert.Equal(cursor.Origin.Revision, Assert.Single(library.Discover(Symbol, Token)).Revision);
        // A rename can advance the change time. Only an online read can verify that change.
        var checkedAgain = await library.GetBarsAsync(request with { SourcePath = alias }, M1, Token);
        Assert.Equal(cursor, checkedAgain.Source.Cursor);
        Assert.Equal(!renamed.Verified, checkedAgain.Source.OriginalBytesRead > 0);
        log.Clear();
        library.RescanFolders(Token);
        Assert.True(Assert.Single(Assert.Single(library.FolderInventory(Token)).Files).Verified);
        Assert.DoesNotContain(log, p => p.Stage == "register");
        Assert.Equal(0, (await Open().GetBarsAsync(request with { SourcePath = null, AsOf = cursor }, M1, Token)).Source.OriginalBytesRead);
        Assert.Equal(0, (await Open().GetBarsAsync(pin.Request(), M1, Token)).Source.OriginalBytesRead);
        Assert.Equal(0, (await Open().GetBarsAsync(request, M1, Token)).Source.OriginalBytesRead);
        Assert.Equal(path, Assert.Single(library.RegisterFolder(folder, Token)).Path);
        Assert.Equal(RecordingAvailability.Verified, Assert.Single(library.Discover(Symbol, Token)).Availability);
        using var db = Catalog();
        using var count = db.CreateCommand();
        count.CommandText = "SELECT count(*) FROM recordings";
        Assert.Equal(1L, count.ExecuteScalar());
        count.CommandText = "SELECT count(*) FROM recording_observations WHERE path<>''";
        Assert.Equal(1L, count.ExecuteScalar());
    }

    [Fact]
    public async Task ExistingWindowsCatalogKeepsWarmSelectionAcrossResearchReopenAndDiscovery()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Checks upgrading a Windows catalog with multiple path spellings.");
        var path = Write(A, "day", 0);
        var folder = Path.Combine(root, "FIRST");
        var alias = Path.Combine(folder, "day.dbn.zst");
        var request = new HistoryRequest(Symbol, Day, Day + M1, SourcePath: path);
        var library = Open();
        library.RegisterFile(path, Token);
        var reference = await library.CaptureResearchAsync(request, 0, 1, "saved", Token);
        var cursor = (await library.GetBarsAsync(request, M1, Token)).Source.Cursor;
        // Simulate the former schema with a redundant header-only registration.
        using (var db = Catalog())
        using (var setup = db.CreateCommand())
        {
            setup.CommandText = """
                DROP TABLE windows_recording_paths;
                INSERT INTO recordings SELECT $alias,day,json_set(header,'$.Path',$alias),registered_stamp,NULL
                    FROM recordings WHERE path=$path;
                """;
            setup.Parameters.AddWithValue("$path", path);
            setup.Parameters.AddWithValue("$alias", alias);
            setup.ExecuteNonQuery();
        }
        log.Clear();
        Open().AddFolder(folder, Token);
        Assert.DoesNotContain(log, p => p.Stage == "register");
        Assert.True(Assert.Single(Assert.Single(Open().FolderInventory(Token)).Files).Verified);
        Assert.Equal(path, Assert.Single(Open().Discover(Symbol, Token)).Path);
        var saved = await Open().GetBarsAsync(request with { SourcePath = null, AsOf = cursor }, M1, Token);
        Assert.Equal(cursor, saved.Source.Cursor);
        Assert.Equal(0, saved.Source.OriginalBytesRead);
        var research = await Open().ReopenResearchAsync(reference, [alias, path], Token);
        Assert.Equal(cursor.Origin, research.LocalCursor.Origin);
        Assert.Equal(100, (await research.GetBarsAsync(M1, Token)).Rows[0].Values!.Open);
    }

    [Fact]
    public async Task FolderThenDirectOpenMatchesOnlyEquivalentPaths()
    {
        var path = Write(A, "day", 0);
        var alias = Path.Combine(A, "DAY.dbn.zst");
        var copy = Path.Combine(Directory.CreateDirectory(B).FullName, "day.dbn.zst");
        File.Copy(path, copy);
        if (!OperatingSystem.IsWindows()) File.Copy(path, alias);
        var library = Open();
        library.AddFolder(A, Token);
        library.AddFolder(B, Token);
        var expected = OperatingSystem.IsWindows() ? 2 : 3;
        Assert.Equal(expected, log.Count(p => p.Stage == "register" && p.Count > 0));
        Assert.Equal(OperatingSystem.IsWindows() ? path : alias, library.ChartHeader(alias, Token).Path);
        var request = new HistoryRequest(Symbol, Day, Day + M1, SourcePath: alias);
        var opened = await library.GetBarsAsync(request, M1, Token);
        Assert.True(opened.Source.OriginalBytesRead > 0);
        log.Clear();
        Open().RescanFolders(Token);
        Assert.DoesNotContain(log, p => p.Stage == "register");
        Assert.Equal(expected, library.Discover(Symbol, Token).Count);
        var files = library.FolderInventory(Token).SelectMany(f => f.Files).ToArray();
        Assert.Equal(expected, files.Length);
        Assert.Equal(opened.Source.Cursor.Origin.Path, Assert.Single(files, f => f.Verified).Path);
        var other = await Open().GetBarsAsync(request with { SourcePath = path }, M1, Token);
        Assert.Equal(OperatingSystem.IsWindows(), other.Source.OriginalBytesRead == 0);
    }

    [Fact]
    public async Task IncrementalRegistrationKeepsConflictsWarmDaysAndPinnedRevisions()
    {
        string warm = Write(A, "keep", 0), replace = Write(A, "replace", 1), remove = Write(A, "remove", 2);
        string conflict = Write(B, "other", 0, 42, unknownEnd: true);
        File.WriteAllBytes(Path.Combine(B, "sibling.definition.dbn.zst"), [1, 2]);
        Write(Path.Combine(B, "nested"), "skip", 4);
        var library = Open();
        library.AddFolder(A, Token);
        library.AddFolder(B, Token);
        Assert.Equal(4, log.Count(p => p.Stage == "register" && p.Count > 0));
        Assert.All(library.Discover(Symbol, Token), row =>
        {
            Assert.Null(row.Revision);
            Assert.False(row.CoverageChecked);
        });
        Assert.Empty(Directory.GetFiles(Cache, "*.bin"));
        var initial = Open().FolderInventory(Token);
        Assert.Equal(2, initial.Count);
        Assert.All(initial.SelectMany(f => f.Files), f => Assert.Equal(FileChange.New, f.Change));
        Assert.Null(Assert.Single(initial[1].Files).Header!.DeclaredEnd);
        var request = new HistoryRequest(Symbol, Day, Day + M1, SourcePath: warm);
        var pinned = await library.PinAsync("old", new(Symbol, Day.AddDays(1), Day.AddDays(1) + M1, SourcePath: replace), M1, Token);
        var first = await library.GetBarsAsync(request, M1, Token);
        string[] CacheState() => Directory.GetFiles(Cache, "*.bin").Order()
            .Select(p => p + File.GetLastWriteTimeUtc(p).Ticks).ToArray();
        var prepared = CacheState();
        Assert.NotEmpty(prepared);
        log.Clear();
        library = Open();
        library.AddFolder(Path.Combine(A, "."), Token);
        library.RescanFolders(Token);
        Assert.All(log, p => Assert.Contains(p.Stage, new[] { "scan", "folder", "publish" }));
        Assert.Equal(2, library.FolderInventory(Token).Count);
        Assert.All(library.FolderInventory(Token).SelectMany(f => f.Files), f => Assert.Equal(FileChange.Unchanged, f.Change));

        string added = Write(B, "added", 3);
        var modified = File.GetLastWriteTimeUtc(replace);
        File.Move(Write(A, "temp", 1, 202), replace, true);
        File.SetLastWriteTimeUtc(replace, modified);
        File.Delete(remove);
        log.Clear();
        library.RescanFolders(Token);
        Assert.Equal(new[] { replace, added }, log.Where(p => p.Stage == "register").Select(p => p.Path));
        var files = Open().FolderInventory(Token).SelectMany(f => f.Files).ToDictionary(f => f.Path);
        Assert.Equal(5, files.Count);
        Assert.Equal(FileChange.Missing, files[remove].Change);
        Assert.Equal(FileChange.New, files[added].Change);
        Assert.Equal(FileChange.Unchanged, files[conflict].Change);
        Assert.Equal(FileChange.Changed, files[replace].Change);
        Assert.False(files[replace].Verified);
        Assert.True(files[warm].Verified);
        Assert.Equal(prepared, CacheState());
        log.Clear();
        library.RescanFolders(Token);
        Assert.DoesNotContain(log, p => p.Stage == "register");
        var discovered = library.Discover(Symbol, Token);
        Assert.Equal(5, discovered.Count);
        Assert.Equal(RecordingAvailability.Changed, discovered.Single(f => f.Path == replace).Availability);
        Assert.Equal(pinned.Cursor.Origin.Revision, discovered.Single(f => f.Path == replace).Revision);
        var reopened = await library.GetBarsAsync(request, M1, Token);
        Assert.Equal(first.Source.Cursor, reopened.Source.Cursor);
        Assert.Equal(0, reopened.Source.OriginalBytesRead);
        var replacement = await library.GetBarsAsync(new(Symbol, Day.AddDays(1), Day.AddDays(1) + M1, SourcePath: replace), M1, Token);
        Assert.NotEqual(pinned.Cursor.Origin, replacement.Source.Cursor.Origin);
        Assert.Equal(202, replacement.Rows[0].Values!.Open);
        var saved = await Open().GetBarsAsync(pinned.Request(), M1, Token);
        Assert.Equal(100, saved.Rows[0].Values!.Open);
        Assert.Equal(0, saved.Source.OriginalBytesRead);
    }

    [Fact]
    public void OfflineAndMalformedInputsKeepGoodHeadersAndRecoverIndependently()
    {
        var good = Write(A, "good", 0);
        var broken = Write(B, "bad", 1);
        var other = Write(B, "good", 2);
        var library = Open();
        library.RegisterFile(other, Token);
        library.AddFolder(A, Token);
        library.AddFolder(B, Token);
        Directory.Move(A, A + ".offline");
        File.WriteAllBytes(broken, [1, 2, 3]);
        library.RescanFolders(Token);
        var report = Open().FolderInventory(Token);
        Assert.Equal(FolderScanState.Unavailable, report[0].State);
        Assert.NotEmpty(report[0].Problem!);
        Assert.Equal(good, Assert.Single(report[0].Files).Path);
        Assert.NotEqual(FileChange.Missing, report[0].Files[0].Change);
        var file = report[1].Files.Single(f => f.Path == broken);
        Assert.Equal(FileChange.Unreadable, file.Change);
        Assert.NotNull(file.Header);
        Assert.NotEmpty(file.Problem!);
        Assert.Equal(FileChange.Unchanged, report[1].Files.Single(f => f.Path == other).Change);
        Directory.Move(A + ".offline", A);
        Write(B, "bad", 1);
        library.RescanFolders(Token);
        Assert.All(library.FolderInventory(Token), f => Assert.Equal(FolderScanState.Complete, f.State));
        Assert.Equal(3, library.Discover(Symbol, Token).Count);
        Directory.Delete(Cache, true);
        Assert.All(Open().FolderInventory(Token), f => Assert.Equal(FolderScanState.Pending, f.State));
        Open().RescanFolders(Token);
        Assert.Equal(3, Open().Discover(Symbol, Token).Count);
    }

    [Fact]
    public void ReadsOnlyHeaderPrefixAndReusesUnverifiedMetadata()
    {
        string path = Write(A, "header", 0);
        // A valid small DBN frame followed by a deliberately invalid, large payload.
        // Attempting to consume the recording would fail instead of registering it.
        using (var stream = File.OpenWrite(path)) stream.SetLength(4 * 1024 * 1024);
        var library = Open();
        library.AddFolder(A, Token);
        var read = Assert.Single(log, p => p.Stage == "register");
        Assert.InRange(read.Count, 1, new FileInfo(path).Length - 1);
        Assert.Null(Assert.Single(library.Discover(Symbol, Token)).Revision);
        log.Clear();
        Open().RescanFolders(Token);
        Assert.DoesNotContain(log, p => p.Stage == "register");
        Assert.Equal(FileChange.Unchanged, Assert.Single(Assert.Single(Open().FolderInventory(Token)).Files).Change);
    }

    [Fact]
    public void OlderScanCannotOverwriteACompletedRetry()
    {
        var path = Write(A, "first", 0);
        var retry = new LocalMarketData(Cache);
        var older = new LocalMarketData(Cache, progress =>
        {
            if (progress.Stage != "publish") return;
            Write(A, "first", 1);
            retry.RescanFolders(Token);
        });
        older.AddFolder(A, Token);
        var current = Assert.Single(Assert.Single(retry.FolderInventory(Token)).Files);
        Assert.Equal(path, current.Path);
        Assert.Equal(Start + HistoryProjection.Day, current.Header!.DeclaredStart);
        Assert.Equal(current.Header.DeclaredStart, Assert.Single(retry.Discover(Symbol, Token)).DeclaredStart);
    }

    [Fact]
    public void CancelKeepsPriorFolderAndRetryPublishesOnce()
    {
        string original = Write(A, "old", 0);
        var library = Open();
        library.AddFolder(A, Token);
        File.Delete(original);
        for (int i = 1; i <= 30; i++) Write(A, $"day{i}", i);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var scan = new LocalMarketData(Cache, p =>
        {
            if (p.Stage == "scan" && p.Count == 10) stop.Cancel();
        }, folderDatabase: Path.Combine(root, "folders.sqlite"));
        Assert.Throws<OperationCanceledException>(() => scan.RescanFolders(stop.Token));
        var prior = Assert.Single(Open().FolderInventory(Token));
        Assert.Equal(FolderScanState.Canceled, prior.State);
        Assert.Equal(original, Assert.Single(prior.Files).Path);
        Assert.Equal(original, Assert.Single(library.Discover(Symbol, Token)).Path);
        library.RescanFolders(Token);
        var complete = Assert.Single(Open().FolderInventory(Token));
        Assert.Equal(FolderScanState.Complete, complete.State);
        Assert.Equal(30, complete.Files.Count(f => f.Change == FileChange.New));
        Assert.Equal(FileChange.Missing, complete.Files.Single(f => f.Path == original).Change);
        Assert.Equal(31, library.Discover(Symbol, Token).Count);
    }
}
