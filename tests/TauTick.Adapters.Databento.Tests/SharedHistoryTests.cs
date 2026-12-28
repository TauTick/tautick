using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TauTick.MarketData;
using static TauTick.Adapters.Databento.Tests.SyntheticMboFile;

namespace TauTick.Adapters.Databento.Tests;

public sealed class SharedHistoryTests : IDisposable
{
    private const ulong Edge = 1_699_920_000_000_000_000;
    private const ulong Minute = HistoryProjection.Minute;
    private const string Symbol = "ESZ2023";
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeSeconds((long)(Edge / 1_000_000_000));
    private static readonly HistoryRequest Request = new(Symbol, Start, Start.AddMinutes(6));
    private static readonly TimeSpan M1 = TimeSpan.FromMinutes(1);
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private readonly string root = Directory.CreateTempSubdirectory("tau-shared-").FullName;
    private string Original => Path.Combine(root, "original.dbn.zst");
    private string Cache => Path.Combine(root, "cache");
    public void Dispose() => Directory.Delete(root, true);

    private void Write(string path, int price, bool gap = false)
    {
        using var file = new SyntheticMboFile(Edge, symbol: Symbol, end: Edge + 6 * Minute);
        for (ulong i = 0; i < 600; i++)
            file.Row('T', price: price, size: 2, eventTime: Edge + i, receiveTime: Edge + i);
        file.Row('N', eventTime: Edge + 2 * Minute, receiveTime: Edge + 2 * Minute);
        if (gap)
            file.Row('N', flags: Last | Gap, eventTime: Edge + 4 * Minute, receiveTime: Edge + 4 * Minute);
        file.Row('N', eventTime: Edge + 6 * Minute, receiveTime: Edge + 6 * Minute);
        File.WriteAllBytes(path, file.Compress());
    }

    [Theory]
    [InlineData(15)]
    [InlineData(60)]
    [InlineData(300)]
    public async Task UnclosedBarIdentifiesAllVisibleContributorsEvenOutsideConfirmedCoverage(int seconds)
    {
        using var early = new SyntheticMboFile(Edge - HistoryProjection.Day, symbol: Symbol);
        early.Row('T', price: 100, size: 3, eventTime: Edge - 2, receiveTime: Edge - 1);
        File.WriteAllBytes(Path.Combine(root, "early.dbn.zst"), early.Compress());
        using var late = new SyntheticMboFile(Edge, symbol: Symbol);
        late.Row('T', price: 99, size: 5, eventTime: Edge - 1, receiveTime: Edge);
        File.WriteAllBytes(Original, late.Compress());
        var library = new LocalMarketData(Cache);
        library.RegisterFolder(root, Token);
        var range = new HistoryRequest(Symbol, Start.AddSeconds(-seconds), Start);
        var width = TimeSpan.FromSeconds(seconds);
        var current = await library.GetBarsAsync(range, width, Token);
        var bar = Assert.Single(current.Rows);
        Assert.Equal(8, bar.Volume);
        Assert.Null(bar.CorrectionOrigin);
        Assert.Empty(current.Source.Segments[1].Coverage);
        Assert.Equal(current.Source.Segments, current.Source.Contributors(bar));
        Assert.All(current.Source.Contributors(bar), s => Assert.NotEmpty(s.SelectionReason));
        var earlier = await library.GetBarsAsync(range with { AsOf = current.Source.Cursor with { Record = 0 } }, width, Token);
        Assert.Equal(3, Assert.Single(earlier.Rows).Volume);
        Assert.Equal(current.Source.Segments[0].Origin, Assert.Single(earlier.Source.Contributors(earlier.Rows[0])).Origin);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task OverlappingCallersSharePreparationAndRepair(bool repair, bool cancelBoth)
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        if (repair)
        {
            await library.GetTradesAsync(Request, Token);
            var path = Assert.Single(Directory.GetFiles(Cache, "*.trades.bin"));
            using var file = File.OpenWrite(path);
            file.SetLength(10);
        }

        using var a = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var b = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var reached = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var events = new ConcurrentQueue<string>();
        var reader = new LocalMarketData(Cache, progress =>
        {
            events.Enqueue(progress.Stage);
            if (progress.Stage == "prepare")
            {
                reached.Set();
                if (!resume.Wait(TimeSpan.FromSeconds(15), Token)) throw new TimeoutException();
            }
        });
        var first = reader.GetTradesAsync(Request, a.Token);
        Assert.True(reached.Wait(TimeSpan.FromSeconds(10), Token));
        var second = new LocalMarketData(Cache, p => events.Enqueue(p.Stage))
            .GetTradesAsync(Request with { EndUtc = Start + M1 }, b.Token);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => reader.MemoryUsage.SharedWaits > 0, TimeSpan.FromSeconds(10)));
            a.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            if (cancelBoth) b.Cancel();
        }
        finally { resume.Set(); }
        if (cancelBoth)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
            Assert.Empty(Directory.GetFiles(Cache, "*.tmp"));
            Assert.DoesNotContain("prepared", events);
            second = library.GetTradesAsync(Request, Token);
        }
        var actual = await second;
        Assert.Equal(600, actual.Rows.Count);
        Assert.All(actual.Rows, t => Assert.Equal(101_000_000_000, t.Print.PriceNanos));
        Assert.Single(events, e => e == "prepare");
        Assert.Equal(repair ? 1 : 0, events.Count(e => e == "repair"));
        Assert.Equal(actual.Rows, (await library.GetTradesAsync(Request, Token)).Rows);
    }

    [Theory]
    [InlineData("clock", false)]
    [InlineData("clock", true)]
    [InlineData("trades", false)]
    [InlineData("trades", true)]
    public async Task NewlyFailedGenerationGetsItsOwnSharedRepair(string series, bool initialRepair)
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        string Target() => Assert.Single(Directory.GetFiles(Cache, $"*.{series}.bin"));
        if (initialRepair)
        {
            await library.GetTradesAsync(Request, Token);
            File.Delete(Target());
        }
        else if (series == "trades")
            await library.GetBarsAsync(Request, M1, Token); // Build the clock separately.

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var published = new ManualResetEventSlim();
        using var releaseProducer = new ManualResetEventSlim();
        using var repairing = new ManualResetEventSlim();
        using var releaseRepair = new ManualResetEventSlim();
        var producer = new LocalMarketData(Cache, progress =>
        {
            if (progress.Stage != "prepared") return;
            published.Set();
            Assert.True(releaseProducer.Wait(TimeSpan.FromSeconds(30), Token));
        });
        var stages = new ConcurrentQueue<string>();
        var reader = new LocalMarketData(Cache, progress =>
        {
            stages.Enqueue(progress.Stage);
            if (progress.Stage != "repair") return;
            repairing.Set();
            Assert.True(releaseRepair.Wait(TimeSpan.FromSeconds(15), Token));
        });
        var first = producer.GetTradesAsync(Request, stop.Token);
        try
        {
            Assert.True(published.Wait(TimeSpan.FromSeconds(15), Token));
            if (initialRepair)
            {
                using var damaged = File.OpenWrite(Target());
                damaged.SetLength(10);
            }
            else File.Delete(Target());
            var second = reader.GetTradesAsync(Request, Token);
            Assert.True(repairing.Wait(TimeSpan.FromSeconds(10), Token));
            long joins = library.MemoryUsage.SharedWaits;
            var third = reader.GetTradesAsync(Request, Token);
            Assert.True(SpinWait.SpinUntil(() => library.MemoryUsage.SharedWaits > joins, TimeSpan.FromSeconds(10)));
            stop.Cancel();
            releaseRepair.Set();
            var results = await Task.WhenAll(second, third).WaitAsync(TimeSpan.FromSeconds(10), Token);
            Assert.Equal(600, results[0].Rows.Count);
            Assert.Equal(results[0].Rows, results[1].Rows);
            Assert.Single(stages, stage => stage == "repair");
            Assert.Single(stages, stage => stage == "prepared");
        }
        finally
        {
            releaseRepair.Set();
            releaseProducer.Set();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Equal(0, (await library.GetTradesAsync(Request, Token)).Source.OriginalBytesRead);
        Assert.Equal(0, library.MemoryUsage.ActiveBytes);
    }

    [Fact]
    public async Task SupersededClockDoesNotSpendTheReaderRepairAttempt()
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        var expected = await library.GetTradesAsync(Request, Token);
        string clock = Assert.Single(Directory.GetFiles(Cache, "*.clock.bin"));
        using var opening = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var stages = new ConcurrentQueue<string>();
        var delayed = new LocalMarketData(Cache, progress =>
        {
            stages.Enqueue(progress.Stage);
            if (progress.Stage != "open-clock" || opening.IsSet) return;
            opening.Set();
            Assert.True(resume.Wait(TimeSpan.FromSeconds(15), Token));
        });
        var read = delayed.GetTradesAsync(Request, Token);
        try
        {
            Assert.True(opening.Wait(TimeSpan.FromSeconds(10), Token));
            File.Delete(clock);
            Assert.Equal(expected.Rows, (await library.GetTradesAsync(Request, Token)).Rows);
            File.Delete(clock);
        }
        finally { resume.Set(); }
        var actual = await read;
        Assert.Equal(expected.Rows, actual.Rows);
        Assert.Single(stages, stage => stage == "repair");
        Assert.Single(stages, stage => stage == "prepared");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task RepairKeepsVerifiedInputRegardlessOfWhichCallerLeaves(bool onlineFirst, bool cancelOnline)
    {
        Write(Original, 101);
        var copy = Path.Combine(root, "online.dbn.zst");
        File.Copy(Original, copy);
        var library = new LocalMarketData(Cache);
        library.RegisterFolder(root, Token);
        var a = Request with { SourcePath = Original };
        var b = Request with { SourcePath = copy };
        var first = await library.GetTradesAsync(a, Token);
        var second = await library.GetTradesAsync(b, Token);
        Assert.Equal(first.Source.Revision, second.Source.Revision);
        File.Delete(Original);
        using (var file = File.OpenWrite(Assert.Single(Directory.GetFiles(Cache, "*.trades.bin"))))
            file.SetLength(10);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var reached = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var events = new ConcurrentQueue<HistoryProgress>();
        var reader = new LocalMarketData(Cache, progress =>
        {
            events.Enqueue(progress);
            if (progress.Stage != "repair") return;
            reached.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(15), Token)) throw new TimeoutException();
        });
        var leader = reader.GetTradesAsync(onlineFirst ? b : a, onlineFirst == cancelOnline ? stop.Token : Token);
        Assert.True(reached.Wait(TimeSpan.FromSeconds(10), Token));
        var joiner = reader.GetTradesAsync(onlineFirst ? a : b, onlineFirst == cancelOnline ? Token : stop.Token);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => reader.MemoryUsage.SharedWaits > 0, TimeSpan.FromSeconds(10)));
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => onlineFirst == cancelOnline ? leader : joiner);
        }
        finally { resume.Set(); }
        var actual = await (onlineFirst == cancelOnline ? joiner : leader);
        Assert.Equal(cancelOnline ? first.Source.Cursor : second.Source.Cursor, actual.Source.Cursor);
        Assert.Equal(second.Rows, actual.Rows);
        Assert.Single(events, e => e.Stage == "repair");
        Assert.Equal(copy, Assert.Single(events, e => e.Stage == "decode").Path);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SharedRepairRejectsChangedBytesAndPublishesOnlyFromAnIntactCopy(bool intactCopy)
    {
        Write(Original, 101);
        string copy = Path.Combine(root, "copy.dbn.zst");
        File.Copy(Original, copy);
        var library = new LocalMarketData(Cache);
        library.RegisterFolder(root, Token);
        var a = Request with { SourcePath = Original };
        var b = Request with { SourcePath = copy };
        await library.GetTradesAsync(a, Token);
        var expected = await library.GetTradesAsync(b, Token);
        string series = Assert.Single(Directory.GetFiles(Cache, "*.trades.bin"));
        using (var file = File.OpenWrite(series)) file.SetLength(10);
        using var preparing = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var events = new ConcurrentQueue<HistoryProgress>();
        var reader = new LocalMarketData(Cache, progress =>
        {
            events.Enqueue(progress);
            if (progress.Stage != "prepare") return;
            preparing.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(15), Token)) throw new TimeoutException();
        });
        var first = reader.GetTradesAsync(a, Token);
        Assert.True(preparing.Wait(TimeSpan.FromSeconds(10), Token));
        var second = reader.GetTradesAsync(b, Token);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => reader.MemoryUsage.SharedWaits > 0, TimeSpan.FromSeconds(10)));
            Write(Original, 202);
            if (!intactCopy) Write(copy, 303);
        }
        finally { resume.Set(); }
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => first);
        Assert.Contains("changed during preparation", error.Message);
        if (intactCopy)
        {
            var actual = await second;
            Assert.Equal(expected.Source.Cursor, actual.Source.Cursor);
            Assert.Equal(expected.Rows, actual.Rows);
            Assert.Equal(copy, Assert.Single(events, e => e.Stage == "prepared").Path);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => second);
            Assert.DoesNotContain(events, e => e.Stage == "prepared");
            Assert.Equal(10, new FileInfo(series).Length);
        }
        Assert.Single(events, e => e.Stage == "repair");
        Assert.Empty(Directory.GetFiles(Cache, "*.tmp"));
        Assert.Equal(0, library.MemoryUsage.ActiveBytes);
    }

    [Theory]
    [InlineData("trades", false)]
    [InlineData("trades", true)]
    [InlineData("clock", false)]
    [InlineData("m1", false)]
    public async Task SharedRepairSurvivesLossOfTheFirstInputDuringDecode(string series, bool replace)
    {
        Write(Original, 101);
        string copy = Path.Combine(root, "copy.dbn.zst");
        File.Copy(Original, copy);
        var library = new LocalMarketData(Cache);
        library.RegisterFolder(root, Token);
        async Task<HistorySource> Read(LocalMarketData reader, string path, CancellationToken token)
        {
            var selection = Request with { SourcePath = path };
            if (series == "m1")
            {
                var bars = await reader.GetBarsAsync(selection, M1, token);
                Assert.Equal(101, bars.Rows[0].Values!.Open);
                return bars.Source;
            }
            var trades = await reader.GetTradesAsync(selection, token);
            Assert.Equal(600, trades.Rows.Count);
            Assert.All(trades.Rows, t => Assert.Equal(101_000_000_000, t.Print.PriceNanos));
            return trades.Source;
        }

        await Read(library, Original, Token);
        var expected = await Read(library, copy, Token);
        using (var file = File.OpenWrite(Assert.Single(Directory.GetFiles(Cache, $"*.{series}.bin"))))
            file.SetLength(10);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var decoding = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var events = new ConcurrentQueue<string>();
        var reader = new LocalMarketData(Cache, progress =>
        {
            events.Enqueue(progress.Stage);
            if (progress.Stage != "decode") return;
            decoding.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(15), Token)) throw new TimeoutException();
        });
        var leader = Read(reader, Original, stop.Token);
        Assert.True(decoding.Wait(TimeSpan.FromSeconds(10), Token));
        var survivor = Read(reader, copy, Token);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => reader.MemoryUsage.SharedWaits > 0, TimeSpan.FromSeconds(10)));
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leader);
            File.Move(Original, Original + ".away");
            if (replace)
            {
                Write(Original, 202);
                File.SetLastWriteTimeUtc(Original, DateTime.UtcNow.AddMinutes(-1));
            }
        }
        finally { resume.Set(); }
        Assert.Equal(expected.Cursor, (await survivor).Cursor);
        Assert.Single(events, e => e == "repair");
        Assert.Single(events, e => e == "decode");
        Assert.Single(events, e => e == "prepared");
        Assert.Empty(Directory.GetFiles(Cache, "*.tmp"));
        Assert.Equal(expected.Cursor, (await Read(library, copy, Token)).Cursor);
        if (replace)
        {
            var changed = await library.GetTradesAsync(Request with { SourcePath = Original }, Token);
            Assert.NotEqual(expected.Revision, changed.Source.Revision);
            Assert.Equal(202_000_000_000, changed.Rows[0].Print.PriceNanos);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ColdPublicationProtectsSeriesBeforeOpeningClock(bool minutes)
    {
        Write(Original, 101);
        var chosen = Request with { SourcePath = Original };
        async Task<int> Read(LocalMarketData reader) => minutes
            ? (await reader.GetBarsAsync(chosen, M1, Token)).Rows.Count
            : (await reader.GetTradesAsync(chosen, Token)).Rows.Count;

        // Measure the exact space for one clock and one derivative. The smaller
        // competing recording can fit only by evicting an active dependency.
        var control = new LocalMarketData(Path.Combine(root, "control"));
        control.RegisterFile(Original, Token);
        int expected = await Read(control);
        long budget = control.DiskUsage().Bytes;
        var other = Path.Combine(root, "small.dbn.zst");
        using var recording = new SyntheticMboFile(Edge, symbol: Symbol);
        recording.Row('T', price: 99, size: 2, eventTime: Edge, receiveTime: Edge);
        File.WriteAllBytes(other, recording.Compress());
        using var reached = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        int decodes = 0;
        var owner = new LocalMarketData(Cache, progress =>
        {
            if (progress.Stage == "decode") Interlocked.Increment(ref decodes);
            if (progress.Stage != "open-clock") return;
            reached.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(15), Token)) throw new TimeoutException();
        }, new(DiskBytes: budget));
        owner.RegisterFolder(root, Token);
        var first = Read(owner);
        var competitor = new LocalMarketData(Cache);
        var small = Request with { SourcePath = other };
        try
        {
            Assert.True(reached.Wait(TimeSpan.FromSeconds(10), Token));
            Assert.Equal(budget, owner.DiskUsage().Bytes);
            var error = await Assert.ThrowsAsync<IOException>(() => competitor.GetTradesAsync(small, Token));
            Assert.Contains("Insufficient", error.Message);
        }
        finally { resume.Set(); }
        Assert.Equal(expected, await first);
        Assert.Equal(1, decodes);
        Assert.Single((await competitor.GetTradesAsync(small, Token)).Rows);
        Assert.True(owner.DiskUsage().Bytes <= budget);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClockRepairCanReclaimExecutionsOutsideTheVisibleSelection(bool recordZero)
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        await library.GetTradesAsync(Request, Token);
        var clock = new FileInfo(Assert.Single(Directory.GetFiles(Cache, "*.clock.bin")));
        long budget = clock.Length;
        clock.Delete();
        library.ConfigureCache(new(DiskBytes: budget), Token);
        Assert.Single(Directory.GetFiles(Cache, "*.trades.bin"));
        var result = await library.GetTradesAsync(recordZero ? Request with { AsOfRecord = 0 }
            : Request with { StartUtc = Start + M1 }, Token);
        Assert.Empty(result.Rows);
        Assert.Equal("clock", Assert.Single(result.Source.Segments).Series);
        Assert.Empty(Directory.GetFiles(Cache, "*.trades.bin"));
        Assert.Equal(budget, library.DiskUsage().Bytes);
    }

    [Fact]
    public async Task EarlierRepairProtectsLaterVisibleOfflineExecutions()
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        await library.GetTradesAsync(Request, Token);
        var clock = Assert.Single(Directory.GetFiles(Cache, "*.clock.bin"));
        var executions = Assert.Single(Directory.GetFiles(Cache, "*.trades.bin"));

        var later = Path.Combine(root, "later.dbn.zst");
        ulong next = Edge + HistoryProjection.Day;
        using var recording = new SyntheticMboFile(next, symbol: Symbol);
        recording.Row('T', price: 102, size: 2, eventTime: next, receiveTime: next);
        File.WriteAllBytes(later, recording.Compress());
        library.RegisterFile(later, Token);
        var both = Request with { EndUtc = Request.EndUtc.AddDays(1), SourcePaths = [Original, later] };
        var expected = await library.GetTradesAsync(both, Token);
        var needed = Assert.Single(Directory.GetFiles(Cache, "*.trades.bin"), p => p != executions);
        File.SetLastAccessTimeUtc(needed, DateTime.UtcNow.AddDays(-1));
        File.Delete(later);

        string other = Path.Combine(root, "other.dbn.zst");
        Write(other, 103);
        library.RegisterFile(other, Token);
        await library.GetTradesAsync(Request with { SourcePath = other }, Token);
        // Repair must recover at least the truncated length from the other
        // recording, even though the offline series is the oldest candidate.
        library.ConfigureCache(new(DiskBytes: library.DiskUsage().Bytes), Token);
        using (var file = File.OpenWrite(clock)) file.SetLength(10);
        var actual = await library.GetTradesAsync(both, Token);
        Assert.Equal(expected.Rows, actual.Rows);
        Assert.Equal(601, actual.Rows.Count);
        Assert.True(File.Exists(needed));
    }

    [Fact]
    public async Task RepairedGenerationStaysChargedUntilEarlierReaderFinishes()
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        var request = Request with { SourcePath = Original };
        var expected = await library.GetTradesAsync(request, Token);
        var path = Assert.Single(Directory.GetFiles(Cache, "*.trades.bin"));
        long normal = library.DiskUsage().Bytes;
        long budget = normal + new FileInfo(path).Length;
        library.ConfigureCache(new(DiskBytes: budget), Token);
        using (var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite))
        {
            file.Seek(-(4 + 2 * 64 + 1), SeekOrigin.End);
            int last = file.ReadByte();
            file.Position--;
            file.WriteByte((byte)(last ^ 1));
        }
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
        await using var earlier = library.StreamTradesAsync(request, 1, Token).GetAsyncEnumerator(Token);
        Assert.True(await earlier.MoveNextAsync());
        var seen = new List<PublishedTrade>(earlier.Current.Rows);
        var repaired = await library.GetTradesAsync(request, Token);
        Assert.Equal(expected.Rows, repaired.Rows);
        Assert.Contains("Repaired", repaired.Source.Warning);
        Assert.Equal(budget, library.DiskUsage().Bytes);

        var other = Path.Combine(root, "small.dbn.zst");
        using var file2 = new SyntheticMboFile(Edge, symbol: Symbol);
        file2.Row('T', price: 99, size: 2, eventTime: Edge, receiveTime: Edge);
        File.WriteAllBytes(other, file2.Compress());
        library.RegisterFile(other, Token);
        var competing = Request with { SourcePath = other };
        await Assert.ThrowsAsync<IOException>(() => library.GetTradesAsync(competing, Token));
        while (await earlier.MoveNextAsync()) seen.AddRange(earlier.Current.Rows);
        Assert.Equal(expected.Rows, seen);
        Assert.Equal(normal, library.ConfigureCache(new(DiskBytes: budget), Token).Bytes);
        Assert.Single((await library.GetTradesAsync(competing, Token)).Rows);
        Assert.True(library.DiskUsage().Bytes <= budget);
    }

    [Theory]
    [InlineData(true, "prepare")]
    [InlineData(true, "decode")]
    [InlineData(false, "decode")]
    public async Task SharedClockUsesLiveDemandForSeries(bool cancelTrades, string pauseAt)
    {
        Write(Original, 101);
        using var a = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var reached = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var events = new ConcurrentQueue<string>();
        var reader = new LocalMarketData(Cache, progress =>
        {
            events.Enqueue(progress.Stage);
            if (progress.Stage == pauseAt)
            {
                reached.Set();
                if (!resume.Wait(TimeSpan.FromSeconds(15), Token)) throw new TimeoutException();
            }
        }, cancelTrades ? new(DiskBytes: 7000) : null);
        reader.RegisterFile(Original, Token);
        var first = reader.GetTradesAsync(cancelTrades ? Request : Request with { StartUtc = Start + M1 }, a.Token);
        Assert.True(reached.Wait(TimeSpan.FromSeconds(10), Token));
        var second = reader.GetTradesAsync(cancelTrades ? Request with { AsOfRecord = 0 } : Request, Token);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => reader.MemoryUsage.SharedWaits > 0, TimeSpan.FromSeconds(10)));
            if (cancelTrades)
            {
                a.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            }
        }
        finally { resume.Set(); }
        if (!cancelTrades) Assert.Empty((await first).Rows);
        Assert.Equal(cancelTrades ? 0 : 600, (await second).Rows.Count);
        Assert.Single(events, e => e == "decode");
        Assert.Equal(cancelTrades ? 0 : 1, Directory.GetFiles(Cache, "*.trades.bin").Length);
        Assert.True(reader.DiskUsage().Bytes <= reader.DiskUsage().Budget);
    }

    [Theory]
    [InlineData("trades", "validate-trades", false)]
    [InlineData("trades", "validate-trades", true)]
    [InlineData("m1", "validate-m1", false)]
    [InlineData("m1", "validate-m1", true)]
    [InlineData("trades", "publish", false)]
    [InlineData("m1", "publish", true)]
    [InlineData("trades", "validate-trades", false, true)]
    [InlineData("trades", "validate-trades", true, true)]
    [InlineData("m1", "publish", false, true)]
    [InlineData("m1", "publish", true, true)]
    public async Task ClockPublicationFollowsSurvivingDemand(string series, string stage, bool remove, bool check = false)
    {
        Write(Original, 101);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var paused = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var stages = new ConcurrentQueue<string>();
        var library = new LocalMarketData(Cache, progress =>
        {
            stages.Enqueue(progress.Stage);
            if (progress.Stage != stage) return;
            paused.Set();
            Assert.True(resume.Wait(TimeSpan.FromSeconds(15), Token));
        });
        library.RegisterFile(Original, Token);
        async Task<HistorySource> Read(HistoryRequest query, CancellationToken cancellation) => series == "m1"
            ? (await library.GetBarsAsync(query, M1, cancellation)).Source
            : (await library.GetTradesAsync(query, cancellation)).Source;

        var first = Read(Request, stop.Token);
        Assert.True(paused.Wait(TimeSpan.FromSeconds(10), Token));
        var remaining = Read(Request with { AsOfRecord = 0, CheckIntegrity = check }, Token);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => library.MemoryUsage.SharedWaits > 0, TimeSpan.FromSeconds(10)));
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            if (remove)
            {
                string revision = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Original)));
                byte[] key = SHA256.HashData(Encoding.UTF8.GetBytes($"TauTick/format2/calculation2/{series}/{revision}/7/{Symbol}"));
                File.Delete(Directory.EnumerateFiles(Cache, "*.tmp").Single(p => File.ReadAllBytes(p).AsSpan().StartsWith(key)));
            }
        }
        finally { resume.Set(); }
        if (check && remove)
        {
            await Assert.ThrowsAnyAsync<IOException>(() => remaining);
            Assert.Empty(Directory.GetFiles(Cache, "*.bin"));
        }
        else
        {
            var result = await remaining;
            Assert.Equal(check ? series : "clock", Assert.Single(result.Segments).Series);
            Assert.Single(Directory.GetFiles(Cache, "*.clock.bin"));
            Assert.Equal(check ? 1 : 0, Directory.GetFiles(Cache, $"*.{series}.bin").Length);
        }
        Assert.Single(stages, s => s == "decode");
        Assert.Empty(Directory.GetFiles(Cache, "*.tmp"));
        Assert.Equal(series, Assert.Single((await Read(Request, Token)).Segments).Series);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task IntegrityRankingRequiresPreparedDetailEvenWithoutVisiblePrints(bool minutes, bool recordZero)
    {
        string other = Path.Combine(root, "z.dbn.zst");
        Write(Original, 101);
        Write(other, 102);
        var library = new LocalMarketData(Cache);
        library.RegisterFolder(root, Token);
        async Task<HistorySource> Read(HistoryRequest query) => minutes
            ? (await library.GetBarsAsync(query, M1, Token)).Source
            : (await library.GetTradesAsync(query, Token)).Source;

        var clock = await Read(Request with { SourcePath = Original, AsOfRecord = 0 });
        Assert.Equal("clock", Assert.Single(clock.Segments).Series);
        await library.PinAsync("ready", Request with { SourcePath = other }, minutes ? M1 : null, Token);
        var budget = library.DiskUsage().Bytes;
        library.ConfigureCache(new(DiskBytes: budget), Token);
        var query = recordZero ? Request with { AsOfRecord = 0 } : Request with { StartUtc = Start + M1 };
        Assert.Equal(Original, (await Read(query)).Path);
        var check = query with { CheckIntegrity = true };
        Assert.Equal(other, (await Read(check with { SourcePath = other })).Path);
        var selected = await Read(check);
        Assert.Equal(other, selected.Path);
        var segment = Assert.Single(selected.Segments);
        Assert.Equal(minutes ? "m1" : "trades", segment.Series);
        Assert.Contains(", prepared,", segment.SelectionReason);
        Assert.True(selected.CacheHit);
        Assert.Equal(budget, library.DiskUsage().Bytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ColdIntegrityCheckAtRecordZeroPreparesBothFilesInOneDecode(bool minutes)
    {
        Write(Original, 101);
        var stages = new ConcurrentQueue<string>();
        var library = new LocalMarketData(Cache, p => stages.Enqueue(p.Stage));
        library.RegisterFile(Original, Token);
        var query = Request with { AsOfRecord = 0, CheckIntegrity = true };
        var source = minutes ? (await library.GetBarsAsync(query, M1, Token)).Source
            : (await library.GetTradesAsync(query, Token)).Source;
        string series = minutes ? "m1" : "trades";
        Assert.Equal(0, source.Cursor.Record);
        Assert.Equal(series, Assert.Single(source.Segments).Series);
        Assert.Contains($"check-{series}", stages);
        Assert.Single(stages, s => s == "decode");
    }

    [Fact]
    public async Task ClockFitsEvenWhenOptionalTradeBlocksWouldExceedBudget()
    {
        Write(Original, 101);
        var reader = new LocalMarketData(Cache, options: new(DiskBytes: 7000));
        reader.RegisterFile(Original, Token);
        Assert.Empty((await reader.GetTradesAsync(Request with { StartUtc = Start + M1 }, Token)).Rows);
        Assert.Single(Directory.GetFiles(Cache, "*.clock.bin"));
        Assert.Empty(Directory.GetFiles(Cache, "*.trades.bin"));
        Assert.Empty(Directory.GetFiles(Cache, "*.tmp"));
    }

    [Fact]
    public async Task ActiveReadersShareMemoryAndHoldDiskLeasesUntilDisposal()
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFolder(root, Token);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var first = library.StreamTradesAsync(Request, 1, stop.Token).GetAsyncEnumerator(Token);
        var second = library.StreamTradesAsync(Request, 1, Token).GetAsyncEnumerator(Token);
        try
        {
            Assert.True(await first.MoveNextAsync());
            var one = library.MemoryUsage;
            Assert.True(await second.MoveNextAsync());
            var two = library.MemoryUsage;
            Assert.True(one.ActiveBytes > 0);
            Assert.Equal(one.ActiveBytes, two.ActiveBytes);
            Assert.Equal(one.CatalogDecodes, two.CatalogDecodes);
            Assert.Equal(one.IndexReads, two.IndexReads);
            Assert.Equal(one.BlockReads, two.BlockReads);
            var tiny = new HistoryCacheOptions(MemoryBytes: 32, DiskBytes: 0);
            Assert.Throws<IOException>(() => library.ConfigureCache(tiny, Token));
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await first.MoveNextAsync());
            Assert.Throws<IOException>(() => library.ConfigureCache(tiny, Token));
            int count = 1;
            while (await second.MoveNextAsync()) count += second.Current.Rows.Count;
            Assert.Equal(600, count);
        }
        finally
        {
            await first.DisposeAsync();
            await second.DisposeAsync();
        }
        Assert.Equal(0, library.MemoryUsage.ActiveBytes);
        Assert.True(library.MemoryUsage.ResidentBytes <= 32);
        Assert.Equal(0, library.ConfigureCache(new(DiskBytes: 0), Token).Bytes);
        Assert.True(File.Exists(Original));
    }

    [Fact]
    public async Task PinProtectsOnlyRequestedSeriesAcrossRestartAndSpaceFailure()
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        var expected = await library.GetBarsAsync(Request, M1, Token);
        var pin = await library.PinAsync("overview", Request, M1, Token);
        await library.GetTradesAsync(Request, Token);
        var usage = library.DiskUsage();
        Assert.True(usage.Bytes > usage.PinnedBytes && usage.PinnedBytes > 0);
        var restarted = new LocalMarketData(Cache);
        Assert.Equal(pin, Assert.Single(restarted.Pins()));
        Assert.Equal(usage.PinnedBytes, restarted.ConfigureCache(new(DiskBytes: usage.PinnedBytes), Token).Bytes);
        var error = await Assert.ThrowsAsync<IOException>(() => restarted.GetTradesAsync(Request, Token));
        Assert.Contains("Insufficient", error.Message);
        Assert.Empty(Directory.GetFiles(Cache, "*.tmp"));
        Assert.Throws<IOException>(() => restarted.ConfigureCache(new(FreeSpaceReserveBytes: long.MaxValue), Token));
        File.Delete(Original);
        var offline = await HistoryCli.Run(["bars", Cache, Symbol, "2023-11-14T00:00Z", "2023-11-14T00:06Z",
            "--cursor", JsonSerializer.Serialize(pin.Cursor)]);
        Assert.Equal(0, offline.Report.GetProperty("source").GetProperty("OriginalBytesRead").GetInt64());
        Assert.Equal(expected.Rows, (await restarted.GetBarsAsync(Request, M1, Token)).Rows);
        restarted.Unpin("overview");
        Assert.Equal(0, restarted.ConfigureCache(new(DiskBytes: 0), Token).Bytes);
    }

    [Fact]
    public async Task PinDisclosesVerifiedReplacementWithMatchingMetadata()
    {
        var (original, replacement) = SameLengthRecordings(Symbol, 5, Symbol, 1);
        File.WriteAllBytes(Original, original);
        var stamp = File.GetLastWriteTimeUtc(Original);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        var pin = await library.PinAsync("saved", Request, cancellation: Token);
        var saved = Request with { AsOf = pin.Cursor };
        Assert.Null((await library.GetTradesAsync(saved, Token)).Source.Warning);
        File.WriteAllBytes(Original, replacement);
        File.SetLastWriteTimeUtc(Original, stamp);
        var current = await library.GetTradesAsync(Request with { CheckIntegrity = true }, Token);
        Assert.NotEqual(pin.Cursor.Origin, current.Source.Cursor.Origin);
        var restarted = new LocalMarketData(Cache);
        var pinned = await restarted.GetTradesAsync(saved, Token);
        Assert.Equal(pin.Cursor, pinned.Source.Cursor);
        Assert.Contains("pinned", pinned.Source.Warning);
        Assert.Contains(Original, Assert.Single(pinned.Source.Segments).Warning);
        Assert.Equal(0, pinned.Source.OriginalBytesRead);
        Assert.Equal(current.Source.Cursor, (await restarted.GetTradesAsync(Request, Token)).Source.Cursor);
    }

    [Fact]
    public async Task PinnedRevisionRemainsReadableWhenLivePathIsReplacedThenDisconnected()
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        var pin = await library.PinAsync("old", Request, M1, Token);
        Write(Original, 202);
        File.SetLastWriteTimeUtc(Original, DateTime.UtcNow.AddMinutes(-1));
        var current = await library.GetBarsAsync(Request, M1, Token);
        Assert.NotEqual(pin.Cursor.Origin, current.Source.Cursor.Origin);
        Assert.Equal(202, current.Rows[0].Values!.Open);
        var saved = Request with { AsOf = pin.Cursor };
        Assert.Equal(101, (await library.GetBarsAsync(saved, M1, Token)).Rows[0].Values!.Open);
        Assert.Equal(current.Source.Cursor, (await library.GetBarsAsync(Request, M1, Token)).Source.Cursor);
        File.Delete(Original);
        var offline = await HistoryCli.Run(["bars", Cache, Symbol, "2023-11-14T00:00Z", "2023-11-14T00:06Z",
            "--cursor", JsonSerializer.Serialize(pin.Cursor)]);
        Assert.Equal(pin.Cursor.Origin.Revision, offline.Report.GetProperty("source").GetProperty("Revision").GetString());
        Assert.Equal(101, (await library.GetBarsAsync(saved, M1, Token)).Rows[0].Values!.Open);
        Assert.Equal(202, (await library.GetBarsAsync(Request, M1, Token)).Rows[0].Values!.Open);
        Assert.Throws<IOException>(() => library.ConfigureCache(new(DiskBytes: 0), Token));
        Assert.Equal(101, (await library.GetBarsAsync(saved, M1, Token)).Rows[0].Values!.Open);
        library.Unpin("old");
        await Assert.ThrowsAsync<InvalidDataException>(() => library.GetBarsAsync(saved, M1, Token));
    }

    private void Execute(string sql)
    {
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(Cache, "history.sqlite"), Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Theory]
    [InlineData("decode")]
    [InlineData("validate-trades")]
    public async Task ExternalSpaceLossStopsPreparationBeforePublication(string stage)
    {
        Write(Original, 101);
        var drive = new DriveInfo(root);
        Assert.SkipWhen(drive.AvailableFreeSpace < 256L << 20, "Requires 256 MiB available on the temporary drive.");
        var external = Path.Combine(root, "external.bin");
        var library = new LocalMarketData(Cache, progress =>
        {
            if (progress.Stage != stage || File.Exists(external)) return;
            var bytes = new byte[1 << 20];
            new Random(23).NextBytes(bytes);
            using var file = File.Create(external);
            for (int i = 0; i < 32; i++) file.Write(bytes);
            file.Flush(true);
        });
        library.RegisterFile(Original, Token);
        long floor = drive.AvailableFreeSpace - (8L << 20);
        library.ConfigureCache(new(FreeSpaceReserveBytes: floor), Token);
        var error = await Assert.ThrowsAsync<IOException>(() => library.GetTradesAsync(Request, Token));
        Assert.Contains("Insufficient", error.Message);
        Assert.True(File.Exists(external));
        Assert.Empty(Directory.GetFiles(Cache, "*.bin"));
        Assert.Empty(Directory.GetFiles(Cache, "*.tmp"));
        Assert.Equal(0, library.DiskUsage().Bytes);
        library.ConfigureCache(new(), Token);
        Assert.Equal(600, (await library.GetTradesAsync(Request, Token)).Rows.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OverlappingRefreshRetainsChangeTimeAcrossRestart(bool ordinaryVerifiesLast)
    {
        string previous = Path.Combine(root, "previous.dbn.zst");
        using (var day = new SyntheticMboFile(Edge - HistoryProjection.Day, symbol: Symbol))
        {
            day.Row('T', price: 100, size: 2, eventTime: Edge - 1, receiveTime: Edge - 1);
            File.WriteAllBytes(previous, day.Compress());
        }
        var original = BoundedRecording(Symbol, 1, 101);
        int price = Enumerable.Range(120, 500).First(p => BoundedRecording(Symbol, 1, p).Length == original.Length);
        var replacement = BoundedRecording(Symbol, 1, price);
        File.WriteAllBytes(Original, original);
        var library = new LocalMarketData(Cache);
        library.RegisterFolder(root, Token);
        var both = Request with { StartUtc = Start.AddDays(-1) };
        var initial = await library.GetTradesAsync(both, Token);
        var inspected = await library.GetTradesAsync(Request, Token);
        var stamp = File.GetLastWriteTimeUtc(Original).AddMinutes(-1);
        File.SetLastWriteTimeUtc(previous, stamp);
        File.SetLastWriteTimeUtc(Original, stamp);

        // Both readers start with the same catalog selection. Pause the ordinary
        // reader before or after it reserves its observation of the second day.
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        var ordinary = new LocalMarketData(Cache, progress =>
        {
            if (progress.Stage != "verify" || progress.Path != (ordinaryVerifiesLast ? previous : Original)) return;
            paused.TrySetResult();
            Assert.True(resume.Wait(TimeSpan.FromSeconds(15), Token));
        });
        var checker = new LocalMarketData(Cache, progress =>
        {
            if (progress.Stage != "check-trades") return;
            checking.TrySetResult();
            Assert.True(finish.Wait(TimeSpan.FromSeconds(15), Token));
        });
        var refresh = ordinary.GetTradesAsync(both, Token);
        Task<HistoryBatch<PublishedTrade>> check;
        try
        {
            await paused.Task.WaitAsync(TimeSpan.FromSeconds(15), Token);
            check = checker.GetTradesAsync(Request with { AsOf = inspected.Source.Cursor, CheckIntegrity = true }, Token);
            await checking.Task.WaitAsync(TimeSpan.FromSeconds(15), Token);
            resume.Set();
            Assert.Equal(initial.Rows, (await refresh).Rows);
            File.WriteAllBytes(Original, replacement);
            File.SetLastWriteTimeUtc(Original, stamp);
        }
        finally { resume.Set(); finish.Set(); }
        var active = await check;
        Assert.Equal(inspected.Source.Cursor, active.Source.Cursor);
        Assert.Equal(inspected.Rows, active.Rows);

        var inventory = await HistoryCli.Run("list", Cache, Symbol);
        var item = Assert.Single(inventory.Report.EnumerateArray(), r => r.GetProperty("Path").GetString() == Original);
        Assert.Equal("Changed", item.GetProperty("Availability").GetString());
        var restarted = await HistoryCli.Run("trades", Cache, Symbol, "2023-11-14T00:00Z", "2023-11-14T00:06Z");
        var source = restarted.Report.GetProperty("source");
        Assert.Equal(Convert.ToHexString(SHA256.HashData(replacement)), source.GetProperty("Revision").GetString());
        Assert.True(source.GetProperty("OriginalBytesRead").GetInt64() >= replacement.Length);
        var row = JsonSerializer.Deserialize<JsonElement>(restarted.Rows).GetProperty("rows")[0];
        Assert.Equal(price * 1_000_000_000L, row.GetProperty("Print").GetProperty("PriceNanos").GetInt64());
        var warm = await library.GetTradesAsync(Request, Token);
        Assert.Equal(0, warm.Source.OriginalBytesRead);
        Assert.Equal(price * 1_000_000_000L, Assert.Single(warm.Rows).Print.PriceNanos);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            library.GetTradesAsync(Request with { AsOf = inspected.Source.Cursor }, Token));
    }

    [Fact]
    public async Task DisappearingReplacementCannotFallBackToOldRevisionDuringSharedVerification()
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        var before = await library.GetTradesAsync(Request, Token);
        var stamp = File.GetLastWriteTimeUtc(Original);
        Write(Original, 103);
        File.SetLastWriteTimeUtc(Original, stamp.AddMinutes(2));
        using var reached = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var reader = new LocalMarketData(Cache, progress =>
        {
            if (progress.Stage != "verify") return;
            reached.Set();
            if (!resume.Wait(TimeSpan.FromSeconds(15), Token)) throw new TimeoutException();
        });
        var first = reader.GetTradesAsync(Request, Token);
        Assert.True(reached.Wait(TimeSpan.FromSeconds(10), Token));
        var second = library.GetTradesAsync(Request with { AsOf = before.Source.Cursor }, Token);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => reader.MemoryUsage.SharedWaits > 0, TimeSpan.FromSeconds(10)));
            File.Move(Original, Original + ".moved");
        }
        finally { resume.Set(); }
        foreach (var read in new[] { first, second })
        {
            var failure = await Assert.ThrowsAsync<IOException>(() => read);
            Assert.Contains(Original, failure.Message);
        }
        File.Move(Original + ".moved", Original);
        File.SetLastWriteTimeUtc(Original, stamp);
        var after = await library.GetTradesAsync(Request, Token);
        Assert.NotEqual(before.Source.Revision, after.Source.Revision);
        Assert.Equal(103_000_000_000, after.Rows[0].Print.PriceNanos);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedRegistrationDisablesVerifiedHitsAcrossRestart(bool folder)
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        var expected = await library.GetTradesAsync(Request, Token);
        var stamp = File.GetLastWriteTimeUtc(Original);
        var valid = File.ReadAllBytes(Original);
        File.WriteAllBytes(Original, new byte[valid.Length]);
        File.SetLastWriteTimeUtc(Original, stamp);
        if (folder)
            Assert.Throws<ZstdSharp.ZstdException>(() => library.RegisterFolder(root, Token));
        else
            Assert.Throws<ZstdSharp.ZstdException>(() => library.RegisterFile(Original, Token));
        var inventory = await HistoryCli.Run(["list", Cache, Symbol]);
        var info = Assert.Single(inventory.Report.EnumerateArray());
        Assert.Equal("Changed", info.GetProperty("Availability").GetString());
        Assert.False(info.GetProperty("CoverageChecked").GetBoolean());
        var restarted = new LocalMarketData(Cache);
        await Assert.ThrowsAsync<ZstdSharp.ZstdException>(() => restarted.GetTradesAsync(Request, Token));
        File.WriteAllBytes(Original, valid);
        File.SetLastWriteTimeUtc(Original, stamp);
        var restored = await restarted.GetTradesAsync(Request, Token);
        Assert.Equal(expected.Rows, restored.Rows);
        Assert.True(restored.Source.OriginalBytesRead >= valid.Length);
        Assert.Equal(0, (await restarted.GetTradesAsync(Request, Token)).Source.OriginalBytesRead);
    }

    [Fact]
    public async Task RejectedDigestInvalidatesAnUnverifiedHeaderBeforeTheFirstOrdinaryLookup()
    {
        var (oldBytes, newBytes) = SameLengthRecordings(Symbol, 3, "NQZ2023", 3);
        File.WriteAllBytes(Original, oldBytes);
        var stamp = File.GetLastWriteTimeUtc(Original);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        string copy = Path.Combine(root, "reference.dbn.zst");
        Write(copy, 101);
        library.RegisterFile(copy, Token);
        var reference = await library.CaptureResearchAsync(Request with { SourcePath = copy }, 0, 1, "other file", Token);
        File.WriteAllBytes(Original, newBytes);
        File.SetLastWriteTimeUtc(Original, stamp);
        await Assert.ThrowsAsync<InvalidDataException>(() => library.ReopenResearchAsync(reference, [Original], Token));
        var restarted = new LocalMarketData(Cache);
        var changed = Assert.Single(restarted.Discover(Symbol, Token), i => i.Path == Original);
        Assert.Equal(RecordingAvailability.Changed, changed.Availability);
        var current = await restarted.GetTradesAsync(Request with { Symbol = "NQZ2023" }, Token);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(newBytes)), current.Source.Revision);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HeaderOnlyRegistrationDetectsSameSizeRewriteAfterRestart(bool legacy)
    {
        var (original, replacement) = SameLengthRecordings(Symbol, 3, "NQZ2023", 3);
        File.WriteAllBytes(Original, original);
        var stamp = File.GetLastWriteTimeUtc(Original);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        var item = Assert.Single(library.Discover(Symbol, Token));
        Assert.Equal(RecordingAvailability.Registered, item.Availability);
        Assert.Null(item.Revision);
        if (legacy) Execute("UPDATE recordings SET registered_stamp=json_remove(registered_stamp,'$.ChangeTime')");

        File.WriteAllBytes(Original, replacement);
        File.SetLastWriteTimeUtc(Original, stamp);
        var inventory = await HistoryCli.Run("list", Cache, Symbol);
        var changed = Assert.Single(inventory.Report.EnumerateArray());
        Assert.Equal("Changed", changed.GetProperty("Availability").GetString());
        var read = await HistoryCli.Run("trades", Cache, "NQZ2023", "2023-11-14T00:00Z", "2023-11-14T00:06Z");
        var source = read.Report.GetProperty("source");
        Assert.Equal(Convert.ToHexString(SHA256.HashData(replacement)), source.GetProperty("Revision").GetString());
        Assert.Empty(library.Discover(Symbol, Token));
        Assert.Equal(RecordingAvailability.Verified, Assert.Single(library.Discover("NQZ2023", Token)).Availability);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VerifiedNewMappingIsDiscoverableEvenWhenTheRequestedSymbolDisappears(bool prepared)
    {
        var (oldBytes, newBytes) = SameLengthRecordings(Symbol, 3, "NQZ2023", 3);
        File.WriteAllBytes(Original, oldBytes);
        var stamp = File.GetLastWriteTimeUtc(Original);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        if (prepared) await library.GetTradesAsync(Request, Token);
        File.WriteAllBytes(Original, newBytes);
        File.SetLastWriteTimeUtc(Original, stamp);
        var failure = await Assert.ThrowsAsync<InvalidDataException>(() =>
            library.GetTradesAsync(Request with { CheckIntegrity = true }, Token));
        Assert.Contains(Original, failure.Message);
        var restarted = new LocalMarketData(Cache);
        Assert.Empty(restarted.Discover(Symbol, Token));
        var changed = Assert.Single(restarted.Discover("NQZ2023", Token));
        Assert.Equal(RecordingAvailability.Verified, changed.Availability);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(newBytes)), changed.Revision);
        Assert.False(changed.CoverageChecked);
        var current = await restarted.GetTradesAsync(Request with { Symbol = "NQZ2023" }, Token);
        Assert.Equal(changed.Revision, current.Source.Revision);
        Assert.Single(current.Rows);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task IntegrityCheckRanksSameStampCompetitorsByTheirCurrentRevisions(bool minutes, bool restoreLonger)
    {
        var (longer, shorter) = SameLengthRecordings(Symbol, 5, Symbol, 1);
        var log = new List<HistoryProgress>();
        var library = new LocalMarketData(Cache, log.Add);
        string other = Path.Combine(root, "other.dbn.zst");
        File.WriteAllBytes(other, BoundedRecording(Symbol, 3, 100));
        File.WriteAllBytes(Original, longer);
        var stamp = File.GetLastWriteTimeUtc(Original);
        library.RegisterFolder(root, Token);

        async Task<HistorySource> Read(HistoryRequest request) => minutes
            ? (await library.GetBarsAsync(request, M1, Token)).Source
            : (await library.GetTradesAsync(request, Token)).Source;
        void Replace(byte[] bytes)
        {
            File.WriteAllBytes(Original, bytes);
            File.SetLastWriteTimeUtc(Original, stamp);
        }

        var exact = Request with { SourcePath = Original };
        var previous = await Read(exact);
        await Read(Request with { SourcePath = other });
        Replace(shorter);
        if (restoreLonger)
        {
            previous = await Read(exact with { CheckIntegrity = true });
            Replace(longer);
        }
        log.Clear();
        var first = await Read(Request with { CheckIntegrity = true });
        Assert.Equal(restoreLonger ? Original : other, first.Path);
        ulong overlap = (restoreLonger ? 5UL : 3UL) * Minute;
        Assert.Equal(new TradeCoverageRange(Edge, Edge + overlap), Assert.Single(first.Coverage));
        Assert.Contains($"verified overlap {overlap} ns", Assert.Single(first.Segments).SelectionReason);
        Assert.Single(log, p => p.Stage == "verify" && p.Path == Original);
        Assert.Single(log, p => p.Stage == "verify" && p.Path == other);
        Assert.DoesNotContain(log, p => p.Stage == "prepare");
        Assert.True(first.OriginalBytesRead >= first.Segments[0].OriginalBytesRead + longer.Length);
        var next = await new LocalMarketData(Cache).GetTradesAsync(Request, Token);
        Assert.Equal(first.Cursor, next.Source.Cursor);
        var repeated = await Read(Request with { CheckIntegrity = true });
        Assert.Equal(first.Cursor, repeated.Cursor);
        var stale = await Assert.ThrowsAsync<InvalidDataException>(() =>
            Read(Request with { AsOf = previous.Cursor, CheckIntegrity = true }));
        Assert.Contains(previous.Revision, stale.Message);
        var forced = await Read(exact);
        Assert.Equal(Original, forced.Path);
        Assert.NotEqual(previous.Revision, forced.Revision);
        Assert.Equal(0, library.MemoryUsage.ActiveBytes);
    }

    private static byte[] BoundedRecording(string symbol, ulong minutes, int price)
    {
        using var input = new SyntheticMboFile(Edge, symbol: symbol, end: Edge + 6 * Minute);
        input.Row('T', price: price, size: 2, eventTime: Edge, receiveTime: Edge);
        input.Row('N', eventTime: Edge + minutes * Minute, receiveTime: Edge + minutes * Minute);
        return input.Compress();
    }

    private static (byte[], byte[]) SameLengthRecordings(string oldSymbol, ulong oldMinutes, string newSymbol, ulong newMinutes)
    {
        var originals = new Dictionary<int, byte[]>();
        var replacements = new Dictionary<int, byte[]>();
        for (int i = 1; i <= 500; i++)
        {
            var before = BoundedRecording(oldSymbol, oldMinutes, i);
            var after = BoundedRecording(newSymbol, newMinutes, i + 500);
            originals[before.Length] = before;
            replacements[after.Length] = after;
            if (originals.TryGetValue(after.Length, out var original)) return (original, after);
            if (replacements.TryGetValue(before.Length, out var replacement)) return (before, replacement);
        }
        throw new InvalidOperationException("Could not construct equal-length synthetic inputs.");
    }

    private static (byte[] Before, byte[] Replacement) DifferentBoundsWithSameLength()
    {
        static byte[] Recording(int price, ulong minutes)
        {
            using var input = new SyntheticMboFile(Edge, symbol: Symbol, end: Edge + minutes * Minute);
            input.Row('T', price: price, size: 2, eventTime: Edge, receiveTime: Edge);
            input.Row('N', eventTime: Edge + Minute, receiveTime: Edge + Minute);
            return input.Compress();
        }

        byte[] before = Recording(101, 5);
        var replacement = Enumerable.Range(120, 500).Select(p => Recording(p, 2)).First(b => b.Length == before.Length);
        return (before, replacement);
    }

    private sealed class RenameOnRewind(string path, Action rename)
        : FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)
    {
        public override long Position
        {
            get => base.Position;
            set
            {
                base.Position = value;
                if (value == 0) rename();
            }
        }
    }

    [Fact]
    public void RenameAtHeaderRewindPreservesTheHashedSnapshot()
    {
        var (before, replacement) = DifferentBoundsWithSameLength();
        File.WriteAllBytes(Original, before);
        using var catalog = new HistoryCatalog(Cache);
        using var input = new RenameOnRewind(Original, () =>
        {
            File.Move(Original, Original + ".old");
            File.WriteAllBytes(Original, replacement);
        });
        var opened = FileSnapshot.Read(input.SafeFileHandle);
        string revision = Convert.ToHexString(SHA256.HashData(input));
        var header = catalog.ReadHashedHeader(Original, input, opened, catalog.BeginObservation(), Token, revision);
        Assert.Equal(Edge + 5 * Minute, header.DeclaredEnd);
        Assert.Equal(replacement, File.ReadAllBytes(Original));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DetachedHeaderCannotBePairedWithAnotherDigest(bool rewrite)
    {
        Assert.SkipWhen(rewrite && OperatingSystem.IsWindows(), "Windows denies in-place writes on an open recording.");
        var (before, replacement) = DifferentBoundsWithSameLength();
        File.WriteAllBytes(Original, before);
        var stamp = File.GetLastWriteTimeUtc(Original);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        var initial = await library.GetTradesAsync(Request, Token);
        bool detached = false;
        var checker = new LocalMarketData(Cache, progress =>
        {
            if (progress.Stage != "verify" || progress.Count != before.Length || detached) return;
            detached = true;
            if (rewrite)
            {
                File.WriteAllBytes(Original, replacement);
                File.SetLastWriteTimeUtc(Original, stamp);
            }
            File.Move(Original, Original + ".old");
            File.WriteAllBytes(Original, before);
            File.SetLastWriteTimeUtc(Original, stamp);
        });
        var read = checker.GetTradesAsync(Request with { AsOf = initial.Source.Cursor, CheckIntegrity = true }, Token);
        if (rewrite)
        {
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => read);
            Assert.Contains(Original, error.Message);
        }
        else
        {
            var active = await read;
            Assert.Equal(initial.Source.Revision, active.Source.Revision);
            Assert.Equal(Edge + 5 * Minute, Assert.Single(active.Source.Segments).DeclaredEnd);
        }
        Assert.True(detached);
        File.Delete(Original);
        var offline = await new LocalMarketData(Cache).GetTradesAsync(Request, Token);
        Assert.Equal(initial.Source.Revision, offline.Source.Revision);
        Assert.Equal(Edge + 5 * Minute, Assert.Single(offline.Source.Segments).DeclaredEnd);
    }

    [Fact]
    public async Task RejectedReplacementInvalidatesEarlierCursorEvenWithMatchingStamp()
    {
        var (before, replacement) = DifferentBoundsWithSameLength();
        File.WriteAllBytes(Original, before);
        var stamp = File.GetLastWriteTimeUtc(Original);
        string preferred = Path.Combine(root, "full.dbn.zst");
        Write(preferred, 202);
        var library = new LocalMarketData(Cache);
        library.RegisterFolder(root, Token);
        var prior = await library.GetTradesAsync(Request with { SourcePath = Original }, Token);
        await library.GetTradesAsync(Request with { SourcePath = preferred }, Token);
        File.WriteAllBytes(Original, replacement);
        File.SetLastWriteTimeUtc(Original, stamp);
        var current = await library.GetTradesAsync(Request with { CheckIntegrity = true }, Token);
        Assert.Equal(preferred, current.Source.Path);
        var restarted = new LocalMarketData(Cache);
        var changed = Assert.Single(restarted.Discover(Symbol, Token), i => i.Path == Original);
        Assert.Equal(Edge + 2 * Minute, changed.DeclaredEnd);
        Assert.Null(changed.Revision);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            restarted.GetTradesAsync(Request with { AsOf = prior.Source.Cursor }, Token));
        var next = await restarted.GetTradesAsync(Request with { SourcePath = Original }, Token);
        Assert.NotEqual(prior.Rows[0].Print.PriceNanos, next.Rows[0].Print.PriceNanos);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyChosenHeadersAndEvidenceRemainActiveDuringEnumeration(bool exact)
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache, options: new(MemoryBytes: 0));
        library.RegisterFile(Original, Token);
        var saved = (await library.GetTradesAsync(Request with { SourcePath = Original }, Token)).Source.Cursor;
        async Task<long> Active()
        {
            var request = exact ? Request with { AsOf = saved } : Request;
            await using var reader = library.StreamTradesAsync(request, 1, Token).GetAsyncEnumerator(Token);
            Assert.True(await reader.MoveNextAsync());
            Assert.Equal(Original, reader.Current.Source.Path);
            library.ReleaseUnusedMemory();
            Assert.Equal(library.MemoryUsage.ActiveBytes, library.MemoryUsage.ResidentBytes);
            return library.MemoryUsage.ActiveBytes;
        }
        long expected = await Active();
        var competing = Path.Combine(root, "competing.dbn.zst");
        Write(competing, 102, gap: true);
        library.RegisterFile(competing, Token);
        await library.GetTradesAsync(Request with { SourcePath = competing }, Token);
        using var unrelated = new SyntheticMboFile(Edge, symbol: "NQZ2023");
        unrelated.Row('T', price: 500, size: 2, eventTime: Edge, receiveTime: Edge);
        byte[] content = unrelated.Compress();
        string others = Directory.CreateDirectory(Path.Combine(root, "unrelated")).FullName;
        for (int i = 0; i < 40; i++)
            File.WriteAllBytes(Path.Combine(others, $"other-{i}.dbn.zst"), content);
        Assert.Equal(40, library.RegisterFolder(others, Token).Count);
        Assert.Equal(expected, await Active());
        Assert.Equal(0, library.MemoryUsage.ActiveBytes);
    }

    [Fact]
    public async Task OfflineSelectionChecksDetailAtTheRequestedCompletedRecord()
    {
        var library = new LocalMarketData(Cache);
        string empty = Path.Combine(root, "a.dbn.zst");
        foreach (var path in new[] { empty, Original })
        {
            uint id = path == empty ? 8u : 7u;
            using var input = new SyntheticMboFile(Edge, symbol: Symbol);
            input.Row('N', instrument: id, eventTime: Edge, receiveTime: Edge);
            input.Row('T', instrument: id, price: 99, size: 2, eventTime: Edge + 1, receiveTime: Edge + 1);
            File.WriteAllBytes(path, input.Compress());
            library.RegisterFile(path, Token);
            await library.GetTradesAsync(Request with { SourcePath = path, AsOfRecord = 0 }, Token);
            File.Delete(path);
        }
        Assert.Empty(Directory.GetFiles(Cache, "*.trades.bin"));
        var early = Request with { AsOfRecord = 1 };
        var expected = await library.GetTradesAsync(early with { SourcePath = Original }, Token);
        var automatic = await library.GetTradesAsync(early, Token);
        Assert.Equal(expected.Source.Cursor.Origin, automatic.Source.Cursor.Origin);
        Assert.Equal(1, automatic.Source.Cursor.Record);
        Assert.Empty(automatic.Rows);
        Assert.Equal("clock", Assert.Single(automatic.Source.Segments).Series);
        Assert.Equal(Original, (await library.GetBarsAsync(early, M1, Token)).Source.Path);
    }

    [Fact]
    public async Task OfflineSelectionRanksOnlyCoverageThroughTheRequestedCompletion()
    {
        var library = new LocalMarketData(Cache);
        string later = Path.Combine(root, "a.dbn.zst");
        foreach (var path in new[] { Original, later })
        {
            using var input = new SyntheticMboFile(Edge, symbol: Symbol);
            if (path == later)
                input.Row('N', instrument: 8, eventTime: Edge, receiveTime: Edge);
            ulong time = Edge + (path == later ? 2UL : 1UL) * Minute;
            input.Row('T', price: 99, size: 2, eventTime: time, receiveTime: time);
            File.WriteAllBytes(path, input.Compress());
            library.RegisterFile(path, Token);
            await library.GetTradesAsync(Request with { SourcePath = path }, Token);
            File.Delete(path);
        }
        Assert.Equal(later, (await library.GetTradesAsync(Request, Token)).Source.Path);
        var early = await library.GetTradesAsync(Request with { AsOfRecord = 1 }, Token);
        Assert.Equal(Original, early.Source.Path);
        Assert.Equal(1, Assert.Single(early.Rows).VisibleAt.Record);
        Assert.Equal(new TradeCoverageRange(Edge, Edge + Minute), Assert.Single(early.Source.Coverage));
        Assert.Contains($"at completed record 1, verified overlap {Minute} ns", Assert.Single(early.Source.Segments).SelectionReason);
        var before = await library.GetTradesAsync(Request with { AsOfRecord = 0 }, Token);
        Assert.Contains("verified overlap 0 ns", Assert.Single(before.Source.Segments).SelectionReason);
    }

    [Fact]
    public async Task PublishedStagingPathsCanBeReusedImmediatelyByAnOriginal()
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        string? path = null;
        var reader = new LocalMarketData(Cache, progress =>
        {
            if (progress.Stage == "validate-clock")
                path = Directory.EnumerateFiles(Cache, "*.tmp").First();
            if (progress.Stage != "prepared") return;
            Assert.NotNull(path);
            File.Copy(Original, path);
            library.RegisterFile(path, Token);
        });
        await reader.GetTradesAsync(Request, Token);
        Assert.NotNull(path);
        Assert.Equal(File.ReadAllBytes(Original), File.ReadAllBytes(path));
        Assert.Equal(RecordingAvailability.Registered, Assert.Single(library.Discover(Symbol, Token), i => i.Path == path).Availability);
    }

    [Fact]
    public async Task ReusedStagingPathDuringValidationCannotBePublishedOrDeleted()
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        string revision = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Original)));
        byte[] key = SHA256.HashData(Encoding.UTF8.GetBytes($"TauTick/format2/calculation2/clock/{revision}/7/{Symbol}"));
        string? path = null;
        var reader = new LocalMarketData(Cache, progress =>
        {
            if (progress.Stage != "validate-trades") return;
            path = Directory.EnumerateFiles(Cache, "*.tmp").Single(p => File.ReadAllBytes(p).AsSpan().StartsWith(key));
            File.Delete(path);
            File.Copy(Original, path);
            library.RegisterFile(path, Token);
        });
        var failure = await Assert.ThrowsAsync<IOException>(() => reader.GetTradesAsync(Request, Token));
        Assert.Contains("ownership", failure.Message);
        Assert.NotNull(path);
        Assert.Equal(0, library.ConfigureCache(new(DiskBytes: 0), Token).Bytes);
        Assert.Equal(File.ReadAllBytes(Original), File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("clock", true)]
    [InlineData("clock", false)]
    [InlineData("trades", true)]
    [InlineData("trades", false)]
    public async Task PublicationRejectsChangedValidatedBytesEvenWithMatchingIdentity(string series, bool extend)
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        var expected = await library.GetTradesAsync(Request, Token);
        long limit = library.DiskUsage().Bytes;
        var original = File.ReadAllBytes(Assert.Single(Directory.GetFiles(Cache, $"*.{series}.bin")));
        library.ConfigureCache(new(DiskBytes: 0), Token);
        library.ConfigureCache(new(DiskBytes: limit), Token);
        bool replaced = false;
        var reader = new LocalMarketData(Cache, progress =>
        {
            if (progress.Stage != "validate-trades") return;
            string path = Directory.EnumerateFiles(Cache, "*.tmp").Single(p => File.ReadAllBytes(p).SequenceEqual(original));
            var stamp = File.GetLastWriteTimeUtc(path);
            byte[] replacement = extend ? [..original[..32], ..new byte[original.Length + 4096]] : original.ToArray();
            replacement[32] ^= 1;
            File.Delete(path);
            File.WriteAllBytes(path, replacement);
            File.SetLastWriteTimeUtc(path, stamp);
            replaced = true;
        });
        await Assert.ThrowsAnyAsync<IOException>(() => reader.GetTradesAsync(Request, Token));
        Assert.True(replaced);
        Assert.Empty(Directory.GetFiles(Cache, "*.bin"));
        Assert.Empty(Directory.GetFiles(Cache, "*.tmp"));
        Assert.Equal(0, reader.DiskUsage().Bytes);
        Assert.Equal(expected.Rows, (await library.GetTradesAsync(Request, Token)).Rows);
        Assert.Equal(limit, reader.DiskUsage().Bytes);
    }

    [Fact]
    public async Task LegacyClockWithPossibleInitialNoticeRebuildsOnceAndKeepsPinnedSeries()
    {
        using var file = new SyntheticMboFile(Edge, symbol: Symbol, end: Edge + 6 * Minute);
        file.Row('N', flags: Gap | Last, instrument: 8, eventTime: Edge + Minute, receiveTime: Edge + Minute);
        file.Row('R', eventTime: Edge + 1, receiveTime: Edge + Minute + 1);
        file.Row('T', price: 105, size: 1, eventTime: Edge + 2, receiveTime: Edge + Minute + 2);
        File.WriteAllBytes(Original, file.Compress());
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        var pin = await library.PinAsync("gap", Request, M1, Token);
        var minuteFile = Assert.Single(Directory.GetFiles(Cache, "*.m1.bin"));
        var written = File.GetLastWriteTimeUtc(minuteFile);
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(Cache, "history.sqlite"), Pooling = false }.ToString()))
        {
            db.Open();
            db.CreateFunction("digest", (string data) => SHA256.HashData(Encoding.UTF8.GetBytes(data)));
            using var command = db.CreateCommand();
            command.CommandText = """
                UPDATE entries SET coverage=json_remove(coverage,'$.Boundary.FirstWatermark') WHERE series='clock';
                UPDATE entries SET coverage_hash=digest(coverage) WHERE series='clock';
                """;
            command.ExecuteNonQuery();
        }
        var query = Request with { AsOf = pin.Cursor };
        var upgraded = await new LocalMarketData(Cache).GetBarsAsync(query, M1, Token);
        Assert.False(upgraded.Source.CacheHit);
        Assert.Equal(3, upgraded.Rows[0].CorrectionRecord);
        Assert.True(upgraded.Rows[0].IsClosed);
        Assert.Equal(written, File.GetLastWriteTimeUtc(minuteFile));
        File.Delete(Original);
        var offline = await new LocalMarketData(Cache).GetBarsAsync(query, M1, Token);
        Assert.True(offline.Source.CacheHit);
        Assert.Equal(upgraded.Rows, offline.Rows);
        Assert.Equal(library.DiskUsage().Bytes, library.DiskUsage().PinnedBytes);
    }

    [Fact]
    public async Task ReplacedSeriesWithUnchangedLengthAndTimestampCannotReuseWarmBlocks()
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        var expected = await library.GetTradesAsync(Request, Token);
        string target = Assert.Single(Directory.GetFiles(Cache, "*.trades.bin"));
        var stamp = File.GetLastWriteTimeUtc(target);
        byte[] damaged = File.ReadAllBytes(target);
        damaged[32] ^= 1;
        File.WriteAllBytes(target + ".new", damaged);
        File.SetLastWriteTimeUtc(target + ".new", stamp);
        File.Move(target + ".new", target, overwrite: true);

        var stages = new ConcurrentQueue<string>();
        var reader = new LocalMarketData(Cache, progress => stages.Enqueue(progress.Stage));
        var repaired = await reader.GetTradesAsync(Request, Token);
        Assert.Equal(expected.Rows, repaired.Rows);
        Assert.Single(stages, s => s == "repair");
        Assert.Equal(0, (await library.GetTradesAsync(Request, Token)).Source.OriginalBytesRead);
    }

    [Theory]
    [InlineData("identity")]
    [InlineData("change-time")]
    [InlineData("null-change-time")]
    public async Task LegacyCatalogReverifiesOnceAndReusesPreparedSeries(string missing)
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        var expected = await library.GetTradesAsync(Request, Token);
        Execute(missing switch
        {
            "identity" => """
                UPDATE recordings SET registered_stamp=json_remove(registered_stamp,'$.Identity'),
                    verification=json_remove(verification,'$.Stamp.Identity')
                """,
            "change-time" => "UPDATE recordings SET verification=json_remove(verification,'$.ChangeTime')",
            _ => "UPDATE recordings SET verification=json_set(verification,'$.ChangeTime',NULL)"
        });
        var restarted = new LocalMarketData(Cache);
        var upgraded = await restarted.GetTradesAsync(Request, Token);
        Assert.True(upgraded.Source.OriginalBytesRead >= new FileInfo(Original).Length);
        Assert.True(upgraded.Source.CacheHit);
        Assert.Equal(expected.Rows, upgraded.Rows);
        Assert.Equal(0, (await new LocalMarketData(Cache).GetTradesAsync(Request, Token)).Source.OriginalBytesRead);
    }

    [Theory]
    [InlineData("clock", false)]
    [InlineData("trades", false)]
    [InlineData("trades", true)]
    public async Task StagingMustStillMatchAfterWaitingForPublicationLock(string series, bool editInPlace)
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        string revision = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Original)));
        byte[] key = SHA256.HashData(Encoding.UTF8.GetBytes($"TauTick/format2/calculation2/{series}/{revision}/7/{Symbol}"));
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(Cache, "history.sqlite"), Pooling = false }.ToString());
        db.Open();
        var staged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var locked = new ManualResetEventSlim();
        var stages = new ConcurrentQueue<string>();
        var reader = new LocalMarketData(Cache, progress =>
        {
            stages.Enqueue(progress.Stage);
            if (progress.Stage != "publish") return;
            staged.SetResult();
            Assert.True(locked.Wait(TimeSpan.FromSeconds(15), Token));
        });
        var read = reader.GetTradesAsync(Request, Token);
        await staged.Task.WaitAsync(TimeSpan.FromSeconds(15), Token);
        using (var transaction = db.BeginTransaction())
        {
            locked.Set();
            string path = Directory.EnumerateFiles(Cache, "*.tmp").Single(p => File.ReadAllBytes(p).AsSpan().StartsWith(key));
            var modified = File.GetLastWriteTimeUtc(path);
            byte[] replacement = File.ReadAllBytes(path);
            replacement[32] ^= 1;
            if (!editInPlace) File.Move(path, Path.Combine(root, "detached"));
            File.WriteAllBytes(path, replacement);
            File.SetLastWriteTimeUtc(path, modified);
            transaction.Commit();
        }
        await Assert.ThrowsAnyAsync<IOException>(() => read);
        Assert.DoesNotContain("prepared", stages);
        Assert.DoesNotContain("repair", stages);
        Assert.Empty(Directory.GetFiles(Cache, "*.bin"));
        Assert.Empty(Directory.GetFiles(Cache, "*.tmp"));
        Assert.Equal(0, library.DiskUsage().Bytes);
        Assert.Equal(600, (await new LocalMarketData(Cache).GetTradesAsync(Request, Token)).Rows.Count);
    }

    [Fact]
    public async Task EvictionRequiresMoreThanOneMatchingIdentityByte()
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        await library.GetTradesAsync(Request, Token);
        string file = Assert.Single(Directory.GetFiles(Cache, "*.clock.bin"));
        byte[] replacement = File.ReadAllBytes(file)[..1];
        File.Delete(file);
        File.WriteAllBytes(file, replacement);
        Assert.Throws<IOException>(() => library.ConfigureCache(new(DiskBytes: 0), Token));
        Assert.Equal(replacement, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task EmptyIndexIsNotEvidenceForEvictionOrRepairOfAReplacedFile()
    {
        using var input = new SyntheticMboFile(Edge, symbol: Symbol);
        input.Row('N', instrument: 8, eventTime: Edge, receiveTime: Edge);
        File.WriteAllBytes(Original, input.Compress());
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        Assert.Empty((await library.GetTradesAsync(Request, Token)).Rows);
        string path = Assert.Single(Directory.GetFiles(Cache, "*.clock.bin"));
        byte[] realClock = File.ReadAllBytes(path);
        Assert.Equal(36, realClock.Length);
        var replacement = new byte[realClock.Length];
        File.WriteAllBytes(path, replacement);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
        Assert.Throws<IOException>(() => library.ConfigureCache(new(DiskBytes: 0), Token));
        Assert.Equal(replacement, File.ReadAllBytes(path));
        library.ConfigureCache(new(), Token);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => library.GetTradesAsync(Request, Token));
        Assert.Contains("ownership", error.Message);
        Assert.Equal(replacement, File.ReadAllBytes(path));
        // A genuine empty clock with a damaged footer still has an intact identity.
        File.WriteAllBytes(path, realClock[..^1]);
        var repaired = await library.GetTradesAsync(Request, Token);
        Assert.Empty(repaired.Rows);
        Assert.Equal(realClock, File.ReadAllBytes(path));
        Assert.Equal(0, library.ConfigureCache(new(DiskBytes: 0), Token).Bytes);
    }

    [Fact]
    public async Task EmptyClockBackupNeedsIndependentEvidenceDuringRecovery()
    {
        using var input = new SyntheticMboFile(Edge, symbol: Symbol);
        input.Row('N', instrument: 8, eventTime: Edge, receiveTime: Edge);
        File.WriteAllBytes(Original, input.Compress());
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        await library.GetTradesAsync(Request, Token);
        var clock = Assert.Single(Directory.GetFiles(Cache, "*.clock.bin"));
        string backup = Guid.NewGuid().ToString("D");
        string unrelated = Guid.NewGuid().ToString("D");
        string PathFor(string id) => Path.Combine(Cache, $"history-{id}.retired");
        foreach (var id in new[] { backup, unrelated })
            Execute($"""
                INSERT INTO retired VALUES ('{id}');
                INSERT INTO retired_evidence SELECT '{id}',name,digest FROM entries WHERE series='clock'
                """);
        File.Copy(clock, PathFor(backup));
        var replacement = new byte[36];
        File.WriteAllBytes(PathFor(unrelated), replacement);
        Assert.Equal(72, library.DiskUsage().Bytes);
        Assert.Equal(0, library.ConfigureCache(new(DiskBytes: 0), Token).Bytes);
        Assert.False(File.Exists(PathFor(backup)));
        Assert.Equal(replacement, File.ReadAllBytes(PathFor(unrelated)));
    }

    [Fact]
    public async Task RepairAndEvictionCannotOverwriteAnUnrelatedRecordingAtAPreviouslyOwnedPath()
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        await library.GetTradesAsync(Request, Token);
        string path = Assert.Single(Directory.GetFiles(Cache, "*.clock.bin"));
        Write(path, 202);
        var expected = File.ReadAllBytes(path);
        var failure = await Assert.ThrowsAsync<InvalidDataException>(() => library.GetTradesAsync(Request, Token));
        Assert.Contains("ownership", failure.Message);
        Assert.Throws<IOException>(() => library.ConfigureCache(new(DiskBytes: 0), Token));
        Assert.Equal(expected, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("clock", false)]
    [InlineData("clock", true)]
    [InlineData("trades", false)]
    [InlineData("trades", true)]
    [InlineData("m1", false)]
    [InlineData("m1", true)]
    public async Task OriginalRegisteredAfterPublicationStopsTheReadSafely(string series, bool repair)
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        string Published() => Assert.Single(Directory.GetFiles(Cache, $"*.{series}.bin"));
        Task Read(LocalMarketData reader) => series == "m1"
            ? reader.GetBarsAsync(Request, M1, Token)
            : reader.GetTradesAsync(Request, Token);
        if (repair)
        {
            await Read(library);
            File.Delete(Published());
        }

        string? path = null;
        byte[]? replacement = null;
        var stages = new ConcurrentQueue<string>();
        var racing = new LocalMarketData(Cache, progress =>
        {
            stages.Enqueue(progress.Stage);
            if (progress.Stage != "prepared" || path != null) return;
            path = Published();
            File.Delete(path);
            Write(path, 202);
            replacement = File.ReadAllBytes(path);
            library.RegisterFile(path, Token);
        });
        var failure = await Assert.ThrowsAsync(repair ? typeof(InvalidDataException) : typeof(IOException), () => Read(racing));
        Assert.NotNull(path);
        Assert.Contains(path, failure.Message);
        Assert.Contains("registered original", failure.Message);
        Assert.Single(stages, stage => stage == "prepare");
        Assert.Equal(repair ? 1 : 0, stages.Count(stage => stage == "repair"));
        Assert.Equal(0, library.ConfigureCache(new(DiskBytes: 0), Token).Bytes);
        Assert.Equal(replacement, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("clock")]
    [InlineData("trades")]
    public async Task RegisteredOriginalAtCommittedPathIsExcludedFromDiskBudget(string series)
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        await library.GetTradesAsync(Request, Token);
        string path = Assert.Single(Directory.GetFiles(Cache, $"*.{series}.bin"));
        string remaining = Assert.Single(Directory.GetFiles(Cache, "*.bin"), p => p != path);
        long limit = new FileInfo(remaining).Length;
        Write(path, 202);
        var bytes = File.ReadAllBytes(path);
        library.RegisterFile(path, Token);
        var restarted = new LocalMarketData(Cache);
        Assert.Equal(limit, restarted.DiskUsage().Bytes);
        Assert.Equal(limit, restarted.ConfigureCache(new(DiskBytes: limit), Token).Bytes);
        Assert.True(File.Exists(remaining));
        var original = Assert.Single(restarted.Discover(Symbol, Token), i => i.Path == Original);
        if (series == "clock") Assert.False(original.CoverageChecked);
        else Assert.False(original.ExecutionsCached);
        restarted.ConfigureCache(new(), Token);
        await Assert.ThrowsAnyAsync<IOException>(() => restarted.GetTradesAsync(Request with { SourcePath = Original }, Token));
        Assert.Equal(0, restarted.ConfigureCache(new(DiskBytes: 0), Token).Bytes);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task RolledBackReplacementDoesNotOwnAnUnrelatedFileAtTheBackupPath()
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        await library.GetTradesAsync(Request, Token);
        using (var file = File.OpenWrite(Assert.Single(Directory.GetFiles(Cache, "*.trades.bin"))))
            file.SetLength(10);
        Execute("""
            CREATE TRIGGER reject_replacement BEFORE INSERT ON entries
            BEGIN SELECT RAISE(ABORT,'replacement interrupted'); END
            """);
        await Assert.ThrowsAsync<InvalidDataException>(() => library.GetTradesAsync(Request, Token));
        long baseline = library.DiskUsage().Bytes;
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(Cache, "history.sqlite"), Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT id FROM retired";
        string unrelated = Path.Combine(Cache, $"history-{command.ExecuteScalar()}.retired");
        Write(unrelated, 202);
        var expected = File.ReadAllBytes(unrelated);
        Assert.Equal(baseline, library.DiskUsage().Bytes);
        library.ConfigureCache(new(), Token);
        Assert.Equal(expected, File.ReadAllBytes(unrelated));
    }

    [Fact]
    public async Task FailedRenameIntentDoesNotOwnARecordingPlacedAtTheDestination()
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        Execute("""
            CREATE TRIGGER reject_second BEFORE INSERT ON entries WHEN (SELECT count(*) FROM entries) = 1
            BEGIN SELECT RAISE(ABORT,'publication interrupted'); END
            """);
        await Assert.ThrowsAsync<SqliteException>(() => library.GetTradesAsync(Request, Token));
        Assert.Empty(Directory.GetFiles(Cache, "*.bin"));
        string revision = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Original)));
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"TauTick/format2/calculation2/clock/{revision}/7/{Symbol}")));
        string unrelated = Path.Combine(Cache, key + ".clock.bin");
        Write(unrelated, 202);
        var expected = File.ReadAllBytes(unrelated);
        var restarted = new LocalMarketData(Cache);
        Assert.Equal(0, restarted.DiskUsage().Bytes);
        Assert.Equal(0, restarted.ConfigureCache(new(DiskBytes: 0), Token).Bytes);
        Assert.Equal(expected, File.ReadAllBytes(unrelated));
    }

    [Theory]
    [InlineData("")]
    [InlineData("history-")]
    public async Task StagingIdentitySurvivesReplacementAndEviction(string prefix)
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        var old = await library.GetTradesAsync(Request, Token);
        var bytes = File.ReadAllBytes(Assert.Single(Directory.GetFiles(Cache, "*.trades.bin")));
        library.ConfigureCache(new(DiskBytes: 0), Token);
        library.ConfigureCache(new(), Token);
        Write(Original, 202);
        var replacement = await library.GetTradesAsync(Request with { CheckIntegrity = true }, Token);
        Assert.NotEqual(old.Source.Revision, replacement.Source.Revision);
        long baseline = library.DiskUsage().Bytes;
        var abandoned = Path.Combine(Cache, $"{prefix}{Guid.NewGuid():D}.tmp");
        var other = Path.Combine(Cache, $"{prefix}{Guid.NewGuid():D}.tmp");
        File.WriteAllBytes(abandoned, bytes);
        File.Copy(Original, other);
        var restarted = new LocalMarketData(Cache);
        Assert.Equal(baseline + bytes.Length, restarted.DiskUsage().Bytes);
        Assert.Equal(0, restarted.ConfigureCache(new(DiskBytes: 0), Token).Bytes);
        Assert.False(File.Exists(abandoned));
        Assert.Equal(File.ReadAllBytes(Original), File.ReadAllBytes(other));
    }

    [Fact]
    public async Task StagingRecoveryPreservesRecordingsAndUnownedFilesInTheCacheDirectory()
    {
        Directory.CreateDirectory(Cache);
        string original = Path.Combine(Cache, $"history-{Guid.NewGuid():D}.tmp");
        string unrelated = Path.Combine(Cache, $"history-{Guid.NewGuid():D}.tmp");
        Write(original, 101);
        byte[] source = File.ReadAllBytes(original);
        File.WriteAllBytes(unrelated, source);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(original, Token);
        Assert.Equal(600, (await library.GetTradesAsync(Request, Token)).Rows.Count);
        var staged = Path.Combine(Cache, $"history-{Guid.NewGuid():D}.tmp");
        File.Copy(Assert.Single(Directory.GetFiles(Cache, "*.clock.bin")), staged);
        Assert.Equal(0, library.ConfigureCache(new(DiskBytes: 0), Token).Bytes);
        Assert.False(File.Exists(staged));
        Assert.Equal(source, File.ReadAllBytes(original));
        Assert.Equal(source, File.ReadAllBytes(unrelated));
    }

    [Fact]
    public async Task PublicationCannotTakeOwnershipOfARecordingAtTheDerivedPath()
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        string revision = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Original)));
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"TauTick/format2/calculation2/clock/{revision}/7/{Symbol}")));
        string collision = Path.Combine(Cache, key + ".clock.bin");
        Write(collision, 202);
        byte[] source = File.ReadAllBytes(collision);
        var error = await Assert.ThrowsAsync<IOException>(() => library.GetTradesAsync(Request, Token));
        Assert.Contains(collision, error.Message);
        Assert.Equal(0, library.ConfigureCache(new(DiskBytes: 0), Token).Bytes);
        Assert.Equal(source, File.ReadAllBytes(collision));
    }

    [Fact]
    public async Task LegacyRenamesWithoutCatalogRowsAreChargedAndRecoveredByIdentity()
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        var expected = await library.GetTradesAsync(Request, Token);
        var binaries = Directory.GetFiles(Cache, "*.bin");
        Assert.Equal(2, binaries.Length);
        long length = binaries.Sum(p => new FileInfo(p).Length);
        // A pre-journal process stopped after both renames but before SQLite commit.
        Execute("DELETE FROM entries; DELETE FROM publishing");
        string unrelated = Path.Combine(Cache, new string('B', 64) + ".clock.bin");
        File.Copy(binaries[0], unrelated);
        var restarted = new LocalMarketData(Cache);
        Assert.Equal(length, restarted.DiskUsage().Bytes);
        Assert.Equal(0, restarted.ConfigureCache(new(DiskBytes: 0), Token).Bytes);
        Assert.All(binaries, path => Assert.False(File.Exists(path)));
        Assert.True(File.Exists(unrelated));
        restarted.ConfigureCache(new(), Token);
        Assert.Equal(expected.Rows, (await restarted.GetTradesAsync(Request, Token)).Rows);
    }

    [Fact]
    public async Task FailedPublicationCannotLeaveUnchargedFiles()
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        Execute("""
            CREATE TRIGGER reject_second BEFORE INSERT ON entries WHEN (SELECT count(*) FROM entries) = 1
            BEGIN SELECT RAISE(ABORT,'publication interrupted'); END
            """);
        await Assert.ThrowsAsync<SqliteException>(() => library.GetTradesAsync(Request, Token));
        Assert.Empty(Directory.GetFiles(Cache, "*.tmp"));
        Assert.Empty(Directory.GetFiles(Cache, "*.bin"));
        Execute("DROP TRIGGER reject_second");
        // Simulate exit after a rename but before the catalog commit.
        string revision = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Original)));
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"TauTick/format2/calculation2/clock/{revision}/7/{Symbol}")));
        File.WriteAllBytes(Path.Combine(Cache, key + ".clock.bin"), Convert.FromHexString(key));
        Assert.Equal(32, library.DiskUsage().Bytes);
        Assert.Equal(0, library.ConfigureCache(new(DiskBytes: 0), Token).Bytes);
        Assert.Empty(Directory.GetFiles(Cache, "*.bin"));
        library.ConfigureCache(new(), Token);
        Assert.Equal(600, (await library.GetTradesAsync(Request, Token)).Rows.Count);
    }

    [Fact]
    public async Task FormatOneFileIsChargedAndEvictableButNeverDecodedAsFormatTwo()
    {
        Write(Original, 101);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        string revision = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Original)));
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"TauTick/format1/calculation1/trades/{revision}/7/{Symbol}")));
        string name = key + ".trades.bin";
        File.WriteAllBytes(Path.Combine(Cache, name), Convert.FromHexString(key));
        Execute($"""
            INSERT INTO entries VALUES ('{name}','{revision}','{Symbol}',7,'trades',zeroblob(32),'[]',zeroblob(32),0)
            """);
        Assert.Equal(32, library.DiskUsage().Bytes);
        Assert.Equal(600, (await library.GetTradesAsync(Request, Token)).Rows.Count);
        Assert.Equal(2, Directory.GetFiles(Cache, "*.trades.bin").Length);
        Assert.Equal(0, library.ConfigureCache(new(DiskBytes: 0), Token).Bytes);
        Assert.Empty(Directory.GetFiles(Cache, "*.bin"));
    }

    [Fact]
    public async Task DiscoverySeparatesDeclaredQuietGapsAndMissingAndOverrideNeverFillsGaps()
    {
        Write(Original, 101, gap: true);
        var library = new LocalMarketData(Cache);
        library.RegisterFile(Original, Token);
        var registered = Assert.Single(library.Discover(Symbol, Token));
        Assert.Equal(Edge + 6 * Minute, registered.DeclaredEnd);
        Assert.Null(registered.Revision);
        Assert.False(registered.CoverageChecked);
        Assert.Empty(registered.Gaps);
        var explicitRead = await library.GetBarsAsync(Request with { SourcePaths = [Original] }, M1, Token);
        var verified = Assert.Single(library.Discover(Symbol, Token));
        Assert.Equal(explicitRead.Source.Revision, verified.Revision);
        Assert.True(verified.MinutesCached);
        Assert.False(verified.ExecutionsCached);
        Assert.NotEmpty(verified.Gaps);
        Assert.Contains(verified.Quiet, q => q.StartNanoseconds <= Edge + Minute && q.EndNanoseconds >= Edge + 2 * Minute);
        string other = Path.Combine(root, "full.dbn.zst");
        Write(other, 102);
        library.RegisterFile(other, Token);
        await library.GetBarsAsync(Request with { SourcePath = other }, M1, Token);
        Assert.Equal(other, (await library.GetBarsAsync(Request, M1, Token)).Source.Path);
        var exact = await library.GetBarsAsync(Request with { AsOf = explicitRead.Source.Cursor }, M1, Token);
        Assert.Equal(explicitRead.Rows, exact.Rows);
        Assert.Contains(exact.Rows, b => b.Volume == null);
        File.Delete(Original);
        Assert.Contains(library.Discover(Symbol, Token), d => d.Availability == RecordingAvailability.Missing && d.MinutesCached);
    }
}
