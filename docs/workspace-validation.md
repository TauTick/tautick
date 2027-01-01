# Pointer zoom and panning

2026-12-31, TAU-73 working tree on `a0d979300ccf84555498dae965d8a33cdb952029`.
The SHA-256 of `git diff --binary HEAD -- src tests` for the first pass was
`522fa20f7fe31f13ee79d4d2fe6ff479b5a89df43e640dbf34267311cb174b2a`.
Ubuntu 24.04.5 x64, SDK 10.0.116, Debug, Avalonia 12.2.2 X11. Native checks
used a private 3000 × 2150 Xvfb display, Openbox, D-Bus and temporary profile.
AT-SPI identified controls. XTEST drove the keyboard and pointer. The following
observations include inspected captures at 100% and 200% application scaling.

- In Desktop at 100%, open a [generated day](workspace.md#generate-synthetic-data-offline)
  for 2028-03-30 UTC, seed 314, M1. From Fit, nine downward wheel steps at the
  plot center left 215 pixels of candles in a 1,106-pixel plot, with 446 and
  445 blank pixels on either side. The focused Desktop test uses a fractional
  delta for exactly five days and checks 40%, 20%, 40% with all 1,440 bars.
  One more step and a diagonal drag from empty space moved the day right.
  Switching to H4 kept that window and manual prices. The empty margin read
  **No published coverage · V unknown**. A click there supplied no range endpoint
  in the automated test.
- Set the H4 pane to **Scroll**. Split right and open the same day at M1.
  Choose **Load footprint detail**, Ctrl+wheel near noon, center prices on
  97.25 and stretch the price scale. At 11:59 the 2 bid and 20 ask at 97.25
  stayed under the crosshair through two wheel steps in and out. Pick 11:59
  through 12:00, step four events and choose **Zoom**. Reopening at 200%
  restored both viewports, the highlight and paused time of 11:59:25.
  One wheel step moved the H4 candles 101 pixels across a 1,010-pixel plot.
  The M1 wheel changed time only. Stepping to 11:59:32 changed the open
  footprint at 97.25 from 6 to 9 ask while the price grid held. A right-axis
  double-click reset prices with the time labels and selection still in place.
- In the [native chart fixture](chart-control.md#reproducible-checks), open
  `--footprints --trace-input` and inspect the row at 100 (3 bid, 2 ask).
  On F1, two cycles of three steps in and three out over the 09:31 candle
  kept both projected anchors within 0.000001 DIP in the input traces.
  The plot modes, Ctrl override, immediate axis changes, left/right time
  drags, price drag, blank-space pan, axis and plot double-clicks, Ctrl+0 and
  F3 flat candle behaved as [specified](chart-control.md#navigation-and-candle-inspection).
  Headless Skia frames of the same four cases at 900 × 940 DIP showed
  quarter-tick aligned labels from 96.50 through 105.50 around the 97–105
  candles, clear of the time ruler and a 120 DIP reserved study region.
- In [Research](research-workspace.md), load a synthetic ESZ2025 minute CSV
  covering 09:30–11:00 UTC on 2025-09-22. Its 83 candles and seven missing
  minutes stayed distinct after zooming, panning and scaling the axes.
  In paired replay, zoom and pan the upper chart and Ctrl+wheel the lower.
  Advancing from 09:31 to 09:32 kept the two time windows independent.
  The upper price grid held while the lower chart fitted the incoming prices.
  [Gallery checks](../samples/TauTick.UI.Gallery/VALIDATION.md#pointer-zoom-and-panning)
  cover the shared toolbar and docked charts.

On short panes a projected label inset could round to the outermost price
at decimal precision limits. The chart now checks the measured text bounds
before adding a level. The source and test diff SHA-256 after that change was
`a920f712610fbfc70a26ec530d4cd5ae0d539c8eaa0c7b2e219e40492754134a`.
A layout probe across 80 combinations of price range and pane height found
26 labels crossing the pane boundary before the change and none after it.
The fitted and zoomed Skia frames at both scales matched the first pass
byte for byte. On a private 3400 × 2400 display the native chart sequence
passed again at both scales. Reopening the same saved split, stepping replay,
resetting prices, fitting the left pane, using Research and exercising the
gallery also passed at 200%.

The final source and test diff SHA-256 for the narrow-pane and saved-window fixes was
`dd14f37a0d4d12b3d2b55fc3c2a2b1e1afc6d14ca706ad8ba71fe422eaa7b80e`.
Native checks ran at 100% and 200% on private 2400 × 1800 Xvfb displays.

- In Desktop, fit the same generated day in a 184 DIP pane with a 90 DIP plot.
  At the fourth downward wheel step over the midpoint, the ruler showed
  2028-03-29 11:07:00.4800000 UTC with the fraction on a third line.
  Reversing the wheel reproduced the third-step capture byte for byte.
  The chart also responded after eleven steps. Plot double-click and Ctrl+0
  both reproduced the fitted capture.
- In a copy of the version 3 workspace, remove only `TimeRange.StartUtcTicks`
  from the second pane and reopen. **Chart status** explained the invalid
  window. The day filled the plot before any input. The plot matched the
  result of Ctrl+0 and the two wheel choices survived saving. CSV tests
  checked both JSON paths, including an explicit start at tick zero.
- In the [unaligned chart fixture](chart-control.md#reproducible-checks),
  the 240, 184 and 164 DIP widths retained the full 09:30:15.0000001 UTC
  label after ruler and plot input followed by a double-click. Headless
  Skia also preserved the fraction at UTC+05:45 and in New York with EDT
  in the gutter. Wider fitted and zoomed Skia frames matched the prior pass.

For the wrapped price label fix, the source and test diff SHA-256 was
`3c08e1dd70ff7b7869317e3056b57aba7be233ba3549c7bb09033f887896bc2e`.
A probe across 3,806 layouts found 16 pairs of overlapping labels before
the fix and none after it. No retained labels crossed the pane edges or
moved off their price coordinates. The following checks ran at 100% and 200%.

- In the 480 × 142 DIP Skia fixture, set the price range from `decimal.MinValue`
  to five points above it. The composed frame showed a single four-line
  quarter-tick label centered on its grid line, with no candles in view.
  Sending the distant candles to the compositor had blanked the frame even
  though direct bitmap drawing showed the grid.
- Fit the same bars without a specified tick size. Apply 329 upward **Zoom XY**
  steps at (130, 34) DIP. One complete label remained at 57.98 DIP. In Desktop,
  a 142 DIP high generated chart and a synthetic CSV chart without a known
  tick size reproduced the two cases. Price-axis and plot double-clicks
  restored automatic prices. Ctrl+0 restored the generated day after zooming.
- All 28 fitted, zoomed and narrow Skia captures matched the previous pass.
  The native footprint runs at both scales and the split workspace, replay,
  Research and gallery checks at 200% matched the earlier captures byte for byte.

For the [VWAP drawing fix](indicators.md#extension-contracts-and-ownership),
the source and test diff SHA-256 was
`3edb85f9a8b2696e09a9425931e9fb4ac80885d4cafcdf4a6ae3aa12404e6598`.
Four of 146 composed Skia frames were blank before the fix and none after it.
At 100% and 200% the following checks passed.

- In Desktop, fit a 740 × 142 DIP chart of synthetic M5 bars at 09:30 and
  09:40 UTC. Apply 240 upward **Zoom XY** steps at (130, 85) DIP and
  reverse one step. At both zoom levels the pane with default VWAP matched
  the pane without studies pixel for pixel. Double-clicking the plot
  reproduced each fitted frame, including the two separate VWAP dots.
  A third pane restored the generated day with VWAP at the minimum decimal
  range above. Its grid and axes remained visible and **Fit** restored prices.
- In Skia, the segment from 110 to 95 crossed 100 at 09:31:10 even when
  both ends lay outside the plot. The line stopped before a missing minute
  and the isolated dot after it stayed visible. In the native footprint
  fixture, 240 steps over price 100 kept the wick, 3 bid and 2 ask aligned.
  In the [study demo](indicators.md#native-development-study), zooming past
  the orange marker kept the reserved region interactive. Plot double-click
  restored the marker at 7.

For repeated wheel zoom and reversal, the source and test diff SHA-256 was
`fddb0b10f841ccca12cbb0180c9c8a1192b82610229b98ec7930f03e596e23ba`.
The following headless Skia and native Linux checks ran at 100% and 200%.

- Fit the same generated M1 day with footprint detail in a 1054 × 566 DIP
  Desktop chart. Wheel up at (107, 192) over the 02:19 candle. Previously the
  97.00 row moved down 25 DIP after 180 steps and 155 DIP after 190, then
  left the plot. The 11 bid and 0 ask now stayed centered at 192 DIP through
  step 200. All eight captured steps from 50 through 200 matched between
  Desktop and Skia at each scale.
- In the native chart fixture with a 966 × 500 DIP plot, wheel up 340 times
  on the price axis. The first downward step widened the price span from
  `4E-26` to `6E-26`. After 50 steps the span was `4.9202E-22` and the
  picture still matched the minimum view. After 335 steps the span was
  about 18.14 and the candles and grid were visible in full. Time held
  throughout. At (304, 127) in the plot, 25 reverse steps widened both
  scales. Moving to the price axis for 25 more widened only prices.
- A disposable fixture used 100 ns bars in the same control. With one bar,
  the ruler widened from one UTC tick to two on the first downward step,
  reached 20,501 ticks after 50 and returned to one on zooming in. With
  three bars spanning 3 × 10¹⁸ ticks, the pointed instant and price 100 at
  (336, 332) stayed within half a UTC tick and one display pixel through
  200 steps. The time span at that point was 438 ticks.
- Repeating the 329-step test above kept one complete label at 45.44 DIP
  with the more precise anchor. The 3,806 layouts still had no overlapping
  or clipped labels. The VWAP and plain charts matched at steps 190 and 240
  and on the first reverse step.

For fractional display scaling and **Scroll**, the source and test diff
SHA-256 was
`90fc607cbca47b38deeaf707b21ebc6a08e13938c6d086a4efc735f09af235cc`.
The checks used 100%, 150% and 200% scaling. Positions in this set are
physical pixels from the top left of the chart.

- At 150%, fit a 1581 × 799 chart with a 1440 × 700 plot. Apply 200 upward
  **Zoom XY** steps at (741, 662) in the native footprint fixture and
  at (453, 515) in the candle fixture. The 100.00 row with 3 bid and 2 ask
  and the 09:31 close at 99 stayed on the crosshair. Previously they moved
  172 and 153 pixels respectively after 180 steps.
- Repeat with the three 100 ns bars in a 1587 × 799 chart at (503, 466).
  After 180 steps the pointed instant was a third of a UTC tick from the
  pointer, down from 1,037 ticks. At 200 steps the instant and price 100
  were on the crosshair, with 438 ticks visible. Moving the chart origin
  500 pixels right or down in separate narrow and full-width cases kept
  the target time and price in place too.
- Across all three scales, 48 pairs of native Linux and headless Skia
  captures matched pixel for pixel. All 1,800 upward steps held time to
  within half a UTC tick. At 200% near the end of the 100 ns run, a third
  of a tick occupied 1.22 pixels.
- With **Scroll** and a one-tick view, ten downward steps moved forward
  one tick and twenty upward steps moved back two. The price range stayed
  at 99–101 and the empty views showed no candles. In the five-minute view
  each step moved 30 seconds. In a 20-tick view, 80 wheel deltas of −0.125
  moved forward 20 ticks, the same as one delta of −10. Reversing the
  inputs returned to the starting window.

## Pointer zoom with chart and tab docking

2026-12-31, TAU-73 with TAU-65 at `ced3617`. The SHA-256 of
`git diff --binary ced3617 -- src tests` was
`5a009d1d1fe04c95688049289dd1c56bad8eba30d9ea00dd42ac1c7a83b94067`. Debug checks
used Windows build 26300 with SDK 10.0.302 and the Ubuntu setup above.
All inputs were synthetic. Native observations used keyboard and pointer
input with inspected captures in disposable profiles.

Five Charting cases initially failed on Windows. The compact pane held two
valid labels in two cases. The tests now check each label and its separation
from its neighbor. Two narrow rulers retained the original line height after
resizing text. The decimal-limit grid lost its only wrapped label. After the
[layout changes](chart-control.md#drawing-and-coordinate-decisions), the
Windows suites passed 121 Charting, 649 Desktop and 49 UI tests. Linux
passed 121 Charting, 146 focused Desktop and 49 UI tests. On each system,
3,806 layouts showed no clipped, overlapping or misaligned price labels.
Inspected Skia frames retained all seven fractional digits in the narrow
ruler and a complete aligned label in the 480 × 142 DIP decimal-limit case.

At 100% on Windows:

- Zooming out nine wheel units at the midpoint left about 186 pixels of
  candles in a 960-pixel plot, with about 40% blank on each side. Another
  unit and a diagonal drag moved the day off-center. Switching to H4 kept
  the window. Selecting a range ignored a blank click and then accepted
  the 12:00 and 16:00 bars.
- On the paused split, **Scroll** moved H4 while **Zoom** changed only M1
  time. Stepping from 11:59:25 to 11:59:32 took the ask at 97.25 from 6 to
  9 without moving the grid. Dragging M1 by its grip to the left of H4,
  reversing the wheel in both panes and restarting preserved their wheel
  choices, selection, cursor and manual prices. Double-clicking the M1
  price scale kept its time window. **Fit** affected only H4.
- The native chart fixture showed 3 bid and 2 ask at 100 on zoom.
  Reversal restored the candle view within one UTC tick of the original
  time window. Cases responded to both axes, drags in both directions
  and plot reset. At 164 and 184 DIP the unaligned ruler retained
  09:30:15.0000001 UTC. The one-tick view widened to two ticks and back.
  Four 50-unit inputs over the three 100 ns bars left 437 ticks visible.
  One reverse step widened that to 524. Price 100 and the pointed time
  stayed within one pixel and half a UTC tick respectively.
- Research kept the empty margin unpriced. The unpriced upper replay chart
  accepted time zoom. After panning and advancing to 09:32, its manual
  grid held while the lower chart refitted. In a copy of the development
  study host, a test picker supplied five CSV bars with a gap. The reserved
  study region accepted a click after zooming past the marker. Plot
  double-click restored the marker at 7 and the two separate VWAP segments.

Linux X11 rechecks covered the 184 DIP generated-day pane and native
chart fixture at 100% and 200%, plus split replay, Research and the
gallery at 100%. This Windows session reported 100% even with an
application scale override. The follow-up below used Windows display scaling.

## Compact price labels and fractional scaling

2027-01-01, TAU-73 with TAU-65. After the compact layout fix, the SHA-256
of `git diff --binary ced3617 -- src tests` was
`ee07fbd198a7b012bbf66b77cdf7bbde17f31dc3ba5ac8606a59c7b883731490`.
On the Debug setups above, Windows passed 124 Charting, 649 Desktop and
49 UI tests. Linux passed 124 Charting, 146 focused Desktop and 49 UI
tests. Neither run skipped any cases. The Windows numeric, anchor and
layout probe passed 42,726 checks. The Linux sweep of 3,806 layouts found
no clipping, overlap or misplaced prices.

Two short plots previously lost every price label and horizontal grid line
when the wrapped text was taller than the plot. With the [smaller text
retry](chart-control.md#drawing-and-coordinate-decisions), inspected Skia
frames and native captures showed a complete label and matching grid line
clear of the time ruler in both cases. Native checks ran at 100% and 150%
on Windows and Linux X11, using temporary profiles and synthetic data.

- In a 480 × 112 DIP chart without a known tick size, zoom in 230 individual
  steps at (130, 34) DIP over the four candle cases.
- In a 480 × 125 DIP chart with a quarter-point tick, restore manual prices
  from `decimal.MinValue + 3` through `decimal.MinValue + 7`. The middle
  label ended in 330.00. At 150% the window height rounded to the nearest
  physical pixel on each platform.

At 150% on Windows, the native test window reported 144 DPI and Avalonia
reported a render scale of 1.5. Desktop, Research and the gallery used
the application assemblies in disposable hosts. Inspected captures and
event traces covered direct pointer and keyboard input. For precise
sequences, the fixtures sent individual `WM_MOUSEWHEEL` messages through
their own Win32 window procedures. For Ctrl+wheel, the fixture sent the
messages while Ctrl was held during a keyboard shortcut.

- In **Zoom XY**, **Zoom** and **Scroll**, the chart received Control on
  all six wheel events. Each up/down pair took the view from 300 seconds
  to 250 and back, keeping prices at 97–105.
- Over 200 upward steps and 30 reverse steps, 09:31:30 and price 99 stayed
  within one pixel of (453, 515) in physical pixels. The first reverse step
  widened both axes. Another 200 steps kept price 100 over the footprint
  with 3 bid and 2 ask. With the three 100 ns bars, the wide view and the
  narrow view shifted right by 500 pixels both ended at 438 ticks after
  200 steps. The pointed bar and price stayed within one physical pixel.
- In **Scroll**, ten down and twenty up moved a one-tick view forward one
  tick and back two. In a 20-tick view, 80 deltas of −0.125 moved forward
  20 ticks. Reversing the inputs restored the original window.
- On the generated M1 day above, 200 upward steps narrowed the view to
  one minute. Inspection kept the 02:19 candle and showed 11 bid and
  0 ask at 97.00. The first reverse step widened the view to 72 seconds.
  After 30 reverse steps the candle still read 42 volume.
- On the paused split, **Scroll** from an empty margin moved H4 only.
  **Zoom** changed M1 time only. After scaling prices, stepping to
  11:59:32 took the ask at 97.25 from 6 to 9. Both panes retained their
  modes, time windows and manual prices across restart. In Research,
  zooming out and back over the minute CSV restored the view with 83
  priced and seven missing intervals. See also the [gallery checks](../samples/TauTick.UI.Gallery/VALIDATION.md#pointer-zoom-and-panning).

## Fitted charts spanning one price tick

2027-01-01, TAU-73 with TAU-65. The SHA-256 of
`git diff --binary ced3617 -- src tests` was
`7fa34086083918071cf1249d0c71e32a7157f7cd2663fbdff94797b15e19e899`.
The 480 × 160 DIP regression test initially found no labels on Windows
because the normal text inset excluded both ticks. After recalculating
the levels with the smaller font, the Skia test found both labels and
sampled their grid lines outside the candle body on Fit and manual restore.

On Windows at 96 and 144 DPI and Linux X11 at 100% and 150%, inspected
native captures of two M1 candles showed 100.00 and 100.25 with matching
horizontal lines clear of the time ruler. Restoring 100.05–100.20 left
the price axis empty as expected for a 0.25 tick. Restoring 100.00–100.25
brought back both labels and lines. The two wrapped-label cases above also
kept a price and grid line at both scales.

The Debug build passed on both platforms. Windows passed 125 Charting,
649 Desktop and 49 UI tests. Linux passed 125 Charting, 146 focused Desktop
and 49 UI tests. Neither run skipped any cases. The layout sweep on each
platform found no overlaps, clipping or misplaced prices in 3,806 layouts.

# Chart and tab docking

2026-12-30, TAU-65 working tree on `7a48910fe9f1afe9413837d5a58aacda598f6d93`.
Ubuntu 24.04.5 x64, SDK 10.0.116, Debug, Avalonia 12.2.2, Dock 12.2.0.
Desktop assembly SHA-256
`3b2676b65a9bfe983baaf4ee397003e60316687243a35d4aca3d7fedf1370dcd`.
Used disposable version 3 workspaces, blank charts and the
[ESZ2023 M1 fixture](../tests/TauTick.Desktop.Tests/Fixtures/replay-price-history.mbo.dbn.zst).
Each native run used a private 2700 × 1800 Xvfb display, Openbox, D-Bus
and temporary profile, with PID-scoped AT-SPI, X11 pointer and keyboard
input and inspected captures.

Linux [docking walkthrough](workspace.md#dock-a-chart-or-tab) at 100%:

1. Detach the right chart of split A and bring it back by its grip.
   The remaining chart expanded to 1050 DIP, then the two panes occupied
   524 and 525 DIP with a 1 DIP divider. Release A on inactive B and
   choose **Bottom**. Ctrl+I opened Indicators. Drag B outside and back
   to the original **+**. The returned tab contained the same three chart
   IDs. The other windows retained usable empty tabs.
2. With eight fresh pairs of split A and single-chart B, try all four
   choices in one window and again across windows. Both headers remained
   until a choice. Escape restored the two source panes. Each confirmed
   split placed both A charts together on the previewed side. Exit saved
   four tabs in one window and five in the other, including an unrelated
   chart. Restart restored the arrangement with 25 charts.
3. Exercise wheel zoom, plot and axis drags and **Fit**. A divider drag
   starting 2 DIP beside the line moved it 65 DIP. Cancel a grip drag
   with Escape, fill a chooser, group into a chart and insert a separate
   tab. Drag A past B’s header to the top of B’s right pane. Release
   split only that pane. Save **Docked**, close one chart, load and
   restart. The three chart rectangles matched the original drop.

At 200% in Dark, a 560 × 490 DIP window with nine tabs kept the arrows,
append line, **+**, grip and close control visible. Dropping a chart on
**+** made it the tenth tab. The reserved header area moved the window.
The [gallery record](../samples/TauTick.UI.Gallery/VALIDATION.md#chart-grip-and-tab-drop-feedback)
covers the shared controls and live reload.

Inspected headless Skia renders at 560 × 500 and 1200 × 740 showed the
highlight, right-side preview and resulting split beside a deliberate empty
pane. The narrow blank toolbar now uses a shorter prompt and reserves
full-size grip and close targets. [Desktop tests](../tests/TauTick.Desktop.Tests/DockingTests.cs)
compare the preview with the final pane bounds and cover overlapping detached
windows, capture loss, invalid drops, repeated transfers during an import,
shortcut ownership and a paused group with VWAP and a manual price range
after disk restore. [Shared tests](../tests/TauTick.UI.Tests/DockingPresentationTests.cs)
check the two strip targets and compact sizing.

### Restored windows and mixed input

2026-12-30, same base, fixtures and isolated Linux setup at 100%. Corrected
Desktop assembly SHA-256
`989e51ff582fffe0aae7db0a77257b04aa5476bbed55e5b4bb774743fa0dbbb7`.
All 11 new Desktop cases reproduced failures before the corrections. The
corrected build passed all 539 Desktop and 47 shared UI tests.

1. Restore three windows, the last two at identical bounds. Before activating
   either destination, drag a chart from the first to the visible third.
   The covered second window previously received the chart. With native
   stacking order, the third showed the preview and saved both charts as
   a group. The second stayed empty on startup and after loading a named
   workspace.
2. Drag split A via inactive B to its right edge. Shift+Tab moved focus to
   Menu and previously defeated Escape. Escape now cleared the preview before
   release. The saved workspace kept both tabs and their original selections.
3. Repeat with a grip and press Tab eight times while holding. Focus used
   to select B’s toolbar. The preview now leaves the active chart alone.
   In one window and across windows, cancellation preserved the saved tree,
   pane proportions and focus. Ctrl+I opened Indicators for the original
   chart. Automated cases also forced capture loss and invalid drops.
4. Open **Tile tab**, Tab to **Left**, point at **Right**, then move off the
   buttons. Enter previously applied **Left**. It now placed both A charts
   on the previewed right side. Focusing **Cancel** cleared the preview and
   Enter kept both layouts. The eight same-window and cross-window choices
   again saved the expected side, tab IDs and all 25 unique chart IDs.

### Inactive sources, small panes and keyboard activation

2026-12-30, same base, fixtures and isolated Linux setup at 100%. Desktop
assembly SHA-256
`230861f0dc6f03dd2d13e7292ace50c56c557a1cc9ae5535f1a944a1f09f6229`.
Inspected native captures and compared saved chart IDs and layout trees.
All 553 Desktop tests passed, including 14 new cases.

1. Select B, then drag inactive split A down 10 DIP within its own header
   before continuing to B’s top edge. A used to replace B during the drag,
   preventing the split. The corrected preview and result matched the
   direct path to the same point pixel for pixel. B kept all three charts.
2. Nest three top splits in a 490 DIP window. The top pane was 55 DIP
   high. The layout target used to cover its entire top drop zone.
   At 16 DIP the corrected preview covered half the layout. At 17 DIP
   it covered only the top half of that pane. Releasing there saved four
   nested splits and five unique charts. Inspected the same transition
   in headless Skia at widths of 560 and 900 DIP.
3. Split a 55 DIP row or column on each outside edge. Each drop divided
   just that pane. The two 27 DIP columns clipped toolbar controls.
   Widening their parent restored both close buttons. Moving the inner
   divider then changed the widths from 169 and 169 to 208 and 130 DIP
   while the neighboring column stayed at 510 DIP. A first adjustment
   let the edge reach the midpoint of a 28 DIP row. Reducing the outer
   target on small panes restored grouping at the midpoint.
4. Drag a grip or whole tab from A via B to the right edge. Press Tab
   twice to focus B’s header, then Enter or Space. Enter used to change
   the active chart even after Escape. The corrected drag left the saved
   selection and Ctrl+I target intact on Escape and invalid release.
   Across windows, the destination preview and the focused source header
   both left their original selections intact. Automated cases also forced
   capture loss. Outside a drag both keys switched tabs normally.

### Cancelling with a key held or a menu focused

2026-12-30, same base, fixtures and isolated Linux setup at 100%. Desktop
assembly SHA-256
`8c220468d4d9493afccf89f6d48524ae4c08763c64a3465621daa612841459de`.
All 561 Desktop tests passed, including 14 for header activation and
popups during capture. At 560 and 900 DIP, inspected headless Skia
renders showed the same two panes immediately after Escape and after
the final release. The two images at each width were byte-identical.

1. With the right pane of A active, drag its other chart or the whole tab
   over inactive B and on to the right edge. Tab twice to a header, hold
   Space, press Escape, then release Space and the pointer. Previously
   Space release selected B and redirected Ctrl+I. With the correction,
   the quick sequences (173 and 180 ms), longer holds and invalid drops
   preserved A’s active pane. Automated checks also covered key repeat
   and lost pointer capture.
2. Repeat with Enter on **+**, Shift+F10 or the Menu key on the header.
   A popup used to consume Escape and leave the drop active. Inspected
   captures now showed the preview with no popup, then the original
   layout after one Escape. Also tried Shift+Tab to Menu followed by
   Enter or Down, and Alt+M. Fresh key presses opened the menus normally
   after cancellation.
3. Across two windows, focus another header or **+** in the source while
   previewing B in the destination. Both windows kept their selected tabs.
   In 40 single-window and cross-window trials the saved pane trees, chart
   IDs and active chart matched the starting workspace. Ctrl+I opened
   Indicators for the original chart after each cancellation. Dropping
   a chart on **+** still appended a tab. Enter in **Tile tab** applied
   the previewed right split.

### Keyboard focus in the tiling selector

2026-12-30, same base, fixtures and isolated Linux setup at 100%. Desktop
assembly SHA-256
`12edd9815c09b4128f37a74849450cec0379f48fd2ff4a216ed877b96fea5fbf`.
All 567 Desktop tests passed, including six new cases for held keys and
focus during a pending choice.

1. Drag split A to B’s header and hold Enter or Space through the drop.
   Across windows, repeating Enter or releasing Space previously tiled A
   above B. In the corrected build the selector stayed open in one and two
   windows. Escape preserved the original pane trees, selected tabs, active
   window and Ctrl+I target. A fresh key press applied the previewed **Left**
   split. Switching windows before releasing Enter dismissed the selector.
   After reopening it, the first Enter worked.
2. With the selector open, Alt used to let focus escape to a header.
   Alt+M followed by A could even add a chart behind the selector. On the
   corrected build the menu stayed closed and the chart count stayed the
   same. Ctrl+I and Ctrl+O left the selector open. After tapping Alt,
   three Tabs focused **Right** and previewed the right half of B. Escape
   kept A and B intact. Enter in one window and Space across windows
   applied that split when used instead of Escape. Menus and Ctrl+I worked
   after dismissal and after a choice.
3. Inspected native captures and headless Skia renders at 560 and 900 DIP.
   The keyboard focus outline matched the preview. At 560 DIP, Tab cycled
   from **Bottom** back to **Top**. Repeated all four pointer choices in
   one window and across windows. The saved trees placed A’s pair on the
   chosen side and retained all 25 unique chart IDs after restart.

### Holding a key from the first press or switching windows

2026-12-30, same base, fixtures and isolated Linux setup at 100%. Desktop
assembly SHA-256
`1930dc14ced2db938e652e69fb8fb35e521d78682d3df93bbdbea12ac0c719d0`.
All 579 Desktop and 48 shared UI tests passed, including capture loss
before and after the movement threshold.

1. Press split A’s header, move 3 px and hold Enter or Space. Continue
   over B’s header and release the pointer before the key repeats. Try
   this in one window and across windows. Also drag to B in another
   window and press Alt+Tab before holding the key and dropping. All
   six cases previously tiled A above B without a choice. On the corrected
   build the selector stayed open through repeat and release. A fresh
   press could choose **Left** and a click could choose **Right**.
2. With the receiving window originally on C, cancel the selector or
   press Escape during capture after switching windows. Also release on
   an invalid target. The original workspace window regained focus.
   The saved selections, pane trees and chart IDs matched the starting
   state. Ctrl+I opened Indicators for the right chart in A.
3. Directly dock A on the left of B and release the key in B’s window.
   Ctrl+I followed the moved chart. Back in the first window, a fresh
   key press selected another tab. An ordinary click with 3 px of movement
   still selected its tab in Desktop and the
   [native gallery](../samples/TauTick.UI.Gallery/VALIDATION.md#tab-presses-before-the-drag-threshold).

### Keys held before the pointer press

2026-12-30, same base, fixtures and isolated Linux setup at 100%. Desktop
assembly SHA-256
`fed60fa446d660931765e22563c093076c9a823827dd2109c7743b27161a23dc`.
All 589 Desktop tests passed, including 10 new cases.

1. Focus split A’s header. Hold Enter or Space for 60 ms before pressing
   the mouse button. Drag to inactive B’s header and release within 300 ms
   of key-down. Keep holding the key until it repeats, then release it.
   In one window and across windows, the previous build saved A above B
   in all four cases. On the corrected build the selector stayed open.
   Controls with no key held or a key pressed just after mouse-down also
   kept the selector open.
2. Start the key in another workspace window on C, then press A and drop
   on B. Also try switching windows while dragging. Escape and **Cancel**
   restored the original selections, pane trees and Ctrl+I target. When
   the only window was minimized before key release, the first fresh key
   worked after restoring it and opening the selector. Releasing either
   key 0, 10 or 50 ms after a cross-window drop also left the choice open.
3. Inspected the **Left** preview with keyboard focus and the **Right**
   preview under the pointer. A fresh key press or click placed A’s two
   charts on the previewed side. In an 850 DIP window, the width of
   the placed pair matched the preview within 1 DIP. The saved workspace
   kept B’s name, each chart ID appeared once and Ctrl+I followed A’s
   active chart. After a direct edge drop, a fresh key could still
   select a tab back in the source window.
4. In headless Skia, start holding Enter before the pointer press.
   At 560 DIP, the focus outline matched the preview on **Right** and
   after Tab wrapped to **Top**. Escape restored A’s split. At 900 DIP,
   a fresh Enter on **Right** placed both charts in the right half of B.

### Keys pressed or released in a menu

2026-12-30, same base, fixtures and isolated Linux setup at 100%. Desktop
assembly SHA-256
`ca5a02a5ae9a33a0e0836b32bebed044e27cd285e6c568d69cd08fcdd814f694`.
All eight new Desktop cases failed against the previous assembly. All
597 Desktop tests passed after the correction. Repeated the following
checks with split A and inactive B in one window and across windows.

1. Click **+**, highlight **New Tab** and hold Enter to create it. Quickly
   drag A onto B’s header. Previously, Enter repeat tiled A above B.
   At the default 660 ms repeat delay the corrected build kept **Tile tab**
   open through repeat and release. With a 1600 ms delay on the private
   display, compared holding Enter with releasing it before the drag.
   Escape restored the selected empty tab and the original pane trees
   in both cases.
2. Focus **+**, press Enter to open it and release Enter in the menu.
   Dismiss it, then drag A to B. The first new Enter used to be ignored.
   It now activated **Cancel** or placed the pair on the previewed **Left**
   side, just as when opening the menu by pointer or skipping it. Inspected
   captures and verified the saved split and unique chart IDs.
3. Hold Space in the menu and dismiss it before dragging. Also try
   pressing Space on a header and releasing it in the menu. The held
   key left the selector open and a fresh Space activated **Cancel**.
   Ordinary keyboard activation of **+** with Space and Enter still worked.
   Saved selections and the Ctrl+I target matched the original workspace
   after cancellation.

### Keys held when closing a dialog

2026-12-31, same base, fixtures and isolated Linux setup at 100%. Desktop
assembly SHA-256
`de966d1971404c950f46cd2991c5ba6c0f43c1b551837655dab6edca555a07e8`.
Repeated both checks with split A and inactive B in one window and
across windows. Compared holding the key with releasing it before the drag.

1. Open **Save workspace**, type a name and hold Enter to save. Quickly
   drag A onto the middle of B’s header before the first repeat at 660 ms.
   The previous build tiled A above B on repeat and persisted the merge
   on exit. On the corrected build, the named save retained the original
   layout and **Tile tab** stayed open through repeat and release.
2. Hold Space in the name field, click **Cancel** and drag A onto B as
   above. Previously, releasing Space accepted **Top**. The selector
   stayed open on the corrected build and no named file was created.
   In both checks Escape restored the original selections and Ctrl+I
   target. The workspace saved on exit retained both pane trees and
   every chart ID.
3. Switch to another application with Space still down in the name
   field, then repeat the switch just after clicking **Cancel**. Release
   Space there and return to Desktop. Finish dismissing the dialog if
   needed and drag A onto B. After Tab moved focus to **Left**, the first
   new Space placed A on that side. A pointer click on **Right** after
   the original held-key check also worked. The inspected previews and
   final dividers agreed within one pixel.

### Docking with the pointer held still

2026-12-31, same base, fixtures and isolated Linux setup at 100%. Desktop
assembly SHA-256
`93d8a9cc049e270f383849e0c8fe577a3ea8a44a6e0128360110bc0898787c87`.
Compared native captures, AT-SPI bounds and saved layouts with the pointer
held still and after a one-pixel move. Inspected Skia frames as well.

1. In a 625 DIP window with tabs A through J, drag split A to the
   insertion line between B and C. Press Tab eight times without moving
   the pointer. The strip scrolled 213 DIP. Previously the line stayed
   visible even though release opened **Tile tab** on E. Now E lights up
   and its chart appears before release. Escape dismissed the selector
   with all 15 charts and the original selection intact. Scrolling back
   with Shift+Tab restored the line and release put A between B and C.
2. Start on B’s header instead. After the same scroll, the line appeared
   between D and E. Release moved A there. Dragging one chart by its grip
   put only that chart in a new tab there. With either drag, continued
   movement from E’s highlighted header to its left edge docked directly
   in E. Escape during the drag restored the original workspace.
3. Give A and B two side-by-side panes each in an 850 DIP workspace.
   Save it, then drag A to 6 DIP below B’s top edge over its left pane.
   After four seconds the confirmation disappeared and the layout moved
   up 23 DIP. Previously the preview stayed full width. It now changes
   from 850 × 309 to 425 × 320 pixels. Release placed A above just the
   left pane, within one pixel of the preview. Repeated with a chart grip
   and across windows. Each move selected B and the moved chart. Escape
   preserved the original selections. Checked the unchanged named save,
   the pane trees saved on exit and one occurrence of each chart ID.

### Docking with Save workspace or Indicators open

2026-12-31, same base, fixtures and isolated Linux setup at 100%. Desktop
assembly SHA-256
`89a33332abfc1018bc27bc39390b6e71369874230e6db9d054c1a45dc76c2416`.
Used native input, AT-SPI and inspected captures. Compared the saved
pane trees, chart IDs, selections and **Ctrl+I** targets.

1. Put split A in one window and B and C in another. Open **Save
   workspace** on B. Drag a chart from A onto the name field, then try
   A’s header on B’s header and press Enter. Previously the first drop
   grouped the chart behind the dialog and the second opened a hidden
   selector that accepted **Top**. Both now cancel without a preview or
   selector. Drops on the exposed layout and C’s header also cancelled.
   **Ctrl+I** still opened the original chart’s indicators after each
   attempt. Dismiss the dialog and repeat the header drop to see the
   choices again.
2. Position **Indicators** over B but leave its header visible. Releasing
   on the header with the choices covered and pressing Enter left A and B
   intact. Moving the window aside made the selector usable. In Skia the
   expected and rendered selector rectangles matched at 214 × 155 pixels.
   An uncovered left edge accepted A’s split. Releasing a grip over
   **Indicators** outside the workspace created no new window.
3. In one window, put **Indicators** beside split A and inactive B. Drag
   A over B’s header and on to its right edge. Hold the pointer down,
   switch to **Indicators** with Alt+Tab, press Escape once and release.
   Previously release still docked A. The preview now clears on Escape,
   A’s original pair reappears and **Ctrl+I** targets the same chart.
   Repeated with a chart grip. Both runs preserved the three chart IDs,
   the original split and both tabs.

These Linux runs preceded the combined Windows and Linux checks below.

### Docking with appearance and display time zone

2026-12-31, TAU-65 `a1889db4e1714e664a4b915ab0f45bffc0a8e870` combined
with main `a0d979300ccf84555498dae965d8a33cdb952029`. Tested Git tree
`7857ffc457fddf4ca94870834e57e92cff71ed3c` before adding the verification
records. The exported sources matched all 447 tracked files. Debug,
Avalonia 12.2.2, Dock 12.2.0. Locked restore and solution build passed on
both systems with zero warnings or errors. No tests failed or skipped.

| Environment | Passed with `dotnet test --no-build --no-restore` |
| --- | --- |
| Windows 11 Pro x64, build 26300, SDK 10.0.302 | 645 Desktop, 49 shared UI, 80 Charting |
| Ubuntu 22.04.5 x64 on WSL2, SDK 10.0.114 | 645 Desktop, 49 shared UI |

**Windows Desktop.** Used the owner's explicitly authorized session with
disposable app storage, process-scoped UI Automation, native mouse and key
input, and inspected client captures. Ran each scenario on a secondary
display at 100% and 125% (96 and 120 DPI). Restored the original scale,
pointer and focus. Started with synthetic ESZ2023, split A (M1 and M5),
single B (M1), VWAP on M1 and a shared replay paused at record 22.

1. Released A on B's header, then chose each of the four sides by pointer.
   Repeated between windows with another split and single chart, using
   Enter to confirm. Inspected the selector, preview and resulting splits.
   The preview edge was within one physical pixel of the pane edge at
   100% and two at 125%. Each destination kept its identity and acquired
   the original split on the chosen side.
2. Hovered over inactive tabs, grouped a chart in the center, filled an
   empty pane and checked the vacated tab's full-width chooser. Inserted
   a chart between headers. Dropped directly on a layout edge and moved
   a group above just the right pane of a split. With two target windows
   at identical bounds only the front one received the chart.
3. Selected Dark and UTC+05:45. Detached M5, checked local space recovery,
   returned it to the right edge, resized the divider and verified **Ctrl+I**
   targeted M5. Detached the whole split and returned it to **+**. Each
   vacated window offered a chooser. Tiled below B, saved, closed a chart,
   loaded the named workspace and restarted. The layout, palette and
   offset persisted. The paused clock showed 17:45:03.0000001 with bid
   8 at 98 and ask 7 at 101.
4. Cancelled with Escape after focus moved to the menu or **Indicators**.
   Tried Cancel, outside dismissal, **Ctrl+I** during the choice and held
   Enter or Space through a drag, New Tab or Save. No unintended tiling
   occurred. Drops on a modal owner, Save dialog or Indicators were
   rejected. Checked the restored selections and original pane trees.
5. Held the pointer still while scrolling a 12-tab strip with Tab and
   while a save message expired. The marker moved with the headers and
   the preview changed from the layout to the pane. Checked reorder,
   append and the timed drop. Also exercised the wheel, plot, price and
   time axis drags, **Ctrl+0**, **Ctrl+O** and window movement.

Compared saved chart IDs with the starting set and the leaves in each
tab. Every ID appeared once. Inputs, timeframes, settings, pins, replay
group and cursor matched. Viewports survived the moves. The separate Fit
check cleared B's manual price range and retained A's ranges. Early
automation runs missed the inserted header and custom chart surface.
Repeating with positions from the adjacent controls passed at both scales.

**Linux Desktop.** Used private Xvfb at 100%, Openbox, D-Bus and a
temporary profile with AT-SPI and native input. With the three ESZ2023
charts paused at record 5, selected Dark and UTC+05:45, previewed Right,
cancelled, then tiled below B. Inspected the selector, result and restart.
All three charts returned with the same replay state and the clock at
17:45:01.0000001. Separately inspected headless Skia renders of the
preview and result at 560 DIP in Light and the result at 1120 DIP in Dark.

Windows interaction pending: no — both Desktop and the
[native gallery](../samples/TauTick.UI.Gallery/VALIDATION.md#chart-grip-with-a-fractional-hour-clock)
passed at both scales. These checks cover docking with regular charts.
They do not establish physical mixed-DPI transitions, Wayland behavior
or GPU performance.

# Chart and replay display time zone

2026-12-30, TAU-70 working tree on `7a48910fe9f1afe9413837d5a58aacda598f6d93`.
Ubuntu 24.04.5 x64, SDK 10.0.116, Debug, Avalonia 12.2.2 X11. Native input
used a private 2800 × 2100 Xvfb display, Openbox, D-Bus and temporary profile.
AT-SPI identified controls. XTEST drove the pointer and keyboard. The checks
below used the [ESZ2023 fixture](../tests/TauTick.Desktop.Tests/Fixtures/replay-price-history.mbo.dbn.zst)
and inspected native captures.

- In Desktop at 100%, open the November 14, 2023 M1 chart and switch the
  [display time zone](workspace.md#display-time-zone) from UTC to New York.
  The 12:00 candle read 07:00 EST. Pin 99 and step into that candle.
  At record 5, switching to UTC+05:45 preserved the book, with 8 bid at
  100, 9 offered at 101 and 12 bid at 99. The 560 DIP window showed the
  complete 17:45:01 UTC+05:45 clock and the history showed 17:45:01.000000037.
  Restarting at 200% restored that setting, event and book. One step reached
  record 6 and removed the bid at 99. Desktop assembly SHA-256
  `456a0d1f99cd4bbfd1000f98b268572c38551f97cbd8b1486f289dfcb310264f`.
- With the revised selector and Windows zone lookup, Desktop assembly
  `285e58df48729ecb3b0a1e90db68fabb6f22526e6f0e2d15d82509836bfff8ab`,
  open Research and a paused replay group at 100%. Change the zone in the
  original workspace window. UTC+14:00 showed November 15 at 02:00 in the
  chart title, hover, axis and both replay panes. Switching to UTC−03:30
  and then New York showed 08:30 and 07:00 EST on November 14. The group
  kept record 5 and its best quotes through all three changes. The next
  step reached record 6. The slider preview followed the display clock.
  The period, selection and **Seek UTC** inputs still used November 14.
- Inspected headless Skia charts at 100% and 200%. New York skipped from
  01:00 EST to 03:00 EDT on March 12, 2023 and showed 01:00 EDT followed by
  01:00 EST on November 5. The fixed offsets included UTC−03:30 and
  UTC+05:45. Axis labels and hover times retained the offset minutes.
  Automated tests covered the same UTC coordinates, footprint row, VWAP
  draft, detached windows, workspace changes, bookmarks and exact cursor.

See the [shared toolbar checks](../samples/TauTick.UI.Gallery/VALIDATION.md#fractional-hour-replay-clock).
Native Windows interaction is pending. These checks cover no physical
monitor transitions or GPU measurements.

## Research replay with fractional endpoints

On 2026-12-30, review of the preceding build at 945 × 820 found that a
longer zone label wrapped the heading, moving both charts and hiding the
bookmark. The revised Desktop assembly SHA-256 was
`252c1cd03f70ed219c09f919d534f7c32f7ce85a6e88f9a87f5471f5fe2cc011`.
The same Linux setup at 100% and the ESZ2023 fixture above gave these
results after separating the range and bookmark details.

1. In [Research](research-workspace.md#from-registration-to-a-bookmark),
   load the minute starting at noon UTC on November 14, 2023. Set the
   selection start to `2023-11-14 12:00:00.0000001` and leave the end at
   12:01. Choose **Open paused replay** with a five-minute lead-in, then
   **Seek UTC** to 12:00:32. Save the exact event as **Check** and repeat
   the zone changes after opening it from **Journal**.
2. At 945 × 820 and 1140 × 820, switching between UTC and UTC+05:45
   left both chart bounds unchanged in each window. The plots above the
   time labels were pixel-identical. The full range changed from
   11:55:00.0000001–12:01:00 UTC to 17:40:00.0000001–17:46:00 UTC+05:45.
   The clock and preview read 17:45:32.0000000 UTC+05:45. **Seek UTC**
   stayed at 12:00:32, record 30 still had 4 bid at 99 and the ask was empty.
3. The bookmark name, interval and pause time were visible at both sizes.
   A second bookmark with price 99 and a longer note filled four lines.
   Scrolling its details revealed the last line. Inspected headless Skia
   renders also showed the full **Check** bookmark, range and clock at the
   940 × 600 minimum.
4. In the 945 × 820 replay, seek to 12:00 UTC and step one event. The
   clock showed 17:45:01.0000001 UTC+05:45 and the exchange time showed
   17:45:01.000000037 UTC+05:45. Switching back to UTC kept record 5,
   8 bid at 100 and 9 offered at 101. The next **Event** reached record 6.

# Desktop appearance

2026-12-30, TAU-66 working tree on `7a48910fe9f1afe9413837d5a58aacda598f6d93`.
Desktop assembly SHA-256 `9a82d62739469e343feeb7613a0336dd38cd85c8734ae9c1bb85e83fc051d378`.
Ubuntu 24.04.5 x64, SDK 10.0.116, Debug, Avalonia 12.2.2, X11 software
rendering on a private 2400 × 1800 Xvfb display with Openbox, D-Bus and a
temporary profile. Used PID-scoped AT-SPI, native pointer and keyboard
input and inspected captures at scale 1 unless stated otherwise.

- **[Menu → Appearance](workspace.md#change-appearance)** worked from the main
  and detached windows. A newly detached empty tab inherited Dark. Selecting
  Light by keyboard and Dark by mouse updated both windows and the marked
  menu item. Also checked both choices at scale 2. Headless Skia renders at
  560 × 380 and 1200 × 380 showed both labels and the selection dot over the
  synthetic chart without clipping.
- **Shared controls and dialogs.** Checked tab selection, empty panes, the
  divider, keyboard focus, icons, disabled Data Library actions and calendar
  marks and tooltips in both modes. The open indicator editor changed colors
  and retained VWAP color `#F4CF78` and width 2. Invalid seed feedback was
  readable in Dark. [Gallery checks](../samples/TauTick.UI.Gallery/VALIDATION.md#desktop-and-gallery-palettes)
- **Paused replay.** Generated March 30, 2028 with seed 314. Added VWAP,
  zoomed into the 11:00 UTC M1 candle, played, paused, stepped three events
  and split the pane. The 600 × 737 chart captures were byte-identical in
  Light, Dark and Light again. The clock stayed at record 15852 with 23 bid
  at 91 and 21 offered at 91.25.
- **Persistence.** Exited in Dark with both windows open. A launch with
  `TAUTICK_THEME=LiGhT` showed Light and left the saved file unchanged.
  The next ordinary launch restored Dark and the paused record. Loading a
  different layout saved in Light retained Dark. Blocking the preference
  path with a directory produced a warning. Restoring the path and choosing
  the same mode again saved the choice and cleared the warning.

Native Windows interaction remains pending for this walkthrough. Linux
software rendering does not establish Windows behavior or physical DPI results.

## Appearance and workspace save failures

2026-12-30, same TAU-66 base and isolated Linux setup as above, scale 1.
Desktop assembly SHA-256 `26a000589b870eb1735d7b919baf17e775d5bc96c4c05f1d24c0186ac3503dd1`.
Used native input, AT-SPI and inspected captures with disposable profiles.

- Made the settings folder read-only, pressed **Alt+F4** and selected Dark.
  The workspace explanation stayed above **Retry** and **Close without saving**.
  The appearance warning appeared separately below them. Restored write access
  and selected Dark again. Only the appearance warning disappeared. **Retry**
  saved the workspace and closed Desktop.
- Repeated with Light at 560 × 380 DIP. Both messages wrapped without clipping.
  **Close without saving** closed Desktop with Light saved and no workspace file.
- Detached a new tab and blocked `appearance.txt` with a directory. Selected
  Dark in the main window, restored the file and clicked the marked Dark item
  in the detached window. The file contained `dark` and neither window showed
  a warning.
- Inspected headless Skia renders with synthetic bars in both modes at
  560 × 380 and 1200 × 380 DIP. Both messages, buttons and chart were visible.

Native Windows interaction remains pending for these recovery paths.

# Synthetic days in Desktop

2026-12-30, TAU-69 working tree on `3b7ac4103f87bbe5f90ba3a2abcf86c0916b2fee`.
Ubuntu 24.04.5 x64, SDK 10.0.116, Debug, Avalonia 12.2.2 X11 at 100%,
isolated 1450 × 1050 Xvfb, Openbox, D-Bus and temporary profile. The
first Desktop assembly SHA-256 was
`2319de4749eddc666a0d5add66e5dacf4a6deb192b1f69d2c0b54a13ed624527`.
Native input, AT-SPI readouts and inspected captures covered these steps.

1. In [Data Library](workspace.md#generate-synthetic-data-offline) create a
   **Custom range** from 2028-01-01 through 2028-03-30 at seed 314. Choose
   March 30 directly in the selector. Check M1 at 11:00 UTC for OHLC
   91.50 / 91.75 / 91 / 91.75 and volume 22. Add VWAP, load footprint
   detail, zoom in and stretch the price axis. The row at 91.25 shows 0 × 8.
2. Select that candle and pin 91. Exercise Play and Pause. From the opening
   position at record 15843, three **Step event** commands reach record 15852
   (11:00:17 UTC). Expect 23 bid at 91 and 21 offered at 91.25. Close and
   reopen Desktop. The restored frame must retain the exact record and book.
   Step again for 15855 with 16 bid at 91.
3. Generate only March 30 with the same seed. Compare the same candle and
   stepped book. Verify a February 2028 recipe contains 29 dates and remove it.
   Open an unsupported version 2 recipe, then a valid version 1 file with a
   different seed. Cancel the selector. The paused chart remains at 15852.
4. Open the [ESZ2023 fixture](../tests/TauTick.Desktop.Tests/Fixtures/replay-price-history.mbo.dbn.zst)
   through **Import MBO or CSV…**. Select the 12:00 UTC candle on November 14,
   2023 and pin 99. Step from record 5 to 6. The bid there goes from 12 to 0
   while the best bid stays at 100.

Linux passed. After the recorded-input verification fix, Desktop assembly
`5140e9ef53d6618493b8ebc8b450fd6723b7455e11bdbdcac0e7e59df6be9f34`
restored the single day at 15852 and passed the recording check on M5.
Headless Skia showed readable seeds and wrapped dates at 440 × 480 and
760 × 680. [GeneratedDayTests](../tests/TauTick.Desktop.Tests/GeneratedDayTests.cs)
compare all generated records, the six candle projections and exact restored
state including the forming candle, selected price, group cursor and footprints.
The [Windows run](#windows-verification-of-synthetic-days) repeated this
walkthrough and both selector checks below.

## Instrument selector source availability

The TAU-69 follow-up on the same base and isolated Linux setup used Desktop
assembly SHA-256 `82eeb26c4e85040cda5f80c5e95dfc5cd6b7af3d9772e0288c9c0b00c802e727`.
Native input and inspected captures verified both failures in a disposable profile.

1. Register the ESZ2023 fixture above and open March 30 from a March 29–30,
   2028 recipe at seed 314. Deny access to the profile’s `SyntheticRecipes`
   folder. The selector warned about synthetic recipes through an unmatched
   search and an **ESZ2023** search. Escape kept the synthetic chart. Reopening
   and choosing November 14, 2023 loaded the recorded chart at M1.
2. Restore recipe access and deny access to the profile’s `history` folder
   (SQLite error 14). **Data Library… → Synthetic data… → Choose date…**
   displayed the recipe and a recording catalog warning. Searching **SYN-GEN**
   and choosing March 30 opened the M1 chart.
3. Restore access and reopen the selector. Both sources were available without
   a rescan, the warning cleared and ESZ2023 opened again.

Headless Skia showed the warning, recipe dates and Open button at 390 × 430
and 744 × 554 DIP.

## Recipe changes before date selection

2026-12-30, TAU-69 on the same base and isolated Linux setup. Desktop used
the assembly above with updated TauTick.UI SHA-256
`c11fd2a6372c43da4d3439cda05bdb33a28a338eddea64d8c3ef2abaed3bfc53`.
Native input and inspected captures verified both cases below. In each,
select the January 1–March 30, 2028 recipe at seed 314 in Data Library,
then change its file in the disposable profile before clicking **Choose date…**.

1. With March 30 open from the single-day recipe at the same seed, pause M1
   replay at record 15852. Replace the range recipe with invalid JSON.
   Change M1 to M5. The error stayed visible with dates hidden and **Open
   chart** disabled. Clicking it had no effect. After Escape the chart and
   clock capture matched the original byte for byte, including 23 bid at 91
   and 21 offered at 91.25. Stepping reached 15855 with 16 bid at 91.
2. With the ESZ2023 fixture registered and the chart empty, delete the
   range recipe. Changing M5 to M1 and clicking **Open chart** left the
   picker open and the chart empty. Selecting ESZ2023 in the list showed
   November 14, 2023 and enabled opening that recording at M1.

With the recording catalog also inaccessible, the warning remained while
searching **SYN-GEN** restored the single-day calendar. Cancel kept the
paused replay. In the [gallery](../samples/TauTick.UI.Gallery/README.md#calendar-scenes),
a failed search kept Open disabled through a timeframe change. Searching
**ESH7** restored the dates. Reset, wide layout and keyboard selection
worked after recovery from an intentional markup error.

## Windows verification of synthetic days

On 2026-12-30 the TAU-69 working tree on `3b7ac4103f87bbe5f90ba3a2abcf86c0916b2fee`
passed on Windows 11 Pro x64 build 26300, .NET SDK 10.0.302, Debug,
Avalonia 12.2.2 at 100% scaling. The tested source archive had SHA-256
`1b596242aa6dc96d930ff76b2fab8c6932e024f6719f095cf7cdfcc957509629`.
All 422 files matched its manifest before and after the run. The checks
used a disposable Desktop profile, UI Automation, native mouse and keyboard
input and inspected window captures. Higher display scales and GPU performance
were outside this run.

- **Generate and replay.** March 30, 2028 at seed 314 produced the same
  11:00 UTC M1 candle and stepped book alone and in the January 1–March 30
  recipe. VWAP and footprint detail loaded, with 0 × 8 at 91.25. The capture
  after restart matched the paused frame at record 15852 byte for byte.
  One more step reached 15855 with 16 bid at 91. February had 29 days.
  Removal, version 1 import at seed 315 and version 2 rejection passed.
  With the ESZ2023 fixture, the bid at 99 fell from 12 to 0 at record 6.
- **Select a source.** Denying access to each folder separately produced
  a warning and left the other source usable. Restoring access brought
  both sources back without a rescan. After recipe damage or removal,
  changing timeframe kept **Open chart** disabled. Escape preserved the
  paused frame. On an empty chart, explicitly selecting ESZ2023 enabled
  opening November 14, 2023.
- **Gallery.** Compact and wide previews passed in both palettes. The
  calendar recovered from an unmatched search and an intentional AXAML
  error in the same process. After reset, keyboard selection extended the
  range from October 30 through November 2.

# Desktop menu and shared window decorations

2026-12-30, TAU-67 working tree on `87ed161392e6cb01391143b4fcb99aca6ac63bba`.
Source and test snapshot SHA-256
`5f0505b4daf83db49cf2a2614d0bba730e77990ddb525a567c5561f34a591d65`
from the following command at the repository root. The index was clean.
The only new files were the Desktop workspace menu AXAML and its code-behind.

```sh
(git diff --binary HEAD -- . ':(exclude)*.md'; git ls-files --others --exclude-standard -z | xargs -0r sha256sum) | sha256sum
```

Ubuntu 24.04.5, SDK 10.0.116, Avalonia 12.2.2, Debug. Locked solution
restore and build passed. Focused suites passed for UI (42), Desktop (490)
and Replay Inspector (26). Inspected headless Skia frames of the blank
workspace, SYN Inspector and synthetic toolbar gallery at wide and compact
widths. The menu, titles and caption buttons fit the header.

Native X11 checks used a private 2700 × 1900 Xvfb display, Openbox, D-Bus,
temporary profile, PID-scoped AT-SPI, XTEST and inspected captures.

- **Desktop** — In the blank workspace, saved **Sample67**, added a grouped
  chart with Alt+M then A and loaded **Sample67** with Down and Enter to
  restore one chart. Opened Data Library by pointer and Research by keyboard.
  Exited through the menu and reopened the 560 DIP window at scale 2.
  In a further scale 1 run, detached a new tab using Shift+F10 and Detach.
  The second window's menu added a chart there and opened Research with that
  window as its X11 owner. Alt+M then X closed both windows and saved one
  chart in each.
- **Replay Inspector** — At 680 DIP the title remained draggable with no
  menu or tabs. Step event advanced the built-in SYN recording to record 5.
- **All three hosts** — At scale 1 in Light and scale 2 in Dark, checked
  header drag, double-click maximize and restore, caption buttons and normal
  exit. The captions measured 38 and 76 pixels respectively. The
  [gallery checks](../samples/TauTick.UI.Gallery/VALIDATION.md#gallery-menu-and-header-reload)
  also covered menu input after a shared markup edit and error recovery.

Windows interaction pending: yes — no isolated interactive Windows session
was available. Before merge, an authorized verifier should repeat these
scenarios with the same fixtures on Windows at 125% and 150%, including
Alt+Space and native restore. Record the revision, OS, scales, UI Automation
targets and input results. Inspect compact, wide and maximized captures for
menu access, focus, caption alignment, restore bounds and gallery recovery.
Xvfb scaling does not establish physical display or Wayland behavior.

# Single-pane tabs and chart close

2026-12-30, [TAU-64](https://linear.app/mitjasiska/issue/TAU-64/start-tabs-with-one-full-width-pane-and-close-widgets-in-one-click),
working tree on `bd1f2951c3a8541d66ad413fc7e93a189552517e`. Final source and
test diff SHA-256 `73073b8a795b85c7c04becc50aa6a6219bba1448bcf9d50e224dc1765c65d742`
from `git diff --binary -- . ':(exclude)*.md'` with no staged or untracked
changes. Earlier entries record previous toolbar heights and tab defaults.

Ubuntu 24.04.5, SDK 10.0.116, Avalonia 12.2.2, Dock 12.2.0, Debug.
Native checks used private 2560 × 1800 Xvfb displays, Openbox, D-Bus,
a temporary profile, PID-scoped AT-SPI, XTEST input and inspected captures
outside Git. Desktop used light at scale 1 and dark at scale 2. A temporary
version 3 workspace put a two-chart group beside an empty pane at 61/39.
The first chart used the synthetic [ESZ2023 MBO recording](../tests/TauTick.Desktop.Tests/Fixtures/replay-price-history.mbo.dbn.zst)
at M1. The other chart was blank.

- **Build and tests passed.** Locked solution restore, Debug solution build
  without restore (zero warnings or errors), then `dotnet test` with
  `--no-build --no-restore` for Desktop (489), UI (41), Charting (71) and
  Replay Inspector (26). Covered keyboard close, focus after Dock replaces
  presenters, both split directions, grouped siblings, all-empty layouts,
  tab transfer, replay cursor, and a synthetic CSV viewport and VWAP
  through close and disk save/load. Early focus checks failed when the
  old presenter cleared focus. Deferring focus until layout settled fixed
  both close directions.
- **Headless Skia passed.** Inspected the restored group and chooser at
  1200 × 760 and 560 × 500, then the expanded chart at 560 × 500. The
  warning compacted to an icon. The controls and **×** stayed on one row.
- **Desktop at scale 1 passed.** Created a tab, filled the full-width
  chooser, added a chart, dragged 2 pixels beside the divider and closed
  the left chart. The survivor filled 1200 DIP. Tab from **…** and Enter
  closed the last chart and retained the chooser. Restored the saved
  group and empty pane, closed the chooser and split the group below.
  A drag 2 pixels below the line moved it 70 pixels. Added a third chart
  beside the lower chart and closed it. The upper chart stayed 266 DIP
  high and the lower chart regained 1200 DIP width. Closed the upper
  chart and saved **Edited**. Added a chart and loaded **Edited** again.
  The saved tree and reopened workspace had one chart and no divider.
- **Desktop at scale 2 passed.** Restarted with the edited layout and
  resized to 560 DIP. Measured 48-pixel toolbars and close buttons,
  a 2-pixel divider and a 14-pixel hit area. Dragging 4 pixels off the
  line resized the panes. Added VWAP, selected 12:00–12:01 UTC, paused
  replay, zoomed and tested adding and closing a chart. The chart kept
  focus and its replay position. After stepping to record 9 and restarting,
  the full-width captures before adding and after closing the right chart
  were identical. The accessible clock stayed at 07:00:02.000 EST, record 9.
- **Native gallery passed.** [Toolbar, Dock layouts and reload checks](../samples/TauTick.UI.Gallery/VALIDATION.md#single-pane-tabs-and-dividers)
  covered both scales.

**Windows interaction pending.** Before merge, an authorized verifier in
an isolated interactive Windows session should repeat the Desktop and
gallery scenarios above at normal and increased scaling. Record the
revision, OS and scale, inspect native captures of wide and narrow rows,
both divider directions and the reopened layout, and report keyboard
focus, hit targets, surviving chart state and gallery reload recovery.
Linux and headless checks do not establish Windows behavior.

# Fluent 2 Desktop and Replay Inspector

2026-12-29, TAU-61 working tree on `90e942fbb6942dba1d864852cb81611c73969fd2`.
The final source, tests and lock files had SHA-256
`f2cbb07a4c08f0635afb54f17845a91f818e85f15fd750391d544934fc5aff28`
from `git diff --binary -- . ':(exclude)*.md'` with no staged or untracked changes.
Ubuntu 24.04.5, SDK 10.0.116, Avalonia 12.2.2 and Dock 12.2.0.
Debug native checks used private 2700 × 1900 Xvfb displays, Openbox, D-Bus
and temporary profiles. Inspection combined PID-scoped AT-SPI, XTEST input
and native captures outside Git. Scale 1 used Light and scale 2 used Dark.
The [gallery checks](../samples/TauTick.UI.Gallery/VALIDATION.md#fluent-2-rollout)
also exercised independent palette and density changes.

- **Workspace windows passed at both scales.** Checked normal and maximized
  main and detached windows, 1200 and 560 DIP workspace widths, caption
  alignment, title drag and restore. Renamed a tab, clicked its neighbor,
  dragged a tab out and transferred a split chart tab across windows.
  Saving and reloading the named workspace restored the order, chart and
  divider. Exit and restart restored two windows. At scale 1, adding tabs
  exposed both scroll arrows and keyboard focus revealed a hidden tab.
- **Chart and dialogs passed at both scales.** Registered the tests' synthetic
  [ESZ2023 recording](../tests/TauTick.Desktop.Tests/Fixtures/replay-price-history.mbo.dbn.zst)
  in Data Library, inspected cache management and opened November 14, 2023
  from the calendar. Exercised wheel zoom, drag, Fit and status dismissal.
  Added a chart widget and dragged the divider to a 211 DIP chart. The
  toolbar stayed 32 DIP high. Its menu exposed Fit and Indicators. Added
  VWAP and checked return focus after closing the editor.
- **Regression checks passed.** The initial rollout left an 8 DIP gap above
  the chart and moved adjacent tabs during a rename click. Correcting recovery
  spacing and holding the editor width through release resolved both. Native
  selection of an overflowing Dock tab then exposed an oversized arrow that
  consumed the chart area. After constraining the arrows, repeated selection
  by click and Left/Right kept the tab row at 24 DIP and chart at 515 DIP at
  both scales. Rechecked workspace loading and the narrow chart menu.
- **Research passed at scale 2.** Loaded 1,440 one-minute intervals from
  the same recording, opened paused replay and stepped to record 3. At the
  narrow width, transport wrapped and the focused action remained visible.
- **Inspector passed at both scales.** Stepped the built-in SYN sample from
  record 4 to 5. At 680 × 660 DIP, browsed the synthetic day, entered
  12:00:00 UTC, zoomed, dragged, fitted trades and replayed the interval.
  Checked keyboard focus, disabled Pause, wrapped actions, maximize, restore,
  drag and close. Also opened and canceled the generation dialog at scale 2.
- **Rendering and packaging passed.** Inspected headless Skia frames at
  560 and 1200 DIP for Desktop with 270 invented ESZ5 CSV minutes and at
  680 and 1200 DIP for Inspector with SYN. Corresponding plot regions matched
  pixel for pixel in Light and Dark. Locked restore, Debug build and focused
  UI, Desktop, Inspector and Charting tests passed. Release output included
  the Lucide notice, both hosts included Fluent 2, and neither host nor the
  UI library shipped gallery, synthetic data, reload, runtime XAML loader or
  diagnostic assemblies.

Windows interaction pending: yes — no isolated interactive Windows session
was available. Before merge, repeat the native scenarios above and the gallery
checks at 125% and 150% on Windows. Inspect compact and wide captures in
normal and maximized states, including caption alignment, hit targets, focus,
tab transfer and restoration. Record the revision, display settings and evidence.
Xvfb scaling does not establish physical display transitions or Wayland behavior.

# Detached window size on load and restart

2026-12-29, Debug on `978ed74b63098dd4f4f3b23893be5a4644d7f587` with
the Desktop restore fix. The [workspace walkthrough](workspace.md#save-and-load-workspaces)
used a named layout with **Tab 2** in the first window and **Tab 3** followed
by the selected **Split** tab in the second. The split held a group with
the [synthetic ESZ2023 recording](../tests/TauTick.Desktop.Tests/Fixtures/replay-price-history.mbo.dbn.zst)
and VWAP beside another chart.

On the unchanged base at 150% on Windows 11, the right client at (−2924, 90)
shrank from 642 to 426 and then 382.67 DIP over two launches. At 125% it
kept its 641.6 DIP height. A detached window receives its initial bounds
before it opens. The native DPI change during opening can resize its client.
Desktop now supplies the saved normal bounds to the header after initial layout.

The Windows 11 retest used SDK 10.0.302, UI Automation and native pointer
input with isolated stores. DISPLAY2 was now one 1920-pixel screen farther
right. Both saved X positions moved by that offset in the test copies.
At each scale, we loaded the named workspace from a single window, then
started twice from a separate copy of the layout, using **Menu → Exit
application** each time. Inspected client captures and the saved JSON agreed
on all three runs at each scale.

| Scale | First window, position and client pixels | Detached window, position and client pixels | Detached size in DIP |
| --- | --- | --- | --- |
| 150% | (−1890, 40), 840 × 957 | (−1004, 90), 840 × 963 | 560 × 642 |
| 125% | (−1890, 40), 700 × 798 | (−950, 45), 700 × 802 | 560 × 641.6 |

At 150%, caption Restore after maximized startup recovered the same bounds.
In a separate run, dragging the bottom edge up 90 pixels saved 582 DIP.
The [geometry tests](../tests/TauTick.Desktop.Tests/WorkspaceTests.cs) cover
the original negative coordinates and missing-monitor fallback. The
[headless restore test](../tests/TauTick.Desktop.Tests/CompactHeaderTests.cs)
injects a late size change and checks that a subsequent resize survives reload.

WSL Ubuntu 22.04 (SDK 10.0.114) used private Xvfb displays, D-Bus sessions,
Openbox, temporary profiles, AT-SPI and XTEST. Named load and two restarts
kept the 560 × 638 and 560 × 642 DIP clients at scale 1 and two 560 × 632
DIP clients at scale 2. At each scale the three native captures were identical.
Both platforms retained tab and chart identities, order, selection and split
proportions. Physical monitor removal, drags across monitors and Wayland
were outside these checks.

# Historical candle navigation

TAU-56, 2026-12-27. Compared unchanged `7070627` with the working changes in Release. The [synthetic DBN writer](../tests/TauTick.Adapters.Databento.Tests/SyntheticMboFile.cs) supplied November 2023 ESZ2023, ID 7, with four trades per minute at 15-second intervals. The first day had 1,440 M1 candles. The month had 37,440 across 26 files with 9–12 November absent. The native hosts, inputs, profiles and captures stayed outside Git.

## Windows desktop timing

Windows 11 x64 build 26300, Ryzen 7 2700X, Radeon RX 580, 1920 × 1200 at 60 Hz, scale 1, SDK 10.0.302. The same disposable native host mounted the regular `ChartView` and toolbar at 1100 × 760 DIP, with a 1100 × 728 chart. It opened the files through the workspace loader, then selected M1. These runs exclude loading, study overlays, picker interaction and footprint detail.

For each pan and zoom run, fit, zoom four wheel units at (514, 347), then post 360 routed mouse samples at 120 Hz for three seconds. Pan held the primary button and moved horizontally by 187 × sin(0.049 × sample) DIP. Zoom alternated 30 steps of +0.23 and 30 of −0.23 wheel units. The switch run started fitted and dispatched M5, M15, M30, H1, H4 and M1 four times at 150 ms intervals.

The host timestamped input posting, handler entry and return with the performance counter. A small sibling visual encoded the latest changed viewport or width in the same window update. A separate thread sampled the marker with Win32 GetPixel on the desktop DC. The first observation of each distinct code gave a desktop presentation estimate, including sampling delay. Coalesced inputs count toward handler time. Only observed updates contribute to visible response. An initial sampler with a thread sleep undersampled the display. Both comparisons below used the same revised sampler with a 1.6 ms minimum pause between reads, observing about 60 samples per second including the read itself.

Each cell gives **before → after**. Handling measures the dispatched operation. Visible response measures posting to the observed desktop marker. A long gap exceeds 25 ms, or 1.5 refresh periods. Input queue delay from posting to handler entry at p95 was 2.93 → 2.95 ms for day pan, 0.55 → 0.08 ms for day zoom, 0.08 → 0.35 ms for month pan and 0.11 → 0.06 ms for month zoom.

| Workload | Handler p95 ms | Visible p95 ms | Distinct updates | Updates/s | Long gaps | Longest gap ms |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Day pan | 4.68 → 2.70 | 40.29 → 41.56 | 179 → 181 | 59.27 → 59.95 | 2 → 0 | 32.81 → 18.59 |
| Day zoom | 0.74 → 0.40 | 41.95 → 35.74 | 181 → 181 | 59.96 → 59.96 | 0 → 0 | 19.33 → 17.74 |
| Month pan | 2.04 → 1.06 | 39.77 → 41.66 | 181 → 181 | 59.96 → 59.95 | 0 → 0 | 18.66 → 18.35 |
| Month zoom | 1.82 → 0.97 | 37.44 → 36.54 | 181 → 181 | 59.95 → 59.95 | 0 → 0 | 18.59 → 18.01 |

After the change, sustained motion tracked the nominal 60 Hz refresh rate. All four rates were fractionally below a strict 60 fps, and some updates exceeded 16.67 ms. Pan handler times decreased but observed pan response p95 increased slightly. The worst observed post-change motion response was 44.12 ms. One run per case and desktop sampling cannot establish physical scanout, hardware input latency or a guaranteed frame rate.

All 24 switches per input and revision appeared within **100 ms**. Day p95/maximum was 23.14/37.12 → 28.04/28.15 ms. Month p95/maximum was 27.22/40.96 → 22.88/36.94 ms. Corresponding synchronous handler p95 was 4.53 → 3.72 and 2.68 → 2.26 ms. Separately, a fitted M1 software `RenderTargetBitmap.Render` call after five warmups measured p95 3.18 → 3.02 ms for the day and 4.07 → 3.13 ms for the month over 50 calls apiece. Those calls measure redraw work only.

## Native input and history access

Disposable launchers hosted the production workspace with a private storage root, supplying the day via the file picker interface and the month via a Data Library calendar selection. The checks exercised chart interactions after opening. The [picker walkthrough](#recording-calendar) covers choosing files and dates. Both platforms used a bar-based VWAP. Inspected captures showed the gap with unknown volume and a break in VWAP, the updated toolbar and tab, candle values and the study readout. Saved M15 time and manual price bounds matched exactly on restart.

- **Windows**, same display and SDK. PID-scoped UI Automation, native mouse and key events exercised wheel, diagonal pan, both axes, Ctrl+0, timeframe dropdown, keyboard selection and close. M1 → M15 on the day and M1 → H4 on the month retained both time and price bounds. A close view showed candles and the chart context menu offered **Load footprint detail**.
- **Ubuntu 22.04.5 x64 under WSL2**, SDK 10.0.114, scale 1. A private 1450 × 1000 Xvfb display with GLX disabled, D-Bus session, XDG profile and Openbox hosted the workspace. PID-scoped AT-SPI and XTEST exercised wheel, plot drag, both axes, M1 → M15 via the dropdown and keyboard, close zoom, Ctrl+0 and Alt+F4. Both switches retained the exact bounds. All three processes exited successfully. Xvfb supplies no physical display timing.

Linux `strace -f -yy -ttt -e trace=%file,read,pread64` identified recording, history and SQLite activity during opening. From the first navigation input to just before closing, **zero** traced calls referenced those inputs or caches in either the 12.56 s day run or the 15.85 s month run. The [pane tests](../tests/TauTick.Desktop.Tests/RecordingSelectionTests.Navigation.cs) also check no history progress, immutable projection reuse, rapid switches and resizing, a separate pane, incompatible and restored study anchors, and Fit at a constrained width. [Chart tests](../tests/TauTick.Charting.Tests/ChartInteractionTests.cs) check the wheel anchor to one UTC tick and original OHLCV across a large gap.

### Price reset with one H4 candle

On both Windows and isolated Ubuntu, a separate two-hour file supplied 120 M1 candles. Twelve wheel steps narrowed the view to about 13½ minutes. Dragging the price axis set a manual scale. Switching to H4 showed one candle across the fitted range. After a double-click on the price labels, M1 returned to the exact original UTC bounds with automatic prices. The bounds were 00:54:08.3485870–01:07:35.8765014 on Windows and 00:54:13.1311814–01:07:40.6590959 on Ubuntu.

With H4 already fitted and prices automatic, a plot double-click, Ctrl+0 and the toolbar **Fit** each returned M1 to 00:00–02:00 UTC. Inspected captures showed the same candle positions along the time axis after the price reset and the complete two hours after each Fit. The two Linux navigation traces contained no recording, history cache or SQLite references during these inputs. The pane tests also cover restoring the current full H4 range without losing the narrower M1 window.

# Recording calendar

## Two-month selector

TAU-59 working changes on `b535a26`, 2026-12-28. Debug, scale 1, Avalonia 12.1.5. Windows build 26300 used SDK 10.0.302, UI Automation and native input with only the storage root redirected. Ubuntu 22.04.5 under WSL used SDK 10.0.114, a Linux-filesystem copy, private Xvfb, D-Bus, Openbox and XDG directories, PID-scoped AT-SPI and XTEST. The [synthetic writer](../tests/TauTick.Adapters.Databento.Tests/SyntheticMboFile.cs) produced daily ESZ6 and ESH7 files with 288 trades per contract on Friday 30 October, Sunday 1 November and Monday 2 November 2026.

On both platforms the empty chart opened **Select instrument**. **Data Library…** accepted the folder path and Enter. Returning to the selector and typing `esz` displayed December 2026. A click on Friday and Shift+click on Monday plus M15 opened all three files. The chart and selector captures after restart showed the empty Saturday, recorded Sunday, active ESZ6 and M15, both endpoints and the intervening fill. Reopening from the symbol and Ctrl+O used the same selector. The wide picker displayed consecutive Monday-first grids. Near 500 DIP they stacked. Editing the end to 1 November moved the endpoint. Escape retained the accepted range. On each platform the chart captures immediately after loading and after restart were byte-identical. Both overflow menus opened the selector after restart. On each system, **Data Library… → Import MBO or CSV…** launched the native file chooser. A synthetic NQZ2026 CSV opened directly and the selector showed 30 October 2026 and 5 min. Windows also showed disabled Open on Saturday alone, focus return after Escape and Cancel and a reverse drag opening ESH7 as March 2027.

A second run on both systems used two synthetic 30 October ESZ6 mappings. Searching for `esz` left Open disabled. After choosing the backup (ID 8) and extending through 2 November, reopening showed that source, the range and M15. Replacing the backup with ESH7 for 9 November and rescanning kept the saved ESZ6 dates and disabled Open in the compact selector. Escape left a byte-identical chart capture on each system. Ctrl+O reopened the unavailable selection. Searching for `esh7` then opened the replacement.

An ESZ6 definition extended expiration by 100 ns beyond the product fallback. The recording started at that exclusive expiration and its trade occurred 1 ns earlier. On both systems the unchecked December 2036 preview resolved to December 2026 on first open. Both subsequent previews and the cached open kept December 2026. [Selector tests](../tests/TauTick.Desktop.Tests/RecordingSelectionTests.Picker.cs) also cover an empty catalog, a revised file with unchanged symbol, and choosing either competing mapping.

In a separate restart check on both systems, the saved ESZ6 file was replaced with ESH7 while the application was closed. After failed restoration the wide and stacked selectors retained ESZ6, October 30 through November 2 and M30, showed the unavailable message and disabled Open. Typing `nqz6` and pressing Enter selected NQZ6 ahead of MNQZ6. Its late print opened at 250.00 after a tick amendment 500 ns before the receive window. Adding a second NQZ6 mapping and rescanning placed both exact matches above MNQZ6 and required a source choice. Pointer selection opened each mapping.

For a separate ESZ6 late print, the first definition arrived 5 ns after exclusive expiration and the trade arrived 10 ns after expiration. Its exchange event preceded expiration by 1 ns. On both systems first open refined December 2036 to December 2026. After switching back to NQZ6, the selector still showed December 2026 for ESZ6. Replacing the definition with a 2036 definition while the selector was open produced a maturity-change warning on Open and left NQZ6 and M30 intact.

A separate full-day ESZ6 recording began at midnight on 18 December and used the same late exchange and definition timings. On Windows and Linux first open showed the trade at 133. Reopening from the chart showed a checked 18 December and December 2026 expiry. Both selector captures on each system matched byte for byte before and after the cached open.

On both systems a synthetic October 29–31 range showed interrupted bars for opening and final channel loss on the first two days and a solid bar on the clean third day. The first interruption ran from midnight to 00:01. The second ran from 00:02 through the final event at 23:59:59.999999900. The details kept the last 100 ns separate as unconfirmed on all three days. Opening October 30 alone showed incomplete coverage. Tests also cover a trailing notice on another instrument on the selected channel, a different channel, an unknown end, a known closure and reuse after clock eviction.

On both systems, typing `esz6`, selecting October 30 through November 2 at M15 and pressing Down then Escape in search preserved both endpoints and the timeframe. The chart reopened with the same range before and after restart. Each saved workspace contained those UTC dates. The stacked 530 DIP picker also retained both dates and opened the chart. Alternating hover and arrow keys between months showed one tooltip for the active date, including after a two-second wait with the pointer over October 12 and focus on October 29.

For a second December 18 recording, activation was one minute after midnight. The trade preceded the extended expiration by 1 ns. The definition arrived 5 ns after expiration and the trade arrived 10 ns after expiration. Each platform opened the original at 133. After replacing only the price and rescanning, the selector marked the date changed and allowed Open. The chart showed 151 and reopening showed a checked date with December 2026 expiry.

[Adapter tests](../tests/TauTick.Adapters.Databento.Tests/RecordingCalendarTests.cs) cover changes after preview, definition conflicts on cache hits, late trades, abbreviated symbols, true interruptions and unconfirmed tails. [Desktop tests](../tests/TauTick.Desktop.Tests/RecordingSelectionTests.History.cs) cover saved competing sources and omissions, restoration, and rejection without losing studies. [Gallery checks](../samples/TauTick.UI.Gallery/VALIDATION.md#recording-calendar) cover shared-control rendering and reload. These checks used synthetic data. They establish neither physical mixed-DPI nor Wayland behavior. The following earlier timings apply to the prior picker.

## Earlier single-month picker

TAU-55 working changes on `1a499d7`, 2026-12-27. The [chart picker](workspace.md#open-a-chart-by-date) used an isolated profile on each platform. Timing runs used disposable source copies with a Stopwatch. The catalog held 31 synthetic daily GLBX.MDP3 MBO files from the [test writer](../tests/TauTick.Adapters.Databento.Tests/SyntheticMboFile.cs), each with 192 trades. One ESZ2023 mapping, ID 7, covered 30 October through 29 November 2023 with no 31 October recording and two competing 1 November paths. Their prices were deliberately far apart.

On both platforms, the empty chart’s **Data Library…** button opened the picker. Native pointer and keyboard input chose M15, enabled **Inclusive range**, selected Monday 30 October, moved right twice and pressed Enter on Wednesday 1 November. The selection required a source. Choosing the alternate produced two recordings with one missing day. The chart showed Monday near 100, a blank Tuesday and Wednesday near 300. Saved paths, dates and M15 persisted through restart. The Debug chart captures before and after restart were byte-identical on each platform. Reopening showed checked coverage, known quiet intervals, gaps and cached candles separately from the other path’s provisional header. Release checks also opened a single 2 November chart, then repeated the cross-month load from the symbol flyout.

- **Windows 11 Pro x64 10.0.26300, SDK 10.0.302, scale 1.** PID-scoped UI Automation and native input checked the ISO date and UTC labels, a nonmatching filter and recovery, conflict handling and focus return to the chart opener on Escape. The final Release restore used the alternate priced near 300.
- **Ubuntu 22.04.5 x64 under WSL2, SDK 10.0.114, scale 1.** Private Xvfb, D-Bus, Openbox and XDG directories with PID-scoped AT-SPI and XTEST. From the empty picker a typed folder path and Enter registered the fixture directory. Checked the pane menu, date names, focus return and an inspected 448 × 625 picker with scrolling. The final Release restore used the other source priced near 102 and preserved the blank Tuesday.

**First keystroke and activation.** Before the fix, X11 kept keyboard focus on the workspace after a pointer open even though AT-SPI reported focus in the filter. After 1.2 seconds, typing `es` produced `s` and an initial Escape only activated the picker. On the fixed, uninstrumented Linux Release build, XTEST opened the picker from the empty chart, symbol flyout and pane menu with separate button presses and releases 120 ms apart. At each entry point four pointer opens and two keyboard opens checked native focus and AT-SPI focus. No automation activated the picker or clicked the filter. Typing `es` matched ESZ2023, `xyz` produced no matches and a single Escape (including as the first key) returned to the opener in all 18 trials. Windows passed three pointer opens per entry point and one keyboard open from the empty chart with only the storage root redirected.

An exclusive SQLite lock delayed the Linux catalog read for three more opens. Escape closed the picker during the read, text typed during the read filtered the eventual results, and switching to another native window kept keyboard focus there when the read finished. The [desktop tests](../tests/TauTick.Desktop.Tests/DataLibraryTests.cs) and [control tests](../tests/TauTick.UI.Tests/PresentationTests.cs) check first input, cancellation, stale choices and focus during refresh. Native checks remain necessary to detect a mismatch between X11 and control focus.

**Folder recovery from the calendar.** Before the nested dialog fix, clicking **Add / rescan folders…** on Linux left X11 focus on the calendar even 1.2 seconds after inventory loaded. The first Escape activated the dialog and a first Tab followed by `/tmp/test` left the path empty. On each fixed Release build above, four pointer opens and two keyboard opens per profile exercised an empty catalog and the restored M15 chart. Pointer presses lasted 120 ms. No automation activated the dialog or sent a preliminary key. On all 12 opens per platform, the first Tab reached the path field or the first Escape closed the ready dialog. Closing returned focus to the filter with `es` intact. Enter on a typed synthetic folder path populated the empty calendar with ESZ2023.

On both platforms, an exclusive SQLite lock delayed an inventory read and a rescan. Escape canceled each operation and left the dialog open. Switching to another application during a delayed read kept keyboard focus there after completion. The workspace menu still opened a modeless inventory window. The chart’s symbol flyout remained usable, and reopening the inventory from the menu reused the same window and completed a rescan.

**Time to interactive picker after the focus fix.** On the same Ryzen 7 2700X, 32 GB host, restart Release with the two-file M15 chart restored and the 31 files registered. Windows had three prepared M1 recordings and Linux had four. Start a Stopwatch on the chart’s library request, before constructing the picker. After catalog retrieval and binding, post at dispatcher Input priority. Record elapsed time when the window is active, the filter is focused and enabled, Open is enabled and the date grid has positive width. Cancel and reopen from the symbol five times in the same process. No folder scan or chart preparation ran during the measurement.

| Platform | First open, ms | Next five opens, ms | Repeat median, ms |
| --- | ---: | --- | ---: |
| Windows | 260.3 | 74.5, 64.7, 56.6, 72.1, 49.8 | 64.7 |
| Linux | 221.2 | 104.6, 49.9, 50.7, 41.3, 44.8 | 49.9 |

Both first opens missed the provisional 200 ms goal. All repeats met it. One first open per platform is a small sample. Earlier checks after a single-file restore measured 243.7 ms and 188.3 ms respectively without checking activation or filter focus. These checks measure dispatcher readiness on local storage. They do not establish presentation latency, large-archive or network-drive performance, physical DPI behavior, Wayland behavior or screen-reader speech.

[Calendar tests](../tests/TauTick.Adapters.Databento.Tests/RecordingCalendarTests.cs) cover provisional and unknown bounds, file replacement, denied access, overlapping sources, competing IDs, separate decades, omitted dates and exact endpoints. They check quiet coverage and late prints on either side of expiry, including a sibling definition with a later expiration. [Desktop comparisons](../tests/TauTick.Desktop.Tests/RecordingSelectionTests.History.cs) use a selected midnight correction, compare M15 candles and coverage with explicit files, restore with a newly registered gap day and check stale, canceled and failed replacements. [Native gallery checks](../samples/TauTick.UI.Gallery/VALIDATION.md#recording-calendar)

The synthetic ESZ6 regression uses a trade executed one nanosecond before the December 2026 expiry and received ten nanoseconds after it. Entering 2036 must fail for that recording alone and together with a November 2036 recording, with and without sibling definitions. The test checks the first load, a cached retry, restoration of a previously saved invalid selection, rejection of the same pair through the explicit-file picker and retention of the prior chart and VWAP.

**Late arrivals at expiry.** The same Windows and isolated Ubuntu environments ran Release desktop copies with fresh profiles and separate synthetic folders. On each platform, pointer and keyboard input selected both ESZ6 recordings for 17–18 December 2026. A sibling definition extended expiration by 100 ns past 14:30 UTC, and the second header started at 14:30. The CLZ6 case used 31 December 2026 and 1 January 2027 without a definition. Both second trades executed 1 ns before the nominal boundary and arrived 10 ns after it. Windows selected the year boundary forward. Ubuntu started at the January **Go to** entry and selected backward. Both previews warned of possible late trades or code reuse and showed two recordings with zero missing days. Inspected chart captures before and after restart showed M15 prices 101 and 99 with incomplete coverage on both platforms. The desktop tests compare every M15 interval with explicit loading on separate cold and warm caches, including the ESZ6 case without a definition.

# Cache maintenance

TAU-57 working changes on `e6a9c69`, 2026-12-27. Debug, Avalonia 12.1.5. Both [Manage cache](workspace.md#manage-cache) walkthroughs used private profiles and cache directories, a copy of the [synthetic ESZ2023 fixture](../tests/TauTick.Desktop.Tests/Fixtures/replay-price-history.mbo.dbn.zst) and its prepared M1 and clock files. The [history command](local-history.md#try-the-bundled-synthetic-recording) prepared those files before startup.

- **Windows 11 x64 build 26300, SDK 10.0.302.** A disposable startup hook set `DesktopStorage.Root` before opening the workspace. PID-scoped UI Automation supplied targets for native keyboard and pointer input. Selecting one recording offered that scope. Escape returned to the folder inventory. After rescan, keyboard input in the selector switched to Whole library.
- **Ubuntu 22.04.5 x64 under WSL2, SDK 10.0.114.** Private Xvfb, D-Bus, Openbox and XDG directories, with PID-scoped AT-SPI and XTEST. The selected recording and folder previews both reported 655 B. Escape left the preview and a pointer rescan retained both entries. After restoring a disconnected source the calendar correctly required a rescan before opening it.

On both platforms inspected captures showed check results for one original and two files. Clear reduced the estimate from 655 B to zero and disabled Clear. Rebuild restored the 378-byte clock and 277-byte M1 series. Changing one byte in the M1 block produced a checksum failure and a rebuild prompt. Explicit rebuild succeeded. Disconnecting the recording then showed one missing original and two valid entries. After reconnection, rescan and opening the M5 chart, the preview showed two protected entries, zero reclaimable bytes and disabled Clear and Rebuild.

For cancellation, the [synthetic writer](../tests/TauTick.Adapters.Databento.Tests/SyntheticMboFile.cs) produced 1,500,000 ESZ2023 trades at millisecond intervals from 2023-11-14 00:00 UTC. In a separate whole-library run on each platform, Escape during clock preparation canceled after source verification. Both existing file hashes matched the pre-run values. No staging files remained. Check integrity verified all three items afterward.

The follow-up run used fresh profiles on both systems, the same native input and capture methods, and a separate CLI process. Inspected results agreed on Windows and Ubuntu.

- A folder preview started with one unverified path. After the CLI loaded revision A, we replaced the synthetic input with B and registered the folder again. The open preview reported **Changed** and retained A. With a second preview showing A, we loaded B through the CLI, restored A on disk and registered the folder again. Check retained B. Rebuild skipped all four entries for those two revisions.
- An unverified copy alone showed zero series. After flipping byte 33 of the shared M1 file, the first check verified the copy and clock and reported the M1 checksum failure. Preview again showed two protected entries. Whole-library rebuild repaired both shared files and left the four entries for the changed path alone.
- A recording with five complete MBO records and a truncated sixth reported **Unreadable** with the record number. The same check after a failed CLI load still reported **Unreadable**.
- The version-one writer from `3663404` prepared a 378-byte clock and 241-byte M1 file. A direct preview left SQLite byte-for-byte unchanged. The estimate and disk usage after catalog initialization both showed 619 B. Native preview marked both entries as legacy and disabled Rebuild. Check verified the original and explained both skips. Clear removed both files and left one recording and zero series.

Two recovery checks used new disposable stores on each platform. We inspected both native previews and results. The final Windows restart used UI Automation to invoke controls in the isolated process.

- The CLI from `e6a9c69` prepared two paths, then rescanned them after header changes. Preview showed one prior digest with its verification time unknown and another path with two unordered revisions. Check reported two changed originals and six verified files. Restoring the first original and rescanning let Rebuild replace both its files. It skipped the other four. An explicit load accepted the intended recording at the second path.
- After successful preparation, two replacements had a truncated sixth record. One kept its header and one changed it. Both CLI loads failed. Check showed two unreadable originals and four verified files. Preview retained both earlier digests and verification times. After restoring the exact bytes, restarting and rescanning, Rebuild verified both originals and rebuilt four files without a chart open. Check then verified all six items. Fresh CLI reads used zero original bytes, and later explicit loads accepted both valid replacements.

We also tested [recovery after interruption](../tests/TauTick.Adapters.Databento.Tests/CacheMaintenanceTests.Recovery.cs) in fresh disposable stores on Windows and Ubuntu. Native captures and separate CLI processes showed the same results on both systems.

- The CLI from `6fea49b` prepared a compatible 278-byte M1 file. A current load refreshed the older clock metadata before the offline baseline. During a native rebuild, a deferred SQLite constraint failed the commit after a 277-byte M1 replacement reached disk. The backup retained the original 278 bytes. With the source disconnected, a new process restored the original hash and returned the same three bars with zero original bytes read. We repeated this with a child exiting inside SQLite’s commit hook. Preview left both database and journal hashes unchanged.
- We cleared a 134-byte quiet-day clock and forced the same commit error during rebuild. **Preview again** showed **Interrupted rebuild** and enabled **Rebuild**. Check explained the retry. Rebuild worked both directly and after restart, and Check verified the original and clock. The other six series kept their hashes during the direct retry.
- A replacement had five valid ES records and an invalid NQ action on record six. Native Check reported an unreadable original. Separate ES, NQ and ES loads all rejected record six. Preview retained the prior digest. After restoring the original, restarting and rescanning, Rebuild replaced all four series without opening a chart. Check verified five items. Both contracts loaded with zero original bytes read.
- A child exited at the publish callback during ordinary preparation of a replacement recording. Disk accounting included 209 and 238 bytes of staging alongside 449 bytes of prior data. The next writer reclaimed both temporary files and left the prior 449 bytes intact. These checks simulated process exit and commit errors. Physical power loss was outside the test.

We checked [catalog identity and scope](../tests/TauTick.Adapters.Databento.Tests/CacheMaintenanceTests.Identity.cs) on both systems with separate synthetic stores, native keyboard and pointer input, inspected captures and fresh reader processes.

- The `3663404` writer prepared two revisions at one path. Before migration, whole-library preview reported four files totaling 1,044 B and left the database hash unchanged. The folder and single-recording previews showed only the two linked files totaling 425 B. The native **Whole library** view listed the other 619 B under **No recording path**. Check verified the one original and explained four legacy skips. Clear removed all four files. A separate process reported zero cache bytes and one verified registration.
- We changed the M1 instrument ID from 7 to 6 after opening a 655-byte preview. SQLite’s integrity check still passed. Native Check reported two verified items and one damaged item. After restart the 277-byte M1 file remained protected. Rebuild and Clear operated only on the 378-byte clock. Reducing the disk budget on a separate copy also retained the M1 file. Discovery reported no cached minutes and the reader refused the disputed entry. Restoring a matching catalog backup with the clients closed let Check verify all three items. A fresh reader returned three bars with zero original bytes read.
- We changed the first hex digit of the M1 catalog revision, then registered an identical copy in another folder. That folder initially listed zero series. Its first and second checks each verified the copy and clock and reported the damaged M1 entry. Both files stayed protected in that folder.
- In separate runs we changed the M1 index digest and coverage hash from SQLite blobs to text, preserving all 32 bytes. SQLite’s integrity check passed. Whole-library preview counted 827 B reclaimable and protected the remaining 277 B. Check reported six verified items and one damaged entry. Rebuild replaced all three eligible series and skipped M1. An independent folder also rebuilt its two files. The disputed file retained its identity, timestamp and contents. Restoring a matching catalog backup with clients closed allowed a fresh three-bar read with zero original bytes.
- We truncated the synthetic M1 file to zero bytes. Preview, Check and the skipped rebuild identified the cache path separately from the original recording. After moving just the known synthetic cache file outside the cache, **Preview again** and **Rebuild** restored both series. Check verified all three items. A fresh reader returned three bars with zero original bytes. In a separate store, an ordinary history read refused to overwrite the truncated file and gave the same recovery advice. After we moved that cache file aside, the next read repaired the series.
- The `e6a9c69` writer prepared a 163-byte recording, then rejected a replacement with five valid trades and a truncated sixth record. After upgrade, Check reported the unreadable original and verified the clock and M1 files. The saved chart displayed no bars. Fresh processes still reported `Changed` with the same verification timestamp. Preview showed the earlier revision with its time unknown. After we restored the exact original and rescanned, Rebuild replaced both files. Check verified all three items. A warm read consumed zero original bytes, and the same workspace reopened the chart after restart.

The [adapter regressions](../tests/TauTick.Adapters.Databento.Tests/CacheMaintenanceTests.cs) cover two folders, duplicate revisions, a pinned correction across midnight, active and late readers, failed staging, insufficient space, changed or unreadable inputs and warm reads after reopening. [Desktop tests](../tests/TauTick.Desktop.Tests/DataLibraryTests.cs) cover the dialog and retry state. [Gallery checks](../samples/TauTick.UI.Gallery/VALIDATION.md#cache-maintenance) use simulated results. No private recordings, physical disk-space measurements, screen-reader speech or Wayland checks were involved.

# Data Library

2026-12-27, TAU-51 working changes on `cb44470`, Debug, Avalonia 12.1.5. Both native runs used the [synthetic ESZ2023 recording](../tests/TauTick.Desktop.Tests/Fixtures/replay-price-history.mbo.dbn.zst), a malformed file and separate disposable profiles. From the regular workspace menu, pointer input opened the library. Typing absolute paths and pressing Enter added two folders. Rescan changed new files to unchanged and retained the unreadable file and recovery message after restart. Inspected native captures showed receive bounds, contract IDs and the distinct header-only and verified labels.

- **Windows 11 x64 build 26300, SDK 10.0.302, 100%.** A disposable startup hook set DesktopStorage.Root before opening the app. PID-scoped UI Automation and native input exercised the panel. With the synthetic M5 chart restored, Escape canceled discovery of 3,000 synthetic copies after visible progress. Restart retained the canceled folder. A pointer rescan reported 3,000 new entries. Wheel input on the exposed chart during the retry changed the displayed price detail. Closing the library retained the chart.
- **Ubuntu 22.04.5 x64 under WSL2, SDK 10.0.114, scale 1.** Private Xvfb, D-Bus, Openbox and XDG directories with PID-scoped AT-SPI and XTEST. With the same restored chart, wheel input revealed footprint rows while progress advanced through 12,000 distinct symbolic links to the fixture. Escape canceled the scan. After restart the two earlier inventories and canceled status remained. Rescan reported 12,000 new entries. Both platforms closed normally.

In separate native picker runs, Windows selected a folder containing one copy and GTK selected a directory containing two copies. The first GTK attempt stayed on Recent. Starting from Home and entering the absolute directory with Ctrl+L succeeded. On Linux, adding a file, changing a timestamp and removing a file produced one new, one changed and one missing row. Renaming the directory made the folder unavailable and retained all three rows. Restoring it and rescanning reported two unchanged and the single missing file.

**Windows path identity.** In a fresh profile, restoring the chart from `CaseFirst/Day.dbn.zst` and adding `CASEFIRST` showed one unchanged, verified file. Research Refresh showed one ESZ2023 source. Renaming the file to `DAY.dbn.zst` advanced its change time. Rescan reported one changed file and Research still showed one source. Restoring through `CASEFIRST/day.dbn.zst` verified the chart. The next scan showed the new spelling and one unchanged, verified file. SQLite held one registration and one file observation. In a separate adapter run with the same 568-byte fixture, the initial registration read 568 bytes. After adding and rescanning the differently cased folder, the warm M1 open read zero header bytes and zero original bytes. After the rename, the first load reverified the file and the next warm read again used zero bytes from the original.

[Adapter tests](../tests/TauTick.Adapters.Databento.Tests/FolderDiscoveryTests.cs) exercise measured header reads, competing paths, a sibling definition, unknown end, replacement, removal, retry, offline folders, catalog rebuild, overlapping scans, pin preservation and zero original bytes on warm reuse. [Desktop tests](../tests/TauTick.Desktop.Tests/DataLibraryTests.cs) check the modeless window and shared registrations. See the [native gallery checks](../samples/TauTick.UI.Gallery/VALIDATION.md#data-library). These synthetic counts exercise progress and cancellation. They do not measure throughput for distinct full-size days, network disconnect latency, physical DPI or screen-reader announcements.

# Cached overview measurements

TAU-50, 2026-12-23 to 2026-12-24. Compared `970877d` with working changes on Windows 11 Pro
10.0.26300, Ryzen 7 2700X, 32 GB RAM, NTFS, .NET SDK 10.0.302, Release.
The [regular chart loader](local-history.md#regular-chart-overviews) opened private
ESZ6 MBO recordings from 28 October 2026 (228,180,060 compressed bytes) and
28 October through 26 November (26 files, 8,095,954,798 bytes including the
first day). The day produced 276 priced M5 bars and the month 6,012 in both builds.

| Selection and operation | Before, ms | After, ms | Before, bytes read | After, bytes read |
| --- | ---: | ---: | ---: | ---: |
| Day, empty cache | 12,489 | 14,307 | 977,895,810 | 808,929,479 |
| Day, repeat open | 1,859 | 83 | 397,739,803 | 131,656 |
| Day, second pane alongside first | 1,367 | 47 | 397,739,803 | 131,656 |
| Day, fresh process restore | 2,656 | 477 | 397,939,310 | 255,949 |
| Month, empty cache | 352,689 | 409,941 | 28,758,959,190 | 28,754,036,735 |
| Month, repeat open | 21,793 | 460 | 8,110,254,007 | 2,444,860 |
| Month, second pane alongside first | 13,945 | 353 | 8,110,254,007 | 2,444,860 |
| Month, fresh process restore | 19,353 | 1,221 | 8,121,348,768 | 5,859,974 |

Each row is one observation. The repeat and second-pane opens met the
provisional 500 ms day and 2 s month goals. Three additional fresh processes
restored the day in 552, 460 and 516 ms and the month in 1,067, 951 and 928 ms.
A second day trial with fresh caches took 13,391 / 1,724 / 3,044 ms before
and 11,902 / 67 / 577 ms after for cold, repeat and restore, with the same
byte counts. M5 day restore missed the goal in three of five runs.
Opening the baseline cache
with the changed build took 713 ms (578,400 bytes) and 1,326 ms (16,268,110
bytes) respectively. These older entries still need the end of each clock.

**Method.** A disposable native Avalonia host used a private Windows desktop
and a separate application cache per build and selection. It mounted a production
`ChartDocument` and `ChartView` in a 1200 × 760 window, supplied local paths
through the picker interface and selected ESZ6 automatically if prompted.
It timed the session open, layout, synchronous software raster of the chart
and a background-priority UI dispatch. For repeat open it closed the first
document and opened a new document and view. It serialized the captured
chart state and timed `RestoreAsync` through the same raster and dispatch
in a new process. A separate two-column run opened the same warm selection
in a second pane while keeping the first chart mounted in the other half
of the window. Timings exclude process startup,
workspace shell construction, human input and physical presentation.
Windows `GetProcessIoCounters` read transfer deltas include the catalog, cache
and unrelated process reads. They do not measure physical disk traffic.

Cold preparation still verifies each recording, decodes it and validates
the published series. The first cold runs were slower with the change.
Other builds and tests overlapped some runs and OS caches were not flushed, so the
observations cannot isolate a cold regression or speedup. Warm work includes
metadata and contract checks, M1 index and block validation, six projections,
chart publication and rendering. Fresh processes also pay initialization costs.
The first trial preceded a follow-up guard for initially close footprint
views and a refactor of final-clock selection. The second day trial and
two-column run included both. The timed M5 views were fitted without a
saved replay range.

## Choosing the persisted timeframe

Using the baseline cache, a separate Release experiment compared the extra
cost of M15 once the final M1 contributions required by the other widths
were in memory. It called `HistoryProjection.Bars` per UTC day with those
contributions, clocks and coverage. The alternative read one prepared binary
file per exact selection, checked SHA-256 and reconstructed intervals with
decimal OHLCV, coverage, closure, correction and contributor indexes into
the ordered sources. Both matched the shared reader on all 96 and 2,880
intervals, including missing dates. Medians of 30 runs after five warmups
were 0.30 ms direct versus 0.92 ms derived for the day, and 2.19 ms versus
35.23 ms for the month. The direct files added 9,216 and 230,064 bytes.
This optimistic prototype excluded catalog lookup, creation and invalidation.

In a separate fresh-process M15 restore check, the new cache opened only M1
for each of the 26 inputs. The baseline cache also opened each clock. Neither
reported verification, decode, repair or trade access. All 92 priced day
intervals and 2,004 priced month intervals matched the shared M15 reader,
which reported zero original bytes. With counters enabled and other work
running, the new-cache day took 1,234 ms and the month 987 ms. Three more
fresh day restores after the main test runs took 471, 458 and 447 ms,
each reading 255,949 bytes.

Keep the existing M1 series. Saving about 33 ms on this month would require
tracking the exact ordered revisions, contract and bar definition for another
stored result. Deriving from each selection's final contributions includes
next-day corrections without invalidating neighboring cached files.

## Cached overview checks

[Synthetic desktop tests](../tests/TauTick.Desktop.Tests/RecordingSelectionTests.History.cs)
observe verification, decoding, preparation and series opens. They remove
clock files after preparation, reopen the selection and restore M15 with a
viewport and anchored VWAP. They also replace and rewrite an input while
preserving size and modification time, check the preceding day's corrected
bar, distinguish quiet and missing coverage and defer footprint reads on a
restored close view. A saved Overview range with an evicted clock restores
before the record check. Playback verifies both saved record numbers even
on retry. [Group checks](../tests/TauTick.Desktop.Tests/ReplayGroupTests.cs)
cover restore and a member leaving a failed group. A blocked clock read
cannot override a newer pick, Overview or Play command.

Both native checks used the bundled synthetic ESZ2023 recording in Release.
On Windows a disposable host used a private desktop, the production main
window, a supplied picker result and automatic contract choice. Targeted
Win32 mouse and key messages opened the chart, changed M5 to M15 and
started range selection after a fresh-process chart restore. The restored
chart had no footprint or loaded boundaries. **Select range** loaded the
boundaries and displayed **Pick first candle** in the inspected software
render. This excludes the Windows system picker and physical input.

On Ubuntu 22.04.5 under WSL2, SDK 10.0.114, the production app ran on a
private 1440 × 1000 Xvfb display with Openbox, D-Bus and temporary XDG
directories. AT-SPI targets and XTEST pointer and keyboard input exercised
the GTK picker, contract choice, M5 to M15, wheel zoom, normal close and
restart. Inspected captures showed M15 candles at the restored zoom,
footprint rows after another wheel action and the range-selection prompt.
A second walkthrough saved the 12:00–12:15 UTC range in Overview, closed
the app and moved the synthetic clock file aside. On restart the M15
candles and range highlight were visible while the clock was still absent.
**Play** rebuilt it and advanced the displayed time to 07:00:01 EST.
All launches in these checks exited normally. This excludes Wayland,
physical DPI and Linux performance measurements.

# Shared history in regular charts

Checked 2026-12-23 for TAU-54 on `8aa607e` with working changes. See the
[workspace walkthrough](workspace.md#browse-several-daily-recordings) and
[shared reader](local-history.md#regular-chart-overviews). The TAU-39 timings
below describe the previous importer.

## Native Linux walkthrough

Ubuntu 22.04.5 under WSL2, .NET SDK 10.0.114, Release, Xvfb 1740 × 1120,
Openbox, private D-Bus and temporary XDG directories. Checks used AT-SPI
for controls, native pointer and keyboard input and inspected screenshots.
The inputs were synthetic ESZ2023, instrument 7. The first pane opened
`replay-price-history.mbo.dbn.zst`. The second selected 14 and 15 November
2023 in reverse filename order. Each daily file had one two-lot print per
minute. The second file also published seven lots at 139 for the nanosecond
before midnight.

- Saved both panes at M1 on the base build with zoom and anchored VWAP
  on the multi-file chart.
  Removed the disposable profile’s recorded-day cache before opening the
  workspace with the changed build. Both panes, timeframes, viewports and
  the anchored study returned. The 23:59 candle changed from high 111 and
  volume 2 to open 111, high 139, low 111, close 139 and volume 9. Both the
  regular chart and Research with the exact two paths showed partial
  coverage and the same corrected values.
- Checked **Fit**, wheel zoom, pan, both axis drags and candle hover. In
  the first pane, inspected footprint rows and selected 12:00–12:01 UTC.
  Played, paused and stepped. At record 22 the forming candle showed close
  101 and volume 8. **Overview** returned to close 99 and volume 21.
- Canceled a replacement in the second pane during loading. Both charts
  and the study remained available. Saved a named layout, reopened both
  selections with **Ctrl+O** at M5, switched the multi-file chart to M1
  and restored the layout. After a restart at paused record 5, inspecting
  price 99 showed bid 12 and offer 0. Stepping to record 6 showed 0 on both sides.
- The empty shared cache produced three clock files and three M1 files.
  Their sizes and modification times stayed unchanged through Research,
  warm opens and restart. No recorded-day cache was created.

## Native Windows check

On Windows 11 Pro 10.0.26300, a disposable .NET 10.0.302 Release host ran
the production application and Win32 window on a private desktop at 100%.
It loaded a temporary copy of the pre-migration workspace with only the
fixture paths relocated. Both UTC viewports matched the saved ticks.
Window render captures showed the single-file footprint and multi-file
VWAP. The host checked the corrected 23:59 candle, switched through all
five widths, returned to the M1 anchor and stepped the single-file range
to record 22. Volume was 8, VWAP matched the displayed bars and **Overview**
restored the full dataset with volume 21. The host called chart commands
directly. The Linux walkthrough covered the native picker and pointer input.

## Shared history tests and limits

[Selection tests](../tests/TauTick.Desktop.Tests/RecordingSelectionTests.History.cs)
count one preparation per selected revision across two panes, a final
Research read and restore. They compare all five widths with competing
and omitted sources in the catalog, verify independent OHLCV and coverage
expectations, withdraw a shared reader and check replay boundaries against
sequential import. Additional cases cover quiet coverage spilling onto an
omitted date, a final file with no end or receive timestamps, damaged
input during contract selection and saving a migrated anchor before
returning to its original width. A deliberate replacement keeps an
incompatible anchor unbound after restart. [Workspace replay tests](../tests/TauTick.Desktop.Tests/WorkspaceReplayTests.cs)
check cursor-limited candles and VWAP. Linked charts were checked by
[automated group tests](../tests/TauTick.Desktop.Tests/ReplayGroupTests.cs).

The full Release suites passed on Linux and Windows with 17 adapter tests
skipped on Windows. Windows pointer input, physical display scaling and
performance on private recordings were outside this check.

# Multi-day historical candles

Checked 2026-12-19 for TAU-39 on `1ff77f9` plus working changes.
See the [workspace walkthrough](workspace.md#browse-several-daily-recordings) and
[import contract](historical-candle-generation.md#multi-day-workspace-import).

On Windows 11 Pro 10.0.26300, Ryzen 7 2700X, .NET SDK 10.0.302, a disposable
Release host opened the production chart document and view in a native window.
Its picker supplied 26 local ESZ6 recordings in reverse order, 8,095,954,798
compressed bytes covering October 28 through November 26, 2026. A stopwatch
ran from Open through UI publication and rendering the fitted 1240 × 690 view
to an Avalonia bitmap. This excludes human picker time and process startup.
It does not measure compositor presentation.

| Daily cache | Elapsed | Process peak working set through render |
| --- | ---: | ---: |
| Empty | 53.51 s | 175 MiB |
| Verified reopen | 6.84 s | 176 MiB |

Each row is one fresh process with four import workers and cache version 8.
The reopen left all 26 daily entry timestamps unchanged. OS file caching and
other workloads were uncontrolled. The earlier [prototype](historical-candle-generation.md#windows-month-prototype)
used a different timing boundary. The fitted M5 chart showed 6,012 priced
candles with visible gaps. M1, M5, M30, H1 and H4 agreed on high 7,819.50,
low 6,898 and volume 42,833,008. This comparison checks consistency across
timeframes. An independent decode of the whole month was outside this check.

A separate Windows check used a private desktop and the production native
picker. Automation entered 21 synthetic paths in reverse order in the Windows
Open dialog. The workspace prompted once and automation chose ESZ3 from two
contracts. The host verified that the selection contained 21 recordings and
the M5 view fitted all 6,048 candles. The inspected bitmap showed the two-day
gap. All five timeframes had volume 18,144.

On Ubuntu 22.04.5 under WSL, SDK 10.0.114, a private Xvfb display and D-Bus
session ran the Release workspace at 100%. AT-SPI and native input selected
21 synthetic, two-contract daily files in GTK and chose ESZ3 once. Inspected
captures showed the fitted M5 chart with the two omitted days blank, individual
candles after wheel zoom and pan, and the historical-only status. Fit and
restart restored the full span. H4 showed 126 priced candles. Another restart
restored H4. Canceling a replacement with two local recordings retained the
synthetic H4 chart and all 21 saved paths.

Three further replacement attempts exercised file errors in the same Linux
workspace. The status popup named both recordings with truncated final
records in a three-file selection. It also named both cached recordings
with conflicting 2023 and 2033 definitions for ESZ3, ID 7. In a selection
with one valid file, a broken header and a truncated final record, the popup
identified both damaged files together. All three attempts kept the H4
chart and the original saved paths. These interactions used cache version 7.
On the next restart with version 8 the saved H4 chart reopened with both
gaps and all 21 paths. The cache contained 21 new entries alongside the 21
older ones.

A version 8 replacement check used the same 21 valid recordings plus three
damaged files. The status popup named the blank raw-symbol mapping, broken
header and truncated final record together. The H4 chart stayed visible
and the saved workspace retained all 21 original paths.

On restart, a 0.25 tick definition received one nanosecond after the first
recording began and a 0.50 amendment at the next UTC midnight prevented
restore. The status popup reported conflicting tick sizes, the chart showed
no bars and all 21 paths remained saved. After correcting the amendment to
0.25, the next restart restored ESZ3 at H4 with the two-day gap. All 21
daily cache timestamps were unchanged.

A separate Release host on the same Linux setup started eight simultaneous
chart restores from the saved 21-file H4 selection. Each chart waited for
its first header on a distinct named pipe. The process had four open header
readers. The other four charts canceled before any pipe supplied data and
kept all 21 saved paths each. Releasing the four readers restored 126 H4
candles per chart. Wayland and physical mixed-DPI checks remain open.

# Compact chart toolbar

Checked 2026-12-19 for TAU-38 against `7b3fceb` and the working changes.
See the [toolbar guide](workspace.md#chart-toolbar), [gallery record](../samples/TauTick.UI.Gallery/VALIDATION.md#compact-chart-toolbar)
and [study checks](indicators-validation.md#compact-toolbar-and-study-status).

## Native measurements

A disposable Debug host ran the production MainWindow, Dock controls, chart,
replay and workspace store with a private layout. It supplied client sizes and
repeatable starting states, including the selected recording, timeframes,
studies and exact record positions. It logged the difference between the top
of ContentTabs and BarChart in the same window's logical coordinates, plus
chart bounds, selection, cursor, viewport and pin. The measurements include
the 39 DIP header, one DIP Dock border and 32 DIP toolbar. A real grouped
selector measured 24 DIP, with two more DIP of Dock borders. Its chart started
at 98 DIP and a single-chart sibling stayed at 72.

The input was a local copy of [the invented recording](../tests/TauTick.Desktop.Tests/Fixtures/replay-price-history.mbo.dbn.zst),
ESZ2023 ID 7, 2023-11-14. For the before/after comparison use M5, pick the
12:00 UTC candle and pin 99 at completed record 5. All distances are DIP.

| Linux X11 at 100%, client | Overview before | First click before | Pinned before | All three after | Chart area after |
| --- | ---: | ---: | ---: | ---: | --- |
| 1200 × 800 | 227 | 281 | 327 | 72 | 1198 × 727 |
| 560 × 632 | 287 | 356 | 387 | 72 | 558 × 559 |
| 560 × 380 | — | — | 379 | 72 | 558 × 307 |

At the shortest size the baseline pinned chart had zero height. Dashes mark
unmeasured baseline states. Native runs used Avalonia and Dock 12.1.5. Windows
11 Pro used .NET SDK 10.0.302, PID-scoped UI Automation, native mouse input
and SendKeys. Ubuntu 22.04.5 under WSL used SDK 10.0.114, an isolated 2800 × 1900
Xvfb display, Openbox, D-Bus session and temporary profile. AT-SPI located
ordinary controls and XTEST supplied pointer and keyboard input.

| Native run | Actual single and split clients (DIP) | Two chart widths after dragging at 560 | Top of each ungrouped chart |
| --- | --- | --- | --- |
| Linux 100% | 1200 × 800, 560 × 632, 560 × 380 | 320 + 232 | 72 |
| Linux 200% | 1200 × 800, 560 × 632, 560 × 380 | 319 + 233 | 72 |
| Windows 100% | 1200 × 800, 560 × 632, 560 × 387 | 323 + 229 | 72 |
| Windows simulated 200% | 1200 × 603, 560 × 603, 560 × 381 | 320 + 232 | 72 |

Equal splits at width 560 gave 276 DIP per chart. Windows constrained some
heights when requesting 800, 632 and 380. The available Windows displays ran
at 96 DPI. A test-only WM_DPICHANGED at 192 DPI on the owned native window
gave RenderScaling 2, a 64-pixel toolbar and a 144-pixel offset. Popup windows
could still use the monitor scale. Physical 200% Windows, exact missing Windows
client heights, mixed-DPI transfers, Wayland and GPU performance are unverified.
Linux 200% used the Avalonia scale override on X11.

## Input and inspected captures

The following are representative checks across the runs. The capture names
refer to inspected local PNGs kept outside Git. The full interaction sequence
was not repeated at every size and scale.

- Linux 100% captures `latestOverview`, `latestFirst`, `latestPin` and
  `latestError` showed the same 558 × 307 chart at 560 × 380. Play worked
  after one click. Adjust start moved the left endpoint to 11:55 and Adjust
  end changed the exclusive end to 12:00. Changing the disposable file made
  verification fail with the original candles still visible. The status
  popup offered the full reason and file action. Restoring the bytes and
  retrying Play worked at Linux 200% (`lfail`, `lpause`).
- At M1 [12:00, 12:01) UTC the Linux pin and Step checks at 99 showed 12 bid
  and zero offered at record 5, then zero on both sides at 6 with identical
  exchange timestamps. At 25 both were unavailable. Invalid seek text exposed
  the error, and 12:00:55Z reached 30. The open history showed distinct rows.
  Selecting 5 again paused at that exact event. With the pointer picker at 200%
  the new pin snapped to 98.25. Clear and exact entry worked as well.
  With the history open during playback at 200%, both charts advanced
  from 25 to 30. Selecting 5 paused both. Step from the peer's menu took
  both to 6. Inspected `badseek`, `seek`, `history30`, `pickhistory2`,
  `liveRows` and `read25`.
  The baseline `baseleak` showed the widget chooser in a blank selection.
  Restricting Dock's empty-pane template to actual empty models eliminated
  that match. New Tab still offered both genuine choosers.
- A linked M1 pane kept its pin and two VWAP instances. Its M5 peer stayed
  unpinned. Step through the right pane's overflow advanced both to 22.
  Escape from that menu left the selection, cursor and view unchanged.
  Linux 200% restart restored the moved 319 + 233 split, both charts paused
  at 5, the two studies and the original pin. Inspected `ls2` and `lmenu2`.
  Opening synthetic ESZ5 minute CSV through the native picker in a grouped
  pane gave fixed M5, two partial candles, unresolved year and the explanation
  of unavailable MBO features (`csv`, `csvinfo`).
- Linux 100% used Ctrl+O, Ctrl+I and Ctrl+0 in the split, including after
  tab switching and detach. File prompts were canceled. Indicator windows
  identified the chart. At 200%, zooming both charts and pressing Ctrl+0
  in each restored only the focused viewport. Pointer input also reordered
  tabs, moved the window by its header and maximized and restored it.
- Windows inspected `whistory`, `wm1`, `wlatest`, `wlatestLinked`, `w2range`,
  `w2seek` and `wlatest2`. Native actions included a two-candle M5 replay
  [11:55, 12:05), pinned history, linked Step from 5 to 6, Play and Pause.
  A second check after correcting a horizontal shift found Play and Pause
  at the same UI Automation bounds, including in the right split at scale 2.
  On restart at 100%, the 320 + 232 split and record 9 were intact.
  Ctrl+I showed the two VWAP instances in the M1 manager and none on M5.
  Ctrl+O raised the grouped replacement prompt in both panes. Cancel kept
  the linked charts intact (`winrestored`).
- At an extreme 145 DIP pane width on Linux, Play and Pause still shared a
  position. The compact toolbar scales down below 180 DIP. The symbol reduced
  to its first character with the full name on the button. The chart's existing
  request to enlarge the plot was itself cut short at this size. Dragging back
  to 277 DIP showed the full symbol and pin price (`tiny2`, `latest2`).

### Keyboard and recovery recheck

The TAU-38 follow-up used the same Debug host and recording. A synthetic
ESZ5 CSV supplied every minute from 09:30 through 09:34 and 09:40 through
09:44 UTC on 2025-09-22. The two complete M5 candles left the middle slot
empty and the toolbar warned of incomplete coverage. On Linux and Windows
at 100%, keyboard checks opened and dismissed the read-only timeframe,
target and status popups. On Linux, Ctrl+O from the missing recording's
status opened the native picker. After canceling, the status still named
`absent.mbo.dbn.zst` and offered a replacement. Inspected `lmissing`,
`lback`, `ltimeEnter`, `ltarget`, `lstatusAgain`, `wtime`, `wtarget` and `wstatus`.

In the split, Enter started the M1 interval at 12:00 UTC and a second Enter
paused at record 6 on both systems at 100%. Ctrl+I from a popup in each
pane opened managers with distinct chart IDs. On Linux, Ctrl+0 from price
inspection and the other instrument popup restored only the corresponding
zoomed viewport. Ctrl+O from price inspection opened the picker. Linux at
200% and Windows at simulated 200% resumed and paused at record 9. Both
charts stayed 72 DIP below the tabs. Inspected `lplay`, `lpause`, `lfit`,
`l2status`, `l2paused`, `wplay`, `wpause` and `w2pause`. Headless tests
cover the complete shortcut matrix and moving focus during preparation.

On Linux X11 at 100%, a disposable Debug host delayed a synthetic ESZ5 CSV
read until Enter opened Chart status. The production reader loaded 120
minutes from 09:30 UTC on 2025-09-22. With all 24 M5 candles present, the
popup closed and Enter opened the same chart's **…** menu. Omitting
09:35–09:39 kept the popup open with **Incomplete coverage** until Escape.
The compact gallery repeated the focus handoff with a synthetic loading
message. Inspected `complete-loading`, `complete-returned`, `complete-menu`,
`gap-warning`, `gallery-loading` and `gallery-returned`. Moving focus elsewhere
before the message cleared was checked headlessly. Windows coverage of this
transition was headless only.

Focused [presentation tests](../tests/TauTick.UI.Tests/PresentationTests.cs)
cover refresh without dispatch, open history updates, whole price labels,
availability, focus return and stable Play/Pause placement. Desktop regressions
cover all three requested client sizes, moved splitters, Dock template matching,
the historical view during preparation, footprint status changes, repeated
study updates, tied records and restored positions. The tests use controlled
state to check short-lived transitions that screenshots cannot reliably sample.

# Content tabs and workspace replacement

Recorded 2026-12-13 for TAU-37 on base `45384688` plus the working changes.
The [walkthrough](workspace.md#save-and-load-workspaces) uses one active layout.
For each native run a disposable version-2 layout named its tab `Workspace 1`
and referenced a local copy of the [synthetic MBO recording](../tests/TauTick.Desktop.Tests/Fixtures/replay-price-history.mbo.dbn.zst)
by length, SHA-256, ESZ2023 and instrument ID 7. Both runs used scale 1.

## Windows content tabs

On Windows (.NET SDK 10.0.302) a disposable host launched the production
`MainWindow` with its normal themes and a temporary workspace store. UI
Automation, native pointer and keyboard input and inspected captures showed
one **Chart 1 · ESZ2023 · M1** tab. After saving **Beta** and pausing replay
at record 9, dismissing **New Widget** kept the layout. Choosing **Chart**
added a right chart. Dragging the divider to about 59/41 kept the left cursor.
Ctrl+I opened the manager with the right chart focused. **New Tab** opened
equal panes. After choosing Chart on the left, the right chooser stayed visible.

Shift+F10 and Detach moved the partially filled tab to another window. Saving
**Alpha** there captured both windows. Cancel and an invalid named layout
preserved an unsaved rename. Loading **Beta** returned to one window. A
missing recording was identified by filename. **Alpha** and a subsequent
exit and restart recovered both windows, the split, empty chooser and paused
record 9. Arrow keys and Enter loaded a named layout. Browsing to malformed
JSON through the Windows picker kept the current layout. A two-chart group
retained its selector across restart and both charts were accessible.

## Linux content tabs

The native Desktop executable ran in WSL Ubuntu 22.04 x64 (.NET SDK 10.0.114)
on a private Xvfb display with D-Bus, Openbox and temporary XDG directories.
AT-SPI, native pointer and keyboard input and inspected captures verified
the single legacy tab, dismissing the submenu, a right chart, Ctrl+I, divider
drag to about 57/43, two equal choosers, independent left selection, tab
switching and keyboard detachment. Saving **Alpha** in the detached window,
canceling, trying an invalid layout and switching to **Beta** and back
preserved the expected window counts and selections. The missing recording
showed its filename. Restart recovered both windows, the resized split, the
empty chooser and paused record 9. Arrow keys and Enter loaded **Alpha**.
The GTK picker opened malformed JSON without replacing the arrangement.
Both grouped charts were accessible again after restart.

## Grouped focus, pane proportions and exit during load

The 2026-12-13 follow-up used the same base with the review fixes, new
disposable profiles and the same synthetic MBO fixture. A version-2 layout
grouped Charts 1 and 2 on the left with Chart 2 selected and the MBO recording
open there. Chart 3 on the right had focus. Known chart IDs and the ID prefix
in the indicator manager title identified the Ctrl+I target.

- **Windows.** The temporary store host above ran the production window at
  scale 1. UI Automation and native input confirmed that switching tabs and
  returning kept the right chart targeted. Closing it through **Chart → Close
  chart** left Chart 2 visible beside a chooser. The active snapshot recorded
  Chart 2 at workspace and tab level and group index 1. Ctrl+I targeted Chart 2
  after restart. Refilling the chooser, dragging the divider and splitting
  the right pane gave widths of 794, 199 and 199 DIP in a 1200-DIP window.
  Restart, Shift+F10 detachment and dragging the tab back to the original
  window kept Ctrl+I on the rightmost chart.
- **Linux.** The production executable ran on a fresh WSL Ubuntu Xvfb display
  with a private bus, Openbox and temporary XDG directories at scale 1.
  AT-SPI and native input confirmed Ctrl+I on Chart 3 after switching tabs,
  Chart 2 after closing Chart 3 and Chart 2 again after restart. The refilled,
  resized and split layout had the same three widths before and after restart.
  Ctrl+I followed the rightmost chart through keyboard detachment and a
  pointer transfer back to the original window.

On each platform the saved shares were 2/3, 1/6 and 1/6. Inspected captures
showed the grouped chart, the empty right pane after close, the three-pane
layout and the final save recovery controls. From the detached window, we
opened **Load workspace**, requested **Exit application** on the original
window and confirmed the load. A directory occupying the backup path forced
the final save to fail. The replacement stayed open and offered **Retry**
and **Close without saving**. Removing that obstacle and choosing **Retry**
saved the replacement and exited with code 0. Both restarts showed the loaded
tab. Repeating the overlapping commands with a writable backup path saved the
other layout and exited directly with code 0.

Two further native Linux runs exercised the title-bar close after a failed
exit. Each started with two synthetic windows on a private Xvfb display. After
the queued exit reached the blocked backup path, one run used **Save workspace**
and the other used **Load workspace** to recover. With a load dialog open in
the right window, we closed the left window and canceled the dialog. In both
captures the right window remained open with its widget chooser. Closing it
then exited with code 0. Windows covered this sequence in headless tests.

## Automated coverage and limits

The final Desktop suite passed **258 tests** on both Windows and WSL Ubuntu.
Both cases for title-bar close after recovery failed before the correction
and passed afterward on Windows. The shared UI suite passed **11 tests** on
each platform. The Windows Release Desktop build passed
without warnings and its output contained no HotAvalonia, runtime XAML loader,
gallery or synthetic fixture binaries.

The [layout tests](../tests/TauTick.Desktop.Tests/WidgetLayoutTests.cs) cover
legacy captions and explicit renames, grouped selection with no separate
focus field, independently targeted choosers, transfers, resizing and Ctrl+0.
The [menu test](../tests/TauTick.Desktop.Tests/WorkspaceMenuTests.cs) saves
and reopens a split with VWAP and a replay group, checks disposal during Play,
compares the verified reference, viewport, timeframe and cursor, then restarts
with the recording removed. One Windows run reported an unexpected active chart.
The test now waits for both window contents, focuses the actual chart before
saving and checks the saved IDs. A separate failing legacy case led to using
the saved active chart consistently for Dock and keyboard commands. The final
suites passed after these changes. Native replacement used paused playback
and preceded the final legacy focus correction. A final native startup check
on each platform set the workspace's active chart to Chart 2, the group index
to Chart 1 and the tab focus field to null. Windows UI Automation and Linux
AT-SPI both reported Chart 2. Both exit snapshots saved Chart 2 for the
workspace, tab and group.
Additional Avalonia headless cases exercise the chart close fallback, keyboard
and pointer selection after tab moves, same-axis and nested splits after a
divider drag, and application exit during a load in another window. They cover
load cancellation, retry and discard with a two-window replacement, and the
separate effect of a title-bar close.
The [gallery record](../samples/TauTick.UI.Gallery/VALIDATION.md#content-tabs-and-widget-chooser)
covers shared controls and markup reload.

Physical mixed-DPI displays, Wayland and native **Close without saving** remain
unchecked for this change.

# TAU-13 integrated header validation

Recorded 2026-11-21. The [walkthrough](workspace.md) describes the compact header,
context actions and automatic arrangement persistence. Earlier records below are
historical; they do not establish acceptance of the current header.

## Automated checks

On Windows (.NET SDK 10.0.302), locked restore, the affected Debug builds and the
Release desktop dependency build passed without warnings/errors. Focused suites
passed **9 UI tests and 61 Desktop tests**. The same focused suites passed on WSL
Ubuntu 22.04 x64 (.NET SDK 10.0.114), using separate Linux build artifacts.
Release output contains no HotAvalonia, runtime XAML loader, gallery or synthetic
fixture binaries.

New regressions cover compact overflow with twelve long tabs and reachable caption
controls/+, exact inactive-tab context targeting, rename cancellation and blur
focus including the owner's synchronous refresh and the next tab's click/Tab input,
Shift+F10 press/release with and without a platform-registered gesture, saved
maximized geometry and normal resize followed by external maximize/header restore,
detach retaining chart identity, Menu chart targeting, application exit
queued behind persistence, multiwindow save failure with Retry or Close without
saving, exiting while startup restore is queued, and automatic restart retaining
window/tab identities and selection.
Saved normal bounds also survive a native restore that reports the constructor's
default dimensions, through both the caption and native state-change paths.
Existing tests exercise input verification/recovery, indicators, pending imports,
tab transfer/cancellation and compatibility with named stored layouts. No market
adapter or calculation behavior changed; those suites were not rerun.

## Native Windows and Linux checks

Windows native UI Automation and real pointer/keyboard input exercised the gallery
at 560 and 1040 DIP and the production MainWindow at 560 and 1200 DIP, scale 1.
An external harness supplied an isolated WorkspaceStore to the production window;
no personal settings were used. Inspected captures show the shared first-row tabs
and compact chart controls. Native actions covered context rename, Shift+F10,
overflow and +, blank-header drag/double-click, minimize/maximize/restore, edge
resize, Alt+Space and keyboard maximize, and Win+Left snapping. Border-only Win32
chrome required retaining WS_SYSMENU through Avalonia's public style callback.

The production Windows walkthrough loaded an invented three-bar ESZ5 CSV through
the real picker, detached the loaded tab, cancelled a transfer with Escape, moved
the tab between windows, and opened Fit/Indicators from header keyboard focus.
Exit saved two windows and three tabs; restart restored their membership and the
verified synthetic input. The full contract year and instrument/timeframe/UTC/
coverage summary remained visible at the compact size.

Linux used native Avalonia X11/Skia on WSL Ubuntu 22.04, private Xvfb 2400x1800,
Openbox, a separate D-Bus session and temporary XDG profiles. AT-SPI targets and
XTEST input exercised the real GTK picker with the same invented bars, context
rename/detach, blank-header drag and double-click maximize/restore, caption
buttons, application exit and restored windows/input. Normal 560/1200 DIP and
maximized rendering were inspected. At `AVALONIA_GLOBAL_SCALE_FACTOR=2`, the
restored loaded chart, compact 560-DIP client width and maximized window were
also inspected and caption/Menu actions exercised. This is a virtual scale
override, not physical high-DPI evidence. Normal application shutdown returned 0.
The initial claim that the X11 TitleBar role alone handled double-clicks was not
reproducible and is superseded by the corrected checks. `WindowDragRegion` now
recognizes clicks before starting a native move. Repeated native checks in both
Desktop and Gallery verified maximize/restore from the reserved area and unused
strip, drag movement, retained focus after rename-by-click or Tab, and Shift+F10.
The gallery was checked at scales 1 and 2. A saved maximized production window at
scale 2 restored its normal 560x632 DIP client size and retained it through another
double-click maximize/restore cycle. The implementation waits for native state
and decoration updates before restoring geometry; immediate resize had lost an
inset on each cycle. Native tab-drag cancellation also left the window in place.

The latest correction checks used a complete Windows Shift+F10 press/release on
the focused inactive gallery tab: Rename/Detach/Close remained visible after release.
On Linux, after a header maximize/restore cycle, a native resize/move established
a 560x464 DIP client area. Alt+Space then maximized the window; header Restore
returned the same client size and position. A saved maximized window at scale 2
restored its 560x464 DIP client area and retained it through another double-click
maximize/restore cycle. Captures were inspected and owned applications exited 0.

A two-window normal startup at scale 2 exposed an older initial-sizing race:
the main host could return to its initial 1182x800 DIP size after applying saved
560x632 DIP bounds, while the detached host restored correctly. Restoration now
waits for Avalonia's Loaded dispatcher phase while retaining persistence ownership.
Repeated native launches, including a restart from the application's saved file,
restored both 560x632 DIP client areas with reachable header controls. This timing
regression needs native X11 checks; headless tests cannot emulate its configure
events. The focused startup-exit test covers persistence ownership during the wait.

Windows saved-maximized startup was checked at normal sizes 640x480 and 560x623
DIP. Both the caption Restore action and Alt+Space → Restore retained the saved
size and position, and the next exit persisted those same normal bounds. A full
560x623 normal → maximize → exit → restart → Restore cycle also retained them.
The shared header retains pending saved geometry for native restore actions on
both platforms. Linux normal two-window startup and saved-maximized restoration
at scale 2 were rechecked after this change.

Fixtures, profiles, drivers, logs and captures stayed outside Git. The shared
[gallery record](../samples/TauTick.UI.Gallery/VALIDATION.md) covers reload checks.

## Remaining native scenarios

- Physical high-DPI Windows, mixed monitors, monitor removal, scale transitions
  and a full Linux desktop/Wayland session remain unverified.
- Linux cross-window pointer transfer, edge resize/snapping and the full shortcut
  walkthrough were not repeated in this native pass; focused tests and Windows
  input checks do not establish those Linux scenarios.
- Save failure/retry/discard and pending-import ownership have automated coverage;
  native filesystem failure injection and native pending-import transfers were
  not exercised. No new performance measurements were made.

# TAU-11 window/tab validation (historical)

Recorded 2026-11-09. TAU-11 replaces the independently active workspace-tab model
with one workspace containing native windows and movable content tabs. The
[walkthrough](workspace.md) describes the current behavior. Cross-platform native
acceptance remains incomplete because Windows was unavailable.

## Automated checks

.NET SDK 10.0.114, Avalonia/Dock 12.1.5, Ubuntu 24.04 x64. Locked solution restore,
Debug solution build and Release solution build passed with zero warnings/errors.
The full Release run passed **219 tests**: MarketData 25, adapter 99, Charting 42,
Desktop 47 and UI 6. After adding three legacy-name recovery regression cases,
the affected Desktop suite passed **50 tests in both Debug and Release**; the
other suites were unchanged.

Focused checks cover:

- Empty tab creation and active-chart clearing; cross-window insertion and sibling
  ordering, same-window reorder and last-tab replacement.
- Stable chart/document/dataset identity, explicit year, viewport, settings and
  pane proportions across transfers and host recreation. Moves preserve pending
  import tokens; actual close cancels only affected work and rejects late results.
- Receiving-window command/picker ownership, normal tab clicks after restoration,
  routed Escape cancellation, and ordinary/empty/native-window close policies.
- Named layout replacement from a receiving window; prior document disposal and
  host removal; restoration of window/tab membership, selection, empty tabs,
  chart inputs/settings/ranges and internal panes.
- Compatible v1 migration, including separately floating charts, with source-file
  preservation until save and backup retention. Invalid containment, duplicate
  ownership, invalid selection, corrupt JSON, unsupported chart types, missing or
  changed inputs, and rejected/unavailable feature settings remain recoverable.
- Indicator integration: study identity/configuration and verified CSV inputs
  survive transfer and persistence. Tests retain identified invented CSV/bar
  fixtures; they do not use downloaded market data.

No new performance or physical monitor measurements were made. The older TAU-8
and CSV viewer results below are historical, rather than current platform evidence.

## Native Linux checks

Ubuntu 24.04 x64, Linux 6.8.0-147-generic, Avalonia X11/Skia software rendering,
Openbox, private 2400×1800×24 Xvfb screens, separate D-Bus sessions and temporary
XDG profiles. Application scale was 1. AT-SPI identified ordinary controls;
XTEST supplied real keyboard/pointer input. Native captures were opened and
inspected. This was the actual desktop application, not Avalonia.Headless.

Observed:

- Real A/B/C drag sequence: C tore off into a normal window with +; + created
  empty D; B inserted between C and D; D reordered to the front; B moved back.
  Saved membership was A/B in the first window and D/C in the second.
- Beginning/header/gap and free-strip drops in both directions, including a third
  window containing only an empty tab. Insertion feedback appeared during drags.
  Escape cancellation kept tab identities and membership/order unchanged.
- An explicitly synthetic three-bar CSV loaded through the native GTK picker with
  year 2025. VWAP was added using the indicator manager; wheel zoom changed the
  viewport. After a populated-tab drag, saved chart identity, input reference,
  year, range and indicator settings were exactly equal to the pre-move state.
- A two-chart horizontal split was created through native controls. Its saved
  tree and both chart descriptors remained identical after moving the content tab
  to another window; both panes were inspected in the receiving host.
- The receiving chart opened/cancelled a GTK picker and reopened its indicator
  manager. X11 transient-parent hints associated both with the receiving native
  window. Ordinary tab selection continued to expose the intended chart.
- Two differently named layouts saved and loaded through application controls.
  The first removed the second's Extra tab; the second restored it. Prior native
  hosts were replaced, with two windows remaining after each load.
- Exit application returned process code 0. Restart restored both windows, tab
  membership/selection, the synthetic chart, input reference, zoom and VWAP settings.
  Saved chart state matched the prior named layout. Closing an empty third native
  host left its two sibling windows alive; Exit application then closed them.
- A malformed v1 file containing a floating chart and a null tab name opened
  a safe workspace with a recoverable explanation. Its bytes remained unchanged
  until save, then were retained in .backup; normal exit returned 0. Regression
  cases also cover empty and whitespace legacy names.
- The native gallery's toolbar scene used the same production tab strip. Selection,
  +, real drag reorder and keyboard activation were exercised. Changing its AXAML
  minimum height from 38 to 44 was observed in the same process, then restored;
  + and keyboard input still worked after reload. Gallery close returned 0.

Disposable profiles, drivers, saved snapshots and captures are in
`/tmp/tautick-tau11-native/`, `/tmp/tautick-tau11-gallery/` and
`/tmp/tautick-tau11-recovery/` on this machine.
They are ephemeral evidence, outside Git and independent of deterministic tests.

## Outstanding checks

- Windows native tab drags, focus/dialogs, save/load and close behavior were not
  available in this environment. No Windows or complete cross-platform acceptance
  is claimed.
- Physical multi-monitor, unavailable physical monitor, high/mixed physical DPI,
  Wayland/portal and GPU/presented-frame performance checks remain unverified.
  Automated reachability tests and one-scale Xvfb input do not establish these.

---

# Historical TAU-8 workspace validation

Recorded 2026-11-08. These results apply to the workspace implementation, not the
older CSV viewer's Windows acceptance record. Cross-platform interactive acceptance
is **not complete**.

## Automated checks

Pinned SDK 10.0.114; Avalonia and Dock 12.1.5. Locked solution restore and Release
build passed with zero warnings/errors. The affected suites pass after corrections:

| Suite | Passing tests |
| --- | ---: |
| MarketData | 25 |
| Databento adapter | 99 |
| Charting | 42 |
| Desktop | 32 |
| Total | 198 |

The final full Release solution test run passed all 198 tests. The final Release
solution build passed. The standalone desktop native host's locked
restore and Release build passed. The native X11 smoke script mapped the 1200×800
main window and normal `WM_DELETE_WINDOW` shutdown returned exit code 0; it now uses
an isolated settings profile. No new performance/FPS measurements were made.

Workspace tests use invented CSV bytes and temporary files. Coverage includes:

- Same document/dataset/range/settings across split, tab, chart float and whole
  workspace moves; actual close notifications and participant disposal.
- Active-chart targeting, including an inactive workspace whose last active chart
  is floating across save/restart; queued presentation activation cannot replace the
  saved target, and closing during layout presentation cannot reactivate disposed
  charts; local fit/error retention, independent cancellation and
  ignored late results; native-host close policy and empty host collections after
  application close.
- Tab order, split proportions, active identity, floating layouts, input hashes and
  settings round trips; redocking restored chart/workspace hosts removes the host.
- Missing/changed CSV refusal and explicit replacement with a new contract year;
  queued input references and rejected feature settings survive a save.
- Unsupported view type, corrupt JSON, invalid containment, duplicate ownership,
  invalid active index and retained backup file; absent-monitor/scaling geometry
  calculations. Simulated screen tests are not physical monitor evidence.

Existing navigation/inspection, exact-value CSV, picker cancellation, failed
replacement retention and reader/resource tests remain in place. Adapter parsing
and MarketData invariants were not changed.

## Native Linux environment and observations

Ubuntu 24.04.5 x64, Linux 6.8.0-147-generic, Avalonia X11/Skia with software rendering,
Openbox, private Xvfb screen 2400×1800×24, separate D-Bus session and temporary XDG
profile. No physical monitors were attached to this session. AT-SPI located ordinary
controls; XTEST supplied pointer/keyboard input and screenshots were inspected.
Some moved Dock tab peers were absent or had zero bounds in AT-SPI; visible Dock
chrome and current native window bounds were used for those drag gestures. This
was not a browser or Avalonia.Headless run.

Two chart documents opened the real public reference independently via native GTK
pickers with explicit year 2025: ESZ5, 960 M1 bars, coverage 2025-09-22 [00:00,16:00)
UTC. The external file was verified as 107363 bytes, SHA-256
`cab4d4c81f7c8ac1ae1c109614f892ac22886ea14f49cbdbbeb68aaa1309d1d7`.
Market data, profiles, disposable scripts and captures stayed outside Git.

At scale 1, the following were directly exercised:

- Two independent real charts; horizontal splits, splitter resize, pan/zoom and
  chart inspection; vertical split. Native center-target dragging regrouped both
  charts into one tab group after the destination pane highlighted. Dragging a tab
  along that strip reordered the charts; saved child IDs confirmed both operations.
- Explicit chart detach/redock; native tab drag-out; visible edge targets and
  dragging back into a split. Both accepted charts remained visible and usable.
- Native file picker in a detached chart, cancellation, and focus via Tab/Return.
  After regrouping/reordering, Ctrl+0 fitted the selected chart while the sibling
  retained its exact zoomed range; Ctrl+O opened the GTK picker and Escape cancelled
  it. These shortcuts also worked after detaching the chart.
  A synthetic malformed replacement produced a row/header error on one chart while
  both retained their real data; the sibling had no error.
- Whole-workspace detach retaining two panes, native maximize to 2400×1781 client
  area, save/normal main-window close (exit 0), restart with the same chart IDs,
  references, internal split and maximized floating window, then redock.
- Workspace rename to Research, creating another workspace and reordering it ahead
  of Research. Keyboard Open/Fit commands and normal shutdown were exercised.
- Restore activation was checked with an external seeded layout containing two
  verified real inputs: Research kept chart 2 floating and remembered it as its
  active chart while Workspace 2 was selected globally. Startup kept the main
  window active, and a subsequent save preserved both targets. After explicitly
  activating the floating chart and closing via `WM_DELETE_WINDOW` without
  refocusing the main window, restart activated that floating native window.

Native restart/redock exposed a restored floating-root collapse issue; it was
corrected and rechecked natively and in automated tests. A restored workspace now
redocks with no leftover blank native host. Main-window close also removed its
floating hosts and exited normally. A later restart/redock check also retained
both exact saved chart ranges and input references; normal shutdown returned 0
and left no native application frames.

At `AVALONIA_GLOBAL_SCALE_FACTOR=2`, the restored two-chart workspace, chart detach,
native maximize, hover crosshair/UTC-OHLCV readout, redock, resize to 1800×1400
client pixels and normal close were also exercised. This is an Avalonia scale
override on a virtual screen, not a physical high-DPI or mixed-monitor test. GTK
was not scaled by that override.

Captures and the disposable driver for this run are under
`/tmp/tautick-tau8-native/` on the implementation machine. They are ephemeral local
evidence, not portable fixtures or a dependency of tests.

## Outstanding acceptance work

- Windows native workflow has not been run for TAU-8. The earlier MVP's Windows
  results cannot establish workspace docking/window compatibility.
- Physical multi-monitor moves, unplugged monitors, mixed physical DPI and
  transitions between display scales are unavailable here. Reachability unit
  tests and virtual-screen checks do not substitute for them.
- A full Linux desktop/Wayland or portal picker session and GPU/presented-frame
  performance have not been verified by this Xvfb run.
- Exact current ATAS X gestures/build were not run locally; the dated primary
  references and deliberate TauTick choices are documented separately in
  [workspace-reference.md](workspace-reference.md).

Use the [acceptance walkthrough](workspace.md#controls-and-acceptance-walkthrough)
on those environments before declaring complete cross-platform acceptance.

## M5 range replay · 2026-11-29

TAU-22 was exercised on Linux x64 with .NET SDK 10.0.115, Avalonia 12.1.5, Xvfb, D-Bus and Openbox. The desktop and gallery ran natively in isolated profiles. The revision under test was the TAU-22 worktree based on `347b50b`. Native Windows selection, forming candles and transport are deferred to a subsequent Windows review.

- Opened the October 28 and November 2, 2026 ESZ6 daily files through the workspace picker. Both opened without a symbol or year prompt. The 09:30 New York replay clock matched 13:30 UTC (EDT) on October 28 and 14:30 UTC (EST) on November 2.
- Selected the October 28 16:50 and 16:55 candles by pointer. The highlight covered [16:50, 17:00) UTC. Adjusting the end moved it to 17:05 and back. The same boundaries remained after zoom and drag. Inspected native pixels showed the historical candles and then a forming 16:50 candle with the future part of the chart blank. Exercised Play, Pause, resume, Stop, replay and Overview.
- Verified the October 28 compressed SHA-256 against the [reference recording](esz6-candle-verification.md). At completed record 6,506,300 the 16:50 M5 volume was 4,157. The four-contract print at 7774.50 in record 6,506,301 published once at completed record 6,506,307 and raised volume to 4,161.
- The public ESZ5 minute CSV opened as 192 M5 candles. Independent decimal aggregation of all 960 input rows matched every timestamp, OHLC and volume. The workspace displayed the MBO replay requirement. In a synthetic multi-contract CSV, selecting NQH2027 restored instrument ID 8 and March 2027 maturity after restarting the app. Its recording date was November 2, 2026. The native gallery also exercised the shared file-open button.
- The [desktop replay tests](../tests/TauTick.Desktop.Tests/WorkspaceReplayTests.cs) use an invented compressed recording and a deterministic clock to compare cursor, book and candles with uninterrupted headless replay. They exercise a book-only event, multi-record publication, the next candle, a late correction and the exclusive end. They also compare cursor-limited interval coverage and exercise quiet zero volume, future VWAP anchors and verified minute-anchor migration. A chart pointer test inspects quiet, partial and missing intervals without prices. The [definition tests](../tests/TauTick.Adapters.Databento.Tests/FuturesContractTests.cs) cover matching, unrelated and conflicting local DBN instrument definitions.

A synthetic 25-second MBO extract fitted one five-minute interval in the native Linux chart. The UTC summary preserved the fractional boundaries of 16:50:20.123456789 and 16:50:45.123456789. Regression checks also cover exclusive metadata ends on M5 boundaries, multi-day records with an unspecified end, and draft VWAP appearance edits during replay.

On native Linux, separate tabs paused the October 28 and November 2 recordings at distinct cursors. Six pointer switches retained both selections, books and clocks. Resuming the November chart advanced only its cursor. A deterministic regression holds an event at start + 99 ns until the first 100 ns tick. The workspace frame and uninterrupted headless replay matched on cursor, best quotes, OHLC, volume and interval coverage at both October reference records.

The adapter read all 26 supplied daily MBO files through EOF (515,744,355 source records). Two synthetic files exercised receive-time indexing in the native workspace. A trade exchanged 25 ns before midnight arrived inside the declared day and the opening candle showed only the three contracts exchanged after midnight. In a two-contract file without a declared end, selecting the contract that last traded at 12:00 still fitted through 13:05. Inspecting its 13:00 slot showed missing coverage and unknown volume.

A synthetic CSV contained one ESZ6 minute at 12:00 UTC and one NQH2027 minute at 13:00. On native Linux, opening either contract and using Fit after a wheel zoom showed the full [12:00, 13:05) M5 range. The file summary ended at 13:01. Pointer inspection showed the selected contract’s price and volume at one end and unknown volume at the other. Restart restored NQH2027 and the same viewport.

The native workspace displayed the provider, schema and accepted filename for both input types. During synthetic MBO playback with trades 50 ms apart, 180 ms pointer presses on the VWAP legend’s Hide and Show buttons each changed visibility while the replay cursor advanced.

Three single-trade MBO files exercised the UTC coverage readout on native Linux. With a declared 13:00 exclusive end, the trade 1 ns before the boundary appeared in the 12:55 candle. With an unspecified end and a last indexed trade at 13:00, the readout labeled that record and the chart included the 13:00 candle. When the only trade was at the file start, the readout showed that instant as both start and last indexed record and marked the exclusive end unknown.

On native Linux, playback paused at record 1 while a synthetic file’s unread trade was rewritten in place from one contract to nine. After resume, pointer inspection at completed record 50,002 showed the original one-contract volume. Starting a new run detected the changed recording and offered to reopen it. The October reference comparison also matched both exact cursors using the private replay snapshot.

In two side-by-side 307-DIP chart panes, one fitted M5 interval occupied 0.80 DIP. The October 28 selection from 07:20 to 07:25 UTC shaded only pixels intersecting that interval. Clicking the next pixel selected the 07:25 candle. With both October and November paused, the wrapped readouts visibly retained each chart’s UTC range, New York clock, complete record number, book status, bid and ask.

On native Linux, a synthetic ESH1 CSV with instrument ID 7 opened as March 2031 with one matching uppercase `.DBN.ZST` definition. Adding a lowercase definition for 2021 and reopening the same CSV retained ESH1 and ID 7 and displayed an unresolved year. Adapter tests also exercised a mixed-case, uncompressed definition.

## Recorded MBO footprints

2026-11-30, TAU-30 worktree based on `7ac0bd94`. Ubuntu 24.04 x64, .NET SDK 10.0.115, Release, Avalonia X11 and software rendering. Each native run used a private Xvfb display, D-Bus session and temporary profile.

- The shared chart host’s `--footprints --trace-input` scene showed the selected synthetic 12:00 UTC bar. Native wheel input revealed 3 bid and 2 ask at 100 and one unknown at 101. Moving between the two rows changed the exact-price readout. At 100% and 200% application scale, a 530-logical-pixel window could show both quantities after zooming. Stretching the price span until rows were crowded returned the chart to candles. Resetting the price axis restored rows. Zooming out restored candles on the same UTC grid.
- In the production workspace at 100%, the native Open action loaded an invented compressed ESZ3 day. Keyboard input chose each timeframe. Selecting the 12:00 bar gave exclusive ends of 12:01, 12:05, 12:30, 13:00 and 16:00 UTC. An existing 12:00–12:05 selection retained those endpoints on H4. Wheel zoom, row display, Play, Pause, Stop and Overview worked for each timeframe. Replacing the recording with minute CSV showed the candle-only status.
- A 350 × 316 logical-pixel host kept its H4 footprint, legend and 111-pixel-high chart stable over 750 ms idle at both 100% and 200% scale. In the workspace, starting a new M5 pick at 16:00, choosing **Adjust end** and switching to H4 restored the completed 12:00–12:10 UTC selection. Its highlight covered ten minutes and Play started at 12:00 UTC.
- Compressed and normalized fixtures compare daily rollups and replay frames to direct aggregation. A test clock holds back the next event, publishes complete trades, stops on the opening frame and exercises a forming H4 whose selected end is inside the bar. Windows native input, physical mixed-DPI displays and presented-frame latency remain unverified.

### Reference ES day

One Linux Release process on a six-vCPU Intel Broadwell VM read the October 28, 2026 GLBX.MDP3 ESZ6 recording, instrument 10252, compressed SHA-256 `83fbaa55f35cba1290552b413c68b7bd1569a20909d4e2f2d0a93646f2e27b79`. The process used the production verified open, day preparation, rollup and replay paths directly. The recorded-day cache began empty. OS file-cache state was uncontrolled.

| Operation | Measured result |
| --- | --- |
| First verified open through M5 overview | 12.41 s, 276 priced bars |
| Verified second read through M5 footprint detail | 8.58 s, 12,299 minute price rows, 5,392 M5 rows |
| First H4 projection from the warm minute basis, including candle projection | 14.7 ms, six bars, 741 price rows |
| Prepare opening H4 frame at 13:30 UTC | 3.80 s, record 2,528,196 |
| Replay [13:30, 13:31) to its exclusive end | 4.19 s including opening preparation, through record 2,603,056. The test clock released the minute immediately and the caller sampled frames every 50 ms. |
| Peak process working set across these operations | 86.9 MiB |

These are single observations of data-ready latency and a clock-accelerated replay workload. They exclude native rendering and presentation. [Local recording guide](sample-data/README.md#verify-a-local-daily-mbo-recording)

## Replay groups

The same-recording option was exercised with two native Windows desktop windows
using an isolated layout and the same daily GLBX.MDP3 MBO recording. Both
charts showed `ESZ6`, instrument ID 10252 and an unresolved contract year.
Confirming **Sync same recording** on the first chart and selecting its group on
the second left both in the named group with their year still unresolved. An
Ubuntu 22.04 X11 Release run used a synthetic short-symbol recording and
confirmed the dialog and resulting group label at 100% and 200% scale.
On Windows, all 545 Release tests passed with .NET SDK 10.0.302. The new cases
covered cancellation, byte-identical copies, cursor restore, a different revision,
a mismatched saved instrument ID, and conflicting or unreadable definitions.

TAU-31 development validation, 2026-12-01, based on `7c4b744` plus the uncommitted
replay-group change. Ubuntu x64 on Aquila, six virtual Intel Broadwell CPUs, .NET
SDK 10.0.115, Debug builds. Locked restore and solution tests passed (415 tests
before review corrections). The final desktop suite passed 123 tests, including
28 replay-group cases; the focused group/standalone replay run passed 60 tests.
Focused desktop tests compare H1/M5/M1 bars, footprints and book observations to
sequential session queries at multi-record and tied-time boundaries. They cover
independent groups, join/leave, content-tab transfer, last-member disposal, exact
cursor restore, quiet-period seek, supersession and changed-input failure. Existing
standalone replay, studies, chart navigation and persistence regressions also ran.
Additional cases cover
Play and Step after failed seek, saved instrument/symbol/length conflicts, catalog
notifications and unique default names, canceled/failed/successful grouped input
replacement, and all five timeframe projections against sequential references
through a late correction and coverage gap. Window-level Ctrl+O uses the grouped
replacement action. The desktop build passed without warnings or errors.
Regression cases hold Leave completions until a newer request has
superseded them, checking both successful preparation and a changed-file failure.
The successful independent chart remains able to Step; a failed replacement Leave
retains the original group. A disk save/reopen case verifies that recovering a
missing group by creating and leaving a new one persists an independent paused
replay. Range-pick regressions cover First, Last, Adjust start and Adjust end when
joining a group with no interval, an Overview selection or paused replay. Rejected
joins retain the unfinished pick. A separate case verifies that another member's
range action or Group Overview invalidates obsolete picks without reviving an old
selection when the timeframe changes.

On Windows with .NET SDK 10.0.302, the final Release solution build completed with
zero warnings and errors, and all 542 tests passed. Headless desktop tests used an invented MBO
recording and a byte-identical copy. They observed chart publications during
Stop, startup verification and consecutive Steps. They checked Step availability
at the control and observed the event before a subsequent Stop, Play or Seek.
The first follow-up command retained its place, including during preparation
from Overview, when a disabled Play request left Seek available. Both charts
observed Step, Stop and Overview in order when a subscriber requested Overview
while Stop was being delivered. A range selection requested during Stop accepted
both candle clicks and applied their endpoints to both members. After both recording copies were removed and
Seek failed, the Stop button restored the verified opening. At playback end, Step was disabled and Seek remained
available, including after a failed Seek retained the ended worker.
A playing-frame subscriber requested Step and held the dispatcher across the next
event deadline. Only that event advanced. The Step control became unavailable
at the final event and stayed unavailable on seeking into the quiet tail. Play
resumed from the paused quiet clock. Workspace tests covered
duplicate saved names, creating groups and changing membership during restore,
recovering a missing member across a save and preparing from a surviving copy.
In a three-chart restore, the second chart kept a newly created group and the
third recovered its saved cursor, including when the first chart closed during attachment.
Group controls waited for attachment when reopening either Overview or a saved replay.
A group with a cursor inside a multi-record event rejected a join from a healthy
group. The chart retained its original frame and could join after the destination
returned to Overview. Returning a failed saved replay or Overview to history
cleared the restore warning, and a fresh range stepped to record 1.
During the last saved member's attachment, a capture included its group
descriptor and a new group received a different name. Selecting an independent
range cleared the warning about the discarded reference while preserving a newer
notice. Stop subscribers could inspect both members' study values without seeing
the prior cursor's VWAP, including when a subscriber requested Overview.
An uppercase digest in both the group reference and saved interval restored the
exact tied event. A different digest, byte length or source instrument kept the
group recoverable. CSV members with stale references to saved Overview and paused
replay groups could clear the reference and reopen with their original candles.
File-based regressions damaged a saved contract month, group ID, chart membership,
group clock and independent clock in separate layouts. A healthy group reopened at
its quiet clock in each case. The affected chart kept its input, withheld replay
data and retained the original JSON through two saves. Clearing its saved replay
restored historical candles and removed the obsolete reference.
An empty or unknown membership ID also retained the unmatched descriptor. A
malformed source instrument ID or digest stayed in the input reference after
clearing replay and saving twice. Other groups reopened normally, and accepting
a replacement restored the affected chart. A saved ID with no symbol matched
only the verified source contract. A forced read failure after record 8 froze
the clock at or after the event's exchange time. The saved clock and cursor
reconstructed that boundary on the verified interval.

Headless tests reopened grouped and independent charts with a missing replay mode
and with an Overview carrying a saved cursor. Subscribers saw no bars before
recovery, and saving retained each damaged setup. A malformed group collection
survived a save, creation of a new group and another reopen. Clearing the broken
membership preserved the new group. A replacement test observed chart, catalog and
study notifications and checked that none retained a result from the old contract.

In a native two-window Windows Release run at 100%, UI Automation stepped both
synthetic ESZ2023 charts to record 1 and confirmed the last member's replacement
with NQZ2023. Each chart change after input acceptance exposed NQZ2023 candles in
Overview. A group with an omitted display symbol restored paused at record 1.
Saved layouts with a missing mode, an Overview carrying that position, and a
damaged group collection retained their recovery data on disk.

A Windows Release run at 100% scale used a synthetic four-record fixture.
UI Automation observed Step disabled at record 4 and 12:00:35 UTC. Play and
Pause advanced and held the quiet clock. Stop restored the opening, Step reached
record 1, and Seek returned to record 4 at 12:00:35. Removing the saved cursor
field or damaging the chart's input contract year left a second group at record 1.
Saving preserved the affected fields for recovery. A separate disk regression
restored an explicit null cursor at the opening and stepped to the first tied event.

A saved ESZ2023 chart at record 1 referenced an incompatible NQZ2023 Overview
group. Chart subscribers received no historical bars, and two saves retained
the ES chart's own position and original group descriptor. A pending H1 chart
could not start a range pick before attachment or change its peer's interval
with a subsequent candle click. Two saves preserved an omitted version-3
membership and the healthy group's record 4. A version-2
chart without the membership field reopened independently.

On Windows at 100% and Ubuntu 22.04 X11 at 100% and 200%, a chart paused at
record 4 on a synthetic recording rejected a join to a different revision after
an empty Seek. Both the rejection reason and UTC prompt were visible, and the
chart kept its group and cursor. Seeking to 12:00:35 UTC reached record 8,
cleared the prompt and left the rejection reason visible.

A native Windows Release save used two members and a synthetic four-record MBO
recording. A settings participant took 350 ms to capture while the worker advanced
to record 4. Both member copies and the descriptor saved record 3 with the exact
same clock. An independent chart with its replay setup field removed exposed no
historical bars, and its peer reopened at record 1. Redirecting a paused member
to a same-recording Overview group preserved both descriptors and the member's
original position for recovery. Desktop regressions also covered two-window saves,
earlier member samples from playing layouts and a returning input after the
surviving group member changed the range and closed.

A native Windows Release run at 100% reopened two groups on one synthetic
recording, paused at tied records 1 and 3. Changing a member's saved group ID
left its record 3 available for recovery and a verified peer active in each group.
A malformed member clock survived a save while both groups reopened. In a separate
reopen, a missing copy returned after its group changed range. The returning chart
joined that group at record 4 and 12:00:35 UTC while the other group stayed at
record 1. File-based desktop tests also covered layouts without saved origin IDs
and preserved missing or unreadable member fields through two save/reopen cycles.

In a native Windows Release workspace at 100%, a group saved inside an unfinished
event remained at failed record 2 on disk, while both member recovery copies kept
completed record 3. Leaving restored one member independently at record 3. A
redirected legacy member with no display symbol and a member with a contradictory
Overview flag each kept its own recovery copy alongside usable peers.
Desktop regressions also reopened member copies with an incomplete event, altered
event metadata, an ineligible clock or a non-UTC offset.

On Windows 11 at 100% and Ubuntu 22.04.5 X11 at 100% and 200%, three native
H1/M5/M1 windows restored a synthetic four-record group. Windows UI Automation
and Linux AT-SPI invoked range selection from H1 and Group Overview and Step
from M1. Stop superseded a pending Leave and all three members stepped to
record 1. On reopening with the saved opening incorrectly set to record 4,
Leave preserved the rejected setup. The independent chart kept Play, Step and
Seek disabled and showed no trades. Overview restored history and a fresh range
stepped to record 1. The Linux Release runs used SDK 10.0.114, private Xvfb
displays and D-Bus sessions. The Windows host reported 100% scale even with
the application scale override. Separate disk tests damaged the digest and
contract year of one version-1 CSV chart. The healthy chart kept its candles,
the affected fields survived a subsequent save and reopen, and the first save
backed up the original legacy file.

In a two-window Windows Release run at 100%, UI Automation opened a replacement
picker on one chart. Create and the membership selector were disabled on that
chart while Step in the other window reached record 1. Canceling the picker
enabled Create. After joining from a byte-identical copy, both charts shared the
same bar collection. Closing the creator and seeking to record 4 retained the
surviving chart's verified filename in its published bars.

A native Windows Release run at 100% used three H1/M5/M1 windows and the synthetic
four-record MBO fixture. Windows UI Automation started a range pick on H1 and
canceled it with Group Overview on M1. Stop superseded a pending Leave at record 3,
and a native Step advanced all three charts to record 1 with the departure notice
cleared. Removing the dated contract month from a fourth chart's saved group left
the other three windows paused at record 1 on reopen. Saving retained the damaged
descriptor.

On Windows 11 Pro build 26200 at 100%, a native Release run reopened three synthetic
MBO charts at record 3 with an uppercase saved digest. Reopening the workspace with
one verified CSV chart assigned to the MBO group showed the incompatibility. Windows
UI Automation invoked **Clear saved replay** in that chart. Its CSV candle appeared
and both MBO charts retained record 3. After saving and reopening, the CSV chart
remained independent.

During the correction cycle, the Windows native gallery ran its synthetic toolbar in the compact layout at
100% scale. UI Automation located the controls and Space invoked Create group,
Step event, Seek UTC, Leave group and Reset. The scene reported the Step request
and the entered UTC time. An inspected capture showed the group and Step on the
first row with Seek on the next. The process closed normally.

On Windows 11 Pro build 26200 at 100%, a disposable Release host using the production
desktop windows and .NET SDK 10.0.302 saved and reopened three windows with H1,
M5 and M1 charts. Its synthetic ESZ2023/ID 7 recording had four source records.
Windows UI Automation invoked Step from H1 and M5. All three charts reached
record 1, then record 3 at the same exchange timestamp. Seek from M1 reached
record 4 at 12:00:35 UTC. Play and Pause advanced the quiet clock. Stop restored
the opening. Subscribers on all three charts observed the record-4 VWAP clear
at that boundary. Overview restored history and Step from Overview reached record 1.
The host moved the H1 tab into the M5 window and closed the M1 window through
the workspace APIs. A further native Step advanced the two surviving charts to
record 3. With an invalid final record in a saved Overview interval, the native
Group Overview button discarded the invalid selection and cleared the warning.
The host checked the visible clock states and exited successfully.

On Windows 11 Pro build 26200, the Release build at `6973847` (.NET SDK
10.0.302) ran the production workspace in three native windows on a synthetic
four-record ES MBO recording. Windows reported 192 DPI for the H1 window
(660 × 500 DIPs) and 96 DPI for M5 and M1. Using Tab and native keystrokes, the
test created and joined the group, traversed the interval and transport controls,
played, paused, stopped, stepped through tied records 1 and 3, and sought to
record 4 at 12:00:35 UTC. Dragging the H1 content tab with the native pointer
from the 200% window onto the M5 tab strip at 100% transferred the original tab.
All three charts retained their group, cursor and paused clock. Keyboard Leave
preserved the M1 position. The other two members stopped, stepped to record 1
and returned to Overview together.

The Linux walkthroughs and recording measurements below describe the earlier PR build.

Linux native X11 checks used separate Xvfb displays, D-Bus sessions and disposable
profiles with AT-SPI targets and XTEST input. The gallery's compact toolbar at
100% and 200% exercised create, leave, event Step and typed UTC seek requests;
inspected captures showed the controls wrapping within the window. The desktop
opened an invented ESZ2023/ID 7 DBN recording, created a group, selected an M5
range with native chart input, stepped to record 31, sought to 12:30:20 UTC while
remaining at record 31, played/paused, stopped at opening record 30, returned to
Overview and left the group. The same single-chart workflow also ran at 200%. Subsequent native checks used
H1/M5/M1 in three windows: all members joined directly from the restored catalog,
shared Step/Seek/Play/Pause/Stop/Overview, left/rejoined and continued after a member
closed. Dragging the H1 content tab into the M5 window retained membership and
record 1; stepping advanced both visible and hidden members to record 2. Selecting
the previously hidden M5 tab showed that same completed cursor. Captures were
inspected and the owned native processes exited normally. UTC Seek was also
invoked with Tab/Enter. Canceling the grouped replacement confirmation and then
canceling the native file picker retained all three memberships and paused
cursors. Ctrl+O from the content-tab header also displayed the explicit combined
replacement action. A native regression started a range pick, joined a group with
no interval, and clicked the chart again without a crash or a new selection. The
same operation against a paused replay preserved record 1 on all three members.
Starting a range action on another member, canceling it through a timeframe change,
and clicking the original chart also retained the group's empty selection. Captures
were inspected and the application exited normally. Exhaustive keyboard traversal,
physical mixed-DPI transitions and native replacement read-failure handling were
outside that Linux walkthrough.

A disposable headless probe used the production `ChartReplay` worker on the October
28, 2026 GLBX.MDP3 ESZ6 recording, instrument 10252, compressed SHA-256
`83fbaa55f35cba1290552b413c68b7bd1569a20909d4e2f2d0a93646f2e27b79`.
It selected [12:00,12:05) UTC, reconstructed to 12:00:10 and consumed either one
(H1) or three (H1/M5/M1) prepared projections at roughly 20 Hz for five seconds.
This measures worker/projection consumption, not native rendering or membership
validation. The probe's short raw symbol had unresolved contract-month metadata;
production membership correctly requires a resolved contract. The first open took
44.265 seconds; recorded-day cache state before that open was not controlled.
OS file-cache state was uncontrolled throughout. Subsequent passes were warm in the
same process; peak working set is cumulative process high-water, not per-group memory.

| Pass / projection consumers | Preparation + seek | Five-second playback wall time | Process peak after playback |
| --- | ---: | ---: | ---: |
| First / 1 | 10.921 s | 5.065 s | 81.1 MiB |
| Warm / 3 | 9.352 s | 5.031 s | 84.8 MiB |
| Warm / 1 | 9.555 s | 5.061 s | 88.7 MiB |
| Warm / 3 | 9.617 s | 5.080 s | 93.4 MiB |

Every preparation reached source record 2,112,456. Each worker uses one source,
book and clock and maintains all five supported timeframe aggregates, irrespective
of presentation count; attaching another view does not reconstruct another book.
No cold-cache latency, UI responsiveness under this real-file workload, native
three-chart throughput, hardware presentation latency or Windows performance
claim follows from this projection-only measurement. Native workload measurements
are recorded separately below.

### Native recorded-day workload

The same Debug build and machine then ran the actual desktop with one H1 chart,
and in a separate process with H1/M5/M1 in three native windows at 100% scale.
All charts used the reference recording above, with explicitly verified contract
year 2026 (December 2026, instrument 10252). Each process began with a fresh
profile and empty recorded-day cache. Loading Overview populated that cache before
the measured replay commands; replay measurements therefore used an already-read
file. OS file-cache state was uncontrolled, and no cold-OS-cache claim is made.
The first seek in each process reconstructed [12:00,12:05) to 12:00:10 UTC;
the warm seek repeated it after playback. Each preparation reached record
2,112,456, and all three views reported identical clocks, cursors and best quotes.

| Actual chart views / pass | Seek command to visible paused result | Observed playback duration | Peak process resident memory after seek / playback |
| --- | ---: | ---: | ---: |
| H1 / first | 17.831 s | 6.087 s | 228.9 / 235.2 MiB |
| H1 / warm | 12.735 s | 6.134 s | 240.0 / 240.6 MiB |
| H1, M5, M1 / first | 12.552 s | 7.338 s | 258.8 / 259.4 MiB |
| H1, M5, M1 / warm | 10.995 s | 7.010 s | 263.1 / 263.3 MiB |

AT-SPI located the controls and XTEST invoked Seek, Play and Pause. Timings include
native command delivery and accessibility observation. The driver waited five
seconds before locating and pressing Pause, so the observed playback durations
include that input/observation overhead and are not latency or throughput targets.
Memory is Linux `VmHWM`, cumulative within each process, including native charts
and loaded history. Captures of the paused chart views were inspected. Both
processes closed normally. These single observations do not establish comparative
speed, frame-time percentiles or Windows performance.

The desktop integration tests establish that the members reference the same
`ReplayOwner`; its single `ChartReplay` owns one session/source and reconstructs
one book. Adding members consumes additional timeframe projections from that
session, rather than starting additional replay workers. Separate groups have
separate owners. The native workload exercised this composition with real charts;
it was not an independent profiler count of decoder invocations.

## Selected-price history

The TAU-33 workspace build uses the TAU-32 merge `d091eaa4` as its base. The following checks used the production `MainWindow`, chart, transport and workspace store, hosted with a disposable layout. The driver supplied the recording, selected range and starting viewport. The price-pick, event selection and Step checks used native input.

### Tied closes, executions and missing depth

The [invented ESZ2023 recording](../tests/TauTick.Desktop.Tests/Fixtures/replay-price-history.mbo.dbn.zst) is a 568-byte GLBX.MDP3 DBN fixture. Its SHA-256 is `e76ad126ac8a2d3aac7b749c6ab029ae2d385df81965379d118395324c30988f`. Select instrument 7 and the M1 range 12:00–12:01 UTC on 2023-11-14. The opening book at record 4 has zero on both sides at 99. The last included closing record is 31.

| Closing record | Bid before → after | Offer before → after | Reported volume at 99 |
| ---: | --- | --- | ---: |
| 5 | 0 → 12 | 0 → 0 | 0 |
| 6 | 12 → 0 | 0 → 0 | 0 |
| 9 | 0 → 0 | 0 → 6 | 0 |
| 22 | 0 → 0 | 6 → 0 | 6 |
| 23 | 0 → 0 | 0 → 0 | 2 |
| 25 | 0 → unavailable | 0 → unavailable | 0 |
| 27 | unavailable → unavailable | unavailable → unavailable | 4 |
| 30 | unavailable → 4 | unavailable → 0 | 0 |
| 31 | 4 → 7 | 0 → 0 | 0 |

Records 5 and 6 close separately at 12:00:01.000000037 UTC. Record 22 closes two trades of 5 and 1 at 99 with multiple fill records and a separate trade of 2 at 101. Record 23 carries an older exchange timestamp. A channel gap on the other instrument becomes visible at 25. Record 26 has neither a valid quantity change nor a reported trade. The snapshot at 30 restores the book with undefined exchange UTC. At 31 the eligible playback clock rounds to 12:01 while the event time remains one nanosecond inside the selected minute.

On Windows 11 x64 at 100%, a chart click picked 99 on candles. On Ubuntu 22.04.5 x64 under WSL2, native X11/Skia ran on private Xvfb displays at 100% and 200%, with a private D-Bus session and profile. A chart click picked 99 on a footprint. The drivers used Windows UI Automation or AT-SPI to locate controls and native pointer/keyboard input on the plot. Opening history at 30 showed both tied rows and the six-contract execution. Selecting 5 showed 12 bid and zero offered. Step to 6 showed zero on both sides. Closing and reopening the saved layout at 5 rebuilt the 12 bid readout. The chart retained its original M1 time and manual price ranges. The shared gallery exercised the same selector, clear and reset controls with its separate synthetic scene.

The CLI agreed at 5 and 6 on this fixture. On the [bundled SYN depth recording](../tests/Fixtures/depth.dbn.zst), both records close at 12:00:14.999999999 UTC. The bid at 99 goes from 12 to 7, with the best prices still 100 and 101. The [workspace regression cases](../tests/TauTick.Desktop.Tests/WorkspaceReplayPriceTests.cs) also check 101 qualifying events, an unfinished event, a pin joining an advancing replay, superseded requests, linked and independent cursors, and restore with replaced or missing input.

```sh
dotnet run --project src/TauTick.Replay -- tests/TauTick.Desktop.Tests/Fixtures/replay-price-history.mbo.dbn.zst --symbol ESZ2023 --inspect-cursor --price 99 --at 5 --at 6 --at 22 --at 27 --at 30 --at 31
```

### ESZ6 price catch-up

Windows 11 x64 build 26200, AMD Ryzen 7 2700X, .NET SDK 10.0.302, Release, native Skia at 100%. The local 2026-10-28 ESZ6 recording had source instrument 10252 and SHA-256 `83fbaa55f35cba1290552b413c68b7bd1569a20909d4e2f2d0a93646f2e27b79`. Each process had already read the recording for Overview. OS file-cache state was uncontrolled. The two-chart run used the same-recording group and separate M1/M5 panes.

Both runs opened the 12:00–12:05 UTC range at record **2,110,317**. The chart and CLI showed **30 bid and zero offered at 7760.75**. About a quarter-second after Play, the single M1 chart switched its pin to 7766.25. In the linked run M5 added that pin while M1 kept 7760.75. The request-to-ready time includes publication to the chart document. Background time covers the extra reader and its reconstruction from the verified snapshot.

| Visible charts | Request record | Ready record | Request to ready | Background time | Background records / book applications | Peak retained rows per chart |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| M1 | 2,110,788 | 2,111,056 | 688 ms | 671 ms | 2,111,056 / 2,111,056 | 100 |
| Linked M1 and M5 | 2,110,788 | 2,111,148 | 832 ms | 818 ms | 2,111,148 / 2,111,148 | 1 and 100 |

An exact 12:00:10 UTC seek in both runs published record **2,112,456**. The foreground session had applied **2,139** more records since the opening, bringing its total records and book applications to **2,112,456** each with either chart count. Its private lookahead had decoded and applied record 2,112,457. These counters measure logical decoder records and book applications through completed events. Compressed byte buffering and native frame latency are outside the counts.

At that cursor, 7766.25 had **38 bid, zero offered, 100 retained rows and 228 older omitted**. The linked M1 pin at 7760.75 had one change, 30 → 31 bid at 2,110,901. The CLI returned 31 / 0 and 38 / 0 at the two prices respectively. The wall-clock times are individual observations on this machine.

A repeat entered 7760.75 through the native price control while other validation ran on the machine. Catch-up took 1,369 ms for M1 (1,345 ms background, 2,111,271 records and applications) and 885 ms for linked M1/M5 (870 ms background, 2,111,159 records and applications). The ten-second cursor, foreground application counts, quantities and retained-row peaks matched the first runs.

## Historical research workspace

On 2026-12-22, a Linux Debug run of the TAU-49 working tree based on `70e36ff9` used .NET SDK 10.0.116, X11 software rendering on a private 1540 × 960 Xvfb display, Openbox, D-Bus and temporary XDG directories. A disposable generator used [SyntheticMboFile](../tests/TauTick.Adapters.Databento.Tests/SyntheticMboFile.cs) to write 30 separate ESZ2023 recordings with declared consecutive UTC days in November 2023. Each day began with a clear. Each minute had two resting order updates and four trades at seconds 0, 14, 32 and 59 with quantities 3, 7, 4 and 6. This is a light synthetic workload.

AT-SPI targeted the menu, registration, chart controls, selection, detail and journal. XTEST clicked the custom plot and dragged the replay slider. Inspected captures showed the monthly overview and 15-second investigation together, Bid × Ask quantities, depth, execution records, the note and paired replay charts. The first run incorrectly reported cancellation after a successful new-chart drill-down. Chart activation was subsequently corrected.

- From the Load candles click to an accessible priced summary, 1,440 M1 candles appeared after 1.038 s and 43,200 after 8.176 s. Polling sampled at approximately 25 ms plus accessibility overhead. These timings include UI publication, with drawing checked separately. Process RSS rose from 229,660 to 295,560 KiB.
- A click selected 15 November 10:16 UTC. The second chart showed three priced 15-second candles and one quiet interval. Four executions and sixty one-second depth samples loaded. A price note at 114.25 reopened paused on segment 15, record 3700. A backward seek to 10:15:40 took 387 ms to the updated clock at record 3696. Trade, candle and event steps reached 3697, 3698 and 3699. Saving 3699 and reopening returned to 3699 despite the tie with 3700.
- Dragging to 10:14:36.689 kept the committed clock at 10:16 until confirmation. Playback advanced and paused. Unloading depth retained executions and footprint rows. Peak process RSS observed through reopening was 346,604 KiB. This run preceded the peak-within-column improvement. The [focused tests](../tests/TauTick.Desktop.Tests/ResearchWorkspaceTests.cs) cover transient orders, gaps, cancellation and repeated exact seeks.

The native gallery toolbar reported the Research menu request on Linux. These measurements do not establish physical display, GPU or full-volume performance.

On a subsequent Linux launch using the same profile, the original folder was offline. The Journal retained the saved observation, and reopening reported missing revisions. Registering the renamed folder allowed the group to restore record 3699. One step reached 3700 at the same timestamp. The cached M1 read reported the first day after 339 ms and the full month after 1.474 s. This measurement followed bookmark verification and included missing-candidate warnings for the old paths. It is a warm-cache observation. A fresh drill-down reported Ready and the liquidity view showed sixty samples with the revised peak display.

A Linux candle-only run used four invented one-minute CSV candles with a missing minute. The paired M1 and M5 charts advanced from 10:11 to 10:12, revealing the newly closed minute. The window identified the unavailable intrabar information. No execution or book was shown.

### Windows synthetic month

On 2026-12-22 a Windows 11 Pro x64 build 26300 machine ran a Release build from a disposable export of the same base with the uncommitted changes. The machine had a Ryzen 7 2700X, 32 GB RAM, Radeon RX 580, a 1920 × 1200 display, .NET SDK 10.0.302 and runtime 10.0.10. Three profile locations were redirected in the disposable native build to keep the user's data isolated. This run preceded the peak liquidity and replay clock corrections.

UI Automation registered 30 invented November 2024 ESZ2024 days containing 172,800 trades in 2,059,038 compressed bytes. Registration took 883 ms. The first provisional chart capture took 677 ms from loading and the complete 43,200-minute chart capture took 4.40 s. Native input selected 16 November 12:06 UTC. The 15-second chart capture took 483 ms and showed four priced candles. The tape had four executions. Reopening the interval paused took 1.01 s. Three warm seeks took 301, 360 and 402 ms, and an event step took 256 ms. Peak observed working set was 343.5 MiB. The run covered backward and forward seeks, event, trade and candle steps, exact restoration of segment 16 record 2910, wheel zoom, price scaling and panning. Timings include automation overhead. The workloads and builds differ between platforms.

### Exchange clock and tied publications

In the first Windows run the bundled [ESZ2023 extract](../tests/TauTick.Desktop.Tests/Fixtures/replay-price-history.mbo.dbn.zst) showed volume 21, five executions and footprint rows in the noon minute. Its saved price and note reopened but replay reported a gap throughout the minute. The snapshot receive timestamps were beyond the selected end. A Linux probe reproduced the premature stop. Replay now uses the exchange publication rules described in [clock and navigation](research-workspace.md#clock-and-navigation).

On a fresh isolated Linux Debug run the corrected application opened the same selection at record 4. Saving and reopening record 5 preserved its source position. Event reached record 6 with the same exchange timestamp of 1699963201000000037 ns. Seek to 12:00:02 reached record 9 with 6 offered at 99 in 38 ms to the accessible clock. Next trade reached record 22 with 7 offered at 101. Peak observed RSS through reopening was 272,408 KiB. These are small-fixture observations.

A second isolated Linux recheck used an unpriced minute with two contracts in one recording. The selected contract had a clear, a bid of 13 at 99, offers of 17 at 101 and 7 at 102, then no-action events every 100 ms. All 60 heatmap columns showed distinct, labeled levels matching the tape. With automatic read-ahead, switching from 1× to 2× and canceling playback left record 110 visible. Event continued at 111. Peak RSS was 266,568 KiB.

After the bookmark and clock updates, the Linux app opened a noon interval with the default five-minute lead-in paused at 11:55. Before the extract started it showed a gap. Seeking to noon reached record 4. Stepping reached records 5 and 6 at displayed time 12:00:01.0000001 UTC. Seeking directly to that displayed time returned record 6. The unpriced charts retained the annotation price of 97 in the title without placing it on an arbitrary horizontal line. Peak observed RSS was 266,256 KiB.

### Windows replay recheck

The same Windows desktop and isolated Release setup exercised the corrected bundled fixture using the uncommitted code patch with SHA-256 `ba2c34ed43c5efdf92127e4a92caeceed8400ae1766f9d37e7d954b24123eb71`. This was before the later lead-in, sub-tick clock and gap display changes. The first cold M1 view took 759 ms. The interval reopened paused in 817 ms, the exact capture in 1,066 ms. Four seeks took 280, 298, 293 and 293 ms including UI Automation. Working set grew from 174.0 to 246.2 MiB and peaked at 251.4 MiB.

Native input and inspected captures confirmed the five executions, footprint rows and 60 depth samples with three gaps. Noon reached record 4. Reopening record 5 and stepping reached 6 at the same timestamp. A seek to 12:00:02 reached record 9 with 6 offered at 99. Next trade reached record 22 with volume 8 on both charts. Records 25–27 showed unavailable depth. Record 30 restored 4 bid at 99 and an empty ask. Record 31 showed 7 bid at 99. One automated Alt+F4 needed a title-bar close retry. The recovery snapshot displayed the provider's undefined time as a number, and unavailable samples repeated the gap label. Subsequent changes label undefined exchange times and omit bid and ask quantities on unavailable samples.

A further isolated Linux Debug check used an invented one-minute ESZ2023 file with a clear, executions at 100.50 and 100.75 and a trailing same-channel gap notice on a different contract at the same timestamp. Four-tick grouping displayed 7 × 9 between the original 100.50 and 100.75 axis bounds. The tape showed the lower grouping boundary of 100. All 60 depth columns identified gaps. Saving and reopening the exact position returned record 3 with unavailable depth and latest execution 9 at 100.75. Peak process RSS was 268,148 KiB.

A third Windows run on the same isolated desktop used code patch `97adef474d91e068337359156ec0cffbf15b79edf189567ee75b016c501748a5`. All 25 workspace tests then present passed in Release. The noon bookmark opened paused at 11:55 with a five-minute lead-in. Seek to noon reached record 4. Steps to records 5 and 6 retained 1699963201000000037 ns, and seeking back to the displayed 12:00:01.0000001 UTC returned to record 6. The gap and empty-side labels were distinct. Record 30 showed “Exchange time unavailable”, 4 bid at 99 and an empty ask. UI Automation measured 829 ms for cold M1 visibility, 808 ms to open the bookmark and 254–279 ms for four seeks. Peak working set was 211.9 MiB. This check preceded the changes to initial channel notices, the exclusive end and instrument-specific tick handling.

### Annotation and instrument switching

An isolated Linux Debug run registered a synthetic CLZ2023 and ESZ2023 recording. CL had a sale of 7 at 71.01 and a purchase of 9 at 71.09. With a 0.01 tick and four ticks per row, the M1 interval was saved with a marker at 71.05. In the same pane, 15-second drill-down cleared the marker and Back restored it at 71.05. After loading ES the tick field read 0.25. With ES active, replaying the CL bookmark opened paused at record 3 and both charts still showed two distinct rows. Peak observed RSS was 259,220 KiB. The manual tick field initially cleared on drill-down. After the fix, a fresh run read 0.01 on both the 15-second view and the restored M1 view.

The fourth Windows check used the isolated Release setup and patch `5bcd8d3ec8c2fbe4a53f0355364b57e4982974103498dad2bf34990232639848`. All 28 workspace tests and the legacy history clock upgrade test passed. The same CL fixture preserved the 0.01 tick and grouping on drill-down and restored the marker on Back. With ES active, CL replay opened paused at record 3 with distinct 7 × 0 and 0 × 9 rows. UI Automation measured 632 ms for CL, 392 ms for drill-down, 349 ms for Back, 532 ms for ES and 818 ms to paused replay. Peak working set was 213.9 MiB.

### Single-recording contract and pin recheck

On 2026-12-22 UTC an isolated Linux Debug run registered a synthetic CLZ3 minute and a sibling definition for December 2023 with a 0.01 tick. The minute began with a clear, 10 bid at 99 and a sale of 7 at 99.10. A second instrument carried a same-channel loss notice five seconds later. Loading the saved pin preserved the 0.01 tick. The depth tape and heatmap showed five seconds of resting bids followed by 55 unavailable samples. Entering 0.1 prevented saving and named the conflicting contract. With 0.01 restored, the interval saved and reopened paused at noon with the original bid. Seeking to 12:00:05 kept record 3 and the last execution on both charts and changed depth to unavailable. Peak observed RSS was 275,280 KiB.

The fifth Windows run used patch `bb22e402dc645aecc4c5492c6488d3d81b5ec206414be054f0550a44565c4329` on the same desktop. All 32 workspace and 13 recorded-day cache tests passed in Release. The native run reproduced the CLZ3 pin cache hit, 0.01 tick, five seconds of bids, 55 gap samples, rejected override and record 3 before and after the notice. Chart readiness took 846 ms, pin reload 442 ms, depth 473 ms, paused replay 844 ms and the seek 291 ms including automation polling. Peak working set was 211.4 MiB. One click on Inspect needed a retry after the rejected save. This run preceded the extract, prefix and chart navigation changes below.

### Partial extract and activity chart navigation

A Linux Debug run used two invented ESZ2023 files mapped to IDs 7 and 8 on November 13 and one mapped to 7 on November 14. The app loaded the compatible pair and displayed three minutes spanning midnight. Wheel zoom showed range bars 4–8 of eight. After opening 15-second candles in the same pane, Back restored those five bars and the partial marker. A footprint on just the last minute left both neighboring candles at normal width.

The first isolated display session ended during the check. A fresh session with the same temporary profile completed the detail and replay checks. The second recording started at 00:01 UTC with an earlier print of 2 at 100. Depth showed 120 samples with 60 gaps and no bid before 00:01. Seeking to 00:00:59.9999999 took 49 ms to the accessible update. Replay displayed the print, record 1 and unavailable depth. Two event steps at 00:01 showed an empty book followed by 10 bid at 99. Peak observed RSS in this session was 264,172 KiB.

### Price entry, sub-tick stepping and named pins

On Linux an isolated Debug run registered an invented CLZ2023 minute with no definition. The first priced summary took 726 ms. The tick field rejected `0,01`. With `0.01` and four ticks per row the chart and tape showed levels starting at 99, 99.04 and 99.08. Both the chart and exact event forms rejected `100,25` before saving. The journal retained 100.25 for the point and 99.01 for the event. Peak observed RSS was 265,992 KiB.

Record 2 was a trade at 00:00:14.999999999 UTC. Both immediately and after reopening the exact capture, Next candle reached record 3 at 00:00:15. Both records displayed 00:00:15.0000000 UTC. The next tied trade at record 4 remained unpublished.

Two pins on the same minute and cursor used successive sibling definitions with ticks of 0.01 and 0.1. The Library panel needed scrolling to reach the pin buttons. Inspect showed the saved tick for each pin. After loading the second pin the selector initially reset to the first. A restart check after the correction retained the second selection and its 0.01 tick. The focused tests also verify Unpin targets that selection and both pins reopen offline.

### Paused captures and session coverage

On 2026-12-23 UTC an isolated Linux Debug run registered the [bundled synthetic recording](../tests/TauTick.Desktop.Tests/Fixtures/replay-price-history.mbo.dbn.zst) and loaded the 12:00 UTC minute on November 14, 2023. The first priced summary took 803 ms. The tick chart showed five one-print bars with a purple line. Inspect reported partial coverage both before noon and within the selected minute.

Seeking to 12:00:02 took 44 ms to the accessible clock update, including polling. Next trade reached record 22 at exchange nanosecond 1699963203000000019. With zero lead-in, the reopened bookmark showed the inspected minute, the paused clock at 12:00:03.0000001 UTC and three observed trades totaling eight. Both charts displayed six at 99 and two at 101. During playback Pause held record 30. After resuming, a slider press held record 30 at 12:00:16.0641124 while the preview changed to 12:00:36.164. Event advanced to record 31. Peak observed RSS was 269,860 KiB. AT-SPI traversal slowed during playback and a concurrent build. The headless tests exercise the pause and slider press within the same input dispatch as Play to check an outstanding advance deterministically.

### Subsecond activity and recording coverage

The sixth isolated Windows Release run used code patch `62cabe456ab60afe146f0dc5d794bbf43d6f99fd555cf9bedbee232e9f967077`. All 40 workspace tests then present passed. UI Automation reproduced the CLZ2023 input checks, three grouped footprint levels, record 2 one nanosecond before the 15-second boundary and Next candle advancing to record 3. The first chart took 815 ms, footprints 414 ms, paused replay 1,004 ms, event stepping 292 ms and exact reopen 893 ms. Peak working set was 228.7 MiB. On that build the saved prices used decimal commas while the fields expected points. On reopening record 2 with zero lead-in, the 15-second chart was blank. Later changes retain the inspected period and use a decimal point in saved price labels.

The corresponding Linux Debug check of the interval correction used a fresh profile and the same synthetic CLZ2023 sequence. The first chart took 684 ms. On zero-lead reopen both charts showed two at 99.01 at record 2. Next candle published three at 99.09 at record 3 without consuming the tied print at record 4. Peak observed RSS was 262,940 KiB.

A separate isolated Linux Debug run registered synthetic ESZ2023 data starting 500 ms into a minute. The first chart took 828 ms. The opening heatmap column showed the transient bid at 99 before cancellation and the closing bid of 12 at 101, together with a gap. Five of sixty columns contained gaps. After wheel zoom showed bars 3–8 of nine, Fit restored all nine tick bars. Pick range was disabled on the activity chart.

A channel notice arrived at second 2 while a trade was incomplete. A seek to second 3 took 38 ms to the accessible update. Both the seek and the reopened exact bookmark showed record 4 with depth unavailable and no published trades. Event published two at 100 at record 7 with depth still unavailable. Record 8 restored an empty book. Peak observed RSS was 274,524 KiB. The [coverage tests](../tests/TauTick.Desktop.Tests/ResearchWorkspaceTests.Coverage.cs) also check a relocated contract definition, order on tape reload, clipped price groups and the time chart behind Fit.

### Windows bookmark restoration and cleanup

The seventh Windows run applied incremental patch `9211026ccc80dc4fc5bc65550b749f39b9b2738ffd25accd46c78ff7434b3e44` over the sixth export. In the native app, the missing CLZ2023 recording left the minute, paused clock, exact position and observed volume readable offline. With the verified file restored and zero lead-in, both chart tooltips reported volume 2 at 99.01 at record 2. Next candle published record 3 with volume 3 in the new 15-second bar and cumulative volume 5 in the minute. Record 4 stayed hidden.

The first chart took 827 ms, paused replay 987 ms, Event 267 ms, capture 634 ms, exact reopen 985 ms and Next candle 259 ms including UI Automation. Working set rose from 184.5 MiB to a peak of 237.0 MiB. The journal used a plural label for one trade, since revised. One Alt+F4 attempt needed a title-bar close.

The Release build passed but two workspace test runs each passed 45 of 46 tests. The fractional timestamp test also failed on cleanup in three isolated runs. The test closed its window during the initial catalog refresh. Windows refused to delete the open history database. On Linux an isolated headless probe found open test files immediately after close in nine of ten runs. Waiting for refresh left none open in ten runs. The test now waits for the initial refresh before checking the offline annotation and closing the window.

The eighth Windows check used Release patch `6d05369cfa9b8eef9ac6564710d0f0b0a76a7115e0ff035f05bd173a052eb4db` on Windows 11 Pro x64 build 26300, SDK 10.0.302 and runtime 10.0.10. All 54 workspace tests then present passed. Three more fresh processes each passed the previously failing fractional timestamp test with no history database or sidecars left open. A temporary analyzer lock cleared after shutting down the compiler server. This check covered automated regressions only.

### Flagged event and damaged journal entry

An isolated Linux Debug run repeated the incomplete trade case with the channel loss flag on the selected instrument. The first chart took 805 ms. Seeking to second 3 took 67 ms. Record 4 remained the completed cursor, depth was unavailable and the pending trade stayed hidden. Peak observed RSS was 264,300 KiB.

After closing the app, the check replaced one unrelated test bookmark’s checksum with zero bytes in the disposable profile. On restart Refresh listed the registered contract, M1 loaded from cache and Journal named the damaged entry. The intact note and saved interval were visible. Zero-lead replay restored record 4 with depth unavailable. Event published two at 100 at record 7 and restored an empty book at record 8. Peak observed RSS after restart was 259,344 KiB.

### Confirming a replay preview and canceling minute rollups

An isolated Linux Debug run registered a synthetic one-minute ESZ2023 extract. The first chart took 826 ms. Two trades shared the exchange timestamp 11.000000037 seconds after midnight. Event reached record 2 at the displayed clock 00:00:11.0000001 UTC. **Seek preview** without moving the slider kept record 2 and volume two at 99 on both charts. Event then reached record 3 at the same clock. Moving the slider to 00:00:38.5714286 left the clock unchanged until confirmation. The confirmed clock update took 37 ms including AT-SPI polling. Peak observed RSS was 256,036 KiB.

A separate in-process Linux probe requested a year of minute intervals from a sparse synthetic candle dataset and scheduled cancellation after 10 ms. Historical projection stopped after 40.6 ms and replay after 11.0 ms including scheduling. The group then accepted a request at its original start and returned 527,040 intervals. These single observations include concurrent build activity.

The ninth Windows check used Release patch `970f93a651ebcd4a5cd9e80e396198f1c0b5c7611b0f1fc97b6b1546151aa769` on the same Windows 11 machine. Locked restore and all 62 workspace tests then present passed in the isolated export. The tests took 29.52 seconds and left no SQLite history files or sidecars. This automated check preceded the changes to progressive selection and tape presentation.

### Progressive selection and a large execution tape

A Linux Debug run registered two synthetic CLZ2023 recordings spanning midnight. The first minute had a verified tick of 0.01. The next recording had no confirmed tick. The first preview took 856 ms. Picking both endpoints on the single candle kept the selection at 23:59–00:00 when the complete three-minute chart appeared at 4.916 s. The tick field cleared. The saved bookmark contained exactly that interval and no supplied tick.

The next two minutes contained 520,118 synthetic trades. During preparation, **Pick range** responded and **Cancel** updated the status in 12 ms without publishing any trades. Loading again took 3.094 s to the accessible count. The first visible execution was record 2. **Hide footprint** changed its label in 16 ms. Ctrl+End reached the last execution at record 520,119. Peak observed RSS was 397,388 KiB. These timings include native input and accessibility polling. The [progressive loading tests](../tests/TauTick.Desktop.Tests/ResearchWorkspaceTests.Progressive.cs) also check that the list can jump to the last row without reading the full dataset and cancellation retains the prior tape.

A separate Linux Release headless probe supplied 520,118 prepared synthetic executions to the pane. Binding the tape and its summary took 3.55 ms and allocated 4,016 bytes on the dispatcher thread. Toggling footprint visibility took 0.44 ms with 864 bytes allocated. These single measurements exclude source reading, preparing the trade array and painting. The same probe confirmed that a 0.25 provisional tick changed to 0.1 when the final selection included the folder containing the definition.

The tenth Windows check applied patch `c1716ae05ec778ddede275f90235258d9f0a187ef278e293f5ca12f4fc89b431` to an isolated export. Locked restore and all 67 Release workspace tests passed on Windows 11 Pro x64 build 26300 with SDK 10.0.302 and runtime 10.0.10. The tests took 31.23 seconds, including progressive field edits, automatic tick reconciliation, tape navigation and cancellation. The export had no residual SQLite files. This run covered automated tests. The large interactive tape timings above are Linux measurements.

### Typed UTC boundaries and depth without candles

On 2026-12-23 UTC an isolated Linux Debug run registered the [synthetic ESZ2023 extract](../tests/TauTick.Desktop.Tests/Fixtures/replay-price-history.mbo.dbn.zst) and opened the noon minute on November 14, 2023. Entering either `12:00:01.999999999` or `12:00:01.000000037` displayed the 100 ns precision requirement and kept record 5 selected. **Event** advanced to record 6 at the same exchange nanosecond. Seeking to `12:00:01` and `12:00:01.000000100` reached records 4 and 6 in 36 and 40 ms respectively, including accessibility polling. Journal refused both invalid interval endpoints. A read-only SQLite check found just the corrected interval, from `12:00:01.9999999` to `12:00:03.0000001`. The [UTC entry tests](../tests/TauTick.Desktop.Tests/ResearchWorkspaceTests.TimeEntry.cs) also cover point saves and offset conversion.

The adjacent 15-second chart from 12:00:15 to 12:01 contained three quiet intervals and 45 valid one-second samples. After wheel zoom, dragging the price axis exposed prices 98.5 and 99.5 around the resting bid at 99. Vertical panning moved the bid down. Double-clicking the price axis restored the centered bid and kept the zoomed time labels in place. Peak process RSS was 268,168 KiB.

The eleventh Windows check used Release patch `84de7eddf55a2eac7fd1b5628f1b2519e20d0423a90620428f5089d437b8a40e` on Windows 11 Pro x64 build 26300. Locked restore and all 108 focused tests passed, including 82 workspace tests, one named-group seek test and 25 chart interaction tests. The precision and price-axis checks on this patch were automated.

### Capturing a second observation after relocation

On 2026-12-23 UTC an isolated Linux Debug run registered two synthetic ESZ2023 recordings spanning midnight on November 14, 2023, with a sibling definition setting the tick to 0.1. From the load click, the first accessible M1 preview took 959 ms. The two-minute chart showed four execution prices. Compressing the price scale left the rows in the tape and displayed the prompt to stretch the price axis. Resetting that axis restored footprint rows at both minutes without changing the time range.

After saving the interval, both recordings were renamed and moved to another folder without the definition file. Registering the new folder and opening the interval with zero lead-in allowed stepping from the final event on day one to the first of two tied trades at midnight. **Save exact event** recorded two observed trades with volume 5. A read-only check of the journal confirmed the 0.1 tick on both segments in both observations. Peak process RSS was 268,212 KiB.

After restart the new capture opened at segment 2, record 1 with 3 at 99.2 on both charts. **Event** added 4 at 99.3 on record 2 at the same nanosecond. Seeking back to 100 ns before midnight and then to midnight took 67 and 42 ms to the updated clock, including accessibility polling. The UTC seek included both tied events. These timings use a four-print fixture. The [relocation tests](../tests/TauTick.Desktop.Tests/ResearchWorkspaceTests.Coverage.cs) also cover conflicting definitions at the destination, changed revisions and mismatched tick sizes.

The Linux locked restores and Debug builds of the solution and native desktop test host passed with zero warnings and errors. The first combined run ended on SIGTERM before two test projects finished. A complete rerun of `dotnet test TauTick.slnx --no-build --no-restore` passed all 1,030 tests across six projects with no skips.

### Interrupted replay and exact recovery

On 2026-12-23 UTC a Linux Debug probe used a synthetic ESZ2023 clear at midnight followed by 100,000 one-lot trades at 100 µs intervals. It interrupted a forward advance and separately requested an exact event in an absent segment. At read-ahead limits of 1, 32 and 65,536, all six interrupted readers released their reservations and rejected reuse. Rebuilding at the accepted cursor restored record 1 with zero volume. The next step reached record 2 with volume 1. The [runtime regression tests](../tests/TauTick.Desktop.Tests/ResearchWorkspaceTests.Interruption.cs) also cover a mismatched gap notice, tied events across a recording boundary, overlapping requests and cancellation during a single event step.

An isolated Linux Xvfb run registered the same fixture. With the solution tests running concurrently, the first accessible M1 summary took 2.829 s. At a read-ahead limit of 32, canceling a seek to 00:00:10 kept both charts at record 1 with no trades. **Event** showed the first trade at 99 on both charts. During playback a pause held record 3,384. The next step reached 3,385 and both charts showed volume 3,384. Seeking back to midnight took 42 ms to the updated clock and cleared the displayed trades. Peak observed RSS was 268,016 KiB. These timings include accessibility polling.

The Linux Debug solution suite passed all 1,035 tests. Windows 11 Pro x64 build 26300 with .NET SDK 10.0.302 and runtime 10.0.10 passed locked restore and all 91 Release workspace tests in an isolated export of code patch `efd300826249812c111fd0fb978ace30cadc6189e9192627b3c8f39e9ecbffe4`. The tests took 37.02 seconds with no skips. All five interruption cases passed on both platforms. This Windows run covered automated tests only.

### Equivalent instants and restored playback controls

On 2026-12-23 UTC the Linux Debug solution build passed with zero warnings and all 1,043 tests passed without skips. The eight new [replay clock cases](../tests/TauTick.Desktop.Tests/ResearchWorkspaceTests.ReplayClock.cs) cover equivalent positive and negative offsets, MBO retries, heatmap gaps and resting quantities, CSV stepping, tied prints one nanosecond before the exclusive end, a trailing channel notice and restored controls. A separate 20,000-print probe with two preceding tied trades stayed at record 2 with no trades on successive seeks to noon UTC, 13:00 +01:00 and noon UTC. The end frame reopened as finished.

In isolated Linux Xvfb with Openbox, AT-SPI and a temporary profile, the [synthetic price-history fixture](../tests/TauTick.Desktop.Tests/Fixtures/replay-price-history.mbo.dbn.zst) produced its first accessible M1 summary in 1.793 s with the solution tests running. A replay ending at 12:00:01.0000001 UTC displayed records 5 and 6 at that same time. Neither had published a trade. After saving both exact positions and restarting the app, record 6 reopened with **Play**, **Event**, **Next trade** and **Next candle** disabled. A seek to 13:00:00 +01:00 restored record 4 at noon UTC in 42 ms and enabled playback. Reopening record 5 still allowed a step to 6, which disabled further steps. Inspected captures agreed with the control states. Peak observed RSS was 307,760 KiB before restart and 277,256 KiB afterward. Times include accessibility polling.

Windows 11 Pro x64 build 26300 with .NET SDK 10.0.302 and runtime 10.0.10 passed locked restore and all 99 Release workspace tests in 39.64 s with no skips. This isolated export used patch `82317f94c5776c0f27ddb3ce4b217b1a4966fcc0869067267d81d8ddb2b12162`. The eight replay clock cases passed. This run covered automated tests only.

### Loss notices between tied events

On 2026-12-23 UTC a Linux Debug probe used a synthetic ESZ2023 trade, two same-channel loss notices and a recovery clear one nanosecond before the exclusive end. The next trade was exactly at the end. At read-ahead limits of 1, 97 and 65,536 with clock offsets of −05:30, UTC and +01:00, all nine runs stepped from record 2 through notices 3 and 4 to record 5. Volume stayed at 2. The last heatmap column flagged a gap and closed with an available book. Separate fixtures verified immediate recovery after one notice and exact reopening of the second of two trailing notices without recovery. The [notice regressions](../tests/TauTick.Desktop.Tests/ResearchWorkspaceTests.Notices.cs) also cover a carried book across midnight, other channels, interruptions inside unfinished trades and resumption before the first completed event.

In an isolated Xvfb and D-Bus session with Openbox and a temporary profile, the first accessible M1 summary took 869 ms after loading the registered fixture. The app saved observations at both notices. After restart the Journal and the replay clock identified each by segment and record. Both retained the last execution of 2 at 99 and showed unavailable depth. From notice 3, **Event** moved to notice 4 and then the clear. From notice 4 it reached the clear in one step. The clear showed an empty book with playback and stepping disabled. Seeking back to noon UTC with a +01:00 timestamp took 69 ms to show record 1 and enabled stepping. Inspected captures agreed with the AT-SPI states. Peak observed RSS was 290,616 KiB before restart and 284,228 KiB after restart. Times include accessibility polling. The seek ran alongside the solution suite.

The Linux Debug solution build finished with no warnings or errors. All 1,050 tests passed with no skips, including seven new notice cases. The original tied loss and recovery fixture now stops at the loss on **Event** and on the first step from a reopened trade. A direct seek through the same timestamp includes the recovery.

On Windows 11 Pro x64 build 26300 with .NET SDK 10.0.302 and runtime 10.0.10, locked restore and all 106 Release workspace tests passed with no skips. The tests took 43.97 s and included the seven new notice cases. The disposable export used patch `f02e0165cd3ea319595de135c991786ad93db777f20f3d56239a46566a1f35fd`. This check covered automated tests only.

### First step after replay warmup

On 2026-12-23 UTC the six [replay start cases](../tests/TauTick.Desktop.Tests/ResearchWorkspaceTests.Warmup.cs) reproduced stops before the requested interval or in the wrong candle. All six passed after the correction. Linux Debug passed all 416 desktop tests with no skips. A separate one-second quiet interval probe finished on the first event, trade or candle step with the same resting ask of 4 at 101 as a group first positioned by clock. In the 15-second fixture, a publication one nanosecond before noon followed by trades at noon plus one nanosecond and 12:00:15 gave the same first candle step at 12:00:15 on a fresh group, after a time seek and after reopening an exact bookmark.

A second Linux probe saved the opening state with a clear followed by loss notices two and one nanoseconds before noon. Reopening kept record 1 and notice 3 with depth unavailable. The event step reached the clear at record 4, the trade step reached the late print at record 5 and the candle step reached record 6. All 27 combinations of step, UTC offset (−05:30, UTC, +03:00) and read-ahead (1, 97, 65,536) passed.

On Windows 11 Pro x64 build 26300 with .NET SDK 10.0.302 and runtime 10.0.10, locked restore and all 112 Release workspace tests passed with no skips in a disposable export of patch `98c0fb9967d018fe2359970da256eea982b1dd2431e7f84a599e75fe2f7a1f76`. The tests took 44.58 s and included the six replay start cases. Both platforms used automated checks for this change.
