using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System.Text.Json.Nodes;
using TauTick.Adapters.Databento.Tests;
using TauTick.Adapters.Databento;
using TauTick.Desktop.Workspace;
using TauTick.MarketData;
using TauTick.Studies;

namespace TauTick.Desktop.Tests;

public sealed class ReplayGroupTests
{
    private static readonly DateTimeOffset Start = new(2023, 11, 14, 12, 0, 0, TimeSpan.Zero);
    private const ulong Second = 1_000_000_000;

    private static T Control<T>(ChartView view, string id) where T : Control
    {
        var toolbar = WorkspaceTestUi.Toolbar(view);
        var control = id switch
        {
            "CreateReplayGroup" => toolbar.Membership.FindControl<T>("Create"),
            "LeaveReplayGroup" => toolbar.Membership.FindControl<T>("Leave"),
            "ReplayMembership" => toolbar.Membership.FindControl<T>("Membership"),
            "ChartStatus" => toolbar.FindControl<T>("Feedback"),
            "StepEvent" => toolbar.FindControl<T>("Step"),
            _ => toolbar.FindControl<T>(id)
        };
        Assert.Equal(id, AutomationProperties.GetAutomationId(control!));
        return control!;
    }

    private static async Task<ReplayOwner> OpenSelectedGroup(ChartDocument chart)
    {
        await chart.Session.OpenAsync();
        await chart.BeginPick(RangePick.First);
        chart.Pick(chart.Dataset!.Bars[0]);
        chart.CreateReplayGroup();
        return chart.Replay!;
    }

    [AvaloniaFact]
    public async Task SameRecordingSyncRequiresConfirmationAndRestoresTheSharedBoundary()
    {
        using var fixture = new Fixture(symbol: "ESZ6");
        using var different = new Fixture(extended: true, symbol: "ESZ6");
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        var window = new Window();
        try
        {
            var chart = workspace.InitialChart;
            await chart.Session.OpenAsync();
            await chart.BeginPick(RangePick.First);
            chart.Pick(chart.Dataset!.Bars[0]);
            var view = new ChartView(chart);
            window.Content = view;
            window.Show();
            var create = Control<Button>(view, "CreateReplayGroup");
            void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click(create);
            var dialog = Assert.Single(window.OwnedWindows);
            Click(dialog.GetVisualDescendants().OfType<Button>().Single(b => b.IsCancel));
            Assert.Empty(workspace.ReplayGroups);
            Click(create);
            dialog = Assert.Single(window.OwnedWindows);
            Click(dialog.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "ConfirmRecordingSync"));
            await Until(() => chart.Replay?.GroupId is not null);
            var owner = Assert.Single(workspace.ReplayGroups);
            Assert.Contains("same recording", Assert.Single(workspace.ReplayChoices).Name);
            Assert.Null(chart.Source!.Instrument.ContractMonth);
            var peer = workspace.AddChart(picker: new Picker(fixture.Copy));
            await peer.Session.OpenAsync();
            peer.JoinReplayGroup(owner);
            Assert.Same(owner, peer.Replay);
            Assert.True(await owner.Prepare(false, Start, 1));
            Assert.Equal(chart.Frame!.Cursor, peer.Frame!.Cursor);
            var wrong = workspace.AddChart(picker: new Picker(different.Path));
            await wrong.Session.OpenAsync();
            wrong.JoinReplayGroup(owner);
            Assert.Null(wrong.Replay);
            Assert.Contains("recording revision", wrong.Notice);

            var store = new WorkspaceStore(Path.ChangeExtension(fixture.Path, ".json"));
            await store.SaveAsync(workspace.Capture());
            var saved = (await store.LoadAsync()).State!;
            var group = Assert.Single(saved.ReplayGroups!);
            Assert.True(group.SameRecordingOnly);
            await restored.RestoreAsync(saved);
            var reopened = Assert.Single(restored.ReplayGroups);
            Assert.Equal(2, reopened.Members.Count);
            Assert.All(reopened.Members, c =>
            {
                Assert.Null(c.Source!.Instrument.ContractMonth);
                Assert.Equal(PlaybackState.Paused, c.Frame!.State);
                Assert.Equal(1, c.Frame.Cursor?.Record);
            });
            await restored.RestoreAsync(saved with { ReplayGroups = [group with { SameRecordingOnly = false }] });
            Assert.Empty(restored.ReplayGroups);
            await restored.RestoreAsync(saved with { ReplayGroups = [group with { Input = group.Input with { InstrumentId = 8 } }] });
            Assert.Empty(restored.ReplayGroups);
        }
        finally { window.Close(); restored.Close(); workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task ConflictingDefinitionBlocksSameRecordingJoinCreationAndRestore()
    {
        using var fixture = new Fixture(symbol: "ESZ6");
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var chart = workspace.InitialChart;
            await chart.Session.OpenAsync();
            workspace.CreateReplayGroup(chart, sameRecordingOnly: true);
            var group = Assert.Single(workspace.ReplayGroups);
            var saved = workspace.Capture();
            string directory = Path.GetDirectoryName(fixture.Path)!;
            foreach (ushort year in new ushort[] { 2026, 2036 })
                SyntheticDefinition.Write(Path.Combine(directory, $"{year}.definition.dbn.zst"), "ESZ6", 7, year, 12,
                    (ulong)(Start.AddHours(-1) - DateTimeOffset.UnixEpoch).Ticks * 100, 250_000_000);
            var peer = workspace.AddChart(picker: new Picker(fixture.Copy));
            await peer.Session.OpenAsync();
            Assert.Null(peer.Source);
            Assert.Contains("maturity", peer.Session.Error);
            Assert.Contains(fixture.Copy, peer.Session.Error);
            peer.JoinReplayGroup(group);
            workspace.CreateReplayGroup(peer, sameRecordingOnly: true);
            Assert.Null(peer.Replay);
            Assert.Single(workspace.ReplayGroups);
            await restored.RestoreAsync(saved);
            Assert.Empty(restored.ReplayGroups);
            Assert.True(restored.Charts.OfType<ChartDocument>().Single().CanClearSavedReplay);
        }
        finally { restored.Close(); workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task StopPublishesOnlyTheOpeningDatasetToSubscribers()
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        try
        {
            var chart = workspace.InitialChart;
            var owner = await OpenSelectedGroup(chart);
            Assert.True(await owner.Prepare(false, Start.AddSeconds(20)));
            var publications = new List<ReplayFrame?>();
            chart.DatasetChanged += () => publications.Add(chart.Frame);

            chart.Stop();

            var opening = Assert.IsType<ReplayFrame>(Assert.Single(publications));
            Assert.Equal(PlaybackState.Stopped, opening.State);
            Assert.Equal(Start, opening.Clock);
            Assert.Equal(chart.Selection!.BeforeRecord, opening.Cursor?.Record ?? 0);
        }
        finally { workspace.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StopInvalidatesGroupStudiesBeforeSubscribersCanInspectTheOpening(bool queueOverview)
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        try
        {
            var first = workspace.InitialChart;
            var owner = await OpenSelectedGroup(first);
            var second = workspace.AddChart(picker: new Picker(fixture.Copy));
            await second.Session.OpenAsync();
            second.JoinReplayGroup(owner);
            Assert.True(await owner.Prepare(false, Start.AddSeconds(35)));
            var firstVwap = first.Studies.Add(VwapDefinition.Id);
            var secondVwap = second.Studies.Add(VwapDefinition.Id);
            await Task.WhenAll(first.Studies.Pending, second.Studies.Pending);
            Assert.Equal(StudyStatus.Ready, firstVwap.Status);
            Assert.Equal(StudyStatus.Ready, secondVwap.Status);

            var observations = 0;
            void Observe()
            {
                if (first.Frame?.State != PlaybackState.Stopped) return;
                observations++;
                Assert.Equal(PlaybackState.Stopped, second.Frame!.State);
                Assert.Null(second.Frame.Cursor);
                Assert.Null(firstVwap.Result);
                Assert.Null(secondVwap.Result);
                Assert.NotEqual(StudyStatus.Ready, secondVwap.Status);
            }
            first.Studies.Changed += Observe;
            second.Changed += Observe;
            first.Changed += () =>
            {
                Observe();
                if (queueOverview && owner.TransportAvailable && first.Frame?.State == PlaybackState.Stopped)
                    first.Overview();
            };
            first.Stop();
            Assert.True(observations > 0);
            if (queueOverview) await Until(() => second.Frame is null);
        }
        finally { workspace.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RestoreRejectsInvalidClockOrCursorBeforePublishingItsData(bool changeClock)
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var owner = await OpenSelectedGroup(original.InitialChart);
            Assert.True(await owner.Prepare(false, Start.AddSeconds(35)));
            var saved = original.Capture();
            var group = Assert.Single(saved.ReplayGroups!);
            var cursor = group.Setup.Cursor!.Value;
            Assert.Equal(8, cursor.Record);
            var invalid = changeClock ? group.Setup with { Clock = Start } :
                group.Setup with { Cursor = cursor with { ReceiveNanoseconds = cursor.ReceiveNanoseconds + 1 } };
            var load = restored.RestoreAsync(saved with { ReplayGroups = [group with { Setup = invalid }] });
            var member = Assert.IsType<ChartDocument>(Assert.Single(restored.Charts));
            var observed = new List<ReplayPosition?>();
            var datasets = new List<BarDataset?>();
            member.DatasetChanged += () => datasets.Add(member.Dataset);
            member.Changed += () => observed.Add(member.Frame?.Cursor);
            await load;

            Assert.All(observed, Assert.Null);
            Assert.NotEmpty(datasets);
            Assert.All(datasets, Assert.Null);
            Assert.Equal(PlaybackState.Failed, member.Frame!.State);
            Assert.NotNull(member.Frame.Error);
            Assert.Null(member.Frame.Dataset);
            Assert.Equal(invalid, Assert.Single(restored.Capture().ReplayGroups!).Setup);
            member.LeaveReplayGroup();
            await Until(() => member.Replay is { GroupId: null } && member.Frame?.State == PlaybackState.Paused);
            Assert.Equal(group.Setup.Cursor, member.Frame.Cursor);
            Assert.Equal(group.Setup, member.Replay!.Capture());
        }
        finally { original.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task WorkerRejectsAnOpeningBeyondTheSelectedClock()
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        try
        {
            var group = await OpenSelectedGroup(workspace.InitialChart);
            var invalid = group.Selection! with { BeforeRecord = 8 };
            using var worker = new ChartReplay(group.Source, fixture.Path, invalid, autoPlay: false, seek: Start);
            await Assert.ThrowsAsync<InvalidDataException>(() => worker.Ready);
            Assert.Null(worker.Prepared);
            Assert.Null(worker.Snapshot().Dataset);
        }
        finally { workspace.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavingFailedGroupExposesOnlyItsVerifiedIntervalToTransport(bool damagedOpening)
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        var window = new Window();
        try
        {
            var group = await OpenSelectedGroup(workspace.InitialChart);
            Assert.True(await group.Prepare(false, Start.AddSeconds(35), 8));
            var state = workspace.Capture();
            var descriptor = Assert.Single(state.ReplayGroups!);
            var saved = descriptor.Setup;
            var broken = damagedOpening ? saved with { Selection = saved.Selection! with { BeforeRecord = 8 } } :
                saved with { Cursor = saved.Cursor!.Value with { Record = 2 } };
            state.ReplayGroups![0] = descriptor with { Setup = broken };
            var charts = state.Windows.Single().Tabs.Single().Charts;
            charts[0] = charts[0] with { Replay = broken };
            await workspace.RestoreAsync(state);
            var chart = Assert.IsType<ChartDocument>(Assert.Single(workspace.Charts));
            var view = new ChartView(chart);
            window.Content = view;
            window.Show();
            Control<Button>(view, "LeaveReplayGroup").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(chart.Replay!.GroupId);
            Assert.Equal(PlaybackState.Failed, chart.Frame?.State);
            Assert.Equal(broken, chart.Capture().Replay);
            var seek = Control<Button>(view, "SeekReplay");
            Assert.Equal(!damagedOpening, seek.IsEnabled);
            Control<TextBox>(view, "SeekUtc").Text = Start.ToString("O");
            seek.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (damagedOpening)
            {
                Assert.Null(chart.Selection);
                Assert.False(Control<Button>(view, "Play").IsEnabled);
                Assert.False(Control<Button>(view, "StepEvent").IsEnabled);
                chart.SeekReplay(Start);
                Assert.False(await chart.Replay.Prepare(false, Start));
                Assert.Null(chart.Dataset);
                Assert.Equal(broken, chart.Capture().Replay);
            }
            else
            {
                await Until(() => chart.Frame?.State == PlaybackState.Paused);
                Assert.Equal(6, chart.Frame!.Cursor?.Record);
                Assert.Equal(Start, chart.Frame.Clock);
            }
            Assert.True(Control<Button>(view, "Overview").IsEnabled);
            chart.Overview();
            Assert.NotNull(chart.Dataset);
        }
        finally { window.Close(); workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task SavedGroupOverviewShowsItsRangeWithoutLoadingBoundariesUntilTransport()
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        try
        {
            var group = await OpenSelectedGroup(workspace.InitialChart);
            var saved = group.Capture();
            await workspace.RestoreAsync(workspace.Capture());
            var restored = Assert.Single(workspace.ReplayGroups);
            var chart = Assert.Single(restored.Members);
            Assert.Equal(saved.Selection, chart.Selection);
            Assert.Null(chart.Frame);
            Assert.NotNull(chart.Dataset);
            Assert.False(chart.Source!.Day!.HasBoundaries);
            await restored.Leave(chart);
            Assert.False(chart.Source.Day.HasBoundaries);
            Assert.True(await chart.Replay!.Prepare(false));
            Assert.True(chart.Source.Day.HasBoundaries);
            Assert.Equal(PlaybackState.Paused, chart.Frame!.State);
        }
        finally { workspace.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeavingFailedGroupUsesDepartingMembersVerifiedTimeline(bool invalidClock)
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        try
        {
            var group = await OpenSelectedGroup(workspace.InitialChart);
            var peer = workspace.AddChart(picker: new Picker(fixture.Copy));
            await peer.Session.OpenAsync();
            peer.JoinReplayGroup(group);
            var state = workspace.Capture();
            var descriptor = Assert.Single(state.ReplayGroups!);
            var range = descriptor.Setup.Selection!;
            var broken = invalidClock ? descriptor.Setup with { Clock = Start } :
                descriptor.Setup with { Selection = range with { ThroughRecord = range.ThroughRecord + 1 } };
            state.ReplayGroups![0] = descriptor with { Setup = broken };
            var charts = state.Windows.Single().Tabs.Single().Charts;
            charts[0] = charts[0] with { Replay = broken };
            await workspace.RestoreAsync(state);
            var failed = Assert.Single(workspace.ReplayGroups);
            var member = Assert.Single(failed.Members, c => c.Id == charts[1].Id);
            Assert.Equal(PlaybackState.Failed, member.Frame!.State);
            Assert.Equal(descriptor.Setup, member.Capture().Replay);
            Assert.Equal(broken, failed.Capture());
            Assert.False(failed.Source.Day!.HasBoundaries);
            Assert.True(member.Source!.Day!.HasBoundaries);
            await failed.Leave(member);
            Assert.Null(member.Replay!.GroupId);
            Assert.Equal(descriptor.Setup, member.Replay.Capture());
            Assert.False(failed.Source.Day.HasBoundaries);
        }
        finally { workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task RejectedSavedBoundaryCannotReplaceAHealthyMembership()
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var group = await OpenSelectedGroup(original.InitialChart);
            Assert.True(await group.Prepare(false, Start, 4));
            var saved = original.Capture();
            var descriptor = Assert.Single(saved.ReplayGroups!);
            var incomplete = descriptor.Setup.Cursor!.Value with { Record = 2 };
            await restored.RestoreAsync(saved with { ReplayGroups = [descriptor with
                { Setup = descriptor.Setup with { Cursor = incomplete } }] });
            var destination = Assert.Single(restored.ReplayGroups);
            var failed = Assert.Single(destination.Members);
            Assert.Equal(PlaybackState.Failed, failed.Frame!.State);

            var joining = restored.AddChart(picker: new Picker(fixture.Copy));
            var prior = await OpenSelectedGroup(joining);
            Assert.True(await prior.Prepare(false, Start, 1));
            var verified = joining.Frame;
            joining.JoinReplayGroup(destination);
            Assert.Same(prior, joining.Replay);
            Assert.Same(verified, joining.Frame);
            Assert.False(prior.IsDisposed);
            Assert.NotNull(joining.Notice);
            Assert.Same(failed, Assert.Single(destination.Members));

            failed.Overview();
            var transfers = new List<(ReplayOwner? Group, ReplayFrame? Frame)>();
            joining.Changed += () => transfers.Add((joining.Replay, joining.Frame));
            joining.JoinReplayGroup(destination);
            Assert.Same(destination, joining.Replay);
            Assert.True(prior.IsDisposed);
            Assert.Null(joining.Frame);
            Assert.NotEmpty(transfers);
            Assert.All(transfers, update => { Assert.Same(destination, update.Group); Assert.Null(update.Frame); });
        }
        finally { original.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InvalidSavedSetupCanRecoverThroughTheOverviewButton(bool replaying)
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        var window = new Window();
        try
        {
            var group = await OpenSelectedGroup(original.InitialChart);
            if (replaying) Assert.True(await group.Prepare(false, Start));
            var saved = original.Capture();
            var descriptor = Assert.Single(saved.ReplayGroups!);
            var range = descriptor.Setup.Selection!;
            var invalid = replaying ? descriptor.Setup with { Clock = range.EndUtc.AddSeconds(1) }
                : descriptor.Setup with { Selection = range with { ThroughRecord = range.ThroughRecord + 1 } };
            await restored.RestoreAsync(saved with { ReplayGroups = [descriptor with { Setup = invalid }] });
            var owner = Assert.Single(restored.ReplayGroups);
            var chart = Assert.Single(owner.Members);
            var view = new ChartView(chart);
            window.Content = view;
            window.Show();
            bool ShowsRestoreWarning() => Control<Button>(view, "ChartStatus").IsVisible &&
                AutomationProperties.GetName(Control<Button>(view, "ChartStatus"))!.Contains("retained for recovery", StringComparison.Ordinal);
            Assert.True(ShowsRestoreWarning());
            var overview = Control<Button>(view, "Overview");
            Assert.True(overview.IsEnabled);
            overview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(ShowsRestoreWarning());
            Assert.False(overview.IsEnabled);
            Assert.Null(chart.Frame);
            Assert.Null(owner.Capture().Selection);
            await chart.BeginPick(RangePick.First);
            chart.Pick(chart.Dataset!.Bars[0]);
            chart.StepReplay();
            await Until(() => chart.Frame is { State: PlaybackState.Paused, Cursor.Record: 1 });
            Assert.False(ShowsRestoreWarning());
            Assert.Equal(1, owner.Capture().Cursor!.Value.Record);
        }
        finally { window.Close(); restored.Close(); original.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplayControlsWaitForSavedMembersToAttach(bool replaying)
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        var window = new Window();
        try
        {
            var first = original.InitialChart;
            await first.Session.OpenAsync();
            first.CreateReplayGroup();
            var group = first.Replay!;
            var other = original.AddChart(picker: new Picker(fixture.Copy));
            await other.Session.OpenAsync();
            other.JoinReplayGroup(group);
            if (replaying)
            {
                await first.BeginPick(RangePick.First);
                first.Pick(first.Dataset!.Bars[0]);
                Assert.True(await group.Prepare(false, Start, 4));
            }

            var load = restored.RestoreAsync(original.Capture());
            var member = restored.Charts.OfType<ChartDocument>().Single(c => c.Id == first.Id);
            ChartView? view = null;
            void AtAttachment()
            {
                if (member.Replay?.GroupId != group.GroupId) return;
                member.Changed -= AtAttachment;
                view = new ChartView(member);
                window.Content = view;
                window.Show();
                Assert.False(Control<Button>(view, "LeaveReplayGroup").IsEnabled);
                Assert.False(Control<Button>(view, "Overview").IsEnabled);
                Assert.False(Control<Button>(view, "SelectRange").IsEnabled);
                member.Overview();
                member.LeaveReplayGroup();
                Assert.Equal(group.GroupId, member.Replay?.GroupId);
            }
            member.Changed += AtAttachment;
            await load;
            Assert.NotNull(view);
            Assert.True(Control<Button>(view, "LeaveReplayGroup").IsEnabled);
            Assert.True(Control<Button>(view, "SelectRange").IsEnabled);
            Assert.Equal(replaying, Control<Button>(view, "Overview").IsEnabled);
            var owner = Assert.Single(restored.ReplayGroups);
            Assert.Equal(2, owner.Members.Count);
            Assert.Equal(group.Capture(), owner.Capture());
            await owner.Leave(member);
            Assert.Null(member.Replay!.GroupId);
            Assert.Equal(replaying ? PlaybackState.Paused : (PlaybackState?)null, member.Frame?.State);
        }
        finally { window.Close(); original.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task ReopenPublishesOnlyVerifiedReplayDataFromTheGroupSetup()
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var group = await OpenSelectedGroup(original.InitialChart);
            Assert.True(await group.Prepare(false, Start, 4));
            var state = original.Capture();
            var window = Assert.Single(state.Windows);
            var tab = Assert.Single(window.Tabs);
            var chart = Assert.Single(tab.Charts) with { Replay = null };
            var load = restored.RestoreAsync(state with { Windows = [window with
                { Tabs = [tab with { Charts = [chart] }] }] });
            var member = Assert.IsType<ChartDocument>(Assert.Single(restored.Charts));
            var volumes = new List<decimal?>();
            member.DatasetChanged += () => volumes.Add(member.Dataset?.Bars.Single().Volume);
            await load;
            Assert.Equal(4, member.Frame!.Cursor!.Value.Record);
            Assert.Equal(5, Assert.Single(volumes.OfType<decimal>()));
            member.Overview();
            Assert.Equal(18, volumes[^1]);
        }
        finally { original.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task SelectionBeforeRecordingCoverageRestoresAlongsideAnotherGroup()
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var first = await OpenSelectedGroup(original.InitialChart);
            var second = await OpenSelectedGroup(original.AddChart(picker: new Picker(fixture.Copy)));
            Assert.True(await second.Prepare(false, Start.AddSeconds(35)));
            var midnight = Start.AddHours(-12);
            var range = first.Source.Day!.SelectRange(midnight, midnight.AddMinutes(5));
            first.SetSelection(range);
            Assert.True(await first.Prepare(false, midnight));
            await restored.RestoreAsync(original.Capture());

            var empty = Assert.Single(restored.ReplayGroups, g => g.GroupId == first.GroupId).Members.Single().Frame!;
            Assert.Equal(PlaybackState.Paused, empty.State);
            Assert.Equal(midnight, empty.Clock);
            Assert.Null(empty.Dataset);
            Assert.Empty(empty.Intervals!);
            var healthy = Assert.Single(restored.ReplayGroups, g => g.GroupId == second.GroupId);
            Assert.Equal(second.Capture(), healthy.Capture());
        }
        finally { original.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task StepControlWaitsForPublicationBeforeAcceptingAnotherCommand()
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        var window = new Window();
        try
        {
            var chart = workspace.InitialChart;
            var group = await OpenSelectedGroup(chart);
            Assert.True(await group.Prepare(false, Start, 0));
            var view = new ChartView(chart);
            window.Content = view;
            window.Show();
            var button = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "Step");
            foreach (var record in new long[] { 1, 4, 5 })
            {
                Assert.True(button.IsEnabled);
                chart.StepReplay();
                Assert.False(button.IsEnabled);
                chart.StepReplay();
                await Until(() => button.IsEnabled);
                Assert.Equal(record, chart.Frame!.Cursor!.Value.Record);
                Assert.Equal(PlaybackState.Paused, chart.Frame.State);
            }
        }
        finally { window.Close(); workspace.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingMemberCanRecoverAfterLastVerifiedMemberClosesAndSaves(bool changeRange)
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var partial = new WorkspaceController();
        var reopened = new WorkspaceController();
        try
        {
            var owner = await OpenSelectedGroup(original.InitialChart);
            var otherTab = original.AddTab(original.ActiveWindow);
            var missing = original.AddChart(otherTab, picker: new Picker(fixture.Copy));
            await missing.Session.OpenAsync();
            missing.JoinReplayGroup(owner);
            Assert.True(await owner.Prepare(false, Start.AddSeconds(20)));
            File.Delete(fixture.Copy);

            await partial.RestoreAsync(original.Capture());
            var live = Assert.Single(partial.ReplayGroups);
            Assert.Single(live.Members);
            if (changeRange) live.SetSelection(live.Source.Day!.SelectRange(Start, Start.AddMinutes(10)));
            Assert.True(await live.Prepare(false, Start.AddSeconds(35)));
            var expected = live.CaptureGroup();
            partial.CloseTab(partial.Tabs.Single(tab => tab.Charts.ContainsKey(original.InitialChart.Id)));
            Assert.True(live.IsDisposed);
            Assert.Empty(partial.ReplayGroups);
            var store = new WorkspaceStore(System.IO.Path.ChangeExtension(fixture.Path, ".workspace.json"));
            await store.SaveAsync(partial.Capture());
            var (saved, error) = await store.LoadAsync();
            Assert.Null(error);
            Assert.Equal(expected, Assert.Single(saved!.ReplayGroups!));
            partial.CloseTab(Assert.Single(partial.Tabs));
            Assert.Empty(partial.Capture().ReplayGroups!);

            File.Copy(fixture.Path, fixture.Copy);
            await reopened.RestoreAsync(saved);
            var recovered = Assert.Single(reopened.ReplayGroups);
            var member = Assert.Single(recovered.Members);
            Assert.Equal(missing.Id, member.Id);
            Assert.Equal(expected.Id, recovered.GroupId);
            Assert.Equal(expected.Setup, recovered.Capture());
            Assert.Equal(PlaybackState.Paused, member.Frame!.State);
        }
        finally { original.Close(); partial.Close(); reopened.Close(); }
    }

    [AvaloniaFact]
    public async Task NewGroupReservesTheSavedNamesDuringInputVerification()
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var group = await OpenSelectedGroup(original.InitialChart);
            var independent = original.AddChart(picker: new Picker(fixture.Copy));
            await independent.Session.OpenAsync();
            var loading = restored.RestoreAsync(original.Capture());
            var choosing = restored.Charts.OfType<ChartDocument>().Single(c => c.Id == independent.Id);
            void ChooseGroup()
            {
                if (choosing.Source is null || choosing.IsRestoring) return;
                choosing.Changed -= ChooseGroup;
                Assert.Empty(restored.ReplayGroups);
                choosing.CreateReplayGroup();
            }
            choosing.Changed += ChooseGroup;
            await loading;
            Assert.Equal("Replay 1", restored.ReplayGroups.Single(g => g.GroupId == group.GroupId).Name);
            Assert.Equal("Replay 2", choosing.Replay!.Name);
        }
        finally { original.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IndependentRangeSupersedesOnlyTheUnresolvedMembershipWarning(bool newerNotice)
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var group = await OpenSelectedGroup(original.InitialChart);
            var saved = original.Capture();
            var descriptor = Assert.Single(saved.ReplayGroups!);
            await restored.RestoreAsync(saved with { ReplayGroups = [descriptor with
                { Input = descriptor.Input with { InstrumentId = descriptor.Input.InstrumentId + 1 } }] });
            var chart = Assert.IsType<ChartDocument>(Assert.Single(restored.Charts));
            Assert.Equal(group.GroupId, chart.UnresolvedGroup);
            Assert.Contains("retained", chart.Notice);
            if (newerNotice) chart.ReplayNotice("Choose a UTC time.");
            await chart.BeginPick(RangePick.First);
            chart.Pick(chart.Dataset!.Bars[0]);
            chart.Pick(chart.Dataset.Bars[0]);
            chart.StepReplay();
            await Until(() => chart.Frame?.Cursor?.Record == 1);
            Assert.Null(chart.UnresolvedGroup);
            Assert.Empty(restored.Capture().ReplayGroups!);
            Assert.Equal(newerNotice ? "Choose a UTC time." : null, chart.Notice);
        }
        finally { restored.Close(); original.Close(); }
    }

    [AvaloniaFact]
    public async Task LastSavedAttachmentKeepsTheGroupDescriptorAndReservesItsName()
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var group = await OpenSelectedGroup(original.InitialChart);
            Assert.True(await group.Prepare(false, Start, 4));
            var independent = original.AddChart(picker: new Picker(fixture.Copy));
            await independent.Session.OpenAsync();
            var saved = original.Capture();
            var descriptor = Assert.Single(saved.ReplayGroups!);
            var load = restored.RestoreAsync(saved);
            var documents = restored.Charts.OfType<ChartDocument>().ToDictionary(c => c.Id);
            var member = documents[original.InitialChart.Id];
            var other = documents[independent.Id];
            WorkspaceState? atAttachment = null;
            void CreateAnotherGroup()
            {
                if (member.Replay?.GroupId != group.GroupId) return;
                member.Changed -= CreateAnotherGroup;
                atAttachment = restored.Capture();
                other.CreateReplayGroup();
            }
            member.Changed += CreateAnotherGroup;
            await load;
            Assert.NotNull(atAttachment);
            Assert.Equal(descriptor, Assert.Single(atAttachment.ReplayGroups!));
            Assert.Equal("Replay 1", member.Replay!.Name);
            Assert.Equal("Replay 2", other.Replay!.Name);
            Assert.Equal(2, restored.Capture().ReplayGroups!.Count);
        }
        finally { restored.Close(); original.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SameGroupRestoreKeepsMembershipChosenDuringAnotherMembersAttachment(bool closeFirst)
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        var window = new Window();
        try
        {
            var group = await OpenSelectedGroup(original.InitialChart);
            var second = original.AddChart(picker: new Picker(fixture.Copy));
            var third = original.AddChart(picker: new Picker(fixture.Path));
            foreach (var chart in new[] { second, third })
            {
                await chart.Session.OpenAsync();
                chart.JoinReplayGroup(group);
            }
            Assert.True(await group.Prepare(false, Start, 4));
            var load = restored.RestoreAsync(original.Capture());
            var charts = restored.Charts.OfType<ChartDocument>().ToDictionary(c => c.Id);
            var first = charts[original.InitialChart.Id];
            var choosing = charts[second.Id];
            Guid? chosen = null;
            void ChooseGroup()
            {
                if (first.Replay?.GroupId != group.GroupId) return;
                first.Changed -= ChooseGroup;
                var view = new ChartView(choosing);
                window.Content = view;
                window.Show();
                var button = Control<Button>(view, "CreateReplayGroup");
                Assert.True(button.IsEnabled);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                chosen = choosing.Replay!.GroupId;
                if (closeFirst) first.Close();
            }
            first.Changed += ChooseGroup;
            await load;
            Assert.NotNull(chosen);
            Assert.NotEqual(group.GroupId, chosen);
            Assert.Equal(chosen, choosing.Replay!.GroupId);
            Assert.Contains(restored.ReplayGroups, g => g.GroupId == chosen && !g.IsDisposed);
            Assert.Equal(group.GroupId, charts[third.Id].Replay!.GroupId);
            Assert.Equal(4, charts[third.Id].Frame!.Cursor!.Value.Record);
        }
        finally { window.Close(); restored.Close(); original.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LaterGroupRestoreRespectsMembershipChosenDuringPreparation(bool leaveNewGroup)
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var first = await OpenSelectedGroup(original.InitialChart);
            Assert.True(await first.Prepare(false, Start.AddSeconds(20)));
            var second = original.AddChart(picker: new Picker(fixture.Copy));
            var previous = await OpenSelectedGroup(second);
            var load = restored.RestoreAsync(original.Capture());
            var charts = restored.Charts.OfType<ChartDocument>().ToDictionary(c => c.Id);
            var loading = charts[original.InitialChart.Id];
            var choosing = charts[second.Id];
            Guid? created = null;
            void ChooseMembership()
            {
                if (loading.Replay?.Preparing != true) return;
                loading.Changed -= ChooseMembership;
                choosing.CreateReplayGroup();
                created = choosing.Replay!.GroupId;
                if (leaveNewGroup) choosing.LeaveReplayGroup();
            }
            loading.Changed += ChooseMembership;
            await load;

            Assert.NotNull(created);
            Assert.Equal(leaveNewGroup ? null : created, choosing.Replay!.GroupId);
            Assert.DoesNotContain(restored.Capture().ReplayGroups!, g => g.Id == previous.GroupId);
            Assert.Null(choosing.UnresolvedGroup);
        }
        finally { original.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemainingMembersSeekWithAReverifiedCopy(bool changedBytes)
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        try
        {
            var first = workspace.InitialChart;
            var owner = await OpenSelectedGroup(first);
            foreach (var path in new[] { fixture.Path, fixture.Copy })
            {
                var chart = workspace.AddChart(picker: new Picker(path));
                await chart.Session.OpenAsync();
                chart.JoinReplayGroup(owner);
            }
            Assert.True(await owner.Prepare(false, Start.AddSeconds(20)));
            first.Close();
            if (changedBytes) await File.AppendAllTextAsync(fixture.Path, "changed", TestContext.Current.CancellationToken);
            else File.Delete(fixture.Path);

            Assert.True(await owner.Prepare(false, Start.AddSeconds(35)));
            Assert.All(owner.Members, c =>
            {
                Assert.Equal(8, c.Frame!.Cursor!.Value.Record);
                Assert.Equal(c.Source!.Source, c.Dataset!.Source);
            });
            var members = owner.Members.ToArray();
            Assert.Same(members[0].Dataset!.Bars, members[1].Dataset!.Bars);
            File.Delete(fixture.Copy);
            Assert.False(await owner.Prepare(false, Start));
            Assert.All(owner.Members, c =>
            {
                Assert.Equal(PlaybackState.Failed, c.Frame!.State);
                Assert.Equal(8, c.Frame.Cursor!.Value.Record);
            });
        }
        finally { workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task ContinuousReadFailureFreezesTheClockAtItsLastCompletedBoundary()
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        try
        {
            var chart = workspace.InitialChart;
            var group = await OpenSelectedGroup(chart);
            var interval = group.Selection!;
            group.SetSelection(interval with { ThroughRecord = interval.ThroughRecord + 1 });
            Assert.True(await group.Prepare(true, Start.AddSeconds(29.9)));
            await Until(() => chart.Frame?.State == PlaybackState.Failed);
            var saved = group.Capture();
            Assert.Equal(8, saved.Cursor!.Value.Record);
            Assert.InRange(saved.Clock!.Value, Start.AddSeconds(30), interval.EndUtc);
            Assert.Equal(saved.Clock, chart.Frame!.Clock);
            group.SetSelection(interval);
            Assert.True(await group.Prepare(false, saved.Clock, saved.Cursor.Value.Record));
            Assert.Equal(saved.Cursor, chart.Frame!.Cursor);
            Assert.Equal(saved.Clock, chart.Frame.Clock);
        }
        finally { workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task StepIsUnavailableAfterTheFinalEventAndPlayResumesThroughQuietTime()
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        var window = new Window();
        try
        {
            var chart = workspace.InitialChart;
            var owner = await OpenSelectedGroup(chart);
            var view = new ChartView(chart);
            window.Content = view;
            window.Show();
            var step = Control<Button>(view, "StepEvent");
            Assert.True(await owner.Prepare(false, Start.AddSeconds(10)));
            Assert.True(step.IsEnabled);
            step.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => chart.Frame?.Cursor?.Record == 8 && !owner.Busy);
            Assert.False(step.IsEnabled);
            var quiet = Start.AddSeconds(35);
            Assert.True(await owner.Prepare(false, quiet));
            Assert.Equal(8, chart.Frame!.Cursor!.Value.Record);
            Assert.False(step.IsEnabled);
            int idleNotifications = 0;
            chart.Changed += () => idleNotifications++;
            chart.StepReplay();
            await Task.Delay(200, TestContext.Current.CancellationToken);
            Assert.Equal(0, idleNotifications);
            Assert.Equal(quiet, chart.Frame.Clock);
            Assert.Equal(PlaybackState.Paused, chart.Frame.State);

            chart.Play();
            await Until(() => chart.Frame.Clock > quiet);
            Assert.Equal(8, chart.Frame.Cursor!.Value.Record);
            Assert.False(step.IsEnabled);
            chart.StepReplay();
            Assert.Equal(PlaybackState.Playing, chart.Frame.State);

            var empty = chart.Source!.Day!.SelectRange(Start.AddMinutes(5), Start.AddMinutes(10));
            owner.SetSelection(empty);
            Assert.Equal(empty.ThroughRecord, empty.BeforeRecord);
            Assert.False(step.IsEnabled);
            chart.StepReplay();
            Assert.Null(chart.Frame);
        }
        finally { window.Close(); workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task StepFromPlayingSubscriberHoldsTheClockAsSoonAsAccepted()
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        try
        {
            var chart = workspace.InitialChart;
            var owner = await OpenSelectedGroup(chart);
            Assert.True(await owner.Prepare(false, Start.AddSeconds(5)));
            DateTimeOffset? held = null;
            void StepWhilePublishing()
            {
                if (chart.Frame?.State != PlaybackState.Playing) return;
                chart.Changed -= StepWhilePublishing;
                Assert.True(owner.CanStep);
                chart.StepReplay();
                held = owner.Capture().Clock;
                Assert.False(owner.TransportAvailable);
                // The follow-up cannot run until this subscriber returns to the dispatcher.
                Thread.Sleep(10);
                Assert.Equal(held, owner.Capture().Clock);
            }
            chart.Changed += StepWhilePublishing;
            chart.Play();
            Assert.NotNull(held);
            await Until(() => chart.Frame?.State == PlaybackState.Paused && owner.TransportAvailable && !owner.Busy);
            Assert.Equal(7, chart.Frame!.Cursor!.Value.Record);
            Assert.Equal(Start.AddSeconds(10), chart.Frame.Clock);
        }
        finally { workspace.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopOrPlayAfterStepPublishesTheCompletedBoundaryFirst(bool play)
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        var window = new Window();
        try
        {
            var chart = workspace.InitialChart;
            var owner = await OpenSelectedGroup(chart);
            Assert.True(await owner.Prepare(false, Start, 5));
            var view = new ChartView(chart);
            window.Content = view;
            window.Show();
            var seen = new List<(PlaybackState? State, long Record)>();
            chart.Changed += () => seen.Add((chart.Frame?.State, chart.Frame?.Cursor?.Record ?? 0));
            chart.StepReplay();
            Assert.True(SpinWait.SpinUntil(() => owner.Capture().Cursor?.Record == 6, TimeSpan.FromSeconds(5)));
            var first = Control<Button>(view, play ? "Play" : "Stop");
            var later = Control<Button>(view, play ? "Stop" : "Play");
            Assert.True(first.IsEnabled && later.IsEnabled);
            first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(later.IsEnabled);
            if (play) chart.Stop(); else chart.Play();
            var expected = play ? PlaybackState.Playing : PlaybackState.Stopped;
            await Until(() => chart.Frame?.State == expected);
            Assert.Equal(new (PlaybackState?, long)[]
                { (PlaybackState.Stepping, 5), (PlaybackState.Paused, 6), (expected, play ? 6 : 0) }, seen.Distinct().Take(3));
        }
        finally { window.Close(); workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task SeekDuringOpeningStepFollowsTheFirstCompletedEvent()
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        var window = new Window();
        try
        {
            var chart = workspace.InitialChart;
            await OpenSelectedGroup(chart);
            var view = new ChartView(chart);
            window.Content = view;
            window.Show();
            var paused = new List<long>();
            chart.Changed += () => { if (chart.Frame is { State: PlaybackState.Paused, Cursor: { } cursor }) paused.Add(cursor.Record); };
            void SeekWhilePreparing()
            {
                if (chart.Frame?.State != PlaybackState.Preparing) return;
                chart.Changed -= SeekWhilePreparing;
                Assert.False(Control<Button>(view, "Play").IsEnabled);
                chart.Play();
                Control<TextBox>(view, "SeekUtc").Text = Start.AddSeconds(35).ToString("O");
                var seek = Control<Button>(view, "SeekReplay");
                Assert.True(seek.IsEnabled);
                seek.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(seek.IsEnabled);
                Assert.False(Control<Button>(view, "Overview").IsEnabled);
            }
            chart.Changed += SeekWhilePreparing;
            Control<Button>(view, "StepEvent").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => chart.Frame is { State: PlaybackState.Paused, Cursor.Record: 8 });
            Assert.Equal(new long[] { 1, 8 }, paused.Distinct());
        }
        finally { window.Close(); workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task EndedReplayDisablesStepAndRetainsSeek()
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        var window = new Window();
        try
        {
            var chart = workspace.InitialChart;
            var group = await OpenSelectedGroup(chart);
            var view = new ChartView(chart);
            window.Content = view;
            window.Show();
            Assert.True(await group.Prepare(false, group.Selection!.EndUtc));
            chart.Play();
            await Until(() => chart.Frame?.State == PlaybackState.Ended);
            Assert.False(Control<Button>(view, "StepEvent").IsEnabled);
            Assert.True(Control<Button>(view, "SeekReplay").IsEnabled);

            File.Delete(fixture.Path);
            chart.SeekReplay(Start);
            await Until(() => chart.Frame?.State == PlaybackState.Failed);
            File.Copy(fixture.Copy, fixture.Path);
            Assert.False(Control<Button>(view, "StepEvent").IsEnabled);
            Assert.True(Control<Button>(view, "SeekReplay").IsEnabled);
            chart.SeekReplay(Start);
            await Until(() => chart.Frame?.State == PlaybackState.Paused);
            Assert.True(Control<Button>(view, "StepEvent").IsEnabled);
        }
        finally { window.Close(); workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task StopFromStepSubscriberFollowsTheEventOnEveryMember()
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        var window = new Window();
        try
        {
            var first = workspace.InitialChart;
            var group = await OpenSelectedGroup(first);
            var second = workspace.AddChart(picker: new Picker(fixture.Copy));
            await second.Session.OpenAsync();
            second.JoinReplayGroup(group);
            Assert.True(await group.Prepare(false, Start, 0));
            var view = new ChartView(first);
            window.Content = view;
            window.Show();
            var seen = new List<(PlaybackState State, long Record)>();
            second.Changed += () => { if (second.Frame is { } frame) seen.Add((frame.State, frame.Cursor?.Record ?? 0)); };
            long? otherCursorAtStop = null;
            void StopAtFirstEvent()
            {
                if (first.Frame is not { State: PlaybackState.Paused, Cursor.Record: 1 }) return;
                first.Changed -= StopAtFirstEvent;
                otherCursorAtStop = second.Frame?.Cursor?.Record;
                var stop = Control<Button>(view, "Stop");
                Assert.True(stop.IsEnabled);
                stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            first.Changed += StopAtFirstEvent;
            first.StepReplay();
            await Until(() => first.Frame?.State == PlaybackState.Stopped);
            Assert.Equal(1, otherCursorAtStop);
            Assert.Equal(new[] { (PlaybackState.Paused, 1L), (PlaybackState.Stopped, 0L) },
                seen.Where(p => p.State != PlaybackState.Stepping).Distinct());
            Assert.All(group.Members, member =>
            {
                Assert.Equal(PlaybackState.Stopped, member.Frame!.State);
                Assert.Equal(group.Capture().Cursor, member.Frame.Cursor);
            });
        }
        finally { window.Close(); workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task OverviewRequestedByStopSubscriberFollowsStopOnEveryChart()
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        var window = new Window();
        try
        {
            var first = workspace.InitialChart;
            var group = await OpenSelectedGroup(first);
            var second = workspace.AddChart(picker: new Picker(fixture.Copy));
            await second.Session.OpenAsync();
            second.JoinReplayGroup(group);
            Assert.True(await group.Prepare(false, Start, 5));
            var view = new ChartView(first);
            window.Content = view;
            window.Show();
            var seen = new List<(PlaybackState? State, long? Record)>();
            second.Changed += () => seen.Add((second.Frame?.State, second.Frame?.Cursor?.Record));
            void ShowOverviewAtStop()
            {
                if (first.Frame?.State != PlaybackState.Stopped) return;
                first.Changed -= ShowOverviewAtStop;
                var overview = Control<Button>(view, "Overview");
                Assert.True(overview.IsEnabled);
                overview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            first.Changed += ShowOverviewAtStop;
            first.StepReplay();
            first.Stop();
            await Until(() => second.Frame is null);
            Assert.Equal(new (PlaybackState?, long?)[] { (PlaybackState.Paused, 6), (PlaybackState.Stopped, null), (null, null) },
                seen.Where(p => p.State != PlaybackState.Stepping).Distinct());
        }
        finally { window.Close(); workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task RangePickRequestedDuringStopAcceptsTheNextCandle()
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        var window = new Window();
        try
        {
            var first = workspace.InitialChart;
            var group = await OpenSelectedGroup(first);
            var second = workspace.AddChart(picker: new Picker(fixture.Copy));
            await second.Session.OpenAsync();
            second.JoinReplayGroup(group);
            Assert.True(await group.Prepare(false, Start, 5));
            var view = new ChartView(first);
            window.Content = view;
            window.Show();
            void SelectRangeAtStop()
            {
                if (first.Frame?.State != PlaybackState.Stopped) return;
                first.Changed -= SelectRangeAtStop;
                var select = Control<Button>(view, "SelectRange");
                Assert.True(select.IsEnabled);
                select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            first.Changed += SelectRangeAtStop;
            first.StepReplay();
            first.Stop();
            await Until(() => second.Frame is null && group.TransportAvailable);
            Assert.Equal(RangePick.First, first.Picking);
            var candle = first.Dataset!.Bars[0];
            first.Pick(candle);
            Assert.Equal(RangePick.Last, first.Picking);
            Assert.Equal(candle.StartUtc, second.Selection!.StartUtc);
            first.Pick(candle);
            Assert.Equal(RangePick.None, first.Picking);
            Assert.Equal(candle.EndUtc, second.Selection.EndUtc);
        }
        finally { window.Close(); workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task FailedSeekRetainsStopWithBothSourcePathsMissing()
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        var window = new Window();
        try
        {
            var first = workspace.InitialChart;
            var group = await OpenSelectedGroup(first);
            var second = workspace.AddChart(picker: new Picker(fixture.Copy));
            await second.Session.OpenAsync();
            second.JoinReplayGroup(group);
            Assert.True(await group.Prepare(false, Start, 6));
            var view = new ChartView(first);
            window.Content = view;
            window.Show();
            File.Delete(fixture.Path);
            File.Delete(fixture.Copy);
            first.SeekReplay(Start.AddSeconds(35));
            await Until(() => first.Frame?.State == PlaybackState.Failed);
            var stop = Control<Button>(view, "Stop");
            Assert.True(stop.IsEnabled);
            stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.All(group.Members, c =>
            {
                Assert.Equal(PlaybackState.Stopped, c.Frame!.State);
                Assert.Equal(c.Selection!.StartUtc, c.Frame.Clock);
                Assert.Null(c.Frame.Cursor);
            });
        }
        finally { window.Close(); workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task GroupsWithTheSameSavedNameHaveDistinctSelectorAndTransportLabels()
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        var window = new Window();
        try
        {
            await OpenSelectedGroup(original.InitialChart);
            var second = original.AddChart(picker: new Picker(fixture.Copy));
            var group = await OpenSelectedGroup(second);
            var saved = original.Capture();
            await restored.RestoreAsync(saved with { ReplayGroups = saved.ReplayGroups!.Select(g => g with { Name = "Replay 1" }).ToList() });
            var member = restored.Charts.OfType<ChartDocument>().Single(c => c.Id == second.Id);
            var view = new ChartView(member);
            window.Content = view;
            window.Show();
            var selector = Control<ComboBox>(view, "ReplayMembership");
            Assert.Equal(new[] { "Independent", "Replay 1", "Replay 1 (2)" }, selector.Items.Select(item => item!.ToString()));
            Assert.Equal(group.GroupId, member.Replay!.GroupId);
            Assert.StartsWith(selector.SelectedItem!.ToString()!, Control<TextBlock>(view, "ReplayRange").Text);
            Assert.All(restored.Capture().ReplayGroups!, g => Assert.Equal("Replay 1", g.Name));
        }
        finally { window.Close(); restored.Close(); original.Close(); }
    }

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
            await first.BeginPick(RangePick.First); first.Pick(first.Dataset!.Bars[0]);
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
            await chart.BeginPick(RangePick.First); chart.Pick(chart.Dataset!.Bars[0]);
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
                await chart.BeginPick(RangePick.First); chart.Pick(chart.Dataset!.Bars[0]);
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
            await chart.BeginPick(RangePick.First); chart.Pick(chart.Dataset!.Bars[0]); chart.CreateReplayGroup();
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
    [InlineData(true)]
    [InlineData(false)]
    public async Task VerifiedCsvCanDiscardAnUnavailableMembershipAndReopenIndependently(bool replaying)
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        var window = new Window();
        try
        {
            var group = await OpenSelectedGroup(original.InitialChart);
            if (replaying) Assert.True(await group.Prepare(false, Start, 4));
            var path = Path.ChangeExtension(fixture.Path, ".csv");
            await File.WriteAllTextAsync(path,
                "ts_event,rtype,publisher_id,instrument_id,open,high,low,close,volume,symbol\n" +
                "2023-11-14T12:00:00Z,33,1,7,3,3,3,3,1,ESZ2023", TestContext.Current.CancellationToken);
            var csv = original.AddChart(picker: new Picker(path));
            await csv.Session.OpenAsync();
            var saved = original.Capture();
            var tab = saved.Windows.Single().Tabs.Single();
            var stale = tab.Charts.Single(c => c.Id == csv.Id) with { ReplayGroup = group.GroupId };
            var healthy = tab.Charts.Single(c => c.Id == original.InitialChart.Id);
            tab.Charts.Clear();
            tab.Charts.AddRange(replaying ? [stale, healthy] : [healthy, stale]);
            await restored.RestoreAsync(saved);

            var chart = restored.Charts.OfType<ChartDocument>().Single(c => c.Id == csv.Id);
            var member = Assert.Single(Assert.Single(restored.ReplayGroups).Members);
            var boundary = member.Frame;
            Assert.Equal(group.GroupId, chart.Capture().ReplayGroup);
            Assert.Contains("CSV", chart.Notice);
            Assert.Single(chart.Session.Dataset!.Bars);
            if (replaying) Assert.Null(chart.Dataset);
            var view = new ChartView(chart);
            window.Content = view;
            window.Show();
            var clear = Control<Button>(view, "ClearSavedReplay");
            Assert.True(clear.IsEffectivelyVisible && clear.IsEffectivelyEnabled);
            clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.False(clear.IsVisible);
            Assert.Null(chart.Notice);
            Assert.Null(chart.Capture().ReplayGroup);
            Assert.Null(chart.Capture().Replay);
            Assert.Equal(stale.Input, chart.Capture().Input);
            Assert.Same(chart.Session.Dataset, view.Chart.Dataset);
            Assert.Same(boundary, member.Frame);
            Assert.Equal(group.Capture(), Assert.Single(restored.Capture().ReplayGroups!).Setup);
            await restored.RestoreAsync(restored.Capture());
            chart = restored.Charts.OfType<ChartDocument>().Single(c => c.Id == csv.Id);
            Assert.Single(chart.Dataset!.Bars);
            Assert.Null(chart.Capture().ReplayGroup);
        }
        finally { window.Close(); restored.Close(); original.Close(); }
    }

    [AvaloniaFact]
    public async Task SavedDigestLetterCasePreservesTheVerifiedBoundary()
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var group = await OpenSelectedGroup(original.InitialChart);
            Assert.True(await group.Prepare(false, Start, 4));
            var saved = original.Capture();
            var descriptor = Assert.Single(saved.ReplayGroups!);
            var upper = descriptor.Input.Sha256.ToUpperInvariant();
            Assert.NotEqual(descriptor.Input.Sha256, upper);
            var interval = descriptor.Setup.Selection!;
            var changed = descriptor with { Input = descriptor.Input with { Sha256 = upper },
                Setup = descriptor.Setup with { Selection = interval with { Revision = upper } } };
            await restored.RestoreAsync(saved with { ReplayGroups = [changed] });

            var member = Assert.Single(Assert.Single(restored.ReplayGroups).Members);
            Assert.Equal(descriptor.Id, member.Replay!.GroupId);
            Assert.Equal(PlaybackState.Paused, member.Frame!.State);
            Assert.Equal(descriptor.Setup, member.Replay.Capture());
            member.StepReplay();
            await Until(() => member.Frame?.Cursor?.Record == 5);
        }
        finally { restored.Close(); original.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("contract month")]
    [InlineData("group id")]
    [InlineData("group clock")]
    [InlineData("membership")]
    [InlineData("omitted membership")]
    [InlineData("empty membership")]
    [InlineData("unknown membership")]
    [InlineData("independent clock")]
    [InlineData("omitted independent replay")]
    public async Task MalformedReplayJsonSurvivesSaveWhileOtherGroupsReopen(string field)
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var affected = original.InitialChart;
            var first = await OpenSelectedGroup(affected);
            var second = await OpenSelectedGroup(original.AddChart(picker: new Picker(fixture.Copy)));
            Assert.True(await first.Prepare(false, Start, 4));
            Assert.True(await second.Prepare(false, Start.AddSeconds(35)));
            var store = new WorkspaceStore(Path.ChangeExtension(fixture.Path, ".json"));
            await store.SaveAsync(original.Capture());
            var json = JsonNode.Parse(await File.ReadAllTextAsync(store.Path, TestContext.Current.CancellationToken))!;
            JsonNode Chart(JsonNode root) => root["Windows"]![0]!["Tabs"]![0]!["Charts"]!.AsArray()
                .Single(c => (Guid)c!["Id"]! == affected.Id)!;
            var group = json["ReplayGroups"]!.AsArray().Single(g => (Guid)g!["Id"]! == first.GroupId)!;
            var chart = Chart(json);
            switch (field)
            {
                case "contract month": group["Instrument"]!["ContractMonth"] = null; break;
                case "group id": group["Id"] = "broken-group-id"; break;
                case "group clock": group["Setup"]!["Clock"] = "invalid-clock"; break;
                case "membership": chart["ReplayGroup"] = "broken-member-reference"; break;
                case "omitted membership": chart.AsObject().Remove("ReplayGroup"); break;
                case "empty membership": chart["ReplayGroup"] = Guid.Empty; break;
                case "unknown membership": chart["ReplayGroup"] = Guid.NewGuid(); break;
                case "independent clock":
                case "omitted independent replay":
                    chart["ReplayGroup"] = null;
                    if (field == "independent clock") chart["Replay"]!["Clock"] = "invalid-clock";
                    else chart.AsObject().Remove("Replay");
                    json["ReplayGroups"]!.AsArray().Remove(group);
                    break;
            }
            await File.WriteAllTextAsync(store.Path, json.ToJsonString(), TestContext.Current.CancellationToken);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var (state, _) = await store.LoadAsync();
                Assert.NotNull(state);
                var load = restored.RestoreAsync(state);
                var waiting = restored.Charts.OfType<ChartDocument>().Single(c => c.Id == affected.Id);
                void VerifyBoundary() => Assert.Null(waiting.Dataset);
                waiting.DatasetChanged += VerifyBoundary;
                await load;
                waiting.DatasetChanged -= VerifyBoundary;
                Assert.Equal(affected.Session.InputReference, waiting.Session.InputReference);
                Assert.True(waiting.CanClearSavedReplay);
                Assert.Null(waiting.Dataset);
                var healthy = Assert.Single(restored.ReplayGroups);
                Assert.Equal(second.GroupId, healthy.GroupId);
                Assert.Equal(second.Capture(), healthy.Capture());

                await store.SaveAsync(restored.Capture());
                var written = JsonNode.Parse(await File.ReadAllTextAsync(store.Path, TestContext.Current.CancellationToken))!;
                Assert.True(JsonNode.DeepEquals(chart["ReplayGroup"], Chart(written)["ReplayGroup"]));
                Assert.Equal(chart.AsObject().ContainsKey("ReplayGroup"), Chart(written).AsObject().ContainsKey("ReplayGroup"));
                Assert.True(JsonNode.DeepEquals(chart["Replay"], Chart(written)["Replay"]));
                Assert.Equal(chart.AsObject().ContainsKey("Replay"), Chart(written).AsObject().ContainsKey("Replay"));
                if (chart["ReplayGroup"] is not null || !chart.AsObject().ContainsKey("ReplayGroup"))
                    Assert.Contains(written["ReplayGroups"]!.AsArray(), g => JsonNode.DeepEquals(group, g));
            }
            var recovered = restored.Charts.OfType<ChartDocument>().Single(c => c.Id == affected.Id);
            recovered.ClearSavedReplay();
            Assert.NotNull(recovered.Dataset);
            await store.SaveAsync(restored.Capture());
            var cleared = JsonNode.Parse(await File.ReadAllTextAsync(store.Path, TestContext.Current.CancellationToken))!;
            Assert.Null(Chart(cleared)["ReplayGroup"]);
            Assert.Null(Chart(cleared)["Replay"]);
            Assert.Equal(second.GroupId, (Guid)Assert.Single(cleared["ReplayGroups"]!.AsArray())!["Id"]!);
        }
        finally { original.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("digest")]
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
                "digest" => group.Input with { Sha256 = new string('0', 64) },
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

    [AvaloniaTheory]
    [InlineData(7, true)]
    [InlineData(987654, false)]
    public async Task SavedInstrumentIdIsVerifiedWhenTheSymbolIsAbsent(int id, bool matches)
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var group = await OpenSelectedGroup(original.InitialChart);
            Assert.True(await group.Prepare(false, Start, 4));
            var saved = original.Capture();
            var charts = saved.Windows.Single().Tabs.Single().Charts;
            var modified = charts[0].Input! with { Symbol = null, InstrumentId = (uint)id };
            charts[0] = charts[0] with { Input = modified };
            await restored.RestoreAsync(saved);
            var chart = Assert.IsType<ChartDocument>(Assert.Single(restored.Charts));
            if (matches)
            {
                Assert.Equal(group.GroupId, chart.Replay!.GroupId);
                Assert.Equal(4, chart.Frame!.Cursor!.Value.Record);
            }
            else
            {
                Assert.Empty(restored.ReplayGroups);
                Assert.Null(chart.Dataset);
                Assert.Contains("saved contract", chart.Session.Error);
                Assert.Equal(modified, chart.Capture().Input);
                Assert.Equal(group.CaptureGroup(), Assert.Single(restored.Capture().ReplayGroups!));
            }
        }
        finally { restored.Close(); original.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("instrument id")]
    [InlineData("digest")]
    [InlineData("contract year")]
    public async Task UnreadableInputSurvivesSavingAndClearingReplayUntilExplicitReplacement(string field)
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var affected = original.InitialChart;
            var first = await OpenSelectedGroup(affected);
            var second = await OpenSelectedGroup(original.AddChart(picker: new Picker(fixture.Copy)));
            Assert.True(await first.Prepare(false, Start, 4));
            Assert.True(await second.Prepare(false, Start.AddSeconds(20)));
            var store = new WorkspaceStore(Path.ChangeExtension(fixture.Path, ".json"));
            await store.SaveAsync(original.Capture());
            JsonNode Chart(JsonNode root) => root["Windows"]![0]!["Tabs"]![0]!["Charts"]!.AsArray()
                .Single(c => (Guid)c!["Id"]! == affected.Id)!;
            var json = JsonNode.Parse(await File.ReadAllTextAsync(store.Path, TestContext.Current.CancellationToken))!;
            if (field == "contract year") Chart(json)["InputContractYear"] = "broken-year";
            else Chart(json)["Input"]![field == "digest" ? "Sha256" : "InstrumentId"] = "bad-id";
            await File.WriteAllTextAsync(store.Path, json.ToJsonString(), TestContext.Current.CancellationToken);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var (state, _) = await store.LoadAsync();
                Assert.NotNull(state);
                await restored.RestoreAsync(state);
                var member = restored.Charts.OfType<ChartDocument>().Single(c => c.Id == affected.Id);
                Assert.Null(member.Dataset);
                Assert.Null(member.Session.InputReference);
                Assert.Equal(second.Capture(), Assert.Single(restored.ReplayGroups).Capture());
                if (attempt == 0) Assert.True(member.CanClearSavedReplay);
                member.ClearSavedReplay();
                Assert.Contains("input", member.Notice);
                await store.SaveAsync(restored.Capture());
                var written = JsonNode.Parse(await File.ReadAllTextAsync(store.Path, TestContext.Current.CancellationToken))!;
                Assert.True(JsonNode.DeepEquals(Chart(json)["Input"], Chart(written)["Input"]));
                Assert.True(JsonNode.DeepEquals(Chart(json)["InputContractYear"], Chart(written)["InputContractYear"]));
            }
            var recovered = restored.Charts.OfType<ChartDocument>().Single(c => c.Id == affected.Id);
            await recovered.Session.RestoreAsync(affected.Session.InputReference!);
            Assert.NotNull(recovered.Dataset);
            Assert.Null(recovered.Notice);
            await store.SaveAsync(restored.Capture());
            var replaced = JsonNode.Parse(await File.ReadAllTextAsync(store.Path, TestContext.Current.CancellationToken))!;
            Assert.Equal(7u, (uint)Chart(replaced)["Input"]!["InstrumentId"]!);
            Assert.Equal(affected.Session.InputReference!.Sha256, (string?)Chart(replaced)["Input"]!["Sha256"]);
            Assert.Equal(2023, (int)Chart(replaced)["InputContractYear"]!);
        }
        finally { original.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task MembershipWaitsForInputReplacementWhileOtherMembersKeepTheirTransport()
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        var window = new Window();
        try
        {
            var group = await OpenSelectedGroup(workspace.InitialChart);
            var picker = new MutablePicker { Path = fixture.Copy };
            var chart = workspace.AddChart(picker: picker);
            await chart.Session.OpenAsync();
            var view = new ChartView(chart);
            window.Content = view;
            window.Show();
            var create = Control<Button>(view, "CreateReplayGroup");
            var join = Control<ComboBox>(view, "ReplayMembership");
            picker.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var replacement = chart.OpenInputAsync();
            Assert.True(chart.Session.IsBusy);
            Assert.False(create.IsEnabled);
            Assert.False(join.IsEnabled);
            chart.CreateReplayGroup();
            chart.JoinReplayGroup(group);
            Assert.Null(chart.Replay);
            workspace.InitialChart.StepReplay();
            await Until(() => workspace.InitialChart.Frame?.Cursor?.Record == 1);
            picker.Pending.SetResult(null);
            await replacement;
            Assert.True(create.IsEnabled && join.IsEnabled);
            chart.JoinReplayGroup(group);
            Assert.Same(group, chart.Replay);
        }
        finally { window.Close(); workspace.Close(); }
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
            await first.BeginPick(RangePick.First); first.Pick(first.Dataset!.Bars[0]); first.CreateReplayGroup();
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
            await chart.BeginPick(RangePick.First); chart.Pick(chart.Dataset!.Bars[0]); chart.CreateReplayGroup();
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

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopRetiresOnlyTheSupersededDepartureNotice(bool newerNotice)
    {
        using var fixture = new Fixture();
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        try
        {
            var departing = workspace.InitialChart;
            var group = await OpenSelectedGroup(departing);
            var peer = workspace.AddChart(picker: new Picker(fixture.Copy));
            await peer.Session.OpenAsync();
            peer.JoinReplayGroup(group);
            Assert.True(await group.Prepare(false, Start, 4));
            var context = new DeferredContinuation();
            var leave = context.Start(() => group.Leave(departing));
            var ready = await context.Posted.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Contains("Preparing independent", departing.Notice);
            if (newerNotice) departing.ReplayNotice("Choose a UTC time.");
            peer.Stop();
            Assert.Equal(newerNotice ? "Choose a UTC time." : null, departing.Notice);
            ready.Callback(ready.State);
            await leave;
            peer.StepReplay();
            await Until(() => peer.Frame?.Cursor?.Record == 1);
            Assert.Same(group, departing.Replay);
            Assert.Equal(newerNotice ? "Choose a UTC time." : null, departing.Notice);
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
            await chart.BeginPick(RangePick.First); chart.Pick(chart.Dataset!.Bars[0]);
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
                await first.BeginPick(RangePick.First);
                first.Pick(first.Dataset!.Bars[0]); first.Pick(first.Dataset.Bars[0]);
            }
            if (destination == 2) Assert.True(await group.Prepare(false, Start.AddSeconds(20)));
            var target = group.Capture();

            joining.CreateReplayGroup();
            await joining.BeginPick(RangePick.First);
            joining.Pick(joining.Dataset!.Bars[^1]); joining.Pick(joining.Dataset.Bars[^1]);
            await joining.BeginPick(RangePick.First);
            if (pick != "First") joining.Pick(joining.Dataset.Bars[0]);
            if (pick is "AdjustStart" or "AdjustEnd") await joining.BeginPick(Enum.Parse<RangePick>(pick));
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
            await joining.BeginPick(RangePick.First); joining.Pick(joining.Dataset!.Bars[0]);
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
        var peerWindow = new Window();
        try
        {
            var first = workspace.InitialChart;
            var second = workspace.AddChart(picker: new Picker(fixture.Copy));
            await first.Session.OpenAsync(); await second.Session.OpenAsync();
            first.CreateReplayGroup(); second.JoinReplayGroup(first.Replay!);
            var view = new ChartView(first);
            peerWindow.Content = view;
            peerWindow.Show();
            var overview = Control<Button>(view, "Overview");
            Assert.False(overview.IsEnabled);
            await first.BeginPick(RangePick.First);
            await second.BeginPick(RangePick.First);
            first.Pick(first.Dataset!.Bars[0]);
            second.SetTimeframe(ChartTimeframe.M30);
            first.Pick(first.Dataset.Bars[0]);
            Assert.Equal(RangePick.None, first.Picking);
            Assert.Equal(RangePick.None, second.Picking);
            Assert.Null(first.Selection); Assert.Null(second.Selection);

            await first.BeginPick(RangePick.First);
            first.Pick(first.Dataset.Bars[0]); first.Pick(first.Dataset.Bars[0]);
            var selection = first.Selection;
            await second.BeginPick(RangePick.AdjustEnd);
            Assert.True(overview.IsEffectivelyEnabled && overview.IsEffectivelyVisible);
            overview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(overview.IsEnabled);
            second.Pick(second.Dataset!.Bars[^1]);
            Assert.Equal(RangePick.None, second.Picking);
            Assert.Equal(selection, first.Selection);
            Assert.Equal(selection, second.Selection);
        }
        finally { peerWindow.Close(); workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task ReplacingLastMemberPublishesOneInstrumentAcrossCatalogAndStudyObservers()
    {
        using var fixture = new Fixture();
        var picker = new MutablePicker { Path = fixture.Path };
        var workspace = new WorkspaceController(picker: picker);
        try
        {
            var chart = workspace.InitialChart;
            var peer = workspace.AddChart();
            var owner = await OpenSelectedGroup(chart);
            Assert.True(await owner.Prepare(false, Start, 1));
            var vwap = chart.Studies.Add(VwapDefinition.Id);
            await chart.Studies.Pending;
            var oldResult = vwap.Result;
            Assert.NotNull(oldResult);
            var observations = new List<(string? Symbol, bool Overview, bool Independent, bool OldStudy)>();
            void Observe()
            {
                if (chart.Session.InputReference?.Symbol == "NQZ2023")
                    observations.Add((chart.Dataset?.Instrument.Symbol, chart.Frame is null, chart.Replay is null,
                        ReferenceEquals(oldResult, vwap.Result)));
            }
            peer.Changed += Observe;
            chart.Changed += Observe;
            chart.DatasetChanged += Observe;
            chart.Studies.Changed += Observe;
            var start = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
            using var replacement = new SyntheticMboFile(start, singleContract: true, end: start + 3600 * Second, symbol: "NQZ2023");
            replacement.Row('T', 'B', price: 500, size: 11, eventTime: start);
            picker.Path = Path.ChangeExtension(fixture.Path, "replacement.mbo.dbn.zst");
            await File.WriteAllBytesAsync(picker.Path, replacement.Compress(), TestContext.Current.CancellationToken);
            await chart.Session.OpenAsync();
            Assert.True(owner.IsDisposed);
            Assert.NotEmpty(observations);
            Assert.All(observations, published => Assert.Equal(("NQZ2023", true, true, false), published));
        }
        finally { workspace.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true, "missing mode")]
    [InlineData(true, "overview")]
    [InlineData(true, "group and member overview")]
    [InlineData(true, "missing cursor")]
    [InlineData(false, "missing mode")]
    [InlineData(false, "overview")]
    [InlineData(false, "missing cursor")]
    public async Task DamagedSavedBoundaryWithholdsHistoryAndRetainsPosition(bool grouped, string damage)
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var replay = await OpenSelectedGroup(original.InitialChart);
            Assert.True(await replay.Prepare(false, Start.AddSeconds(35), 4));
            if (!grouped) await replay.Leave(original.InitialChart);
            var store = new WorkspaceStore(Path.ChangeExtension(fixture.Path, ".json"));
            await store.SaveAsync(original.Capture());
            JsonObject Setup(JsonNode layout) => (grouped ? layout["ReplayGroups"]![0]!["Setup"] :
                layout["Windows"]![0]!["Tabs"]![0]!["Charts"]![0]!["Replay"])!.AsObject();
            var json = JsonNode.Parse(await File.ReadAllTextAsync(store.Path, TestContext.Current.CancellationToken))!;
            var damaged = Setup(json);
            if (damage is "overview" or "group and member overview") damaged["Replaying"] = false;
            else damaged.Remove(damage == "missing mode" ? "Replaying" : "Cursor");
            if (damage == "group and member overview")
                json["Windows"]![0]!["Tabs"]![0]!["Charts"]![0]!["Replay"]!["Replaying"] = false;
            await File.WriteAllTextAsync(store.Path, json.ToJsonString(), TestContext.Current.CancellationToken);
            var (state, _) = await store.LoadAsync();
            Assert.NotNull(state);
            var load = restored.RestoreAsync(state);
            var chart = Assert.IsType<ChartDocument>(Assert.Single(restored.Charts));
            var observed = new List<BarDataset?>();
            chart.DatasetChanged += () => observed.Add(chart.Dataset);
            chart.Changed += () => observed.Add(chart.Dataset);
            await load;
            Assert.NotEmpty(observed);
            Assert.All(observed, Assert.Null);
            Assert.Equal(PlaybackState.Failed, chart.Frame?.State);
            if (damage == "group and member overview") Assert.Same(chart.Replay, Assert.Single(restored.ReplayGroups));
            await store.SaveAsync(restored.Capture());
            var written = JsonNode.Parse(await File.ReadAllTextAsync(store.Path, TestContext.Current.CancellationToken))!;
            Assert.True(JsonNode.DeepEquals(damaged, Setup(written)));
            if (chart.CanClearSavedReplay) chart.ClearSavedReplay();
            else chart.Overview();
            Assert.NotNull(chart.Dataset);
            Assert.Null(chart.Frame);
        }
        finally { original.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task ExplicitNullCursorRestoresPausedBeforeTheFirstTiedEvent()
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var group = await OpenSelectedGroup(original.InitialChart);
            Assert.True(await group.Prepare(false, Start, 0));
            var store = new WorkspaceStore(Path.ChangeExtension(fixture.Path, ".json"));
            await store.SaveAsync(original.Capture());
            var json = JsonNode.Parse(await File.ReadAllTextAsync(store.Path, TestContext.Current.CancellationToken))!;
            var setup = json["ReplayGroups"]![0]!["Setup"]!.AsObject();
            Assert.True(setup.ContainsKey("Cursor"));
            Assert.Null(setup["Cursor"]);
            var (state, _) = await store.LoadAsync();
            Assert.NotNull(state);
            await restored.RestoreAsync(state);
            var member = Assert.Single(Assert.Single(restored.ReplayGroups).Members);
            Assert.Null(member.Frame!.Cursor);
            Assert.Equal(Start, member.Frame.Clock);
            Assert.Equal(PlaybackState.Paused, member.Frame.State);
            member.StepReplay();
            await Until(() => member.Frame?.Cursor?.Record == 1);
        }
        finally { original.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task UnreadableGroupCollectionSurvivesAlongsideNewGroupsUntilExplicitRecovery()
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var group = await OpenSelectedGroup(original.InitialChart);
            Assert.True(await group.Prepare(false, Start, 1));
            var independent = original.AddChart(picker: new Picker(fixture.Copy));
            await independent.Session.OpenAsync();
            var store = new WorkspaceStore(Path.ChangeExtension(fixture.Path, ".json"));
            await store.SaveAsync(original.Capture());
            var json = JsonNode.Parse(await File.ReadAllTextAsync(store.Path, TestContext.Current.CancellationToken))!;
            var raw = json["ReplayGroups"]![0]!.DeepClone();
            json["ReplayGroups"] = raw;
            await File.WriteAllTextAsync(store.Path, json.ToJsonString(), TestContext.Current.CancellationToken);
            Guid? newGroup = null;
            for (int pass = 0; pass < 3; pass++)
            {
                var (state, _) = await store.LoadAsync();
                Assert.NotNull(state);
                await restored.RestoreAsync(state);
                var member = restored.Charts.OfType<ChartDocument>().Single(c => c.Id == original.InitialChart.Id);
                Assert.Null(member.Dataset);
                Assert.True(member.CanClearSavedReplay);
                Assert.Contains("could not be read", member.Notice);
                var peer = restored.Charts.OfType<ChartDocument>().Single(c => c.Id == independent.Id);
                Assert.NotNull(peer.Dataset);
                if (pass == 1) { peer.CreateReplayGroup(); newGroup = peer.Replay!.GroupId; }
                if (pass == 2) { Assert.Equal(newGroup, peer.Replay!.GroupId); member.ClearSavedReplay(); }
                await store.SaveAsync(restored.Capture());
                var written = JsonNode.Parse(await File.ReadAllTextAsync(store.Path, TestContext.Current.CancellationToken))!;
                if (pass == 0) Assert.True(JsonNode.DeepEquals(raw, written["ReplayGroups"]));
                else
                {
                    Assert.Equal(newGroup, (Guid)Assert.Single(written["ReplayGroups"]!.AsArray())!["Id"]!);
                    Assert.True(JsonNode.DeepEquals(pass == 1 ? raw : null, written["UnreadableReplayGroups"]));
                }
            }
        }
        finally { original.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task SavedGroupWithOnlySourceIdAndFullContractRestoresAtItsBoundary()
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var group = await OpenSelectedGroup(original.InitialChart);
            Assert.True(await group.Prepare(false, Start, 1));
            var saved = original.Capture();
            var descriptor = Assert.Single(saved.ReplayGroups!);
            await restored.RestoreAsync(saved with { ReplayGroups = [descriptor with { Input = descriptor.Input with { Symbol = null } }] });
            Assert.Equal(group.GroupId, Assert.Single(restored.ReplayGroups).GroupId);
            Assert.Equal(group.Capture(), restored.ReplayGroups.Single().Capture());
        }
        finally { original.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("different contract")]
    [InlineData("different mode")]
    [InlineData("different interval")]
    [InlineData("different position")]
    public async Task RejectedMembershipKeepsTheChartsOwnSavedBoundaryAndOrphanedDescriptor(string difference)
    {
        using var es = new Fixture();
        using var nq = new Fixture(symbol: "NQZ2023");
        var original = new WorkspaceController(picker: new Picker(es.Path));
        var restored = new WorkspaceController();
        try
        {
            var group = await OpenSelectedGroup(original.InitialChart);
            Assert.True(await group.Prepare(false, Start, 1));
            var other = await OpenSelectedGroup(original.AddChart(picker: new Picker(difference == "different contract" ? nq.Path : es.Copy)));
            if (difference == "different interval")
            {
                other.SetSelection(other.Source.Day!.SelectRange(Start, Start.AddMinutes(10)));
                Assert.True(await other.Prepare(false, Start, 1));
            }
            if (difference == "different position") Assert.True(await other.Prepare(false, Start, 4));
            var saved = original.Capture();
            var members = saved.Windows.Single().Tabs.Single().Charts;
            members[0] = members[0] with { ReplayGroup = other.GroupId };
            var store = new WorkspaceStore(Path.ChangeExtension(es.Path, ".json"));
            await store.SaveAsync(saved);
            for (int pass = 0; pass < 2; pass++)
            {
                var (state, _) = await store.LoadAsync();
                Assert.NotNull(state);
                var loading = restored.RestoreAsync(state);
                var chart = restored.Charts.OfType<ChartDocument>().Single(c => c.Id == original.InitialChart.Id);
                var observations = new List<BarDataset?>();
                chart.DatasetChanged += () => observations.Add(chart.Dataset);
                chart.Changed += () => observations.Add(chart.Dataset);
                await loading;
                Assert.NotEmpty(observations);
                Assert.All(observations, Assert.Null);
                Assert.Equal(other.GroupId, chart.UnresolvedGroup);
                Assert.True(chart.CanClearSavedReplay);
                Assert.Equal(group.Capture(), chart.Capture().Replay);
                Assert.Equal(other.GroupId, Assert.Single(restored.ReplayGroups).GroupId);
                var capture = restored.Capture();
                Assert.Contains(group.CaptureGroup(), capture.ReplayGroups!);
                Assert.Contains(other.CaptureGroup(), capture.ReplayGroups!);
                await store.SaveAsync(capture);
            }
            restored.Charts.OfType<ChartDocument>().Single(c => c.Id == original.InitialChart.Id).ClearSavedReplay();
            Assert.Equal(other.GroupId, Assert.Single(restored.Capture().ReplayGroups!).Id);
        }
        finally { original.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task PlayingMembersAcrossWindowsSaveAndReopenAtOneClockAndCompleteEvent()
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var group = await OpenSelectedGroup(original.InitialChart);
            var tab = original.AddTab(original.ActiveWindow);
            var member = original.AddChart(tab, picker: new Picker(fixture.Copy));
            await member.Session.OpenAsync();
            member.JoinReplayGroup(group);
            original.DetachTab(tab);
            Assert.True(await group.Prepare(true, Start.AddSeconds(5)));
            var state = original.Capture();
            var setup = Assert.Single(state.ReplayGroups!).Setup;
            var copies = state.Windows.SelectMany(w => w.Tabs).SelectMany(t => t.Charts).ToArray();
            Assert.Equal(2, copies.Length);
            Assert.All(copies, chart => Assert.Equal(setup, chart.Replay));
            var store = new WorkspaceStore(Path.ChangeExtension(fixture.Path, ".json"));
            await store.SaveAsync(state);
            var (loaded, _) = await store.LoadAsync();
            Assert.NotNull(loaded);
            await restored.RestoreAsync(loaded);
            Assert.All(Assert.Single(restored.ReplayGroups).Members, chart =>
            {
                Assert.Equal(PlaybackState.Paused, chart.Frame!.State);
                Assert.Equal(setup.Clock, chart.Frame.Clock);
                Assert.Equal(setup.Cursor, chart.Frame.Cursor);
            });
        }
        finally { original.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task EarlierMemberSampleFromPlayingSaveAdoptsTheGroupBoundary()
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var group = await OpenSelectedGroup(original.InitialChart);
            Assert.True(await group.Prepare(false, Start, 1));
            var earlier = group.Capture();
            Assert.True(await group.Prepare(false, Start.AddSeconds(11), 7));
            var state = original.Capture();
            var members = state.Windows.Single().Tabs.Single().Charts;
            members[0] = members[0] with { Replay = earlier, ReplayOrigin = null };
            await restored.RestoreAsync(state);
            var reopened = Assert.Single(restored.ReplayGroups);
            Assert.Equal(group.Capture(), reopened.Capture());
            Assert.Equal(7, Assert.Single(reopened.Members).Frame!.Cursor?.Record);
        }
        finally { original.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task RangeControlWaitsForVerifiedMembershipBeforeTakingCandleClicks()
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        var window = new Window();
        try
        {
            var group = await OpenSelectedGroup(original.InitialChart);
            var hourly = original.AddChart(picker: new Picker(fixture.Copy));
            await hourly.Session.OpenAsync();
            hourly.SetTimeframe(ChartTimeframe.H1);
            hourly.JoinReplayGroup(group);
            var loading = restored.RestoreAsync(original.Capture());
            var member = restored.Charts.OfType<ChartDocument>().Single(c => c.Id == hourly.Id);
            var view = new ChartView(member);
            window.Content = view;
            window.Show();
            var select = Control<Button>(view, "SelectRange");
            bool? enabledWhilePending = null;
            member.Changed += BeginWhilePending;
            void BeginWhilePending()
            {
                if (member.Source is null || member.IsRestoring || member.Replay is not null) return;
                member.Changed -= BeginWhilePending;
                enabledWhilePending = select.IsEnabled;
                Assert.True(member.BeginPick(RangePick.First).IsCompletedSuccessfully);
            }
            await loading;
            Assert.False(enabledWhilePending);
            Assert.Equal(RangePick.None, member.Picking);
            member.Pick(member.Dataset!.Bars[0]);
            Assert.Equal(group.Selection, Assert.Single(restored.ReplayGroups).Selection);
            Assert.True(select.IsEnabled);
        }
        finally { window.Close(); original.Close(); restored.Close(); }
    }

    [AvaloniaFact]
    public async Task InvalidSeekAndRejectedJoinShowTheirOwnMessagesUntilCorrected()
    {
        using var fixture = new Fixture();
        using var otherRevision = new Fixture(extended: true);
        var workspace = new WorkspaceController(picker: new Picker(fixture.Path));
        var window = new Window();
        try
        {
            var chart = workspace.InitialChart;
            var group = await OpenSelectedGroup(chart);
            var other = await OpenSelectedGroup(workspace.AddChart(picker: new Picker(otherRevision.Path)));
            Assert.True(await group.Prepare(false, Start, 1));
            var view = new ChartView(chart);
            window.Content = view;
            window.Show();
            var input = Control<TextBox>(view, "SeekUtc");
            var seek = Control<Button>(view, "SeekReplay");
            bool Shows(string text) => Control<Button>(view, "ChartStatus").IsVisible &&
                AutomationProperties.GetName(Control<Button>(view, "ChartStatus"))!.Contains(text, StringComparison.Ordinal);
            const string prompt = "Enter a UTC time within the selected interval.";
            input.Text = "2023-11-14T12:00:34.999999999Z";
            seek.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(Shows("100 ns"));
            Assert.Equal(PlaybackState.Paused, chart.Frame?.State);
            Assert.Equal(1, chart.Frame?.Cursor?.Record);
            input.Text = "";
            seek.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(Shows(prompt));
            var membership = Control<ComboBox>(view, "ReplayMembership");
            membership.SelectedItem = membership.Items.Single(item => item?.ToString() == other.Name);
            Assert.Same(group, chart.Replay);
            Assert.Equal(1, chart.Frame?.Cursor?.Record);
            var rejection = Assert.IsType<string>(chart.Notice);
            Assert.Contains("recording revision", rejection);
            Assert.True(Shows(rejection));
            Assert.True(Shows(prompt));
            input.Text = "2023-11-14T12:00:35Z";
            seek.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => chart.Frame?.State == PlaybackState.Paused && chart.Frame.Clock == Start.AddSeconds(35));
            Assert.False(Shows(prompt));
            Assert.True(Shows(rejection));
        }
        finally { window.Close(); workspace.Close(); }
    }

    [AvaloniaFact]
    public async Task VersionTwoChartWithoutAMembershipFieldReopensIndependently()
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            await original.InitialChart.Session.OpenAsync();
            var store = new WorkspaceStore(Path.ChangeExtension(fixture.Path, ".json"));
            await store.SaveAsync(original.Capture());
            var layout = JsonNode.Parse(await File.ReadAllTextAsync(store.Path, TestContext.Current.CancellationToken))!.AsObject();
            layout["Version"] = 2;
            layout.Remove("ReplayGroups");
            var saved = layout["Windows"]![0]!["Tabs"]![0]!["Charts"]![0]!.AsObject();
            saved.Remove("ReplayGroup");
            saved.Remove("Replay");
            await File.WriteAllTextAsync(store.Path, layout.ToJsonString(), TestContext.Current.CancellationToken);
            var (state, _) = await store.LoadAsync();
            Assert.NotNull(state);
            await restored.RestoreAsync(state);
            var chart = Assert.IsType<ChartDocument>(Assert.Single(restored.Charts));
            Assert.False(chart.CanClearSavedReplay);
            Assert.Null(chart.Replay);
            Assert.Equal(18, chart.Dataset!.Bars.Single().Volume);
        }
        finally { original.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, false, false)]
    public async Task RedirectedMemberRetainsItsTiedBoundaryWhileBothGroupsRemainLive(bool legacy, bool toIndependent, bool hasSymbol = true)
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var first = await OpenSelectedGroup(original.InitialChart);
            var moving = original.AddChart(picker: new Picker(fixture.Copy));
            await moving.Session.OpenAsync();
            moving.JoinReplayGroup(first);
            var second = await OpenSelectedGroup(original.AddChart(picker: new Picker(fixture.Path)));
            Assert.True(await first.Prepare(false, Start, 4));
            Assert.True(await second.Prepare(false, Start, 1));
            var store = new WorkspaceStore(Path.ChangeExtension(fixture.Path, ".json"));
            await store.SaveAsync(original.Capture());
            var json = JsonNode.Parse(await File.ReadAllTextAsync(store.Path, TestContext.Current.CancellationToken))!;
            var raw = json["Windows"]![0]!["Tabs"]![0]!["Charts"]!.AsArray().Single(c => (Guid)c!["Id"]! == moving.Id)!.AsObject();
            if (legacy) raw.Remove("ReplayOrigin");
            if (!hasSymbol) raw["Input"]!.AsObject().Remove("Symbol");
            raw["ReplayGroup"] = toIndependent ? null : second.GroupId;
            await File.WriteAllTextAsync(store.Path, json.ToJsonString(), TestContext.Current.CancellationToken);
            for (int pass = 0; pass < 2; pass++)
            {
                var (state, _) = await store.LoadAsync();
                Assert.NotNull(state);
                await restored.RestoreAsync(state);
                var member = restored.Charts.OfType<ChartDocument>().Single(c => c.Id == moving.Id);
                Assert.Null(member.Dataset);
                Assert.True(member.CanClearSavedReplay);
                Assert.Null(member.Replay);
                Assert.Equal(first.Capture(), member.Capture().Replay);
                Assert.Equal(2, restored.ReplayGroups.Count);
                Assert.All(restored.ReplayGroups, g => Assert.Single(g.Members));
                await store.SaveAsync(restored.Capture());
            }
        }
        finally { original.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReturningMemberFollowsItsOwnGroupAcrossASecondGroupsMatchingOldBoundary(bool legacy)
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var first = await OpenSelectedGroup(original.InitialChart);
            var moving = original.AddChart(picker: new Picker(fixture.Copy));
            await moving.Session.OpenAsync();
            moving.JoinReplayGroup(first);
            var second = await OpenSelectedGroup(original.AddChart(picker: new Picker(fixture.Path)));
            Assert.True(await first.Prepare(false, Start, 1));
            Assert.True(await second.Prepare(false, Start, 1));
            var store = new WorkspaceStore(Path.ChangeExtension(fixture.Path, ".json"));
            await store.SaveAsync(original.Capture());
            if (legacy)
            {
                var json = JsonNode.Parse(await File.ReadAllTextAsync(store.Path, TestContext.Current.CancellationToken))!;
                foreach (var member in json["Windows"]![0]!["Tabs"]![0]!["Charts"]!.AsArray()) member!.AsObject().Remove("ReplayOrigin");
                await File.WriteAllTextAsync(store.Path, json.ToJsonString(), TestContext.Current.CancellationToken);
            }
            File.Delete(fixture.Copy);
            await restored.RestoreAsync((await store.LoadAsync()).State!);
            var live = restored.ReplayGroups.Single(g => g.GroupId == first.GroupId);
            live.SetSelection(live.Source.Day!.SelectRange(Start, Start.AddMinutes(10)));
            Assert.True(await live.Prepare(false, Start, 4));
            var expected = live.Capture();
            await store.SaveAsync(restored.Capture());
            File.Copy(fixture.Path, fixture.Copy);
            await restored.RestoreAsync((await store.LoadAsync()).State!);
            var returned = restored.Charts.OfType<ChartDocument>().Single(c => c.Id == moving.Id);
            Assert.Equal(first.GroupId, returned.Replay?.GroupId);
            Assert.Equal(expected, returned.Capture().Replay);
            Assert.Equal(second.Capture(), restored.ReplayGroups.Single(g => g.GroupId == second.GroupId).Capture());
        }
        finally { original.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("missing setup")]
    [InlineData("clock")]
    [InlineData("origin")]
    public async Task UnreadableMemberDataSurvivesReopeningAlongsideItsVerifiedGroup(string field)
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var first = await OpenSelectedGroup(original.InitialChart);
            var member = original.AddChart(picker: new Picker(fixture.Copy));
            await member.Session.OpenAsync();
            member.JoinReplayGroup(first);
            Assert.True(await first.Prepare(false, Start, 4));
            var store = new WorkspaceStore(Path.ChangeExtension(fixture.Path, ".json"));
            await store.SaveAsync(original.Capture());
            JsonObject Member(JsonNode layout) => layout["Windows"]![0]!["Tabs"]![0]!["Charts"]!.AsArray()
                .Single(c => (Guid)c!["Id"]! == member.Id)!.AsObject();
            var json = JsonNode.Parse(await File.ReadAllTextAsync(store.Path, TestContext.Current.CancellationToken))!;
            var damaged = Member(json);
            if (field == "missing setup") damaged.Remove("Replay");
            else if (field == "clock") damaged["Replay"]!["Clock"] = "broken-clock";
            else damaged["ReplayOrigin"] = "unreadable-origin";
            await File.WriteAllTextAsync(store.Path, json.ToJsonString(), TestContext.Current.CancellationToken);
            for (int pass = 0; pass < 2; pass++)
            {
                await restored.RestoreAsync((await store.LoadAsync()).State!);
                var chart = restored.Charts.OfType<ChartDocument>().Single(c => c.Id == member.Id);
                Assert.Null(chart.Dataset);
                Assert.Null(chart.Replay);
                Assert.True(chart.CanClearSavedReplay);
                Assert.Equal(4, Assert.Single(Assert.Single(restored.ReplayGroups).Members).Frame!.Cursor?.Record);
                await store.SaveAsync(restored.Capture());
                var written = Member(JsonNode.Parse(await File.ReadAllTextAsync(store.Path, TestContext.Current.CancellationToken))!);
                Assert.Equal(damaged.ContainsKey("Replay"), written.ContainsKey("Replay"));
                Assert.True(JsonNode.DeepEquals(damaged["Replay"], written["Replay"]));
                Assert.True(JsonNode.DeepEquals(damaged["ReplayOrigin"], written["ReplayOrigin"]));
            }
        }
        finally { original.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, true)]
    public async Task FailedGroupVerificationPreservesEachMemberCopyUntilRecovery(bool emptyCopy, bool offset = false)
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var group = await OpenSelectedGroup(original.InitialChart);
            var peer = original.AddChart(picker: new Picker(fixture.Copy));
            await peer.Session.OpenAsync();
            peer.JoinReplayGroup(group);
            Assert.True(await group.Prepare(false, Start, 1));
            var workspace = original.Capture();
            var valid = group.Capture();
            var broken = offset ? valid with { Clock = Start.ToOffset(TimeSpan.FromHours(1)) }
                : valid with { Cursor = valid.Cursor!.Value with { Record = 2 } };
            if (emptyCopy)
            {
                var charts = workspace.Windows.Single().Tabs.Single().Charts;
                int index = charts.FindIndex(c => c.Id == peer.Id);
                charts[index] = charts[index] with { Replay = null };
            }
            var descriptor = Assert.Single(workspace.ReplayGroups!);
            var store = new WorkspaceStore(Path.ChangeExtension(fixture.Path, ".json"));
            await store.SaveAsync(workspace with { ReplayGroups = [descriptor with { Setup = broken }] });
            for (int pass = 0; pass < 2; pass++)
            {
                await restored.RestoreAsync((await store.LoadAsync()).State!);
                var failed = Assert.Single(restored.ReplayGroups);
                Assert.All(failed.Members, c => Assert.Equal(PlaybackState.Failed, c.Frame?.State));
                var saved = restored.Capture();
                var persistedGroup = Assert.Single(saved.ReplayGroups!).Setup;
                Assert.Equal(broken, persistedGroup);
                Assert.Equal(broken.Clock?.Offset, persistedGroup.Clock?.Offset);
                foreach (var member in saved.Windows.Single().Tabs.Single().Charts)
                {
                    if (emptyCopy && member.Id == peer.Id) Assert.Null(member.Replay);
                    else
                    {
                        Assert.Equal(valid, member.Replay);
                        Assert.Equal(TimeSpan.Zero, member.Replay?.Clock?.Offset);
                    }
                }
                await store.SaveAsync(saved);
            }
            var recovered = Assert.Single(restored.ReplayGroups);
            recovered.Overview();
            Assert.All(restored.Capture().Windows.Single().Tabs.Single().Charts, c => Assert.Equal(recovered.Capture(), c.Replay));
        }
        finally { original.Close(); restored.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("mode")]
    [InlineData("clock")]
    [InlineData("range")]
    [InlineData("incomplete event")]
    [InlineData("event metadata")]
    [InlineData("future event")]
    [InlineData("clock offset")]
    public async Task InvalidMemberRecoveryBoundaryStaysIsolatedFromVerifiedPeers(string damage)
    {
        using var fixture = new Fixture();
        var original = new WorkspaceController(picker: new Picker(fixture.Path));
        var restored = new WorkspaceController();
        try
        {
            var group = await OpenSelectedGroup(original.InitialChart);
            var peer = original.AddChart(picker: new Picker(fixture.Copy));
            await peer.Session.OpenAsync();
            peer.JoinReplayGroup(group);
            Assert.True(await group.Prepare(false, Start, 1));
            var saved = original.Capture();
            var valid = group.Capture();
            var cursor = valid.Cursor!.Value;
            Assert.True(await group.Prepare(false, Start.AddSeconds(35), 8));
            var invalid = damage switch
            {
                "mode" => valid with { Replaying = false },
                "clock" => valid with { Clock = null },
                "range" => valid with { Selection = valid.Selection! with { ThroughRecord = 0 } },
                "incomplete event" => valid with { Cursor = cursor with { Record = 2 } },
                "event metadata" => valid with { Cursor = cursor with { Sequence = cursor.Sequence + 1 } },
                "future event" => group.Capture() with { Clock = Start },
                "clock offset" => valid with { Clock = Start.ToOffset(TimeSpan.FromHours(1)) },
                _ => throw new ArgumentOutOfRangeException(nameof(damage))
            };
            var charts = saved.Windows.Single().Tabs.Single().Charts;
            int index = charts.FindIndex(c => c.Id == peer.Id);
            charts[index] = charts[index] with { Replay = invalid };
            var store = new WorkspaceStore(Path.ChangeExtension(fixture.Path, ".json"));
            await store.SaveAsync(saved);
            for (int pass = 0; pass < 2; pass++)
            {
                var loading = restored.RestoreAsync((await store.LoadAsync()).State!);
                var rejected = restored.Charts.OfType<ChartDocument>().Single(c => c.Id == peer.Id);
                var observed = new List<BarDataset?>();
                rejected.Changed += () => observed.Add(rejected.Dataset);
                await loading;
                Assert.NotEmpty(observed);
                Assert.All(observed, Assert.Null);
                Assert.True(rejected.CanClearSavedReplay);
                Assert.Equal(invalid, rejected.Capture().Replay);
                Assert.Equal(valid, Assert.Single(Assert.Single(restored.ReplayGroups).Members).Capture().Replay);
                await store.SaveAsync(restored.Capture());
            }
        }
        finally { restored.Close(); original.Close(); }
    }

    private sealed class MutablePicker : ICsvFilePicker
    {
        internal string? Path { get; set; }
        internal TaskCompletionSource<CsvFile?>? Pending { get; set; }
        public Task<CsvFile?> PickAsync() => Pending?.Task ??
            (Path is { } path ? new Picker(path).PickAsync() : Task.FromResult<CsvFile?>(null));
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
        public Fixture(bool extended = false, string symbol = "ESZ2023")
        {
            ulong start = (ulong)(Start - DateTimeOffset.UnixEpoch).Ticks * 100;
            using var file = new SyntheticMboFile(start, singleContract: true, end: start + 3600 * Second, symbol: symbol);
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
