using System.Text.Json;
using Microsoft.Data.Sqlite;
using TauTick.MarketData;
using static TauTick.Adapters.Databento.Tests.SyntheticMboFile;

namespace TauTick.Adapters.Databento.Tests;

public sealed class MultiDayHistoryTests : IDisposable
{
    private const string Symbol = "ESZ2023";
    private const ulong Minute = HistoryProjection.Minute, Day = HistoryProjection.Day;
    private const ulong Edge = 1_699_920_000_000_000_000; // 14 November 2023 00:00 UTC
    private static readonly DateTimeOffset Midnight = DateTimeOffset.FromUnixTimeSeconds((long)(Edge / 1_000_000_000));
    private static readonly TimeSpan M1 = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan S15 = TimeSpan.FromSeconds(15);
    private static readonly HistoryRequest Range = new(Symbol, Midnight.AddMinutes(-15), Midnight.AddMinutes(15));
    private static readonly HistoryRequest LastMinute = new(Symbol, Midnight - M1, Midnight);
    private readonly string root = Directory.CreateTempSubdirectory("tau-days-").FullName;
    private string First => Path.Combine(root, "z.dbn.zst");
    private string Second => Path.Combine(root, "a.dbn.zst");
    private string Cache => Path.Combine(root, "cache");
    private readonly List<HistoryProgress> log = [];
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public async Task NewRecordingPositionRetriesOnlyAutomaticEarlierDaysOnFirstRead()
    {
        var library = new LocalMarketData(Cache);
        string empty = Path.Combine(root, "0.dbn.zst");
        string other = Path.Combine(root, "1.dbn.zst");
        foreach (var path in new[] { empty, First, Second, other })
        {
            ulong start = path == empty || path == First ? Edge - Day : Edge;
            using var file = new SyntheticMboFile(start, symbol: Symbol);
            file.Row('T', price: 101, size: 2, instrument: path == empty || path == other ? 8u : 7u,
                eventTime: start, receiveTime: start);
            File.WriteAllBytes(path, file.Compress());
            library.RegisterFile(path, Token);
        }
        var final = await library.GetTradesAsync(new(Symbol, Midnight, Midnight + M1, SourcePath: Second), Token);
        string[] command = ["trades", Cache, Symbol, "2023-11-13T00:00Z", "2023-11-13T00:01Z",
            "--at", "1", "--recording", Second, final.Source.Revision, "--first-day", "2023-11-13"];
        var cold = await Run(command);
        var cursor = cold.Source.GetProperty("Cursor").Deserialize<HistoryCursor>()!;
        Assert.Equal([First, Second], cursor.Selection!.Origins.Select(o => o.Path));
        Assert.Equal(final.Source.Cursor.Origin, cursor.Origin);
        Assert.Single(cold.Rows);
        var warm = await Run(command);
        Assert.Equal(cold.Rows, warm.Rows);
        Assert.Equal(cursor, warm.Source.GetProperty("Cursor").Deserialize<HistoryCursor>());
        Assert.Equal(0, warm.Source.GetProperty("OriginalBytesRead").GetInt64());

        var earlier = new HistoryRequest(Symbol, Midnight.AddDays(-1), Midnight.AddDays(-1) + M1);
        var blank = await library.GetTradesAsync(earlier with { SourcePath = empty }, Token);
        var exact = cursor with { Selection = new([blank.Source.Cursor.Origin, cursor.Origin]), SelectionRevision = null };
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            library.GetTradesAsync(earlier with { AsOf = exact }, Token));
        Assert.Contains("No completed events", error.Message);
        var emptyFinal = await library.GetTradesAsync(new(Symbol, Midnight, Midnight + M1, SourcePath: other), Token);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            library.GetTradesAsync(earlier with { AsOf = new(emptyFinal.Source.Cursor.Origin, 1, cursor.FirstDay) }, Token));
    }

    [Fact]
    public async Task ColdFileLocalPositionAppliesAfterRejectingEmptyAutomaticCandidate()
    {
        var library = new LocalMarketData(Cache);
        foreach (var path in new[] { First, Second })
        {
            using var file = new SyntheticMboFile(Edge, symbol: Symbol);
            file.Row('T', price: 101, size: 2, instrument: path == Second ? 8u : 7u, eventTime: Edge, receiveTime: Edge);
            File.WriteAllBytes(path, file.Compress());
            library.RegisterFile(path, Token);
        }
        var request = new HistoryRequest(Symbol, Midnight, Midnight.AddMinutes(1), AsOfRecord: 1);
        var cold = await library.GetTradesAsync(request, Token);
        Assert.Equal(First, cold.Source.Path);
        Assert.Equal(1, Assert.Single(cold.Rows).VisibleAt.Record);
        Assert.Equal(cold.Source.Cursor, (await library.GetTradesAsync(request, Token)).Source.Cursor);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            library.GetTradesAsync(request with { SourcePath = Second }, Token));
        var empty = await library.GetTradesAsync(request with { SourcePath = Second, AsOfRecord = 0 }, Token);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => library.GetTradesAsync(request with
        {
            AsOfRecord = null, AsOf = empty.Source.Cursor with { Record = 1 }
        }, Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AutomaticSelectionSkipsEmptyMappingsEvenWithZeroConfirmedOverlap(bool prepared)
    {
        var reader = new LocalMarketData(Cache);
        string empty = Path.Combine(root, "0.dbn.zst");
        foreach (var path in new[] { empty, First, Second })
        {
            ulong time = path == Second ? Edge : Edge - 1;
            using var file = new SyntheticMboFile(time, symbol: Symbol);
            file.Row('T', price: 101, size: 2, instrument: path == empty ? 8u : 7u, eventTime: time, receiveTime: time);
            File.WriteAllBytes(path, file.Compress());
            reader.RegisterFile(path, Token);
            if (prepared)
            {
                var day = path == Second ? Midnight : Midnight.AddDays(-1);
                var one = await reader.GetTradesAsync(new(Symbol, day, day.AddDays(1), SourcePath: path), Token);
                Assert.Empty(one.Source.Coverage);
            }
        }
        var chosen = await reader.GetTradesAsync(Range, Token);
        Assert.Equal([First, Second], chosen.Rows.Select(t => t.Origin!.Path));
        var repeated = await new LocalMarketData(Cache).GetTradesAsync(Range, Token);
        Assert.Equal(chosen.Source.Cursor, repeated.Source.Cursor);
        Assert.Equal(0, repeated.Source.OriginalBytesRead);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            reader.GetTradesAsync(Range with { SourcePaths = [empty, Second] }, Token));
        Assert.Contains("No completed events", error.Message);
    }

    private void WriteSecond(int price = 101)
    {
        using var file = new SyntheticMboFile(Edge, symbol: Symbol);
        file.Row('N', eventTime: Edge, receiveTime: Edge);
        file.Row('T', 'A', price: 99, size: 2, flags: 0, eventTime: Edge - 2, receiveTime: Edge + 1);
        file.Row('T', 'B', price: price, size: 3, flags: 0x08, eventTime: Edge - 1, receiveTime: Edge + 2);
        file.Row('N', eventTime: Edge, receiveTime: Edge + 3);
        file.Row('T', price: 102, size: 1, eventTime: Edge, receiveTime: Edge + 4);
        file.Row('N', eventTime: Edge + 2 * Minute, receiveTime: Edge + 2 * Minute);
        file.Row('N', flags: Gap | Last, eventTime: Edge + 3 * Minute, receiveTime: Edge + 3 * Minute);
        file.Row('T', price: 106, size: 2, eventTime: Edge + 4 * Minute + 1, receiveTime: Edge + 4 * Minute + 2);
        File.WriteAllBytes(Second, file.Compress());
    }

    private LocalMarketData Register()
    {
        var reader = new LocalMarketData(Cache, log.Add);
        WriteSecond();
        reader.RegisterFolder(root, Token);
        using var file = new SyntheticMboFile(Edge - Day, symbol: Symbol);
        file.Row('T', price: 100, size: 4, eventTime: Edge - 1, receiveTime: Edge - 1);
        File.WriteAllBytes(First, file.Compress());
        reader.RegisterFolder(root, Token);
        log.Clear();
        return reader;
    }

    // Only the oracle renumbers records. All fields besides the source position are retained.
    private IEnumerable<OrderBookUpdate> Sequential()
    {
        long offset = 0;
        foreach (var path in new[] { First, Second })
        {
            using var input = File.OpenRead(path);
            using var reader = new DatabentoMboReader(input, Symbol);
            while (reader.TryRead(out var update))
            {
                var position = update.Position with { Record = offset + update.Position.Record };
                yield return update with
                {
                    Position = position,
                    Trade = update.Trade is { } print ? print with { Position = position } : null
                };
            }
            offset += reader.RecordsRead;
        }
    }

    [Fact]
    public async Task CachedMonthIsLimitedToOneCompletedEventAndMatchesSequentialProcessing()
    {
        IHistoryReader reader = Register();
        using var session = new MarketDataSession(new InMemoryOrderBookSource(Symbol, 7, Sequential()));
        session.RunToEnd();
        var latest = await reader.GetBarsAsync(Range, M1, Token);
        Assert.Equal([First, Second], latest.Source.Segments.Select(s => s.Origin.Path));
        var all = await reader.GetTradesAsync(Range, Token);
        Assert.Equal([1L, 2, 3, 5, 8], all.Rows.Select(r => r.Print.Position.Record));
        Assert.Equal(TradeCoverageStatus.Partial, latest.Rows[14].Coverage);
        Assert.True(latest.Rows[16].IsKnownQuiet);
        Assert.Null(latest.Rows[17].Volume);
        Assert.False(latest.Rows[19].IsClosed);

        for (long local = 0; local <= 8; local++)
        {
            var query = Range with { AsOf = latest.Source.Cursor with { Record = local } };
            var trades = await reader.GetTradesAsync(query, Token);
            Assert.Equal(session.ReadTrades(local + 1), trades.Rows.Select(Global));
            Assert.Equal(local is 2 or 3 ? 1 : local, trades.Source.Cursor.Record);
            foreach (var interval in new[] { S15, M1, 5 * M1, 15 * M1 })
            {
                var actual = await reader.GetBarsAsync(query, interval, Token);
                var expected = session.ReadTimeBars(interval, Range.StartUtc, Range.EndUtc, local + 1);
                Assert.Equal(expected.Bars, actual.Rows.Select(b => b with
                {
                    CorrectionRecord = b.CorrectionRecord + (b.CorrectionOrigin?.Path == Second ? 1 : 0),
                    CorrectionOrigin = null, Contributors = null
                }));
                Assert.Equal(trades.Source.Coverage, actual.Source.Coverage);
                if (interval == S15)
                {
                    var last = actual.Rows[59];
                    Assert.Equal(local >= 4 ? latest.Source.Cursor.Origin : null, last.CorrectionOrigin);
                    Assert.Equal(local >= 4 ? 4 : (long?)null, last.CorrectionRecord);
                    Assert.Equal(local >= 4 ? 9 : 4, last.Volume);
                    Assert.Equal(local >= 1, last.IsClosed);
                }
                foreach (int size in new[] { 1, 7, 64 })
                    await Compare(actual, reader.StreamBarsAsync(query, interval, size, Token), size);
            }
            foreach (int size in new[] { 1, 3, 64 })
                await Compare(trades, reader.StreamTradesAsync(query, size, Token), size);
        }

        PublishedTrade Global(PublishedTrade trade)
        {
            var origin = Assert.IsType<HistoryOrigin>(trade.Origin);
            Assert.Contains(origin, latest.Source.Segments.Select(s => s.Origin));
            long offset = origin.Path == Second ? 1 : 0;
            return new(trade.Print with
            {
                Position = trade.Print.Position with { Record = trade.Print.Position.Record + offset }
            }, trade.VisibleAt with { Record = trade.VisibleAt.Record + offset });
        }
    }

    [Theory]
    [InlineData(15, true)]
    [InlineData(60, false)]
    [InlineData(60, true)]
    [InlineData(300, true)]
    [InlineData(900, false)]
    public async Task TrailingChannelNoticeAdvancesTimeOnlyAtTheNextCompletedEvent(int seconds, bool splitFirstEvent)
    {
        var interval = TimeSpan.FromSeconds(seconds);
        var range = Range with { StartUtc = Midnight - 2 * interval };
        ulong tradeTime = HistoryProjection.Nanos(range.StartUtc);
        ulong noticeTime = HistoryProjection.Nanos(Midnight - interval) + 1;
        using var first = new SyntheticMboFile(Edge - Day, symbol: Symbol);
        first.Row('T', price: 100, size: 1, eventTime: tradeTime, receiveTime: tradeTime);
        first.Row('N', instrument: 8, flags: Gap | Last, eventTime: noticeTime, receiveTime: noticeTime + 1);
        File.WriteAllBytes(First, first.Compress());
        using var second = new SyntheticMboFile(Edge, symbol: Symbol);
        second.Row('T', price: 101, size: 2, flags: splitFirstEvent ? (byte)0 : Last,
            eventTime: tradeTime + 1, receiveTime: Edge);
        if (splitFirstEvent)
            second.Row('N', eventTime: tradeTime + 1, receiveTime: Edge + 1);
        second.Row('T', price: 102, size: 3, eventTime: tradeTime + 2, receiveTime: Edge + 2);
        second.Row('N', eventTime: Edge + 3, receiveTime: Edge + 3);
        File.WriteAllBytes(Second, second.Compress());

        var reader = new LocalMarketData(Cache);
        reader.RegisterFolder(root, Token);
        using var session = new MarketDataSession(new InMemoryOrderBookSource(Symbol, 7, Sequential()));
        session.RunToEnd();
        var cursor = (await reader.GetBarsAsync(range, interval, Token)).Source.Cursor;
        long firstCompletion = splitFirstEvent ? 2 : 1;
        Assert.Equal(firstCompletion + 2, cursor.Record);
        for (long local = 0; local <= cursor.Record; local++)
        {
            var query = range with { AsOf = cursor with { Record = local } };
            var actual = await new LocalMarketData(Cache).GetBarsAsync(query, interval, Token);
            var bar = actual.Rows[0];
            Assert.Equal(local >= firstCompletion, bar.IsClosed);
            Assert.Equal(local > firstCompletion ? firstCompletion + 1 : (long?)null, bar.CorrectionRecord);
            Assert.Equal(local > firstCompletion ? cursor.Origin : null, bar.CorrectionOrigin);
            var expected = session.ReadTimeBars(interval, range.StartUtc, range.EndUtc, 2 + local);
            Assert.Equal(expected.Bars, actual.Rows.Select(b => b with
            {
                CorrectionRecord = b.CorrectionRecord + 2, CorrectionOrigin = null, Contributors = null
            }));
        }
    }

    private static async Task Compare<T>(HistoryBatch<T> snapshot, IAsyncEnumerable<HistoryBatch<T>> stream, int size)
    {
        var result = new List<T>();
        await foreach (var batch in stream)
        {
            Assert.InRange(batch.Rows.Count, 0, size);
            Assert.Equal(snapshot.Source.Cursor, batch.Source.Cursor);
            Assert.Equal(snapshot.Source.Coverage, batch.Source.Coverage);
            Assert.Equal(snapshot.Source.Segments.Select(s => s.Origin), batch.Source.Segments.Select(s => s.Origin));
            result.AddRange(batch.Rows);
        }
        Assert.Equal(snapshot.Rows, result);
    }

    [Fact]
    public async Task FifteenMinutesAtTheMonthCursorReproduceMinutesAcrossMidnight()
    {
        var reader = Register();
        var month = Range with { StartUtc = Midnight.AddDays(-14), EndUtc = Midnight.AddDays(16) };
        var overview = await reader.GetBarsAsync(month, M1, Token);
        Assert.Equal(43_200, overview.Rows.Count);
        Assert.Empty(Directory.GetFiles(Cache, "*.trades.bin"));
        var selection = new HistoryRequest(Symbol, Midnight.AddMinutes(-5), Midnight.AddMinutes(10),
            AsOf: overview.Source.Cursor);
        var detail = await reader.GetBarsAsync(selection, S15, Token);
        Assert.Equal(overview.Source.Cursor, detail.Source.Cursor);
        Assert.Equal(60, detail.Rows.Count);
        var minutes = overview.Rows.Where(b => b.StartUtc >= selection.StartUtc && b.StartUtc < selection.EndUtc).ToArray();
        Assert.Equal(15, minutes.Length);
        foreach (var (minute, group) in minutes.Zip(detail.Rows.Chunk(4)))
        {
            Assert.Equal(Enumerable.Range(0, 4).Select(i => minute.StartUtc + i * S15), group.Select(b => b.StartUtc));
            var priced = group.Select(b => b.Values).OfType<Bar>().ToArray();
            var values = priced.Length == 0 ? null : new Bar(minute.StartUtc, M1,
                priced[0].Open, priced.Max(b => b.High), priced.Min(b => b.Low), priced[^1].Close, priced.Sum(b => b.Volume));
            Assert.Equal(minute.Values, values);
            Assert.Equal(minute.IsClosed, group[^1].IsClosed);
            Assert.Equal(minute.Coverage, group.All(b => b.Coverage == TradeCoverageStatus.Complete)
                ? TradeCoverageStatus.Complete : group.All(b => b.Coverage == TradeCoverageStatus.Missing)
                    ? TradeCoverageStatus.Missing : TradeCoverageStatus.Partial);
        }
        await Compare(detail, reader.StreamBarsAsync(selection, S15, 7, Token), 7);
    }

    [Fact]
    public async Task NarrowReadsDiscoverTiedAndOutOfOrderLatePrintsOnlyAfterPublication()
    {
        var reader = Register();
        var latest = await reader.GetBarsAsync(LastMinute, M1, Token);
        var cursor = latest.Source.Cursor;
        var candle = Assert.Single(latest.Rows);
        Assert.Equal(new Bar(Midnight - M1, M1, 99, 101, 99, 101, 9), candle.Values);
        Assert.Equal(4, candle.CorrectionRecord);
        Assert.Equal(cursor.Origin, candle.CorrectionOrigin);
        Assert.Empty(Directory.GetFiles(Cache, "*.trades.bin"));

        var before = LastMinute with { AsOf = cursor with { Record = 3 } };
        var original = Assert.Single((await reader.GetBarsAsync(before, M1, Token)).Rows);
        Assert.True(original.IsClosed);
        Assert.Equal(4, original.Volume);
        Assert.Null(original.CorrectionRecord);
        var initial = Range with { AsOf = new(latest.Source.Segments[0].Origin, 1) };
        log.Clear();
        var early = await reader.GetBarsAsync(initial, M1, Token);
        Assert.False(early.Rows[14].IsClosed);
        Assert.All(early.Rows.Skip(15), b => Assert.Equal(TradeCoverageStatus.Missing, b.Coverage));
        Assert.DoesNotContain(log, p => p.Path == Second);
        Assert.Single((await reader.GetTradesAsync(before, Token)).Rows);
        Assert.Single(Directory.GetFiles(Cache, "*.trades.bin"));

        var trades = await reader.GetTradesAsync(LastMinute with { AsOf = cursor with { Record = 4 } }, Token);
        Assert.Equal([100m, 99m, 101m], trades.Rows.Select(t => t.Print.PriceNanos / 1_000_000_000m));
        var prices = trades.Rows.OrderBy(t => t.Print.Position.EventNanoseconds)
            .Select(t => t.Print.PriceNanos / 1_000_000_000m).ToArray();
        Assert.Equal(new Bar(Midnight - M1, M1, prices[0], prices.Max(), prices.Min(), prices[^1],
            trades.Rows.Sum(t => (long)t.Print.Quantity)), candle.Values);
        Assert.All(trades.Rows.Skip(1), trade =>
        {
            Assert.Equal(cursor.Origin, trade.Origin);
            Assert.Equal(4, trade.VisibleAt.Record);
        });
    }

    [Fact]
    public async Task MissingDayRemainsMissingAndExplicitLaterCursorFindsOlderPrints()
    {
        var reader = Register();
        string third = Path.Combine(root, "third.dbn.zst");
        using var file = new SyntheticMboFile(Edge + 2 * Day, symbol: Symbol);
        file.Row('T', price: 107, size: 2, eventTime: Edge - 1, receiveTime: Edge + 2 * Day);
        file.Row('N', eventTime: Edge + 2 * Day + Minute, receiveTime: Edge + 2 * Day + Minute);
        File.WriteAllBytes(third, file.Compress());
        reader.RegisterFolder(root, Token);
        var range = Range with { EndUtc = Midnight.AddDays(2).AddMinutes(1) };
        var bars = await reader.GetBarsAsync(range, M1, Token);
        var missing = bars.Rows.Where(b => b.StartUtc.Date == Midnight.AddDays(1).Date).ToArray();
        Assert.Equal(1440, missing.Length);
        Assert.All(missing, b => { Assert.True(b.IsClosed); Assert.Null(b.Volume); });
        Assert.Equal(11, bars.Rows[14].Volume);
        Assert.Equal(1, bars.Rows[14].CorrectionRecord);
        Assert.Equal(third, bars.Rows[14].CorrectionOrigin!.Path);
        var query = LastMinute with { AsOf = bars.Source.Cursor };
        Assert.Equal(bars.Rows[14], Assert.Single((await reader.GetBarsAsync(query, M1, Token)).Rows));
        Assert.Equal(11, (await reader.GetTradesAsync(query, Token)).Rows.Sum(t => (long)t.Print.Quantity));
        Assert.Equal(bars.Rows[14], Assert.Single((await reader.GetBarsAsync(LastMinute with
            { ThroughDay = DateOnly.FromDateTime(Midnight.AddDays(2).Date) }, M1, Token)).Rows));
    }

    [Fact]
    public async Task CancellationKeepsPublishedDayAndOnlyReplacementIsPreparedAgain()
    {
        Register();
        using var stop = new CancellationTokenSource();
        var load = new LocalMarketData(Cache, p =>
        {
            if (p.Path == Second && p.Stage == "validate-m1")
                stop.Cancel();
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => load.GetBarsAsync(Range, M1, stop.Token));
        Assert.Empty(Directory.GetFiles(Cache, "*.tmp"));
        Assert.Single(Directory.GetFiles(Cache, "*.m1.bin"));
        var reader = new LocalMarketData(Cache, log.Add);
        var retry = await reader.GetBarsAsync(Range, M1, Token);
        Assert.True(retry.Source.Segments[0].CacheHit);
        Assert.Equal(Second, Assert.Single(log, p => p.Stage == "prepare").Path);
        await reader.GetTradesAsync(LastMinute, Token);
        var stamp = File.GetLastWriteTimeUtc(Second);
        WriteSecond(111);
        File.SetLastWriteTimeUtc(Second, stamp.AddMinutes(2));
        log.Clear();
        var replaced = await reader.GetBarsAsync(Range, M1, Token);
        Assert.Equal(Second, Assert.Single(log, p => p.Stage == "prepare").Path);
        Assert.Equal(111, replaced.Rows[14].Values!.Close);
        Assert.Equal(0, replaced.Source.Segments[0].OriginalBytesRead);
        Assert.Equal(retry.Source.Segments[0].Origin, replaced.Source.Segments[0].Origin);
        Assert.NotEqual(retry.Source.Cursor.Origin, replaced.Source.Cursor.Origin);
        var stale = LastMinute with { AsOf = retry.Source.Cursor };
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.GetTradesAsync(stale, Token));
        Assert.Equal(111_000_000_000, (await reader.GetTradesAsync(LastMinute, Token)).Rows[^1].Print.PriceNanos);
    }

    [Fact]
    public async Task NarrowingAtTheSameCursorKeepsPrintsIndexedInAnEarlierRecording()
    {
        var reader = Register();
        using var early = new SyntheticMboFile(Edge - Day, symbol: Symbol);
        early.Row('T', price: 89, size: 12, flags: Last | 0x08, eventTime: Edge, receiveTime: Edge - 1);
        File.WriteAllBytes(First, early.Compress());
        var range = await reader.GetBarsAsync(Range, M1, Token);
        var query = new HistoryRequest(Symbol, Midnight, Midnight + M1, AsOf: range.Source.Cursor);
        var trades = await reader.GetTradesAsync(query, Token);
        Assert.Equal(range.Source.Cursor, trades.Source.Cursor);
        Assert.Equal([First, Second], trades.Rows.Select(t => t.Origin!.Path));
        Assert.Equal(new Bar(Midnight, M1, 89, 102, 89, 102, 13), range.Rows[15].Values);
        Assert.Equal(range.Rows[15].Volume, trades.Rows.Sum(t => (long)t.Print.Quantity));
    }

    [Fact]
    public async Task SavedCursorRejectsReplacementOfAnEarlierDayBeforePreparingDetail()
    {
        var reader = Register();
        var saved = await reader.GetBarsAsync(Range, M1, Token);
        var stamp = File.GetLastWriteTimeUtc(First);
        using var replacement = new SyntheticMboFile(Edge - Day, symbol: Symbol);
        replacement.Row('T', price: 99, size: 400, eventTime: Edge - 1, receiveTime: Edge - 1);
        File.WriteAllBytes(First, replacement.Compress());
        File.SetLastWriteTimeUtc(First, stamp.AddMinutes(2));
        var refreshed = await reader.GetBarsAsync(Range, M1, Token);
        Assert.Equal(saved.Source.Cursor.Origin, refreshed.Source.Cursor.Origin);
        Assert.NotEqual(saved.Source.Cursor, refreshed.Source.Cursor);
        var stale = LastMinute with { AsOf = saved.Source.Cursor };
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new LocalMarketData(Cache).GetTradesAsync(stale, Token));
        Assert.Contains("selection changed", error.Message);
        Assert.Empty(Directory.GetFiles(Cache, "*.trades.bin"));
        var actual = await reader.GetTradesAsync(stale with { AsOf = refreshed.Source.Cursor }, Token);
        Assert.Equal(405, actual.Rows.Sum(t => (long)t.Print.Quantity));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EarlierBatchPinsLaterRecordingAndReopenObservesReplacement(bool candles)
    {
        var reader = Register();
        if (candles)
            await Check(await reader.GetBarsAsync(Range, S15, Token), reader.StreamBarsAsync(Range, S15, 1, Token));
        else
            await Check(await reader.GetTradesAsync(Range, Token), reader.StreamTradesAsync(Range, 1, Token));

        async Task Check<T>(HistoryBatch<T> snapshot, IAsyncEnumerable<HistoryBatch<T>> stream)
        {
            var seen = new List<T>();
            await foreach (var batch in stream)
            {
                if (seen.Count == 0)
                {
                    var stamp = File.GetLastWriteTimeUtc(Second);
                    WriteSecond(123);
                    File.SetLastWriteTimeUtc(Second, stamp.AddMinutes(2));
                    var changed = await new LocalMarketData(Cache).GetTradesAsync(Range, Token);
                    Assert.NotEqual(snapshot.Source.Cursor, changed.Source.Cursor);
                }
                Assert.Equal(snapshot.Source.Cursor, batch.Source.Cursor);
                seen.AddRange(batch.Rows);
            }
            Assert.Equal(snapshot.Rows, seen);
        }
    }

    [Fact]
    public async Task OfflineClockRoutesOnlyVisibleContributionsAndDamageCannotBecomeAGap()
    {
        var reader = Register();
        var latest = await reader.GetBarsAsync(Range, M1, Token);
        File.Move(Second, Second + ".away");
        var reopened = new LocalMarketData(Cache, log.Add);
        var offline = await reopened.GetBarsAsync(Range, M1, Token);
        Assert.Equal(latest.Rows, offline.Rows);
        Assert.Equal(latest.Source.Cursor, offline.Source.Cursor);
        Assert.Equal(0, offline.Source.OriginalBytesRead);
        Assert.Contains(Second, offline.Source.Segments[1].Warning);
        var before = LastMinute with { AsOf = latest.Source.Cursor with { Record = 3 } };
        Assert.Single((await reopened.GetTradesAsync(before, Token)).Rows);
        var missing = await Assert.ThrowsAsync<IOException>(() => reopened.GetTradesAsync(LastMinute, Token));
        Assert.Contains(Second, missing.Message);

        var previousFiles = Directory.GetFiles(Cache, "*.trades.bin");
        File.Move(Second + ".away", Second);
        var expected = await reopened.GetTradesAsync(LastMinute, Token);
        // Only the second recording had missing detail.
        string damaged = Assert.Single(Directory.GetFiles(Cache, "*.trades.bin").Except(previousFiles));
        using (var stream = File.OpenWrite(damaged))
            stream.SetLength(4);
        File.Move(Second, Second + ".away");
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => reopened.GetTradesAsync(LastMinute, Token));
        Assert.Contains("Repair failed", error.Message);
        Assert.Contains(Second, error.Message);
        Assert.Single(log, p => p.Stage == "repair");
        log.Clear();
        File.Move(Second + ".away", Second);
        await Compare(expected, reopened.StreamTradesAsync(LastMinute, 1, Token), 1);
        Assert.Equal(Second, Assert.Single(log, p => p.Stage == "repair").Path);
        Assert.Equal(0, (await reopened.GetTradesAsync(LastMinute, Token)).Source.OriginalBytesRead);
    }

    [Fact]
    public async Task ChangedRecordingDayCannotSilentlyTurnIntoAGapOnRetry()
    {
        var reader = Register();
        await reader.GetBarsAsync(Range, M1, Token);
        using var moved = new SyntheticMboFile(Edge + 2 * Day, symbol: Symbol);
        moved.Row('N', eventTime: Edge + 2 * Day, receiveTime: Edge + 2 * Day);
        File.WriteAllBytes(Second, moved.Compress());
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                new LocalMarketData(Cache).GetBarsAsync(Range, M1, Token));
            Assert.Contains(Second, error.Message);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task AbbreviatedYearChecksBothQuietCoverageAndEarlyActivityAcrossExpiry(bool quietStart, bool earlyTrade)
    {
        const string symbol = "ESZ6";
        var date = new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero);
        ulong start = HistoryProjection.Nanos(date);
        ulong expiry = start + (14 * 60 + 30) * Minute; // Third Friday at 09:30 New York time.
        ulong receipt = start + 15 * 60 * Minute;
        using var first = new SyntheticMboFile(quietStart ? start : expiry, symbol: symbol);
        first.Row('T', price: 99, size: 2, eventTime: earlyTrade ? expiry - 1 : receipt, receiveTime: receipt);
        File.WriteAllBytes(First, first.Compress());
        using var next = new SyntheticMboFile(start + Day, symbol: symbol);
        next.Row('T', price: 100, size: 3, eventTime: receipt + Day, receiveTime: receipt + Day);
        File.WriteAllBytes(Second, next.Compress());
        var reader = new LocalMarketData(Cache, log.Add);
        reader.RegisterFolder(root, Token);
        var query = new HistoryRequest(symbol, date, date.AddDays(2));
        if (!quietStart && !earlyTrade)
        {
            // Starting exactly at the boundary does not straddle it.
            Assert.Equal(2, (await reader.GetTradesAsync(query, Token)).Rows.Count);
            return;
        }

        var cold = await Assert.ThrowsAsync<InvalidDataException>(() => reader.GetBarsAsync(query, M1, Token));
        log.Clear();
        var reopened = new LocalMarketData(Cache, log.Add);
        var cached = await Assert.ThrowsAsync<InvalidDataException>(() => reopened.GetBarsAsync(query, M1, Token));
        Assert.DoesNotContain(log, p => p.Stage is "prepare" or "verify");
        var checkedTrades = await Assert.ThrowsAsync<InvalidDataException>(() =>
            reopened.GetTradesAsync(query with { CheckIntegrity = true }, Token));
        foreach (var error in new[] { cold, cached, checkedTrades })
        {
            Assert.Contains("maturity", error.Message);
            Assert.Contains(First, error.Message);
            Assert.Contains(Second, error.Message);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IncompatibleMappingsAreNamedBeforePreparation(bool registered)
    {
        var reader = Register();
        using var duplicate = new SyntheticMboFile(Edge, symbol: "OTHER", other: Symbol);
        duplicate.Row('N', instrument: 8, eventTime: Edge, receiveTime: Edge);
        File.WriteAllBytes(Second, duplicate.Compress());
        if (registered)
            reader.RegisterFolder(root, Token);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => reader.GetBarsAsync(Range, M1, Token));
        Assert.Contains(First, error.Message);
        Assert.Contains(Second, error.Message);
        Assert.DoesNotContain(log, p => p.Stage == "prepare");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task RestoringACompatibleMappingReusesTheOriginalCursorWithoutRegisteringAgain(bool check, bool explicitSource)
    {
        var reader = Register();
        var query = Range;
        if (explicitSource)
        {
            File.Copy(Second, Path.Combine(root, "overlap.dbn.zst"));
            reader.RegisterFolder(root, Token);
            query = Range with { StartUtc = Midnight, SourcePath = Second };
        }
        var bars = await reader.GetBarsAsync(query, M1, Token);
        var trades = await reader.GetTradesAsync(query, Token);
        var saved = query with { SourcePath = null, AsOf = bars.Source.Cursor };
        var original = File.ReadAllBytes(Second);
        var stamp = File.GetLastWriteTimeUtc(Second);
        using var wrong = new SyntheticMboFile(Edge, symbol: "OTHER", other: Symbol);
        wrong.Row('N', instrument: 8, eventTime: Edge, receiveTime: Edge);
        File.WriteAllBytes(Second, wrong.Compress());
        File.SetLastWriteTimeUtc(Second, stamp.AddMinutes(2));
        reader.RegisterFolder(root, Token);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => reader.GetBarsAsync(saved, M1, Token));
        Assert.Contains(explicitSource ? "Cursor revision" : First, error.Message);
        Assert.Contains(Second, error.Message);

        File.WriteAllBytes(Second, original);
        File.SetLastWriteTimeUtc(Second, stamp);
        log.Clear();
        var reopened = new LocalMarketData(Cache, log.Add);
        var restored = await reopened.GetBarsAsync(check ? query with { CheckIntegrity = true } : saved, M1, Token);
        Assert.True(restored.Source.CacheHit);
        Assert.Equal(bars.Source.Cursor, restored.Source.Cursor);
        Assert.Equal(bars.Rows, restored.Rows);
        var detail = await reopened.GetTradesAsync(saved, Token);
        Assert.Equal(trades.Source.Cursor, detail.Source.Cursor);
        Assert.Equal(trades.Rows, detail.Rows);
        Assert.Equal(0, detail.Source.OriginalBytesRead);
        Assert.DoesNotContain(log, p => p.Stage == "prepare");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangedNonMatchingHeaderCannotConcealAnOverlap(bool check)
    {
        var reader = Register();
        string other = Path.Combine(root, "unrelated.dbn.zst");
        using var nq = new SyntheticMboFile(Edge, symbol: "NQZ2023");
        nq.Row('N', eventTime: Edge, receiveTime: Edge);
        var original = nq.Compress();
        File.WriteAllBytes(other, original);
        reader.RegisterFolder(root, Token);
        var before = await reader.GetBarsAsync(Range, M1, Token);
        Assert.DoesNotContain(log, p => p.Path == other && p.Stage != "register");
        var stamp = File.GetLastWriteTimeUtc(other);
        File.WriteAllBytes(other, new byte[original.Length]);
        File.SetLastWriteTimeUtc(other, check ? stamp : stamp.AddMinutes(1));
        var malformed = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new LocalMarketData(Cache).GetBarsAsync(Range with { CheckIntegrity = check }, M1, Token));
        Assert.Contains(other, malformed.Message);
        var reopened = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new LocalMarketData(Cache).GetBarsAsync(Range, M1, Token));
        Assert.Contains(other, reopened.Message);
        File.Copy(Second, other, overwrite: true);
        File.SetLastWriteTimeUtc(other, stamp.AddMinutes(2));
        var overlap = await new LocalMarketData(Cache).GetBarsAsync(Range with { CheckIntegrity = check }, M1, Token);
        Assert.Equal(before.Rows, overlap.Rows);
        Assert.Equal(Second, overlap.Source.Path);
        Assert.Contains("Automatic", overlap.Source.Segments[^1].SelectionReason);
        Assert.Equal(Second, (await reader.GetTradesAsync(Range, Token)).Source.Path);

        File.WriteAllBytes(other, original);
        File.SetLastWriteTimeUtc(other, stamp);
        var restored = await new LocalMarketData(Cache).GetBarsAsync(Range with { CheckIntegrity = check }, M1, Token);
        Assert.Equal(before.Source.Cursor, restored.Source.Cursor);
        Assert.Equal(before.Rows, restored.Rows);
        Assert.Equal(0, (await reader.GetBarsAsync(Range, M1, Token)).Source.OriginalBytesRead);
    }

    [Fact]
    public async Task UnavailableCandidateWarnsOnReopenAndCannotPassAnIntegrityCheck()
    {
        var reader = Register();
        string folder = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
        string candidate = Path.Combine(folder, "candidate.dbn.zst");
        using var nq = new SyntheticMboFile(Edge, symbol: "NQZ2023");
        nq.Row('N', eventTime: Edge, receiveTime: Edge);
        File.WriteAllBytes(candidate, nq.Compress());
        reader.RegisterFolder(folder, Token);
        var bars = await reader.GetBarsAsync(Range, M1, Token);
        var saved = Range with { AsOf = bars.Source.Cursor };
        var trades = await reader.GetTradesAsync(saved, Token);
        var stamp = File.GetLastWriteTimeUtc(candidate);
        File.Copy(Second, candidate, overwrite: true);
        File.SetLastWriteTimeUtc(candidate, stamp.AddMinutes(2));
        Directory.Move(folder, folder + ".away");

        log.Clear();
        var reopened = new LocalMarketData(Cache, log.Add);
        var check = Range with { CheckIntegrity = true };
        var barError = await Assert.ThrowsAsync<IOException>(() => reopened.GetBarsAsync(check, M1, Token));
        var tradeError = await Assert.ThrowsAsync<IOException>(() => reopened.GetTradesAsync(check, Token));
        Assert.Contains(candidate, barError.Message);
        Assert.Contains(candidate, tradeError.Message);
        var cachedBars = await reopened.GetBarsAsync(Range, M1, Token);
        var cachedTrades = await reopened.GetTradesAsync(Range, Token);
        Assert.Equal(bars.Rows, cachedBars.Rows);
        Assert.Equal(trades.Rows, cachedTrades.Rows);
        foreach (var source in new[] { cachedBars.Source, cachedTrades.Source })
        {
            Assert.Equal(saved.AsOf, source.Cursor);
            Assert.Equal(0, source.OriginalBytesRead);
            Assert.Contains(candidate, source.Warning);
            Assert.All(source.Segments, s => Assert.Null(s.Warning));
        }
        Assert.Contains(log, p => p.Stage == "warning" && p.Path == candidate);

        var selected = Range with { StartUtc = Midnight, SourcePath = Second, CheckIntegrity = true };
        var isolated = await reopened.GetBarsAsync(selected, M1, Token);
        Assert.Null(isolated.Source.Warning);
        Directory.Move(folder + ".away", folder);
        var overlap = await reopened.GetTradesAsync(check, Token);
        Assert.Contains("Automatic", overlap.Source.Segments[^1].SelectionReason);
        Assert.Equal(Second, overlap.Source.Path);
        var exact = await reopened.GetTradesAsync(saved with { CheckIntegrity = true }, Token);
        Assert.Equal(trades.Rows, exact.Rows);
        Assert.Equal(isolated.Source.Cursor, (await reopened.GetTradesAsync(selected, Token)).Source.Cursor);
    }

    [Fact]
    public async Task CliRequiresTheSavedRecordAndAcceptsAnExplicitZero()
    {
        var saved = (await Register().GetBarsAsync(Range, M1, Token)).Source.Cursor;
        var cursor = JsonSerializer.SerializeToNode(saved)!.AsObject();
        string[] minute = ["trades", Cache, Symbol, "2023-11-13T23:59Z", "2023-11-14T00:00Z", "--cursor"];
        cursor.Remove(nameof(HistoryCursor.Record));
        var rejected = await HistoryCli.Execute([.. minute, cursor.ToJsonString()]);
        Assert.Equal(1, rejected.Code);
        Assert.Empty(rejected.Output);
        Assert.Contains("Record", rejected.Log);

        cursor[nameof(HistoryCursor.Record)] = 0;
        var before = await Run([.. minute, cursor.ToJsonString()]);
        Assert.Single(before.Rows);
        Assert.Equal(0, before.Source.GetProperty("Cursor").GetProperty("Record").GetInt64());
    }

    [Fact]
    public async Task SavedCursorReplaysExplicitSourceAcrossProcessesAndStillChecksItsRevision()
    {
        var reader = Register();
        string other = Path.Combine(root, "overlap.dbn.zst");
        using var duplicate = new SyntheticMboFile(Edge - Day, symbol: Symbol);
        duplicate.Row('T', price: 99, size: 400, eventTime: Edge - 1, receiveTime: Edge - 1);
        File.WriteAllBytes(other, duplicate.Compress());
        reader.RegisterFolder(root, Token);
        string[] minute = [Cache, Symbol, "2023-11-13T23:59Z", "2023-11-14T00:00Z"];
        var bars = await Run(["bars", .. minute, "--source", First]);
        var saved = bars.Source.GetProperty("Cursor");
        var trades = await Run(["trades", .. minute, "--cursor", saved.GetRawText()]);
        Assert.Equal(saved.GetRawText(), trades.Source.GetProperty("Cursor").GetRawText());
        Assert.Equal(First, Assert.Single(trades.Source.GetProperty("Segments").EnumerateArray())
            .GetProperty("Origin").GetProperty("Path").GetString());
        var row = JsonSerializer.Deserialize<JsonElement>(Assert.Single(trades.Rows)).GetProperty("rows")[0];
        Assert.Equal(4, row.GetProperty("Print").GetProperty("Quantity").GetInt32());
        var stamp = File.GetLastWriteTimeUtc(First);
        File.Copy(other, First, overwrite: true);
        File.SetLastWriteTimeUtc(First, stamp.AddMinutes(2));
        var stale = LastMinute with { AsOf = saved.Deserialize<HistoryCursor>() };
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => reader.GetTradesAsync(stale, Token));
        Assert.Contains("Cursor revision", error.Message);
        Assert.Contains(First, error.Message);
    }

    private (string Inputs, string Cache, LocalMarketData Reader) RegisterWithDefinitions(bool conflict)
    {
        Register();
        string inputs = Directory.CreateDirectory(Path.Combine(root, "inputs")).FullName;
        File.Move(First, Path.Combine(inputs, Path.GetFileName(First)));
        File.Move(Second, Path.Combine(inputs, Path.GetFileName(Second)));
        string cache = Path.Combine(root, "other-cache");
        var reader = new LocalMarketData(cache);
        reader.RegisterFolder(inputs, Token);
        SyntheticDefinition.Write(Path.Combine(inputs, "first.definition.dbn.zst"), Symbol, 7, 2023, 12,
            Edge - 2 * Day, 250_000_000);
        if (conflict)
            AddConflict(inputs);
        return (inputs, cache, reader);
    }

    private static void AddConflict(string inputs) => SyntheticDefinition.Write(
        Path.Combine(inputs, "second.definition.dbn.zst"), Symbol, 7, 2023, 12, Edge, 500_000_000);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EmptyOfflineMountCannotReplaceMissingOrDamagedDefinitionEvidence(bool damage)
    {
        var (inputs, cache, reader) = RegisterWithDefinitions(conflict: true);
        await reader.GetBarsAsync(LastMinute with { SourcePath = Path.Combine(inputs, Path.GetFileName(First)) }, M1, Token);
        await reader.GetBarsAsync(Range with { StartUtc = Midnight }, M1, Token);
        if (damage)
        {
            var conflict = await Assert.ThrowsAsync<InvalidDataException>(() => reader.GetBarsAsync(Range, M1, Token));
            Assert.Contains("tick", conflict.Message);
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = Path.Combine(cache, "history.sqlite"), Pooling = false }.ToString());
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "UPDATE definition_evidence SET digest=zeroblob(32)";
            Assert.Equal(1, command.ExecuteNonQuery());
        }
        Directory.Move(inputs, inputs + ".away");
        Directory.CreateDirectory(inputs);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new LocalMarketData(cache).GetBarsAsync(Range, M1, Token));
        Assert.Contains(inputs, error.Message);
        Assert.Contains("evidence", error.Message);
        Directory.Delete(inputs);
        Directory.Move(inputs + ".away", inputs);
        var restored = await Assert.ThrowsAsync<InvalidDataException>(() => reader.GetBarsAsync(Range, M1, Token));
        Assert.Contains("tick", restored.Message);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task UnreadableSourceDirectoryRetainsVerifiedEvidenceForBothSeries(bool conflict, bool searchable)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Requires Unix directory permissions.");
            return;
        }
        var (inputs, cache, reader) = RegisterWithDefinitions(conflict: false);
        var bars = await reader.GetBarsAsync(Range, M1, Token);
        var saved = Range with { AsOf = bars.Source.Cursor };
        var trades = await reader.GetTradesAsync(saved, Token);
        if (conflict)
        {
            AddConflict(inputs);
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => reader.GetBarsAsync(saved, M1, Token));
            Assert.Contains("tick", error.Message);
        }

        var permissions = File.GetUnixFileMode(inputs);
        try
        {
            const UnixFileMode executeOnly = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            File.SetUnixFileMode(inputs, searchable ? executeOnly : UnixFileMode.None);
            if (Record.Exception(() => Directory.GetFiles(inputs)) == null)
                Assert.Skip("This account bypasses directory permissions.");
            Assert.Equal(searchable, File.Exists(Path.Combine(inputs, Path.GetFileName(First))));
            await CheckOfflineSeries(new LocalMarketData(cache), bars, trades, conflict, searchable);
        }
        finally
        {
            File.SetUnixFileMode(inputs, permissions);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OfflineDefinitionLinksRetainVerifiedRowsAndConflicts(bool conflict)
    {
        var (inputs, cache, reader) = RegisterWithDefinitions(conflict: false);
        string targets = Directory.CreateDirectory(Path.Combine(root, "targets")).FullName;
        void Link(string path)
        {
            string target = Path.Combine(targets, Path.GetFileName(path));
            File.Move(path, target);
            try
            {
                File.CreateSymbolicLink(path, target);
            }
            catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
            {
                Assert.Skip("Windows has not granted symbolic link creation.");
            }
        }
        foreach (var path in Directory.GetFiles(inputs))
            Link(path);
        var bars = await reader.GetBarsAsync(Range, M1, Token);
        var saved = Range with { AsOf = bars.Source.Cursor };
        var trades = await reader.GetTradesAsync(saved, Token);
        string definition = Path.Combine(targets, "first.definition.dbn.zst");
        File.Move(definition, definition + ".away");
        var partial = await reader.GetBarsAsync(saved, M1, Token);
        Assert.Equal(bars.Rows, partial.Rows);
        Assert.Contains(Path.GetFileName(definition), partial.Source.Warning);
        var integrity = await Assert.ThrowsAsync<InvalidDataException>(() =>
            reader.GetBarsAsync(saved with { CheckIntegrity = true }, M1, Token));
        Assert.Contains(Path.GetFileName(definition), integrity.Message);
        File.Move(definition + ".away", definition);
        if (conflict)
        {
            AddConflict(inputs);
            Link(Path.Combine(inputs, "second.definition.dbn.zst"));
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => reader.GetBarsAsync(saved, M1, Token));
            Assert.Contains("tick", error.Message);
        }
        Directory.Move(targets, targets + ".away");
        var reopened = new LocalMarketData(cache);
        await CheckOfflineSeries(reopened, bars, trades, conflict);
        string unknown = Path.Combine(inputs, "unknown.definition.dbn.zst");
        File.CreateSymbolicLink(unknown, Path.Combine(targets, "unknown"));
        var unavailable = await Assert.ThrowsAsync<InvalidDataException>(() => reopened.GetBarsAsync(saved, M1, Token));
        Assert.Contains(unknown, unavailable.Message);
    }

    private static async Task CheckOfflineSeries(LocalMarketData reopened, HistoryBatch<TimeBarInterval> bars,
        HistoryBatch<PublishedTrade> trades, bool conflict, bool searchable = false)
    {
        var saved = Range with { AsOf = bars.Source.Cursor };
        var check = saved with { CheckIntegrity = true };
        if (searchable)
            await Assert.ThrowsAsync<InvalidDataException>(() => reopened.GetBarsAsync(check, M1, Token));
        else
            await Assert.ThrowsAsync<IOException>(() => reopened.GetBarsAsync(check, M1, Token));
        if (conflict)
        {
            var barError = await Assert.ThrowsAsync<InvalidDataException>(() => reopened.GetBarsAsync(saved, M1, Token));
            var tradeError = await Assert.ThrowsAsync<InvalidDataException>(() => reopened.GetTradesAsync(saved, Token));
            Assert.Contains("tick", barError.Message);
            Assert.Contains("tick", tradeError.Message);
            return;
        }
        var offlineBars = await reopened.GetBarsAsync(saved, M1, Token);
        var offlineTrades = await reopened.GetTradesAsync(saved, Token);
        Assert.Equal(bars.Rows, offlineBars.Rows);
        Assert.Equal(trades.Rows, offlineTrades.Rows);
        foreach (var source in new[] { offlineBars.Source, offlineTrades.Source })
        {
            Assert.Equal(saved.AsOf, source.Cursor);
            Assert.Equal(0, source.OriginalBytesRead);
            Assert.Contains("unavailable", source.Warning);
            if (!searchable)
                Assert.All(source.Segments, s => Assert.Contains("unavailable", s.Warning));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OfflineFolderRetainsDefinitionEvidenceIncludingConflicts(bool conflict)
    {
        var (inputs, cache, reader) = RegisterWithDefinitions(conflict: false);
        var online = await reader.GetBarsAsync(Range, M1, Token);
        if (conflict)
        {
            AddConflict(inputs);
            var rejected = await Assert.ThrowsAsync<InvalidDataException>(() => reader.GetBarsAsync(Range, M1, Token));
            Assert.Contains("tick", rejected.Message);
            File.Move(Path.Combine(inputs, Path.GetFileName(Second)), Second);
            File.Delete(Path.Combine(inputs, "second.definition.dbn.zst"));
            var partial = await Assert.ThrowsAsync<InvalidDataException>(() =>
                new LocalMarketData(cache).GetBarsAsync(Range, M1, Token));
            Assert.Contains("tick", partial.Message);
        }
        Directory.Move(inputs, inputs + ".away");
        var reopened = new LocalMarketData(cache);
        if (conflict)
        {
            var rejected = await Assert.ThrowsAsync<InvalidDataException>(() => reopened.GetBarsAsync(Range, M1, Token));
            Assert.Contains("tick", rejected.Message);
        }
        else
        {
            var offline = await reopened.GetBarsAsync(Range, M1, Token);
            Assert.Equal(online.Rows, offline.Rows);
            Assert.Equal(online.Source.Cursor, offline.Source.Cursor);
            Assert.All(offline.Source.Segments, s => Assert.Contains("unavailable", s.Warning));
            Directory.CreateDirectory(inputs);
            Assert.Equal(online.Rows, (await reopened.GetBarsAsync(Range, M1, Token)).Rows);
        }
    }

    [Fact]
    public async Task ConflictingDefinitionIncrementsAreCheckedEvenAfterRestart()
    {
        var reader = Register();
        await reader.GetBarsAsync(Range, M1, Token);
        SyntheticDefinition.Write(Path.Combine(root, "first.definition.dbn.zst"), Symbol, 7, 2023, 12,
            Edge - 2 * Day, 250_000_000);
        SyntheticDefinition.Write(Path.Combine(root, "second.definition.dbn.zst"), Symbol, 7, 2023, 12,
            Edge, 500_000_000);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new LocalMarketData(Cache).GetBarsAsync(Range, M1, Token));
        Assert.Contains("tick", error.Message);
        Assert.Contains(First, error.Message);
        Assert.Contains(Second, error.Message);
    }

    [Fact]
    public async Task MonthStreamCanStopBeforeOpeningLaterExecutionFilesAndRetryAtTheSameCursor()
    {
        var reader = Register();
        using var later = new SyntheticMboFile(Edge + 28 * Day, symbol: Symbol);
        later.Row('T', price: 113, size: 5, eventTime: Edge + 28 * Day, receiveTime: Edge + 28 * Day);
        var path = Path.Combine(root, "later.dbn.zst");
        File.WriteAllBytes(path, later.Compress());
        reader.RegisterFolder(root, Token);
        var month = new HistoryRequest(Symbol, Midnight.AddDays(-1), Midnight.AddDays(29));
        var cursor = (await reader.GetBarsAsync(month, M1, Token)).Source.Cursor;
        var query = month with { AsOf = cursor };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        log.Clear();
        await using (var stream = reader.StreamBarsAsync(query, S15, 64, stop.Token).GetAsyncEnumerator(Token))
        {
            Assert.True(await stream.MoveNextAsync());
            Assert.Equal(64, stream.Current.Rows.Count);
            Assert.DoesNotContain(log, p => p.Stage == "open-trades" && p.Path == path);
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream.MoveNextAsync().AsTask());
        }

        log.Clear();
        int count = 0;
        await foreach (var batch in new LocalMarketData(Cache, log.Add).StreamBarsAsync(query, S15, 1024, Token))
        {
            Assert.Equal(cursor, batch.Source.Cursor);
            Assert.Equal(0, batch.Source.OriginalBytesRead);
            count += batch.Rows.Count;
        }
        Assert.Equal(30 * 5760, count);
        Assert.Single(log, p => p.Stage == "open-trades" && p.Path == path);
        Assert.Equal(3, log.Count(p => p.Stage == "open-clock"));
    }

    [Fact]
    public async Task FreshProcessesReuseClocksAndOnlyOpenOverlappingExecutionBlocks()
    {
        Register();
        using var later = new SyntheticMboFile(Edge + Day, symbol: Symbol);
        for (int i = 0; i < 1024; i++)
            later.Row('T', price: 99, size: 2, eventTime: Edge + Day, receiveTime: Edge + Day);
        File.WriteAllBytes(Path.Combine(root, "last.dbn.zst"), later.Compress());
        await Run("register", Cache, root);
        string[] month = ["bars", Cache, Symbol, "2023-11-13T23:59Z", "2023-11-15T00:01Z"];
        var cold = await Run(month);
        var warm = await Run(month);
        Assert.Equal(cold.Rows, warm.Rows);
        Assert.Equal(0, warm.Source.GetProperty("OriginalBytesRead").GetInt64());
        Assert.DoesNotContain("open-trades", warm.Log);
        Assert.Empty(Directory.GetFiles(Cache, "*.trades.bin"));
        var second = cold.Source.GetProperty("Segments")[1].GetProperty("Origin");
        string[] minute = ["trades", Cache, Symbol, "2023-11-13T23:59Z", "2023-11-14T00:00Z", "--batch", "1"];
        var before = await Run([.. minute, "--at", "3", "--recording", Second, second.GetProperty("Revision").GetString()!]);
        Assert.Single(before.Rows);
        var after = await Run([.. minute, "--through", "2023-11-15"]);
        var reopened = await Run([.. minute, "--cursor", cold.Source.GetProperty("Cursor").GetRawText()]);
        Assert.Equal(cold.Source.GetProperty("Cursor").GetRawText(), reopened.Source.GetProperty("Cursor").GetRawText());
        Assert.Equal(3, after.Rows.Length);
        Assert.Equal(after.Rows, reopened.Rows);
        Assert.Equal(0, reopened.Source.GetProperty("OriginalBytesRead").GetInt64());
        Assert.Equal([1, 1, 0], reopened.Source.GetProperty("Segments").EnumerateArray()
            .Select(s => s.GetProperty("BlocksRead").GetInt32()));
        Assert.Equal(2, Directory.GetFiles(Cache, "*.trades.bin").Length);
    }

    private static async Task<(string[] Rows, JsonElement Source, string Log)> Run(params string[] args)
    {
        var (rows, report, log) = await HistoryCli.Run(args);
        report.TryGetProperty("source", out var source);
        return (rows.Split('\n', StringSplitOptions.RemoveEmptyEntries), source, log);
    }
}
