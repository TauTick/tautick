using Avalonia;
using Avalonia.Input;
using Dock.Model.Controls;

namespace TauTick.Desktop.Workspace;

internal sealed partial class WorkspaceController
{
    // A held key can start in a different window from the pointer press.
    internal HashSet<Key> HeldConfirmationKeys { get; } = [];

    internal bool InsertChart(ContentTab source, Guid chart, WorkspaceWindow destination, int index)
    {
        if (destination.Tabs.Count >= WorkspaceStore.TabLimit) return false;
        var tab = new ContentTab(this, Guid.NewGuid(), $"Tab {destination.Tabs.Count + 1}", true);
        if (DockTransfer.Plan(source, chart, tab, null, DockSide.Center) is not { } plan) return false;
        destination.Tabs.Insert(Math.Clamp(index, 0, destination.Tabs.Count), tab);
        CommitDock(source, chart, tab, plan);
        return true;
    }

    internal void DetachChart(ContentTab source, Guid chart, PixelPoint position)
    {
        // Validate extraction before allocating a native window. Even a rejected
        // drop from a legacy layout must leave every window with a usable tab.
        var tab = new ContentTab(this, Guid.NewGuid(), "Tab 1", true);
        if (DockTransfer.Plan(source, chart, tab, null, DockSide.Center) is not { } plan) return;
        var window = Owner(source);
        var bounds = window.Host?.CaptureGeometry() ?? window.Geometry;
        var destination = NewWindow(bounds with { X = position.X, Y = position.Y, Maximized = false }, false);
        destination.Tabs.Add(tab);
        CommitDock(source, chart, tab, plan);
        destination.Host?.Show();
        destination.Host?.Activate();
    }

    internal bool Dock(ContentTab source, Guid? chart, ContentTab target, IDocumentDock? pane, DockSide side)
    {
        if (IsClosed || !Tabs.Contains(source) || !Tabs.Contains(target) ||
            DockTransfer.Plan(source, chart, target, pane, side) is not { } plan) return false;
        CommitDock(source, chart, target, plan);
        return true;
    }

    private void CommitDock(ContentTab source, Guid? chart, ContentTab target, DockTransfer plan)
    {
        var from = Owner(source);
        var to = Owner(target);
        var focus = chart ?? source.ActiveChartId ?? target.ActiveChartId;
        // Dock may report transient focus as presenters are removed or initialized.
        // Publish only the final ownership and selection to the chart host.
        _selecting = true;
        try
        {
            from.Host?.ReleaseContent();
            if (from != to) to.Host?.ReleaseContent();
            if (source != target)
            {
                var documents = chart is { } id ? [source.Charts[id]] : source.Charts.Values.ToArray();
                foreach (var document in documents)
                {
                    document.HostChanged();
                    document.Changed -= source.TitleUpdates[document.Id];
                    source.TitleUpdates.Remove(document.Id);
                    source.Charts.Remove(document.Id);
                    source.Views.Remove(document.Id);
                    AddDocument(target, document);
                }
                if (plan.Remaining is { } remaining)
                {
                    Rebuild(source, remaining, source.ActiveChartId == chart ? null : source.ActiveChartId);
                }
                else
                {
                    var index = from.Tabs.IndexOf(source);
                    from.Tabs.RemoveAt(index);
                    source.Close(); // All live documents now belong to the receiving tab.
                    if (from.Tabs.Count == 0) from.Tabs.Add(new(this, Guid.NewGuid(), "Tab 1", true));
                    if (from.SelectedTabId == source.Id) from.SelectedTabId = from.Tabs[Math.Min(index, from.Tabs.Count - 1)].Id;
                }
            }
            Rebuild(target, plan.Destination, focus);
            SelectTab(to, target);
        }
        finally { _selecting = false; }
        to.Host?.Activate();
        to.Host?.FocusAfterLayout(target);
    }

    private static void Rebuild(ContentTab tab, LayoutNode root, Guid? focus)
    {
        tab.ReleaseSurface();
        tab.Root = tab.Factory.Restore(new(root, [], focus), tab.Views);
        tab.ActiveChartId = WorkspaceDockFactory.VisibleDocument(tab.Root);
    }
}
