using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Styling;
using Dock.Avalonia.Controls;
using Dock.Controls.ProportionalStackPanel;
using Dock.Model.Avalonia;
using Dock.Model.Avalonia.Controls;
using Dock.Model.Avalonia.Core;
using Dock.Model.Controls;
using Dock.Model.Core;
using TauTick.UI;

namespace TauTick.Desktop.Workspace;

/// <summary>All Dock-specific models, operations and native hosts stay on the desktop side of IChartHost.</summary>
internal sealed class WorkspaceDockFactory : Factory
{
    private readonly string _group;
    internal Action<Guid>? ClosedView { get; set; }
    internal Action<Guid>? ActivatedView { get; set; }
    internal Action<IDocumentDock>? ChartRequested { get; set; }
    internal Action<IDocumentDock>? ClosePaneRequested { get; set; }
    private sealed record EmptyPane(IDocumentDock Pane);

    internal WorkspaceDockFactory(string group)
    {
        _group = group;
        HideDocumentsOnClose = false;
    }

    public override IDocumentDock CreateDocumentDock()
    {
        var pane = new DocumentDock
        {
            Id = Guid.NewGuid().ToString(), DockGroup = _group, IsCollapsable = false,
            CanCreateDocument = false, CanCloseLastDockable = true, EnableWindowDrag = false,
            AllowedDockOperations = DockOperationMask.All & ~DockOperationMask.Window,
            AllowedDropOperations = DockOperationMask.All & ~DockOperationMask.Window,
            VisibleDockables = CreateList<IDockable>()
        };
        pane.EmptyContent = new EmptyPane(pane);
        return pane;
    }

    internal IRootDock EmptyRoot()
    {
        var root = CreateRootDock();
        root.Id = Guid.NewGuid().ToString();
        root.DockGroup = _group;
        root.IsCollapsable = false;
        root.VisibleDockables = CreateList<IDockable>();
        // A nested DockControl must not adopt the outer HostWindow as its own window model.
        // This presentation-only root sentinel is not registered as a floating window.
        root.Window = new DockWindow { Id = "surface", Layout = root, Factory = this };
        return root;
    }

    internal IRootDock NewRoot()
    {
        var root = EmptyRoot();
        var tabs = CreateDocumentDock();
        tabs.IsCollapsable = false;
        root.VisibleDockables!.Add(tabs);
        root.ActiveDockable = tabs;
        InitLayout(root);
        return root;
    }

    internal Document View(Guid id, string title, Func<Control> create) => new()
    {
        Id = id.ToString(), Title = title, DockGroup = _group, CanPin = false,
        AllowedDockOperations = DockOperationMask.All & ~DockOperationMask.Window,
        AllowedDropOperations = DockOperationMask.All & ~DockOperationMask.Window,
        Content = new Func<IServiceProvider, object>(_ => create())
    };

    internal DockControl Surface(IRootDock root)
    {
        var surface = CreateSurface(root);
        surface.AddHandler(SelectingItemsControl.SelectionChangedEvent, (_, e) =>
        {
            if (e.Source is DocumentTabStrip { IsLoaded: true, IsEffectivelyVisible: true, SelectedItem: IDocument { Owner: IDocumentDock pane } view })
                SetFocusedDockable(pane, view);
        });
        surface.AddHandler(InputElement.GotFocusEvent, (_, e) =>
        {
            if (e.Source is DocumentTabStripItem { IsSelected: true, DataContext: IDocument { Owner: IDocumentDock pane } view })
                SetFocusedDockable(pane, view);
        });
        return surface;
    }

    private DockControl CreateSurface(IRootDock root) => new()
    {
        Factory = this, InitializeFactory = false, InitializeLayout = false, Layout = root,
        IsDockingEnabled = true,
        // A tab can acquire new presenters after a move. Never retain a parented control on the model.
        DataTemplates =
        {
            // A selector with no selection also presents null inside this Dock.
            // Only a real empty-pane model may create a widget chooser.
            new FuncDataTemplate(value => value is EmptyPane, (value, _) =>
            {
                var empty = (EmptyPane)value!;
                var chooser = new WidgetChooser { CanClose = empty.Pane.Owner is IProportionalDock };
                chooser.CloseRequested += () => ClosePaneRequested?.Invoke(empty.Pane);
                chooser.ChartRequested += () => ChartRequested?.Invoke(empty.Pane);
                return chooser;
            })
        },
        Styles =
        {
            FluentDesign.PaneSplitter<ProportionalStackPanelSplitter>(ProportionalStackPanelSplitter.ThicknessProperty),
            new Style(s => s.OfType<DocumentTabStrip>())
            {
                Setters = { new Setter(Avalonia.Visual.IsVisibleProperty, new Binding("VisibleDockables.Count")
                {
                    Converter = new FuncValueConverter<int, bool>(count => count > 1)
                }) }
            }
        }
    };

    internal IDocumentDock SplitRight(IDocumentDock left)
    {
        var right = CreateDocumentDock();
        var parent = left.Owner;
        SplitToDock(left, right, DockOperation.Right);
        // Dock already halves the target's share when inserting into a horizontal
        // parent. Only a new nested split needs its own pair of equal proportions.
        if (left.Owner != parent) left.Proportion = right.Proportion = .5;
        return right;
    }

    internal void ChartClosed(IRootDock root, IDocumentDock pane, bool lastChart)
    {
        if (lastChart && root.VisibleDockables?.SingleOrDefault() is IProportionalDock split)
        {
            // Several intentional empty panes can remain after the final chart.
            RemoveDockable(split, collapse: false);
            FirstGroup(root);
        }
        else RemoveEmptyPane(pane);
    }

    // Only explicit closes prune a leaf. Splitting, moving and restoring may
    // deliberately leave an empty document dock in the tree.
    internal bool RemoveEmptyPane(IDocumentDock pane)
    {
        if (pane.VisibleDockables?.Count != 0 ||
            pane.Owner is not IProportionalDock { VisibleDockables: { } children } split ||
            !children.Contains(pane)) return false;

        var index = children.IndexOf(pane);
        var neighbor = children.Take(index).LastOrDefault(c => c is not ISplitter)
            ?? children.Skip(index + 1).FirstOrDefault(c => c is not ISplitter);
        if (neighbor is null) return false;

        // Dock removes orphaned splitters. Give a vacated share to one adjacent
        // pane instead of normalizing all siblings in a multi-way split.
        RemoveDockable(pane, collapse: false);
        if (children.Count > 1)
        {
            neighbor.Proportion = neighbor.CollapsedProportion = neighbor.Proportion + pane.Proportion;
            split.ActiveDockable ??= neighbor;
        }
        else if (split.Owner is IDock { VisibleDockables: { } siblings } parent)
        {
            // Promote the surviving branch even at the root, retaining the
            // original documents, selection and the outer split's proportions.
            neighbor.Proportion = neighbor.CollapsedProportion = split.Proportion;
            InitDockable(neighbor, parent);
            siblings[siblings.IndexOf(split)] = neighbor;
            if (parent.ActiveDockable == split) parent.ActiveDockable = neighbor;
            if (parent.DefaultDockable == split) parent.DefaultDockable = neighbor;
        }
        return true;
    }

    public override void OnDockableClosed(IDockable? dockable)
    {
        base.OnDockableClosed(dockable);
        if (dockable is IDocument && Guid.TryParse(dockable.Id, out var id)) ClosedView?.Invoke(id);
    }

    // Binding a new document strip briefly selects its first item, then the saved
    // one. Only the loaded strip and actual chart input should change pane focus.
    protected override bool ShouldFocusActiveDockable(IDockable dockable, IDock owner) =>
        owner is not IDocumentDock && base.ShouldFocusActiveDockable(dockable, owner);

    public override void OnFocusedDockableChanged(IDockable? dockable)
    {
        base.OnFocusedDockableChanged(dockable);
        NotifyActive(dockable);
    }

    public override void OnWindowActivated(IDockWindow? window)
    {
        base.OnWindowActivated(window);
        NotifyActive(window?.Layout?.FocusedDockable ?? window?.Layout?.ActiveDockable);
    }

    private void NotifyActive(IDockable? dockable)
    {
        if (ActiveDocument(dockable) is { } id) ActivatedView?.Invoke(id);
    }

    private static Guid? ActiveDocument(IDockable? dockable)
    {
        while (dockable is IDock dock) dockable = dock.ActiveDockable;
        return dockable is IDocument && Guid.TryParse(dockable.Id, out var id) ? id : null;
    }

    internal static Guid? VisibleDocument(IRootDock root) => ActiveDocument(root)
        ?? Walk(root).OfType<IDocumentDock>().Select(ActiveDocument).FirstOrDefault(id => id.HasValue);

    // Native windows belong to the workspace, never to an inner chart docking root.
    public override IDockWindow? CreateWindowFrom(IDockable dockable) => null;

    internal IDocumentDock FirstGroup(IRootDock root)
    {
        var group = Walk(root).OfType<IDocumentDock>().FirstOrDefault();
        if (group is not null) return group;
        group = CreateDocumentDock();
        AddDockable(root, group);
        root.ActiveDockable = group;
        return group;
    }

    internal void Redock(IRootDock root, IDockable view)
    {
        if (view.Owner is not IDock source) return;
        var target = FirstGroup(root);
        if (!ReferenceEquals(source, target)) MoveDockable(source, target, view, null);
        Select(view);
    }

    internal void Select(IDockable view, bool activateWindow = true)
    {
        var current = view;
        while (current.Owner is IDock owner)
        {
            owner.ActiveDockable = current;
            current = owner;
        }
        if (view.Owner is IDock dock) SetFocusedDockable(dock, view);
        if (activateWindow) FindRoot(view)?.Window?.Host?.SetActive();
        NotifyActive(view);
    }

    internal void CloseFloating(IRootDock root)
    {
        foreach (var window in root.Windows?.ToArray() ?? []) RemoveWindow(window);
    }

    internal static IEnumerable<IDockable> Walk(IDockable node)
    {
        yield return node;
        if (node is IDock dock)
            foreach (var child in dock.VisibleDockables ?? [])
                foreach (var nested in Walk(child)) yield return nested;
    }

    internal static LayoutNode CaptureTree(IRootDock root) => CaptureNode(root);

    internal DockLayoutState Capture(IRootDock root)
    {
        var windows = new List<FloatingLayout>();
        var documents = Walk(root).OfType<IDocument>().ToHashSet();
        foreach (var window in root.Windows ?? [])
        {
            window.Save();
            if (window.Layout is { } layout)
            {
                documents.UnionWith(Walk(layout).OfType<IDocument>());
                windows.Add(new(CaptureNode(layout), new(window.X, window.Y, window.Width, window.Height, window.WindowState == DockWindowState.Maximized)));
            }
        }
        return new(CaptureNode(root), windows, root.FocusedDockable is IDocument focused && documents.Contains(focused)
            && Guid.TryParse(focused.Id, out var id) ? id : null);
    }

    private static LayoutNode CaptureNode(IDockable item)
    {
        var children = item is IDock dock ? (dock.VisibleDockables ?? []).ToList() : [];
        var kind = item switch { IRootDock => "root", IDocumentDock => "tabs", IProportionalDock => "split", IProportionalDockSplitter => "splitter", IDocument => "view", _ => throw new InvalidOperationException("Unsupported dock node.") };
        return new(kind, kind == "view" ? Guid.Parse(item.Id) : null,
            double.IsFinite(item.Proportion) ? Math.Clamp(item.Proportion, 0, 1) : null,
            item is IProportionalDock { Orientation: Dock.Model.Core.Orientation.Vertical },
            item is IDock d ? children.IndexOf(d.ActiveDockable!) : -1, children.Select(CaptureNode).ToList());
    }

    internal IRootDock Restore(DockLayoutState state, IReadOnlyDictionary<Guid, Document> documents)
    {
        IDockable? Build(LayoutNode node)
        {
            if (node.Kind == "view") return node.ViewId is { } id ? documents.GetValueOrDefault(id) : null;
            IDockable item = node.Kind switch
            {
                "root" => EmptyRoot(), "tabs" => CreateDocumentDock(),
                "split" => new ProportionalDock { Orientation = node.Vertical ? Dock.Model.Core.Orientation.Vertical : Dock.Model.Core.Orientation.Horizontal },
                "splitter" => new ProportionalDockSplitter(),
                _ => throw new InvalidDataException("Unknown layout node.")
            };
            item.DockGroup = _group;
            item.Proportion = node.Proportion ?? double.NaN;
            if (item is IDock dock)
            {
                var built = node.Children.Select(Build).ToArray();
                var children = built.Where(x => x is not null).Cast<IDockable>().ToList();
                // Unsupported saved view types can leave empty panes; preserve a usable destination.
                dock.VisibleDockables = CreateList(children.ToArray());
                dock.ActiveDockable = node.ActiveIndex >= 0 && node.ActiveIndex < built.Length
                    ? built[node.ActiveIndex] ?? children.FirstOrDefault() : children.FirstOrDefault();
            }
            return item;
        }
        var root = (IRootDock)Build(state.Root)!;
        InitLayout(root);
        FirstGroup(root);
        if (state.FocusedView is { } focused && documents.TryGetValue(focused, out var view)) Select(view, activateWindow: false);
        return root;
    }

}
