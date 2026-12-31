# Workspace windows and content tabs

Use **Menu → Research & replay…** for the [historical library, drill-down, journal and multi-day replay](research-workspace.md). The regular chart panes described below retain their own source selection, named groups and layout persistence.

TauTick has one active **workspace**: the complete arrangement of its native
windows and their contents. Each window owns an ordered strip of **content tabs**.
A content tab is empty or contains independently configured charts, chart tab groups
and split panes. The application restores this arrangement automatically on startup
and saves it on exit. Use the [application menu](#save-and-load-workspaces) to
save named arrangements or load a different workspace. The header shows content
tabs for this window. A single full-width chart supplies its tab's automatic
title, including the instrument and timeframe when available.

Main and detached windows use the same Fluent 2 header.
In a narrow chart group, use the arrows at the ends of the group to reveal
more charts. With a chart tab focused, Left and Right switch charts.

## Change appearance

Open **Menu → Appearance** in any workspace window. A dot marks the current
mode. Choose **Light** or **Dark**. With the keyboard, press **Alt+M**, then
**P**. Use **Right** to enter the submenu if focus is still on Appearance.
Select a mode with the arrow keys and press **Enter**.

All open Desktop windows change together. New windows use the same mode.
The chart surface, candles, indicators and 24 DIP toolbar keep their colors.
Switching preserves zoom, replay position and pane layout.

Desktop follows the system until you choose a mode. Choosing even the current
mode saves it in `TauTick/appearance.txt` under local application data.
Restarting or loading another workspace keeps that choice. To start once in
a different mode, set `TAUTICK_THEME` to `light` or `dark` for that launch.
The override leaves the file alone. An unrecognized value uses the usual
saved or system setting.

If Desktop cannot save the appearance, it applies the mode for this session
and shows a warning. Restore write access and choose the mode again in any
workspace window. A successful save clears the warning in all windows.
If the workspace also failed to save on exit, **Retry** and **Close without
saving** still refer to the workspace and can close Desktop.
[Desktop appearance checks](workspace-validation.md#desktop-appearance)

## Controls and acceptance walkthrough

Build/run with the [developer guide](development.md#build-test-and-launch):

```sh
dotnet restore TauTick.slnx --locked-mode
dotnet build TauTick.slnx --no-restore
dotnet test TauTick.slnx --no-build --no-restore
dotnet run --project src/TauTick.Desktop --no-build --no-restore
```

1. On the empty chart click **Choose instrument…** to [open a chart by date](#open-a-chart-by-date). For individual files use **Data Library… → Import MBO or CSV…** and choose a contract if prompted. The [sample-data guide](sample-data/README.md) describes available inputs. Wheel over a candle to zoom around its time and price. Try the [navigation controls](#navigate-loaded-candles), then choose **Fit** to see all loaded data.
   **Ctrl+O**, **Ctrl+0** and **Ctrl+I** target the focused chart's picker, Fit and
   indicator manager, including from that chart's open toolbar popups. Indicators
   use the [existing study capabilities](indicators.md).
2. Choose **+ → New Tab** beside the last content tab. The new tab opens with
   one full-width pane. Select **Choose a widget → Chart** to fill it.
   Return to the original tab to recover the
   original chart and its viewport. Right-click a tab
   (or focus it and press **Shift+F10**) for **Rename**, **Close** and **Detach**.
   Rename edits the tab in place: Enter or leaving the field applies a nonempty
   name. Escape cancels. A custom name stays with the tab as its contents change.
3. Create and name **A | B | C | +**. Drag **C** outside all application windows
   and release: a second ordinary native window opens with **C | +**. Use
   **+ → New Tab** there to create **D**. Drag **B** onto the gap between C
   and D: the result is **C | B | D | +**, with **A | +** in the first window.
   Drag D to the beginning for **D | C | B | +**, then move B back.
4. Aim for the edge of a header to see an insertion line, or the middle
   to highlight the tab and reveal its layout. Try [docking a chart or
   tab](#dock-a-chart-or-tab) in the same window and across windows.
   **Detach** in the context menu is an additional keyboard-accessible
   tear-off action. Long names are truncated with full-name tooltips.
   Overflow arrows scroll the tabs. Keyboard focus reveals an offscreen
   tab. Menu, + and window buttons stay visible at the 560 DIP minimum width.
5. On a full-width chart, open **+ → New Widget**. Escape dismisses the menu
   without changing the layout. Choose **Chart** to add an independent chart
   on the right. The left chart keeps its viewport, indicators and replay
   position. Drag the 1 DIP divider or start up to 3 DIP beside it to resize
   in either direction. Focus either chart before using a
   shortcut. On a split tab this command fills the first empty pane, or splits
   the focused pane to the right if all panes are occupied. The new chart
   takes half of that pane's share. Other panes keep their proportions.
   **Menu → Add chart** groups another chart with the focused chart. A group
   shows a chart selector only when it has multiple charts. Use **… →
   Split right / Split below** or drag the chart grip to rearrange panes.
   Moving the content tab transfers the whole layout, including empty panes.

   Click **×** at the upper right of a chart or empty pane to close it. A
   group keeps its other charts. When a pane disappears its neighbor takes
   the space and the extra divider disappears. In a nested split the other
   rows or columns keep their sizes. Closing the last chart leaves one
   full-width **Choose a widget** area with its **×** disabled. The content
   tab and window stay open.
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
   accepting replacement bytes. Restore the original input or use **Data Library… → Import MBO or CSV…** to accept the changed file. Check absent monitors on physical hardware when
   available; restored bounds are clamped to available screens.

## Dock a chart or tab

Start with two charts side by side in **A** and one chart in **B**.
Use the same gestures in any workspace window, including detached windows.

1. **Move one chart.** Drag the six dots at the left of the chart toolbar.
   Release outside all workspace windows to open that chart in its own tab
   in a new window. The other chart in A fills the space. The grip also
   works on a single full-width chart. Plot and axis drags still navigate.
2. **Bring it back.** Drag the grip back toward the right edge of A. The
   shaded area previews the drop. Release and drag the divider to adjust
   the split. Moving the last chart out of a tab leaves a full-width chooser.
3. **Tile a whole tab.** Drag A by its content tab header. Hold over the
   middle of B’s header to see B’s layout. Release on that highlight to
   open **Tile tab**. Point to or focus **Top**, **Bottom**, **Left** or
   **Right** to preview half of B’s entire layout. Use **Tab** or
   **Shift+Tab** to move between the choices. Focusing **Cancel** clears
   the preview. While the selector is open, keyboard focus stays there
   and workspace shortcuts are inactive. If you hold **Enter** or **Space**
   before or during the drag, repeating or releasing it leaves the selector
   open. Click a side or use a fresh **Enter** or **Space** press to accept
   the focused choice. This works even if the previous key press started
   or ended in a menu, a dialog such as **Save workspace**, or another
   workspace window. Moving the pointer off the buttons keeps the last
   preview. Choosing a side places A’s layout there, including its
   proportions, groups and deliberate empty panes. B keeps its name
   and A leaves the strip. A window that gives up its last tab gets a new
   empty one. Try **Escape**, **Cancel** or clicking outside the selector
   first to keep both tabs and their selections.
4. **Choose a pane directly.** With B selected, drag inactive A straight
   down into B. B stays visible as you leave A’s header. To target another
   tab, hold over its header and continue into the revealed layout.
   Aim at the outer edge to split the entire layout. Move inward until the
   preview covers half of just one pane, even in a short row or narrow
   column. All four edges work. Release to apply the preview immediately.
   Drop a single chart in the center of a pane to fill its chooser or
   group it with the existing charts. If a split leaves too little room
   for the toolbar, drag the divider around the pair to give both panes
   more space. The divider between them adjusts their shares.
5. **Keep separate tabs.** Release at a line between headers to reorder
   a tab or give one chart a separate tab. Use **+** or free strip space
   to append. Drag a tab outside all workspace windows to detach it intact.

If the strip scrolls while you hold the pointer still, watch for the new
insertion line or highlighted header. The preview also follows the pane
under the pointer when a save confirmation disappears. If the destination
changes again before the preview updates, releasing cancels the move.

During a drag, **Escape**, lost pointer capture or an invalid drop clears
the preview and restores the original selections. **Tab** and **Shift+Tab**
can move focus to a header, **+** or **Menu**. While dragging, keyboard
input cannot switch tabs or open a menu. Try holding **Space** on another
header, pressing **Escape** once, then releasing **Space** and the pointer.
The original tab stays selected. A fresh key press works normally.

A whole tab needs an edge to join a layout. Its release in a pane center
cancels the move. Only the frontmost workspace window at the pointer
receives a drop. Dismiss **Save workspace** before docking in its owner
window. With **Indicators** open you can still dock on uncovered edges.
Move it aside if it covers the tiling choices. Releasing over the dialog
or **Indicators** cancels the drag, even where they extend beyond the
workspace. If you switch to **Indicators** while dragging, press
**Escape** there to cancel before releasing.

After moving a chart, check **Ctrl+I** on the receiving window, then
[save and reload](#save-and-load-workspaces) and restart.
Check the same charts, selected group members and proportions.
[Docking checks](workspace-validation.md#chart-and-tab-docking)

## Display time zone

Open **Menu → Settings → Time zone…** in any workspace window. Choose a zone and press **Apply**. **Cancel** or Escape leaves the previous setting in place. The same choice applies to every symbol and exchange, including charts in detached windows, [Research](research-workspace.md) and its replay groups.

- **UTC** is the default.
- **New York (EST / EDT, automatic)** uses the system’s `America/New_York` rules at each recorded instant. In spring, 01:59 EST advances to 03:00 EDT. In autumn, 01:00 EDT and 01:00 EST are one hour apart. If the system lacks these rules, the option is unavailable and a saved New York choice opens in UTC.
- Fixed offsets run from **UTC−12:00** to **UTC+14:00** in ascending order and stay constant all year. Alongside every whole hour, the list includes −09:30, −03:30, −02:30, +03:30, +04:30, +05:30, +05:45, +06:30, +08:45, +09:30, +10:30, +12:45 and +13:45.

Check the zone beside the time axis. Dates, hover times, replay ranges and clocks, price history and [VWAP anchor choices](indicators.md#meaning-and-numerical-limits) change together. In a narrow chart, open the clock icon for the full reading. For the [quick start](../README.md#quick-start) candle at 12:00 UTC on November 14, 2023, expect 07:00 EST in New York, 08:30 at UTC−03:30, 17:45 at UTC+05:45 and 02:00 on November 15 at UTC+14:00.

Changing the zone keeps the same bars, footprints, studies, zoom, selection and replay event. Playback continues if it was running. Recording dates, coverage metadata, session boundaries and fields marked UTC, including **Seek UTC**, stay in UTC.

Desktop saves the choice in `TauTick/display-time-zone.txt` under the user’s local application data directory. New charts, layout changes and restarts keep that choice. A missing, unreadable or unknown setting falls back to UTC. The device’s local zone is never selected automatically.

## Data Library

### Generate synthetic data offline

1. Open **Menu → Data Library… → Synthetic data…** or enter the library from **Choose instrument…**. Choose **Generate synthetic data…**. Pick **One UTC day** (`YYYY-MM-DD`), **Calendar month** (`YYYY-MM`) or **Custom range** (both UTC dates included). Enter a signed 32-bit integer seed and choose **Generate**. February 2028 includes the 29th.
2. Select the saved recipe and choose **Choose date…**. In the regular instrument selector, check **SYN-GEN**, **Synthetic**, the seed and both dates. Select **one** included UTC day, choose a timeframe and click **Open chart**. To return later, press **Ctrl+O** and search for **SYN-GEN**. Listing a recipe and browsing months only read metadata. Opening a date generates that day directly, even at the end of a long range.
3. Try **Indicators…** for VWAP. Use **Load footprint detail** from the chart context menu, then zoom and stretch the price axis to read Bid × Ask. [Select a range](#replay-a-recorded-range) to play, pause, step and [inspect a price](#inspect-resting-liquidity). The regular controls and candle boundaries work the same way as for a daily MBO file.

For a reproducible example, save January 1 through March 30, 2028 with seed **314**. On March 30 the **11:00 UTC** M1 candle has open 91.50, high 91.75, low 91, close 91.75 and volume 22. Saving just March 30 with the same seed gives the same trades and depth. The [walkthrough](workspace-validation.md#synthetic-days-in-desktop) includes an exact event to check after restarting.

Existing version 1 recipes in the local application data folder `TauTick/SyntheticRecipes` appear automatically. **Open recipe…** reads a JSON recipe from another folder and saves a library copy. Invalid entries show an error. Canceling or failing an open keeps the current chart. **Remove from library** moves the library file into `SyntheticRecipes/Removed`. Restore it with **Open recipe…**. Saved charts need the original recipe path and matching contents to restore automatically. Keep the recipe with your workspace backups.

If a recipe changes or disappears while the library is open, **Choose date…** reports the problem and clears the instrument selection. Changing the timeframe leaves **Open chart** disabled. Select a valid source and check its dates, or press Escape to keep the current chart and replay position. [Recovery checks](workspace-validation.md#recipe-changes-before-date-selection)

### Open a chart by date

Click **Choose instrument…** on an empty chart, click the loaded **symbol**, press **Ctrl+O** or use **… → Choose instrument…**. The **Select instrument** popup belongs to that pane. Reopening starts with the accepted instrument, dates, source choices and timeframe. The selector lists daily MBO recordings and [saved synthetic recipes](#generate-synthetic-data-offline). The steps below cover recordings. A loaded minute CSV remains a whole-file M5 view.

1. For an empty catalog, open **Data Library…** and [add a folder](#manage-recording-folders). Close the library to return to the refreshed catalog. **Import MBO or CSV…** instead opens a [direct file selection](#browse-several-daily-recordings) for this pane.
2. Type a symbol or instrument name, such as **ESZ6** or **S&P**. Use Down or the dropdown for matching contracts and press Enter to move to dates. Pressing Escape to close the list without changing contracts keeps the date range, source choices and timeframe. An exact symbol appears first, so typing **NQZ6** and pressing Enter selects it ahead of **MNQZ6**. When multiple instrument IDs share a symbol, choose a source from the list before opening. Only competing mappings show the ID. Check the displayed delivery month. The [expiry check](local-history.md#calendar-selection) uses the historical period and matching definitions. If a year still needs confirmation, use verified source information.
3. Click one day for immediate selection. Drag or Shift+click in either direction for one inclusive UTC range. Move with arrows or Page Up and Page Down, select with Enter or Space and hold Shift to extend. The outer arrows and each month’s month/year menu preserve the anchor. Narrow windows stack the two months. You can also edit both fields using **30 Oct 2026** or **2026-10-30**.
4. A solid teal bar means a checked recording is available. An interrupted bar indicates confirmed channel loss, including a gap at the opening or final event. Dashes mean unchecked or competing evidence. No bar means no usable file. Hover or focus a date for receive bounds and checked exchange intervals. Arrow keys move the tooltip with keyboard focus until you move the pointer again. Quiet trading can be covered. The detail lists a confirmed interruption and any unconfirmed tail separately. The marks do not certify every instant of the day.
5. For example, select Friday 30 October 2026 and Shift+click Monday 2 November. Sunday contributes if recorded. A missing Saturday stays blank. Resolve competing recordings below the calendar by choosing one source or omitting the day. An entirely unavailable range cannot open.
6. Choose the timeframe and **Open chart**. Only this pane changes after a successful load. Cancel or Escape returns to the opener. Cancellation and failed checks preserve the previous chart and studies. A restart verifies the saved paths and revisions. Reopening preserves omissions even if new files arrive. If any accepted recording is unavailable, remapped or changed, the selector keeps the saved instrument, dates and timeframe visible with Open disabled. This also applies after a failed workspace restore. Escape preserves the saved selection for another attempt. Choose a replacement from the instrument list or restore the original files.

If the recording catalog or synthetic recipe folder is unreadable, a warning names the affected source. You can still search the other source, choose a date and open a chart. Restore access and reopen the selector to refresh both lists. [Source availability checks](workspace-validation.md#instrument-selector-source-availability)

Opening this picker checks the catalog and file metadata. Changing contracts and paging use that snapshot. Only an explicit load prepares market data. [Selection contract](local-history.md#calendar-selection) · [Native checks and timings](workspace-validation.md#recording-calendar)

### Manage recording folders

Open **Menu → Data Library…** in a workspace window. **Import MBO or CSV…** opens individual files for the active pane. To register a folder, paste an absolute path and press Enter, or leave the field blank and choose **Add folder** to browse. Try the [synthetic recording folder](../tests/TauTick.Desktop.Tests/Fixtures). Repeat for each folder containing daily Databento GLBX.MDP3 MBO files. Add subfolders separately. Adding the same path again checks that folder once.

After a download, choose **Rescan** to check all saved folders. Select a folder to inspect the result at the displayed UTC time. Each path has one row even if it maps several contracts. The preview shows up to three symbols and instrument IDs. Header bounds are provisional receive times with an exclusive end. An unknown end stays unknown. A verified revision identifies the bytes checked on a prior load. It says nothing about continuous trade coverage.

| Result | Next step |
| --- | --- |
| New or changed | Open the recording when needed. The reader verifies the revision before relying on prepared history. |
| Unchanged | The file metadata matched. A header-only registration can still need verification on load. |
| Missing | The folder was listed but the path was absent. Restore the original and rescan. |
| Unreadable | Check access and the file format, replace a damaged download and rescan. Any retained header is from the last successful registration. |
| Folder unavailable | Check the path, reconnect the drive or restore permissions and retry. The previous inventory stays visible with availability unknown. |

Keep browsing the chart during a scan. **Cancel**, Escape in the library or closing it stops pending work. Completed folders remain saved. An interrupted folder keeps its previous inventory. Rescan to finish. Reopening the window shows saved results without visiting the original folders. Folder preferences apply across named layouts.

Scanning leaves files in place and never opens a chart or prepares candles. Use the [chart calendar](#open-a-chart-by-date) or [Import MBO or CSV…](#browse-several-daily-recordings) for a selection. Loading a whole archive can take a long time. For research queries, use [Research & replay](research-workspace.md) and choose **Refresh** if that window is already open. [Registration and storage](local-history.md#manual-folder-scans) · [Native checks](workspace-validation.md#data-library)

### Manage cache

Open **Menu → Data Library…** and select a folder. To narrow the work, select recordings in the lower list with Ctrl or Shift. Choose **Manage cache…** and check **Scope**. **Whole library** includes recordings opened directly or registered through Research. A folder covers its immediate files only.

Review the paths, last verified revisions, contract IDs, prepared series and estimated reclaimable space. Identical verified copies share one set of files. The listed UTC trade dates can include an earlier day when a correction arrived after midnight. An event clock locates publications. M1 supplies the longer candle widths, and trades supply 15-second candles. **Back to folders** or Escape leaves the preview without making changes.

| Action | What to expect |
| --- | --- |
| **Check integrity** | Read and hash each selected original, checking the recording through its final event. Check every block of current prepared series, including shared files identified on this first check. Restore unreadable recordings or check access. If the file changed, restore it or rescan and explicitly open the replacement. A stale preview cannot accept a replacement. |
| **Clear cache** | Remove eligible prepared files. Original recordings, folder registrations, pins, workspaces and research references stay in place. A cleared current-format series remains listed for a later rebuild. |
| **Rebuild** | Prepare eligible series again from verified copies of the same revision. Leave room for temporary files. A recording that has never been prepared needs a first chart load. |

An unverified copy can show zero series until the first check identifies its shared data. **Preview again** shows those files and any protection. **Legacy format** entries count toward space and support clearing only. Check verifies any associated originals. Open a chart to prepare current data.

**Whole library** also lists older series under **No recording path** when the catalog has lost their link to an original. You can clear eligible files here. A folder or recording selection leaves them alone. To rebuild current-format series, register and verify an exact copy of the recording first.

**Damaged catalog identity or checksum** means the catalog and cache filename disagree or an entry has malformed fields. The file stays protected. You can still manage the other series. Close clients using this cache and preserve the existing store, including its pins. Restore a matching catalog backup if available, then run **Check integrity**. Otherwise, register the originals in a fresh cache. A new cache starts without the old pins.

**Cannot establish cache ownership** identifies a file that TauTick cannot safely replace. Keep all original recordings in place. If you can confirm the file at the reported cache path is derived cache data, move only that file outside the cache. Choose **Preview again**, then **Rebuild**. If unsure, leave the file alone and register the originals in a fresh cache.

If an older library recorded a failed import, run **Check integrity** on the unreadable replacement. A rejected saved chart leaves the replacement unverified. If any contract in a replacement recording fails to decode, restore the exact original, choose **Rescan**, then **Manage cache… → Rebuild**. You can rebuild its prepared series without opening a chart first. An older library can show a prior verified revision with an unknown verification time. If it lists multiple prior revisions without a known order, open the intended recording to confirm it, then preview again.

If a rebuild stops before saving its result, choose **Preview again**. For an **Interrupted rebuild**, choose **Rebuild** to retry, even if you previously cleared that series. If the series had a usable file before the interruption, the next read or writer can restore it automatically. If recovery is blocked, close active readers and check the reported file or access problem.

Clear and rebuild skip pinned files, active readers and data still shared outside the selection. Close the chart or include all verified copies if appropriate. **Cancel** or Escape stops work between safe steps. Completed changes remain. Check the per-file results, correct the reported problem and choose **Preview again** to retry. **Rescan** only updates discovery. [Storage and protection](local-history.md#cache-maintenance) · [Validation](workspace-validation.md#cache-maintenance)

## Browse several daily recordings

Use **Menu → Data Library… → Import MBO or CSV…** and select daily `.dbn.zst` files together with Ctrl or Shift.
Choose one outright futures contract if prompted. The workspace checks its
raw symbol and instrument ID against each UTC day's mappings. A single
available contract is selected automatically. File order and month boundaries
do not matter. Select one file per UTC day and leave missing days out.

Opening one or more recordings adds just those files to the [local history
library](local-history.md#regular-chart-overviews) shared with Research.
You can start with an empty library. Other registered files for the same
date or for days between your selections stay out of this chart.

The chart shows progress and **Cancel** while it prepares the selection.
Cancellation or an error keeps the previous chart. Open the status message
to identify files to replace or remove, then select the complete set again.
The message includes paths for files that share a name. Check for unreadable
files, duplicate UTC days, a missing or ambiguous contract, no completed events
for that contract or conflicting maturities. Matching instrument definitions
in any selected folder apply across the selection, including on restore.

Opening files directly fits all selected days at M5. Change to M1, M15, M30, H1 or H4
without reading the files again. Zoom to see individual candles and choose
**Fit** to return to the whole selection. A late trade in a selected file
counts once in its exchange minute, even across midnight. Intervals without
prices stay blank and retain their elapsed time. Hover to
distinguish unavailable coverage from a known quiet interval with zero volume.
Open **…** or status for details. For replay, resting liquidity or
Bid × Ask footprints, open one recording on its own.

[Source checks and cache](historical-candle-generation.md#multi-day-workspace-import) · [Native checks](workspace-validation.md#shared-history-in-regular-charts)

## Navigate loaded candles

File and Data Library charts share the same controls for candles and Bid × Ask footprints. Right-click a chart and choose **Mouse wheel**. Each pane remembers its own choice.

- **Zoom XY** (default) keeps the pointed time and price under the pointer. An unpriced chart still zooms in time.
- **Zoom** changes only time. **Ctrl+wheel** over the plot does this in every mode.
- **Scroll** pans toward earlier times on wheel up and later times on wheel down.

Wheel up to zoom in or down to zoom out. Over the bottom labels, the wheel changes only time around the pointer. Drag left to spread candles apart or right to bring them closer. Over the right labels, the wheel changes only price around the middle of the pane. Drag up to stretch candles or down to compress them. [Chart gestures](chart-control.md#navigation-and-candle-inspection)

Drag inside the plot to pan in either direction or diagonally, even from empty space. Try fitting one [generated day](#generate-synthetic-data-offline) at M1, then wheel down nine steps at the center. The day now fills about one fifth of the plot. Drag from a blank margin to move it to the side. Hover over a candle for its original start in the [display time zone](#display-time-zone), OHLCV and study values. A margin outside coverage reports unknown volume and supplies no replay endpoints or [study anchors](indicators.md#meaning-and-numerical-limits). Zooming and panning use prepared data without reading recordings, ticks or the history cache.

A vertical adjustment keeps prices fixed through replay updates. Double-click the price labels to resume automatic prices at the same time zoom. **Fit**, **Ctrl+0** and a normal plot double-click restore all loaded time and automatic prices. During range picking, clicks choose candles.

For MBO, change the timeframe in the toolbar. All six widths are ready when the chart opens. A fitted chart keeps the full selection, including partial edge candles. A navigated chart keeps its UTC window, empty margins and manual prices. If one candle is wider than that window, the chart widens around its midpoint. Switch back to recover the narrower view. Resetting prices retains that choice. Panning in time, changing time zoom or fitting replaces it. Restart restores the displayed timeframe, UTC window, price scale and wheel mode. Minute CSV remains M5. [Pointer navigation checks](workspace-validation.md#pointer-zoom-and-panning) · [Earlier checks and timings](workspace-validation.md#historical-candle-navigation)

## Chart toolbar

Each chart has one 24 DIP row, including during loading and replay. Click the **symbol** for [instrument selection](#open-a-chart-by-date).
Open **…** for the instrument ID, contract resolution, source, UTC coverage and candle counts. Open the **timeframe** to change it in Overview. Minute CSV stays at M5.
The **replay target** shows Independent (Solo or S in small panes) or the
linked group (G1, G2, … in workspace order). Open it to see the full name.
Play and Pause share a position, including in a split pane. Press Enter on
Play and press it again once playback starts to pause. Moving focus during
preparation leaves it where you moved it.

Use **×** beside **…** to close the chart. Both buttons accept Tab and Enter
or Space. Use **…** for instrument selection, splitting and controls that no longer
fit, including Fit, Indicators, Step event, Stop and Overview. The status
button (a circled exclamation mark in narrow panes) opens full preparation, coverage, footprint and error
messages, with file and saved replay recovery actions when available. For
minute CSV, incomplete coverage includes partial candles and gaps between
complete candles. If a saved recording cannot reopen, status keeps its
filename available even after you cancel a replacement. Tab to a button and
press Space or Enter to open it. Escape returns focus to the button. When the
last status message clears, the popup closes automatically. If focus was still
inside it, focus moves to **…** on the same chart. Tooltips and accessible names
expand compact labels. [Layout checks](workspace-validation.md#single-pane-tabs-and-chart-close)

## Save and load workspaces

1. With a split tab and a detached window open, choose **Menu → Save workspace…**
   in either window. Enter a name such as **A** and choose **Save**. Selecting
   an existing name offers **Replace**. This saves all windows together.
2. Change the layout and save it under **B**. Choose **Menu → Load workspace…**,
   select **A** and choose **Load**. You can also use the arrow keys and Enter,
   or **Browse…** to open a trusted local layout (`.json` or `.backup`).
3. Loading replaces the entire active arrangement, including unsaved edits.
   The window handling the command hosts the first window in the saved layout.
   Previous charts, replay sessions and other windows close. Check tab order
   and selection, dividers, empty choosers, chart settings and paused replay.
   Switch back to **B** to recover its layout.

Canceling or choosing an unreadable layout keeps the current arrangement and
unsaved edits. A valid layout still opens if a recording is missing or changed.
The affected chart identifies the unavailable recording and retains its saved
reference. Restore the original file or explicitly open a replacement there.
Exiting and restarting restores the last active arrangement. Exit leaves your
named snapshots unchanged.

<a id="replay-an-m5-range"></a>

## Replay a recorded range

The following controls work on a daily recording or a [generated day](#generate-synthetic-data-offline). Each recorded chart opens one symbol and instrument ID. A four-digit raw-symbol year or a matching local instrument definition supplies the contract month. Short symbols can open with an unresolved decade. The overview and MBO replay share the selected contract’s tick. At close zoom, ES and NQ outrights with a quarter-point tick show quarter-point price labels. See the [adapter’s tick sources](../src/TauTick.Adapters.Databento/README.md#price-increments). In Overview, choose **M1**, **M5**, **M15**, **M30**, **H1** or **H4** in the **Timeframe** selector. M5 is the default. Changing timeframe follows the [loaded viewport](#navigate-loaded-candles), keeps both UTC endpoints of a completed selection and cancels an unfinished range pick. The selector becomes available again on return to Overview. MBO file bounds use Databento’s receive-time index. When metadata omits the exclusive end, the summary labels the latest receive timestamp across all contracts as **Last indexed record**. The chart includes the selected timeframe’s interval containing that record in its fit. If the last file has neither an end nor an indexed record, Fit includes at least the interval containing that file’s declared start. Tooltips report trade coverage for the selected instrument. Candle membership uses exchange time, so a trade received just after midnight can belong to the previous exchange date. A CSV chart fits from the earliest supplied minute across all contracts through the M5 interval containing the last minute. Its candles aggregate only the selected contract’s minute bars on their source timestamp convention. Missing minutes leave partial coverage, and a completely missing M5 interval leaves a gap. Event replay requires MBO input.

1. Open a daily recording or synthetic day and use **Select range** (or **[ ]**). If a range already exists, open the interval or clock and choose **Select range** there. The first selection may take a moment while the workspace prepares replay boundaries. Click the first and last priced candles in the selected timeframe. The highlight covers both, and the interval readout shows the exclusive right edge. On M5, clicking 16:50 and 16:55 selects [16:50, 17:00). Choose **Play** after the first click for a single candle.
2. Open the interval for both dates, their zones and the exclusive end. Use **Adjust start** or **Adjust end** and click the replacement candle. Drag to pan, use the wheel to zoom or choose **Fit**. The selected UTC times stay anchored to the recording. While replay advances, manually positioned prices stay fixed. Switch to a second chart, adjust its view and return to the first to recover its own time and price ranges.
3. **Play** opens a fresh event stream for the accepted synthetic day. For file input, it copies the recording to a private temporary file on a worker and verifies its SHA-256 against the selected revision. The worker prepares the opening book and replays from that copy, so editing the original during playback keeps the active run on the verified revision. A new run verifies the file again. The chart keeps the Overview while the first replay frame is being prepared. The toolbar shows preparation while the plot stays in place. If preparation fails, the chart keeps the Overview, displays the reason and re-enables the Timeframe selector. The clock starts after warmup, follows exchange time at 1× and uses the [display time zone](#display-time-zone). An event between two 100 ns playback ticks becomes eligible on the later tick. Open the clock for state, completed record, book availability, best quotes and **Seek UTC**. In small panes the clock appears as an icon. The plotted OHLCV and studies use trades published through that cursor, including corrections to preceding candles. Hover over an interval to inspect its coverage and closed state at that cursor. A fully covered quiet interval shows zero volume. Partial or missing coverage with no prints shows unknown volume.
4. **Pause** holds the clock, book and candles. **Play** resumes. The exclusive end holds the last eligible event. **Stop** restores the prepared opening frame. **Overview** returns to the historical chart with the range available. Independent charts have their own transport; replay group controls target the named group.

For historical footprints on a generated day or a single daily MBO file, right-click the chart and choose **Load footprint detail**. The first request reads the accepted day in the background, verifying the revision for a recording. It retains the minute detail and the requested width for this chart. To prepare another width, use the same command there. Zoom around a bar with the wheel or stretch the time axis. When the columns fit and the price rows have enough vertical space, the candle narrows and its Bid × Ask quantities appear. Stretch the right price axis if rows are crowded. Sellers are on the left, buyers on the right, and `?` marks unknown aggressor volume. Hover a row for its exact price, quantities, bar time and coverage. Zooming out returns to candles. Candle navigation and restart never request historical detail. Candles remain visible while detail is missing or loading. During replay, a close view uses the current completed event. [Chart zoom and layout](chart-control.md#bid--ask-footprints)

### Inspect resting liquidity

With a daily MBO range selected, open the **Inspect price** pin, choose **Pick on chart** and click the desired price on the candle or footprint plot. The dashed amber line follows that price as you pan and zoom. Picking snaps to the instrument tick when it is known. You can also type a signed price in **Exact price** and press Enter or **Pin price**. Exact entry supports up to nine decimal places. **Clear** removes this chart's pin. Minute CSV has no resting-depth evidence.

Play or step to see the bid and offer at the displayed event. The opening book seeds both quantities. An empty level in a valid book reads zero. A gap or missing initialization displays **unavailable** until the book recovers. You can change the pin during Play. Transport stays available while a background reader prepares its history from the same verified recording.

The pin shows the price and, where space permits, resting bid (**B**) and offer (**O**). A dash means unavailable. Open the pin for full values, then **Inspect price history** to see completed events in closing-record order. Each row gives the closing record's exchange time in the selected zone to nanosecond precision, bid and offer before and after the event, and total reported executions at the pin. A snapshot can have an unavailable exchange timestamp. A numerical delta appears only when both quantities are known. A decrease records a change in resting size. The separate execution total sums the published trades at the price, including multiple trades in one event.

The history keeps the newest 100 qualifying events since the range opened and shows how many older rows were omitted. Select a row to pause at its exact closing record. **Step event** advances to the next completed event, including another event at the same timestamp. Linked charts follow together and keep their own pin, timeframe and viewport. Saving preserves each pin and the verified replay position. Reopening rebuilds the history through that position. [Fixture and native checks](workspace-validation.md#selected-price-history)

## Replay groups

Configure each MBO chart's instrument and timeframe independently. Open the **replay target** beside the timeframe. Choose
**Create group** on an accepted chart, or select an existing group by name. Creation
pauses an active replay without resetting its position. A join adopts the group's exact
UTC selection and completed-event boundary; it never changes the chart's instrument.
An accepted join discards that chart's unfinished range pick. Rejected joins retain it.
For generated days, the generator version, instrument, seed and UTC date must match. A single day can join the same day from a longer recipe. A different seed or date has a different event stream.
For a resolved contract, both charts must match the verified recording revision
and contract. For a short outright symbol such as `ESZ6` whose only missing
detail is the contract year, **Create group** offers **Sync same recording**.
Confirm on the first chart, then select the group labeled **same recording** on
the second. The group checks the recording fingerprint, source instrument ID and
symbol. Both charts continue to show the unresolved year. Conflicting or
unreadable definitions prevent this option.
Identical bytes at different local paths are accepted. When preparing replay, the
group can use any current member's copy that verifies against the accepted revision.
Each chart and its studies receive the shared bars with that chart's own source filename.
CSV and incompatible inputs receive a reason when joining fails.
If saved groups have the same name, the membership selector and transport labels
add a numeric suffix to distinguish them. Saved names and memberships are preserved.

The named group shares Play, Pause, Stop, **Step event**, **Seek UTC**, range selection
and **Group Overview**. Enter an ISO UTC time inside the displayed half-open interval
(the exclusive end is also a valid seek destination). [UTC entry](research-workspace.md#entering-utc-times)
requires an exact multiple of 100 ns. The group rejects finer timestamps so the
seek cannot silently include or skip events at the boundary. Seek reconstructs off the UI
thread, retains the preceding coherent frame while preparing, and finishes paused.
An invalid UTC entry shows a prompt beneath the Seek controls. A rejected join
still shows its reason, and correcting the time clears only the Seek prompt.
Step publishes exactly one complete event, including quote-only and multi-record events.
Each chart receives candles and VWAP values for that event together. A book-only
update keeps the existing line. A new trade revises the forming candle and its
anchored value together, even when only volume changes. During Play the display
can skip intermediate frames while the worker applies every eligible update.
The same publication rules apply to independent replay. Each chart keeps its
own study settings. [VWAP calculation and anchors](indicators.md)
Equal-time events remain distinct. During a Step, including preparation from
Overview, the transport accepts one enabled follow-up command. That command runs after
all charts receive the completed event. Commands requested during a chart update
publish their results after every member has received that update. Accepting
Step during Play freezes the clock immediately, even while a subscriber is
handling the playing frame. At the exclusive end of playback, Seek
remains available and Step is disabled. A failed Seek retains that boundary until
a new preparation succeeds. If the reader fails during Play, the clock freezes
with the last completed event and the workspace saves that boundary.
Step is available only while the interval has another complete event. After the
final event, Play can resume from a paused clock and advance through the quiet
remainder of the interval. Stop displays the prepared opening state.
If a later Seek fails, Stop can still use that opening with the recording offline. Overview
shows historical data; replay shows only data through its completed event.
While any member is picking a range, every member can use **Group Overview** to
cancel the pick. Starting another group range action also cancels the previous
pick. If a chart requests a range while Stop is being
delivered, the group finishes publishing Stop, then enters Overview with that
chart ready for the first click. Both clicks use the initiating chart's bar boundaries.

**Leave group** prepares an independent paused replay at the captured position while
remaining members keep playing. If Stop or Seek supersedes Leave, the chart stays
in the group and its departure progress message clears. Replacing a grouped chart's input offers **Change
file/instrument and leave replay group**; only a successfully accepted replacement
leaves. Membership controls wait while that chart chooses or loads an input.
When the replacement succeeds, chart and study subscribers see the new instrument
and dataset together, including when the old group disappears from the selector.
Canceled or failed input reads retain membership. Panning, fitting, price
scaling, studies and footprint zoom remain local to each chart. A pending group
preparation must finish or be canceled with Overview before membership changes.

Groups belong to the workspace and survive content-tab/window transfers. Closing the
last member releases the worker and verified temporary snapshot. Each group has one
reader, book and clock; its timeframe aggregates are published together. A hidden
chart may miss paints, but it does not skip market events or drive another clock.
Workspace version 3 retains group IDs/names, member IDs, verified contract references,
selection, mode, complete cursor (including record ordering) and quiet-period clock.
An explicitly created same-recording group saves that choice and verifies each
member again on reopen. Older groups keep their resolved-contract requirement.
Each save samples a playing group once. Its descriptor and every live member's
recovery copy carry the same clock and completed event, including across windows.
If a member's recording is missing on reopen, its saved group and position remain
recoverable even after the last verified member closes. Restoring a group checks
each chart's current membership as it attaches, preserving choices made while
other members are reopening. Attached charts wait for the workspace to collect
the group's verified inputs before accepting transport or membership commands.
A chart waiting for saved membership cannot start an independent range pick.
It keeps its own saved replay setup until the group verifies its input and completed
boundary. If the group fails verification, a save preserves both the group's
descriptor and each member's recovery copy. Leaving a failed group can restore
the member's own verified position as an independent paused replay.
If the group and member share a rejected setup, Leave preserves it on the independent
chart. Seek, Play and Step require a verified active interval. Overview remains
available to discard a rejected interval and select a fresh range.
Each newly saved recovery copy identifies the group or independent chart it came
from. A conflicting membership ID leaves the chart in recovery. A returning member
with matching membership and verified input adopts its group's current range and
position, even if another group still uses its former range.
Older version-3 layouts can lack this membership evidence and can contain earlier
member samples from Play. When a member's copy disagrees with its referenced group
and matches another compatible group's mode, UTC range, exact cursor and clock,
the chart retains the conflicting setup for explicit recovery.
When the two saved setups differ, restore checks the member's mode, interval,
event and clock against its verified input before adopting the group's setup.
A restored group keeps its name and saved position available from the first
attachment. Uppercase and lowercase hexadecimal digits identify the same recording
digest. A chart whose input conflicts with its saved group shows the reason.
**Clear saved replay** discards that chart's saved replay and shows its verified
historical data, including candles from a CSV input. Selecting a fresh independent
range on an MBO chart also releases the saved reference and clears its warning.
An unreadable saved input, membership, replay position or group descriptor is isolated
from the window layout and other groups. Saving retains the unreadable JSON for
recovery. Clearing replay preserves a damaged input reference until a replacement
loads successfully. An unreadable input contract year is retained with the original
file reference. A damaged group collection also leaves independent charts usable.
Saving preserves the original collection while its memberships await recovery,
including when new groups are created. A group reference may omit its display symbol
when the recording revision, source instrument ID and full contract identity match.
Reopening verifies a chart's saved source instrument ID even if the symbol is absent.
If the membership ID is unreadable, empty, unknown, missing from a version-3
chart or incompatible with its verified input, the workspace keeps the chart's saved
setup and unmatched group descriptors for recovery. An explicit null membership
identifies an independent chart when it agrees with the saved recovery copy.
A chart with a missing or unreadable version-3 replay setup keeps its data hidden
until explicit recovery, including when its group and peers reopen successfully.
Layouts predating version 3 can omit both fields and reopen independently.
A group with a failed replay rejects joins until it recovers or returns to Overview.
The joining chart keeps its current group and cursor. If a saved Overview interval
is invalid, Group Overview discards it and clears the restore warning. Charts and studies receive their first
replay data after the saved boundary has been verified. A saved cursor ahead of its
clock produces a recovery error. The saved setup distinguishes an explicit null
cursor before the first event from a missing cursor field. A missing cursor or
mode, or an Overview with a saved cursor or clock, withholds historical data
until explicit recovery. Reopened replays start paused.

## Ownership, commands and close policy

A workspace window owns content tabs; a content tab owns its chart documents and
restricted Dock layout. Moving a tab between strips retains the tab itself.
Tiling a tab transfers its tree into the receiving tab. The grip moves one
document and reclaims only its vacated pane. All three keep the live charts with
stable identities, accepted source and contract, replay cursor, viewport, settings,
indicators and any pending imports. Native host controls may be rebuilt. Moving
never imports again, cancels work, disposes studies or emits a final chart close.
Window targeting comes from current workspace ownership, independently of a
transient chart surface. Indicator manager windows close on transfer and reopen
against the receiving host; as elsewhere, unapplied editor fields are discarded.

Selecting an empty tab clears the active chart. Activating a native window,
returning to a tab or moving it between windows keeps that tab's last focused
chart as the shortcut target. Selecting a chart in a group or focusing a chart
changes the target. Closing the focused chart transfers commands to a visible
chart if one remains. A chart's own Open/Fit/Indicators actions resolve that
document. File pickers use its current native window.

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
schema is **version 3**. Named snapshots live in `TauTick/layouts/`. The load
dialog lists stored names, including earlier named snapshots. An explicit
save updates the named snapshot and the active snapshot from the same capture.
Automatic close/exit saves update only the active snapshot and preserve its
stored workspace name. Save/load operations are coordinated across windows.
If another window requests **Exit application** during a load, the app waits
for the choice and any restore to finish. It saves the loaded arrangement on
success or the current arrangement after cancellation or failure, then exits.
A final save failure offers recovery in a surviving window. A title-bar close
applies only to the window where it was requested, including after a failed exit.
Choosing **Retry** resumes that exit. Successfully saving or loading a workspace
from the recovery window dismisses the recovery controls and keeps the workspace open.
This is local layout persistence, not continuous crash recovery or experiment storage.

Version 3 records the workspace name, stable window/tab/chart identities, each
window's ordered tabs and selection, the active window/chart, normal geometry and
maximized state, empty tabs, each tab's root/tab/split tree, proportions, focused
chart and chart input/settings state. Dock runtime objects and market data are
never serialized. Positions use desktop pixels and sizes describe the normal
client area in device-independent pixels (DIP). Named loads and restarts keep
that size within pixel rounding, including for detached windows. If the saved
monitor is missing or the window no longer fits, Desktop clamps the bounds to
an available work area. A maximized window keeps its normal bounds for Restore.
[Detached window checks](workspace-validation.md#detached-window-size-on-load-and-restart)

An empty chart group in the layout tree reopens with its own chooser. This
includes older tabs with two empty panes. Saving after a close records the
remaining layout, so reopening keeps the reclaimed space. The
optional `AutomaticTitle` flag distinguishes automatic titles from renames.
Earlier files lack that distinction. Only the exact legacy caption
`Workspace 1` is treated as automatic, even if a user once typed that same
name. Renaming a tab to `Workspace 1` now records the explicit choice.

Compatible version 1 files migrate on load: former workspace pages become content
tabs in the corresponding window, and separately floating chart layouts become
content tabs in ordinary windows. Chart identities, settings, references and
internal layouts are retained. A damaged version-1 chart input or contract year
stays available for recovery while the other charts migrate and reopen.
The source file is unchanged until save. Saves use
a same-directory temporary file and atomic replacement; the prior file becomes
`.backup`. Corrupt/unsupported layouts retain their source and produce a recoverable
explanation; a named load failure keeps the current arrangement.

Saved references contain the local path, byte length, SHA-256, selected symbol and instrument ID. Reopening verifies the input and restores the historical overview with the saved time and manual price ranges. The chart stores its MBO timeframe preference. Older charts default to M5. Layouts saved before manual price navigation use automatic price fitting. A missing or unreadable wheel setting defaults to **Zoom XY**. A saved time window can extend beyond coverage.

A saved window needs both UTC endpoints, must stay inside the UTC calendar
and must span at least one bar. An explicit start at tick zero is valid.
If the window is incomplete, unreadable or invalid, Desktop fits that chart
to the verified data and explains the recovery in **Chart status**.
Valid manual prices, the wheel setting and other charts keep their saved
state. Older charts without a saved window open fitted.

Replay selections and precise completed-event positions are saved, including the clock between events. Saved replays reopen paused. Overview shows a saved highlight without preparing playback. Play, Step and Seek verify its record numbers before using them. If the check fails, select the range again. Version 1 and 2 charts migrate as independent. Older CSV references retain their verified full contract year. A saved minute VWAP anchor migrates when its verified input matches and the timestamp is also a priced M5 candle start.
CSV verification and parsing share a private temporary snapshot on a worker.
For MBO, restore checks the identity, size and timestamps of each original and compares the verified revision with the saved one. A change or incomplete metadata triggers a [fresh hash](local-history.md#verification-and-recovery).
A missing or changed recording leaves the saved reference available for recovery.
For multiple recordings the input also stores every path, byte length and SHA-256
in UTC order. The outer digest covers the ordered daily digests and the length
is the total. An older reader cannot verify just the first file against that digest.
Restore rechecks every member and the selected contract before publishing any bars.
New multi-file references carry a `UsesSharedHistory` flag so only older
layouts need the [previous VWAP binding check](indicators.md).
A changed or missing day leaves the full saved reference available for recovery.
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
