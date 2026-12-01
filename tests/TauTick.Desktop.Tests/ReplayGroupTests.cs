using Avalonia.Headless.XUnit;
using TauTick.Adapters.Databento.Tests;
using TauTick.Adapters.Databento;
using TauTick.Desktop.Workspace;
using TauTick.MarketData;

namespace TauTick.Desktop.Tests;

public sealed class ReplayGroupTests
{
    private static readonly DateTimeOffset Start = new(2023, 11, 14, 12, 0, 0, TimeSpan.Zero);
    private const ulong Second = 1_000_000_000;

    [AvaloniaFact]
    public async Task SharedViewsStepSeekLeaveTransferAndRestoreExactTiedBoundary()
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        var first = workspace.InitialChart;
        var second = workspace.AddChart(picker: new Picker(fixture.Copy));
        var third = workspace.AddChart(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            foreach (var chart in new[] { first, second, third }) await chart.Session.OpenAsync();
            first.SetTimeframe(ChartTimeframe.H1); third.SetTimeframe(ChartTimeframe.M1);
            first.BeginPick(RangePick.First); first.Pick(first.Dataset!.Bars[0]);
            first.CreateReplayGroup();
            var owner = Assert.Single(workspace.ReplayGroups);
            second.JoinReplayGroup(owner); third.JoinReplayGroup(owner);
            Assert.Equal(3, owner.Members.Count);
            Assert.True(await owner.Prepare(false, Start, 0));
            using var referenceStream = File.OpenRead(fixture.Path);
            using var reference = new MarketDataSession(new DatabentoMboReader(referenceStream, "ESZ2023", instrumentId: 7));
            foreach (var record in new long[] { 1, 4, 5 })
            {
                first.StepReplay();
                await Until(() => first.Frame?.Cursor?.Record == record);
                Assert.Equal(first.Frame!.Cursor, second.Frame!.Cursor);
                Assert.Equal(first.Frame.Cursor, third.Frame!.Cursor);
                Assert.Equal(PlaybackState.Paused, first.Frame.State);
                Assert.True(reference.Step());
                foreach (var member in owner.Members)
                {
                    var interval = member.Source!.Timeframe.Width();
                    var expected = reference.ReadTimeBars(interval, Start, Start + interval);
                    Assert.Equal(expected.Bars[0], member.Frame!.Intervals!.First(b => b.StartUtc == Start));
                    Assert.Equal(reference.ReadFootprint(interval, Start).Levels, member.Footprints!.At(Start).Rows);
                    Assert.Equal(reference.BestBid, member.Frame.Bid);
                }
            }
            Assert.Equal(6, first.Dataset!.Bars.Single().Volume);
            Assert.Equal(6, second.Dataset!.Bars.Single().Volume);
            Assert.Equal(6, third.Dataset!.Bars.Single().Volume);
            // Same timestamp, exact saved closing record distinguishes the next trade.
            var saved = workspace.Capture();
            await restored.RestoreAsync(saved);
            var restoredOwner = Assert.Single(restored.ReplayGroups);
            Assert.All(restoredOwner.Members, c => Assert.Equal(5, c.Frame!.Cursor!.Value.Record));
            Assert.All(restoredOwner.Members, c => Assert.Equal(PlaybackState.Paused, c.Frame!.State));
            first.StepReplay(); await Until(() => first.Frame?.Cursor?.Record == 6);
            Assert.Equal(10, first.Dataset.Bars.Single().Volume);
            await owner.Leave(third);
            Assert.Null(third.Replay!.GroupId);
            Assert.Equal(6, third.Frame!.Cursor!.Value.Record);
            Assert.Equal(PlaybackState.Paused, third.Frame.State);
            first.SeekReplay(Start.AddSeconds(20));
            await Until(() => first.Frame?.State == PlaybackState.Paused && first.Frame.Clock == Start.AddSeconds(20));
            Assert.Equal(7, first.Frame!.Cursor!.Value.Record);
            Assert.Equal(6, third.Frame.Cursor!.Value.Record);
            var window = workspace.NewWindow(show: false);
            workspace.MoveTab(workspace.Tabs.First(), window, 0);
            second.Close();
            first.StepReplay(); await Until(() => first.Frame?.Cursor?.Record == 8);
            Assert.Single(owner.Members);
            first.Close(); Assert.True(owner.IsDisposed);
        }
        finally { workspace.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task FailedAndSupersededPreparationRetainCoherentFramesAndRejectChangedBytes()
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        var chart = workspace.InitialChart;
        try
        {
            await chart.Session.OpenAsync();
            chart.BeginPick(RangePick.First); chart.Pick(chart.Dataset!.Bars[0]);
            chart.CreateReplayGroup();
            var owner = chart.Replay!;
            Assert.True(await owner.Prepare(false, Start, 5));
            var prior = chart.Frame!;
            var obsolete = owner.Prepare(false, Start.AddSeconds(30));
            var current = owner.Prepare(false, Start.AddSeconds(20));
            Assert.False(await obsolete); Assert.True(await current);
            Assert.Equal(Start.AddSeconds(20), chart.Frame!.Clock);
            await File.WriteAllTextAsync(fixture.Path, "changed bytes", TestContext.Current.CancellationToken);
            Assert.False(await owner.Prepare(false, Start));
            Assert.Equal(PlaybackState.Failed, chart.Frame!.State);
            Assert.Equal(7, chart.Frame.Cursor!.Value.Record);
            Assert.NotNull(chart.Frame.Error);
            Assert.Same(owner, chart.Replay);
        }
        finally { workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task TwoGroupsAndIndependentChartKeepSeparateClocksAndRejectIncompatibleMembership()
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        try
        {
            var first = workspace.InitialChart;
            var second = workspace.AddChart(picker: new Picker(fixture.Copy));
            var independent = workspace.AddChart(picker: new Picker(fixture.Path));
            var empty = workspace.AddChart();
            foreach (var chart in new[] { first, second, independent })
            {
                await chart.Session.OpenAsync();
                chart.BeginPick(RangePick.First); chart.Pick(chart.Dataset!.Bars[0]);
            }
            first.CreateReplayGroup(); second.CreateReplayGroup();
            Assert.Equal(2, workspace.ReplayGroups.Count);
            Assert.True(await first.Replay!.Prepare(false, Start, 5));
            Assert.True(await second.Replay!.Prepare(false, Start.AddSeconds(20)));
            empty.JoinReplayGroup(first.Replay);
            Assert.Null(empty.Replay); Assert.Contains("MBO", empty.Notice);
            Assert.Equal(5, first.Frame!.Cursor!.Value.Record);
            Assert.Equal(7, second.Frame!.Cursor!.Value.Record);
            Assert.Null(independent.Frame);
            second.JoinReplayGroup(first.Replay);
            Assert.Equal(5, second.Frame!.Cursor!.Value.Record);
            Assert.Single(workspace.ReplayGroups);
            first.Play();
            var before = first.Frame.Cursor;
            await first.Replay.Leave(second);
            Assert.Equal(PlaybackState.Playing, first.Frame!.State);
            Assert.Equal(PlaybackState.Paused, second.Frame!.State);
            Assert.Null(second.Replay!.GroupId);
            Assert.Null(independent.Frame);
            var pending = first.Replay.Prepare(false, Start.AddSeconds(30));
            first.Close();
            Assert.False(await pending);
        }
        finally { workspace.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedSeekCanRecoverPublicationThroughPlayOrStep(bool step)
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        try
        {
            var chart = workspace.InitialChart;
            await chart.Session.OpenAsync();
            chart.BeginPick(RangePick.First); chart.Pick(chart.Dataset!.Bars[0]); chart.CreateReplayGroup();
            var owner = chart.Replay!;
            Assert.True(await owner.Prepare(false, Start, 5));
            await File.WriteAllTextAsync(fixture.Path, "changed", TestContext.Current.CancellationToken);
            Assert.False(await owner.Prepare(false, Start.AddSeconds(5)));
            Assert.Equal(PlaybackState.Failed, chart.Frame!.State);
            if (step)
            {
                chart.StepReplay();
                await Until(() => chart.Frame?.Cursor?.Record == 6);
                Assert.Equal(PlaybackState.Paused, chart.Frame!.State);
            }
            else
            {
                chart.Play();
                var clock = chart.Frame!.Clock;
                await Until(() => chart.Frame!.Clock > clock);
                Assert.Equal(PlaybackState.Playing, chart.Frame!.State);
            }
        }
        finally { workspace.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("id")]
    [InlineData("symbol")]
    [InlineData("length")]
    public async Task ConflictingSavedGroupIdentityRemainsRecoverable(string field)
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var chart = workspace.InitialChart;
            await chart.Session.OpenAsync(); chart.CreateReplayGroup();
            var saved = workspace.Capture();
            var group = Assert.Single(saved.ReplayGroups!);
            var changed = group with { Input = field switch
            {
                "id" => group.Input with { InstrumentId = 987654 },
                "symbol" => group.Input with { Symbol = "NQZ2023" },
                _ => group.Input with { Length = group.Input.Length + 1 }
            } };
            await restored.RestoreAsync(saved with { ReplayGroups = [changed] });
            Assert.Empty(restored.ReplayGroups);
            Assert.Equal(changed, Assert.Single(restored.Capture().ReplayGroups!));
            var member = Assert.IsType<ChartDocument>(Assert.Single(restored.Charts));
            Assert.Equal(group.Id, member.UnresolvedGroup);
            Assert.Contains("unavailable", member.Notice);
        }
        finally { workspace.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task GroupCatalogNotifiesIndependentChartsAndDefaultNamesStayUnique()
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var first = workspace.InitialChart;
            var second = workspace.AddChart(picker: new Picker(fixture.Copy));
            var third = workspace.AddChart(picker: new Picker(fixture.Path));
            foreach (var chart in new[] { first, second, third }) await chart.Session.OpenAsync();
            int notifications = 0;
            third.Changed += () => notifications++;
            first.CreateReplayGroup(); second.CreateReplayGroup();
            notifications = 0;
            first.Close();
            Assert.True(notifications > 0);
            third.CreateReplayGroup();
            Assert.Equal(2, workspace.ReplayGroups.Select(g => g.Name).Distinct().Count());
            await third.Replay!.Leave(third);
            var saved = workspace.Capture();
            bool sawCatalog = false;
            restored.Changed += () =>
            {
                foreach (var doc in restored.Charts.OfType<ChartDocument>())
                    doc.Changed += () => { if (doc.Replay is null && restored.ReplayGroups.Count > 0) sawCatalog = true; };
            };
            await restored.RestoreAsync(saved);
            Assert.True(sawCatalog);
        }
        finally { workspace.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task AllTimeframesMatchSequentialReferenceThroughLateCorrectionsAndGaps()
    {
        using var fixture = new Fixture(extended: true);
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        try
        {
            var first = workspace.InitialChart;
            await first.Session.OpenAsync(); first.SetTimeframe(ChartTimeframe.H1);
            first.BeginPick(RangePick.First); first.Pick(first.Dataset!.Bars[0]); first.CreateReplayGroup();
            foreach (var tf in ChartTimeframes.Choices.Where(t => t != ChartTimeframe.H1))
            {
                var chart = workspace.AddChart(picker: new Picker(fixture.Path));
                await chart.Session.OpenAsync(); chart.SetTimeframe(tf); chart.JoinReplayGroup(first.Replay!);
            }
            var owner = first.Replay!;
            Assert.True(await owner.Prepare(false, Start, 0));
            using var stream = File.OpenRead(fixture.Path);
            using var reference = new MarketDataSession(new DatabentoMboReader(stream, "ESZ2023", instrumentId: 7));
            while (reference.Step())
            {
                first.StepReplay();
                await Until(() => first.Frame?.Cursor == reference.LastComplete);
                foreach (var member in owner.Members)
                {
                    var width = member.Source!.Timeframe.Width();
                    var end = Start + (width > TimeSpan.FromHours(1) ? width : TimeSpan.FromHours(1));
                    var expected = reference.ReadTimeBars(width, Start, end);
                    Assert.Equal(expected.Bars, member.Frame!.Intervals);
                    foreach (var bar in expected.Bars)
                        Assert.Equal(reference.ReadFootprint(width, bar.StartUtc).Levels, member.Footprints!.At(bar.StartUtc).Rows);
                }
            }
            var endFrames = owner.Members.ToDictionary(m => m.Id, m => m.Frame);
            Assert.True(await owner.Prepare(false, Start.AddSeconds(20)));
            Assert.True(await owner.Prepare(false, Start.AddSeconds(650)));
            foreach (var member in owner.Members)
                Assert.Equal(endFrames[member.Id]!.Intervals, member.Frame!.Intervals);
            Assert.Contains(first.Frame!.Intervals!, b => b.Coverage != TradeCoverageStatus.Complete);
        }
        finally { workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task CanceledAndFailedReplacementKeepGroupUntilSuccessfulAcceptance()
    {
        using var fixture = new Fixture();
        var picker = new MutablePicker { Path = fixture.Path };
        var workspace = new WorkspaceController(picker: picker);
        try
        {
            var first = workspace.InitialChart;
            var second = workspace.AddChart(picker: new Picker(fixture.Copy));
            await first.Session.OpenAsync(); await second.Session.OpenAsync();
            first.CreateReplayGroup(); second.JoinReplayGroup(first.Replay!);
            var owner = first.Replay; var accepted = first.Source;
            picker.Path = null;
            await first.Session.OpenAsync();
            Assert.Same(owner, first.Replay); Assert.Same(accepted, first.Source);
            picker.Path = fixture.Path;
            await File.WriteAllTextAsync(fixture.Path, "invalid", TestContext.Current.CancellationToken);
            await first.Session.OpenAsync();
            Assert.Same(owner, first.Replay); Assert.Same(accepted, first.Source);
            picker.Path = fixture.Copy;
            await first.Session.OpenAsync();
            Assert.Null(first.Replay); Assert.Same(owner, second.Replay);
            Assert.Single(owner!.Members);
        }
        finally { workspace.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SupersededLeaveCannotPublishItsReadyWorker(bool latestFails)
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        try
        {
            var chart = workspace.InitialChart;
            var remaining = workspace.AddChart(picker: new Picker(fixture.Copy));
            await chart.Session.OpenAsync(); await remaining.Session.OpenAsync();
            chart.BeginPick(RangePick.First); chart.Pick(chart.Dataset!.Bars[0]); chart.CreateReplayGroup();
            var owner = chart.Replay!;
            remaining.JoinReplayGroup(owner);
            Assert.True(await owner.Prepare(false, Start, 4));

            // Hold each UI continuation after its worker finishes preparation. This
            // reproduces a second Leave arriving before the first result is published.
            var firstContext = new DeferredContinuation();
            var first = firstContext.Start(() => owner.Leave(chart));
            var firstReady = await firstContext.Posted.WaitAsync(TimeSpan.FromSeconds(10));
            if (latestFails)
                await File.WriteAllTextAsync(fixture.Path, "changed bytes", TestContext.Current.CancellationToken);
            var secondContext = new DeferredContinuation();
            var second = secondContext.Start(() => owner.Leave(chart));
            firstReady.Callback(firstReady.State);
            var secondReady = await secondContext.Posted.WaitAsync(TimeSpan.FromSeconds(10));
            secondReady.Callback(secondReady.State);
            await Task.WhenAll(first, second);

            Assert.Same(owner, remaining.Replay);
            Assert.Equal(4, remaining.Frame!.Cursor!.Value.Record);
            if (latestFails)
            {
                Assert.Same(owner, chart.Replay);
                Assert.Contains("Could not prepare independent replay", chart.Notice);
                Assert.Equal(4, chart.Frame!.Cursor!.Value.Record);
            }
            else
            {
                Assert.NotSame(owner, chart.Replay);
                Assert.Null(chart.Replay!.GroupId);
                Assert.Null(chart.Notice);
                chart.StepReplay();
                await Until(() => chart.Frame?.Cursor?.Record == 5);
                Assert.Equal(PlaybackState.Paused, chart.Frame!.State);
            }
        }
        finally { workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task RecoveredChartCanCreateAndLeaveGroupThenReopenAsIndependentReplay()
    {
        using var fixture = new Fixture();
        var initial = new WorkspaceController(picker: new Picker(fixture.Path));
        var recovered = new WorkspaceController();
        var reopened = new WorkspaceController();
        try
        {
            await initial.InitialChart.Session.OpenAsync();
            var state = initial.Capture();
            var missing = Guid.NewGuid();
            var window = Assert.Single(state.Windows);
            var tab = Assert.Single(window.Tabs);
            var savedChart = Assert.Single(tab.Charts);
            state = state with { Windows = [window with
                { Tabs = [tab with { Charts = [savedChart with { ReplayGroup = missing }] }] }] };
            await recovered.RestoreAsync(state);
            var chart = Assert.IsType<ChartDocument>(Assert.Single(recovered.Charts));
            Assert.Equal(missing, chart.UnresolvedGroup);
            chart.CreateReplayGroup();
            chart.BeginPick(RangePick.First); chart.Pick(chart.Dataset!.Bars[0]);
            Assert.True(await chart.Replay!.Prepare(false, Start, 5));
            await chart.Replay.Leave(chart);

            var store = new WorkspaceStore(System.IO.Path.ChangeExtension(fixture.Path, ".workspace.json"));
            await store.SaveAsync(recovered.Capture());
            var (saved, error) = await store.LoadAsync();
            Assert.Null(error); Assert.NotNull(saved);
            Assert.Null(Assert.Single(Assert.Single(Assert.Single(saved.Windows).Tabs).Charts).ReplayGroup);
            await reopened.RestoreAsync(saved);
            var restored = Assert.IsType<ChartDocument>(Assert.Single(reopened.Charts));
            Assert.Empty(reopened.ReplayGroups);
            Assert.Null(restored.UnresolvedGroup);
            Assert.Null(restored.Replay!.GroupId);
            Assert.Equal(chart.Session.InputReference, restored.Session.InputReference);
            Assert.Equal(chart.Selection, restored.Selection);
            Assert.Equal(5, restored.Frame!.Cursor!.Value.Record);
            Assert.Equal(PlaybackState.Paused, restored.Frame.State);
        }
        finally { initial.Close(); recovered.Close(); reopened.Close(); }
    }

    private sealed class DeferredContinuation : SynchronizationContext
    {
        private readonly TaskCompletionSource<(SendOrPostCallback Callback, object? State)> posted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task<(SendOrPostCallback Callback, object? State)> Posted => posted.Task;
        public override void Post(SendOrPostCallback callback, object? state) => posted.SetResult((callback, state));
        internal Task Start(Func<Task> action)
        {
            var previous = Current;
            try { SetSynchronizationContext(this); return action(); }
            finally { SetSynchronizationContext(previous); }
        }
    }

    [AvaloniaTheory]
    [InlineData(0, "First")]
    [InlineData(0, "Last")]
    [InlineData(0, "AdjustStart")]
    [InlineData(0, "AdjustEnd")]
    [InlineData(1, "First")]
    [InlineData(1, "Last")]
    [InlineData(1, "AdjustStart")]
    [InlineData(1, "AdjustEnd")]
    [InlineData(2, "First")]
    [InlineData(2, "Last")]
    [InlineData(2, "AdjustStart")]
    [InlineData(2, "AdjustEnd")]
    public async Task JoiningDiscardsPendingRangePickWithoutChangingDestination(int destination, string pick)
    {
        using var fixture = new Fixture(extended: true);
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        try
        {
            var first = workspace.InitialChart;
            var joining = workspace.AddChart(picker: new Picker(fixture.Copy));
            await first.Session.OpenAsync(); await joining.Session.OpenAsync();
            first.SetTimeframe(ChartTimeframe.H1); joining.SetTimeframe(ChartTimeframe.M1);
            first.CreateReplayGroup();
            var group = first.Replay!;
            if (destination > 0)
            {
                first.BeginPick(RangePick.First);
                first.Pick(first.Dataset!.Bars[0]); first.Pick(first.Dataset.Bars[0]);
            }
            if (destination == 2) Assert.True(await group.Prepare(false, Start.AddSeconds(20)));
            var target = group.Capture();

            joining.CreateReplayGroup();
            joining.BeginPick(RangePick.First);
            joining.Pick(joining.Dataset!.Bars[^1]); joining.Pick(joining.Dataset.Bars[^1]);
            joining.BeginPick(RangePick.First);
            if (pick != "First") joining.Pick(joining.Dataset.Bars[0]);
            if (pick is "AdjustStart" or "AdjustEnd") joining.BeginPick(Enum.Parse<RangePick>(pick));
            Assert.Equal(Enum.Parse<RangePick>(pick), joining.Picking);

            joining.JoinReplayGroup(group);
            joining.Pick(joining.Dataset.Bars[0]);
            Assert.Same(group, joining.Replay);
            Assert.Equal(RangePick.None, joining.Picking);
            Assert.Equal(target, group.Capture());
            Assert.Equal(first.Selection, joining.Selection);
            Assert.Equal(first.Frame?.Cursor, joining.Frame?.Cursor);
            if (destination < 2)
            {
                joining.SetTimeframe(ChartTimeframe.M30);
                Assert.Equal(target, group.Capture());
            }
        }
        finally { workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task RejectedJoinRetainsPendingRangePickAndPriorMembership()
    {
        using var targetFixture = new Fixture(extended: true);
        using var priorFixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(targetFixture.Path));
        try
        {
            var first = workspace.InitialChart;
            var joining = workspace.AddChart(picker: new Picker(priorFixture.Path));
            await first.Session.OpenAsync(); await joining.Session.OpenAsync();
            first.CreateReplayGroup(); joining.CreateReplayGroup();
            var prior = joining.Replay;
            joining.BeginPick(RangePick.First); joining.Pick(joining.Dataset!.Bars[0]);
            var selection = joining.Selection;
            joining.JoinReplayGroup(first.Replay!);
            Assert.Same(prior, joining.Replay);
            Assert.Equal(RangePick.Last, joining.Picking);
            Assert.Equal(selection, joining.Selection);
            Assert.Contains("revision differs", joining.Notice);
            joining.Pick(joining.Dataset.Bars[0]);
            Assert.Equal(RangePick.None, joining.Picking);
            Assert.Null(first.Selection);
        }
        finally { workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task AnotherMembersRangeActionOrOverviewInvalidatesObsoletePicks()
    {
        using var fixture = new Fixture(extended: true);
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        try
        {
            var first = workspace.InitialChart;
            var second = workspace.AddChart(picker: new Picker(fixture.Copy));
            await first.Session.OpenAsync(); await second.Session.OpenAsync();
            first.CreateReplayGroup(); second.JoinReplayGroup(first.Replay!);
            first.BeginPick(RangePick.First);
            second.BeginPick(RangePick.First);
            first.Pick(first.Dataset!.Bars[0]);
            second.SetTimeframe(ChartTimeframe.M30);
            first.Pick(first.Dataset.Bars[0]);
            Assert.Equal(RangePick.None, first.Picking);
            Assert.Equal(RangePick.None, second.Picking);
            Assert.Null(first.Selection); Assert.Null(second.Selection);

            first.BeginPick(RangePick.First);
            first.Pick(first.Dataset.Bars[0]); first.Pick(first.Dataset.Bars[0]);
            var selection = first.Selection;
            second.BeginPick(RangePick.AdjustEnd);
            first.Overview();
            second.Pick(second.Dataset!.Bars[^1]);
            Assert.Equal(RangePick.None, second.Picking);
            Assert.Equal(selection, first.Selection);
            Assert.Equal(selection, second.Selection);
        }
        finally { workspace.Close(); }
    }

    private sealed class MutablePicker : ICsvFilePicker
    {
        internal string? Path { get; set; }
        public Task<CsvFile?> PickAsync() => Path is { } path ? new Picker(path).PickAsync() : Task.FromResult<CsvFile?>(null);
    }

    private static async Task Until(Func<bool> condition)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(5, stop.Token);
    }
    private sealed class Picker(string path) : ICsvFilePicker
    {
        public Task<CsvFile?> PickAsync() => Task.FromResult<CsvFile?>(new(System.IO.Path.GetFileName(path),
            () => Task.FromResult<Stream>(File.OpenRead(path)), localPath: path));
    }
    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("tau31-synthetic-");
        public string Path => System.IO.Path.Combine(dir.FullName, "invented.mbo.dbn.zst");
        public string Copy => System.IO.Path.Combine(dir.FullName, "identical.mbo.dbn.zst");
        public Fixture(bool extended = false)
        {
            ulong start = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
            using var file = new SyntheticMboFile(start, singleContract: true, end: start + 3600 * Second, symbol: "ESZ2023");
            file.Row('T', 'B', price: 100, size: 2, eventTime: start);
            file.Row('T', 'A', price: 101, size: 3, flags: 0, eventTime: start);
            file.Row('F', price: 101, size: 1, flags: 0, eventTime: start);
            file.Row('F', price: 101, size: 2, eventTime: start);
            file.Row('T', 'B', price: 102, size: 1, eventTime: start);
            file.Row('T', 'B', price: 103, size: 4, eventTime: start);
            file.Row('N', eventTime: start + 10 * Second);
            file.Row('T', 'A', price: 99, size: 8, eventTime: start + 30 * Second);
            if (extended)
            {
                file.Row('N', eventTime: start + 300 * Second);
                file.Row('T', 'B', price: 98, size: 16, eventTime: start + Second);
                file.Row('N', flags: SyntheticMboFile.Last | SyntheticMboFile.Gap, eventTime: start + 600 * Second);
                file.Row('T', 'A', price: 104, size: 32, eventTime: start + 610 * Second);
                file.Row('N', eventTime: start + 650 * Second);
            }
            File.WriteAllBytes(Path, file.Compress()); File.Copy(Path, Copy);
        }
        public void Dispose() => dir.Delete(true);
    }
}
