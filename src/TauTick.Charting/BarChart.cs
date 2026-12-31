using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TauTick.MarketData;
using TauTick.Charting.Studies;

namespace TauTick.Charting;

public enum ChartWheelMode { ZoomXY, Zoom, Scroll }

/// <summary>Candles, time and price navigation and exact inspection of an immutable bar snapshot.</summary>
public sealed partial class BarChart : Control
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
            new(layout.Plot.Left, layout.Plot.Bottom, layout.Plot.Width, ChartLayout.TimeAxisHeight), new(0, 0, 14, Bounds.Height),
            new(layout.Plot.Left, top, layout.Plot.Width, Math.Clamp(_studies[index].Renderer.ReservedHeight, 0, 200) * scale),
            _topLevel?.RenderScaling ?? 1, index, viewport.StartTicks, viewport.EndTicks, viewport.Low, viewport.High,
            Typeface.Default, ChartPalette.Foreground, ChartPalette.Background, layout.Coordinates.X,
            layout.Coordinates.Y, layout.Visible.Start, layout.Visible.End);
    }
    private ChartViewport? _viewport;
    private ChartViewport? _fittedViewport;
    private (ChartViewport? View, ChartNavigation.Anchor? Time, ChartNavigation.Anchor? Price, decimal ScrollRemainder) _wheel;
    private ChartLayout? _layout;
    private TopLevel? _topLevel;
    private Size _layoutSize;
    private double _layoutScaling;
    private bool _layoutValid;
    private IPointer? _dragPointer;
    private ChartViewport? _dragViewport;
    private bool _dragged;
    private (DragArea Area, Point Position, Bar? Bar)? _pendingClick;
    private IDisposable? _clickTimer;
    private ChartTimeRange? _selection;
    private (DateTimeOffset Time, decimal Price)? _priceMarker;
    private TimeSpan _interval;
    private static readonly IBrush SelectionBrush = Brush.Parse("#5069AAFF").ToImmutable();
    public event Action<Bar>? BarClicked;
    public event Action<decimal>? PricePicked;
    public bool PickingPrice
    {
        get;
        set
        {
            if (field != value) FinishPendingClick(dispatch: false);
            field = value;
        }
    }
    public decimal? WatchedPrice
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            _watchedPriceLabel = value.HasValue
                ? ChartPalette.Text(value.Value.ToString("G29", System.Globalization.CultureInfo.InvariantCulture)) : null;
            InvalidateVisual();
        }
    }
    private FormattedText? _watchedPriceLabel;
    private static readonly IPen WatchedPricePen = new Pen(ChartPalette.Doji, 1, DashStyle.Dash).ToImmutable();
    public bool PickingBars
    {
        get;
        set
        {
            if (field != value) FinishPendingClick(dispatch: false);
            field = value;
        }
    }

    public void Highlight(Bar? bar) => HighlightRange(bar is null ? null : new(bar.StartUtc.Ticks, bar.EndUtc.Ticks));

    public void HighlightRange(ChartTimeRange? range)
    {
        VerifyAccess();
        if (_selection == range) return;
        _selection = range;
        InvalidateVisual();
    }

    public (DateTimeOffset Time, decimal Price)? PriceMarker => _priceMarker;

    public void SetPriceMarker((DateTimeOffset Time, decimal Price)? marker)
    {
        VerifyAccess();
        if (_priceMarker == marker) return;
        _priceMarker = marker;
        InvalidateVisual();
    }

    internal Point? MarkerPoint(ChartLayout layout)
    {
        if (_priceMarker is not { } marker) return null;
        var map = layout.Coordinates;
        var viewport = map.Viewport;
        if (!HasPrices && !viewport.IsPriceManual ||
            viewport.Low == viewport.High && marker.Price != viewport.Low) return null;
        var point = new Point(map.X(marker.Time.UtcTicks), map.Y(marker.Price));
        return layout.Plot.Contains(point) ? point : null;
    }

    private FootprintSeries? _footprints;
    private FootprintLayout _footprintLayout = FootprintLayout.Compact;
    private bool _allowFootprints;
    private bool _zoomNotificationPending;
    public event Action? FootprintZoomChanged;
    public bool CloseFootprintZoom
    {
        get { PrepareLayout(); return _footprintLayout.CloseZoom; }
    }
    public bool CrowdedFootprintRows => _footprintLayout.Crowded;
    public bool ShowingFootprints => _footprintLayout.Showing;

    public void SetFootprints(bool enabled, FootprintSeries? detail)
    {
        VerifyAccess();
        bool sameGrid = ReferenceEquals(detail, _footprints) ||
            (detail is not null && _footprints is not null && detail.Bars == _footprints.Bars);
        _footprints = detail;
        if (_allowFootprints == enabled && sameGrid) return;
        _allowFootprints = enabled;
        InvalidateLayout();
    }

    private Point _dragOrigin;
    private enum DragArea { None, Plot, TimeAxis, PriceAxis }
    private DragArea _dragArea;
    private Rect _dragPlot;
    private bool _dragStartedWithPrices;
    private bool HasPrices => _dataset is not null || hasDepthPrices;
    private static readonly Cursor TimeCursor = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor PriceCursor = new(StandardCursorType.SizeNorthSouth);
    private Point? _inspectionPosition;
    private int _inspectedIndex = -1;
    private IReadOnlyList<TimeBarInterval>? _intervals;
    private TimeBarInterval? _inspectedInterval;
    private FootprintLevel? _inspectedRow;
    private FormattedText? _inspectionText;
    private readonly FormattedText _empty = ChartPalette.Text("No bar data");
    private readonly FormattedText _small = ChartPalette.Text("Enlarge chart to show axes");
    private readonly FormattedText _smallInspection = ChartPalette.Text("Enlarge chart to inspect values");
    private DisplayTimeZone _displayZone = DisplayTimeZone.Utc;

    public DisplayTimeZone DisplayZone
    {
        get => _displayZone;
        set
        {
            VerifyAccess();
            ArgumentNullException.ThrowIfNull(value);
            if (_displayZone == value) return;
            _displayZone = value;
            InvalidateLayout();
        }
    }

    public BarChart()
    {
        ClipToBounds = true;
        Focusable = true;
        var wheel = new MenuItem { Header = "Mouse wheel" };
        AutomationProperties.SetAutomationId(wheel, "ChartWheelMode");
        foreach (var mode in Enum.GetValues<ChartWheelMode>())
        {
            var item = new MenuItem
            {
                Header = mode == ChartWheelMode.ZoomXY ? "Zoom XY" : mode.ToString(),
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = WheelMode == mode
            };
            AutomationProperties.SetAutomationId(item, $"Wheel{mode}");
            item.Click += (_, _) => WheelMode = mode;
            WheelModeChanged += selected => item.IsChecked = mode == selected;
            wheel.Items.Add(item);
        }
        ContextMenu = new ContextMenu { Items = { wheel } };
    }

    public ChartWheelMode WheelMode
    {
        get;
        set
        {
            VerifyAccess();
            if (field == value || !Enum.IsDefined(value)) return;
            field = value;
            _wheel = default;
            WheelModeChanged?.Invoke(value);
        }
    }

    public event Action<ChartWheelMode>? WheelModeChanged;
    internal ChartViewport? Viewport => _viewport;
    public event Action? VisibleTimeRangeChanged;
    public event Action? ViewportChanged;
    /// <summary>Raised before viewport notifications for an explicit Fit, even when already fitted.</summary>
    public event Action? FittedToData;
    public ChartPriceRange? ManualPriceRange => _viewport?.ManualPriceRange;

    public bool TryRestorePriceRange(ChartPriceRange? range)
    {
        VerifyAccess();
        if (_viewport is null || _fittedViewport is null || (range is { } r && r.High <= r.Low)) return false;
        ResetInteraction();
        ChangeViewport(_viewport.WithPrices(range, _fittedViewport));
        return true;
    }

    public ChartTimeRange? VisibleTimeRange
    {
        get
        {
            VerifyAccess();
            return _viewport is { } v ? new(v.StartTicks, v.EndTicks) : null;
        }
    }

    /// <summary>Visible time may include empty space on either side of the loaded data.</summary>
    public bool TryRestoreTimeRange(ChartTimeRange range)
    {
        VerifyAccess();
        if (_viewport is null || !range.IsValidFor(_interval)) return false;
        ResetInteraction();
        ChangeViewport(_viewport.WithTime(range.StartUtcTicks, range.EndUtcTicks));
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
            string? price = InspectedBar is { } bar ? BarInspection.Format(bar, DisplayZone) : null;
            if (_inspectedInterval is not { } interval)
                return price ?? (_intervals is not null && _inspectionPosition.HasValue ? "No published coverage · V unknown" : null);
            string header = price ?? $"{DisplayZone.Format(interval.StartUtc)}\nV {interval.Volume?.ToString() ?? "unknown"}";
            string coverage = interval.IsKnownQuiet ? "Quiet · complete coverage" : $"{interval.Coverage} coverage";
            string correction = interval.CorrectionRecord is { } record ? $" · corrected at record {record}" : "";
            string row = _inspectedRow is { } level ? FormattableString.Invariant(
                $"\n{level.PriceNanos / 1_000_000_000m:G29} · Bid {level.SellVolume} × Ask {level.BuyVolume} · ? {level.UnknownVolume}") : "";
            return $"{header}{row}\n{coverage} · {(interval.IsClosed ? "closed" : "open")}{correction}";
        }
    }

    /// <summary>Prepared interval observations accompanying the current plotted snapshot, including unpriced intervals.</summary>
    public void SetIntervals(IReadOnlyList<TimeBarInterval>? intervals)
    {
        VerifyAccess();
        if (ReferenceEquals(_intervals, intervals)) return;
        _intervals = intervals;
        if (_footprints is not null) InvalidateLayout();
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
    public void SetDataset(BarDataset dataset, ChartTimeRange? timeRange, bool preserveNavigation = false) =>
        SetDataset(dataset, timeRange, preserveNavigation, []);

    /// <summary>Installs candles and their prepared study visuals at the same display boundary.</summary>
    public void SetDataset(BarDataset dataset, ChartTimeRange? timeRange, bool preserveNavigation, IEnumerable<StudyVisual> studies)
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
        ReplaceDataset(dataset, viewport, dataset.Interval, preserveNavigation,
            studies.Where(s => ReferenceEquals(s.Dataset, dataset)).ToArray());
    }

    /// <summary>Show a bounded UTC time axis with no prices or candles.</summary>
    public void SetEmptyTimeRange(ChartTimeRange range, TimeSpan interval, bool preserveNavigation = false)
    {
        VerifyAccess();
        var viewport = new ChartViewport(range.StartUtcTicks, range.EndUtcTicks, 0, 0);
        if (interval <= TimeSpan.Zero || interval.Ticks > viewport.EndTicks - viewport.StartTicks)
            throw new ArgumentOutOfRangeException(nameof(interval));
        ReplaceDataset(null, viewport, interval, preserveNavigation);
    }

    /// <summary>Releases the current dataset and viewport.</summary>
    public void ClearDataset()
    {
        VerifyAccess();
        ReplaceDataset(null, null, default);
    }

    private void ReplaceDataset(BarDataset? dataset, ChartViewport? viewport, TimeSpan interval, bool preserveNavigation = false,
        IReadOnlyList<StudyVisual>? studies = null)
    {
        candleFit = viewport;
        liquidity = [];
        hasDepthPrices = false;
        if (preserveNavigation && viewport is not null && _viewport is { } current && _interval == interval
            && _fittedViewport?.StartTicks == viewport.StartTicks && _fittedViewport.EndTicks == viewport.EndTicks)
        {
            _intervals = null;
            _dataset = dataset;
            _studies = studies ?? [];
            _fittedViewport = viewport;
            _viewport = current.WithPrices(current.ManualPriceRange, viewport);
            InvalidateLayout();
            if (_inspectionPosition is { } pointer) UpdateInspection(pointer);
            return;
        }

        var manual = preserveNavigation ? ManualPriceRange : null;
        ResetInteraction();
        _studies = studies ?? [];
        _footprints = null;
        _selection = null;
        _priceMarker = null;
        _intervals = null;
        _dataset = dataset;
        _interval = interval;
        _fittedViewport = viewport;
        _viewport = manual.HasValue ? viewport?.WithPrices(manual, viewport) : viewport;
        InvalidateLayout();
        VisibleTimeRangeChanged?.Invoke();
        ViewportChanged?.Invoke();
    }

    /// <summary>Fits the complete accepted dataset without changing its bars or timeframe.</summary>
    public void FitToData()
    {
        VerifyAccess();
        FinishPendingClick(dispatch: true);
        if (_fittedViewport is null) return;
        ResetInteraction();
        _viewport = _fittedViewport;
        InvalidateLayout();
        FittedToData?.Invoke();
        VisibleTimeRangeChanged?.Invoke();
        ViewportChanged?.Invoke();
    }

    // Test/measurement harness access only; normal navigation goes through native pointer input.
    internal void SetVisibleTimeRange(DateTimeOffset start, DateTimeOffset end)
    {
        VerifyAccess();
        if (_viewport is null) throw new InvalidOperationException("Supply a dataset first.");
        if (start.Offset != TimeSpan.Zero || end.Offset != TimeSpan.Zero)
            throw new ArgumentException("Viewport boundaries must be UTC.");
        ResetInteraction();
        _viewport = _viewport.WithTime(start.Ticks, end.Ticks);
        InvalidateLayout();
        VisibleTimeRangeChanged?.Invoke();
        ViewportChanged?.Invoke();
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
                ? ChartLayout.Create(_dataset, _viewport, new Size(size.Width, size.Height - ReservedHeight), scaling,
                    _fittedViewport, hasDepthPrices, DisplayZone) : null;
            var prior = _footprintLayout;
            _footprintLayout = _allowFootprints && _layout is not null
                ? FootprintLayout.Create(_layout, _dataset, _interval, _footprints, _intervals, prior.CloseZoom, prior.Showing)
                : FootprintLayout.Compact;
            if ((prior.CloseZoom, prior.Crowded, prior.Showing) !=
                (_footprintLayout.CloseZoom, _footprintLayout.Crowded, _footprintLayout.Showing) && !_zoomNotificationPending)
            {
                _zoomNotificationPending = true;
                Dispatcher.UIThread.Post(() => { _zoomNotificationPending = false; FootprintZoomChanged?.Invoke(); });
            }
            if (_inspectionPosition is { } pointer && _inspectedInterval is { } observation)
                _inspectedRow = _footprintLayout.Hit(observation.StartUtc, pointer.Y)?.Level;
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
            ResetInteraction(dispatchClick: true);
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
        ResetInteraction(dispatchClick: true);
        InvalidateLayout();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.D0 && e.KeyModifiers == KeyModifiers.Control)
        {
            FitToData();
            e.Handled = true;
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Pointer.Type != PointerType.Mouse || e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
            return;
        var position = e.GetPosition(this);
        var layout = PrepareLayout();
        if (layout is null) return;
        var area = HitArea(layout, position);
        if (_pendingClick is { } prior)
        {
            if (e.ClickCount > 1 && prior.Area == area)
            {
                // The second press arrived in time. Its release or drag decides the first click.
                _clickTimer?.Dispose();
                _clickTimer = null;
            }
            else
            {
                FinishPendingClick(dispatch: true);
                layout = PrepareLayout();
                if (layout is null) return;
                area = HitArea(layout, position);
            }
        }
        if (area == DragArea.None && (_studies.Count == 0 || PickingBars)) return;
        _wheel = default;
        _dragged = false;
        _dragOrigin = position;
        _dragPlot = layout.Plot;
        _dragViewport = _viewport;
        _dragStartedWithPrices = HasPrices;
        _dragArea = area;
        _dragPointer = e.Pointer;
        e.Pointer.Capture(this);
        UpdateCursor(area);
        UpdateInspection(position);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (e.Pointer.Type != PointerType.Mouse) return;
        var position = e.GetPosition(this);
        if (e.Pointer == _dragPointer)
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                _dragged |= double.Hypot(position.X - _dragOrigin.X, position.Y - _dragOrigin.Y) >= 3;
                if (_dragged) ApplyDrag(position);
            }
            else
            {
                FinishPendingClick(dispatch: true);
                EndDrag();
            }
        }
        UpdateInspection(position);
        if (PrepareLayout() is { } prepared)
        {
            UpdateCursor(IsDragging ? _dragArea : HitArea(prepared, position));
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
        var pressedArea = _dragArea;
        bool clicked = !_dragged && double.Hypot(position.X - _dragOrigin.X, position.Y - _dragOrigin.Y) < 3;
        if (!clicked) ApplyDrag(position);
        EndDrag();
        if (PrepareLayout() is { } layout)
        {
            var area = HitArea(layout, position);
            UpdateInspection(position);
            if (clicked && area == pressedArea) CompleteClick(area, position, layout);
            else FinishPendingClick(dispatch: true);
            UpdateCursor(area);
        }
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (e.Pointer == _dragPointer) ResetInteraction(dispatchClick: true);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (!IsDragging) UpdateCursor(DragArea.None);
        HideInspection();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var position = e.GetPosition(this);
        var layout = PrepareLayout();
        if (layout is null || HitArea(layout, position) == DragArea.None ||
            !double.IsFinite(e.Delta.Y) || e.Delta.Y == 0) return;
        FinishPendingClick(dispatch: true);
        EndDrag();
        layout = PrepareLayout();
        if (layout is null || _viewport is not { } view) return;
        var area = HitArea(layout, position);
        if (area == DragArea.None) return;
        UpdateCursor(area);
        var delta = Math.Clamp(e.Delta.Y, -100, 100);
        var mode = area == DragArea.TimeAxis || e.KeyModifiers.HasFlag(KeyModifiers.Control)
            ? ChartWheelMode.Zoom : WheelMode;
        // Only carry an anchor or a partial scroll forward from our own last result.
        if (!ReferenceEquals(view, _wheel.View)) _wheel = default;
        if (area == DragArea.Plot && mode == ChartWheelMode.Scroll)
        {
            (view, var remainder) = ChartNavigation.Scroll(view, (decimal)delta, _wheel.ScrollRemainder);
            _wheel = (view, null, null, remainder);
        }
        else
        {
            var scale = Math.Pow(1.2, -delta);
            var (point, origin) = WheelAnchorPoints(e, position);
            ChartNavigation.Anchor? time = null, price = null;
            if (area != DragArea.PriceAxis)
            {
                var fraction = layout.Coordinates.TimeFractionAt(point.X, origin.X);
                time = _wheel.Time is { } t && t.Fraction == fraction ? t : ChartNavigation.TimeAnchor(view, fraction);
                view = ChartNavigation.Zoom(view, _interval, time.Value, scale);
                if (view.StartTicks == 0 || view.EndTicks == DateTimeOffset.MaxValue.Ticks) time = null;
            }
            if (area == DragArea.PriceAxis || (mode == ChartWheelMode.ZoomXY && HasPrices))
            {
                var fraction = area == DragArea.PriceAxis ? 0.5m : layout.Coordinates.PriceAnchorFractionAt(point.Y, origin.Y);
                price = _wheel.Price is { } p && p.Fraction == fraction ? p : ChartNavigation.PriceAnchor(view, fraction);
                view = ChartNavigation.ScalePrice(view, scale, price.Value);
                if (view.Low == decimal.MinValue || view.High == decimal.MaxValue) price = null;
            }
            _wheel = (view, time, price, 0);
        }
        ChangeViewport(view);
        UpdateInspection(position);
        e.Handled = true;
    }

    private (Point Pointer, Point Origin) WheelAnchorPoints(PointerWheelEventArgs e, Point local)
    {
        // In a split pane, subtracting the pane offset in logical coordinates
        // can already lose the pointed pixel. Subtract in decimal pixel units
        // instead. Leave any non-translation transform to Avalonia.
        if (_topLevel is { } root && this.TransformToVisual(root) is { } transform &&
            transform == Matrix.CreateTranslation(transform.M31, transform.M32))
            return (e.GetPosition(root), new(transform.M31, transform.M32));
        return (local, default);
    }

    private DragArea HitArea(ChartLayout layout, Point position)
    {
        var plot = layout.Plot;
        if (InsidePlot(layout, position)) return DragArea.Plot;
        if (HasPrices && position.X >= plot.Right && position.X < Bounds.Width
            && position.Y >= plot.Top && position.Y < plot.Bottom) return DragArea.PriceAxis;
        if (position.X >= plot.Left && position.X < plot.Right && position.Y >= plot.Bottom
            && position.Y < Bounds.Height - ReservedHeight) return DragArea.TimeAxis;
        return DragArea.None;
    }

    private void UpdateCursor(DragArea area) => Cursor = area switch
    {
        DragArea.PriceAxis => PriceCursor,
        DragArea.TimeAxis => TimeCursor,
        _ => null
    };

    private void CompleteClick(DragArea area, Point position, ChartLayout layout)
    {
        if (area == DragArea.Plot && PickingPrice)
        {
            if ((HasPrices || layout.Coordinates.Viewport.IsPriceManual) &&
                layout.Coordinates.PriceAt(position.Y, _dataset?.Instrument.TickSize) is { } price)
                PricePicked?.Invoke(price);
            return;
        }
        if (area == DragArea.Plot && PickingBars)
        {
            if (InspectedBar is { } bar) BarClicked?.Invoke(bar);
            return;
        }
        if (area is not (DragArea.PriceAxis or DragArea.Plot))
        {
            StudyClick(position, layout);
            return;
        }

        // Only two completed clicks in the same active area can reset the viewport.
        if (_pendingClick.HasValue)
        {
            FinishPendingClick(dispatch: false);
            if (area == DragArea.PriceAxis) TryRestorePriceRange(null);
            else
            {
                FitToData();
                UpdateInspection(position);
            }
            return;
        }

        _pendingClick = (area, position, InspectedBar);
        var delay = this.GetPlatformSettings()?.GetDoubleTapTime(PointerType.Mouse) ?? TimeSpan.Zero;
        _clickTimer = DispatcherTimer.RunOnce(() => FinishPendingClick(dispatch: true), delay);
    }

    private void FinishPendingClick(bool dispatch)
    {
        _clickTimer?.Dispose();
        _clickTimer = null;
        var click = _pendingClick;
        _pendingClick = null;
        if (!dispatch || click is not { } single) return;
        if (_studies.Count > 0 && PrepareLayout() is { } layout && StudyClick(single.Position, layout)) return;
        if (single.Bar is { } bar) BarClicked?.Invoke(bar);
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        FinishPendingClick(dispatch: true);
    }

    private bool StudyClick(Point position, ChartLayout layout)
    {
        if (PickingBars) return false;
        for (var i = _studies.Count - 1; i >= 0; i--)
            if (_studies[i].Renderer.PointerPressed(position, StudyContext(layout, i))) return true;
        return false;
    }

    private static double DragScale(double distance) => Math.Pow(2, Math.Clamp(distance / 160, -10, 10));

    private void ApplyDrag(Point position)
    {
        FinishPendingClick(dispatch: true);
        if (_dragViewport is not { } start || _fittedViewport is not { } fit) return;
        var delta = position - _dragOrigin;
        var view = start;
        switch (_dragArea)
        {
            case DragArea.None: return;
            case DragArea.PriceAxis:
                if (!HasPrices) return;
                view = ChartNavigation.ScalePrice(start, DragScale(delta.Y));
                break;
            case DragArea.TimeAxis:
                var anchor = (_dragOrigin.X - _dragPlot.Left) / _dragPlot.Width;
                view = ChartNavigation.Zoom(start, _interval, anchor, DragScale(delta.X));
                break;
            case DragArea.Plot:
                view = ChartNavigation.Pan(start, -delta.X / _dragPlot.Width);
                view = _dragStartedWithPrices && HasPrices
                    ? ChartNavigation.PanPrice(view, delta.Y / (_dragPlot.Height * ChartCoordinates.PriceHeightFraction))
                    : view.WithPrices(ManualPriceRange, fit);
                break;
        }
        // Automatic prices follow the latest replay frame even during a time-only gesture.
        ChangeViewport(view.IsPriceManual ? view : view.WithPrices(null, fit));
    }

    private void ChangeViewport(ChartViewport viewport)
    {
        if (_viewport == viewport) return;
        bool timeChanged = _viewport?.StartTicks != viewport.StartTicks || _viewport.EndTicks != viewport.EndTicks;
        _viewport = viewport;
        InvalidateLayout();
        if (timeChanged) VisibleTimeRangeChanged?.Invoke();
        ViewportChanged?.Invoke();
    }

    private void EndDrag()
    {
        var pointer = _dragPointer;
        _dragPointer = null;
        _dragViewport = null;
        _dragArea = DragArea.None;
        if (pointer?.Captured == this) pointer.Capture(null);
    }

    private void ResetInteraction(bool dispatchClick = false)
    {
        _wheel = default;
        FinishPendingClick(dispatchClick);
        EndDrag();
        UpdateCursor(DragArea.None);
        HideInspection();
    }

    private void HideInspection()
    {
        _inspectionPosition = null;
        _inspectedIndex = -1;
        _inspectedRow = null;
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
        var row = interval is null ? null : _footprintLayout.Hit(interval.StartUtc, position.Y)?.Level;
        if (index != _inspectedIndex || interval != _inspectedInterval || row != _inspectedRow) _inspectionText = null;
        _inspectedRow = row;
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
            DrawLiquidity(context, layout);
            if (_selection is { } selected && layout.TimeBand(selected.StartUtcTicks, selected.EndUtcTicks) is { } band)
                context.DrawRectangle(SelectionBrush, null, band);
            // Bound even the wicks crossing the pane before composition.
            // Include one extra pixel for minimum-height bodies at the edges.
            var top = layout.Plot.Top - layout.Pixel;
            var bottom = layout.Plot.Bottom + layout.Pixel;
            foreach (var candle in layout.Candles)
            {
                if (candle.LowY < top || candle.HighY > bottom) continue;
                var brush = candle.Direction > 0 ? ChartPalette.Rising : candle.Direction < 0 ? ChartPalette.Falling : ChartPalette.Doji;
                var pen = candle.Direction > 0 ? layout.RisingPen : candle.Direction < 0 ? layout.FallingPen : layout.DojiPen;
                context.DrawLine(pen, new(candle.X, Math.Max(candle.HighY, top)), new(candle.X, Math.Min(candle.LowY, bottom)));
                context.DrawRectangle(brush, null, candle.Body);
            }
            _footprintLayout.Draw(context);
            DrawWatchedPrice(context, layout);
            if (MarkerPoint(layout) is { } point)
                context.DrawEllipse(ChartPalette.Doji, ChartPalette.Grid, point, 5, 5);
        }
        foreach (var label in layout.Prices) context.DrawText(label.Text, label.Origin);
        foreach (var label in layout.Times) context.DrawText(label.Text, label.Origin);
        context.DrawText(layout.Zone, new Point(layout.Plot.Right + 8, layout.Plot.Bottom + ChartLayout.TimeLabelPadding));
        for (var i = 0; i < _studies.Count; i++) _studies[i].Renderer.Draw(context, StudyContext(layout, i));
        DrawInspection(context, layout);
    }

    private void DrawWatchedPrice(DrawingContext context, ChartLayout layout)
    {
        var viewport = layout.Coordinates.Viewport;
        if (WatchedPrice is not { } price || _watchedPriceLabel is not { } label ||
            !HasPrices && !viewport.IsPriceManual || viewport.Low == viewport.High && price != viewport.Low) return;
        var plot = layout.Plot;
        var y = layout.Coordinates.Y(price);
        if (y < plot.Top || y > plot.Bottom) return;
        context.DrawLine(WatchedPricePen, new(plot.Left, y), new(plot.Right, y));
        if (label.Width + 6 > plot.Width || label.Height > plot.Height) return;
        var top = Math.Clamp(y - label.Height / 2, plot.Top, plot.Bottom - label.Height);
        var left = plot.Right - label.Width - 6;
        context.DrawRectangle(ChartPalette.Background, null, new Rect(left, top, label.Width + 6, label.Height));
        context.DrawText(label, new(left + 3, top));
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
