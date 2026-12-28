using TauTick.MarketData;

namespace TauTick.Adapters.Databento.Tests;

public sealed class RecordingCalendarTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("tau-calendar-");
    private readonly List<HistoryProgress> log = [];
    private static CancellationToken Stop => TestContext.Current.CancellationToken;
    private static readonly DateOnly Monday = new(2023, 10, 30);
    private LocalMarketData History => new(Path.Combine(folder.FullName, "cache"), log.Add);

    private string Write(string name, DateOnly day, string symbol = "ESZ2023", bool unknownEnd = false,
        decimal price = 100, bool ambiguous = false)
    {
        ulong start = HistoryProjection.Nanos(new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
        using var file = new SyntheticMboFile(start, !ambiguous, unknownEnd ? null : start + HistoryProjection.Day,
            symbol, symbol);
        file.Row('T', price: price, size: 2, eventTime: start, receiveTime: start);
        file.Row('T', price: price + 1, size: 2, eventTime: start + HistoryProjection.Minute,
            receiveTime: start + HistoryProjection.Minute);
        string path = Path.Combine(folder.FullName, name + ".dbn.zst");
        File.WriteAllBytes(path, file.Compress());
        return path;
    }

    [Fact]
    public void SnapshotKeepsUnknownBoundsAndConflictsSeparateAndDoesNotPrepareOrRescan()
    {
        string first = Write("start", Monday, unknownEnd: true);
        string conflict = Write("alt", Monday, price: 999);
        string last = Write("end", Monday.AddDays(2));
        Write("outside", Monday.AddDays(3));
        var library = History;
        library.AddFolder(folder.FullName, Stop);
        Write("unscanned", Monday.AddDays(1));
        log.Clear();
        var calendar = Assert.Single(library.RecordingCalendars(Stop));
        Assert.False(calendar.Days.ContainsKey(Monday.AddDays(1)));
        var source = calendar.Days[Monday].Single(s => s.Inventory.Path == first);
        Assert.Null(source.Inventory.DeclaredEnd);
        Assert.False(source.Inventory.MinutesCached);
        Assert.False(source.Inventory.CoverageChecked);
        Assert.Empty(source.Inventory.Gaps);
        var dates = new RecordingDates(Monday, Monday.AddDays(2));
        CalendarPreview Choose(string path) => calendar.Preview(dates, null, new Dictionary<DateOnly, string> { [Monday] = path });
        Assert.Null(Choose("not a candidate").Selection);
        Assert.Equal(2, Choose("").MissingDays);
        Assert.Equal(conflict, Choose(conflict).Included[0].Inventory.Path);
        var preview = Choose(first);
        Assert.Equal(1, preview.MissingDays);
        var selection = Assert.IsType<CalendarSelection>(preview.Selection);
        Assert.Equal([first, last], selection.Files.Select(f => f.Header.Path));
        Assert.Empty(log);
        var chart = library.ReadChartHistory(selection.Contract, selection.Files, Stop, calendarYear: selection.Year);
        Assert.Equal([first, last], chart.Recordings.Select(r => r.Origin.Path));
        Assert.DoesNotContain(log, p => p.Path == conflict);
        var ready = Assert.Single(library.RecordingCalendars(Stop)).Days[Monday].Single(s => s.Inventory.Path == first);
        Assert.True(ready.Inventory.CoverageChecked);
        Assert.True(ready.Inventory.MinutesCached);
        Assert.NotEmpty(ready.Inventory.Quiet);
    }

    [Fact]
    public void ReusedShortCodeResolvesEachPeriodIndependentlyAndCannotJoinExpiries()
    {
        string old = Write("old", Monday, "ESZ3");
        string newer = Write("new", Monday.AddYears(10), "ESZ3");
        var library = History;
        library.AddFolder(folder.FullName, Stop);
        var calendar = Assert.Single(library.RecordingCalendars(Stop));
        Assert.Equal([Monday, Monday.AddYears(10)], calendar.StartingPoints.Select(p => p.First));
        var dates = new RecordingDates(Monday, Monday.AddYears(10));
        var choices = new Dictionary<DateOnly, string>();
        Assert.Null(calendar.Preview(dates, null, choices).Selection);
        Assert.Null(calendar.Preview(dates, 2033, choices).Selection);
        var first = calendar.Preview(calendar.StartingPoints[0], null, choices);
        var second = calendar.Preview(calendar.StartingPoints[1], null, choices);
        Assert.Equal(old, Assert.Single(first.Selection!.Files).Header.Path);
        Assert.Equal(newer, Assert.Single(second.Selection!.Files).Header.Path);
        ChartHistory Load(CalendarPreview preview) =>
            History.ReadChartHistory(calendar.Contract, preview.Selection!.Files, Stop, calendarYear: preview.Selection.Year);
        var both = calendar.Preview(dates, 2023, choices);
        Assert.True(both.PossibleReuse);
        Assert.Contains("maturity", Assert.Throws<InvalidDataException>(() => Load(both)).Message);
        Assert.Equal(2023, Load(first).Instrument.ContractMonth!.Value.Year);
        Assert.Equal(2033, Load(second).Instrument.ContractMonth!.Value.Year);
        var wrongYear = calendar.Preview(calendar.StartingPoints[1], 2023, choices);
        Assert.True(wrongYear.PossibleReuse);
        Assert.Contains("maturity", Assert.Throws<InvalidDataException>(() => Load(wrongYear)).Message);
        Assert.Contains("maturity", Assert.Throws<InvalidDataException>(() => Load(both)).Message);
    }

    [Theory]
    [InlineData("ESZ6", 2026, 12)]
    [InlineData("ESH7", 2027, 3)]
    public void WeekendRangeUsesTheHistoricalPeriodAndRechecksDefinitionEvidence(string symbol, int year, int month)
    {
        var friday = new DateOnly(2026, 10, 30);
        Write("fri", friday, symbol);
        Write("sun", friday.AddDays(2), symbol);
        Write("mon", friday.AddDays(3), symbol);
        var library = History;
        library.AddFolder(folder.FullName, Stop);
        var dates = new RecordingDates(friday, friday.AddDays(3));
        CalendarPreview Preview()
        {
            var calendar = Assert.Single(library.RecordingCalendars(Stop));
            Assert.Equal("E-mini S&P 500", calendar.FriendlyName);
            return calendar.Preview(dates, null, new Dictionary<DateOnly, string>());
        }
        var preview = Preview();
        Assert.Equal(1, preview.MissingDays);
        Assert.Equal(3, preview.Included.Count);
        Assert.Equal(new DateOnly(year, month, 1), preview.Expiry);
        var selection = Assert.IsType<CalendarSelection>(preview.Selection);
        ChartHistory Load() => library.ReadChartHistory(selection.Contract, selection.Files, Stop, calendarYear: selection.Year);
        Assert.Equal(preview.Expiry, Load().Instrument.ContractMonth);
        var checkedDay = Preview().Included[0];
        Assert.NotEmpty(checkedDay.Inventory.Gaps); // Unconfirmed tail is not an intraday interruption.
        Assert.Empty(checkedDay.Interruptions);
        ulong received = checkedDay.Inventory.DeclaredStart - 1;
        string path = Path.Combine(folder.FullName, "other.definition.dbn");
        SyntheticDefinition.Write(path, symbol, 7, (ushort)(year + 10), (byte)month, received, 250_000_000);
        log.Clear();
        Assert.Contains("maturity", Assert.Throws<InvalidDataException>(() => Load()).Message);
        Assert.DoesNotContain(log, p => p.Stage is "decode" or "verify" or "prepare");
        Assert.Null(Preview().Selection);
        File.Delete(path);
        Assert.Equal(year, Preview().Selection!.Year);
    }

    [Fact]
    public void ExplicitLifetimeRefinesAProvisionalMonthAndConflictingDefinitionsBlockCachedOpen()
    {
        ulong start = HistoryProjection.Nanos(new DateTimeOffset(2026, 12, 18, 15, 0, 0, TimeSpan.Zero));
        using var file = new SyntheticMboFile(start, true, start + HistoryProjection.Minute, "ESZ6");
        file.Row('T', price: 99, size: 2, eventTime: start, receiveTime: start);
        string path = Path.Combine(folder.FullName, "boundary.dbn.zst");
        File.WriteAllBytes(path, file.Compress());
        var library = History;
        library.RegisterFile(path, Stop);
        CalendarPreview Preview()
        {
            var calendar = Assert.Single(library.RecordingCalendars(Stop));
            return calendar.Preview(new(calendar.First, calendar.First), null, new Dictionary<DateOnly, string>());
        }
        var original = Assert.IsType<CalendarSelection>(Preview().Selection);
        Assert.Equal(2036, original.Year);
        SyntheticDefinition.Write(Path.Combine(folder.FullName, "old.definition.dbn"), "ESZ6", 7,
            2026, 12, start - 1, 250_000_000, expiration: start + 100);
        ChartHistory Load() => library.ReadChartHistory(original.Contract, original.Files, Stop, calendarYear: original.Year);
        Assert.Equal(2026, Load().Instrument.ContractMonth!.Value.Year);
        Assert.Equal(2026, Preview().Selection!.Year);
        SyntheticDefinition.Write(Path.Combine(folder.FullName, "new.definition.dbn"), "ESZ6", 7,
            2036, 12, start - 1, 250_000_000);
        log.Clear();
        Assert.Contains("maturity", Assert.Throws<InvalidDataException>(Load).Message);
        Assert.Null(Preview().Selection);
        Assert.DoesNotContain(log, p => p.Stage is "decode" or "verify" or "prepare");
    }

    [Fact]
    public void AutomaticSelectionNeedsExchangeOrDefinitionEvidenceBeforeAcceptingADecade()
    {
        ulong start = HistoryProjection.Nanos(new DateTimeOffset(2026, 10, 30, 0, 0, 0, TimeSpan.Zero));
        using var file = new SyntheticMboFile(start, true, start + HistoryProjection.Day, "ESZ6");
        file.Row('N', flags: SyntheticMboFile.Last | SyntheticMboFile.Snapshot, eventTime: start, receiveTime: start);
        string path = Path.Combine(folder.FullName, "snapshot.dbn.zst");
        File.WriteAllBytes(path, file.Compress());
        var library = History;
        library.RegisterFile(path, Stop);
        CalendarPreview Preview(int? year = null)
        {
            var calendar = Assert.Single(library.RecordingCalendars(Stop));
            return calendar.Preview(new(calendar.First, calendar.First), year, new Dictionary<DateOnly, string>());
        }
        var provisional = Preview().Selection!;
        Assert.Contains("confirm", Assert.Throws<InvalidDataException>(() => library.ReadChartHistory(
            provisional.Contract, provisional.Files, Stop, calendarYear: provisional.Year)).Message);
        Assert.True(Preview().NeedsConfirmation);
        Assert.Null(Preview().Selection);
        var confirmed = Preview(2026).Selection!;
        Assert.Equal(2026, library.ReadChartHistory(confirmed.Contract, confirmed.Files, Stop,
            calendarYear: confirmed.Year).Instrument.ContractMonth!.Value.Year);
    }

    [Fact]
    public void QuietBucketsAndUnfinishedTailStaySeparateFromInterruptionsAndKnownClosure()
    {
        ulong start = HistoryProjection.Nanos(new DateTimeOffset(2026, 10, 30, 0, 0, 0, TimeSpan.Zero));
        const ulong minute = HistoryProjection.Minute;
        using var file = new SyntheticMboFile(start, true, start + HistoryProjection.Day, "ESZ6");
        file.Row('T', price: 99, size: 2, eventTime: start, receiveTime: start);
        file.Row('N', eventTime: start + 2 * minute, receiveTime: start + 2 * minute);
        file.Row('N', flags: SyntheticMboFile.Gap | SyntheticMboFile.Last,
            eventTime: start + 3 * minute, receiveTime: start + 3 * minute);
        file.Row('N', eventTime: start + 4 * minute, receiveTime: start + 4 * minute);
        ulong end = start + HistoryProjection.Day - 100;
        file.Row('T', price: 100, size: 3, eventTime: end, receiveTime: end);
        var path = Path.Combine(folder.FullName, "gap.dbn.zst");
        File.WriteAllBytes(path, file.Compress());
        var library = History;
        var header = library.RegisterFile(path, Stop);
        library.ReadChartHistory(Assert.Single(header.Contracts), [new(header)], Stop, calendarYear: 2026);
        CalendarSource Inspect(ExchangeCalendar? hours = null) =>
            Assert.Single(Assert.Single(library.RecordingCalendars(Stop, hours)).Days.Values.Single());
        var raw = Inspect();
        Assert.Single(raw.Interruptions);
        Assert.NotEmpty(raw.Inventory.Quiet);
        Assert.Equal(end, Assert.Single(raw.UnconfirmedEdges).StartNanoseconds);
        var known = Inspect(new("synthetic", "1", TimeZoneInfo.Utc, new Dictionary<DayOfWeek, SessionHours>
            { [DayOfWeek.Friday] = new(new TimeOnly(0, 4), new TimeOnly(23, 59)) }));
        Assert.Empty(known.Interruptions);
        Assert.Contains(raw.Interruptions[0], known.KnownClosures);
        Assert.Equal(raw.Inventory.Coverage, known.Inventory.Coverage);
        Assert.Equal(raw.Inventory.Gaps, known.Inventory.Gaps);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void ChannelLossAtAnEdgeSurvivesClockEvictionAndDoesNotConsumeTheTail(bool opening, bool unknownEnd)
    {
        ulong start = HistoryProjection.Nanos(new DateTimeOffset(2026, 10, 30, 0, 0, 0, TimeSpan.Zero));
        ulong end = start + HistoryProjection.Day;
        ulong last = end - 100;
        ulong next = start + HistoryProjection.Minute;
        using var file = new SyntheticMboFile(start, true, unknownEnd ? null : end, "ESZ6");
        file.Row('T', price: 99, size: 2, eventTime: start, receiveTime: start);
        void Row(ulong time, bool gap) => file.Row('N', flags: gap ? (byte)(SyntheticMboFile.Last | SyntheticMboFile.Gap) :
            SyntheticMboFile.Last, eventTime: time, receiveTime: time);
        Row(next, opening);
        Row(last, !opening);
        string path = Path.Combine(folder.FullName, "edge.dbn.zst");
        File.WriteAllBytes(path, file.Compress());
        var library = History;
        var header = library.RegisterFile(path, Stop);
        ChartHistory Open() => library.ReadChartHistory(Assert.Single(header.Contracts), [new(header)], Stop, calendarYear: 2026);
        CalendarSource Inspect(ExchangeCalendar? hours = null) =>
            Assert.Single(Assert.Single(library.RecordingCalendars(Stop, hours)).Days.Values.Single());
        Assert.False(Inspect().Inventory.CoverageChecked);
        var chart = Open();
        log.Clear();
        var loss = opening ? new TradeCoverageRange(start, next) : new TradeCoverageRange(next, last);
        var source = Inspect();
        Assert.Equal(loss, Assert.Single(source.Interruptions));
        if (unknownEnd) Assert.Empty(source.UnconfirmedEdges);
        else Assert.Equal(new TradeCoverageRange(last, end), Assert.Single(source.UnconfirmedEdges));
        if (opening)
        {
            var scheduled = Inspect(new("synthetic", "1", TimeZoneInfo.Utc, new Dictionary<DayOfWeek, SessionHours>
                { [DayOfWeek.Friday] = new(new TimeOnly(0, 1), new TimeOnly(23, 59)) }));
            Assert.Empty(scheduled.Interruptions);
            Assert.Contains(loss, scheduled.KnownClosures);
        }
        else if (!unknownEnd)
            Assert.Equal(new TradeCoverageRange(next, end), Assert.Single(source.Inventory.Gaps));
        Assert.Empty(log);
        File.Delete(Assert.Single(Directory.GetFiles(Path.Combine(folder.FullName, "cache"), "*.clock.bin")));
        var cached = Inspect();
        Assert.Equal(source.Interruptions, cached.Interruptions);
        Assert.Equal(source.UnconfirmedEdges, cached.UnconfirmedEdges);
        Assert.Equal(source.Inventory.Coverage, cached.Inventory.Coverage);
        Assert.Equal(source.Inventory.Gaps, cached.Inventory.Gaps);
        Assert.Empty(log);
        Assert.Equal(chart.Views[ChartTimeframe.M1], Open().Views[ChartTimeframe.M1]);
        Assert.DoesNotContain(log, p => p.Stage is "decode" or "verify" or "prepare");
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void OnlyATrailingNoticeOnTheSelectedChannelProvesLoss(byte channel, bool same)
    {
        ulong start = HistoryProjection.Nanos(new DateTimeOffset(2026, 10, 30, 0, 0, 0, TimeSpan.Zero));
        ulong boundary = start + HistoryProjection.Minute;
        ulong notice = boundary + 1;
        ulong end = start + HistoryProjection.Day;
        using var file = new SyntheticMboFile(start, false, end, "ESZ6");
        file.Row('T', price: 99, size: 2, eventTime: boundary, receiveTime: boundary);
        file.Row('N', flags: SyntheticMboFile.Last | SyntheticMboFile.Gap, instrument: 8, channel: channel,
            eventTime: notice, receiveTime: notice);
        string path = Path.Combine(folder.FullName, "notice.dbn.zst");
        File.WriteAllBytes(path, file.Compress());
        var library = History;
        var header = library.RegisterFile(path, Stop);
        library.ReadChartHistory(header.Contracts.Single(c => c.Id == 7), [new(header)], Stop, calendarYear: 2026);
        var source = Assert.Single(Assert.Single(library.RecordingCalendars(Stop)).Days.Values.Single());
        Assert.Equal(new TradeCoverageRange(boundary, end), Assert.Single(source.Inventory.Gaps));
        if (same) Assert.Equal(new TradeCoverageRange(boundary, notice), Assert.Single(source.Interruptions));
        else Assert.Empty(source.Interruptions);
        Assert.Equal(new TradeCoverageRange(same ? notice : boundary, end), Assert.Single(source.UnconfirmedEdges));
    }

    [Fact]
    public void SnapshotAloneCannotJustifyOpeningALaterDecadeUnderAnEarlierYear()
    {
        Write("first", Monday, "ESZ3");
        var later = Monday.AddYears(10);
        ulong start = HistoryProjection.Nanos(new DateTimeOffset(later.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
        using var file = new SyntheticMboFile(start, true, start + HistoryProjection.Day, "ESZ3");
        file.Row('N', flags: SyntheticMboFile.Last | SyntheticMboFile.Snapshot, eventTime: start, receiveTime: start);
        File.WriteAllBytes(Path.Combine(folder.FullName, "snapshot.dbn.zst"), file.Compress());
        var library = History;
        library.AddFolder(folder.FullName, Stop);
        var calendar = Assert.Single(library.RecordingCalendars(Stop));
        var preview = calendar.Preview(new(Monday, later), 2023, new Dictionary<DateOnly, string>());
        Assert.True(preview.PossibleReuse);
        var files = preview.Selection!.Files;
        Assert.Contains("maturity", Assert.Throws<InvalidDataException>(() =>
            library.ReadChartHistory(calendar.Contract, files, Stop, calendarYear: 2023)).Message);
    }

    [Fact]
    public void CompetingLateSourcesRemainSelectableAcrossRecordingYearsWithoutAReceiveTimeCutoff()
    {
        string original = Write("first", Monday, "ESZ3");
        var later = Monday.AddYears(10);
        string nextContract = Write("other", later, "ESZ3", price: 888);
        string correction = Path.Combine(folder.FullName, "late.dbn.zst");
        ulong start = HistoryProjection.Nanos(new DateTimeOffset(later.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
        ulong exchange = HistoryProjection.Nanos(new DateTimeOffset(Monday.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero));
        using var file = new SyntheticMboFile(start, true, start + HistoryProjection.Day, "ESZ3");
        file.Row('T', price: 99, size: 2, eventTime: exchange, receiveTime: start + 1);
        File.WriteAllBytes(correction, file.Compress());
        var library = History;
        library.AddFolder(folder.FullName, Stop);
        log.Clear();
        var calendar = Assert.Single(library.RecordingCalendars(Stop));
        var dates = new RecordingDates(Monday, later);
        var choices = new Dictionary<DateOnly, string>();
        var pending = calendar.Preview(dates, 2023, choices);
        Assert.Equal(later, Assert.Single(pending.Conflicts));
        Assert.Null(pending.Selection);
        choices[later] = correction;
        var preview = calendar.Preview(dates, 2023, choices);
        Assert.True(preview.PossibleReuse);
        Assert.Equal([original, correction], preview.Selection!.Files.Select(f => f.Header.Path));
        Assert.Empty(log);
        var chart = library.ReadChartHistory(calendar.Contract, preview.Selection.Files, Stop, calendarYear: 2023);
        Assert.Equal([100m, 99m], chart.Views[ChartTimeframe.M15].Where(b => b.Values != null).Select(b => b.Values!.Open));
        Assert.DoesNotContain(log, p => p.Path == nextContract);
    }

    [Theory]
    [InlineData(0, -1, 2026, true)]   // A valid late print for the expiring contract.
    [InlineData(0, 0, 2026, false)]   // Expiration is exclusive.
    [InlineData(0, 0, 2036, true)]    // The prior lifetime has ended.
    [InlineData(-1, 0, 2036, false)]  // Quiet coverage already began in the prior lifetime.
    public void CalendarChecksTheExchangeBoundaryEvenWhenLoadingVerifiedFilesDirectly(
        int headerOffset, int eventOffset, int year, bool accepted)
    {
        ulong start = HistoryProjection.Nanos(new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero));
        long expiry = (long)(start + (14 * 60 + 30) * HistoryProjection.Minute);
        using var file = new SyntheticMboFile((ulong)(expiry + headerOffset), true, start + HistoryProjection.Day, "ESZ6");
        file.Row('T', price: 99, size: 2, eventTime: (ulong)(expiry + eventOffset), receiveTime: (ulong)expiry + 10);
        string path = Path.Combine(folder.FullName, "boundary.dbn.zst");
        File.WriteAllBytes(path, file.Compress());
        var header = History.RegisterFile(path, Stop);
        ChartHistory Load() => History.ReadChartHistory(Assert.Single(header.Contracts), [new(header)], Stop, calendarYear: year);
        void Check()
        {
            if (!accepted)
            {
                Assert.Contains("maturity", Assert.Throws<InvalidDataException>(Load).Message);
                return;
            }
            var history = Load();
            Assert.Equal(new DateOnly(year, 12, 1), history.Instrument.ContractMonth);
            Assert.Equal(99m, Assert.Single(history.Views[ChartTimeframe.M15], b => b.Values != null).Values!.Close);
        }
        Check();
        log.Clear();
        Check();
        Assert.DoesNotContain(log, p => p.Stage is "decode" or "verify" or "prepare");
    }

    [Theory]
    [InlineData(0, -1)]
    [InlineData(0, 5)]
    [InlineData(100, 5)]
    [InlineData(100, -1, true)]
    [InlineData(100, 0, true)]
    public void FullDayHeaderDoesNotExcludeLateLifetimeEvidence(int extension, int offset, bool fromEnd = false)
    {
        ulong start = HistoryProjection.Nanos(new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero));
        ulong expiry = start + (14 * 60 + 30) * HistoryProjection.Minute + (ulong)extension;
        ulong end = start + HistoryProjection.Day;
        using var file = new SyntheticMboFile(start, true, end, "ESZ6");
        file.Row('T', price: 99, size: 2, eventTime: expiry - 1, receiveTime: expiry + 10);
        var path = Path.Combine(folder.FullName, "full.dbn.zst");
        File.WriteAllBytes(path, file.Compress());
        var library = History;
        library.RegisterFile(path, Stop);
        string definition = Path.Combine(folder.FullName, "late.definition.dbn");
        ulong received = (ulong)((long)(fromEnd ? end : expiry) + offset);
        SyntheticDefinition.Write(definition, "ESZ6", 7, 2026, 12, received, 500_000_000, expiration: expiry);
        CalendarPreview Preview()
        {
            var calendar = Assert.Single(library.RecordingCalendars(Stop));
            return calendar.Preview(new(calendar.First, calendar.Last), null, new Dictionary<DateOnly, string>());
        }
        ChartHistory Open(CalendarSelection selection) => library.ReadChartHistory(selection.Contract,
            selection.Files, Stop, calendarYear: selection.Year);
        var first = Preview().Selection!;
        if (received == end)
        {
            // Without the 100 ns extension, this exchange event is too late.
            Assert.Contains("lifetime", Assert.Throws<InvalidDataException>(() => Open(first)).Message);
            Assert.Null(Preview().Selection);
            return;
        }
        var actual = Open(first);
        Assert.Equal(new DateOnly(2026, 12, 1), actual.Instrument.ContractMonth);
        Assert.Null(actual.Instrument.TickSize);
        log.Clear();
        var cached = Preview().Selection!;
        Assert.Equal(2026, cached.Year);
        Assert.Equal(actual.Instrument, Open(cached).Instrument);
        Assert.DoesNotContain(log, p => p.Stage is "decode" or "verify" or "prepare");

        // A fresh revision has only a header, but the definition is still cached.
        using var revised = new SyntheticMboFile(start, true, end, "ESZ6");
        revised.Row('T', price: 101, size: 2, eventTime: expiry - 1, receiveTime: expiry + 10);
        File.WriteAllBytes(path, revised.Compress());
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-2));
        Assert.Throws<InvalidDataException>(() => Open(cached));
        library.RegisterFile(path, Stop);
        var fresh = Preview();
        Assert.False(Assert.Single(fresh.Included).Inventory.CoverageChecked);
        Assert.Equal(actual.Instrument, Open(Assert.IsType<CalendarSelection>(fresh.Selection)).Instrument);
        cached = Preview().Selection!;
        log.Clear();
        SyntheticDefinition.Write(definition, "ESZ6", 7, 2026, 12, received, 500_000_000, expiration: expiry - 1);
        File.SetLastWriteTimeUtc(definition, DateTime.UtcNow.AddMinutes(-3));
        Assert.Throws<InvalidDataException>(() => Open(cached));
        Assert.Null(Preview().Selection);
        Assert.DoesNotContain(log, p => p.Stage is "decode" or "verify" or "prepare");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(60_000_000_000L)]
    public void RevisedHeaderCanAwaitExchangeActivityAfterActivation(long activationOffset)
    {
        ulong start = HistoryProjection.Nanos(new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero));
        ulong expiry = start + (14 * 60 + 30) * HistoryProjection.Minute + 100;
        ulong activation = (ulong)((long)start + activationOffset);
        var library = History;
        string path = Path.Combine(folder.FullName, "revised.dbn.zst");
        SyntheticDefinition.Write(Path.Combine(folder.FullName, "late.definition.dbn"), "ESZ6", 7,
            2026, 12, expiry + 5, 500_000_000, expiration: expiry, activation: activation);
        void Register(decimal price, ulong exchange)
        {
            using var file = new SyntheticMboFile(start, true, start + HistoryProjection.Day, "ESZ6");
            file.Row('T', price: price, size: 2, eventTime: exchange, receiveTime: expiry + 10);
            File.WriteAllBytes(path, file.Compress());
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-(int)price));
            library.RegisterFile(path, Stop);
        }
        CalendarPreview Preview()
        {
            var calendar = Assert.Single(library.RecordingCalendars(Stop));
            return calendar.Preview(new(calendar.First, calendar.Last), null, new Dictionary<DateOnly, string>());
        }
        ChartHistory Open(CalendarSelection selection) => library.ReadChartHistory(selection.Contract,
            selection.Files, Stop, calendarYear: selection.Year);
        Register(99, expiry - 1);
        Assert.Equal(2026, Open(Preview().Selection!).Instrument.ContractMonth!.Value.Year);
        var previous = Preview().Selection!;
        Register(101, expiry - 1);
        log.Clear();
        var fresh = Preview();
        Assert.False(Assert.Single(fresh.Included).Inventory.CoverageChecked);
        Assert.Empty(log);
        var selection = Assert.IsType<CalendarSelection>(fresh.Selection);
        Assert.Equal(activationOffset > 0, Assert.Single(selection.Files).Resolution!.Value.Provisional);
        var chart = Open(selection);
        Assert.Equal(2026, chart.Instrument.ContractMonth!.Value.Year);
        Assert.Null(chart.Instrument.TickSize);
        Assert.Equal(101m, Assert.Single(chart.Views[ChartTimeframe.M1], b => b.Values != null).Values!.Close);
        Assert.Throws<InvalidDataException>(() => Open(previous));
        Assert.Equal(chart.Instrument, Open(Preview().Selection!).Instrument);

        Register(102, activation - 1);
        Assert.Throws<InvalidDataException>(() => Open(Assert.IsType<CalendarSelection>(Preview().Selection)));
        Assert.Null(Preview().Selection);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    [InlineData(59_999_999_999L)]
    [InlineData(60_000_000_000L)]
    public void LateActivityIdentifiesTheSourceDefinedExpiryBeforeAndAfterCaching(long receiptOffset)
    {
        ulong start = HistoryProjection.Nanos(new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero));
        ulong expiry = start + (14 * 60 + 30) * HistoryProjection.Minute + 100;
        using var file = new SyntheticMboFile(expiry, true, expiry + HistoryProjection.Minute, "ESZ6");
        file.Row('T', price: 99, size: 2, eventTime: expiry - 1, receiveTime: expiry + 10);
        var path = Path.Combine(folder.FullName, "late.dbn.zst");
        File.WriteAllBytes(path, file.Compress());
        var library = History;
        library.RegisterFile(path, Stop);
        var definition = Path.Combine(folder.FullName, "old.definition.dbn");
        SyntheticDefinition.Write(definition, "ESZ6", 7, 2026, 12, (ulong)((long)expiry + receiptOffset),
            500_000_000, expiration: expiry);
        CalendarSelection Choose()
        {
            var calendar = Assert.Single(library.RecordingCalendars(Stop));
            return Assert.IsType<CalendarSelection>(calendar.Preview(new(calendar.First, calendar.Last),
                null, new Dictionary<DateOnly, string>()).Selection);
        }
        ChartHistory Open(CalendarSelection selection) => library.ReadChartHistory(selection.Contract,
            selection.Files, Stop, calendarYear: selection.Year);
        var provisional = Choose();
        Assert.Equal(2036, provisional.Year);
        bool beforeCutoff = receiptOffset < (long)HistoryProjection.Minute;
        var december = new DateOnly(beforeCutoff ? 2026 : 2036, 12, 1);
        var opened = Open(provisional);
        Assert.Equal(december, opened.Instrument.ContractMonth);
        if (beforeCutoff) Assert.Null(opened.Instrument.TickSize);
        log.Clear();
        var verified = Choose();
        Assert.Equal(december.Year, verified.Year);
        Assert.Equal(december, Open(verified).Instrument.ContractMonth);
        Assert.DoesNotContain(log, p => p.Stage is "decode" or "verify" or "prepare");

        if (!beforeCutoff) return;
        SyntheticDefinition.Write(definition, "ESZ6", 7, 2036, 12, start - 1, 250_000_000);
        File.SetLastWriteTimeUtc(definition, DateTime.UtcNow.AddMinutes(-4));
        Assert.Contains("maturity", Assert.Throws<InvalidDataException>(() => Open(verified)).Message);
        Assert.Equal(2036, Choose().Year);
    }

    [Theory]
    [InlineData(-500)]
    [InlineData(0)]
    [InlineData(5)]
    public void OnlyReceiveWindowTicksApplyToLateActivity(int amendment)
    {
        ulong start = HistoryProjection.Nanos(new DateTimeOffset(2026, 10, 30, 0, 0, 10, TimeSpan.Zero));
        using var file = new SyntheticMboFile(start, true, start + HistoryProjection.Minute, "ESZ6");
        file.Row('T', price: 99, size: 2, eventTime: start - 1000, receiveTime: start + 10);
        var path = Path.Combine(folder.FullName, "late.dbn.zst");
        File.WriteAllBytes(path, file.Compress());
        var library = History;
        library.RegisterFile(path, Stop);
        SyntheticDefinition.Write(Path.Combine(folder.FullName, "opening.definition.dbn"), "ESZ6", 7,
            2026, 12, start - 2000, 500_000_000);
        SyntheticDefinition.Write(Path.Combine(folder.FullName, "amended.definition.dbn"), "ESZ6", 7,
            2026, 12, (ulong)((long)start + amendment), 250_000_000, action: 'M');
        CalendarPreview Preview()
        {
            var calendar = Assert.Single(library.RecordingCalendars(Stop));
            return calendar.Preview(new(calendar.First, calendar.Last), null, new Dictionary<DateOnly, string>());
        }
        ChartHistory Open(CalendarSelection selection) => library.ReadChartHistory(selection.Contract,
            selection.Files, Stop, calendarYear: selection.Year);
        var provisional = Preview().Selection!;
        if (amendment > 0)
        {
            Assert.Contains("Conflicting tick", Assert.Throws<InvalidDataException>(() => Open(provisional)).Message);
            Assert.Null(Preview().Selection);
            return;
        }
        Assert.Equal(0.25m, Open(provisional).Instrument.TickSize);
        var verified = Preview().Selection!;
        Assert.Equal(2026, verified.Year);
        Assert.Equal(0.25m, Open(verified).Instrument.TickSize);
    }

    [Fact]
    public void ACheckedDayAnchorsTheExpiryWhenAnUncheckedDayJoinsTheSelection()
    {
        var day = new DateOnly(2026, 12, 18);
        ulong start = HistoryProjection.Nanos(new DateTimeOffset(2026, 12, 18, 15, 0, 0, TimeSpan.Zero));
        using var file = new SyntheticMboFile(start, true, start + HistoryProjection.Minute, "ESZ6");
        file.Row('T', price: 99, size: 2, eventTime: start, receiveTime: start);
        var path = Path.Combine(folder.FullName, "day.dbn.zst");
        File.WriteAllBytes(path, file.Compress());
        var library = History;
        library.RegisterFile(path, Stop);
        CalendarPreview Preview() => Assert.Single(library.RecordingCalendars(Stop)).Preview(
            new(day, day.AddDays(1)), null, new Dictionary<DateOnly, string>());
        ChartHistory Open(CalendarSelection selection) => library.ReadChartHistory(selection.Contract,
            selection.Files, Stop, calendarYear: selection.Year);
        Assert.Equal(2036, Open(Preview().Selection!).Instrument.ContractMonth!.Value.Year);
        library.RegisterFile(Write("next", day.AddDays(1), "ESZ6"), Stop);
        var mixed = Preview();
        Assert.Equal([true, false], mixed.Included.Select(s => s.Inventory.CoverageChecked));
        Assert.Equal(2036, mixed.Selection!.Year);
        SyntheticDefinition.Write(Path.Combine(folder.FullName, "extended.definition.dbn"), "ESZ6", 7,
            2026, 12, start - 1, 250_000_000, expiration: start + HistoryProjection.Day);
        Assert.Contains("maturity", Assert.Throws<InvalidDataException>(() => Open(mixed.Selection)).Message);
        Assert.Equal(2026, Preview().Selection!.Year);
    }

    [Fact]
    public void LateActivityCanConflictWithAnExplicitExpirationBeyondTheProductLimit()
    {
        ulong start = HistoryProjection.Nanos(new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero));
        ulong expiry = start + (14 * 60 + 30) * HistoryProjection.Minute + 100;
        using var file = new SyntheticMboFile(expiry, true, start + HistoryProjection.Day, "ESZ6");
        file.Row('T', price: 99, size: 2, eventTime: expiry - 1, receiveTime: expiry + 10);
        string path = Path.Combine(folder.FullName, "boundary.dbn.zst");
        File.WriteAllBytes(path, file.Compress());
        var header = History.RegisterFile(path, Stop);
        ChartHistory Load() => History.ReadChartHistory(Assert.Single(header.Contracts), [new(header)], Stop, calendarYear: 2036);
        Assert.Equal(2036, Load().Instrument.ContractMonth!.Value.Year);
        SyntheticDefinition.Write(Path.Combine(folder.FullName, "old.definition.dbn"), "ESZ6", 7,
            2026, 12, start - 1, 250_000_000, expiration: expiry);
        log.Clear();
        Assert.Contains("definitions conflict", Assert.Throws<InvalidDataException>(Load).Message);
        Assert.DoesNotContain(log, p => p.Stage is "decode" or "verify" or "prepare");
    }

    [Fact]
    public void ChangedOrMissingOriginalCannotUseAStaleChoiceOrSubstituteAPath()
    {
        string file = Write("start", Monday);
        var library = History;
        library.AddFolder(folder.FullName, Stop);
        RecordingCalendar Calendar() => Assert.Single(library.RecordingCalendars(Stop));
        CalendarPreview Preview() => Calendar().Preview(new(Monday, Monday), null, new Dictionary<DateOnly, string>());
        var selection = Preview().Selection!;
        Write("start", Monday, price: 199);
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-3));
        Assert.Null(Preview().Selection);
        library.RescanFolders(Stop);
        var rescanned = Assert.Single(Calendar().Days[Monday]);
        Assert.Equal(RecordingAvailability.Changed, rescanned.Inventory.Availability);
        Assert.True(rescanned.Available);
        Assert.Throws<InvalidDataException>(() => library.ReadChartHistory(selection.Contract, selection.Files, Stop));
        File.Delete(file);
        Assert.Equal(RecordingAvailability.Missing, Calendar().Days[Monday].Single().Inventory.Availability);
        Assert.Null(Preview().Selection);
    }

    [Fact]
    public void InaccessiblePathRemainsVisibleWithoutPreparingIt()
    {
        string file = Write("start", Monday);
        var library = History;
        library.AddFolder(folder.FullName, Stop);
        log.Clear();
        using var locked = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
        var calendar = Assert.Single(library.RecordingCalendars(Stop));
        var source = Assert.Single(calendar.Days[Monday]);
        Assert.False(source.Available);
        Assert.Equal(RecordingAvailability.Missing, source.Inventory.Availability);
        Assert.Null(calendar.Preview(new(Monday, Monday), null, new Dictionary<DateOnly, string>()).Selection);
        Assert.Empty(log);
    }

    [Fact]
    public void ConflictingIdsWithinOneHeaderAreNotSelectable()
    {
        Write("ambiguous", Monday, ambiguous: true);
        var library = History;
        library.AddFolder(folder.FullName, Stop);
        var calendars = library.RecordingCalendars(Stop);
        Assert.Equal(2, calendars.Count);
        Assert.All(calendars, calendar =>
        {
            Assert.True(Assert.Single(calendar.Days[Monday]).Ambiguous);
            Assert.Null(calendar.Preview(new(Monday, Monday), null, new Dictionary<DateOnly, string>()).Selection);
        });
    }

    public void Dispose() => folder.Delete(true);
}
