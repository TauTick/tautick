using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace TauTick.UI;

public sealed record ContentTabItem(string Id, string Title);
public sealed record ContentTabDrag(string Id, PixelPoint Position);

/// <summary>Presentation-only tab strip. The host owns tab state and cross-window transfers.</summary>
public partial class ContentTabBar : UserControl
{
    private ContentTabItem[] _items = [];
    private string? _pressed;
    private string? _selected;
    private PixelPoint _origin;
    private bool _dragging;
    private IPointer? _pointer;
    private ContentTabHeader? _renaming;
    public bool IsTabPressed => _pressed is not null;
    public bool IsDragging => _dragging;
    public event Action<string>? SelectionRequested;
    public event Action<string>? CloseRequested;
    public event Action<string>? DetachRequested;
    public event Action<string, string>? RenameRequested;
    public event Action? AddRequested;
    public event Action? NewChartRequested;
    public event Action<ContentTabDrag>? DragMoved;
    public event Action<ContentTabDrag>? DragCompleted;
    public event Action? DragCancelled;

    public ContentTabBar() { InitializeComponent(); InitializeComponentState(); }
    private void InitializeComponentState()
    {
        this.FindControl<MenuItem>("NewTab")!.Click += (_, _) => AddRequested?.Invoke();
        this.FindControl<MenuItem>("NewChart")!.Click += (_, _) => NewChartRequested?.Invoke();
        this.FindControl<Button>("ScrollTabsLeft")!.Click += (_, _) => Scroll(-160);
        this.FindControl<Button>("ScrollTabsRight")!.Click += (_, _) => Scroll(160);
        this.FindControl<ScrollViewer>("TabScroll")!.ScrollChanged += (_, _) => UpdateOverflow();
        RenderHeaders(_selected);
    }

    public void SetTabs(IEnumerable<ContentTabItem> tabs, string? selected)
    {
        var changed = _selected != selected;
        _selected = selected;
        var items = tabs.ToArray();
        if (!_items.SequenceEqual(items)) { _items = items; RenderHeaders(selected); }
        foreach (var header in this.FindControl<StackPanel>("Headers")!.Children.OfType<ContentTabHeader>())
            header.IsSelected = Equals(header.Tag, selected);
        if (changed) Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            this.FindControl<StackPanel>("Headers")!.Children.OfType<ContentTabHeader>().FirstOrDefault(h => Equals(h.Tag, _selected))?.BringIntoView());
    }

    private void RenderHeaders(string? selected)
    {
        var headers = this.FindControl<StackPanel>("Headers");
        if (headers is null) return;
        var existing = headers.Children.OfType<ContentTabHeader>().ToDictionary(h => (string)h.Tag!);
        var ids = _items.Select(item => item.Id).ToHashSet();
        foreach (var header in existing.Values.Where(h => !ids.Contains((string)h.Tag!))) headers.Children.Remove(header);
        for (var index = 0; index < _items.Length; index++)
        {
            var item = _items[index];
            if (existing.TryGetValue(item.Id, out var retained))
            {
                // A rename can be committed during another button's focus/press event.
                // Keep those controls alive so that focus and the pending click survive.
                retained.DataContext = item;
                retained.IsSelected = item.Id == selected;
                var previousIndex = headers.Children.IndexOf(retained);
                if (previousIndex != index) headers.Children.Move(previousIndex, index);
                continue;
            }
            var header = new ContentTabHeader { DataContext = item, Tag = item.Id, IsSelected = item.Id == selected };
            header.SelectionRequested += () => SelectionRequested?.Invoke(item.Id);
            header.CloseRequested += () => CloseRequested?.Invoke(item.Id);
            header.DetachRequested += () => DetachRequested?.Invoke(item.Id);
            header.RenameRequested += title => RenameRequested?.Invoke(item.Id, title);
            // The select button retains keyboard/accessibility behavior. Pointer dragging
            // captures only after the threshold, so an ordinary click stays an ordinary click.
            header.TabPressed += e =>
            {
                if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
                // Focus leaves the editor on press. Keep the next tab under the pointer
                // until Button has received the release, even for a much shorter new name.
                _renaming = headers.Children.OfType<ContentTabHeader>().FirstOrDefault(h => h.IsRenaming);
                if (_renaming is not null) _renaming.Width = _renaming.Bounds.Width;
                _pressed = item.Id; _origin = this.PointToScreen(e.GetPosition(this)); _pointer = e.Pointer;
            };
            header.TabMoved += Move;
            header.TabReleased += Release;
            headers.Children.Insert(index, header);
        }
    }

    private void Scroll(double amount)
    {
        var scroll = this.FindControl<ScrollViewer>("TabScroll")!;
        scroll.Offset = new(Math.Clamp(scroll.Offset.X + amount, 0, Math.Max(0, scroll.Extent.Width - scroll.Viewport.Width)), 0);
    }
    private void UpdateOverflow()
    {
        var scroll = this.FindControl<ScrollViewer>("TabScroll")!;
        var overflow = scroll.Extent.Width > scroll.Viewport.Width + 1;
        this.FindControl<Button>("ScrollTabsLeft")!.IsVisible = overflow;
        this.FindControl<Button>("ScrollTabsRight")!.IsVisible = overflow;
    }

    private void Move(PointerEventArgs e)
    {
        if (_pressed is null) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { CancelDrag(); return; }
        var point = this.PointToScreen(e.GetPosition(this));
        if (!_dragging && Math.Abs(point.X - _origin.X) + Math.Abs(point.Y - _origin.Y) < 8) return;
        if (!_dragging) { _dragging = true; Focus(); e.Pointer.Capture(this); }
        DragMoved?.Invoke(new(_pressed, point));
        e.Handled = true;
    }

    private void ReleaseRenameWidth()
    {
        _renaming?.ClearValue(WidthProperty);
        _renaming = null;
    }

    private void Release(PointerReleasedEventArgs e)
    {
        ReleaseRenameWidth();
        if (_pressed is not { } id) return;
        var dragging = _dragging;
        var point = this.PointToScreen(e.GetPosition(this));
        _pressed = null; _dragging = false;
        // A normal button click still needs its capture during Button's release handler.
        if (dragging) _pointer?.Capture(null);
        _pointer = null;
        if (dragging) { e.Handled = true; DragCompleted?.Invoke(new(id, point)); }
    }

    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); Move(e); }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) { Release(e); base.OnPointerReleased(e); }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        ReleaseRenameWidth();
        if (!IsTabPressed) return;
        // The select button can lose capture before the drag threshold.
        // Leave capture with its new owner when cancelling the press.
        _pointer = null;
        CancelDrag();
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _pressed is not null) { CancelDrag(); e.Handled = true; }
        base.OnKeyDown(e);
    }
    public void CancelDrag()
    {
        ReleaseRenameWidth();
        _pressed = null; _dragging = false;
        _pointer?.Capture(null); _pointer = null;
        ShowDrop(null, null);
        DragCancelled?.Invoke();
    }

    public string? HeaderAt(PixelPoint point)
    {
        var scroll = this.FindControl<ScrollViewer>("TabScroll")!;
        if (!IsEffectivelyVisible || !new Rect(scroll.Bounds.Size).Contains(scroll.PointToClient(point))) return null;
        foreach (var header in this.FindControl<StackPanel>("Headers")!.Children.OfType<ContentTabHeader>())
        {
            var x = header.PointToClient(point).X;
            if (x >= header.Bounds.Width * .25 && x < header.Bounds.Width * .75) return (string)header.Tag!;
        }
        return null;
    }

    public int? InsertionAt(PixelPoint point)
    {
        if (!IsEffectivelyVisible || !new Rect(Bounds.Size).Contains(this.PointToClient(point)) || HeaderAt(point) != null) return null;
        var x = this.PointToClient(point).X;
        // The pinned + remains an append target even when later tabs are scrolled out.
        var add = this.FindControl<Button>("AddContentTab")!;
        if (add.TranslatePoint(default, this) is { } addOrigin && x >= addOrigin.X) return _items.Length;
        var headers = this.FindControl<StackPanel>("Headers")!.Children.OfType<ContentTabHeader>().ToArray();
        for (var i = 0; i < headers.Length; i++)
        {
            var origin = headers[i].TranslatePoint(default, this);
            if (origin is { } p && x < p.X + headers[i].Bounds.Width / 2) return i;
        }
        return headers.Length;
    }

    public void ShowDrop(int? index, string? headerId)
    {
        foreach (var header in this.FindControl<StackPanel>("Headers")!.Children.OfType<ContentTabHeader>())
            header.FindControl<Border>("DropHighlight")!.IsVisible = Equals(header.Tag, headerId);
        var marker = this.FindControl<Border>("InsertionMarker")!;
        marker.IsVisible = index is not null;
        if (index is null) return;
        var headers = this.FindControl<StackPanel>("Headers")!.Children.OfType<ContentTabHeader>().ToArray();
        var last = headers.ElementAtOrDefault(Math.Min(index.Value, headers.Length - 1));
        var x = last?.TranslatePoint(default, this)?.X ?? 0;
        if (index >= headers.Length && last is not null) x += last.Bounds.Width;
        var scroll = this.FindControl<ScrollViewer>("TabScroll")!;
        var start = scroll.TranslatePoint(default, this)!.Value.X;
        var end = index >= headers.Length ? this.FindControl<Button>("AddContentTab")!.TranslatePoint(default, this)!.Value.X
            : start + scroll.Bounds.Width;
        marker.Margin = new(Math.Clamp(x, start, Math.Max(start, end - 3)), 1, 0, 1);
    }
}
