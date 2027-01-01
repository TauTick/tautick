# Candle chart control

For [research charts](research-workspace.md#display-and-bar-rules), the same viewport draws prepared liquidity columns and grouped footprints. When only resting orders supply prices, the plot still pans vertically and the price axis supports drag to scale and double-click to reset. Resetting that axis preserves the time viewport. A separate ordinal ActivityChart displays session-anchored tick and range bars with tied timestamps. A gold dot marks an unfinished bar and a purple line marks incomplete coverage from session open. Zoom and Back preserve the prepared session coverage.

`TauTick.Charting.BarChart` draws an immutable `BarDataset` as candles with price
and time axes. It uses Avalonia's `DrawingContext` on the application's
Skia backend. It has no adapter dependency, file access or market calculations.

Set `BarChart.DisplayZone` to a [display time zone](workspace.md#display-time-zone) to relabel the axis and any active inspection. UTC is the default. Tick positions, bar hit tests, selections and price markers always use the original UTC instants. The gutter identifies UTC, the full fixed offset or New York. In New York, ticks show EST or EDT for their own instant. On a narrow axis with one long timestamp, the abbreviation can move to the gutter.

## Bid × Ask footprints

The main workspace supplies immutable price levels for the same instrument, timeframe and cursor as its candles. A regular historical pane uses the [explicit detail command](workspace.md#replay-a-recorded-range) for one recording. Zoom alone reveals only prepared rows. A bar slot enters close zoom at 96 logical pixels and leaves below 76. The columns must also fit their largest visible quantities, with six extra pixels to enter. The minimum vertical distance uses the smaller of the known tick and observed adjacent price spacing. Rows need a text line plus two pixels, with four extra pixels to enter. A flat one-price chart can show its single row. Horizontal wheel or axis zoom and vertical axis stretch use the normal transforms at each display scale.

Each visible slot retains a slim OHLC body and wick. The left column shows seller-initiated volume and the right column buyer-initiated volume. A separate `?n` shows unknown volume. A suffix on the ask cell marks the coverage of the whole bar (`*` partial, `†` missing). Unpriced intervals keep their UTC slot. Hovering identifies the interval, row price and side quantities. In Research the row price can be the lower bound of a group of ticks. Prepared levels carry the group width. For each visible group the chart centers the text within the portion of its price band intersecting the viewport. The layout checks the distance between displayed centers after clipping. When adjacent labels cannot fit, all candles keep their usual positions and widths. Regular panes retain exact prices. The renderer shapes visible price rows and clips the cells, text, wick and selection at the plot. Loading, unavailable detail and crowded rows retain candles and a status in the workspace.

Run the shared native chart fixture with `dotnet run --project tests/TauTick.Charting.Native -- --footprints --trace-input`. It opens the synthetic 12:00 UTC bar selected in a wider viewport. Zoom until the row at 100 reads 3 on the bid and 2 on the ask. [Validation](workspace-validation.md#recorded-mbo-footprints)

## Public usage and lifetime

The workspace can arm `PickingPrice` for one plot click. `PricePicked` returns the price from the inverse of the candle and footprint Y transform, including the plot's headroom. Dragging still pans. The host supplies `WatchedPrice` to draw a horizontal line within the plot and owns the pin's lifetime. A flat chart supplies its one price. A viewport with neither priced bars nor a manual price scale accepts exact entry in the workspace. [Price inspection](workspace.md#inspect-resting-liquidity)

Create the control in an Avalonia application and give it layout space, for example
as a stretching child of a `Grid`. Use the existing foundation API on the UI thread:

```csharp
var chart = new BarChart();
chart.SetDataset(accepted.Dataset); // BarReadResult.Success from the application
chart.SetDataset(replacement);     // Replaces the snapshot and fits the entire dataset
chart.ClearDataset();              // Idempotent; removes candles and axes
chart.FitToData();                 // Fits the accepted dataset; no-op when clear
```

`Dataset` remains the original immutable snapshot. Null replacement throws without
discarding it. The control owns no disposable dataset resources. It displays
"No bar data" when clear and an enlargement message when there is insufficient
space for readable axes. The application supplies instrument/provenance information
outside the chart, as established by the foundation contract.

The workspace’s **Fit** action and a primary-button double-click in the plot
restore the fitted UTC range and automatic price scaling. A workspace chart fits the selected timeframe intervals spanned by
the file or the entire [selection of daily files](workspace.md#browse-several-daily-recordings).
When the slot width falls below one device pixel, bars centered in the same
pixel column share one drawing with their first open, highest high, lowest low
and last close. Empty columns stay blank. Zoom, inspection and studies still
use the original bars. The fitted range for a minute CSV includes the earliest and latest supplied minutes
across all contracts. Only the selected contract supplies the candles. A generated chart
fits the entire UTC day, including empty time before and after trading. The host
can pass a wider time range with `SetDataset(dataset, range)` or display an unpriced
range with `SetEmptyTimeRange(range, interval)`. Replacing the input releases
inspection and pointer capture. Each host owns its interval selection and supplies
the highlight. Its horizontal fill follows the projected UTC boundaries at every zoom level, including when the selected interval spans less than one logical pixel. [Workspace range replay](workspace.md) · [Generated charts](workspace.md#generate-synthetic-data-offline)

## Navigation and candle inspection

Candles and Bid × Ask footprints share a viewport. Right-click a chart and choose **Mouse wheel** to set its plot behavior. Each wheel event uses the pointer's current region. Wheel up zooms in and wheel down zooms out.

| Mouse gesture | Effect |
| --- | --- |
| Wheel over the plot in **Zoom XY** (default) | Scale both axes around the pointed time and price. An unpriced plot zooms in time. |
| Wheel over the plot in **Zoom**, or Ctrl+wheel over the plot in any mode | Zoom time around the pointer and keep the price scale. |
| Wheel over the plot in **Scroll** | Pan toward earlier time on wheel up and later time on wheel down. |
| Wheel over the bottom axis or drag its labels left / right | Spread candles apart / bring them closer. The pointed time at the wheel event or initial press anchors the zoom. Prices hold. |
| Wheel over the right axis or drag its labels up / down | Stretch / compress candle heights around the middle price. The UTC range and candle spacing stay fixed. |
| Drag anywhere in the plot, including empty space | Move candles with the pointer horizontally, vertically or diagonally. |
| Double-click the price labels | Resume automatic fitting to the current snapshot’s price extrema at the same UTC range. Subsequent replay frames fit their own extrema. |
| Double-click the plot, press Ctrl+0 on the focused chart or use **Fit** | Restore the full UTC overview and automatic prices. During workspace range picking, plot clicks select endpoints. |

Fit uses the loaded extent. Visible time can extend beyond either end or lie entirely outside it. A view spans at least one bar interval and stays within the representable UTC calendar. Empty margins trigger no reads and provide no bars, zero-volume observations, replay endpoints or study anchors.

Zoom uses the pointer coordinates before inspection rounds a time or snaps a price to a tick. At fractional display scales, the chart converts the pointer and pane origin to physical pixel units before subtracting them. This preserves subpixel positions in split panes. Repeated wheel steps at the same position keep the original anchor for each active axis. Moving the pointer or changing the view sets a new anchor on the affected axis.

At high magnification, UTC bounds round to 100 ns and prices to the available decimal precision. Reversing the wheel at the minimum widens the range on the first step when room remains. Several steps can show the same price label if the visible range is still smaller than one instrument tick.

Price scaling and vertical movement set a manual range that holds through replay updates. A flat candle keeps its exact OHLC. Its first vertical gesture uses a nominal one-price-unit span around the flat value, subject to decimal precision. A drag started on an unpriced chart pans time until release, even if replay publishes its first candle mid-drag.

The active axis shows a directional resize cursor. A drag of 160 logical pixels doubles or halves the span, up to a factor of 1024 per drag. A wheel unit scales by a factor of 1.2 or scrolls one tenth of the time span. Fractional deltas apply proportionally. **Scroll** carries forward movement smaller than 100 ns, so ten wheel units move even a one-tick view by its full width. A new gesture, mode change or restored view clears that remainder. Movement past a calendar edge is discarded. [ATAS chart navigation](https://help.atas.net/en/support/solutions/articles/72000602265) · [ATAS price-axis reset](https://help.atas.net/en/support/solutions/articles/72000660402)

- Move within the plot for a crosshair and the bar’s exact start in the selected zone, OHLC and volume.
  A bar owns the half-open interval `[StartUtc, EndUtc)`. Priced readouts retain
  seven fractional time digits (100 ns), decimal prices and integer volume.
  With only a bar dataset, a gap displays the crosshair alone. The workspace also
  supplies interval observations. A known quiet interval reports zero volume.
  A gap with no published coverage reports unknown volume. Neither displays an
  OHLC price. The panel wraps within the chart and prompts for more space when needed.
- Movement of three logical pixels distinguishes a drag from a click. A captured drag
  can continue outside the plot or window, where inspection hides. A single plot click
  selects after the system double-click interval, or sooner if a drag, wheel zoom or
  Fit action follows. Two completed plot clicks within the system double-click interval
  fit the chart and keep the selected replay interval and cursor. Explicit workspace
  range picking accepts each click immediately.
  Release, capture loss, reset, replacement, clear and detachment end capture. Resize
  and display-scale changes preserve a completed candle click, cancel an active drag
  and hide inspection. The next pointer move uses the new logical coordinates.

Navigation never resamples, fills missing intervals or changes bar boundaries.
`ChartNavigation` performs bounded relative tick arithmetic independently of input
and drawing. Inspection binary-searches actual interval coordinates in O(log n).
Automatic price extrema are computed once per snapshot. A reset reuses the fitted viewport.
Pointer-only updates invalidate drawing without rebuilding `ChartLayout`, candle
geometry, axis labels or pens. Readout text is reshaped only when its bar or layout
changes. Framework drawing/recording can still allocate and redraw cached content.

The composed real CSV workflow is recorded in the [integration report](mvp-validation.md).
See [pointer zoom and panning](workspace-validation.md#pointer-zoom-and-panning) for interaction checks and [regular historical navigation](workspace-validation.md#historical-candle-navigation) for day and month input, native screen timing and file-access checks. Earlier navigation and renderer evidence follows below.

## Drawing and coordinate decisions

- A bar occupies its actual `[StartUtc, EndUtc)` interval. Its candle is centered
  on that interval; missing intervals remain gaps. Time-axis ticks denote exact
  UTC instants, not ordinal bar indices. Neither data nor timeframe is changed.
- Rising bodies/wicks are green, falling ones red, and doji gold. Bodies connect
  open and close. Wicks connect high and low. Body width is 70% of the projected
  interval at every horizontal zoom, with a one-device-pixel minimum. At 40 and
  100 logical pixels per interval, bodies are 28 and 70 pixels wide. At dense
  scales a single device pixel can cover several intervals.
- Minimum-height bodies, including flat doji, cover one complete device pixel.
  This shifts their center by less than one device pixel. Other geometry retains
  continuous coordinates. A flat dataset centers its candle and shows its single
  price label when the price lies on the instrument lattice or the tick is unknown.
- `ChartViewport`, `ChartCoordinates`, and binary visible-range lookup are separate
  from drawing and contain no Avalonia types. Prices remain `decimal`; differences
  are calculated before conversion to drawing coordinates, preserving small price
  movements at large offsets. Time math uses relative ticks, including 100 ns inputs.
- Price extrema are scanned once on dataset assignment. Visible intervals are
  selected with two binary searches, including partially visible boundary bars.
  The measurement range retains the dataset's fitted price scale.
- `ChartLayout` caches geometry for only the visible bars and shaped axis labels.
  Dataset, viewport, display zone, size, attachment and display-scale changes invalidate it.
  An unchanged redraw reuses the layout, brushes and pens. A single control draws
  the content; no bar gets a UI control or per-frame dataset copy. There is no
  continuous animation loop.
- Known instrument ticks anchor regular grid levels to zero. The chart chooses
  1, 2 or 5 ticks times a power of ten from the plot height and shaped label height.
  Labels and horizontal grid lines cover the whole price pane, including the
  headroom above and below fitted candles. The chart leaves space for the
  outermost labels inside the pane, clear of the time ruler and study panes.
  If a wrapped price label would touch or overlap its neighbor, the chart
  omits that label and its grid line. The remaining levels stay at their
  projected prices. If rounding leaves the outer levels too close to the
  edges, the chart can use the midpoint of the inset price range when it
  falls on a tick or the tick size is unknown. If no label fits, the chart
  recalculates the inset and levels with text 1 DIP smaller. This also covers
  a one-tick range where the usual inset excludes both prices, or a wrapped
  label taller than the plot. The price gutter and plot keep their size.
  Quarter-point labels keep two decimal places (7350.00, 7350.25, 7350.50).
  At large offsets the spacing also respects the finest decimal quantum that
  can represent prices across the view. At a scale finer than one tick, only
  lattice levels inside the range appear. When a short plot falls between two
  coarse levels, it can still show one in-range label from a finer spacing.
  Unknown ticks use generic decimal 1/2/5 spacing. An unpriced chart has a time axis only.
  Price spacing affects labels and grid lines. OHLC and inspection retain the source precision.
- Dates and time precision adapt to the time span and each tick's actual timestamp, including unaligned fallback ticks.
  If a narrow ruler cannot fit the fractional seconds beside the clock time,
  it shows the decimal point and all seven digits on a third line. The ruler
  keeps its height so the plot and gesture targets stay in place.
  The price gutter is sized from the fitted data so price gestures preserve candle X positions. Overlapping time
  labels are omitted. Candles and grid lines are clipped to the plot.
  The renderer skips distant candles and bounds crossing wicks and bodies
  before drawing. It clips both ends before calculating body height, selection
  width or Research liquidity column width. This preserves the visible edge
  at extreme zoom and keeps distant coordinates out of the compositor's
  drawing bounds. [Study renderers](indicators.md#extension-contracts-and-ownership)
  also clip projected geometry. Everything is clipped to the control.
  Layout remains in logical pixels while minimum strokes track DPI.

These choices use [Avalonia custom rendering](https://docs.avaloniaui.net/docs/graphics-animation/custom-rendering).
[ATAS's rendering guidance](https://docs.atas.net/en/chart-indicators/performance.html)
informed visible-range work and resource reuse; it supplies no TauTick benchmark.

## Reproducible checks

Use a compatible .NET SDK as described in the [developer guide](development.md#build-test-and-launch).
The ordinary solution commands also run the chart tests:

```sh
dotnet restore TauTick.slnx --locked-mode
dotnet build TauTick.slnx -c Release --no-restore
dotnet test TauTick.slnx -c Release --no-build --no-restore
```

The isolated native host is deliberately outside the production shell and solution:

```sh
dotnet restore tests/TauTick.Charting.Native --locked-mode
dotnet build tests/TauTick.Charting.Native -c Release --no-restore
dotnet run --project tests/TauTick.Charting.Native -c Release --no-build --no-restore
```

It has buttons for the four explicit OHLC cases, the existing foundation fixture,
single/flat, 960 bars, 100,000 bars with exactly 1,000 initially visible, clear, fit,
size changes and measurements. Keyboard equivalents are F1–F5 for the datasets,
F6 clear, F7/F8 small/large, F9 measure and F10 fit. The initial large viewport can
include partial boundary bars after navigation, so its visible count can change.
All inputs are deterministic and explicitly synthetic.
The four-case fixture starts at 2025-09-22 09:30 UTC: rising `(100,105,98,103)`,
falling `(103,104,97,99)`, doji `(100,102,98,100)`, a missing 09:33 interval,
then flat `(100,100,100,100)` at 09:34. Tuples are OHLC.

Pass `-- --unaligned` to show only the chart in a 240×300 window. This fixture
starts at 09:30:15.0000001 UTC and lasts 61 seconds; its fallback time label must
retain that exact timestamp even when ordinary axis ticks would be minutes apart.
Narrow the window from 240 to 184 and then 164 logical pixels. Check the
timestamp, wheel over the ruler in both directions, zoom out over the plot
and double-click it to restore the single candle and exact start time.

On Linux, use a graphical X11/XWayland session and the native dependencies listed
in [development.md](development.md). To inspect 200% scaling in a manageable window:

```sh
AVALONIA_GLOBAL_SCALE_FACTOR=2 dotnet run --project tests/TauTick.Charting.Native -c Release --no-build --no-restore -- --small
```

For native input diagnostics, use `-- --trace-input`. The host prints JSON records
prefixed `INPUT` with viewport bounds, plot geometry, capture state, exact readout
and cached-layout identity after real routed pointer events. This mode observes
input; it does not manufacture events. On Linux, XTEST can send native mouse/key
input on an isolated X11 display; logs and captures should stay outside Git.

For focused automated checks:

```sh
dotnet test tests/TauTick.Charting.Tests -c Release --no-restore
```

For measurements, use `-- --measure --exit-after-measure` instead. The harness
prints its OS, native platform, scale, dimensions, loaded/visible counts and results.
It times both cached redraws and routed pointer inspection plus redraw. Inspection
samples traverse 50 positions from 25% to 74% of the plot width and assert layout
identity remains unchanged. These synthetic routed events are a software-work
measurement, separate from native OS input checks.
Use separate `--artifacts-path` directories for Windows and WSL builds of the same
checkout; do not share platform build outputs. No real market files are needed.

## Tick spacing and candle width validation — 2026-11-30

On Ubuntu 24.04.5 x64, the TAU-26 working tree based on `2793954` ran under
X11/Xvfb with separate profiles at Avalonia scales 1 and 2. Native mouse input
exercised the price axis, wheel, time axis and diagonal plot pan in both hosts.

- **Workspace.** An invented ESZ6 minute CSV produced 47 priced M5 intervals,
  including doji, and one empty interval. The fitted axis showed 7350.00
  through 7351.00 in 0.25 steps. Compressing the price scale produced 1.25
  steps, and Fit restored 0.25. Measured solid body widths in logical pixels
  were 16 at Fit, 39–39.5 after five wheel steps and 73 after a time-axis
  drag. The missing interval stayed empty and edge candles clipped to the plot.
- **Definition changes.** An invented ESZ3 minute CSV with a 0.50 opening
  increment showed half-point labels. Adding a variable-tick definition during
  the recording changed the fitted axis to generic 0.1-point spacing. At each
  display scale, the price-axis captures matched pixel for pixel before and
  after appending 64 invalid bytes to the update file.
- **Shared chart host.** The four-bar Cases fixture declared a 0.25 tick. The
  price-axis stretch changed spacing from 0.50 to 0.25 while preserving body
  widths and UTC limits. The wheel and time-axis drag widened a 135-pixel body
  to 161–161.5 and then 278–278.5 logical pixels with the manual price limits
  retained. Captures at both scales showed separate bodies, wicks and doji.
- **Windows.** Native input and rendering for this change await a Windows run.

## Axis navigation validation — 2026-11-30

The native chart fixture ran on Ubuntu 24.04.5 x64 with Avalonia X11, isolated Xvfb and D-Bus sessions, .NET 10.0.15 and application scales of 100% and 200%. Native mouse input stretched and compressed the four-case fixture, changed its candle spacing, zoomed at the pointed UTC time with Ctrl+wheel, and panned diagonally. Price-axis double-click restored the fixture’s 97–105 range at the existing time zoom. Plot double-click and Ctrl+0 restored the five-minute overview. Releasing a drag outside the chart ended capture. Inspected captures showed the candle bodies, wicks and price labels moving together and the 09:33 gap retaining its UTC position. In Replay Inspector at 100%, a plot double-click fitted the full day while the synthetic 12:00:15 UTC interval stayed paused at record 9. An ordinary click then selected the preceding interval. Headless workspace tests also exercised a paused MBO replay, the next published frame and repeated switches between two chart documents with different prices. Windows native input and physical monitor scale changes remain unverified for these gestures.

## Navigation validation — 2026-11-07

Environment: Ubuntu 24.04.5 x64 on a KVM guest reporting six Broadwell virtual CPUs,
Linux 6.8.0-147-generic, SDK 10.0.114/runtime 10.0.14, Release. Native applications
used Avalonia's **X11** backend on a dedicated **Xvfb** 1920×1200 display. XTEST
injected mouse/key input through the OS; these were native windows, separate from
Avalonia.Headless. Scale 2 used `AVALONIA_GLOBAL_SCALE_FACTOR=2`, not a physical
monitor transition.

Locked restores and Release builds passed with zero warnings/errors. All **185
solution tests** passed: 42 chart, 25 market-data, 99 adapter and 19 desktop.
The chart suite covers unclamped zoom anchors, coverage/minimum-span limits,
calendar extremes and one-tick intervals, one-bar/flat inputs, exact start/end and
gap hit testing, exact decimal/Int64 readouts, empty state, capture release/loss,
replacement, clear, detachment, resize and simulated scales 1/1.25/2. Pointer-only
software redraws retain the same layout/candle/axis objects. A counted 100,000-bar
lookup reads at most 19 bars, with enumeration prohibited. The production
reader/session/MainWindow integration also exercises navigation and inspection
through the existing dataset handoff, fit action, replacement and closing.

Native observations at **100% and 200%**:

- The standalone synthetic host accepted wheel zoom, primary-button dragging
  beyond the plot/window with capture, release outside and double-click reset.
  The known OHLC cases, missing interval and known zero-volume flat bar produced
  the expected inspection state. Captures showed readable readouts and crosshairs.
- The deterministic 100,000-bar fixture began with 1,000 visible bars and remained
  navigable through repeated inspection, zoom and drag. Pointer-only traces kept
  the layout identity. Resize, replacement, clear and single-bar zoom behaved as
  expected, and the windows closed normally. No stalled input step, crash or
  stale inspection/capture was observed in this bounded sequence. This is not a
  human-perceived latency or displayed-frame-rate measurement.
- The production `MainWindow` and actual CSV reader loaded the existing local
  960-bar ESZ5 reference (the hash in the sample guide). A temporary external
  harness supplied the file path through the existing picker seam and attached
  input diagnostics; production shell source was unchanged. Native input then
  exercised inspection, zoom, pan, double-click fit, resize and close. All 28
  observed readouts across the two scales matched source timestamps and exact
  OHLCV using independent CSV/decimal parsing. This increment did not repeat
  native file-picker interaction or CSV error scenarios; their regression tests
  remain passing.

The existing measurement command ran without input tracing or concurrent builds.
Each row uses 20 warmups then 100 synchronous operations, one reused software
render target at 96 DPI, and a **1060×569 logical-pixel** chart at native scale 1.
Managed allocations are current-thread bytes per operation, excluding native
memory and other threads. Dataset creation, initial layout and native presentation
are excluded. Inspection rows include creating/routing a pointer event, binary
lookup, exact readout shaping when the bar changes, framework recording and Skia
rasterization; they assert no candle/axis layout rebuild.

| Loaded / visible | Software operation | Median ms | p95 ms | Managed bytes/op |
| --- | --- | ---: | ---: | ---: |
| 960 / 960 | Cached redraw | 6.051 | 11.935 | 31,976 |
| 960 / 960 | Inspection + redraw | 5.988 | 8.704 | 53,298 |
| 100,000 / 1,000 | Cached redraw | 7.202 | 7.415 | 30,536 |
| 100,000 / 1,000 | Inspection + redraw | 7.614 | 7.988 | 50,268 |

These short local samples are not scaling comparisons, capacity guarantees or
evidence of presented FPS. **Outstanding for this increment:** Windows native
interaction/high-DPI checks, physical mixed-DPI transitions on either OS,
bare-metal Linux/Wayland, GPU/compositor frame timing and end-to-end input latency.
Earlier component checks below do not establish acceptance of these new gestures.

## Historical renderer validation — 2026-11-06

Machine: AMD Ryzen 7 2700X (8 cores/16 logical processors), Radeon RX 580
(Windows driver 31.0.21924.61), .NET SDK 10.0.114/runtime 10.0.14, Release builds,
Avalonia/Skia packages pinned by the foundation. Both platforms used this same PC:

- Windows 11 Pro, build 10.0.26200, Avalonia Win32 backend, native scale 1.
- Ubuntu 22.04.5 under WSL2 kernel 6.18.54.1, WSLg 1.0.79, Avalonia X11 backend.
  Native windows were inspected at scales 1 and 2 (the latter via the environment
  override above), not an Avalonia.Headless-only run.

Locked restore and Release solution tests passed on both platforms: 25 market-data
tests plus 21 chart tests. Chart checks cover coordinates, OHLC geometry, gap and
half-open boundary selection, logarithmic history lookup, exact adjacent extreme
prices, short intervals, flat/single data, replacement/clear, size changes, cached
layout reuse, unaligned second/fractional-second labels through 100 ns, and
display-scale notifications at 1, 1.25 and 2. Skia software pixel
checks verify bodies, wicks, doji, the gap and removal of stale pixels. Headless DPI
notifications are simulated; they do not prove physical monitor transitions.

Actual native windows were visually inspected for candles, price/time labels and
clipping. On Linux, the case view was resized from 1060×680 to 530×380 logical
window size, cleared, and replaced with the single flat dataset; the small case
view was also inspected at 200%. On Windows, the case view was resized, replaced
with the foundation dataset, cleared, then replaced with the 960-bar history.
Native windows closed normally. The foundation reader/result/chart wiring tests
also remain passing. The production shell's old placeholder header is still owned
by the separate shell task; use this host for chart validation.

The narrow unaligned-time fixture was also inspected in actual Windows and Linux
windows: its label displayed `2025-09-22` and `09:30:15.0000001` without clipping.

### Measured redraw work

The harness warms up 20 redraws, then measures 100 synchronous Skia software
`RenderTargetBitmap.Render(chart)` calls at 1060×567 logical pixels and 96 DPI,
reusing one render target and prepared chart layout. This includes framework
recording and rasterization; it excludes dataset construction, initial layout,
native GPU submission, presentation, VSync and input latency. Allocation values
are managed bytes on the calling thread, excluding native/graphics memory and
other threads. The results are basic local observations, not capacity guarantees.

| Platform | Loaded / visible bars | Median | p95 | Managed bytes/redraw |
| --- | ---: | ---: | ---: | ---: |
| Ubuntu/WSLg | 960 / 960 | 4.589 ms | 5.221 ms | 29,781 |
| Ubuntu/WSLg | 100,000 / 1,000 | 3.114 ms | 3.801 ms | 30,249 |
| Windows | 960 / 960 | 4.027 ms | 6.159 ms | 31,784 |
| Windows | 100,000 / 1,000 | 3.515 ms | 5.144 ms | 30,262 |

These runs do not measure presented FPS or establish the plan's proposed 16.7 ms
interactive frame budget. Allocations are nonzero despite cached chart geometry;
the software/framework path still allocates. Differences between these short runs
should not be interpreted as a scaling law or platform ranking.

Outstanding: physical mixed-DPI monitor transitions on Windows/Linux, Windows
high-DPI native inspection, bare-metal Linux desktops, native Wayland, presented
frame timings/input latency, and the separate real CSV-to-candles integration.

## Workspace hosting

A chart document can capture `VisibleTimeRange` and nullable `ManualPriceRange` on `ViewportChanged` and reapply both with `TryRestoreTimeRange` followed by `TryRestorePriceRange` when Dock recreates the surface. A null price range selects automatic fitting. Time-only listeners can use `VisibleTimeRangeChanged`. Track `WheelMode` separately through `WheelModeChanged`. The default is `ChartWheelMode.ZoomXY`.

Restoring a valid UTC range of at least one bar interval preserves manual prices, even when the saved range matches the fitted extent. Only an explicit `FitToData` call, plot double-click or Ctrl+0 raises `FittedToData` before the viewport notifications, even when the chart already shows the full range. This lets a host distinguish Fit from a price-axis reset when one candle fills the chart.

A regular workspace chart [widens the UTC window](workspace.md#navigate-loaded-candles) if the selected timeframe requires a longer minimum span. This API does not read files or rebuild bars. The desktop
[chart-host interface](workspace.md#chart-host-interface) owns lifetime and
feature settings; consumers must not keep a control as the chart's identity.

## Study presentation

The [indicator contract](indicators.md#extension-contracts-and-ownership) adds prepared custom drawing,
inspection and reserved regions without provider access during render.
