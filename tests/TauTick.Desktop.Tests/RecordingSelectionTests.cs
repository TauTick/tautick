using System.Text.Json;
using Avalonia.Headless.XUnit;
using TauTick.Adapters.Databento;
using TauTick.Adapters.Databento.Tests;
using TauTick.Desktop.Workspace;
using TauTick.MarketData;

namespace TauTick.Desktop.Tests;

public sealed partial class RecordingSelectionTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2023, 11, 1, 0, 0, 0, TimeSpan.Zero);
    private const ulong Day = 86_400_000_000_000;
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();
    private readonly Picker picker = new();
    private string Cache => Path.Combine(folder.FullName, "cache");

    [AvaloniaFact]
    public async Task ReverseOrderMonthMatchesSharedHistoryAcrossMidnightAndRestoresWithoutReimport()
    {
        int[] offsets = [.. Enumerable.Range(0, 22).Except([8])];
        picker.Paths = offsets.Reverse().Select(i => Write(i)).ToArray();
        var chart = Chart();
        var restored = Chart();
        try
        {
            await chart.OpenInputAsync();
            Assert.Null(chart.Session.Error);
            Assert.Equal(ChartTimeframe.M5, chart.Source!.Timeframe);
            Assert.Equal(Start.Ticks, chart.VisibleTimeRange!.StartUtcTicks);
            Assert.Equal(Start.AddDays(22).Ticks, chart.VisibleTimeRange.EndUtcTicks);
            Assert.False(chart.CanPick);
            Assert.True(chart.CanChangeTimeframe);
            chart.RequestFootprints();
            Assert.Null(chart.Footprints);
            var input = chart.Session.InputReference!;
            Assert.True(input.IsValid);
            Assert.Equal(picker.Paths.Reverse(), input.Recordings!.Select(f => f.Path));
            Assert.False(input.MatchesContent(input.Recordings![0]));
            Assert.False((input with { Recordings = input.Recordings[..1] }).IsValid);
            var library = new LocalMarketData(Cache);
            var request = new HistoryRequest("ESZ3", Start, Start.AddDays(22), SourcePaths: picker.Paths);
            var writes = CacheStamps();
            Assert.Equal(offsets.Length, writes.Count);
            foreach (var timeframe in ChartTimeframes.Choices)
            {
                chart.SetTimeframe(timeframe);
                var intervals = chart.Source!.Intervals;
                var shared = await library.GetBarsAsync(request, timeframe.Width(), TestContext.Current.CancellationToken);
                Assert.True(shared.Source.CacheHit);
                Assert.Equal(shared.Rows.Where(i => i.StartUtc.Date != Start.AddDays(8).Date), intervals);
                Assert.DoesNotContain(intervals, i => i.StartUtc.Date == Start.AddDays(8).Date);
                Assert.Contains(intervals, i => i.IsKnownQuiet && i.Volume == 0);
                Assert.Equal(6L * offsets.Length, chart.Dataset!.Bars.Sum(b => b.Volume));
                Assert.Equal(900, chart.Dataset.Bars.Max(b => b.High));
                Assert.Equal(10, chart.Dataset.Bars.Min(b => b.Low));
            }
            chart.SetVisibleTimeRange(new(Start.AddDays(1).Ticks, Start.AddDays(3).Ticks));
            var state = JsonSerializer.Deserialize<ChartState>(JsonSerializer.Serialize(chart.Capture()))!;
            await restored.RestoreAsync(state);
            Assert.Null(restored.Session.Error);
            Assert.Equal(ChartTimeframe.H4, restored.Source!.Timeframe);
            Assert.Equal(chart.VisibleTimeRange, restored.VisibleTimeRange);
            Assert.Equal(chart.Source.Intervals, restored.Source.Intervals);
            restored.FitToData();
            Assert.Equal(chart.Extent, restored.VisibleTimeRange);
            Assert.Equal(writes, CacheStamps());
        }
        finally { chart.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task ChangedDayBlocksRestoreAndOnlyItsCacheIsRebuiltOnExplicitOpen()
    {
        picker.Paths = [Write(0), Write(2)];
        var chart = Chart();
        var restored = Chart();
        try
        {
            await chart.Session.OpenAsync();
            chart.SetTimeframe(ChartTimeframe.M1);
            var state = chart.Capture();
            var before = CacheStamps();
            Write(2, price: 250);
            await restored.RestoreAsync(state);
            Assert.Contains("day-2", restored.Session.Error);
            Assert.Null(restored.Dataset);
            Assert.Equal(state.Input, restored.Capture().Input);
            await chart.Session.OpenAsync();
            Assert.Null(chart.Session.Error);
            Assert.Equal(ChartTimeframe.M5, chart.Source!.Timeframe);
            Assert.Contains(chart.Dataset!.Bars, b => b.Open == 250);
            var after = CacheStamps();
            Assert.Equal(3, after.Count);
            Assert.All(before, pair => Assert.Equal(pair.Value, after[pair.Key]));
        }
        finally { chart.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task AmbiguousMaturitiesBlockReplacementAndRestoreEvenWhenDailyCachesMatch()
    {
        picker.Paths = [Write(0), Write(1)];
        var chart = Chart();
        var restored = Chart();
        try
        {
            await chart.OpenInputAsync();
            Assert.Null(chart.Session.Error);
            var original = Assert.IsType<WorkspaceSource>(chart.Source);
            Assert.Null(original.Instrument.ContractMonth);
            var saved = chart.Capture();

            var received = (ulong)Start.AddHours(-1).ToUnixTimeSeconds() * 1_000_000_000;
            foreach (ushort year in new ushort[] { 2023, 2033 })
                SyntheticDefinition.Write(Path.Combine(folder.FullName, $"{year}.definition.dbn"), "ESZ3", 7,
                    year, 12, received, 250_000_000);

            await chart.OpenInputAsync();
            Assert.Contains("maturity", chart.Session.Error);
            Assert.All(picker.Paths, path => Assert.Contains(Path.GetFileName(path), chart.Session.Error));
            Assert.Same(original, chart.Source);
            await restored.RestoreAsync(saved);
            Assert.Contains("maturity", restored.Session.Error);
            Assert.Null(restored.Source);
            Assert.Same(saved.Input, restored.Capture().Input);

            File.Delete(Path.Combine(folder.FullName, "2033.definition.dbn"));
            await chart.OpenInputAsync();
            Assert.Null(chart.Session.Error);
            Assert.Equal(new DateOnly(2023, 12, 1), chart.Source!.Instrument.ContractMonth);
        }
        finally { chart.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("ESZ6", null, 0, false)]
    [InlineData("ESZ6", null, 0, true)]
    [InlineData("ESZ2026", null, 0, false)]
    [InlineData("ESZ6", -1, 0, false)]
    [InlineData("ESZ6", 1, 0, false)]
    [InlineData("ESZ6", -1, -60, true)]
    [InlineData("ESZ2026", -1, 60, false)]
    public async Task ExpiryDayUsesSelectedExchangeActivityThroughTheCutoffOnColdAndWarmOpen(
        string symbol, int? definitionOffsetNs, int expiryShiftSeconds, bool channelGap)
    {
        var expiry = new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero);
        ulong start = (ulong)expiry.ToUnixTimeSeconds() * 1_000_000_000;
        // Default 09:30 New York, 14:30 UTC. Explicit source expiration can differ.
        ulong cutoff = start + (ulong)(52_200 + expiryShiftSeconds) * 1_000_000_000;
        if (definitionOffsetNs is { } offset)
            SyntheticDefinition.Write(Path.Combine(folder.FullName, "ES.definition.dbn"), symbol, 7, 2026, 12,
                (ulong)((long)(start - Day) + offset), 250_000_000, expiration: cutoff);
        string path = Path.Combine(folder.FullName, "expiry.dbn.zst");
        picker.Paths = [path, Write((expiry - Start).Days - 1, symbol)];
        void WriteExpiry(ulong time)
        {
            using var file = new SyntheticMboFile(start, end: start + Day, symbol: symbol);
            file.Row('T', price: 101, size: 1, eventTime: time - 10, receiveTime: time + 50);
            if (channelGap)
                file.Row('N', instrument: 8, flags: SyntheticMboFile.Gap | SyntheticMboFile.Last,
                    eventTime: cutoff + 5, receiveTime: time + 80);
            file.Row('T', price: 102, size: 1, eventTime: time, receiveTime: time + 100);
            // Neither the receive index nor another instrument's later trades determine expiry.
            file.Row('T', price: 103, size: 3, instrument: 8, eventTime: start + Day - 1, receiveTime: start + Day - 1);
            File.WriteAllBytes(path, file.Compress());
        }

        var chart = Chart();
        try
        {
            WriteExpiry(cutoff - 1);
            await chart.OpenInputAsync();
            Assert.Null(chart.Session.Error);
            var before = CacheStamps();
            await chart.OpenInputAsync();
            Assert.Null(chart.Session.Error);
            Assert.Equal(before, CacheStamps());
            var accepted = Assert.IsType<WorkspaceSource>(chart.Source);
            Assert.Equal(8, chart.Dataset!.Bars.Sum(b => b.Volume));
            if (definitionOffsetNs.HasValue)
            {
                Assert.Equal(new DateOnly(2026, 12, 1), accepted.Instrument.ContractMonth);
                Assert.Null(accepted.Instrument.TickSize);
                Assert.Null(chart.Dataset.Instrument.TickSize);
            }
            foreach (ulong time in new[] { cutoff, cutoff + 1, start + 72_000_000_000_000 })
            {
                WriteExpiry(time);
                await chart.OpenInputAsync();
                Assert.Contains("maturity", chart.Session.Error);
                Assert.Contains("expiry.dbn.zst", chart.Session.Error);
                var writes = CacheStamps();
                await chart.OpenInputAsync();
                Assert.Contains("maturity", chart.Session.Error);
                Assert.Equal(writes, CacheStamps());
                Assert.Same(accepted, chart.Source);
            }
        }
        finally { chart.Close(); }
    }

    [AvaloniaFact]
    public async Task SameFilenameInDifferentDirectoriesIdentifiesTheDamagedInput()
    {
        string CopyInto(string directory, string source)
        {
            string path = Path.Combine(folder.CreateSubdirectory(directory).FullName, "daily.dbn.zst");
            File.Copy(source, path);
            return path;
        }
        picker.Paths = [CopyInto("valid", Write(0)), CopyInto("damaged", Write(1, partial: true))];
        var chart = Chart();
        try
        {
            await chart.OpenInputAsync();
            Assert.Contains(Path.Combine("damaged", "daily.dbn.zst"), chart.Session.Error);
            Assert.DoesNotContain(Path.Combine("valid", "daily.dbn.zst"), chart.Session.Error);
            Assert.Null(chart.Source);
        }
        finally { chart.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("ESZ6")]
    [InlineData("ESZ2026")]
    public async Task ExpirationAndItsAmendmentsApplyAcrossDirectoriesOnOpenAndRestore(string symbol)
    {
        var expiry = new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero);
        ulong start = (ulong)expiry.ToUnixTimeSeconds() * 1_000_000_000;
        ulong received = start - Day - 100;
        ulong early = start + 52_140_000_000_000; // 14:29 UTC
        ulong late = start + 52_200_000_000_000;
        string previous = folder.CreateSubdirectory("previous").FullName;
        string current = folder.CreateSubdirectory("current").FullName;
        string first = Path.Combine(previous, "daily.dbn.zst");
        string second = Path.Combine(current, "daily.dbn.zst");
        File.Copy(Write((expiry - Start).Days - 1, symbol), first);
        picker.Paths = [second, first];
        void Definition(string directory, ulong timestamp, ulong expiration, char action = 'A') =>
            SyntheticDefinition.Write(Path.Combine(directory, "ES.definition.dbn"), symbol, 7,
                2026, 12, timestamp, 250_000_000, expiration: expiration, action: action);
        void LastTrade(ulong time)
        {
            using var file = new SyntheticMboFile(start, singleContract: true, end: start + Day, symbol: symbol);
            file.Row('T', price: 102, size: 2, eventTime: time, receiveTime: time + 100);
            File.WriteAllBytes(second, file.Compress());
        }

        Definition(previous, received, early);
        Definition(current, received, late);
        var chart = Chart();
        var restored = Chart();
        try
        {
            LastTrade(early - 1);
            await chart.OpenInputAsync();
            Assert.Null(chart.Session.Error);
            var original = Assert.IsType<WorkspaceSource>(chart.Source);
            Assert.Equal(new DateOnly(2026, 12, 1), original.Instrument.ContractMonth);

            LastTrade(early);
            await chart.OpenInputAsync();
            Assert.Contains("maturity", chart.Session.Error);
            Assert.Contains(Path.Combine("current", "daily.dbn.zst"), chart.Session.Error);
            var writes = CacheStamps();
            await chart.OpenInputAsync();
            Assert.Contains("maturity", chart.Session.Error);
            Assert.Same(original, chart.Source);
            Assert.Equal(writes, CacheStamps());

            // A later amendment supersedes the older expiration, regardless of folder order.
            Definition(current, received, early);
            Definition(previous, start + 1, late, 'M');
            await chart.OpenInputAsync();
            Assert.Null(chart.Session.Error);
            var saved = chart.Capture();
            Assert.Equal(8, chart.Dataset!.Bars.Sum(b => b.Volume));

            // Daily bytes are unchanged. Restore must recheck the definitions in both folders.
            Definition(current, received, late);
            Definition(previous, received, early);
            await restored.RestoreAsync(saved);
            Assert.Contains("maturity", restored.Session.Error);
            Assert.Contains(Path.Combine("current", "daily.dbn.zst"), restored.Session.Error);
            Assert.Null(restored.Source);
            Assert.Same(saved.Input, restored.Capture().Input);
            Assert.Equal(writes, CacheStamps());
        }
        finally { chart.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("ESZ6", false)]
    [InlineData("ESZ2026", false)]
    [InlineData("ESZ2026", true)]
    public async Task SimultaneousTickConflictsAcrossFoldersBlockColdWarmAndRestoredCharts(string symbol, bool malformedMonth)
    {
        var date = new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero);
        ulong start = (ulong)date.ToUnixTimeSeconds() * 1_000_000_000;
        string CopyDay(string directory, int offset)
        {
            string path = Path.Combine(folder.CreateSubdirectory(directory).FullName, "daily.dbn.zst");
            File.Copy(Write((date - Start).Days + offset, symbol), path);
            return path;
        }
        string a = CopyDay("first", 0);
        string b = CopyDay("second", 1);
        void Define(string file, long tick, ulong received) =>
            SyntheticDefinition.Write(Path.Combine(Path.GetDirectoryName(file)!, "ES.definition.dbn"),
                symbol, 7, 2026, 12, received, tick, expiration: start + 2 * Day + 52_200_000_000_000);
        void AssertConflict(ChartDocument target)
        {
            Assert.Contains("tick", target.Session.Error);
            Assert.Contains(Path.Combine("first", "daily.dbn.zst"), target.Session.Error);
            Assert.Contains(Path.Combine("second", "daily.dbn.zst"), target.Session.Error);
        }

        Define(a, 250_000_000, start - 10);
        Define(b, 500_000_000, start - 10);
        if (malformedMonth)
            SyntheticDefinition.Write(Path.Combine(Path.GetDirectoryName(a)!, "bad.definition.dbn"),
                symbol, 7, 2026, 11, start - 10, 250_000_000, expiration: start + 2 * Day + 52_200_000_000_000);
        picker.Paths = [b, a];
        var chart = Chart();
        var restored = Chart();
        try
        {
            await chart.OpenInputAsync();
            AssertConflict(chart);
            Assert.Null(chart.Source);
            var writes = CacheStamps();
            Assert.Equal(2, writes.Count);
            picker.Paths = [a, b];
            await chart.OpenInputAsync();
            AssertConflict(chart);

            // A newer definition before the opening supersedes the older one.
            Define(b, 500_000_000, start - 1);
            await chart.OpenInputAsync();
            Assert.Null(chart.Session.Error);
            var previous = Assert.IsType<WorkspaceSource>(chart.Source);
            Assert.Equal(malformedMonth ? null : 0.50m, previous.Instrument.TickSize);
            var saved = chart.Capture();
            Define(b, 500_000_000, start - 10);
            await chart.OpenInputAsync();
            AssertConflict(chart);
            Assert.Same(previous, chart.Source);
            await restored.RestoreAsync(saved);
            AssertConflict(restored);
            Assert.Null(restored.Source);
            Assert.Same(saved.Input, restored.Capture().Input);

            // An unavailable increment cannot certify a tick or contradict a known one.
            Define(b, 0, start - 10);
            await chart.OpenInputAsync();
            Assert.Null(chart.Session.Error);
            Assert.Null(chart.Source!.Instrument.TickSize);
            Assert.Equal(writes, CacheStamps());
        }
        finally { chart.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("ESZ6", true, false)]
    [InlineData("ESZ6", false, true)]
    [InlineData("ESZ6", true, true)]
    [InlineData("ESZ2026", true, false)]
    [InlineData("ESZ2026", false, true)]
    [InlineData("ESZ2026", true, true)]
    public async Task PartialDefinitionWindowsStillContributeKnownTicksAcrossDays(
        string symbol, bool lateOpening, bool earlyExpiry)
    {
        var date = new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero);
        ulong start = (ulong)date.ToUnixTimeSeconds() * 1_000_000_000;
        ulong midnight = start + Day;
        var first = Write((date - Start).Days, symbol);
        var second = Path.Combine(folder.FullName, "second.dbn.zst");
        using (var file = new SyntheticMboFile(midnight, true, midnight + Day, symbol))
        {
            file.Row('T', price: 105, size: 2, eventTime: midnight + 100, receiveTime: midnight + 200);
            File.WriteAllBytes(second, file.Compress());
        }
        SyntheticDefinition.Write(Path.Combine(folder.FullName, "initial.definition.dbn"), symbol, 7,
            2026, 12, lateOpening ? start + 1 : start - 1, 250_000_000);
        void Amend(long tick) =>
            SyntheticDefinition.Write(Path.Combine(folder.FullName, "amended.definition.dbn"), symbol, 7,
                2026, 12, midnight, tick, expiration: earlyExpiry ? midnight + Day / 2 : midnight + Day, action: 'M');
        void AssertConflict(ChartDocument target)
        {
            Assert.Contains("tick", target.Session.Error);
            Assert.Contains(Path.GetFileName(first), target.Session.Error);
            Assert.Contains(Path.GetFileName(second), target.Session.Error);
        }
        picker.Paths = [second, first];
        var chart = Chart();
        var restored = Chart();
        try
        {
            Amend(500_000_000);
            await chart.OpenInputAsync();
            AssertConflict(chart);
            Assert.Null(chart.Source);
            var writes = CacheStamps();
            Assert.Equal(2, writes.Count);
            await chart.OpenInputAsync();
            AssertConflict(chart);

            Amend(250_000_000);
            await chart.OpenInputAsync();
            Assert.Null(chart.Session.Error);
            Assert.Null(chart.Source!.Instrument.TickSize);
            var saved = chart.Capture();
            Amend(500_000_000);
            await restored.RestoreAsync(saved);
            AssertConflict(restored);
            Assert.Null(restored.Source);
            Assert.Same(saved.Input, restored.Capture().Input);
            Assert.Equal(writes, CacheStamps());
        }
        finally { chart.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task UnknownOpeningTickDoesNotHideConflictingKnownTicksOnLaterDays()
    {
        ulong start = (ulong)Start.ToUnixTimeSeconds() * 1_000_000_000;
        var first = Write(0);
        var second = Write(1);
        var third = Write(2);
        SyntheticDefinition.Write(Path.Combine(folder.FullName, "first.definition.dbn"), "ESZ3", 7,
            2023, 12, start + 1, 250_000_000);
        SyntheticDefinition.Write(Path.Combine(folder.FullName, "next.definition.dbn"), "ESZ3", 7,
            2023, 12, start + 2 * Day, 500_000_000, action: 'M');
        var chart = Chart();
        try
        {
            picker.Paths = [first, second];
            await chart.OpenInputAsync();
            Assert.Null(chart.Session.Error);
            var original = Assert.IsType<WorkspaceSource>(chart.Source);
            Assert.Null(original.Instrument.TickSize);
            picker.Paths = [third, first, second];
            await chart.OpenInputAsync();
            Assert.Contains("tick", chart.Session.Error);
            Assert.Contains(Path.GetFileName(second), chart.Session.Error);
            Assert.Contains(Path.GetFileName(third), chart.Session.Error);
            Assert.Same(original, chart.Source);
        }
        finally { chart.Close(); }
    }

    [AvaloniaFact]
    public async Task InvalidHeaderMissingMappingAndTruncatedBodyAreAllReportedBeforeReplacement()
    {
        picker.Paths = [Write(0), Write(1)];
        var chart = Chart();
        try
        {
            await chart.OpenInputAsync();
            var original = Assert.IsType<WorkspaceSource>(chart.Source);
            var badHeader = Path.Combine(folder.FullName, "header.dbn.zst");
            File.WriteAllBytes(badHeader, [0x28, 0xb5]);
            picker.Paths = [badHeader, Write(2, partial: true), Write(3, symbol: "SYN"), Write(1),
                Write(4, symbol: "   "), Write(5, symbol: "")];
            await chart.OpenInputAsync();
            var error = Assert.IsType<string>(chart.Session.Error);
            Assert.Contains("header.dbn.zst", error);
            Assert.Contains("day-2.dbn.zst", error);
            Assert.Contains("Truncated MBO record", error);
            Assert.Contains("day-3.dbn.zst", error);
            Assert.Contains("day-4.dbn.zst: Invalid mapped raw symbol", error);
            Assert.Contains("day-5.dbn.zst: Invalid mapped raw symbol", error);
            Assert.DoesNotContain("day-1.dbn.zst", error);
            Assert.Same(original, chart.Source);

            picker.Paths = [.. picker.Paths, Write(3653)];
            await chart.OpenInputAsync();
            Assert.Contains("header.dbn.zst", chart.Session.Error);
            Assert.Contains("Truncated MBO record", chart.Session.Error);
            Assert.Contains("maturity", chart.Session.Error);
            Assert.Contains("day-3653.dbn.zst", chart.Session.Error);
            Assert.Same(original, chart.Source);
        }
        finally { chart.Close(); }
    }

    [AvaloniaFact]
    public async Task TruncatedRecordingsAreReportedTogetherInUtcOrder()
    {
        picker.Paths = [Write(2, partial: true), Write(1), Write(0, partial: true)];
        var chart = Chart();
        try
        {
            await chart.OpenInputAsync();
            var errors = Assert.IsType<string>(chart.Session.Error).Split('\n');
            Assert.Collection(errors,
                first => Assert.StartsWith(picker.Paths[2], first),
                last => Assert.StartsWith(picker.Paths[0], last));
            Assert.Null(chart.Source);
            Assert.Null(chart.Session.InputReference);
        }
        finally { chart.Close(); }
    }

    [AvaloniaFact]
    public async Task InvalidSelectionsAndCancellationRetainTheAcceptedChart()
    {
        var a = Write(0);
        var b = Write(1);
        picker.Paths = [a, b];
        var chart = Chart();
        try
        {
            await chart.Session.OpenAsync();
            var first = chart.Source;
            Assert.NotNull(first);
            var reference = chart.Session.InputReference;
            async Task Reject(string path)
            {
                picker.Paths = [a, path];
                await chart.OpenInputAsync();
                Assert.Contains(Path.GetFileName(path), chart.Session.Error);
                Assert.Same(first, chart.Source);
                Assert.Same(reference, chart.Session.InputReference);
            }
            await Reject(a);
            var copy = Path.Combine(folder.FullName, "overlap.dbn.zst");
            File.Copy(a, copy);
            await Reject(copy);
            await Reject(Path.Combine(folder.FullName, "missing.dbn.zst"));
            await Reject(Path.Combine(folder.FullName, "minute.csv"));
            await Reject(Write(2, symbol: "SYN"));
            await Reject(Write(3, partial: true));
            await Reject(Write(3653)); // Same abbreviated symbol and ID a decade later.
            Assert.Contains("maturity", chart.Session.Error);
            await Reject(Write(4, empty: true));
            Assert.Contains("No completed events", chart.Session.Error);
            picker.Paths = Enumerable.Range(4, 20).Select(i => Write(i)).ToArray();
            bool cancelled = false;
            chart.Session.Changed += () =>
            {
                if (!cancelled && chart.Session.CanCancel && chart.Session.Status.StartsWith("Processed ", StringComparison.Ordinal))
                {
                    cancelled = true;
                    chart.Session.CancelImport();
                }
            };
            await chart.OpenInputAsync();
            Assert.True(cancelled);
            Assert.Null(chart.Session.Error);
            Assert.Same(first, chart.Source);
            Assert.Same(reference, chart.Session.InputReference);
            Assert.False(chart.Session.IsBusy);
        }
        finally { chart.Close(); }
    }

    [AvaloniaFact]
    public async Task ConcurrentRestoresLimitHeaderInspectionAndCancelQueuedReaders()
    {
        picker.Paths = [Write(0), Write(1)];
        var chart = Chart();
        ChartState saved;
        try
        {
            await chart.OpenInputAsync();
            saved = chart.Capture();
            Assert.NotNull(saved.Input);
        }
        finally { chart.Close(); }

        var token = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(15);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var queued = CancellationTokenSource.CreateLinkedTokenSource(token);
        int inspecting = 0;
        var hold = new HeaderProgress(() =>
        {
            if (Interlocked.Increment(ref inspecting) == 4) entered.TrySetResult();
            if (!release.Wait(timeout, token)) throw new TimeoutException("Header readers were not released.");
        });
        Task Restore(IProgress<string> progress, CancellationToken stop) =>
            RecordingSelection.LoadAsync(picker.Paths, saved.Input, saved.InputContractYear,
                _ => throw new InvalidOperationException("Unexpected contract prompt."), progress, stop, new(Cache));

        // Hold four restores synchronously at the start of header inspection. The other
        // four must be cancellable before they inspect a file or wait for a daily worker.
        var active = Enumerable.Range(0, 4).Select(_ => Task.Run(() => Restore(hold, token), token)).ToArray();
        try
        {
            await entered.Task.WaitAsync(timeout, token);
            var observe = new HeaderProgress(() => Interlocked.Increment(ref inspecting));
            var waiting = Enumerable.Range(0, 4).Select(_ => Restore(observe, queued.Token)).ToArray();
            await queued.CancelAsync();
            foreach (var task in waiting)
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(timeout, token));
            Assert.Equal(4, inspecting);
        }
        finally
        {
            release.Set();
            await Task.WhenAll(active).WaitAsync(timeout, token);
        }
    }

    private sealed class HeaderProgress(Action checking) : IProgress<string>
    {
        public void Report(string value)
        {
            if (value.StartsWith("Checking ", StringComparison.Ordinal)) checking();
        }
    }

    [AvaloniaFact]
    public async Task OpenContractPromptsLeaveReadersAvailableForRestore()
    {
        picker.Paths = [Write(0), Write(1)];
        var chart = Chart();
        var restored = Chart();
        var prompts = new Picker { Paths = [Write(2, multiple: true), Write(3, multiple: true)] };
        var answer = new TaskCompletionSource<RecordedContract?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int count = 0;
        var sessions = Enumerable.Range(0, 4).Select(_ => new CsvViewerSession(prompts, () => null, (_, _) =>
        {
            if (++count == 4) entered.SetResult();
            return answer.Task;
        }, new(Cache))).ToArray();
        var timeout = TimeSpan.FromSeconds(15);
        var token = TestContext.Current.CancellationToken;
        Task[] opening = [];
        try
        {
            await chart.OpenInputAsync();
            opening = sessions.Select(session => session.OpenAsync()).ToArray();
            await entered.Task.WaitAsync(timeout, token);
            await restored.RestoreAsync(chart.Capture()).WaitAsync(timeout, token);
            Assert.NotNull(restored.Source);
            Assert.Null(restored.Session.Error);
        }
        finally
        {
            answer.TrySetResult(null);
            await Task.WhenAll(opening).WaitAsync(timeout, token);
            foreach (var session in sessions) session.Close();
            chart.Close();
            restored.Close();
        }
    }

    [AvaloniaFact]
    public async Task ChooseOnceAndIdentifyTheFileMissingThatExactMapping()
    {
        var a = Write(0, multiple: true);
        var b = Write(1, multiple: true);
        int prompts = 0;
        var session = new CsvViewerSession(picker, () => null, (choices, _) =>
        {
            prompts++;
            return Task.FromResult<RecordedContract?>(choices.Single(c => c.Symbol == "ESZ3"));
        }, new(Cache));
        try
        {
            picker.Paths = [a, b];
            await session.OpenAsync();
            Assert.Null(session.Error);
            Assert.Equal(1, prompts);
            Assert.Equal("ESZ3", session.Dataset!.Instrument.Symbol);
            var accepted = session.Source;
            picker.Paths = [a, Write(2, symbol: "ESH4")];
            await session.OpenAsync();
            Assert.Contains("day-2", session.Error);
            Assert.Contains("ESZ3", session.Error);
            Assert.Same(accepted, session.Source);
        }
        finally { session.Close(); }
    }

    [AvaloniaFact]
    public async Task OnlyTheAcceptedChartKeepsItsCacheLeaseUntilReplacementOrClose()
    {
        var first = Write(0);
        var second = Write(1);
        var chart = Chart();
        var library = new LocalMarketData(Cache);
        var stop = TestContext.Current.CancellationToken;
        try
        {
            picker.Paths = [first];
            await chart.OpenInputAsync();
            Assert.Null(chart.Session.Error);
            var preview = library.PreviewCache(cancellation: stop);
            Assert.NotEmpty(preview.Items);
            Assert.All(preview.Items, i => Assert.Contains("Active", i.Protection));
            Assert.All(library.ManageCache(preview, CacheAction.Clear, stop), r => Assert.Equal(CacheOutcome.Skipped, r.Outcome));
            picker.Paths = [Write(2, partial: true)];
            await chart.OpenInputAsync();
            Assert.NotNull(chart.Session.Error);
            Assert.Equal(0, library.PreviewCache(recordings: [first], cancellation: stop).ReclaimableBytes);
            picker.Paths = [second];
            await chart.OpenInputAsync();
            Assert.Null(chart.Session.Error);
            Assert.True(library.PreviewCache(recordings: [first], cancellation: stop).ReclaimableBytes > 0);
            Assert.Equal(0, library.PreviewCache(recordings: [second], cancellation: stop).ReclaimableBytes);
        }
        finally { chart.Close(); }
        Assert.All(library.PreviewCache(cancellation: stop).Items, i => Assert.True(i.CanClear));
    }

    private ChartDocument Chart() => new(Guid.NewGuid(), picker: picker, historyCache: new(Cache));
    private Dictionary<string, DateTime> CacheStamps() =>
        Directory.GetFiles(Cache, "*.m1.bin").ToDictionary(p => p, File.GetLastWriteTimeUtc);

    private string Write(int offset, string symbol = "ESZ3", decimal price = 100, bool partial = false, bool multiple = false, bool empty = false)
    {
        ulong start = (ulong)Start.AddDays(offset).ToUnixTimeSeconds() * 1_000_000_000;
        using var file = new SyntheticMboFile(start, !multiple, start + Day, symbol, "ESH4");
        if (!empty)
        {
            file.Row('T', price: price, size: 2, eventTime: start, receiveTime: start);
            file.Row('T', price: offset == 5 ? 900 : 101, size: 3, eventTime: start, receiveTime: start);
            file.Row('T', price: offset == 6 ? 10 : 99, size: 1, eventTime: start + Day - 1, receiveTime: start + Day - 1);
        }
        var path = Path.Combine(folder.FullName, $"day-{offset}.dbn.zst");
        File.WriteAllBytes(path, file.Compress(partial));
        return path;
    }

    private sealed class Picker : ICsvFilePicker
    {
        public string[] Paths { get; set; } = [];
        public Task<CsvFile?> PickAsync() => Task.FromResult<CsvFile?>(CsvFile.Recordings(Paths));
    }

    public void Dispose() => folder.Delete(true);
}
