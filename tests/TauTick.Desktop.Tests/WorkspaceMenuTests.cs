using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Dock.Model.Controls;
using TauTick.Desktop.Workspace;
using TauTick.MarketData;
using TauTick.Studies;
using TauTick.UI;

namespace TauTick.Desktop.Tests;

public sealed partial class WorkspaceReplayTests
{
    private static async Task ChooseWorkspace(MainWindow window, bool save, string? name, Action? beforeChoice = null)
    {
        var header = window.GetVisualDescendants().OfType<WindowHeader>().Single();
        header.FindControl<MenuItem>(save ? "SaveWorkspace" : "LoadWorkspace")!
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Until(() => window.OwnedWindows.OfType<WorkspaceDialog>().Any());
        var dialog = window.OwnedWindows.OfType<WorkspaceDialog>().Single();
        if (save) dialog.FindControl<TextBox>("WorkspaceName")!.Text = name;
        else if (name is not null) dialog.FindControl<ListBox>("SavedWorkspaces")!.SelectedItem = name;
        var action = dialog.FindControl<Button>(name is null ? "CancelWorkspace" : "ConfirmWorkspace")!;
        await Until(() => action.IsEnabled);
        beforeChoice?.Invoke();
        if (!save && name is not null)
        {
            Assert.True(dialog.FindControl<ListBox>("SavedWorkspaces")!.Focus());
            dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        }
        else action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => !window.Controller.PersistenceBusy);
    }

    [AvaloniaTheory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(false, "RetryWorkspaceSave")]
    [InlineData(false, "CloseWithoutSaving")]
    public async Task ExitFromAnotherWindowDuringLoadAppliesToTheResult(bool cancel, string? recovery)
    {
        var directory = Directory.CreateTempSubdirectory();
        var store = new WorkspaceStore(Path.Combine(directory.FullName, "active.json"));
        var original = new MainWindow(store: store);
        original.Show();
        var owner = original.Controller;
        try
        {
            await Until(() => !owner.PersistenceBusy);
            var tab = owner.SelectedTab!;
            var extra = owner.DetachTab(owner.AddTab(original.Model, "Saved companion")).Host!;
            await ChooseWorkspace(original, true, "Saved");
            extra.Close();
            var receiver = owner.DetachTab(tab).Host!;
            await WorkspaceTestUi.Ready(receiver);
            owner.Rename(tab, "Unsaved");
            File.Delete(store.Path);
            if (recovery is not null) Directory.CreateDirectory(store.Path);
            await ChooseWorkspace(receiver, false, cancel ? null : "Saved", () =>
            {
                var header = original.GetVisualDescendants().OfType<WindowHeader>().Single();
                header.FindControl<MenuItem>("ExitApplication")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.True(original.IsVisible && receiver.IsVisible && owner.PersistenceBusy);
            });
            if (recovery is not null)
            {
                Assert.False(original.IsVisible);
                Assert.True(receiver.IsVisible);
                Assert.Equal(2, owner.Windows.Count);
                var button = receiver.GetVisualDescendants().OfType<Button>()
                    .Single(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == recovery);
                Assert.True(button.IsVisible);
                Directory.Delete(store.Path);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            await Until(() => owner.IsClosed);
            Assert.False(original.IsVisible || receiver.IsVisible);
            if (recovery == "CloseWithoutSaving")
            {
                Assert.False(File.Exists(store.Path));
                return;
            }
            var saved = (await store.LoadAsync()).State!;
            Assert.Equal(2, saved.Windows.Count);
            Assert.Equal(!cancel, saved.Windows.Any(w => w.Id == extra.Model.Id));
            var persisted = saved.Windows.SelectMany(w => w.Tabs).Single(t => t.Id == tab.Id);
            Assert.Equal(cancel ? "Unsaved" : "Tab 1", persisted.Name);
            Assert.Equal(owner.InitialChart.Id, Assert.Single(persisted.Charts).Id);
        }
        finally { owner.Close(); directory.Delete(true); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TitleBarCloseDuringAnotherWindowsLoadOnlyClosesTheOriginalHost(bool cancel)
    {
        var directory = Directory.CreateTempSubdirectory();
        var store = new WorkspaceStore(Path.Combine(directory.FullName, "active.json"));
        var original = new MainWindow(store: store);
        original.Show();
        var owner = original.Controller;
        try
        {
            await Until(() => !owner.PersistenceBusy);
            await ChooseWorkspace(original, true, "Saved");
            var receiver = owner.DetachTab(owner.SelectedTab!).Host!;
            await ChooseWorkspace(receiver, false, cancel ? null : "Saved", () =>
            {
                original.Close();
                Assert.True(original.IsVisible);
            });
            await Until(() => !original.IsVisible);
            Assert.False(owner.IsClosed);
            Assert.True(receiver.IsVisible);
            Assert.Same(receiver, Assert.Single(owner.Windows).Host);
        }
        finally { owner.Close(); directory.Delete(true); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TitleBarCloseAfterRecoveringFromFailedExitClosesOnlyItsWindow(bool save)
    {
        var directory = Directory.CreateTempSubdirectory();
        var store = new WorkspaceStore(Path.Combine(directory.FullName, "active.json"));
        var original = new MainWindow(store: store);
        original.Show();
        var owner = original.Controller;
        try
        {
            await Until(() => !owner.PersistenceBusy);
            var receiver = owner.DetachTab(owner.AddTab(original.Model, "Companion")).Host!;
            await ChooseWorkspace(original, true, "Saved");
            File.Delete(store.Path);
            Directory.CreateDirectory(store.Path);
            await ChooseWorkspace(receiver, false, "Saved", () => _ = original.ExitAsync());
            Assert.False(original.IsVisible);
            var retry = receiver.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "RetryWorkspaceSave");
            Assert.True(retry.IsVisible);

            Directory.Delete(store.Path);
            await ChooseWorkspace(receiver, save, "Saved");
            Assert.False(retry.IsVisible);
            var other = owner.Windows.Single(w => w.Host != receiver).Host!;
            await ChooseWorkspace(other, false, null, receiver.Close);
            await Until(() => !receiver.IsVisible);
            Assert.Same(other, Assert.Single(owner.Windows).Host);
            Assert.True(other.IsVisible);
        }
        finally { owner.Close(); directory.Delete(true); }
    }

    [AvaloniaFact]
    public async Task MenuLoadClosesPlayingWorkspaceAndRestoresSplitWindowsStudiesAndPausedCursor()
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "invented.mbo.dbn.zst");
        File.Copy(PriceFixture, path);
        var store = new WorkspaceStore(Path.Combine(directory.FullName, "active.json"));
        var host = new MainWindow(store: store);
        host.Show();
        var workspace = host.Controller;
        try
        {
            await WorkspaceTestUi.Ready(host);
            await Until(() => !workspace.PersistenceBusy);
            await ChooseWorkspace(host, true, "B");
            var tab = workspace.SelectedTab!;
            var left = workspace.InitialChart;
            await OpenPriceFixture(left, path);
            left.SetTimeframe(ChartTimeframe.M1);
            var study = left.Studies.Add(VwapDefinition.Id);
            await left.Studies.Pending;
            left.CreateReplayGroup();
            var replay = Assert.Single(workspace.ReplayGroups);
            replay.SetSelection(left.Source!.Day!.SelectRange(Start, Start.AddMinutes(1)));
            Assert.True(await replay.Prepare(false, Start.AddSeconds(2), 9));
            left.SetViewport(left.Extent, new(96, 103));
            var paused = left.Frame;
            var input = left.Session.InputReference;
            host.GetVisualDescendants().OfType<ContentTabBar>().Single().FindControl<MenuItem>("NewChart")!
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Same(left, tab.Charts[left.Id]);
            Assert.Same(paused, left.Frame);
            Assert.Same(study, Assert.Single(left.Studies.Instances));
            var right = (ChartDocument)workspace.ActiveChart!;
            Assert.Null(right.Replay);
            Assert.Empty(right.Studies.Instances);
            var panes = WorkspaceDockFactory.Walk(tab.Root).OfType<IDocumentDock>().ToArray();
            panes[0].Proportion = .35;
            panes[1].Proportion = .65;
            var other = workspace.AddTab(host.Model, split: true);
            workspace.AddWidget(other);
            var detached = workspace.DetachTab(other);
            var secondTab = workspace.AddTab(detached, "Second");
            workspace.SelectTab(detached, other);
            await WorkspaceTestUi.Ready(detached.Host!, "ChooseWidget");
            await WorkspaceTestUi.Ready(host);
            host.Activate();
            Assert.True(left.LatestChart.Focus());
            Assert.Same(left, workspace.ActiveChart);
            await ChooseWorkspace(host, true, "A");
            var saved = (await store.Named("A").LoadAsync()).State!;
            Assert.Equal(host.Model.Id, saved.ActiveWindow);
            Assert.Equal(left.Id, saved.ActiveChart);
            Assert.Equal(left.Id, saved.Windows[0].Tabs[0].Layout.FocusedView);
            workspace.Rename(tab, "Unsaved");
            await ChooseWorkspace(host, false, null);
            Assert.Equal("Unsaved", tab.Name);
            Assert.Same(paused, left.Frame);
            await File.WriteAllTextAsync(store.Named("Broken").Path, """{"Name":"Broken","Version":3,"Windows":[]}""",
                TestContext.Current.CancellationToken);
            await ChooseWorkspace(host, false, "Broken");
            Assert.Equal("Unsaved", tab.Name);
            Assert.Contains(host.GetVisualDescendants().OfType<TextBlock>(), t => t.Name == "WorkspaceStatus"
                && t.Text!.Contains("current arrangement was kept"));
            Assert.Same(left, workspace.ActiveChart);
            Assert.Equal(2, workspace.Windows.Count);
            left.Play();
            await Until(() => left.Frame?.State == PlaybackState.Playing);
            await ChooseWorkspace(host, false, "B");
            Assert.True(replay.IsDisposed);
            Assert.Empty(workspace.ReplayGroups);
            Assert.True(left.IsClosed && right.IsClosed);
            Assert.False(detached.Host!.IsVisible);
            Assert.Single(workspace.Windows);
            Assert.Null(workspace.ActiveChart!.Dataset);
            await ChooseWorkspace(host, false, "A");
            Assert.Equal(2, workspace.Windows.Count);
            Assert.Equal([other.Id, secondTab.Id], workspace.Windows[1].Tabs.Select(t => t.Id));
            Assert.Equal(other.Id, workspace.Windows[1].SelectedTabId);
            Assert.Equal(host.Model, workspace.ActiveWindow);
            Assert.Equal(left.Id, workspace.SelectedTab!.ActiveChartId);
            await WorkspaceTestUi.Ready(workspace.Windows[1].Host!, "ChooseWidget");
            var restored = Assert.IsType<ChartDocument>(workspace.ActiveChart);
            Assert.Equal(left.Id, restored.Id);
            Assert.Equal(input, restored.Session.InputReference);
            Assert.Equal(new TauTick.Charting.ChartPriceRange(96, 103), restored.ManualPriceRange);
            Assert.Equal(ChartTimeframe.M1, restored.Source!.Timeframe);
            Assert.Equal(PlaybackState.Paused, restored.Frame!.State);
            Assert.Equal(paused!.Cursor, restored.Frame.Cursor);
            Assert.Single(restored.Studies.Instances);
            Assert.Equal(.35, WorkspaceDockFactory.Walk(workspace.SelectedTab!.Root).OfType<IDocumentDock>().First().Proportion, 2);
            await host.ExitAsync();
            Assert.True(workspace.IsClosed);
            File.Delete(path);
            var restarted = new MainWindow(store: store);
            restarted.Show();
            try
            {
                await Until(() => !restarted.Controller.PersistenceBusy && restarted.Controller.Windows.Count == 2);
                var missing = Assert.IsType<ChartDocument>(restarted.Controller.ActiveChart);
                Assert.Equal(left.Id, missing.Id);
                Assert.Equal(input, missing.Capture().Input);
                Assert.Contains(restarted.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.Name == "DatasetSummary" && t.Text == "Recording unavailable · invented.mbo.dbn.zst");
                Assert.True(restarted.Controller.ActivateChart(right.Id));
            }
            finally { restarted.Controller.Close(); }
        }
        finally { workspace.Close(); directory.Delete(true); }
    }
}
