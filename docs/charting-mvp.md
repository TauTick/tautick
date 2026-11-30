# Chart viewer MVP and modular design

The original viewer design (2026-11-06) established a native .NET/Avalonia chart for Windows and Linux, with source adapters, market calculations and chart presentation kept separate. The desktop now imports one contract's minute CSV and supports fit, resize, pan, zoom, crosshair inspection and anchored bar-based VWAP. The [chart contract](chart-control.md), [indicator guide](indicators.md) and [platform status](platform-status.md) describe what ships and where. The [architecture reference](architecture.md) identifies the actual project boundaries.

## Delivered viewer

The public ESZ5 sample supplies 960 minute bars from part of a session. The viewer displays contract, timeframe and UTC coverage, preserves gaps and rejects invalid replacements. See the [sample guide](sample-data/README.md) and the dated [integration](mvp-validation.md) and [navigation](chart-control.md#navigation-validation--2026-11-07) checks. Footprint presentation and presented-frame measurements remain open.

## One chart, multiple representations

A bar is the underlying market summary. A candle and a footprint are representations of that bar. The proposed footprint renderer would share the candle chart's viewport, transforms, axes, crosshair and hit testing. Both representations should preserve interval selection.

The intended interaction is semantic zoom:

- At a compact scale, display candles.
- When bars have enough horizontal room and price rows are readable, reveal footprint detail if the corresponding data is available.
- Keep the same instrument, bar boundaries, timeframe, selected interval and cursor anchor across the transition. Zooming changes presentation, not the aggregation period or calculation results.
- Use distinct entry/exit thresholds to avoid flickering between representations near the transition. Exact thresholds, vertical scaling behavior and a manual mode override remain UI decisions to validate.
- Treat grouping several price ticks into one displayed footprint row as a separate presentation setting. Preserve the underlying per-price data and make the displayed row size clear.

ATAS documents switching from candles to footprints by stretching the time scale. Its price-level scale setting is a separate form of grouping. These are interaction references, not claims about TauTick's implementation. [ATAS footprint guide](https://atas.net/blog/how-to-read-footprint/), [ATAS scale function](https://help.atas.net/en/support/solutions/articles/72000602462-scale-function).

Footprints require executed volume by price within each bar, with aggressor classification for a bid/ask breakdown. Individual trades or a validated precomputed footprint can supply it; full MBO is not required. OHLCV alone cannot recover that distribution. Resting-order additions and cancellations must not be counted as executed volume. Unknown aggressor side stays explicit.

The headless session supplies ascending price levels for one candle's exact UTC interval and replay cursor. The synthetic fixture gives a future renderer two rows, with two bought and three sold at 100 and one unknown at 101. [Calculation contract](time-bars.md#footprint-for-one-time-bar) · [Reusable fixture](../samples/TauTick.SyntheticData/SyntheticFootprint.cs)

Availability is specific to the recording, instrument and interval. Distinguish unsupported detail, not-yet-loaded detail and incomplete coverage from known zero volume. For CSV input, the proposed interaction should keep candles visible and explain that footprint detail is unavailable. A future detail request runs outside drawing callbacks; a superseded request cannot replace the current view.

If bars and footprint detail come from different sources, verify instrument identity, timestamps, bar boundaries, trade eligibility and coverage before treating them as representations of the same data. Matching a symbol and approximate timestamp is insufficient.

## Component responsibilities

This table records the original design boundaries. The current [project graph](architecture.md#current-ownership) shows where those responsibilities landed.

| Component | Owns | Boundary |
| --- | --- | --- |
| Market-data contracts | Instrument identity, price/tick metadata, bar interval and timestamp meaning, coverage and data availability | Plain .NET types without UI or provider SDK dependencies. Add trade, quote and order-update contracts when those capabilities are implemented. |
| Source adapters | Reading provider files or connecting to a source, decoding, mapping identities and preserving source semantics | Produce supported data plus provenance, coverage and errors. Do not draw or choose chart modes. The first adapter reads Databento minute CSVs. |
| Market calculations | Bar aggregation, footprint aggregation, VWAP and eventually order-book state | Consume market data independently of Avalonia; preserve ordering and declared calculation rules. Add each calculation when required. |
| Chart presentation | Viewport, shared scales, visible-range lookup, hit testing and representation selection | Read prepared data. No file reads, provider calls or market-state reconstruction during drawing. |
| Chart drawing | Candles, later footprints, axes and interaction overlays | Draw the visible prepared content through Avalonia/Skia. Keep expensive content separate from frequently changing overlays. |
| Desktop application | Windows, commands, file selection, progress, cancellation and component wiring | Compose adapters and chart components; keep market rules out of window code. |

Dependency direction: adapters and calculations depend on the market-data contracts; chart presentation consumes those contracts and prepared results; Avalonia drawing depends on chart presentation; the application wires them together. Adapters and calculation code must build and run without Avalonia.

A historical file reader and a live connection have different lifecycles. Share market meanings while keeping historical range requests separate from connection, subscription and recovery operations. Do not force every source to pretend it supports bars, trades, quotes and MBO equally. Preserve original timestamps, precision, ordering and source-specific validity/reset information in any future event mapping.

## Independent development

For the first CSV viewer, the importer and chart needed a common contract for instrument identity, bar boundaries, coverage, errors and dataset lifetime. A small synthetic fixture let each component exercise that contract independently. The [CSV integration check](mvp-validation.md) then tested the remaining question: could the desktop publish the reader's accepted dataset to the chart and retain it after a failed replacement?

The same approach can support a proposed footprint renderer with synthetic per-price volumes. Scope the check to the behavior under change. A calculation can be verified without a window. When delivering a workflow across components, exercise their handoffs in the host that delivers it. Follow the [repository verification guidance](../AGENTS.md#market-data-and-validation) and [developer verification routes](development.md#plan-whole-project-verification).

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
- Validate per-price trade inputs, coverage and chart interaction before adding footprint rendering and semantic zoom. Open choices include transition thresholds, row grouping and vertical scaling.
- Define session boundaries and adequate trade coverage before offering exact session VWAP. The desktop's current study uses loaded bars.
- The headless engine reconstructs MBO depth and the standalone Inspector replays recorded intervals. The [workspace](workspace.md#replay-an-m5-range) replays selected five-minute ranges independently per chart. Linked charts and repeatable experiments remain proposed. [Engine design](market-data-engine.md) · [Recorded-session brief](recorded-session-research.md)

Supported OS versions, future source contracts and quantitative performance targets beyond the initial workload still need validation.
