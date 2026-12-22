using System.Text.Json;
using TauTick.MarketData;
using static TauTick.Adapters.Databento.Tests.SyntheticMboFile;

namespace TauTick.Adapters.Databento.Tests;

public sealed class SessionHistoryTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("tau-session-").FullName;
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly DateOnly First = new(2023, 11, 14);
    private static readonly DateOnly Roll = First.AddDays(1);
    private static readonly FuturesRoll[] Schedule = [new(First, "ESZ2023", 2023), new(Roll, "ESH2024", 2024)];
    public void Dispose() => Directory.Delete(root, true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SessionsRetainTheResolvedTickIncludingUncertifiedOpenings(bool knownAtOpen)
    {
        var calendar = new ExchangeCalendar("short", "1", TimeZoneInfo.Utc, new Dictionary<DayOfWeek, SessionHours>
        {
            [First.DayOfWeek] = new(new(0, 0), new(0, 1))
        });
        var session = calendar.Session(First)!;
        ulong start = HistoryProjection.Nanos(session.StartUtc);
        ulong end = HistoryProjection.Nanos(session.EndUtc);
        using var file = new SyntheticMboFile(start, symbol: "ESZ2023");
        file.Row('T', price: 100, size: 1, eventTime: start, receiveTime: start);
        file.Row('N', eventTime: end, receiveTime: end);
        File.WriteAllBytes(Path.Combine(root, "day.dbn.zst"), file.Compress());
        SyntheticDefinition.Write(Path.Combine(root, "definition.dbn.zst"), "ESZ2023", 7, 2023, 12,
            knownAtOpen ? start - 1 : start + 1, 500_000_000);
        var library = new LocalMarketData(Path.Combine(root, "cache"));
        library.RegisterFolder(root, Token);
        var request = new HistoryRequest("ESZ2023", session.StartUtc, session.EndUtc);
        var bar = Assert.Single((await library.GetSessionBarAsync(session, request, 2023, Token)).Rows);
        Assert.Equal(knownAtOpen ? 0.50m : (decimal?)null, bar.Contract.TickSize);
        Assert.Equal(bar, Assert.Single((await library.StreamDailyBarsAsync(calendar, First, Roll, Schedule, Token)
            .SingleAsync(Token)).Rows));
        var trade = Assert.Single((await library.StreamSessionTradesAsync(calendar, First, Roll, Schedule,
            cancellation: Token).SingleAsync(Token)).Rows);
        Assert.Equal(bar.Contract, trade.Contract);
    }

    [Fact]
    public void DefinitionInventoryMustMatchBothDecoderHandleAndLivePath()
    {
        string first = Path.Combine(root, "first.definition.dbn");
        string second = Path.Combine(root, "second.definition.dbn");
        const ulong received = 1_699_919_999_999_999_999;
        SyntheticDefinition.Write(first, "ESZ2023", 7, 2023, 12, received, 500_000_000);
        SyntheticDefinition.Write(second, "ESZ2023", 7, 2023, 12, received, 125_000_000);
        File.SetLastWriteTimeUtc(second, File.GetLastWriteTimeUtc(first));
        var inventory = FileSnapshot.Read(first);
        using var expected = File.OpenRead(first);
        using var alternate = File.OpenRead(second);
        Assert.True(inventory.Matches(expected, first));
        // A link switched for the open only, or switched after the open.
        Assert.False(inventory.Matches(alternate, first));
        Assert.False(inventory.Matches(expected, second));
    }

    [Fact]
    public async Task SessionRechecksSameSizeDefinitionRewriteWithRestoredModificationTime()
    {
        var calendar = new ExchangeCalendar("short", "1", TimeZoneInfo.Utc, new Dictionary<DayOfWeek, SessionHours>
        {
            [First.DayOfWeek] = new(new(0, 0), new(0, 1))
        });
        var session = calendar.Session(First)!;
        ulong start = HistoryProjection.Nanos(session.StartUtc);
        ulong end = HistoryProjection.Nanos(session.EndUtc);
        using var file = new SyntheticMboFile(start, symbol: "ESZ2023");
        file.Row('T', price: 100, size: 1, eventTime: start, receiveTime: start);
        file.Row('N', eventTime: end, receiveTime: end);
        File.WriteAllBytes(Path.Combine(root, "day.dbn.zst"), file.Compress());
        string definition = Path.Combine(root, "definition.dbn");
        string cache = Path.Combine(root, "cache");
        var request = new HistoryRequest("ESZ2023", session.StartUtc, session.EndUtc);
        async Task<decimal?> Tick(bool check = false)
        {
            var bar = await new LocalMarketData(cache).GetSessionBarAsync(session,
                request with { CheckIntegrity = check }, 2023, Token);
            return Assert.Single(bar.Rows).Contract.TickSize;
        }
        SyntheticDefinition.Write(definition, "ESZ2023", 7, 2023, 12, start - 1, 500_000_000);
        var stamp = File.GetLastWriteTimeUtc(definition);
        long length = new FileInfo(definition).Length;
        new LocalMarketData(cache).RegisterFolder(root, Token);
        Assert.Equal(0.50m, await Tick());
        SyntheticDefinition.Write(definition, "ESZ2023", 7, 2023, 12, start - 1, 125_000_000);
        File.SetLastWriteTimeUtc(definition, stamp);
        Assert.Equal(length, new FileInfo(definition).Length);
        Assert.Equal(0.125m, await Tick());
        Assert.Equal(0.125m, await Tick(check: true));
    }

    [Fact]
    public void CalendarUsesLocalTradingDateAcrossDstHolidaysAndEarlyClose()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        var week = Enum.GetValues<DayOfWeek>().ToDictionary(d => d, _ => new SessionHours(new(18, 0), new(17, 0)));
        var spring = new DateOnly(2024, 3, 10);
        var fall = new DateOnly(2024, 11, 3);
        var calendar = new ExchangeCalendar("synthetic", "1", zone, week,
            new Dictionary<DateOnly, SessionHours?> { [spring.AddDays(1)] = null, [fall.AddDays(1)] = new(new(18, 0), new(12, 0)) });
        Assert.Equal(22, Length(spring));
        Assert.Equal(24, Length(fall));
        Assert.Equal(18, Length(fall.AddDays(1)));
        var session = calendar.Session(spring)!;
        Assert.Equal(spring, calendar.TradingDate(session.StartUtc));
        Assert.Equal(spring, calendar.TradingDate(session.EndUtc.AddTicks(-1)));
        Assert.Null(calendar.TradingDate(session.EndUtc));
        Assert.Null(calendar.Session(spring.AddDays(1)));
        Assert.Equal(2, calendar.Sessions(spring, spring.AddDays(3)).Count());
        week[DayOfWeek.Sunday] = new(new(18, 0), new(2, 30));
        Assert.Throws<InvalidDataException>(() => new ExchangeCalendar("synthetic", "2", zone, week).Session(spring));
        week[DayOfWeek.Sunday] = new(new(18, 0), new(1, 30));
        Assert.Throws<InvalidDataException>(() => new ExchangeCalendar("synthetic", "3", zone, week).Session(fall));

        double Length(DateOnly date) => (calendar.Session(date)!.EndUtc - calendar.Session(date)!.StartUtc).TotalHours;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1024)]
    public async Task InterleavedRollRetainsPublicationOrderInOneRecording(int batchSize)
    {
        var week = Enum.GetValues<DayOfWeek>().ToDictionary(d => d, _ => new SessionHours(new(23, 59), new(0, 1)));
        var calendar = new ExchangeCalendar("short", "1", TimeZoneInfo.Utc, week);
        ulong midnight = HistoryProjection.Nanos(calendar.Session(First)!.EndUtc) - HistoryProjection.Minute;
        ulong opening = HistoryProjection.Nanos(calendar.Session(Roll)!.StartUtc);
        using var file = new SyntheticMboFile(midnight, symbol: "ESZ2023", other: "ESH2024");
        file.Row('T', price: 100, size: 2, eventTime: midnight, receiveTime: midnight);
        file.Row('T', price: 200, size: 1, instrument: 8, eventTime: opening, receiveTime: opening);
        file.Row('T', price: 101, size: 3, eventTime: midnight + 1, receiveTime: opening + 1);
        File.WriteAllBytes(Path.Combine(root, "roll.dbn.zst"), file.Compress());
        var library = new LocalMarketData(Path.Combine(root, "cache"));
        library.RegisterFolder(root, Token);
        var trades = new List<SessionTrade>();
        await foreach (var batch in library.StreamSessionTradesAsync(calendar, First, Roll.AddDays(1), Schedule, batchSize, Token))
        {
            Assert.All(batch.Rows, t => Assert.Equal(batch.Source.Symbol, t.Contract.Symbol));
            trades.AddRange(batch.Rows);
        }
        Assert.Equal([1L, 2, 3], trades.Select(t => t.Trade.VisibleAt.Record));
        Assert.Equal([First, Roll, First], trades.Select(t => t.Session.TradingDate));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1024)]
    public async Task IncomingRollPrintCanPrecedeMidnightInReceiveOrder(int batchSize)
    {
        var week = Enum.GetValues<DayOfWeek>().ToDictionary(d => d, _ => new SessionHours(new(0, 0), new(0, 1)));
        var calendar = new ExchangeCalendar("short", "1", TimeZoneInfo.Utc, week);
        var outgoing = calendar.Session(First)!;
        var incoming = calendar.Session(Roll)!;
        ulong start = HistoryProjection.Nanos(outgoing.StartUtc);
        ulong midnight = HistoryProjection.Nanos(incoming.StartUtc);
        using var early = new SyntheticMboFile(start, symbol: "ESZ2023", other: "ESH2024");
        early.Row('T', price: 100, size: 1, eventTime: start, receiveTime: start);
        early.Row('N', eventTime: start + HistoryProjection.Minute, receiveTime: start + HistoryProjection.Minute);
        early.Row('T', price: 200, size: 2, instrument: 8, flags: Last | 0x08,
            eventTime: midnight, receiveTime: midnight - 1);
        early.Row('T', price: 101, size: 3, eventTime: start + 1, receiveTime: midnight - 1);
        using var late = new SyntheticMboFile(midnight, symbol: "ESZ2023", other: "ESH2024");
        late.Row('T', price: 201, size: 5, instrument: 8, eventTime: midnight + 10, receiveTime: midnight + 11);
        late.Row('N', instrument: 8, eventTime: midnight + HistoryProjection.Minute, receiveTime: midnight + HistoryProjection.Minute);
        File.WriteAllBytes(Path.Combine(root, "early.dbn.zst"), early.Compress());
        File.WriteAllBytes(Path.Combine(root, "late.dbn.zst"), late.Compress());
        var library = new LocalMarketData(Path.Combine(root, "cache"));
        library.RegisterFolder(root, Token);

        var trades = new List<SessionTrade>();
        HistoryCursor? cursor = null;
        await foreach (var batch in library.StreamSessionTradesAsync(calendar, First, Roll.AddDays(1), Schedule, batchSize, Token))
        {
            if (batch.Source.Symbol == "ESH2024") cursor = batch.Source.Cursor;
            trades.AddRange(batch.Rows);
        }
        Assert.Equal([1u, 2u, 3u, 5u], trades.Select(t => t.Trade.Print.Quantity));
        Assert.Equal([First, Roll, First, Roll], trades.Select(t => t.Session.TradingDate));
        Assert.Equal([1L, 3, 4, 1], trades.Select(t => t.Trade.VisibleAt.Record));
        Assert.True(trades[1].Trade.Print.Position.ReceiveTimeUnreliable);
        var ordinary = await library.GetTradesAsync(new("ESH2024", outgoing.StartUtc, incoming.EndUtc), Token);
        Assert.Equal(ordinary.Source.Cursor, cursor);
        Assert.Equal(ordinary.Rows, trades.Where(t => t.Session == incoming).Select(t => t.Trade));
        var request = new HistoryRequest("ESH2024", incoming.StartUtc, incoming.EndUtc, AsOf: cursor);
        var replay = await library.GetSessionBarAsync(incoming, request, 2024, Token);
        var daily = await library.StreamDailyBarsAsync(calendar, First, Roll.AddDays(1), Schedule, Token).ToArrayAsync(Token);
        var before = Assert.Single(daily[0].Rows).Bar;
        Assert.Equal(4, before.Volume);
        Assert.Equal(4, before.CorrectionRecord);
        var after = Assert.Single(daily[1].Rows);
        Assert.True(after.Bar.IsComplete);
        Assert.Equal(7, after.Bar.Volume);
        Assert.Equal([0, 1], after.Bar.Contributors!.Segments);
        Assert.Equal(cursor, daily[1].Source.Cursor);
        Assert.Equal(Assert.Single(replay.Rows), after);
    }

    [Fact]
    public async Task LaterContractCanAppearBeforeTheFirstRecordingOfAnInterveningLeg()
    {
        var week = Enum.GetValues<DayOfWeek>().ToDictionary(d => d, _ => new SessionHours(new(0, 0), new(0, 1)));
        var calendar = new ExchangeCalendar("short", "1", TimeZoneInfo.Utc, week);
        var third = Roll.AddDays(1);
        FuturesRoll[] rolls = [.. Schedule, new(third, "ESM2024", 2024)];
        ulong first = HistoryProjection.Nanos(calendar.Session(First)!.StartUtc);
        ulong second = HistoryProjection.Nanos(calendar.Session(Roll)!.StartUtc);
        ulong last = HistoryProjection.Nanos(calendar.Session(third)!.StartUtc);
        using var early = new SyntheticMboFile(first, symbol: "ESZ2023", other: "ESM2024");
        early.Row('T', price: 100, size: 1, eventTime: first, receiveTime: first);
        early.Row('T', price: 300, size: 2, instrument: 8, flags: Last | 0x08, eventTime: last, receiveTime: first + 1);
        early.Row('T', price: 101, size: 3, eventTime: first + 2, receiveTime: first + 2);
        using var middle = new SyntheticMboFile(second, symbol: "ESH2024");
        middle.Row('T', price: 200, size: 4, eventTime: second, receiveTime: second);
        using var late = new SyntheticMboFile(last, other: "ESM2024");
        late.Row('T', price: 301, size: 5, instrument: 8, eventTime: last + 1, receiveTime: last + 1);
        File.WriteAllBytes(Path.Combine(root, "first.dbn.zst"), early.Compress());
        File.WriteAllBytes(Path.Combine(root, "second.dbn.zst"), middle.Compress());
        File.WriteAllBytes(Path.Combine(root, "third.dbn.zst"), late.Compress());
        var library = new LocalMarketData(Path.Combine(root, "cache"));
        library.RegisterFolder(root, Token);
        var trades = new List<SessionTrade>();
        await foreach (var batch in library.StreamSessionTradesAsync(calendar, First, third.AddDays(1), rolls, 1024, Token))
            trades.AddRange(batch.Rows);
        Assert.Equal([1u, 2u, 3u, 4u, 5u], trades.Select(t => t.Trade.Print.Quantity));
        Assert.Equal([First, third, First, Roll, third], trades.Select(t => t.Session.TradingDate));
    }

    [Fact]
    public async Task DailyBarsReserveLaterOfflineContractsBeforePreparationAndUntilRead() =>
        await CheckOfflineRoll(true);

    [Fact]
    public async Task SessionTradesReserveLaterOfflineContractsBeforePreparationAndUntilRead() =>
        await CheckOfflineRoll(false);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NarrowedSessionCursorRetainsAnEarlierEmptyHoliday(bool declaredEnd)
    {
        const string symbol = "ESZ2023";
        string cache = Path.Combine(root, "cache");
        var library = new LocalMarketData(cache);
        var week = Enum.GetValues<DayOfWeek>().ToDictionary(d => d, _ => new SessionHours(new(0, 0), new(0, 1)));
        var calendar = new ExchangeCalendar("short", "1", TimeZoneInfo.Utc, week,
            new Dictionary<DateOnly, SessionHours?> { [Roll] = null });
        var first = calendar.Session(First)!;
        var last = calendar.Session(Roll.AddDays(1))!;
        string holiday = Path.Combine(root, "1.dbn.zst");
        for (int day = 0; day < 3; day++)
        {
            ulong start = HistoryProjection.Nanos(first.StartUtc.AddDays(day));
            using var input = new SyntheticMboFile(start, symbol: symbol,
                end: declaredEnd ? start + HistoryProjection.Day : null);
            input.Row('T', price: 100 + day, size: 2, instrument: day == 1 ? 8u : 7u, eventTime: start, receiveTime: start);
            input.Row('N', instrument: day == 1 ? 8u : 7u, eventTime: start + HistoryProjection.Minute,
                receiveTime: start + HistoryProjection.Minute);
            string path = Path.Combine(root, $"{day}.dbn.zst");
            File.WriteAllBytes(path, input.Compress());
            library.RegisterFile(path, Token);
        }
        var sessions = await library.StreamSessionTradesAsync(calendar, First, Roll.AddDays(2), [Schedule[0]],
            cancellation: Token).SingleAsync(Token);
        Assert.Equal(2, sessions.Rows.Count);
        var cursor = sessions.Source.Cursor;
        Assert.Equal(holiday, cursor.Selection!.Origins[1].Path);
        var request = new HistoryRequest(symbol, last.StartUtc, last.EndUtc, AsOf: cursor);
        var daily = await library.GetSessionBarAsync(last, request, 2023, Token);
        Assert.Equal(2, Assert.Single(daily.Rows).Bar.Volume);
        var trades = await new LocalMarketData(cache).GetTradesAsync(request, Token);
        Assert.Equal(cursor, trades.Source.Cursor);
        Assert.Equal(102_000_000_000, Assert.Single(trades.Rows).Print.PriceNanos);
        Assert.Null(trades.Source.Segments[1].AsOf);
        Assert.Empty(trades.Source.Segments[1].Coverage);
        var bars = await library.GetBarsAsync(request, TimeSpan.FromMinutes(1), Token);
        Assert.Equal(cursor, bars.Source.Cursor);
        Assert.Equal(2, Assert.Single(bars.Rows).Volume);
        var cli = await HistoryCli.Run(["trades", cache, symbol, "2023-11-16T00:00Z", "2023-11-16T00:01Z",
            "--cursor", JsonSerializer.Serialize(cursor), "--check"]);
        Assert.Equal(1, cli.Report.GetProperty("count").GetInt32());
        Assert.Equal(cursor, cli.Report.GetProperty("source").GetProperty("Cursor").Deserialize<HistoryCursor>());

        // A request including the empty day still needs completed events.
        var full = await Assert.ThrowsAsync<InvalidDataException>(() =>
            library.GetTradesAsync(request with { StartUtc = first.StartUtc }, Token));
        Assert.Contains(holiday, full.Message);
        // An earlier segment is still an exact origin, even outside the range.
        using var changed = new SyntheticMboFile(HistoryProjection.Nanos(last.StartUtc.AddDays(-1)), symbol: symbol);
        File.WriteAllBytes(holiday, changed.Compress());
        var replaced = await Assert.ThrowsAsync<InvalidDataException>(() =>
            library.GetTradesAsync(request with { CheckIntegrity = true }, Token));
        Assert.Contains(cursor.Selection.Origins[1].Revision, replaced.Message);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public async Task HolidayClocksOnlyRequireDetailForIncludedSessionPrints(bool empty, bool correction, bool overnight)
    {
        var week = Enum.GetValues<DayOfWeek>().ToDictionary(d => d, _ => new SessionHours(new(0, 0), new(0, 1)));
        if (overnight) week[Roll.AddDays(1).DayOfWeek] = new(new(23, 59), new(0, 1));
        var calendar = new ExchangeCalendar("short", "1", TimeZoneInfo.Utc, week,
            new Dictionary<DateOnly, SessionHours?> { [Roll] = null });
        var library = new LocalMarketData(Path.Combine(root, "cache"));
        var first = calendar.Session(First)!;
        var last = calendar.Session(Roll.AddDays(1))!;
        foreach (var session in new[] { first, last })
        {
            ulong end = HistoryProjection.Nanos(session.EndUtc);
            ulong start = end - HistoryProjection.Minute;
            using var file = new SyntheticMboFile(start, symbol: "ESZ2023");
            file.Row('T', price: 101, size: 2, eventTime: start, receiveTime: start);
            file.Row('N', eventTime: end, receiveTime: end);
            string path = Path.Combine(root, $"{start}.dbn.zst");
            File.WriteAllBytes(path, file.Compress());
            library.RegisterFile(path, Token);
        }

        // Establish cross-day contract evidence before taking an input offline.
        Assert.Equal(2, await library.StreamDailyBarsAsync(calendar, First, Roll.AddDays(2), [Schedule[0]], Token)
            .CountAsync(Token));
        var closed = first.StartUtc.AddDays(1);
        ulong holiday = HistoryProjection.Nanos(closed);
        using var input = new SyntheticMboFile(holiday, end: holiday + 2 * HistoryProjection.Minute, symbol: "ESZ2023");
        input.Row('T', instrument: empty ? 8u : 7u, price: 999, size: 99,
            eventTime: holiday + HistoryProjection.Minute, receiveTime: holiday + HistoryProjection.Minute);
        if (correction)
            input.Row('T', price: 102, size: 1, eventTime: HistoryProjection.Nanos(first.EndUtc) - 1,
                receiveTime: holiday + HistoryProjection.Minute + 1);
        string pathClosed = Path.Combine(root, "closed.dbn.zst");
        File.WriteAllBytes(pathClosed, input.Compress());
        library.RegisterFile(pathClosed, Token);
        if (!correction)
        {
            await library.GetTradesAsync(new("ESZ2023", closed, closed.AddDays(1), AsOfRecord: 0), Token);
            File.Delete(pathClosed);
        }

        var bars = new List<SessionBar>();
        await foreach (var batch in library.StreamDailyBarsAsync(calendar, First, Roll.AddDays(2), [Schedule[0]], Token))
        {
            var segment = batch.Source.Segments[1];
            Assert.Empty(segment.Coverage);
            Assert.Equal(correction ? "m1" : "clock", segment.Series);
            bars.AddRange(batch.Rows);
        }
        Assert.Equal([first, last], bars.Select(b => b.Session));
        Assert.Equal([correction ? 3L : 2L, 2L], bars.Select(b => b.Bar.Volume!.Value));
        if (correction) Assert.Equal(pathClosed, bars[0].Bar.CorrectionOrigin!.Path);

        var trades = new List<SessionTrade>();
        await foreach (var batch in library.StreamSessionTradesAsync(calendar, First, Roll.AddDays(2), [Schedule[0]], 1, Token))
        {
            Assert.Equal(correction ? "trades" : "clock", batch.Source.Segments[1].Series);
            trades.AddRange(batch.Rows);
        }
        Assert.Equal(correction ? new[] { first, first, last } : [first, last], trades.Select(t => t.Session));
        Assert.DoesNotContain(trades, t => t.Trade.Print.Quantity == 99);
    }

    private async Task CheckOfflineRoll(bool daily)
    {
        var week = Enum.GetValues<DayOfWeek>().ToDictionary(d => d, _ => new SessionHours(new(0, 0), new(0, 1)));
        var calendar = new ExchangeCalendar("short", "1", TimeZoneInfo.Utc, week);
        var library = new LocalMarketData(Path.Combine(root, "cache"));
        string Register(FuturesRoll roll)
        {
            ulong start = HistoryProjection.Nanos(calendar.Session(roll.EffectiveDate)!.StartUtc);
            using var file = new SyntheticMboFile(start, symbol: roll.Symbol);
            file.Row('T', price: 101, size: 2, eventTime: start, receiveTime: start);
            file.Row('N', eventTime: start + HistoryProjection.Minute, receiveTime: start + HistoryProjection.Minute);
            string path = Path.Combine(root, roll.Symbol + ".dbn.zst");
            File.WriteAllBytes(path, file.Compress());
            library.RegisterFile(path, Token);
            return path;
        }

        async IAsyncEnumerable<string> Read(DateOnly start)
        {
            if (daily)
            {
                await foreach (var batch in library.StreamDailyBarsAsync(calendar, start, Roll.AddDays(1), Schedule, Token))
                    yield return Assert.Single(batch.Rows).Contract.Symbol;
            }
            else
            {
                await foreach (var batch in library.StreamSessionTradesAsync(calendar, start, Roll.AddDays(1), Schedule, 1, Token))
                    yield return Assert.Single(batch.Rows).Contract.Symbol;
            }
        }

        var later = Register(Schedule[1]);
        Assert.Equal("ESH2024", await Read(Roll).SingleAsync(Token));
        File.Delete(later);
        Register(Schedule[0]);
        long offlineBytes = library.DiskUsage().Bytes;
        library.ConfigureCache(new(DiskBytes: offlineBytes), Token);
        var failure = await Assert.ThrowsAsync<IOException>(async () => await Read(First).FirstAsync(Token));
        Assert.Contains("Insufficient", failure.Message);
        Assert.Equal(offlineBytes, library.DiskUsage().Bytes);
        Assert.Equal(0, library.MemoryUsage.ActiveBytes);

        library.ConfigureCache(new(), Token);
        await using var stream = Read(First).GetAsyncEnumerator(Token);
        Assert.True(await stream.MoveNextAsync());
        Assert.Equal("ESZ2023", stream.Current);
        long both = library.DiskUsage().Bytes;
        Assert.Throws<IOException>(() => library.ConfigureCache(new(DiskBytes: 0), Token));
        Assert.Equal(both, library.DiskUsage().Bytes);
        library.ConfigureCache(new(), Token);
        Assert.True(await stream.MoveNextAsync());
        Assert.Equal("ESH2024", stream.Current);
        Assert.False(await stream.MoveNextAsync());
        Assert.Equal(0, library.MemoryUsage.ActiveBytes);
        Assert.Equal(0, library.ConfigureCache(new(DiskBytes: 0), Token).Bytes);
    }

    [Fact]
    public async Task PostRollRecordingMayMapBothContractsButPublishOnlyTheNewOne()
    {
        var week = Enum.GetValues<DayOfWeek>().ToDictionary(d => d, _ => new SessionHours(new(0, 0), new(0, 1)));
        var calendar = new ExchangeCalendar("short", "1", TimeZoneInfo.Utc, week);
        foreach (var date in new[] { First, Roll })
        {
            ulong start = HistoryProjection.Nanos(calendar.Session(date)!.StartUtc);
            using var file = new SyntheticMboFile(start, symbol: "ESZ2023", other: "ESH2024");
            uint instrument = date == First ? 7u : 8u;
            file.Row('T', price: 100 + instrument, size: instrument, instrument: instrument,
                eventTime: start, receiveTime: start);
            ulong end = start + HistoryProjection.Minute;
            file.Row('N', instrument: instrument, eventTime: end, receiveTime: end);
            File.WriteAllBytes(Path.Combine(root, $"{instrument}.dbn.zst"), file.Compress());
        }
        var library = new LocalMarketData(Path.Combine(root, "cache"));
        library.RegisterFolder(root, Token);
        var bars = new List<SessionBar>();
        HistoryCursor? cursor = null;
        await foreach (var batch in library.StreamDailyBarsAsync(calendar, First, Roll.AddDays(1), Schedule, Token))
        {
            if (batch.Source.Symbol == "ESZ2023")
            {
                cursor = batch.Source.Cursor;
                Assert.Equal(2, batch.Source.Segments.Count);
                Assert.Null(batch.Source.Segments[1].AsOf);
                Assert.Empty(batch.Source.Segments[1].Coverage);
                Assert.Single(batch.Source.Contributors(Assert.Single(batch.Rows).Bar));
            }
            bars.AddRange(batch.Rows);
        }
        Assert.Equal([7L, 8L], bars.Select(b => b.Bar.Volume!.Value));
        Assert.All(bars, b => Assert.True(b.Bar.IsComplete));
        Assert.Equal(0, cursor!.Record);
        var session = calendar.Session(First)!;
        var replay = await library.GetSessionBarAsync(session,
            new("ESZ2023", session.StartUtc, session.EndUtc, AsOf: cursor), 2023, Token);
        Assert.Equal(bars[0], Assert.Single(replay.Rows));
        var trades = new List<SessionTrade>();
        await foreach (var batch in library.StreamSessionTradesAsync(calendar, First, Roll.AddDays(1), Schedule, 1, Token))
            trades.AddRange(batch.Rows);
        Assert.Equal(["ESZ2023", "ESH2024"], trades.Select(t => t.Contract.Symbol));
        Assert.Equal([7u, 8u], trades.Select(t => t.Trade.Print.Quantity));
    }

    [Fact]
    public async Task RollSharesPublicationHorizonEvenWhenOldSessionEndsBeforeLastUtcMinute()
    {
        var calendar = new ExchangeCalendar("short", "1", TimeZoneInfo.Utc, new Dictionary<DayOfWeek, SessionHours>
        {
            [First.DayOfWeek] = new(new(23, 57), new(23, 58)),
            [Roll.DayOfWeek] = new(new(0, 0), new(0, 1))
        });
        ulong start = HistoryProjection.Nanos(calendar.Session(First)!.StartUtc);
        ulong end = start + HistoryProjection.Minute;
        ulong midnight = HistoryProjection.Nanos(calendar.Session(Roll)!.StartUtc);
        using var early = new SyntheticMboFile(start, symbol: "ESZ2023");
        early.Row('T', price: 101, size: 2, eventTime: start, receiveTime: start);
        early.Row('N', eventTime: end, receiveTime: end);
        File.WriteAllBytes(Path.Combine(root, "early.dbn.zst"), early.Compress());
        using var next = new SyntheticMboFile(midnight, symbol: "ESZ2023", other: "ESH2024");
        next.Row('T', price: 109, size: 5, eventTime: end - 2, receiveTime: midnight);
        next.Row('T', price: 202, size: 4, instrument: 8, eventTime: midnight, receiveTime: midnight + 1);
        next.Row('T', price: 111, size: 8, eventTime: end - 1, receiveTime: midnight + 2);
        next.Row('N', instrument: 8, eventTime: midnight + HistoryProjection.Minute, receiveTime: midnight + HistoryProjection.Minute);
        File.WriteAllBytes(Path.Combine(root, "late.dbn.zst"), next.Compress());
        var library = new LocalMarketData(Path.Combine(root, "cache"));
        library.RegisterFolder(root, Token);
        var bars = new List<SessionBar>();
        await foreach (var batch in library.StreamDailyBarsAsync(calendar, First, Roll.AddDays(1), Schedule, Token))
            bars.AddRange(batch.Rows);
        Assert.Equal([15L, 4L], bars.Select(b => b.Bar.Volume!.Value));
        Assert.Equal(3, bars[0].Bar.CorrectionRecord);
        var trades = new List<SessionTrade>();
        await foreach (var batch in library.StreamSessionTradesAsync(calendar, First, Roll.AddDays(1), Schedule, 2, Token))
            trades.AddRange(batch.Rows);
        Assert.Equal([101, 109, 202, 111], trades.Select(t => (int)(t.Trade.Print.PriceNanos / 1_000_000_000)));
        Assert.Equal([First, First, Roll, First], trades.Select(t => t.Session.TradingDate));
        var extended = new List<SessionTrade>();
        await foreach (var batch in library.StreamSessionTradesAsync(calendar, First, Roll, Schedule, 1, Token, throughDay: Roll))
            extended.AddRange(batch.Rows);
        Assert.Equal(trades.Where(t => t.Session.TradingDate == First), extended);
        await foreach (var batch in library.StreamDailyBarsAsync(calendar, First, Roll, Schedule, Token, throughDay: Roll))
            Assert.Equal(bars[0], Assert.Single(batch.Rows));
    }

    [Fact]
    public async Task OvernightDailyBarsAndTradesSwitchAtTheScheduledOpenAndKeepLateCorrections()
    {
        // An invented two-minute session straddles the UTC file boundary.
        var week = Enum.GetValues<DayOfWeek>().ToDictionary(d => d, _ => new SessionHours(new(23, 59), new(0, 1)));
        var calendar = new ExchangeCalendar("short", "1", TimeZoneInfo.Utc, week);
        foreach (var roll in Schedule)
        {
            var session = calendar.Session(roll.EffectiveDate)!;
            ulong start = HistoryProjection.Nanos(session.StartUtc);
            ulong midnight = start + HistoryProjection.Minute;
            decimal price = roll.EffectiveDate == First ? 100 : 200;
            using var early = new SyntheticMboFile(start, symbol: roll.Symbol);
            early.Row('T', price: price, size: 2, eventTime: start, receiveTime: start);
            early.Row('N', eventTime: midnight, receiveTime: midnight - 1);
            File.WriteAllBytes(Path.Combine(root, roll.Symbol + "-open.dbn.zst"), early.Compress());
            using var late = new SyntheticMboFile(midnight, symbol: roll.Symbol);
            late.Row('T', price: price + 1, size: 3, eventTime: midnight, receiveTime: midnight);
            late.Row('T', price: price + 10, size: 8, eventTime: midnight + HistoryProjection.Minute,
                receiveTime: midnight + HistoryProjection.Minute);
            late.Row('T', price: price - 5, size: 1, flags: 0, eventTime: midnight - 1,
                receiveTime: midnight + HistoryProjection.Minute + 1);
            late.Row('N', eventTime: midnight + HistoryProjection.Minute, receiveTime: midnight + HistoryProjection.Minute + 2);
            File.WriteAllBytes(Path.Combine(root, roll.Symbol + "-close.dbn.zst"), late.Compress());
        }

        var library = new LocalMarketData(Path.Combine(root, "cache"));
        library.RegisterFolder(root, Token);
        var bars = new List<SessionBar>();
        HistoryCursor? first = null;
        await foreach (var batch in library.StreamDailyBarsAsync(calendar, First, Roll.AddDays(1), Schedule, Token))
        {
            first ??= batch.Source.Cursor;
            bars.AddRange(batch.Rows);
        }
        Assert.Equal([First, Roll], bars.Select(b => b.Session.TradingDate));
        Assert.Equal([new DateOnly(2023, 12, 1), new DateOnly(2024, 3, 1)], bars.Select(b => b.Contract.ContractMonth!.Value));
        Assert.All(bars, b =>
        {
            decimal price = b.Session.TradingDate == First ? 100 : 200;
            Assert.True(b.Bar.IsComplete);
            Assert.Equal(new Bar(b.Session.StartUtc, TimeSpan.FromMinutes(2), price, price + 1, price - 5, price + 1, 6), b.Bar.Values);
            Assert.Equal(4, b.Bar.CorrectionRecord);
            Assert.NotNull(b.Bar.CorrectionOrigin);
        });
        var open = bars[0].Session;
        var earlier = await library.GetSessionBarAsync(open, new("ESZ2023", open.StartUtc, open.EndUtc,
            AsOf: first! with { Record = 3 }), 2023, Token);
        Assert.Equal(5, Assert.Single(earlier.Rows).Bar.Volume);
        Assert.Null(earlier.Rows[0].Bar.CorrectionRecord);

        var trades = new List<SessionTrade>();
        await foreach (var batch in library.StreamSessionTradesAsync(calendar, First, Roll.AddDays(1), Schedule, 1, Token))
            trades.AddRange(batch.Rows);
        Assert.Equal([100, 101, 95, 200, 201, 195], trades.Select(t => (int)(t.Trade.Print.PriceNanos / 1_000_000_000)));
        Assert.Equal([1L, 1, 4, 1, 1, 4], trades.Select(t => t.Trade.VisibleAt.Record));
        Assert.Equal(6, trades.DistinctBy(t => (t.Trade.Origin, t.Trade.Print.Position.Record)).Count());
        Assert.All(trades, t => Assert.Equal(t.Session.TradingDate == First ? "ESZ2023" : "ESH2024", t.Contract.Symbol));
    }
}
