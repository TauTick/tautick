# Architecture reference

This reference owns production responsibilities, direct project dependencies and significant data flows. For host availability, integration limits and evidence, see [platform status](platform-status.md).

[![TauTick production project dependencies and Desktop recorded MBO replay](assets/architecture.png)](assets/architecture.png)

The diagram shows production project dependencies and recorded MBO replay as of
2026-12-23, before the retirement of Replay Inspector. The [current ownership table](#current-ownership) lists the eight remaining production projects. [Open the full-size PNG](assets/architecture.png) or edit the
[Draw.io source](assets/architecture.drawio).

<details>
<summary>Compare with the original Excalidraw diagram</summary>

[![Original Excalidraw diagram of TauTick dependencies and recorded MBO replay](assets/architecture_excalidraw.png)](assets/architecture_excalidraw.png)

[Original Excalidraw source](assets/architecture.excalidraw) · [Full-size original PNG](assets/architecture_excalidraw.png)

</details>

## Reading the diagram

The left panel shows the **.NET 10 runtime** enclosing all nine production projects.
The nested **Avalonia / Skia** boundary contains Desktop, ReplayInspector, UI and Charting.
Windows and Linux are the native platform targets. The separate **source-adapter**
and **domain/calculation** boundaries contain plain .NET code without Avalonia.
The dated diagram shows Avalonia 12.1.5. Current projects use 12.2.2.
Desktop and the [development gallery](../samples/TauTick.UI.Gallery/README.md#fluent-2-catalog)
load the same [Fluent 2 presentation resources](../src/TauTick.UI/README.md#fluent-2-conventions).
The hosts supply the Avalonia and Dock themes. Desktop applies the
[appearance preference](workspace.md#change-appearance) to the application
and stores it separately from workspace layouts. The gallery owns its preview controls,
fixtures and live reload. Charting continues to render the chart's own colors.
Current versions come from [Directory.Build.props](../Directory.Build.props) and
[Directory.Packages.props](../Directory.Packages.props).

**Databento is an external provider**, shown outside the application. Its orange
arrow represents the local minute CSV and daily MBO inputs. The adapter uses
DatabentoDotNet.Dbn and ZstdSharp.Port to decode the compressed order stream.
Both input paths work offline.

For [regular MBO charts](local-history.md#regular-chart-overviews), Desktop registers the selected files
and requests one verified selection from the same LocalMarketData library as Research.
MarketData combines visible contributions across recordings by exchange time.
Desktop publishes all six timeframes together and passes prepared intervals and
priced bars to Charting. A single recording also carries the identity needed to request replay boundaries.

Desktop owns one [display time preference](workspace.md#display-time-zone) for its workspace windows and passes it to Research and replay windows. It saves the choice separately from layout snapshots. Charting’s `DisplayTimeZone` formats UTC instants for the chart and Desktop readouts. The shared toolbar receives formatted text. A zone change refreshes labels while the source, UTC coordinates, replay reader, completed cursor and study inputs stay intact.

The [Data Library](workspace.md#data-library) uses the same adapter directly. Desktop owns the chart’s modal instrument selector, cancellation and publication to the originating document. The Data Library handles individual imports, folders and cache management. It opens from the window menu or inside the selector. The UI library presents search, two linked months, UTC date editing and source choices. LocalMarketData owns [manual discovery](local-history.md#manual-folder-scans), the durable folder list, shared SQLite registrations and [calendar selection](local-history.md#calendar-selection). Calendar and direct file choices converge in the regular chart loader. Scanning never calls Charting or the replay engine.

For [cache maintenance](local-history.md#cache-maintenance), Desktop retains the adapter's immutable preview and dispatches explicit actions on a worker. The adapter resolves revision sharing and holds the writer during file changes. Each accepted regular MBO chart keeps leases on its M1 and clock files until replacement or close. The shared UI presents the scope, protection reasons and results without opening storage.

In the left panel, black arrows point from a consumer to a **direct `ProjectReference` dependency**.
Purple components use Avalonia. Blue and green components build independently of Avalonia.
Desktop now owns the native replay workflow and also references TauTick.Runtime for research. Chart presentation and drawing share the Charting project.

Blue arrows in the right panel follow **recorded MBO replay in Desktop** from the verified
recording through the adapter, the MarketData session and the replay worker to the chart.
MarketData aggregates executions by price and side. Charting presents Bid × Ask rows on the
same viewport as the candles. [Footprint contract](time-bars.md#recorded-day-and-replay-footprints)

## Current ownership

| Project | Responsibility |
| --- | --- |
| [TauTick.Desktop](../src/TauTick.Desktop) | Owns workspace windows, the [application menu](../src/TauTick.Desktop/Workspace/WorkspaceMenu.axaml) and its commands, content tabs, chart documents, CSV and MBO loading, recipe storage and day selection, paced range replay, study lifecycle, cancellation, UI publication and local layout persistence. |
| [TauTick.Runtime](../src/TauTick.Runtime) | In-process .NET coordination for research history, interval detail, portable observations and independent replay groups. References MarketData and the Databento adapter. |
| [TauTick.UI](../src/TauTick.UI/README.md#where-ui-belongs) | Shared design resources, styles, reusable controls and native window decorations. Desktop supplies the header menu. The separate [gallery](../samples/TauTick.UI.Gallery/README.md) previews shared states with synthetic data. The library guide maps the feature controls still housed here to their owners. |
| [TauTick.Charting](../src/TauTick.Charting) | Custom Avalonia chart, viewport, pan/zoom, axes, crosshair inspection and rendering of prepared candles, per-price levels and study results. |
| [TauTick.Adapters.Databento](../src/TauTick.Adapters.Databento/README.md) | Imports minute CSVs, decodes compressed MBO records and owns recorded-day cache I/O and input revision checks. Also owns the separate SQLite history catalog and indexed series files. |
| [TauTick.Replay](../src/TauTick.Replay) | Headless command for sequential daily MBO replay and [local history loads](local-history.md). Reports depth and optional candle and trade observations at completed source positions. |
| [TauTick.Studies](../src/TauTick.Studies) | UI-independent calculation definitions and immutable results. The production catalog currently contains bar-based VWAP. |
| [TauTick.MarketData](../src/TauTick.MarketData) | Owns bars, identity, coverage and the sequential session that publishes the book, trades and time bars. Builds the recorded-day intervals and their replay boundaries. Supplies the versioned synthetic day generator and a simulated-live source that pushes normalized records in bounded batches. |

For a history request, Replay calls the adapter through the headless history contract. The adapter [selects one recording per receive day](local-history.md#select-and-inspect-recordings), verifies the contract and source revisions, and coordinates shared builds, repair, memory reuse and disk leases. SQLite stores persistent pins alongside the registered inventory. Each stream owns its cursor and projection. MarketData defines exchange sessions and explicit rollover inputs. The adapter merges publications across dated legs in recording order. MarketData projects daily bars over the actual session bounds. It streams normalized updates through MarketData to build missing series. MarketData applies the completed cursor, merges visible coverage and combines [per-recording contributions](local-history.md#finding-a-late-print). It builds 15-second candles from indexed executions and uses saved minute versions for M1 and higher timeframes. Portable research models live in MarketData. The adapter verifies relocated sources, binds them to the history reader and owns a separate durable SQLite reference store. Replay exposes save, inspect and reopen commands. [Research reference contract](research-references.md)

In the [Research window](research-workspace.md), Desktop issues cancellable requests to Runtime. HistoryWorkspace uses the same LocalMarketData reader for progressively larger prefixes and the final selection. Chart-specific detail uses the returned cursor. ResearchJournal saves portable observations separately from cache and layout. Each ReplayGroup owns a private bounded reader and a MarketData ResearchReplay instance. The adapter verifies private inputs and emits normalized records. MarketData commits complete events, reconstructs the book and produces synchronized timeframes. Desktop accepts a candidate seek only when the whole frame is ready. Charting consumes prepared candles, ordinal bars, grouped rows and liquidity columns. The existing study manager and named groups remain on the workspace path below.

[`ReplayGroup.Advance`](../src/TauTick.Runtime/ReplayGroup.cs) accepts one operation at a time. Runtime converts replay bounds, seek targets and heatmap ranges to UTC. The nanosecond projection uses UTC ticks so equivalent offsets identify the same instant. MarketData stages one completed event or channel loss notice at a time. Only committing a notice invalidates visible depth. It leaves the last completed cursor and published trades unchanged. The heatmap samples each boundary, including notices tied with a recovery. Looking ahead to determine whether playback can continue never commits that boundary. Playback finishes only when no eligible publication or unseen channel notice remains. Rebuilding the same position reconstructs completion from the verified source without a separate journal flag.

The first step applies earlier publications to reconstruct the opening state. Step eligibility uses the monotonic nanosecond publication time before any display rounding. A first **Event** or **Next trade** can stop at the first qualifying publication exactly at the start. A clock seek to that instant includes every tie. Exact restoration can recover a preceding cursor or notice at a quiet opening clock. The first candle step uses the replay start as its earliest possible origin.

A request canceled before processing or rejected for an invalid clock leaves the reader usable. Once an MBO advance starts consuming records, failure or cancellation closes the reader and releases its read-ahead reservation. A retry on that instance throws `ObjectDisposedException`. The last accepted frame remains valid. Desktop resumes by rebuilding a reader from its clock, exact cursor and channel notice. This also preserves event order when several publications have the same timestamp. Candle-only replay computes each frame from the supplied minutes and can retry a canceled projection directly.

Desktop verifies the local input and builds the initial candle overview from minute CSV bars or the selected MBO history on a worker. The adapter reuses verified M1 entries after checking metadata for each original. The indexed publication clock supplies record boundaries when selecting a range, starting replay or restoring playback. Overview restores a saved highlight from its UTC endpoints alone. The six in-memory MBO projections include the bar fingerprints for study binding. Only an explicit **Load footprint detail** request prepares historical price levels for a single recording. Desktop retains the minute basis and requested projections for that chart. Range replay warms a fresh MarketData session from the verified recording. A workspace replay owner holds one verified snapshot, reader, book and clock for independent replay or a named group. MarketData applies each event once and updates supported timeframe aggregates. At each eligible event the replay worker updates the requested bar-based VWAP calculations in Studies. The owner publishes candles, footprints and VWAP results with the same generation and completed cursor to member chart documents. Charting draws their prepared data. The [indicator contract](indicators.md) describes how corrections and per-chart anchors work.
MarketData seeds a pinned price from the opening book, observes both sides at each completed event and sums that event's published trades by price. Desktop holds the current quantities and bounded history in the same frame as the candles. A price added during playback uses an independent reader over the verified temporary file or generated day. Once its reconstructed cursor reaches the foreground's committed record, that worker takes over the price at the next event. Linked charts share the foreground reader and book. [Selected-price contract](workspace.md#inspect-resting-liquidity)

The chart keeps its historical overview while Desktop prepares the first replay frame.
Failed replacement keeps the accepted chart. Desktop discards results from closed or
superseded work. Provider I/O belongs to the host and adapter. MarketData owns book
reconstruction and Charting draws the prepared results. See the [workspace](workspace.md), [chart](chart-control.md) and
[indicator](indicators.md) guides for the detailed contracts.

The current VWAP study is an explicitly anchored **bar-based approximation**.
Workspace JSON stores layouts, settings, verified input references and contract
identity. Downloaded inputs remain outside Git, following the
[sample-data guide](sample-data/README.md).

The offline replay command observes the [headless session](replay-workflow.md#headless-session)
and reports depth at requested positions and EOF. Cursor inspection adds the session's
15-second candle and latest trade to those reports.

For [generated days](workspace.md#generate-synthetic-data-offline), Desktop reads version 1 recipes from the local profile outside the recording catalog. It verifies the recipe file and persists its reference, UTC date and day revision. MarketData identifies a day by generator version, instrument, seed and UTC date. The recipe's bounds constrain selection. `RecordedDay.Import` consumes that day's generated events and produces intervals and a timeline for the same six projections. Desktop's replay, footprint and price readers each open the accepted day at a fresh cursor. No DBN import, recording cache or provider identity is involved.

Replay group members share a playback clock and completed-event cursor while each
chart controls its own timeframe and viewport. See [platform status](platform-status.md)
for native validation and performance evidence.

## Updating the reference

1. Inspect the affected source, `src/*/*.csproj` references and central framework
   versions. Keep black arrows aligned with direct references, including direct
   references also reachable transitively. Keep providers outside the runtime
   boundary and their adapters inside it. Orange arrows describe supported input.
   Trace the recorded replay flow through the host and the session before updating the blue arrows.
2. Open [architecture.drawio](assets/architecture.drawio) in Draw.io and edit
   the shapes and connectors. Update the snapshot date and this document's
   ownership notes when the architecture changes.
3. Save the Draw.io file and export the full diagram to
   `docs/assets/architecture.png` at 200% zoom with a white, opaque background
   and a 40 px border. Keep the original Excalidraw source and PNG unchanged
   for comparison.
4. Inspect the exported image for legible labels and clear connectors.
   Check the image and source links here and the architecture link in the README.
   Commit the source, image and relevant documentation together. Documentation-only
   changes need these checks, not a native application build or UI test pass.
