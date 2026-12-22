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

    [Fact]
    public async Task ExportedResearchCursorBindsEveryDayAmongAlternativesAndSurvivesEviction()
    {
        var reader = Create();
        var reference = await reader.CaptureResearchAsync(Selection(), 1, 4, "late publication", Token);
        var store = new ResearchReferenceStore(Store);
        store.Save("exact", reference, Token);
        foreach (var time in new[] { Edge - HistoryProjection.Day, Edge })
        {
            using var other = new SyntheticMboFile(time, symbol: "ESZ2023");
            other.Row('T', price: 999, size: 100, eventTime: time, receiveTime: time);
            File.WriteAllBytes(Path.Combine(Inputs, $"0-{time}.dbn.zst"), other.Compress());
        }
        reader.RegisterFolder(Inputs, Token);
        Assert.Equal(0, reader.ConfigureCache(new(DiskBytes: 0), Token).Bytes);
        Assert.Equal(reference.Event, store.Read("exact").Event);
        reader.ConfigureCache(new(), Token);
        var rebound = await reader.ReopenResearchAsync(store.Read("exact"), Directory.GetFiles(Inputs), Token);
        var cursor = JsonSerializer.Serialize(rebound.LocalCursor);
        var cli = await HistoryCli.Run(["trades", Cache, "ESZ2023", "2023-11-13T23:59Z", "2023-11-14T00:05Z",
            "--cursor", cursor]);
        Assert.Equal(3, cli.Report.GetProperty("count").GetInt32());
        var saved = Selection() with { AsOf = JsonSerializer.Deserialize<HistoryCursor>(cursor) };
        var trades = await reader.GetTradesAsync(saved, Token);
        Assert.Equal(9, trades.Rows.Sum(t => (long)t.Print.Quantity));
        Assert.Equal(reference.Dataset.Segments.Select(s => s.Revision), trades.Source.Segments.Select(s => s.Origin.Revision));
        File.Copy(Path.Combine(Inputs, $"0-{Edge - HistoryProjection.Day}.dbn.zst"), Path.Combine(Inputs, "z.dbn.zst"), true);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => reader.GetTradesAsync(saved, Token));
        Assert.Contains(reference.Dataset.Segments[0].Revision, error.Message);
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

    private static byte[] Recording(int price)
    {
        using var file = new SyntheticMboFile(Edge, symbol: "ESZ2023");
        file.Row('T', price: price, size: 2, eventTime: Edge, receiveTime: Edge);
        file.Row('N', eventTime: Edge + Minute, receiveTime: Edge + Minute);
        return file.Compress();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedHeaderAfterHashInvalidatesOnlyItsOwnObservation(bool newerVerification)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows denies in-place writes while verification holds the recording open.");
        string path = Path.Combine(root, "first.dbn.zst");
        var original = Recording(101);
        var replacement = Enumerable.Range(120, 500).Select(Recording).First(b => b.Length == original.Length);
        File.WriteAllBytes(path, original);
        var stamp = File.GetLastWriteTimeUtc(path);
        var query = new HistoryRequest("ESZ2023", Midnight, Midnight.AddMinutes(1));
        var library = new LocalMarketData(Cache);
        library.RegisterFile(path, Token);
        var reference = await library.CaptureResearchAsync(query, 0, 1, "original trade", Token);
        var reopened = await library.ReopenResearchAsync(reference, [path], Token);
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var checker = new LocalMarketData(Cache, progress =>
        {
            if (progress.Stage != "verify" || progress.Count != original.Length) return;
            read.TrySetResult();
            Assert.True(resume.Wait(TimeSpan.FromSeconds(15), Token));
        });
        var check = checker.GetTradesAsync(query with { CheckIntegrity = true }, Token);
        try
        {
            await read.Task.WaitAsync(TimeSpan.FromSeconds(15), Token);
            // The hash reader has the original bytes. Its next header read
            // will see the damaged recording on that very same open handle.
            File.WriteAllBytes(path, new byte[original.Length]);
            File.SetLastWriteTimeUtc(path, stamp);
            if (newerVerification)
            {
                File.Move(path, path + ".damaged");
                File.WriteAllBytes(path, replacement);
                File.SetLastWriteTimeUtc(path, stamp);
                await library.GetTradesAsync(query with { CheckIntegrity = true }, Token);
            }
        }
        finally { resume.Set(); }
        await Assert.ThrowsAsync<ZstdSharp.ZstdException>(() => check);
        if (!newerVerification)
        {
            File.WriteAllBytes(path, replacement);
            File.SetLastWriteTimeUtc(path, stamp);
        }
        var restarted = new LocalMarketData(Cache);
        var info = Assert.Single(restarted.Discover(query.Symbol, Token));
        Assert.Equal(newerVerification ? RecordingAvailability.Verified : RecordingAvailability.Changed, info.Availability);
        var actual = await restarted.GetTradesAsync(query, Token);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(replacement)), actual.Source.Revision);
        Assert.Equal(newerVerification, actual.Source.OriginalBytesRead == 0);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => reopened.GetTradesAsync(Token));
        Assert.Contains(reference.Dataset.Segments[0].Revision, error.Message);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public async Task ResearchRejectsOnlyTheCopyWhoseHeaderFailsAfterHash(int pass, bool hasBackup)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows denies in-place writes while verification holds the recording open.");
        var library = Create();
        var reference = await library.CaptureResearchAsync(Selection(), 1, 4, "late publication", Token);
        string path = Path.Combine(Inputs, "a.dbn.zst");
        var stamp = File.GetLastWriteTimeUtc(path);
        string copy = path + ".copy";
        if (hasBackup) File.Copy(path, copy);
        int seen = 0;
        var checker = new LocalMarketData(Cache, progress =>
        {
            if (progress.Stage != "research-hashed" || progress.Path != path || ++seen != pass) return;
            File.WriteAllBytes(path, new byte[progress.Count]);
            File.SetLastWriteTimeUtc(path, stamp);
        });
        var open = checker.ReopenResearchAsync(reference, Directory.GetFiles(Inputs).Order(StringComparer.Ordinal), Token);
        if (hasBackup)
        {
            var rebound = await open;
            Assert.Equal(copy, rebound.LocalCursor.Origin.Path);
            var trades = await library.GetTradesAsync(Selection() with { AsOf = rebound.LocalCursor }, Token);
            Assert.Equal(9, trades.Rows.Sum(t => (long)t.Print.Quantity));
            Assert.Equal(RecordingAvailability.Verified, Assert.Single(library.Discover(reference.Dataset.Symbol, Token), i => i.Path == copy).Availability);
        }
        else
        {
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => open);
            Assert.Contains("segment 1", error.Message);
            Assert.Contains(reference.Dataset.Segments[1].Revision, error.Message);
            Assert.Contains(path, error.Message);
        }
        Assert.Equal(pass, seen);
        Assert.Equal(RecordingAvailability.Changed, Assert.Single(library.Discover(reference.Dataset.Symbol, Token), i => i.Path == path).Availability);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReopenedReaderHonorsNewerVerificationWithIdenticalMetadata(bool verifiedReplacement)
    {
        string path = Path.Combine(root, "selected.dbn.zst");
        var original = Recording(101);
        var replacement = Enumerable.Range(120, 500).Select(Recording).First(b => b.Length == original.Length);
        File.WriteAllBytes(path, original);
        var stamp = File.GetLastWriteTimeUtc(path);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(path, Token);
        var query = new HistoryRequest("ESZ2023", Midnight, Midnight.AddMinutes(1));
        var reference = await library.CaptureResearchAsync(query, 0, 1, "original trade", Token);
        var reopened = await library.ReopenResearchAsync(reference, [path], Token);
        var before = await reopened.GetTradesAsync(Token);
        Assert.Equal(0, before.Source.OriginalBytesRead);
        Assert.Null(before.Source.Warning);
        File.WriteAllBytes(path, replacement);
        File.SetLastWriteTimeUtc(path, stamp);
        var other = new LocalMarketData(Cache);
        if (verifiedReplacement)
        {
            var current = await other.GetTradesAsync(query with { CheckIntegrity = true }, Token);
            Assert.NotEqual(before.Source.Revision, current.Source.Revision);
        }
        else
            await Assert.ThrowsAsync<InvalidDataException>(() => other.ReopenResearchAsync(reference, [path], Token));

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => reopened.GetTradesAsync(Token));
        Assert.Contains("segment 0", error.Message);
        Assert.Contains(before.Source.Revision, error.Message);
        await Assert.ThrowsAsync<InvalidDataException>(() => reopened.GetBarsAsync(TimeSpan.FromMinutes(1), Token));
        var exact = query with { AsOf = reopened.LocalCursor };
        await Assert.ThrowsAsync<InvalidDataException>(() => other.GetTradesAsync(exact, Token));
        var live = await other.GetTradesAsync(query, Token);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(replacement)), live.Source.Revision);

        File.Delete(path);
        var offline = await reopened.GetTradesAsync(Token);
        Assert.Equal(Trades(before), Trades(offline));
        Assert.Contains(path, offline.Source.Warning);
        Assert.Equal(live.Source.Revision, (await other.GetTradesAsync(query, Token)).Source.Revision);

        File.WriteAllBytes(path, original);
        File.SetLastWriteTimeUtc(path, stamp);
        await other.GetTradesAsync(query with { CheckIntegrity = true }, Token);
        var restored = await reopened.GetTradesAsync(Token);
        Assert.Equal(Trades(before), Trades(restored));
        Assert.Equal(0, restored.Source.OriginalBytesRead);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    public async Task LostResearchInputDuringPreparationNamesSegmentAndRevision(int segment, int pass)
    {
        var library = Create();
        var reference = await library.CaptureResearchAsync(Selection(), 1, 4, "late publication", Token);
        string selected = Path.Combine(Inputs, segment == 0 ? "z.dbn.zst" : "a.dbn.zst");
        Directory.Delete(Cache, true);
        int seen = 0;
        var reader = new LocalMarketData(Cache, progress =>
        {
            if (progress.Path == selected && progress.Stage == "prepare" && ++seen == pass)
                File.Delete(selected);
        });
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            reader.ReopenResearchAsync(reference, Directory.GetFiles(Inputs), Token));
        Assert.Equal(pass, seen);
        Assert.Contains($"segment {segment}", error.Message);
        Assert.Contains(reference.Dataset.Segments[segment].Revision, error.Message);
        Assert.Contains(selected, error.Message);
    }

    [Theory]
    [InlineData("prepare", 1, false)]
    [InlineData("decode", 1, false)]
    [InlineData("prepare", 2, false)]
    [InlineData("decode", 2, false)]
    [InlineData("prepare", 1, true)]
    [InlineData("prepare", 2, true)]
    [InlineData("decode", 1, true)]
    [InlineData("decode", 2, true)]
    public async Task ReopenBindsTheSurvivingVerifiedCopyAcrossPreparations(string stage, int pass, bool replace)
    {
        var library = Create();
        var reference = await library.CaptureResearchAsync(Selection(), 1, 4, "late publication", Token);
        string first = Path.Combine(Inputs, "z.dbn.zst");
        string second = Path.Combine(Inputs, "a.dbn.zst");
        string selected = pass == 1 ? first : second;
        string copy = selected + ".copy";
        File.Copy(selected, copy);
        Directory.Delete(Cache, true);
        int seen = 0;
        var reader = new LocalMarketData(Cache, progress =>
        {
            if (progress.Path != selected || progress.Stage != stage || ++seen != pass) return;
            var stamp = File.GetLastWriteTimeUtc(selected);
            File.Move(selected, selected + ".away");
            if (replace)
            {
                var invalid = File.ReadAllBytes(selected + ".away");
                invalid[0] ^= 1;
                File.WriteAllBytes(selected, invalid);
                File.SetLastWriteTimeUtc(selected, stamp);
            }
        });
        var reopened = await reader.ReopenResearchAsync(reference, [first, second, copy], Token);
        Assert.True(seen >= pass);
        var cursor = reopened.LocalCursor;
        Assert.Equal(copy, cursor.Selection!.Origins[pass - 1].Path);
        Assert.Equal(cursor.Selection.Origins[^1], cursor.Origin);
        Assert.Equal(reference.Dataset.Segments.Select(s => s.Revision), cursor.Selection.Origins.Select(o => o.Revision));
        var trades = await reopened.GetTradesAsync(Token);
        Assert.Equal(cursor, trades.Source.Cursor);
        Assert.Equal(9, trades.Rows.Sum(t => (long)t.Print.Quantity));
        Assert.Equal(cursor, (await reopened.GetBarsAsync(TimeSpan.FromMinutes(1), Token)).Source.Cursor);
        var ordinary = await new LocalMarketData(Cache).GetTradesAsync(Selection() with { AsOf = cursor }, Token);
        Assert.Equal(Trades(trades), Trades(ordinary));
        Assert.Null(ordinary.Source.Warning);
    }

    [Theory]
    [InlineData(true, "decode")]
    [InlineData(false, "decode")]
    [InlineData(true, "read-trades")]
    [InlineData(false, "read-trades")]
    [InlineData(true, "research-bind")]
    [InlineData(false, "research-bind")]
    [InlineData(true, "research-bind", true)]
    public async Task ReopenChecksLiveBytesBeforeExportingACursor(bool withCopy, string stage, bool duringSecondCopy = false)
    {
        string path = Path.Combine(root, "first.dbn.zst");
        string copy = Path.Combine(root, "copy.dbn.zst");
        var original = Recording(101);
        var replacement = Enumerable.Range(120, 500).Select(Recording).First(b => b.Length == original.Length);
        File.WriteAllBytes(path, original);
        var stamp = File.GetLastWriteTimeUtc(path);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(path, Token);
        var query = new HistoryRequest("ESZ2023", Midnight, Midnight.AddMinutes(1));
        var reference = await library.CaptureResearchAsync(query, 0, 1, "original trade", Token);
        if (withCopy) File.Copy(path, copy);
        if (stage == "decode") Directory.Delete(Cache, true);
        string alternate = path + ".replacement";
        File.WriteAllBytes(alternate, replacement);
        File.SetLastWriteTimeUtc(alternate, stamp);
        int seen = 0;
        var reader = new LocalMarketData(Cache, progress =>
        {
            if (progress.Stage != stage || ++seen != (stage == "decode" || duringSecondCopy ? 2 : 1)) return;
            HistoryTestFiles.ReplaceWhileReaderPaused(alternate, path);
        });
        if (withCopy)
        {
            var reopened = await reader.ReopenResearchAsync(reference, [path, copy], Token);
            var cursor = reopened.LocalCursor;
            Assert.Equal(copy, cursor.Origin.Path);
            Assert.Equal(cursor.Origin, Assert.Single(cursor.Selection!.Origins));
            Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(copy))), cursor.Origin.Revision);
            var checkedRead = await reader.GetTradesAsync(query with { AsOf = cursor, CheckIntegrity = true }, Token);
            Assert.Equal(cursor, checkedRead.Source.Cursor);
            Assert.Equal(101_000_000_000, Assert.Single(checkedRead.Rows).Print.PriceNanos);
        }
        else
        {
            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                reader.ReopenResearchAsync(reference, [path], Token));
            Assert.Contains(reference.Dataset.Segments[0].Revision, error.Message);
        }
        Assert.False(File.Exists(alternate));
        var restarted = new LocalMarketData(Cache);
        var info = Assert.Single(restarted.Discover(query.Symbol, Token), i => i.Path == path);
        Assert.Equal(RecordingAvailability.Changed, info.Availability);
        var current = await restarted.GetTradesAsync(query with { SourcePath = path }, Token);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(replacement)), current.Source.Revision);
        Assert.True(current.Source.OriginalBytesRead >= replacement.Length);
    }

    [Theory]
    [InlineData("decode", false)]
    [InlineData("decode", true)]
    [InlineData("check-clock", true)]
    [InlineData("check-trades", true)]
    [InlineData("read-trades", true)]
    public async Task InPlaceRewriteDuringReadInvalidatesReuseAcrossRestart(string stage, bool checkIntegrity)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() && stage == "decode", "Windows denies in-place writes during decode.");
        string path = Path.Combine(root, "first.dbn.zst");
        var original = Recording(101);
        int price = Enumerable.Range(120, 500).First(p => Recording(p).Length == original.Length);
        var replacement = Recording(price);
        File.WriteAllBytes(path, original);
        var stamp = File.GetLastWriteTimeUtc(path);
        var query = new HistoryRequest("ESZ2023", Midnight, Midnight.AddMinutes(1));
        var library = new LocalMarketData(Cache);
        library.RegisterFile(path, Token);
        var initial = await library.GetTradesAsync(query, Token);
        if (stage == "decode")
        {
            library.ConfigureCache(new(DiskBytes: 0), Token);
            library.ConfigureCache(new(), Token);
        }

        bool rewritten = false;
        var reader = new LocalMarketData(Cache, progress =>
        {
            if (progress.Stage != stage || rewritten) return;
            File.WriteAllBytes(path, replacement);
            File.SetLastWriteTimeUtc(path, stamp);
            rewritten = true;
        });
        var inspected = query with { AsOf = initial.Source.Cursor, CheckIntegrity = checkIntegrity };
        await using var stream = reader.StreamTradesAsync(inspected, 1, Token).GetAsyncEnumerator(Token);
        Assert.True(await stream.MoveNextAsync());
        Assert.True(rewritten);
        Assert.Equal(initial.Source.Cursor, stream.Current.Source.Cursor);
        Assert.Equal(initial.Rows, stream.Current.Rows);

        // A second process can open the same catalog before this stream closes.
        var inventory = await HistoryCli.Run("list", Cache, query.Symbol);
        Assert.Equal("Changed", Assert.Single(inventory.Report.EnumerateArray()).GetProperty("Availability").GetString());
        var current = await HistoryCli.Run("trades", Cache, query.Symbol, "2023-11-14T00:00Z", "2023-11-14T00:01Z");
        var source = current.Report.GetProperty("source");
        Assert.Equal(Convert.ToHexString(SHA256.HashData(replacement)), source.GetProperty("Revision").GetString());
        Assert.True(source.GetProperty("OriginalBytesRead").GetInt64() >= replacement.Length);
        var row = JsonSerializer.Deserialize<JsonElement>(current.Rows).GetProperty("rows")[0];
        Assert.Equal(price * 1_000_000_000L, row.GetProperty("Print").GetProperty("PriceNanos").GetInt64());
        Assert.False(await stream.MoveNextAsync());
        var warm = await library.GetTradesAsync(query, Token);
        Assert.Equal(0, warm.Source.OriginalBytesRead);
        Assert.Equal(price * 1_000_000_000L, Assert.Single(warm.Rows).Print.PriceNanos);
        await Assert.ThrowsAsync<InvalidDataException>(() => library.GetTradesAsync(query with { AsOf = initial.Source.Cursor }, Token));
    }

    [Theory]
    [InlineData("decode")]
    [InlineData("check-trades")]
    public async Task LateIntegrityReadCannotInvalidateNewerCheckOfSameRevision(string stage)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() && stage == "decode", "Windows denies in-place writes during decode.");
        string path = Path.Combine(root, "first.dbn.zst");
        var original = Recording(101);
        File.WriteAllBytes(path, original);
        var stamp = File.GetLastWriteTimeUtc(path);
        var query = new HistoryRequest("ESZ2023", Midnight, Midnight.AddMinutes(1));
        var library = new LocalMarketData(Cache);
        library.RegisterFile(path, Token);
        // The newer reader can verify prepared minutes while trades are being built.
        var minutes = TimeSpan.FromMinutes(1);
        var initial = await library.GetBarsAsync(query, minutes, Token);
        if (stage != "decode") await library.GetTradesAsync(query, Token);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var reader = new LocalMarketData(Cache, progress =>
        {
            if (progress.Stage != stage) return;
            ready.TrySetResult();
            Assert.True(resume.Wait(TimeSpan.FromSeconds(15), Token));
        });
        var check = query with { CheckIntegrity = true };
        var earlier = reader.GetTradesAsync(check, Token);
        HistorySource newer;
        try
        {
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(15), Token);
            File.WriteAllBytes(path, original);
            File.SetLastWriteTimeUtc(path, stamp);
            newer = (await library.GetBarsAsync(check, minutes, Token)).Source;
        }
        finally { resume.Set(); }
        Assert.Equal(initial.Source.Revision, (await earlier).Source.Revision);
        var restarted = new LocalMarketData(Cache);
        Assert.Equal(RecordingAvailability.Verified, Assert.Single(restarted.Discover(query.Symbol, Token)).Availability);
        var current = await restarted.GetTradesAsync(query, Token);
        Assert.Equal(newer.VerifiedUtc, current.Source.VerifiedUtc);
        Assert.Equal(0, current.Source.OriginalBytesRead);
    }

    [Theory]
    [InlineData("verify")]
    [InlineData("decode")]
    [InlineData("check-trades")]
    [InlineData("read-trades")]
    public async Task OpenSnapshotSurvivesIdenticalMetadataReplacementButNextReadUsesLiveFile(string stage)
    {
        string path = Path.Combine(root, "first.dbn.zst");
        byte[] original = Recording(101);
        byte[] replacement = Enumerable.Range(120, 500).Select(Recording).First(b => b.Length == original.Length);
        File.WriteAllBytes(path, original);
        File.WriteAllBytes(path + ".new", replacement);
        File.SetLastWriteTimeUtc(path + ".new", File.GetLastWriteTimeUtc(path));
        var library = new LocalMarketData(Cache);
        library.RegisterFile(path, Token);
        var query = new HistoryRequest("ESZ2023", Midnight, Midnight.AddMinutes(1));
        var old = await library.GetTradesAsync(query, Token);
        if (stage == "decode")
        {
            library.ConfigureCache(new(DiskBytes: 0), Token);
            library.ConfigureCache(new(), Token);
        }
        var reader = new LocalMarketData(Cache, progress =>
        {
            if (progress.Stage == stage && File.Exists(path + ".new"))
                HistoryTestFiles.ReplaceWhileReaderPaused(path + ".new", path);
        });
        var inspected = query with { AsOf = old.Source.Cursor, CheckIntegrity = true };
        string revision = stage == "read-trades"
            ? (await reader.CaptureResearchAsync(inspected, 0, 1, "original trade", Token)).Dataset.Segments[0].Revision
            : (await reader.GetTradesAsync(inspected, Token)).Source.Revision;
        Assert.Equal(old.Source.Revision, revision);
        Assert.False(File.Exists(path + ".new"));
        var restarted = new LocalMarketData(Cache);
        Assert.Equal(RecordingAvailability.Changed, Assert.Single(restarted.Discover(query.Symbol, Token)).Availability);
        var current = await restarted.GetTradesAsync(query, Token);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(replacement)), current.Source.Revision);
        Assert.True(current.Source.OriginalBytesRead >= replacement.Length);
        Assert.Equal(0, (await restarted.GetTradesAsync(query, Token)).Source.OriginalBytesRead);
        await Assert.ThrowsAsync<InvalidDataException>(() => restarted.GetTradesAsync(query with { AsOf = old.Source.Cursor }, Token));
    }

    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(true, false, false, true)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, false, false)]
    [InlineData(true, true, true, false)]
    [InlineData(true, true, true, true)]
    [InlineData(false, true, true, false)]
    public async Task DelayedVerificationCannotSupersedeNewerEvidence(bool delayResearch, bool rejectReplacement,
        bool relocate, bool withCopy)
    {
        string path = Path.Combine(root, "selected.dbn.zst");
        byte[] bytes = Recording(101);
        File.WriteAllBytes(path, bytes);
        var stamp = File.GetLastWriteTimeUtc(path);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(path, Token);
        var request = new HistoryRequest("ESZ2023", Midnight, Midnight.AddMinutes(1), SourcePath: path);
        var reference = await library.CaptureResearchAsync(request, 0, 1, "original trade", Token);
        if (relocate)
        {
            string copy = Path.Combine(root, "relocated.dbn.zst");
            File.Copy(path, copy);
            path = copy;
            request = request with { SourcePath = path };
            if (!delayResearch) library.RegisterFile(copy, Token);
        }
        string backup = Path.Combine(root, "backup.dbn.zst");
        if (withCopy) File.Copy(path, backup);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var delayed = new LocalMarketData(Cache, progress =>
        {
            if (progress.Stage != (delayResearch ? "research-verified" : "verify")) return;
            ready.TrySetResult();
            Assert.True(resume.Wait(TimeSpan.FromSeconds(30), Token));
        });
        var earlier = Task.Run(async () =>
        {
            HistoryBatch<PublishedTrade> result;
            if (!delayResearch)
                result = await delayed.GetTradesAsync(request with { CheckIntegrity = !relocate }, Token);
            else if (withCopy)
            {
                var original = await delayed.ReopenResearchAsync(reference, [path, backup], Token);
                Assert.Equal(backup, original.LocalCursor.Origin.Path);
                result = await original.GetTradesAsync(Token);
            }
            else
            {
                // The verified snapshot may finish decoding, but a replaced
                // path cannot be exported as a cursor for that snapshot.
                var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                    delayed.ReopenResearchAsync(reference, [path], Token));
                Assert.Contains(reference.Dataset.Segments[0].Revision, error.Message);
                return;
            }
            Assert.Equal(101_000_000_000, Assert.Single(result.Rows).Print.PriceNanos);
        }, Token);
        HistoryBatch<PublishedTrade> newer;
        try
        {
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(15), Token);
            int price = Enumerable.Range(120, 500).First(p => Recording(p).Length == bytes.Length);
            string replacement = path + ".replacement";
            File.WriteAllBytes(replacement, Recording(price));
            File.SetLastWriteTimeUtc(replacement, stamp);
            HistoryTestFiles.ReplaceWhileReaderPaused(replacement, path);
            // An invalidated registration must not join a hash of the old open file.
            if (rejectReplacement)
                await Assert.ThrowsAsync<InvalidDataException>(() => library.ReopenResearchAsync(reference, [path], Token));
            if (relocate && delayResearch)
            {
                resume.Set();
                await earlier;
            }
            newer = await library.GetTradesAsync(request with { CheckIntegrity = !rejectReplacement }, Token)
                .WaitAsync(TimeSpan.FromSeconds(15), Token);
            Assert.Equal(price * 1_000_000_000L, Assert.Single(newer.Rows).Print.PriceNanos);
        }
        finally { resume.Set(); }
        await earlier;
        var latest = await new LocalMarketData(Cache).GetTradesAsync(request, Token);
        Assert.Equal(newer.Source.Revision, latest.Source.Revision);
        Assert.Equal(newer.Rows, latest.Rows);
        Assert.Equal(0, latest.Source.OriginalBytesRead);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectedResearchCandidateInvalidatesCachedRevisionEvenIfReopenFails(bool withCopy)
    {
        const string symbol = "ESZ2023";
        string path = Path.Combine(root, "selected.dbn.zst");
        string copy = Path.Combine(root, "relocated.dbn.zst");
        var bytes = Recording(101);
        File.WriteAllBytes(path, bytes);
        var stamp = File.GetLastWriteTimeUtc(path);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(path, Token);
        var request = new HistoryRequest(symbol, Midnight, Midnight.AddMinutes(1), SourcePath: path);
        var reference = await library.CaptureResearchAsync(request, 0, 1, "original trade", Token);
        var pin = await library.PinAsync("offline", request, cancellation: Token);
        int price = Enumerable.Range(120, 500).First(p => Recording(p).Length == bytes.Length);
        File.WriteAllBytes(path, Recording(price));
        File.SetLastWriteTimeUtc(path, stamp);
        if (withCopy)
        {
            File.WriteAllBytes(copy, bytes);
            var reopened = await library.ReopenResearchAsync(reference, [copy, path], Token);
            Assert.Equal(copy, reopened.LocalCursor.Origin.Path);
            Assert.Equal(101_000_000_000, Assert.Single((await reopened.GetTradesAsync(Token)).Rows).Print.PriceNanos);
        }
        else
            await Assert.ThrowsAsync<InvalidDataException>(() => library.ReopenResearchAsync(reference, [path], Token));

        var inventory = await HistoryCli.Run(["list", Cache, symbol]);
        var changed = Assert.Single(inventory.Report.EnumerateArray(), r => r.GetProperty("Path").GetString() == path);
        Assert.Equal("Changed", changed.GetProperty("Availability").GetString());
        var current = await HistoryCli.Run(["trades", Cache, symbol, "2023-11-14T00:00Z", "2023-11-14T00:01Z", "--source", path]);
        Assert.True(current.Report.GetProperty("source").GetProperty("OriginalBytesRead").GetInt64() > 0);
        var row = JsonSerializer.Deserialize<JsonElement>(current.Rows).GetProperty("rows")[0];
        Assert.Equal(price * 1_000_000_000L, row.GetProperty("Print").GetProperty("PriceNanos").GetInt64());
        File.Delete(path);
        var offline = await library.GetTradesAsync(request with { SourcePath = null, AsOf = pin.Cursor }, Token);
        Assert.Equal(101_000_000_000, Assert.Single(offline.Rows).Print.PriceNanos);
        Assert.Equal(reference.Dataset.Segments[0].Revision, offline.Source.Revision);
    }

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
    public async Task CliCaptureBindsInspectedTradesWhenMinutesFavorAnotherRecording()
    {
        const string symbol = "ESZ2023";
        const string start = "2023-11-14T00:00Z", end = "2023-11-14T00:01Z";
        Directory.CreateDirectory(Inputs);
        string trades = Path.Combine(Inputs, "trades.dbn.zst");
        string minutes = Path.Combine(Inputs, "minutes.dbn.zst");
        foreach (string path in new[] { trades, minutes })
        {
            using var input = new SyntheticMboFile(Edge, symbol: symbol);
            input.Row('T', price: 101, size: path == trades ? 2u : 7u, eventTime: Edge, receiveTime: Edge);
            input.Row('N', eventTime: Edge + Minute, receiveTime: Edge + Minute);
            File.WriteAllBytes(path, input.Compress());
        }
        var library = new LocalMarketData(Cache);
        library.RegisterFolder(Inputs, Token);
        var selection = new HistoryRequest(symbol, Midnight, Midnight.AddMinutes(1));
        var inspected = await library.GetTradesAsync(selection with { SourcePath = trades }, Token);
        var other = await library.GetBarsAsync(selection with { SourcePath = minutes }, TimeSpan.FromMinutes(1), Token);
        Assert.Equal(minutes, (await library.GetBarsAsync(selection, TimeSpan.FromMinutes(1), Token)).Source.Path);
        var history = await HistoryCli.Run("trades", Cache, symbol, start, end);
        var cursor = history.Report.GetProperty("source").GetProperty("Cursor");
        Assert.Equal(inspected.Source.Cursor.Origin, cursor.Deserialize<HistoryCursor>()!.Origin);
        string[] save = ["save", Store, "exact", Cache, symbol, start, end, "0", "1", "inspect trades"];
        var ambiguous = await Cli(save);
        Assert.Equal(1, ambiguous.Code);
        Assert.Contains("--cursor", ambiguous.Log);
        var saved = await Cli([.. save, "--year", "2023", "--cursor", cursor.GetRawText()]);
        Assert.True(saved.Code == 0, saved.Log);
        var reference = new ResearchReferenceStore(Store).Read("exact");
        Assert.Equal(inspected.Source.Revision, Assert.Single(reference.Dataset.Segments).Revision);
        Assert.NotEqual(other.Source.Revision, reference.Dataset.Segments[0].Revision);
        Assert.Equal(2, reference.Observation.VisibleTradeVolume);
        Assert.Equal(0, library.ConfigureCache(new(DiskBytes: 0), Token).Bytes);
        library.ConfigureCache(new(), Token);
        var reopened = await Cli("reopen", Store, "exact", Cache, Inputs);
        Assert.True(reopened.Code == 0, reopened.Log);
        var output = reopened.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var rebound = JsonSerializer.Deserialize<JsonElement>(output[^1]).GetProperty("cursor").Deserialize<HistoryCursor>()!;
        Assert.Equal(inspected.Source.Cursor.Origin, rebound.Origin);
        Assert.Equal(2u, Assert.Single((await library.GetTradesAsync(selection with { AsOf = rebound }, Token)).Rows).Print.Quantity);
        File.Copy(minutes, trades, true);
        save[2] = "changed";
        var changed = await Cli([.. save, "--cursor", cursor.GetRawText()]);
        Assert.Equal(1, changed.Code);
        Assert.Contains(inspected.Source.Revision, changed.Log);
    }

    [Fact]
    public async Task CliCaptureNamesInspectedOriginWhenCursorRecordingMovesBeforeStartDay()
    {
        var library = Create();
        var query = new HistoryRequest("ESZ2023", Midnight, Midnight.AddMinutes(5));
        var cursor = (await library.GetTradesAsync(query, Token)).Source.Cursor;
        var origin = Assert.Single(cursor.Selection!.Origins);
        File.Copy(Path.Combine(Inputs, "z.dbn.zst"), origin.Path, overwrite: true);
        library.RegisterFile(origin.Path, Token);
        var result = await Cli("save", Store, "one", Cache, query.Symbol, "2023-11-14T00:00Z", "2023-11-14T00:05Z",
            "0", "4", "late publication", "--cursor", JsonSerializer.Serialize(cursor));
        Assert.Equal(1, result.Code);
        Assert.False(File.Exists(Store));
        Assert.Contains("segment 0", result.Log);
        Assert.Contains(origin.Revision, result.Log);
        Assert.Contains(origin.Path, result.Log);
    }

    private void RegisterDay(LocalMarketData library, string name, ulong time)
    {
        using var file = new SyntheticMboFile(time, symbol: "ESZ2023");
        file.Row('T', price: 99, size: 2, eventTime: time, receiveTime: time);
        string path = Path.Combine(Inputs, name);
        File.WriteAllBytes(path, file.Compress());
        library.RegisterFile(path, Token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CliCaptureNamesChangedFinalRecordingWhenItMovesBeforeMiddle(bool existingStore)
    {
        var library = Create();
        RegisterDay(library, "middle.dbn.zst", Edge + 2 * HistoryProjection.Day);
        RegisterDay(library, "last.dbn.zst", Edge + 3 * HistoryProjection.Day);
        var query = Selection() with { StartUtc = Midnight, EndUtc = Midnight.AddDays(3).AddMinutes(1) };
        var cursor = (await library.GetTradesAsync(query, Token)).Source.Cursor;
        Assert.Equal(3, cursor.Selection!.Origins.Count);
        var last = cursor.Selection.Origins[2];
        var middle = cursor.Selection.Origins[1];
        Assert.Equal(Path.Combine(Inputs, "last.dbn.zst"), last.Path);
        string[] save = ["save", Store, "original", Cache, query.Symbol, "2023-11-14T00:00Z", "2023-11-17T00:01Z",
            "0", "4", "late publication", "--cursor", JsonSerializer.Serialize(cursor)];
        if (existingStore)
        {
            var unchanged = await Cli(save);
            Assert.True(unchanged.Code == 0, unchanged.Log);
        }

        RegisterDay(library, "last.dbn.zst", Edge + HistoryProjection.Day);
        save[2] = "changed";
        var result = await Cli(save);
        Assert.Equal(1, result.Code);
        if (existingStore)
        {
            var store = new ResearchReferenceStore(Store);
            Assert.Equal(last.Revision, store.Read("original").Dataset.Segments[2].Revision);
            Assert.Throws<KeyNotFoundException>(() => store.Read("changed"));
        }
        else Assert.False(File.Exists(Store));
        Assert.Contains($"segment 2 SHA-256 {last.Revision} at {last.Path}", result.Log);
        Assert.DoesNotContain($"segment 1 SHA-256 {middle.Revision}", result.Log);
    }

    [Fact]
    public async Task CliCaptureUsesInspectedOrdinalsWhenRegistrationReordersDays()
    {
        var library = Create();
        RegisterDay(library, "last.dbn.zst", Edge + 2 * HistoryProjection.Day);
        var query = Selection() with { EndUtc = Midnight.AddDays(2).AddMinutes(1) };
        var cursor = (await library.GetTradesAsync(query, Token)).Source.Cursor;
        var first = cursor.Selection!.Origins[0];
        RegisterDay(library, Path.GetFileName(first.Path), Edge + HistoryProjection.Day);
        var result = await Cli("save", Store, "one", Cache, query.Symbol, "2023-11-13T23:59Z", "2023-11-16T00:01Z",
            "0", "1", "first trade", "--cursor", JsonSerializer.Serialize(cursor));
        Assert.Equal(1, result.Code);
        Assert.False(File.Exists(Store));
        Assert.Contains($"segment 0 SHA-256 {first.Revision} at {first.Path}", result.Log);
    }

    [Fact]
    public async Task CliCaptureReportsMissingEarlierCursorInputBeforeCreatingStore()
    {
        var library = Create();
        var cursor = (await library.GetTradesAsync(Selection(), Token)).Source.Cursor;
        var first = cursor.Selection!.Origins[0];
        File.Delete(first.Path);
        var result = await Cli("save", Store, "one", Cache, "ESZ2023", "2023-11-13T23:59Z", "2023-11-14T00:05Z",
            "1", "4", "late publication", "--cursor", JsonSerializer.Serialize(cursor));
        Assert.Equal(1, result.Code);
        Assert.False(File.Exists(Store));
        Assert.Contains("segment 0", result.Log);
        Assert.Contains(first.Revision, result.Log);
        Assert.Contains(first.Path, result.Log);
    }

    [Theory]
    [InlineData(0, "missing")]
    [InlineData(1, "missing")]
    [InlineData(0, "unregistered")]
    [InlineData(1, "unregistered")]
    [InlineData(1, "damaged")]
    public async Task ExactCaptureIdentifiesTheUnavailableCursorOrigin(int index, string problem)
    {
        var library = Create();
        var cursor = (await library.GetTradesAsync(Selection(), Token)).Source.Cursor;
        var required = cursor.Selection!.Origins[index];
        if (problem == "unregistered")
        {
            Directory.Delete(Cache, true);
            library.RegisterFile(cursor.Selection.Origins[1 - index].Path, Token);
        }
        else if (problem == "damaged")
            File.WriteAllBytes(required.Path, new byte[100]);
        else
        {
            if (index == 1)
            {
                // The catalog has already switched to a competing revision.
                // The diagnostic must still name the one the cursor selected.
                File.WriteAllBytes(required.Path, Recording(120));
                await library.GetTradesAsync(Selection() with { CheckIntegrity = true }, Token);
            }
            File.Delete(required.Path);
        }
        var error = await Record.ExceptionAsync(() =>
            library.CaptureResearchAsync(Selection() with { AsOf = cursor }, 1, 4, "late publication", Token));
        Assert.NotNull(error);
        Assert.Contains($"segment {index}", error.Message);
        Assert.Contains(required.Revision, error.Message);
        Assert.Contains(required.Path, error.Message);
    }

    [Fact]
    public async Task ResearchCaptureRequiresTheEntireInspectedSelectionAndAVisibleEvent()
    {
        var library = Create();
        var source = (await library.GetTradesAsync(Selection(), Token)).Source;
        var selected = Selection() with { AsOf = source.Cursor with { Record = 4 } };
        var captured = await library.CaptureResearchAsync(selected, 0, 1, "early event", Token);
        Assert.Equal(source.Segments.Select(s => s.Origin.Revision), captured.Dataset.Segments.Select(s => s.Revision));
        Assert.Equal(4, captured.Observation.VisibleTradeVolume);
        await Assert.ThrowsAsync<ArgumentException>(() => library.CaptureResearchAsync(
            selected with { AsOf = source.Cursor with { Selection = null } }, 0, 1, "missing origins", Token));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            library.CaptureResearchAsync(selected, -1, 5, "not yet visible", Token));
        using var replacement = new SyntheticMboFile(Edge - HistoryProjection.Day, symbol: "ESZ2023");
        replacement.Row('T', price: 101, size: 33, eventTime: Edge - 1, receiveTime: Edge - 1);
        File.WriteAllBytes(source.Segments[0].Origin.Path, replacement.Compress());
        var changed = await Assert.ThrowsAsync<InvalidDataException>(() =>
            library.CaptureResearchAsync(selected, -1, 4, "prior revision changed", Token));
        Assert.Contains(source.Segments[0].Origin.Revision, changed.Message);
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
        static string JsonPath(string folder, string name) => JsonSerializer.Serialize(Path.Combine(folder, name));
        var beforeRows = original.Output.Split('\n')[..^2];
        var afterRows = reopened.Output
            .Replace(JsonPath(moved, "first-renamed.dbn.zst"), JsonPath(Inputs, "z.dbn.zst"))
            .Replace(JsonPath(moved, "a.dbn.zst"), JsonPath(Inputs, "a.dbn.zst"))
            .Split('\n')[..^2];
        Assert.Equal(beforeRows, afterRows);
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
