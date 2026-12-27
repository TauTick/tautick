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
    public void ReusedShortCodeRequiresACompatibleExplicitYearAndCannotJoinExpiries()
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
        var first = calendar.Preview(calendar.StartingPoints[0], 2023, choices);
        var second = calendar.Preview(calendar.StartingPoints[1], 2033, choices);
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
