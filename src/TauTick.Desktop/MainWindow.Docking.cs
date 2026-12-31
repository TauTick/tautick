using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using TauTick.Desktop.Workspace;
using TauTick.UI;

namespace TauTick.Desktop;

public sealed partial class MainWindow
{
    private readonly DockOverlay _overlay = new();
    private ContentTab? _hover;
    private ContentTab? _tileSource;
    private HashSet<Key> _dockKeys = [];
    private bool _receivedInput;
    private sealed record ChartDrag(ContentTab Source, Guid Id, IPointer Pointer, PixelPoint Start);
    private ChartDrag? _chartDrag;
    private bool _movingChart;
    private sealed record DropTarget(MainWindow? Host, ContentTab? Header = null, int? Insertion = null,
        ContentTab? Tab = null, (IDocumentDock? Pane, DockSide Side)? Layout = null, Rect? Preview = null,
        bool SelectorCovered = false);
    private sealed record DragPreview(ContentTab Source, Guid? Chart, PixelPoint Point, DropTarget? Target);
    private DragPreview? _dragPreview;
    private MainWindow? DragSource => Controller.Windows.Select(w => w.Host)
        .FirstOrDefault(host => host is not null && (host._chartDrag is not null || host._tabs.IsTabPressed));

    static MainWindow()
    {
        // A control can close its window during tunneling. Observe keys at
        // the window or popup before a child can detach the source.
        KeyDownEvent.AddClassHandler<InputElement>(TrackDockKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        KeyUpEvent.AddClassHandler<InputElement>(TrackDockKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        IsActiveProperty.Changed.AddClassHandler<Window>((window, _) =>
        {
            if (window.IsActive || WorkspaceHost(window) is not { } host) return;
            // Closing a dialog can transiently activate and deactivate
            // its owner before the keyboard is actually handed back.
            if (window is MainWindow main && !main._receivedInput && main.WindowState != WindowState.Minimized)
                return;
            var controller = host.Controller;
            if (controller.HeldConfirmationKeys.Count == 0) return;
            // Let another workspace window activate before clearing keys
            // whose release may go to another application.
            Dispatcher.UIThread.Post(() =>
            {
                if (window.IsVisible && !controller.Windows.Any(w => w.Host is { } owner && HasActivation(owner)))
                    controller.HeldConfirmationKeys.Clear();
            }, DispatcherPriority.Background);
        });
    }

    private static MainWindow? WorkspaceHost(TopLevel? root) => root switch
    {
        MainWindow host => host,
        PopupRoot popup => WorkspaceHost(popup.ParentTopLevel),
        Window window => WorkspaceHost(window.Owner),
        _ => null
    };

    private static bool HasActivation(Window window) =>
        window.IsActive || window.OwnedWindows.Any(HasActivation);

    private static void TrackDockKey(InputElement element, KeyEventArgs e)
    {
        if (element is not (TopLevel or Popup) || e.Source is not Visual source ||
            WorkspaceHost(GetTopLevel(source)) is not { } host) return;

        if (e.RoutedEvent == KeyDownEvent)
        {
            if (e.Key is Key.Enter or Key.Space) host.Controller.HeldConfirmationKeys.Add(e.Key);
            // Keyboard focus can move to an owned window while the workspace
            // still has pointer capture. Escape belongs to that gesture.
            else if (e.Key == Key.Escape && host.DragSource is { } drag)
            {
                drag.CancelDocking();
                e.Handled = true;
            }
            return;
        }
        // A release can reach another workspace window after a direct drop.
        host.Controller.HeldConfirmationKeys.Remove(e.Key);
        foreach (var window in host.Controller.Windows)
            if (window.Host?._dockKeys.Remove(e.Key) == true) e.Handled = true;
    }

    private void WireDocking()
    {
        _tabs.DragMoved += drag => DragTab(drag, false);
        _tabs.DragCompleted += drag => DragTab(drag, true);
        _tabs.DragCancelled += ClearDrops;
        _overlay.Choice += FinishTiling;
        _overlay.Highlight += side =>
        {
            if (_tileSource is { } source && _hover is { } target)
                _overlay.ShowPreview(DockTransfer.Plan(source, null, target, null, side)?.Preview(_content.Bounds.Size));
        };
        Activated += (_, _) => _receivedInput = false;
        Deactivated += (_, _) =>
        {
            // Alt+Tab can move the keyboard while the pointer stays captured.
            if (DragSource != this) _dockKeys = [];
            if (_overlay.Choosing) ClearDrop();
        };
        GettingFocus += (_, e) =>
        {
            if (_overlay.Choosing && e.NewFocusedElement is Visual next && !_overlay.IsVisualAncestorOf(next))
                e.TryCancel();
        };
        // Keyboard navigation can leave the strip during a captured drag.
        // Focus in a chart would commit the preview as the selected tab or
        // change the active pane in the source window.
        _content.GettingFocus += (_, e) =>
        {
            if (_hover is not null || DragSource is not null) e.TryCancel();
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            _receivedInput = true;
            var source = DragSource;
            var keys = (source ?? this)._dockKeys;
            if (keys.Contains(e.Key)) { e.Handled = true; return; }
            if (_overlay.Choosing)
            {
                if (e.Key == Key.Escape) FinishTiling(null);
                else if (_overlay.IsKeyboardFocusWithin && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift &&
                    e.Key is Key.Tab or Key.Enter or Key.Space or Key.Left or Key.Right or Key.Up or Key.Down) return;
                else keys.Add(e.Key);
            }
            else if (e.Key != Key.Tab && source is not null) keys.Add(e.Key);
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        // The first action after closing a dialog can be a click outside
        // the workspace. Its button press goes to the other application.
        PointerExited += (_, _) => _receivedInput = true;
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            _receivedInput = true;
            if (_overlay.Choosing)
            {
                if (e.GetPosition(_overlay).Y < 0) { e.Handled = true; FinishTiling(null); }
                return;
            }
            // Intercept the grip before Dock can focus its pane. A cancelled
            // drag must keep the original pane as the shortcut target.
            if (e.Source is Visual visual && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
                visual.FindAncestorOfType<Button>(includeSelf: true) is { Name: "ChartGrip" } grip &&
                grip.FindAncestorOfType<ChartView>() is { } view)
                BeginChartDrag(view.Document, e);
        }, RoutingStrategies.Tunnel);
    }

    private void BeginChartDrag(ChartDocument chart, PointerPressedEventArgs e)
    {
        if (Model.SelectedTab is not { } tab || !tab.Charts.ContainsKey(chart.Id)) return;
        e.Handled = true;
        _chartDrag = new(tab, chart.Id, e.Pointer, this.PointToScreen(e.GetPosition(this)));
        _tabs.Focus();
        // Keep capture on the window while hovering removes the original chart's visual tree.
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_chartDrag is not { } drag || e.Pointer != drag.Pointer) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { CancelDocking(); return; }
        var point = this.PointToScreen(e.GetPosition(this));
        if (!_movingChart && Math.Abs(point.X - drag.Start.X) + Math.Abs(point.Y - drag.Start.Y) < 8) return;
        _movingChart = true;
        Drag(drag.Source, drag.Id, point, false);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_chartDrag is not { } drag || e.Pointer != drag.Pointer) return;
        var point = this.PointToScreen(e.GetPosition(this));
        _chartDrag = null;
        e.Pointer.Capture(null);
        if (_movingChart) Drag(drag.Source, drag.Id, point, true);
        _movingChart = false;
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_chartDrag is not null) CancelDocking();
    }

    private void CancelDocking()
    {
        var drag = _chartDrag;
        _chartDrag = null;
        _movingChart = false;
        if (drag?.Pointer.Captured == this) drag.Pointer.Capture(null);
        _tabs.CancelDrag();
    }

    private void DragTab(ContentTabDrag drag, bool complete)
    {
        if (Model.Tabs.FirstOrDefault(t => t.Id.ToString() == drag.Id) is { } source)
            Drag(source, null, drag.Position, complete);
        else ClearDrops();
    }

    private void Drag(ContentTab source, Guid? chart, PixelPoint point, bool complete)
    {
        if (Controller.HeldConfirmationKeys.Count > 0)
        {
            _dockKeys.UnionWith(Controller.HeldConfirmationKeys);
            Controller.HeldConfirmationKeys.Clear();
        }
        if (!Model.Tabs.Contains(source) || chart is { } key && !source.Charts.ContainsKey(key))
        {
            ClearDrops();
            return;
        }
        var target = TargetAt(source, chart, point);
        if (!complete)
        {
            ShowDrop(new(source, chart, point, target));
            return;
        }

        // A release can arrive without a final move, or race a relayout.
        // Never substitute a different destination for the one shown.
        if (target is null || _dragPreview?.Target != target) { ClearDrops(); return; }
        TrackPreview(null);
        if (target.Host is not { } host)
        {
            if (Controller.Windows.Count >= WorkspaceStore.WindowLimit) { RestoreDragFocus(); return; }
            if (chart is { } id) Controller.DetachChart(source, id, point);
            else Controller.DetachTab(source, point);
            return;
        }
        if (target.Header != null)
        {
            if (chart is null && !target.SelectorCovered)
            {
                host._tileSource = source;
                ActivateForTiling(host);
                host._overlay.Choose();
            }
            else ClearDrops();
            return;
        }

        host._hover = null;
        host._tabs.ShowDrop(null, null);
        host._overlay.ShowPreview(null);
        if (target.Insertion is { } index)
        {
            if (chart is null) { Controller.MoveTab(source, host.Model, index); return; }
            if (Controller.InsertChart(source, chart.Value, host.Model, index)) return;
        }
        else if (target.Layout is { } destination && target.Tab is { } tab &&
                 Controller.Dock(source, chart, tab, destination.Pane, destination.Side)) return;
        host.Refresh();
        RestoreDragFocus();
    }

    private static IEnumerable<Window> VisibleWindows(Window window)
    {
        if (!window.IsVisible || window.WindowState == WindowState.Minimized) yield break;
        yield return window;
        foreach (var child in window.OwnedWindows)
            foreach (var visible in VisibleWindows(child)) yield return visible;
    }

    private static PixelRect WindowArea(Window window) => window.FrameSize is { } frame
        ? new(window.Position, PixelSize.FromSize(frame, window.RenderScaling))
        : new(window.PointToScreen(default), PixelSize.FromSize(window.Bounds.Size, window.RenderScaling));

    private DropTarget? TargetAt(ContentTab source, Guid? chart, PixelPoint point)
    {
        // Restored windows can overlap without ever receiving activation.
        // Ask the platform for their stacking order only when the hit is ambiguous.
        var hits = Controller.Windows.Select(w => w.Host).OfType<MainWindow>()
            .SelectMany(VisibleWindows).Where(w => WindowArea(w).Contains(point)).ToArray();
        // Only empty desktop space permits detachment. An owned window blocks
        // its footprint, and a modal dialog also blocks its entire owner.
        if (hits.Length == 0) return new(null);
        if (hits.Length > 1) Window.SortWindowsByZOrder(hits);
        if (hits[^1] is not MainWindow host || host.OwnedWindows.Any(w => w.IsDialog)) return null;

        var header = host._tabs.HeaderAt(point);
        var insertion = host._tabs.InsertionAt(point);
        if (host.Model.Tabs.Count >= WorkspaceStore.TabLimit && (chart != null || host != this)) insertion = null;
        // A tab can cross the drag threshold over its own inactive header.
        // Leave the destination layout visible until an eligible header is hit.
        if (chart is null && header == source.Id.ToString()) header = null;
        var over = host.Model.Tabs.FirstOrDefault(t => t.Id.ToString() == header);
        if (over != null && chart is null && host.OwnedWindows.Count > 0)
        {
            // A modeless window can leave the header visible but hide the
            // choices. Still reveal the tab for a move to an exposed pane.
            var selector = host._overlay.SelectorArea();
            if (VisibleWindows(host).Skip(1).Any(w => WindowArea(w).Intersects(selector)))
                return new(host, over, SelectorCovered: true);
        }
        if (over != null || insertion != null) return new(host, over, insertion);
        if ((host._hover ?? host.Model.SelectedTab) is { } tab && host.LayoutTarget(point) is { } hit &&
            DockTransfer.Plan(source, chart, tab, hit.Pane, hit.Side) is { } plan)
            return new(host, Tab: tab, Layout: hit, Preview: plan.Preview(host._content.Bounds.Size));
        return new(host);
    }

    private void TrackPreview(DragPreview? next)
    {
        var previous = _dragPreview?.Target?.Host;
        _dragPreview = next;
        if (previous == next?.Target?.Host) return;
        if (previous != null)
        {
            previous.LayoutUpdated -= RefreshPreview;
            previous.PositionChanged -= RefreshPreview;
        }
        if (next?.Target?.Host is { } host)
        {
            host.LayoutUpdated += RefreshPreview;
            host.PositionChanged += RefreshPreview;
        }
    }

    private void RefreshPreview(object? sender, EventArgs args)
    {
        // Scrolling can move the headers without resizing the strip. A status
        // row can also move an entire pane under the captured screen point.
        if (_dragPreview is not { } drag || DragSource != this) return;
        var target = TargetAt(drag.Source, drag.Chart, drag.Point);
        if (target != drag.Target) ShowDrop(drag with { Target = target });
        else if (target?.Insertion is { } index)
            target.Host!._tabs.ShowDrop(index, null); // Same gap, new marker position.
    }

    private void ShowDrop(DragPreview drag)
    {
        var target = drag.Target;
        TrackPreview(drag);
        foreach (var window in Controller.Windows)
            if (window.Host is { } other && other != target?.Host) other.ClearDrop();
        if (target?.Host is not { } host) return;
        host._tabs.ShowDrop(target.Insertion, target.SelectorCovered ? null : target.Header?.Id.ToString());
        host._overlay.ShowPreview(target.Preview);
        if (target.Header is { } header && host._hover != header)
        {
            host._hover = header;
            host.Refresh();
        }
    }

    private (IDocumentDock? Pane, DockSide Side)? LayoutTarget(PixelPoint point)
    {
        var local = _content.PointToClient(point);
        var layout = new Rect(_content.Bounds.Size);
        if (!layout.Contains(local)) return null;
        var bounds = layout;
        IDocumentDock? pane = null;
        foreach (var control in _content.GetVisualDescendants().OfType<DocumentDockControl>())
        {
            if (!control.IsEffectivelyVisible || control.DataContext is not IDocumentDock group ||
                control.TranslatePoint(default, _content) is not { } origin) continue;
            var area = new Rect(origin, control.Bounds.Size);
            if (!area.Contains(local)) continue;
            bounds = area;
            pane = group;
            break;
        }

        // Measure pane edges in the space left after reserving the layout edge.
        // Keep that inset below a third so the next quarter of the remaining
        // space ends before the pane midpoint, where a chart should group.
        var inset = new Thickness(Math.Min(16, bounds.Width * .3), Math.Min(16, bounds.Height * .3));
        if (Edge(local, layout, inset.Left, inset.Top) is { } outer) return (null, outer);
        if (pane is null) return null;
        var inner = bounds.Intersect(layout.Deflate(inset));
        return (pane, Edge(local, inner, Math.Min(96, inner.Width / 4), Math.Min(96, inner.Height / 4)) ?? DockSide.Center);
    }

    private static DockSide? Edge(Point point, Rect area, double horizontal, double vertical)
    {
        var x = Math.Min(point.X - area.Left, area.Right - point.X) / horizontal;
        var y = Math.Min(point.Y - area.Top, area.Bottom - point.Y) / vertical;
        if (x > 1 && y > 1) return null;
        if (x < y) return point.X <= area.Center.X ? DockSide.Left : DockSide.Right;
        return point.Y <= area.Center.Y ? DockSide.Top : DockSide.Bottom;
    }

    private void ActivateForTiling(MainWindow host)
    {
        // Keep both routes live until deactivation. If the user already
        // switched windows, the old route can be released immediately.
        host._dockKeys = _dockKeys;
        if (host != this && !IsActive) _dockKeys = [];
        host.Activate();
    }

    private void FinishTiling(DockSide? side)
    {
        var source = _tileSource;
        var target = _hover;
        _hover = null;
        ClearDrop();
        if (side.HasValue && source != null && target != null &&
            Controller.Dock(source, null, target, null, side.Value)) return;
        Refresh();
        if (IsActive && source != null && Controller.Tabs.Contains(source))
        {
            var origin = Controller.Owner(source);
            if (origin.Host is { } host) ActivateForTiling(host);
            if (origin.SelectedTab is { } tab) origin.Host?.FocusAfterLayout(tab);
        }
    }

    private void ClearDrops()
    {
        TrackPreview(null);
        foreach (var window in Controller.Windows) window.Host?.ClearDrop();
        RestoreDragFocus();
    }

    private void RestoreDragFocus()
    {
        if (IsActive || Controller.ActiveWindow != Model) return;
        // Only undo an activation inside this workspace. An unrelated
        // application that took focus may also receive the key release.
        if (Controller.Windows.FirstOrDefault(w => w.Host?.IsActive == true)?.Host is not { } active)
        {
            _dockKeys = [];
            return;
        }
        active._dockKeys = _dockKeys;
        Activate();
    }

    private void ClearDrop()
    {
        _tabs.ShowDrop(null, null);
        _overlay.Clear();
        _tileSource = null;
        if (_hover is null) return;
        _hover = null;
        Refresh();
    }
}
