# Chart viewer MVP and modular design

The original viewer design (2026-11-06) established a native .NET/Avalonia chart for Windows and Linux, with source adapters, market calculations and chart presentation kept separate. The desktop now imports one contract's minute CSV and supports fit, resize, pan, zoom, crosshair inspection and anchored bar-based VWAP. The [chart contract](chart-control.md), [indicator guide](indicators.md) and [platform status](platform-status.md) describe what ships and where. The [architecture reference](architecture.md) identifies the actual project boundaries.

## Delivered viewer

The public ESZ5 sample supplies 960 minute bars from part of a session. The viewer displays contract, timeframe and UTC coverage, preserves gaps and rejects invalid replacements. See the [sample guide](sample-data/README.md) and the dated [integration](mvp-validation.md) and [navigation](chart-control.md#navigation-validation--2026-11-07) checks. [Regular workspace measurements](workspace-validation.md#historical-candle-navigation) cover desktop updates on a 60 Hz Windows display. Physical scanout timing remains open.

## One chart, multiple representations

A candle and a Bid × Ask footprint represent the same bar in the desktop workspace. Both use the same [pointer zoom, axis gestures and panning](chart-control.md#navigation-and-candle-inspection), inspection and selection. Empty margins can extend beyond the loaded history. Zoom reveals executed volume at its original prices when the rows and columns are legible. In Overview, the chart’s **Load footprint detail** command requests a UTC minute basis from one daily recording. Playback uses the published replay frame. CSV supplies candles. [Delivered zoom rule](chart-control.md#bid--ask-footprints) · [Calculation and synthetic fixture](time-bars.md#footprint-for-one-time-bar)

ATAS documents automatic candle/footprint transitions and separately configurable price-level grouping. Regular panes use exact-price Bid × Ask. The [Research window](research-workspace.md#display-and-bar-rules) also supports grouped rows and explicit display toggling. [ATAS chart modes](https://help.atas.net/en/support/solutions/articles/72000602349-chart-display-modes) · [ATAS scale function](https://help.atas.net/en/support/solutions/articles/72000602462-scale-function)

If bars and footprint detail come from different sources, verify instrument identity, timestamps, bar boundaries, trade eligibility and coverage before treating them as representations of the same data. Matching a symbol and approximate timestamp is insufficient.

For the [proposed library](local-market-data.md#from-a-year-of-candles-to-one-minute-of-trades), zoom may reveal a loaded footprint. If more history is needed, offer **Load data** for the selected interval. The [regular chart](workspace.md#navigate-loaded-candles) follows this [explicit loading decision](adr/0007-load-history-and-choose-its-source.md) for historical price levels.

## Replay navigation

The [Research window](research-workspace.md#clock-and-navigation) uses a whole-interval slider with explicit confirmation. The workspace already supports [Seek UTC](workspace.md#replay-groups). For manual backtesting, let traders [move the playhead directly](adr/0012-move-the-replay-playhead-and-read-ahead.md) in both directions. Use the same controls on a bare candle chart, a chart with studies and a linked heatmap. Smooth positioning takes priority over very high playback speeds. A maximum of 10× for interactive playback is a proposal.

While dragging, preview the target time without loading data or moving the replay session to intermediate positions. Let the trader reach a time beyond the visible chart within the selected replay interval. Keep the target time distinct from the current replay position until the [seek completes](market-data-engine.md#read-ahead-and-seeking).

**Proposed interaction.** Drag a small triangle at the bottom of the chart. Holding it near either edge scrolls the time axis in that direction. Only the marker starts a playhead drag, preserving [time-axis zoom and plot panning](chart-control.md#navigation-and-candle-inspection). Scrolling ahead can reveal time labels while future candles stay hidden.

Try releasing the marker to load the destination and leave replay paused for inspection. The alternative is to keep the target pending until **Start**, allowing several adjustments before loading and resuming playback. The gesture and marker design remain open.

## Component responsibilities

This table records the original design boundaries. The current [project graph](architecture.md#current-ownership) shows where those responsibilities landed.

| Component | Owns | Boundary |
| --- | --- | --- |
| Market-data contracts | Instrument identity, price/tick metadata, bar interval and timestamp meaning, coverage and data availability | Plain .NET types without UI or provider SDK dependencies. Add trade, quote and order-update contracts when those capabilities are implemented. |
| Source adapters | Reading provider files or connecting to a source, decoding, mapping identities and preserving source semantics | Produce supported data plus provenance, coverage and errors. Do not draw or choose chart modes. The first adapter reads Databento minute CSVs. |
| Market calculations | Bar aggregation, footprint aggregation, VWAP and eventually order-book state | Consume market data independently of Avalonia; preserve ordering and declared calculation rules. Add each calculation when required. |
| Chart presentation | Viewport, shared scales, visible-range lookup, hit testing and representation selection | Read prepared data. No file reads, provider calls or market-state reconstruction during drawing. |
| Chart drawing | Candles, Bid × Ask footprints, axes and interaction overlays | Draw the visible prepared content through Avalonia/Skia. Keep expensive content separate from frequently changing overlays. |
| Desktop application | Windows, commands, file selection, progress, cancellation and component wiring | Compose adapters and chart components; keep market rules out of window code. |

Dependency direction: adapters and calculations depend on the market-data contracts; chart presentation consumes those contracts and prepared results; Avalonia drawing depends on chart presentation; the application wires them together. Adapters and calculation code must build and run without Avalonia.

A historical file reader and a live connection have different lifecycles. Share market meanings while keeping historical range requests separate from connection, subscription and recovery operations. Do not force every source to pretend it supports bars, trades, quotes and MBO equally. Preserve original timestamps, precision, ordering and source-specific validity/reset information in any future event mapping.

## Independent development

For the first CSV viewer, the importer and chart needed a common contract for instrument identity, bar boundaries, coverage, errors and dataset lifetime. A small synthetic fixture let each component exercise that contract independently. The [CSV integration check](mvp-validation.md) then tested the remaining question: could the desktop publish the reader's accepted dataset to the chart and retain it after a failed replacement?

The same approach exercises the native footprint renderer with synthetic per-price volumes. Scope the check to the behavior under change. A calculation can be verified without a window. When delivering a workflow across components, exercise their handoffs in the host that delivers it. Follow the [repository verification guidance](../AGENTS.md#market-data-and-validation) and [developer verification routes](development.md#plan-whole-project-verification).

Useful contract cases include duplicate/out-of-order bars, missing intervals, partial coverage, unknown trade side, cancellation during loading, and different data availability across intervals. Start with cases applicable to the implemented capability; no placeholder implementations are required for later features.

## Performance and correctness boundaries

For the candle viewer, load and validate off the UI thread, then publish a stable bar dataset. Find the visible index range without scanning all loaded bars on every redraw. Reuse drawing resources where possible; avoid a separate UI control per bar or price cell. Profile axis labels and text as well as candle geometry.

Separate chart content from cursor/selection overlays so a mouse move need not redo market calculations or rebuild historical geometry. Define cache invalidation for data changes, viewport changes, style and DPI changes. Cached buffers must remain valid for the duration of a render; a producer must not overwrite data still being drawn.

For future event processing, keep a controlled owner of mutable book/calculation state and publish coherent presentation data separately. Coalesce intermediate screen updates, not required market events. Historical processing can apply backpressure or slow playback instead of dropping inputs. Bound queues and caches deliberately; a streaming API alone does not bound total memory.

These principles are informed by the [LEAN concurrency study](https://github.com/mitjasiska/trading-platform-research/blob/98e5fa60d5c3e75c625420295596b7b6f6c9071c/research/lean/architecture.md#61-historical-execution-topology) and [NautilusTrader representation study](https://github.com/mitjasiska/trading-platform-research/blob/98e5fa60d5c3e75c625420295596b7b6f6c9071c/research/nautilus-trader/architecture.md#82-representation-and-allocation-choices). Those reports did not run benchmarks. ATAS separately documents [visible-range drawing and resource reuse](https://docs.atas.net/en/chart-indicators/performance.html); Avalonia supports [custom drawing and direct Skia access](https://docs.avaloniaui.net/docs/graphics-animation/custom-rendering). None establishes TauTick's performance before measurement.

Initial proposed measurement workload: the real 960-bar sample and a synthetic case with 100,000 loaded bars and roughly 1,000 visible. Target responsive 60 FPS interaction initially, with a 16.7 ms frame budget; record frame-time percentiles, input latency, load-to-first-chart time, allocations and memory on named Windows and Linux machines, including high-DPI behavior. Measure loading separately from steady interaction and test repeated open/close cycles. These are proposed targets, not results.

MBO will require separate correctness, sustained-throughput and burst tests with sufficient recordings. The short book extracts are useful fixtures; smooth candle drawing does not prove MBO capacity.

## Remaining proposals and acceptance

- Measure presented-frame time, input latency and lifetime across repeated opens on named target machines. Use the earlier CSV and software redraw records as workload-specific baselines.
- The exact-price Bid × Ask renderer uses fixed thresholds. Price grouping and additional representations remain open.
- Define session boundaries and adequate trade coverage before offering exact session VWAP. The desktop's current study uses loaded bars.
- The headless engine reconstructs depth for MBO recordings and synthetic days. The [workspace](workspace.md#replay-a-recorded-range) replays selected UTC ranges independently or through [replay groups](workspace.md#replay-groups) sharing a completed-event cursor. Linked live feeds and repeatable experiments remain proposed. [Engine design](market-data-engine.md) · [Recorded-session brief](recorded-session-research.md)

Supported OS versions, future source contracts and quantitative performance targets beyond the initial workload still need validation.
