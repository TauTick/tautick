# Architecture reference

This reference owns production responsibilities, direct project dependencies and significant data flows. For host availability, integration limits and evidence, see [platform status](platform-status.md).

[![TauTick architecture: .NET runtime, Avalonia UI, providers, source adapters and future capabilities](assets/architecture.png)](assets/architecture.png)

The repository's [Excalidraw file](assets/architecture.excalidraw) is the editable
source; the [PNG](assets/architecture.png) is its rendered companion. The diagram records the project graph as of 2026-11-30. The
[Excalidraw working copy](https://app.excalidraw.com/s/UnTIZtN2ge/aOZqqdjwmI)
can also be used for editing. Keep repository copies current when editing online.

## Reading the diagram

The left panel shows the **.NET 10 runtime** enclosing all eight production projects.
The nested **Avalonia 12.1.5 / Skia** boundary contains Desktop, ReplayInspector, UI and Charting;
Windows and Linux are the native platform targets. The separate **source-adapter**
and **domain/calculation** boundaries contain plain .NET code without Avalonia.
These versions come from [Directory.Build.props](../Directory.Build.props) and
[Directory.Packages.props](../Directory.Packages.props).

**Databento is an external provider**, shown outside the application. Its orange
arrow represents the local minute CSV and daily MBO inputs. The adapter uses
DatabentoDotNet.Dbn and ZstdSharp.Port to decode the compressed order stream.
Both input paths work offline. Other providers and live feeds remain dimmed future work.

Black arrows point from a consumer to a **direct `ProjectReference` dependency**,
not in the direction of runtime data flow. Purple components use Avalonia; blue and
green components build without it. Desktop and ReplayInspector share a box because
both executables directly reference the same four projects. Chart presentation and drawing currently share
the Charting project.

The right panel is dimmed with dashed outlines and arrows. It shows **unimplemented
capabilities and proposed data flow**, not existing projects or agreed interfaces.
MarketData aggregates executions by price and side. Charting presents Bid × Ask rows on the candle viewport. Additional footprint views and exact trade VWAP remain proposals. [Footprint contract](time-bars.md#recorded-day-and-replay-footprints)

## Current ownership

| Project | Responsibility |
| --- | --- |
| [TauTick.Desktop](../src/TauTick.Desktop) | Composes the application; owns workspace windows, content tabs, chart documents, CSV and MBO loading, paced range replay, study lifecycle, cancellation, UI publication and local layout persistence. |
| [TauTick.ReplayInspector](replay-inspector.md) | Standalone native host for local MBO replay, synthetic fixtures, generated days and simulated live input. Owns recipe file I/O, day selection, playback controls, worker lifetime and display frames. |
| [TauTick.UI](../src/TauTick.UI/README.md) | Shared native controls and theme. The separate [gallery](../samples/TauTick.UI.Gallery/README.md) exercises them during development. |
| [TauTick.Charting](../src/TauTick.Charting) | Custom Avalonia chart, viewport, pan/zoom, axes, crosshair inspection and rendering of prepared candles, per-price levels and study results. |
| [TauTick.Adapters.Databento](../src/TauTick.Adapters.Databento/README.md) | Imports minute CSVs, decodes compressed MBO records and owns recorded-day cache I/O and input revision checks. |
| [TauTick.Replay](../src/TauTick.Replay) | Headless command for sequential daily MBO replay. Reports depth and optional candle and trade observations at completed source positions. |
| [TauTick.Studies](../src/TauTick.Studies) | UI-independent calculation definitions and immutable results. The production catalog currently contains bar-based VWAP. |
| [TauTick.MarketData](../src/TauTick.MarketData) | Owns bars, identity, coverage and the sequential session that publishes the book, trades and time bars. Builds the recorded-day intervals and their replay boundaries. Supplies the versioned synthetic day generator and a simulated-live source that pushes normalized records in bounded batches. |

Desktop verifies the local input and builds the initial candle overview from minute CSV bars or a cached MBO day on a worker. For a zoomed MBO chart it prepares one verified day of minute price levels off the UI thread and reuses them across timeframe changes. Range replay warms a fresh MarketData session from the verified recording. A workspace replay owner holds one verified snapshot, reader, book and clock for independent replay or a named group. MarketData applies each event once and updates supported timeframe aggregates. At each eligible event the replay worker updates the requested bar-based VWAP calculations in Studies. The owner publishes candles, footprints and VWAP results with the same generation and completed cursor to member chart documents. Charting draws their prepared data. The [indicator contract](indicators.md) describes how corrections and per-chart anchors work.
MarketData seeds a pinned price from the opening book, observes both sides at each completed event and sums that event's published trades by price. Desktop holds the current quantities and bounded history in the same frame as the candles. A price added during playback uses an independent read offset in the verified temporary file. Once its reconstructed cursor reaches the foreground's committed record, that worker takes over the price at the next event. Linked charts share the foreground reader and book. [Selected-price contract](workspace.md#inspect-resting-liquidity)

Failed replacement keeps the accepted chart; closed or superseded work cannot
publish into the current document. Drawing does no provider I/O or market-state
reconstruction. See the [workspace](workspace.md), [chart](chart-control.md) and
[indicator](indicators.md) guides for the detailed contracts.

Current VWAP is an explicitly anchored **bar-based approximation**, not exact trade
or session VWAP. Exact calculations need suitable trade data and verified coverage.
Workspace JSON stores layouts, settings and verified input references and contract identity, not market
data or experiments. Downloaded inputs remain outside Git, following the
[sample-data guide](sample-data/README.md).

The offline replay command observes the [headless session](replay-workflow.md#headless-session)
and reports depth at requested positions and EOF. Cursor inspection adds the session's
15-second candle and latest trade to those reports. The [Replay Inspector](replay-inspector.md)
uses the session's cursor-inspection mode for recorded or simulated input. For day
browsing, the adapter hashes the compressed input and reads or builds a cached day.
MarketData streams completed-event trades and coverage to build interval aggregates and replay boundaries. Resting orders and depth levels are reconstructed during replay. Selecting a candle stops
active replay and displays its historical summary from the loaded day. Choosing
**Replay this interval** starts a worker that reopens the recording, verifies its
revision and advances a fresh session to the interval's opening position.
Replay groups share recorded playback across charts without linking their instruments or viewports. Detector warmup and saved experiments remain future work. Entry Trigger
reuse from TradingLab is a proposed integration whose mechanism needs validation;
see the [recorded-session brief](recorded-session-research.md). Live connections
come after the historical workflow. The diagram does not claim performance or
complete Windows/Linux acceptance; existing validation reports retain that evidence.

## Updating the reference

1. Inspect the affected source, `src/*/*.csproj` references and central framework
   versions. Keep black arrows aligned with direct references, including direct
   references also reachable transitively. Keep providers outside the runtime
   boundary and their adapters inside it; orange arrows describe supported input.
   Move a future capability into the implemented view only when supported by code;
   choose its real owner rather than inventing a project.
2. Open [architecture.excalidraw](assets/architecture.excalidraw) in Excalidraw and
   edit the native shapes and bound arrows. If using the online working copy,
   start from the repository version when it is newer. Update the snapshot date
   and this document's ownership notes when the architecture changes.
3. Save the editable file back to `docs/assets/architecture.excalidraw`. Export the
   full canvas as `docs/assets/architecture.png` with a light, opaque background
   and enough resolution to read labels at full size. Export both after the same
   edit; the PNG is not an independently maintained drawing.
4. Inspect the exported image for clipped text, overlapping connectors and legible
   dimmed components. Check the image and source links here and the architecture link in the README.
   Commit the source, image and relevant documentation together. Documentation-only
   changes need these checks, not a native application build or UI test pass.
