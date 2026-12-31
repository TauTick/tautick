using Avalonia;
using Dock.Model.Controls;

namespace TauTick.Desktop.Workspace;

internal enum DockSide { Left, Right, Top, Bottom, Center }

/// <summary>Plan against copies of the two layout trees. Chart state and live Dock
/// presenters are untouched until a valid drop (or a selector choice) commits.</summary>
internal sealed record DockTransfer(LayoutNode? Remaining, LayoutNode Destination, LayoutNode Inserted)
{
    internal static DockTransfer? Plan(ContentTab source, Guid? chart, ContentTab target,
        IDocumentDock? pane, DockSide side)
    {
        if (chart is null && (source == target || side == DockSide.Center)) return null;
        if (chart is { } id && !source.Charts.ContainsKey(id)) return null;
        var root = WorkspaceDockFactory.CaptureTree(target.Root);
        var index = pane is null ? -1 : WorkspaceDockFactory.Walk(target.Root).OfType<IDocumentDock>().ToList().IndexOf(pane);
        if (pane is not null && index < 0) return null;
        LayoutNode? remaining = null;
        LayoutNode moved;
        if (chart is { } key)
        {
            var original = source == target ? root : WorkspaceDockFactory.CaptureTree(source.Root);
            if (!HasDividers(original)) return null;
            var groups = Groups(original).ToList();
            var from = groups.FindIndex(group => group.Children.Any(view => view.ViewId == key));
            if (from < 0) return null;
            var group = groups[from];
            moved = new("tabs", null, null, false, 0, [group.Children.Single(view => view.ViewId == key)]);
            if (source == target)
            {
                if (index == from && (side == DockSide.Center || group.Children.Count == 1)) return null;
                if (group.Children.Count == 1 && index > from) index--;
                if (groups.Count == 1 && group.Children.Count == 1) return null;
                root = Remove(root, key)!;
            }
            else
            {
                remaining = source.Charts.Count == 1
                    ? original with { ActiveIndex = 0, Children = [new("tabs", null, null, false, -1, [])] }
                    : Remove(original, key);
            }
        }
        else moved = WorkspaceDockFactory.CaptureTree(source.Root).Children.Single();

        var anchor = index < 0 ? root.Children.Single() : Groups(root).ElementAt(index);
        LayoutNode replacement;
        if (side == DockSide.Center)
        {
            if (anchor.Kind != "tabs") return null;
            replacement = anchor with { ActiveIndex = anchor.Children.Count, Children = [.. anchor.Children, .. moved.Children] };
            moved = replacement;
        }
        else
        {
            var before = side is DockSide.Left or DockSide.Top;
            var divider = new LayoutNode("splitter", null, null, false, -1, []);
            var retained = anchor with { Proportion = .5 };
            moved = moved with { Proportion = .5 };
            replacement = new("split", null, anchor.Proportion, side is DockSide.Top or DockSide.Bottom,
                before ? 0 : 2, before ? [moved, divider, retained] : [retained, divider, moved]);
        }
        Replace(root, anchor, replacement);
        var ids = target.Charts.Keys.ToHashSet();
        if (chart.HasValue) ids.Add(chart.Value);
        else ids.UnionWith(source.Charts.Keys);
        return WorkspaceStore.CanStoreLayout(root, ids) ? new(remaining, root, moved) : null;
    }

    // Older layouts can contain incomplete split containers. A chart move
    // must not remove a neighboring pane in place of a missing divider.
    private static bool HasDividers(LayoutNode node) =>
        (node.Kind != "split" || node.Children.Count >= 3 && node.Children.Count % 2 == 1 &&
            !node.Children.Where((child, i) => (child.Kind == "splitter") != (i % 2 == 1)).Any())
        && node.Children.All(HasDividers);

    private static IEnumerable<LayoutNode> Groups(LayoutNode node) =>
        node.Kind == "tabs" ? [node] : node.Children.SelectMany(Groups);

    private static void Replace(LayoutNode parent, LayoutNode anchor, LayoutNode replacement)
    {
        for (var i = 0; i < parent.Children.Count; i++)
        {
            var child = parent.Children[i];
            if (ReferenceEquals(child, anchor)) parent.Children[i] = replacement;
            else Replace(child, anchor, replacement);
        }
    }

    // Mirror chart close: only the vacated leaf and its adjacent divider go
    // away. Promote a single survivor without changing an outer split's share.
    private static LayoutNode? Remove(LayoutNode node, Guid chart)
    {
        var children = node.Children;
        if (node.Kind == "tabs")
        {
            var i = children.FindIndex(view => view.ViewId == chart);
            if (i < 0) return node;
            children.RemoveAt(i);
            return children.Count == 0 ? null : node with { ActiveIndex = node.ActiveIndex > i
                ? node.ActiveIndex - 1 : Math.Min(node.ActiveIndex, children.Count - 1) };
        }
        for (var i = 0; i < children.Count; i++)
        {
            var child = Remove(children[i], chart);
            if (child is not null) { children[i] = child; continue; }
            var share = children[i].Proportion;
            var start = i > 0 ? i - 1 : i;
            children.RemoveRange(start, 2);
            if (children.Count == 1) return children[0] with { Proportion = node.Proportion };
            var neighbor = Math.Max(0, i - 2);
            var survivor = children[neighbor];
            children[neighbor] = survivor with { Proportion = survivor.Proportion + share };
            return node with { ActiveIndex = node.ActiveIndex == i ? neighbor
                : node.ActiveIndex > i ? node.ActiveIndex - 2 : node.ActiveIndex };
        }
        return node;
    }

    // Project the proposed tree, including space reclaimed by a same-tab move.
    internal Rect Preview(Size size) => Locate(Destination.Children.Single(), new(size))!.Value;
    private Rect? Locate(LayoutNode node, Rect bounds)
    {
        if (ReferenceEquals(node, Inserted)) return bounds;
        if (node.Kind != "split") return null;
        var panes = node.Children.Where(child => child.Kind != "splitter").ToArray();
        var available = Math.Max(0, (node.Vertical ? bounds.Height : bounds.Width) - (panes.Length - 1));
        var offset = 0d;
        foreach (var child in panes)
        {
            var extent = available * (child.Proportion ?? 1d / panes.Length);
            var area = node.Vertical ? new Rect(bounds.X, bounds.Y + offset, bounds.Width, extent)
                : new Rect(bounds.X + offset, bounds.Y, extent, bounds.Height);
            if (Locate(child, area) is { } found) return found;
            offset += extent + 1;
        }
        return null;
    }
}
