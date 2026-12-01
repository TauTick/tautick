# Workspace windows and content tabs

TauTick has one active **workspace**: the complete arrangement of its native
windows and their contents. Each window owns an ordered strip of **content tabs**.
A content tab is empty or contains independently configured charts, chart tab groups
and split panes. The application restores this arrangement automatically on startup
and saves it on exit. Workspace naming and named-layout management are hidden;
existing stored layouts remain compatible. TAU-11 supersedes TAU-8's independently
active workspace tabs; TAU-13 integrates content tabs into the window header.

## Controls and acceptance walkthrough

Build/run with the [developer guide](development.md#build-test-and-launch):

```sh
dotnet restore TauTick.slnx --locked-mode
dotnet build TauTick.slnx --no-restore
dotnet test TauTick.slnx --no-build --no-restore
dotnet run --project src/TauTick.Desktop --no-build --no-restore
```

1. On the empty chart choose **Open Databento file…**, then a local daily GLBX.MDP3 MBO recording or a supported OHLCV-1m CSV. Choose a contract if the file contains several. The [sample-data guide](sample-data/README.md) describes available inputs. Drag the price labels up to stretch the candles or down to compress them. Drag the time labels right to increase spacing or left to reduce it. Drag a candle diagonally to bring it into view. Wheel or Ctrl+wheel zooms around the pointed time. Hover to inspect UTC/OHLCV. Double-click the price labels to fit prices at the current time zoom, or choose **Fit** to restore both axes. [Chart gesture details](chart-control.md#navigation-and-candle-inspection)
   **Ctrl+O**, **Ctrl+0** and **Ctrl+I** target the focused chart's picker, Fit and
   indicator manager. Indicators use the [existing study capabilities](indicators.md).
2. Click **+** in a window's top-level tab strip. It creates and selects an empty
   content tab with no copied chart, dataset, year or settings. Right-click a tab
   (or focus it and press **Shift+F10**) for **Rename**, **Close** and **Detach**.
   Rename edits the tab in place: Enter or leaving the field applies a nonempty
   name; Escape cancels. **Menu → Add chart** adds an independent candle chart to
   the selected content tab in that window.
3. Create and name **A | B | C | +**. Drag **C** outside all application windows
   and release: a second ordinary native window opens with **C | +**. Its **+**
   creates empty **D**. Drag **B** from the first window onto the gap between C
   and D: the result is **C | B | D | +**, with **A | +** in the first window.
   Drag D to the beginning for **D | C | B | +**, then move B back.
4. The entire destination strip accepts a content tab: the first/second half of
   a header, insertion gaps, the + area and unused space. A blue marker shows the
   insertion boundary. Drop in either direction, including into a window that has
   only an empty tab. Other tabs retain their order. Drag along the same strip to
   reorder. **Escape**, lost pointer capture, or releasing over ordinary application
   content cancels the transfer. Ownership and order change only on a valid release.
   **Detach** in the context menu is an additional keyboard-accessible tear-off action.
   Long names are truncated with full-name tooltips. Overflow arrows scroll the
   tabs; keyboard focus reveals an offscreen tab. Menu, + and window buttons stay
   visible at the 560-DIP minimum width. The pinned + also accepts an append drop.
5. Inside a populated content tab, **Menu → Add chart** creates a sibling chart. **Chart ▾ →
   Split right / Split below** creates resizable panes. Use Dock's chart targets to
   group or split charts inside that content tab. Native window creation belongs
   to the top-level content strip; the inner chart tabs remain in their content tab.
   Moving the content tab transfers its whole internal arrangement.
6. Drag empty header space to move the native window; double-click that space to
   maximize/restore. Tab drags and Menu/button input remain separate. Exercise the
   caption buttons, native resize edges, supported snapping and keyboard window
   commands in normal and maximized states. Repeat at compact/wide sizes and
   representative scaling. Every detached window uses the same header.
7. Choose **Menu → Exit application** to save the complete current arrangement and close
   all application windows. Relaunch and verify membership/order, empty tabs,
   selected tabs/charts, chart input/settings/range and window geometry.
   Check two normal 560x632-DIP windows at scale 2 as well as saved maximized
   windows; both headers must remain reachable after startup and another restart.
   Closing one window through its title bar instead closes only that window and its content.
   If saving fails, windows stay usable. **Retry** repeats the pending save and
   close/exit; **Close without saving** completes that same close/exit intent.
8. With the app closed, move or alter a referenced CSV. Restart with the saved
   layout: that chart explains the unavailable/changed input without silently
   accepting replacement bytes. Restore the original input or use **Open Databento file…** to accept the changed file. Check absent monitors on physical hardware when
   available; restored bounds are clamped to available screens.

<a id="replay-an-m5-range"></a>

## Replay a recorded range

Each chart opens one recorded symbol and instrument ID. A four-digit raw-symbol year or a matching local instrument definition supplies the contract month. Short symbols can open with an unresolved decade. The overview and MBO replay share the selected contract’s tick. At close zoom, ES and NQ outrights with a quarter-point tick show quarter-point price labels. See the [adapter’s tick sources](../src/TauTick.Adapters.Databento/README.md#price-increments). In Overview, choose **M1**, **M5**, **M30**, **H1** or **H4** in the **Timeframe** selector. M5 is the default. Changing timeframe fits the intervals spanned by the recording. It keeps both UTC endpoints of a completed selection and cancels an unfinished range pick. The selector becomes available again on return to Overview. MBO file bounds use Databento’s receive-time index. When metadata omits the exclusive end, the summary labels the latest receive timestamp across all contracts as **Last indexed record**. The chart includes the selected timeframe’s interval containing that record in its fit. Tooltips report trade coverage for the selected instrument. Candle membership uses exchange time, so a trade received just after midnight can belong to the previous exchange date. A CSV chart fits from the earliest supplied minute across all contracts through the M5 interval containing the last minute. Its candles aggregate only the selected contract’s minute bars on their source timestamp convention. Missing minutes leave partial coverage, and a completely missing M5 interval leaves a gap. Event replay requires MBO input.

1. Open a daily recording and use **Select range**. Click the first and last priced candles in the selected timeframe. The highlight covers both, and the UTC readout shows the exclusive right edge. On M5, clicking 16:50 and 16:55 selects [16:50, 17:00). Choose **Play** after the first click for a single candle.
2. Use **Adjust start** or **Adjust end** and click the replacement candle. Drag to pan, use the wheel to zoom or choose **Fit**. The selected UTC times stay anchored to the recording. While replay advances, manually positioned prices stay fixed. Switch to a second chart, adjust its view and return to the first to recover its own time and price ranges.
3. **Play** copies the recording to a private temporary file on a worker and verifies its SHA-256 against the selected revision. The worker prepares the opening book and replays from that copy, so editing the original during playback keeps the active run on the verified revision. A new run verifies the file again. The clock starts after warmup, follows exchange time at 1× and displays New York local time with EST or EDT. An event between two 100 ns playback ticks becomes eligible on the later tick. The cursor and quotes identify the last complete event. The plotted OHLCV and studies use trades published through that cursor, including corrections to preceding candles. Hover over an interval to inspect its coverage and closed state at that cursor. A fully covered quiet interval shows zero volume. Partial or missing coverage with no prints shows unknown volume.
4. **Pause** holds the clock, book and candles. **Play** resumes. The exclusive end holds the last eligible event. **Stop** restores the prepared opening frame. **Overview** returns to the historical chart with the range available. Independent charts have their own transport; replay group controls target the named group.

Zoom around a bar with the wheel or stretch the time axis. When the columns fit and the price rows have enough vertical space, the candle narrows and its Bid × Ask quantities appear. Stretch the right price axis if rows are crowded. Sellers are on the left, buyers on the right, and `?` marks unknown aggressor volume. Hover a row for its exact price, quantities, UTC bar time and coverage. Zooming out returns to candles. Your first close view of a recording prepares historical detail in the background. During replay, even the first close view uses the current completed event. [Chart zoom and layout](chart-control.md#bid--ask-footprints)

## Replay groups

Configure each MBO chart's instrument and timeframe independently. In **Replay**, choose
**Create group** on an accepted chart, or select an existing group by name. Creation
pauses an active replay without resetting its position. A join adopts the group's exact
UTC selection and completed-event boundary; it never changes the chart's instrument.
An accepted join discards that chart's unfinished range pick. Rejected joins retain it.
Only the same verified recording revision and resolved contract are compatible.
Identical bytes at different local paths are accepted; CSV and unresolved identities
receive a reason instead of becoming members.

The named group shares Play, Pause, Stop, **Step event**, **Seek UTC**, range selection
and **Group Overview**. Enter an ISO UTC time inside the displayed half-open interval
(the exclusive end is also a valid seek destination). Seek reconstructs off the UI
thread, retains the preceding coherent frame while preparing, and finishes paused.
Step publishes exactly one complete event, including quote-only and multi-record events.
Equal-time events remain distinct. Stop displays the prepared opening state. Overview
shows historical data; replay shows only data through its completed event.
Starting a new group range action or returning to Group Overview cancels obsolete
range picks on the other members. The initiating chart can finish its two-click
selection using its own bar boundaries.

**Leave group** prepares an independent paused replay at the captured position while
remaining members keep playing. Replacing a grouped chart's input offers **Change
file/instrument and leave replay group**; only a successfully accepted replacement
leaves. Canceled or failed input reads retain membership. Panning, fitting, price
scaling, studies and footprint zoom remain local to each chart. A pending group
preparation must finish or be canceled with Overview before membership changes.

Groups belong to the workspace and survive content-tab/window transfers. Closing the
last member releases the worker and verified temporary snapshot. Each group has one
reader, book and clock; its timeframe aggregates are published together. A hidden
chart may miss paints, but it does not skip market events or drive another clock.
Workspace version 3 retains group IDs/names, member IDs, verified contract references,
selection, mode, complete cursor (including record ordering) and quiet-period clock.
Missing input or invalid group references retain recovery information. Reopening
never resumes playback automatically. This is setup persistence, not crash recovery.

## Ownership, commands and close policy

A workspace window owns content tabs; a content tab owns its chart documents and
restricted Dock layout. A move transfers the same tab and chart documents, with
stable identities, accepted source and contract, replay cursor, viewport, settings,
indicators and any pending imports. Native host controls may be rebuilt. Moving
never imports again, cancels work, disposes studies or emits a final chart close.
Window targeting comes from current workspace ownership, independently of a
transient chart surface. Indicator manager windows close on transfer and reopen
against the receiving host; as elsewhere, unapplied editor fields are discarded.

Selecting an empty tab clears the active chart. Activating a native window targets
its selected tab's last active chart. A chart's own Open/Fit/Indicators actions
resolve that document; file pickers resolve its current native window.

Closing a chart is final and affects only that document. Closing a content tab
closes all of its charts. Closing or transferring a window's last content tab
leaves a new empty tab, retaining a usable window and +. Closing a native window
closes only its content; other windows remain usable. Closing the last native
window saves the remaining active arrangement and exits. **Exit application** saves
all currently open windows before closing the whole application.

Actual close cancels pending work, rejects late results, releases data/control
references, disposes registered features and sends each document's `Closed` once.
A failed final save keeps the window open with retry and **Close without saving**.
A picker that returns after final close cannot publish a selection. A reader that
ignores cancellation retains its borrowed stream until it returns.

## Automatic persistence, restoration and migration

The active arrangement is stored at `TauTick/workspace-v1.json` under .NET's
`LocalApplicationData` (`$XDG_DATA_HOME` or `~/.local/share` on Linux and
`%LOCALAPPDATA%` on Windows). The filename is retained for compatibility; its current
schema is **version 3**. Earlier named snapshots in `TauTick/layouts/` and their
stored names remain intact and compatible with the existing persistence layer.
The interface exposes no workspace name, switcher or named save/load action.
Automatic close/exit saves update only the active snapshot and preserve its
stored workspace name. Save/load operations are coordinated across windows;
an exit requested during restore waits for persistence to finish.
This is local layout persistence, not continuous crash recovery or experiment storage.

Version 3 records the workspace name, stable window/tab/chart identities, each
window's ordered tabs and selection, the active window/chart, normal geometry and
maximized state, empty tabs, each tab's root/tab/split tree, proportions, focused
chart and chart input/settings state. Dock runtime objects and market data are
never serialized. Positions use desktop pixels and sizes use logical units;
restored geometry is clamped to available screen work areas.

Compatible version 1 files migrate on load: former workspace pages become content
tabs in the corresponding window, and separately floating chart layouts become
content tabs in ordinary windows. Chart identities, settings, references and
internal layouts are retained. The source file is unchanged until save. Saves use
a same-directory temporary file and atomic replacement; the prior file becomes
`.backup`. Corrupt/unsupported layouts retain their source and produce a recoverable
explanation; a named load failure keeps the current arrangement.

Saved references contain the local path, byte length, SHA-256, selected symbol and instrument ID. Reopening verifies the input and restores the historical overview with the saved time and manual price ranges. The chart stores its MBO timeframe preference. Older charts default to M5. Layouts saved before manual price navigation use automatic price fitting. Replay selections and precise completed-event positions are saved, including the clock between events. Saved replays reconstruct paused; Overview stays historical. Version 1 and 2 charts migrate as independent. Older CSV references retain their verified full contract year. A saved minute VWAP anchor migrates when its verified input matches and the timestamp is also a priced M5 candle start.
Verification and parsing use the same private temporary snapshot on a worker.
Missing/changed inputs retain the saved reference, accepted year and range for
recovery. Opening the file explicitly accepts replacement input. Unknown study settings are
retained until the feature can restore them. Unsupported chart types are skipped
with an explanation while supported content remains usable. Invalid viewport
ranges fit verified data with a notice. Layout files include personal local paths.

## Chart-host interface

[IChartHost.cs](../src/TauTick.Desktop/Workspace/IChartHost.cs), exposed as
`MainWindow.ChartHost`, is an Avalonia UI-thread contract shared by all workspace
windows. `Charts` lists live documents. `ActiveChart`, `ActiveChartChanged` and
`ActivateChart(id)` target the selected/focused chart across windows.

`IChartDocument.Id`, `Dataset`, `VisibleTimeRange`, `Changed` and `DatasetChanged`
belong to the document, independently of its control. `FitToData` affects that
chart only. `Closed` denotes final disposal. A unique-key `IChartSettingsParticipant`
contributes versioned JSON through Capture/Restore and is disposed at final close.
Unknown or rejected settings are preserved; capture failures abort save. Study
calculations and source adapters remain independent of the workspace/drawing code.

See [workspace-validation.md](workspace-validation.md) for measured checks and
remaining platform acceptance. Tests use identified synthetic fixtures; downloaded
inputs, native captures and disposable drivers stay outside Git.
