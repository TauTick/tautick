using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using TauTick.MarketData;
using TauTick.Charting.Studies;

namespace TauTick.Charting;

/// <summary>Candles, bounded time navigation and exact inspection of an immutable bar snapshot.</summary>
public sealed class BarChart : Control
{
    private BarDataset? _dataset;
    private IReadOnlyList<StudyVisual> _studies = Array.Empty<StudyVisual>();
    public void SetStudies(IEnumerable<StudyVisual> studies)
    {
        VerifyAccess();
        _studies = studies.Where(s => ReferenceEquals(s.Dataset, _dataset)).ToArray();
        InvalidateLayout();
    }
    public IReadOnlyList<StudyVisual> Studies => _studies;
    private double ReservedHeight => Math.Min(Bounds.Height / 3, _studies.Sum(s => Math.Clamp(s.Renderer.ReservedHeight, 0, 200)));
    private StudyDrawingContext StudyContext(ChartLayout layout, int index)
    {
        var viewport = _viewport!;
        var total = _studies.Sum(s => Math.Clamp(s.Renderer.ReservedHeight, 0, 200));
        var scale = total > 0 ? ReservedHeight / total : 0;
        var top = Bounds.Height - ReservedHeight + _studies.Take(index).Sum(s => Math.Clamp(s.Renderer.ReservedHeight, 0, 200)) * scale;
        return new(layout.Plot, new(layout.Plot.Right, layout.Plot.Top, Bounds.Width - layout.Plot.Right, layout.Plot.Height),
            new(layout.Plot.Left, layout.Plot.Bottom, layout.Plot.Width, 54), new(0, 0, 14, Bounds.Height),
            new(layout.Plot.Left, top, layout.Plot.Width, Math.Clamp(_studies[index].Renderer.ReservedHeight, 0, 200) * scale),
            _topLevel?.RenderScaling ?? 1, index, viewport.StartTicks, viewport.EndTicks, viewport.Low, viewport.High,
            Typeface.Default, ChartPalette.Foreground, ChartPalette.Background, layout.Coordinates.X,
            layout.Coordinates.Y, layout.Visible.Start, layout.Visible.End);
    }
    private ChartViewport? _viewport;
    private ChartViewport? _fittedViewport;
    private ChartLayout? _layout;
    private TopLevel? _topLevel;
    private Size _layoutSize;
    private double _layoutScaling;
    private bool _layoutValid;
    private IPointer? _dragPointer;
    private ChartViewport? _dragViewport;
    private bool _dragged;
    private ChartTimeRange? _selection;
    private (DateTimeOffset Time, decimal Price)? _priceMarker;
    private TimeSpan _interval;
    private static readonly IBrush SelectionBrush = Brush.Parse("#5069AAFF").ToImmutable();
    public event Action<Bar>? BarClicked;
    public bool PickingBars { get; set; }

    public void Highlight(Bar? bar) => HighlightRange(bar is null ? null : new(bar.StartUtc.Ticks, bar.EndUtc.Ticks));

    public void HighlightRange(ChartTimeRange? range)
    {
        VerifyAccess();
        if (_selection == range) return;
        _selection = range;
        InvalidateVisual();
    }

    public void SetPriceMarker((DateTimeOffset Time, decimal Price)? marker)
    {
        VerifyAccess();
        if (_priceMarker == marker) return;
        _priceMarker = marker;
        InvalidateVisual();
    }

    private Point _dragOrigin;
    private double _dragWidth;
    private Point? _inspectionPosition;
    private int _inspectedIndex = -1;
    private IReadOnlyList<TimeBarInterval>? _intervals;
    private TimeBarInterval? _inspectedInterval;
    private FormattedText? _inspectionText;
    private readonly FormattedText _empty = ChartPalette.Text("No bar data");
    private readonly FormattedText _small = ChartPalette.Text("Enlarge chart to show axes");
    private readonly FormattedText _smallInspection = ChartPalette.Text("Enlarge chart to inspect values");
    private readonly FormattedText _utc = ChartPalette.Text("UTC");

    public BarChart() => ClipToBounds = true;

    internal ChartViewport? Viewport => _viewport;
    public event Action? VisibleTimeRangeChanged;

    public ChartTimeRange? VisibleTimeRange
    {
        get
        {
            VerifyAccess();
            return _viewport is { } v ? new(v.StartTicks, v.EndTicks) : null;
        }
    }

    /// <summary>Restores a saved range only when it is valid for the accepted dataset.</summary>
    public bool TryRestoreTimeRange(ChartTimeRange range)
    {
        VerifyAccess();
        if (_fittedViewport is null || range.StartUtcTicks < _fittedViewport.StartTicks
            || range.EndUtcTicks > _fittedViewport.EndTicks
            || range.EndUtcTicks <= range.StartUtcTicks
            || range.EndUtcTicks - range.StartUtcTicks < _interval.Ticks) return false;
        if (range.StartUtcTicks == _fittedViewport.StartTicks && range.EndUtcTicks == _fittedViewport.EndTicks)
            FitToData();
        else SetVisibleTimeRange(new(range.StartUtcTicks, TimeSpan.Zero), new(range.EndUtcTicks, TimeSpan.Zero));
        return true;
    }
    internal ChartLayout? PreparedLayout => PrepareLayout();
    internal bool IsDragging => _dragPointer is not null;
    internal Point? InspectionPosition => _inspectionPosition;
    internal Bar? InspectedBar => _inspectedIndex >= 0 ? _dataset?.Bars[_inspectedIndex] : null;
    internal string? InspectionReadout
    {
        get
        {
            string? price = InspectedBar is { } bar ? BarInspection.Format(bar) : null;
            if (_inspectedInterval is not { } interval)
                return price ?? (_intervals is not null && _inspectionPosition.HasValue ? "No published coverage · V unknown" : null);
            string header = price ?? $"{interval.StartUtc:yyyy-MM-dd HH:mm:ss} UTC\nV {interval.Volume?.ToString() ?? "unknown"}";
            string coverage = interval.IsKnownQuiet ? "Quiet · complete coverage" : $"{interval.Coverage} coverage";
            string correction = interval.CorrectionRecord is { } record ? $" · corrected at record {record}" : "";
            return $"{header}\n{coverage} · {(interval.IsClosed ? "closed" : "open")}{correction}";
        }
    }

    /// <summary>Prepared interval observations accompanying the current plotted snapshot, including unpriced intervals.</summary>
    public void SetIntervals(IReadOnlyList<TimeBarInterval>? intervals)
    {
        VerifyAccess();
        if (ReferenceEquals(_intervals, intervals)) return;
        _intervals = intervals;
        _inspectionText = null;
        if (_inspectionPosition is { } pointer) UpdateInspection(pointer);
    }

    /// <summary>The current immutable snapshot. Access this control only on the UI thread.</summary>
    public BarDataset? Dataset
    {
        get
        {
            VerifyAccess();
            return _dataset;
        }
    }

    /// <summary>Replaces the complete snapshot; old snapshots remain valid for their other owners.</summary>
    public void SetDataset(BarDataset dataset) => SetDataset(dataset, null);

    /// <summary>Optionally fit a wider time range so leading and trailing empty intervals remain visible.</summary>
    public void SetDataset(BarDataset dataset, ChartTimeRange? timeRange, bool preserveNavigation = false)
    {
        VerifyAccess();
        ArgumentNullException.ThrowIfNull(dataset);
        var viewport = ChartViewport.Fit(dataset);
        if (timeRange is not null)
        {
            if (timeRange.StartUtcTicks > viewport.StartTicks || timeRange.EndUtcTicks < viewport.EndTicks)
                throw new ArgumentException("The overview must include all supplied bars.", nameof(timeRange));
            viewport = new(timeRange.StartUtcTicks, timeRange.EndUtcTicks, viewport.Low, viewport.High);
        }
        if (preserveNavigation && _viewport is { } current && _interval == dataset.Interval
            && _fittedViewport?.StartTicks == viewport.StartTicks && _fittedViewport.EndTicks == viewport.EndTicks)
        {
            _intervals = null;
            _dataset = dataset;
            _studies = [];
            _fittedViewport = viewport;
            _viewport = new(current.StartTicks, current.EndTicks, viewport.Low, viewport.High);
            if (_dragViewport is { } drag) _dragViewport = new(drag.StartTicks, drag.EndTicks, viewport.Low, viewport.High);
            InvalidateLayout();
            if (_inspectionPosition is { } pointer) UpdateInspection(pointer);
            return;
        }
        ReplaceDataset(dataset, viewport, dataset.Interval);
    }

    /// <summary>Show a bounded UTC time axis with no prices or candles.</summary>
    public void SetEmptyTimeRange(ChartTimeRange range, TimeSpan interval)
    {
        VerifyAccess();
        var viewport = new ChartViewport(range.StartUtcTicks, range.EndUtcTicks, 0, 0);
        if (interval <= TimeSpan.Zero || interval.Ticks > viewport.EndTicks - viewport.StartTicks)
            throw new ArgumentOutOfRangeException(nameof(interval));
        ReplaceDataset(null, viewport, interval);
    }

    /// <summary>Releases the current dataset and viewport.</summary>
    public void ClearDataset()
    {
        VerifyAccess();
        ReplaceDataset(null, null, default);
    }

    private void ReplaceDataset(BarDataset? dataset, ChartViewport? viewport, TimeSpan interval)
    {
        ResetInteraction();
        _studies = Array.Empty<StudyVisual>();
        _selection = null;
        _priceMarker = null;
        _intervals = null;
        _dataset = dataset;
        _interval = interval;
        _viewport = _fittedViewport = viewport;
        InvalidateLayout();
        VisibleTimeRangeChanged?.Invoke();
    }

    /// <summary>Fits the complete accepted dataset without changing its bars or timeframe.</summary>
    public void FitToData()
    {
        VerifyAccess();
        if (_fittedViewport is null) return;
        ResetInteraction();
        _viewport = _fittedViewport;
        InvalidateLayout();
        VisibleTimeRangeChanged?.Invoke();
    }

    // Test/measurement harness access only; normal navigation goes through native pointer input.
    internal void SetVisibleTimeRange(DateTimeOffset start, DateTimeOffset end)
    {
        VerifyAccess();
        if (_viewport is null) throw new InvalidOperationException("Supply a dataset first.");
        if (start.Offset != TimeSpan.Zero || end.Offset != TimeSpan.Zero)
            throw new ArgumentException("Viewport boundaries must be UTC.");
        ResetInteraction();
        _viewport = new(start.Ticks, end.Ticks, _viewport.Low, _viewport.High);
        InvalidateLayout();
        VisibleTimeRangeChanged?.Invoke();
    }

    private void InvalidateLayout()
    {
        _layout = null;
        _layoutValid = false;
        _inspectionText = null;
        InvalidateVisual();
    }

    private ChartLayout? PrepareLayout()
    {
        var size = Bounds.Size;
        var scaling = _topLevel?.RenderScaling ?? 1;
        if (!_layoutValid || size != _layoutSize || scaling != _layoutScaling)
        {
            _layout = _viewport is not null
                ? ChartLayout.Create(_dataset, _viewport, new Size(size.Width, size.Height - ReservedHeight), scaling) : null;
            _layoutSize = size;
            _layoutScaling = scaling;
            _layoutValid = true;
        }
        return _layout;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (finalSize != _layoutSize)
        {
            ResetInteraction();
            InvalidateLayout();
        }
        return base.ArrangeOverride(finalSize);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null) _topLevel.ScalingChanged += ScalingChanged;
        InvalidateLayout();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ResetInteraction();
        if (_topLevel is not null) _topLevel.ScalingChanged -= ScalingChanged;
        _topLevel = null;
        InvalidateLayout();
        base.OnDetachedFromVisualTree(e);
    }

    private void ScalingChanged(object? sender, EventArgs e)
    {
        ResetInteraction();
        InvalidateLayout();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Pointer.Type != PointerType.Mouse || e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
            return;
        var position = e.GetPosition(this);
        var layout = PrepareLayout();
        if (layout is null) return;
        for (var i = _studies.Count - 1; i >= 0; i--)
            if (!PickingBars && _studies[i].Renderer.PointerPressed(position, StudyContext(layout, i))) { e.Handled = true; return; }
        if (!InsidePlot(layout, position)) return;
        if (e.ClickCount == 2 && !PickingBars)
        {
            FitToData();
            UpdateInspection(position);
        }
        else
        {
            _dragged = false;
            _dragOrigin = position;
            _dragWidth = layout.Plot.Width;
            _dragViewport = _viewport;
            _dragPointer = e.Pointer;
            e.Pointer.Capture(this);
            UpdateInspection(position);
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (e.Pointer.Type != PointerType.Mouse) return;
        var position = e.GetPosition(this);
        if (e.Pointer == _dragPointer && _dragViewport is not null && _fittedViewport is not null)
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                _dragged |= double.Hypot(position.X - _dragOrigin.X, position.Y - _dragOrigin.Y) >= 3;
                if (_dragged || BarClicked is null)
                    ChangeViewport(ChartNavigation.Pan(_dragViewport, _fittedViewport, (_dragOrigin.X - position.X) / _dragWidth));
            }
            else EndDrag();
        }
        UpdateInspection(position);
        if (PrepareLayout() is { } prepared)
        {
            string? hit = null;
            for (var i = _studies.Count - 1; i >= 0 && hit is null; i--)
                hit = _studies[i].Renderer.HitTest(position, StudyContext(prepared, i));
            if (!Equals(ToolTip.GetTip(this), hit)) ToolTip.SetTip(this, hit);
        }

    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer != _dragPointer || e.InitialPressMouseButton != MouseButton.Left) return;
        var position = e.GetPosition(this);
        bool clicked = !_dragged && double.Hypot(position.X - _dragOrigin.X, position.Y - _dragOrigin.Y) < 3;
        EndDrag();
        UpdateInspection(position);
        if (clicked && InspectedBar is { } bar) BarClicked?.Invoke(bar);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (e.Pointer == _dragPointer) ResetInteraction();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        HideInspection();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var position = e.GetPosition(this);
        var layout = PrepareLayout();
        if (layout is null || _fittedViewport is null || _viewport is null || !InsidePlot(layout, position)
            || !double.IsFinite(e.Delta.Y) || e.Delta.Y == 0) return;
        EndDrag();
        var fraction = (position.X - layout.Plot.Left) / layout.Plot.Width;
        ChangeViewport(ChartNavigation.Zoom(_viewport, _fittedViewport, _interval, fraction, Math.Pow(1.2, -Math.Clamp(e.Delta.Y, -100, 100))));
        UpdateInspection(position);
        e.Handled = true;
    }

    private void ChangeViewport(ChartViewport viewport)
    {
        if (_viewport is not null && viewport.StartTicks == _viewport.StartTicks && viewport.EndTicks == _viewport.EndTicks) return;
        _viewport = viewport;
        InvalidateLayout();
        VisibleTimeRangeChanged?.Invoke();
    }

    private void EndDrag()
    {
        var pointer = _dragPointer;
        _dragPointer = null;
        _dragViewport = null;
        if (pointer?.Captured == this) pointer.Capture(null);
    }

    private void ResetInteraction()
    {
        EndDrag();
        HideInspection();
    }

    private void HideInspection()
    {
        _inspectionPosition = null;
        _inspectedIndex = -1;
        _inspectedInterval = null;
        _inspectionText = null;
        ToolTip.SetTip(this, null);
        InvalidateVisual();
    }

    private static bool InsidePlot(ChartLayout layout, Point position) =>
        position.X >= layout.Plot.Left && position.X < layout.Plot.Right
        && position.Y >= layout.Plot.Top && position.Y < layout.Plot.Bottom;

    private void UpdateInspection(Point position)
    {
        var layout = PrepareLayout();
        if (layout is null || (_dataset is null && _intervals is null) || !InsidePlot(layout, position))
        {
            HideInspection();
            return;
        }
        _inspectionPosition = position;
        var index = _dataset is null ? -1 : BarInspection.Find(_dataset.Bars, layout.Coordinates, position.X);
        var observation = _intervals is null ? -1 : BarInspection.Find(_intervals, layout.Coordinates, position.X,
            b => b.StartUtc.Ticks, b => b.StartUtc.Ticks + b.Interval.Ticks);
        var interval = observation < 0 ? null : _intervals![observation];
        if (index != _inspectedIndex || interval != _inspectedInterval) _inspectionText = null;
        _inspectedInterval = interval;
        _inspectedIndex = index;
        // Pointer-only invalidation reuses the prepared candles, axes and pens.
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        using var boundsClip = context.PushClip(new Rect(Bounds.Size));
        context.DrawRectangle(ChartPalette.Background, null, new Rect(Bounds.Size));
        var layout = PrepareLayout();
        if (layout is null)
        {
            context.DrawText(_viewport is null ? _empty : _small, new Point(14, 12));
            return;
        }
        using (context.PushClip(layout.Plot))
        {
            foreach (var label in layout.Prices)
                context.DrawLine(ChartPalette.Grid, new(layout.Plot.Left, label.Coordinate), new(layout.Plot.Right, label.Coordinate));
            foreach (var label in layout.Times)
                context.DrawLine(ChartPalette.Grid, new(label.Coordinate, layout.Plot.Top), new(label.Coordinate, layout.Plot.Bottom));
            if (_selection is { } selected)
            {
                double left = layout.Coordinates.X(selected.StartUtcTicks);
                double right = layout.Coordinates.X(selected.EndUtcTicks);
                if (right > left)
                    context.DrawRectangle(SelectionBrush, null, new Rect(left, layout.Plot.Top, right - left, layout.Plot.Height));
            }
            foreach (var candle in layout.Candles)
            {
                var brush = candle.Direction > 0 ? ChartPalette.Rising : candle.Direction < 0 ? ChartPalette.Falling : ChartPalette.Doji;
                var pen = candle.Direction > 0 ? layout.RisingPen : candle.Direction < 0 ? layout.FallingPen : layout.DojiPen;
                context.DrawLine(pen, new(candle.X, candle.HighY), new(candle.X, candle.LowY));
                context.DrawRectangle(brush, null, candle.Body);
            }
            if (_priceMarker is { } marker)
            {
                var point = new Point(layout.Coordinates.X(marker.Time.UtcTicks), layout.Coordinates.Y(marker.Price));
                context.DrawEllipse(ChartPalette.Doji, ChartPalette.Grid, point, 5, 5);
            }
        }
        foreach (var label in layout.Prices) context.DrawText(label.Text, label.Origin);
        foreach (var label in layout.Times) context.DrawText(label.Text, label.Origin);
        context.DrawText(_utc, new Point(layout.Plot.Right + 8, layout.Plot.Bottom + 10));
        for (var i = 0; i < _studies.Count; i++) _studies[i].Renderer.Draw(context, StudyContext(layout, i));
        DrawInspection(context, layout);
    }

    private void DrawInspection(DrawingContext context, ChartLayout layout)
    {
        if (_inspectionPosition is not { } position) return;
        using (context.PushClip(layout.Plot))
        {
            context.DrawLine(ChartPalette.Crosshair, new(position.X, layout.Plot.Top), new(position.X, layout.Plot.Bottom));
            context.DrawLine(ChartPalette.Crosshair, new(layout.Plot.Left, position.Y), new(layout.Plot.Right, position.Y));
        }
        if (_inspectionText is null)
        {
            if (InspectionReadout is not { } readout) return;
            var studyValues = _studies.Where(_ => _inspectedIndex >= 0).Select(s => s.Renderer.Inspect(_inspectedIndex) is { } value ? $"{s.InstanceId.ToString()[..6]} · {value}" : null).Where(s => s is not null);
            _inspectionText = ChartPalette.Text(readout + string.Concat(studyValues.Select(s => "\n" + s)));
            _inspectionText.MaxTextWidth = Math.Max(1, layout.Plot.Width - 20);
            // On a short/narrow chart, use the control's available space before giving up detail.
            if (_inspectionText.Height + 16 > layout.Plot.Height)
                _inspectionText.MaxTextWidth = Math.Max(1, Bounds.Width - 20);
        }
        // Never silently clip or round an exact value when the control cannot fit the readout.
        var text = _inspectionText.Height + 16 <= Bounds.Height ? _inspectionText : _smallInspection;
        var width = text.Width + 12;
        var height = text.Height + 8;
        var x = position.X < layout.Plot.Center.X ? layout.Plot.Right - width - 4 : layout.Plot.Left + 4;
        var origin = new Point(Math.Clamp(x, 4, Math.Max(4, Bounds.Width - width - 4)),
            Math.Min(layout.Plot.Top + 4, Bounds.Height - height - 4));
        context.DrawRectangle(ChartPalette.Background, ChartPalette.Grid, new Rect(origin, new Size(width, height)));
        context.DrawText(text, origin + new Vector(6, 4));
    }
}
