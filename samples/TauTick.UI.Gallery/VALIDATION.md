# Pointer zoom and panning

2026-12-31, TAU-73 on the [Desktop validation setup](../../docs/workspace-validation.md#pointer-zoom-and-panning).
On Linux at 100% and 200%, the Debug gallery started in `toolbar`. Wheel zoom and
diagonal pan from a blank margin moved the synthetic candles and preserved
the gap and 100.25 marker. The chart menu selected **Scroll** and each axis
still scaled independently. **Fit** restored the full chart. After Ctrl+R,
the plot wheel zoomed both axes again. The SYN chart in `layouts` also
accepted wheel zoom, blank-space pan and scene reset. Inspected captures
showed readable price labels clear of the time ruler.

At 100% in a disposable build of the same sources, an intentional invalid
property in `ToolbarScene.axaml` surfaced a reload error. Correcting it and
changing the preview height grew the chart from 308 to 348 DIP. Wheel zoom
worked and restoring the file returned the chart to 308 DIP in the same
process.

After combining TAU-73 and TAU-65, the Windows Debug gallery at 100%
kept the 100.25 marker and the gap through wheel zoom and a diagonal drag
from empty space. **Fit** restored all three candles. In `layouts`, six
downward wheel units over SYN changed both axes in that pane and left
Reference unchanged. Ctrl+R restored the side-by-side charts.

On 2027-01-01 at [150% Windows display scaling](../../docs/workspace-validation.md#compact-price-labels-and-fractional-scaling),
the Debug gallery reported a render scale of 1.5. In `toolbar`, six
downward wheel units and a drag from the blank margin kept the gap and
100.25 marker visible. In `layouts`, wheel zoom moved only SYN. Ctrl+R
restored the original layout. Inspected both scenes in a disposable host.

# Chart grip and tab drop feedback

2026-12-30, TAU-65. See the [Desktop record](../../docs/workspace-validation.md#chart-and-tab-docking)
for the base revision, isolated Linux X11 setup and Windows follow-up.
Debug gallery assembly SHA-256
`15ebacda33f77375d3d7c2c0dba0fa2a434367f4633fd4e508583456d52ef63b`.
Used `--scene toolbar` at scale 1 with the synthetic minute bars, AT-SPI,
native pointer and keyboard input and inspected captures.

- At 1040 DIP, dragging the first tab over the second outlined the second
  header. Escape cancelled. Hovering over **+** showed an insertion line
  and release moved the first tab to the end. Ctrl+R reset the order.
  Clicking the grip reported the Desktop action. Exercised **Fit**.
- In the same process, changed `ChartGrip` in `ChartToolbar.axaml` from
  20 to 32 DIP. The left side widened by 12 DIP and **×** stayed fixed.
  An intentional `Broken` property produced a line 8 reload error. Restored
  the original file, verified the 20 DIP grip again and reset with Ctrl+R.
- Switched to 560 DIP. The grip and close control remained at opposite
  ends of the 24 DIP row. One click on **×** showed **Choose a widget**.
  Reset restored the chart and the gallery exited normally.

### Escape after leaving the strip

2026-12-30, same Linux setup, corrected gallery assembly SHA-256
`a40f009c1d7318643900c251605d03d25ef77abd51bc23e964d590264066f583`.
The new test reproduced a captured drag surviving Escape when the menu
had focus. The window now receives Escape before the focused control.
At 1040 DIP, held the first tab over **+**, pressed Shift+Tab to focus
**Gallery** and pressed Escape. The insertion line disappeared before
release and both tabs stayed in order. A second drag appended the tab.
Ctrl+R restored the order. The grip request and **Fit** still worked.

The first reload probe missed the button markup and timed out. With the
corrected probe, AT-SPI measured **+** changing from 32 to 48 DIP live in
`ContentTabBar.axaml`. An intentional `Broken` property reported line 21.
Restoring the original source returned **+** to 32 DIP in the same process.
Reset, switched to 560 DIP, closed the chart to show the chooser and reset
again to restore the grip. The source matched its original hash.

### Tab presses before the drag threshold

2026-12-30, same Linux setup, gallery assembly SHA-256
`0a83ed5624d615dbef3bb3eb8d9895c7c3953467e0dfa9f666e119cfb3ebaa61`.
Moving 3 px during a click on the second tab still selected its chooser.
Back on the synthetic chart, Escape after 3 px cancelled the press. Moving
on to the second tab and releasing left the chart selected and the order
unchanged. Repeated the highlight, Shift+Tab, Escape, append, grip, Fit,
reset and compact close checks above. The toolbar stayed 24 DIP high.
The live **+** width change, line 21 reload error and recovery passed
again in one process. The restored AXAML matched its original hash.
Windows input and inspected captures were pending for this build.

### Chart grip with a fractional-hour clock

2026-12-31, [combined docking build and environments](../../docs/workspace-validation.md#docking-with-appearance-and-display-time-zone).
Ran `--scene toolbar` with synthetic minute bars on Windows at 100% and
125% and on isolated Linux X11 at 100%. Inspected native captures at
1040 and 560 DIP. The clock read **05:45:01 UTC+05:45** and the axis
showed the same offset. The grip and close control remained visible.

- On Windows a 3 px click selected the second tab. Escape before the
  drag threshold cancelled a second press. Holding over the other header
  showed a highlight. Moving to **+** showed the insertion line. Shift+Tab
  moved focus to **Gallery** and Escape cleared the line before release.
  Dropping on **+** reordered the tabs and Ctrl+R restored them.
- On both systems, clicking the grip reported a drag request. In each
  running process, a live AXAML edit widened the grip from 20 to 32 DIP.
  HotAvalonia reported an intentional invalid property on line 8. Restoring
  the original source restored the 20 DIP grip. After reset, **×** showed
  the chooser at 560 DIP and Ctrl+R brought back the chart. The Windows
  checks also exercised Play, Pause and Fit after recovery.

The first Linux driver queried the window before it appeared. Waiting for
the gallery PID and mapped window resolved the timing issue. The Windows
driver needed a native activation click and a capture of the visible client
rectangle because the offscreen bitmap was black. Both Windows scales
passed. The AXAML hash matched the original after each reload check.

# Fractional-hour replay clock

2026-12-30, TAU-70 on the [Desktop validation setup](../../docs/workspace-validation.md#chart-and-replay-display-time-zone).
Debug gallery assembly SHA-256
`c0d9e91672ab6f97b07a31cebc5f6e63b3db096794602c145f812845b5e1c728`.
At 100% in Light, the synthetic toolbar showed **05:45:01 UTC+05:45** beside
the pin at both 1040 and 560 DIP. Inspected captures showed the matching
offset on the time axis. Play, Pause, Step, Seek UTC and Ctrl+R worked.
The seek result retained the entered UTC value.

In the same process, changing **Fit** to **All** in the shared toolbar
updated the visible button. An intentional invalid property on the position
label produced a reload error at line 89. Correcting it with **OK** and
restoring **Fit** updated the button again. Reset, Play, Pause and Fit
worked after recovery. The process exited normally. Native Windows
verification is pending.

# Desktop and gallery palettes

2026-12-30, TAU-66, [Desktop snapshot and isolated Linux setup](../../docs/workspace-validation.md#desktop-appearance).
At scale 1 the gallery opened the synthetic toolbar in Light even with
Dark saved in Desktop and `TAUTICK_THEME=dark`. Native input and inspected
captures covered both palettes at 1040 and 560 DIP. The selected tab and
header changed colors while the chart and its toolbar stayed dark.
Adding a tab showed a chooser. Alt+G then R restored the synthetic chart.

In the same process, changing the toolbar scene title updated the preview.
An intentional invalid property showed a reload error. Restoring the original
markup brought back the title and working Play, Pause and Reset controls.
Desktop's saved appearance file was unchanged after exit. Windows interaction
remains pending.

# Gallery menu and header reload

2026-12-30, TAU-67. The [Desktop record](../../docs/workspace-validation.md#desktop-menu-and-shared-window-decorations)
identifies the working snapshot, Debug build, isolated Linux X11 setup and
pending Windows checks. Earlier examples of Desktop commands in the gallery
describe the former shared menu.

- Opened the synthetic toolbar at 1040 DIP and switched to 560 DIP.
  In Light at scale 1, **+ → New Tab** showed a chooser. Alt+G then R
  restored the original tabs and chart. Ctrl+4 opened the sample inventory.
  In Dark at scale 2, checked Play, Pause, Ctrl+R and **Gallery → Reset scene**.
- In the scale 1 process, temporarily widened the reserved drag region in
  `WindowHeader.axaml` from 32 to 76 DIP. The tab strip narrowed and showed
  overflow arrows. The intentional `Broken` property produced a reload
  diagnostic for line 5. Corrected the width to 54 and restored 32. AT-SPI
  measurements and inspected captures confirmed each change in the same
  process. After recovery the caption buttons, new tab and pointer-driven
  menu reset worked. Both gallery runs exited normally.

# Single-pane tabs and dividers

2026-12-30, TAU-64, Debug on Ubuntu 24.04.5. See the [Desktop record](../../docs/workspace-validation.md#single-pane-tabs-and-chart-close)
for the working snapshot, isolated X11 setup, tests and Windows follow-up.
Used the gallery's synthetic minute bars, PID-scoped AT-SPI, native pointer
and keyboard input and inspected captures.

- **Toolbar passed.** At scale 1, toggled Play and Pause, created a tab,
  filled its only chooser and added a second chart. Dragged beside the
  divider, closed a chart, split below, closed the empty pane and closed
  the remaining chart. The chooser filled the preview. At both scales the
  compact preview gave the charts 263 and 264 DIP with a 1 DIP line.
  At scale 2, closed the left chart, added a chart again and tested Tab
  from the ellipsis and Enter on **×**. Reset restored the SYN sample.
- **Dock layouts passed.** Dragged beside the vertical line, enabled
  **Stack panes vertically**, then dragged beside the horizontal line.
  At scales 1 and 2, the visible line and transparent target measured
  1/7 and 2/14 pixels respectively. The scale 2 drags moved the dividers
  150 and 80 pixels from presses 4 pixels off the line.
- **Reload passed.** Early runs exposed a retained chart parent after
  reloading the template, unequal initial widths and extra document
  borders. Rebuilt the preview controls on reload, reset both proportions
  and removed the adjoining borders. Rechecked the layouts. At each scale,
  a temporary heading appeared, an invalid property produced a reload
  error and restoring the source recovered the toolbar in the same process.
  Ctrl+R and normal exit succeeded. Removed all temporary edits.

# Fluent 2 rollout

2026-12-29, TAU-61 working tree on `90e942f`. See the
[host record](../../docs/workspace-validation.md#fluent-2-desktop-and-replay-inspector)
for the final source identity, Linux environment, Release isolation and
pending Windows checks. Earlier catalog results below describe the gallery
before the production hosts adopted Fluent 2.

- At scale 1, selected October 30 through November 2 in the calendar,
  switched palettes and inspected availability, endpoints and range fill.
  Compact density and a 560 DIP window stacked the months. Tested keyboard
  menu opening, disabled actions, toggle selection, Settings validation,
  reset and toolbar overflow. In Layouts, dragging the divider to a 103 DIP
  chart exposed the Dock arrows. Left and Right switched SYN and Pinned
  with a 24 DIP tab row. Reset restored equal widths.
- At scale 2, inspected the expanded Icons catalog and the caption marks.
  In Dark, Tab moved from Play past disabled Pause to Step event with a
  visible focus border. Applied a Settings draft, canceled another edit and
  reset to the sample.
- With Settings open in Debug PID 1131312, editing the shared heading in
  place rendered **SYN settings**. Adding an invalid `Broken` property
  surfaced the file, line and property in the reload error. Correcting the
  edit rendered **SYN restored** in that same process. Restoring the source
  and resetting returned **Presentation settings**. All probes were removed
  and both native gallery sessions exited cleanly.

# Fluent 2 catalog

2026-12-28, TAU-60 working changes on `b535a26`. The [catalog](README.md#fluent-2-catalog) used Avalonia 12.2.2, Dock 12.2.0 and SDK 10.0.116 on Ubuntu 24.04.5. The Debug gallery ran on a private 2400 × 1800 Xvfb display with Openbox, D-Bus and temporary XDG directories. Inspection used PID-scoped AT-SPI, XTEST and local captures. Scale was 1 unless indicated.

- At 560 and 1040 DIP the Controls scene showed the required-name error and disabled action. The wide view added the grouped sidebar. Compact density reduced Action from 32 to 28 DIP. Inspected hover, held press, selection and keyboard focus in Dark. Entering SYN cleared validation. Changing width preserved the draft. Reset cleared it and kept the preview settings.
- Inspected typography, spacing, icons and both palettes. The three caption targets aligned in normal and maximized windows. Maximize changed to Restore and back. The normal window regained its dimensions. Caption buttons measured 38 pixels at scale 1 and 76 with `AVALONIA_GLOBAL_SCALE_FACTOR=2`. Choosing Compact or Wide while maximized restored the previous height and requested width at both scales. Minimize hid the window, and Close exited cleanly.
- In Layouts, selecting Pinned and dragging the Dock splitter changed two 392 DIP charts to 312 and 472 DIP. Reset restored equal panes and SYN. At compact width each chart measured 250 DIP. Inspected dark Dock tabs, chose Chart and History in Navigation and exercised all seven original shortcuts. The toolbar switched Play to Pause in place, responded to wheel zoom and Fit, and switched content tabs. Checked the library, calendar, empty and conflict samples and Settings validation.
- In PID 863706 a shared heading size and accent edit rendered with Dark and Compact active. A file replacement initially timed out after 15 seconds. In-place writes worked. Changing the shared Apply label, adding an invalid property and correcting it showed a reload error and recovery in the same process. **Save draft** applied the sample. Restoring **Apply** and resetting worked. All probe edits were reverted.
- A follow-up check found stale compact resources after recompilation. After moving the include into window AXAML, in-place edits to `TauControlHeight` changed Action from 28 to 42 DIP and back to 28 in Debug PID 878820. Inspected both widths with Dark active. Reset and reselecting Compact kept the new height. Editing in Normal left Action at 32 DIP and the next switch to Compact used the edit. Malformed markup produced a visible reload error. Correcting it restored 42 DIP and reverting the probe restored 28 DIP in that process.
- The same run verified the `gallery` tab names **Gallery / controls** and **Gallery / settings** and the `StateToggle` name **Selected toggle** through AT-SPI before and after reload. The scene and palette survived the edits. The gallery exited normally.

Locked restore and Release builds passed for the solution and both native harnesses. Release tests passed for UI (33 after the follow-up), Desktop (468), Replay Inspector (25) and Charting (71). Desktop opened a second workspace tab and Replay Inspector stepped the sample at price 99. Both Release hosts exited normally. Their output and the shared UI output included the Lucide notice and excluded the gallery, synthetic data assembly, Fluent 2 theme package, HotAvalonia, runtime XAML loader and diagnostics.

Windows was unavailable. Windows launches, input, reload and visual checks at both widths, including normal and maximized caption alignment at 125% and 150%, remain open. Linux virtual scaling does not establish physical DPI, Wayland or Windows behavior.

# Cache maintenance

2026-12-27, TAU-57 working changes on `e6a9c69`, Debug gallery with Avalonia 12.1.5, scale 1. Windows build 26300 used SDK 10.0.302, UI Automation and native input. Ubuntu 22.04.5 under WSL2 used SDK 10.0.114, a private Xvfb display, D-Bus, Openbox and XDG profile with AT-SPI and XTEST. Both runs started the [library scene](README.md#data-library-scene) at 560 DIP. Inspected captures showed the action row, 32 KiB eligible and 84 KiB pinned. Cancel during simulated rebuild retained the prior data. Ctrl+R reset the scene. The wide preview at 1040 DIP retained the rows. A simulated clear reduced the next estimate to zero.

On both platforms a temporary AXAML label change to **Review cache…** appeared in the running process. An invalid button property reported a reload error. Correcting it to **Inspect cache…** and restoring **Manage cache…** updated the accessible name. The restored action opened the preview again. WSL did not detect the change on the Windows mount, so the Linux reload check used a disposable copy of the gallery and its dependencies on the Linux filesystem. [Production checks](../../docs/workspace-validation.md#cache-maintenance)

# Recording calendar

TAU-59 working changes on `b535a26`, 2026-12-28. The [calendar scene](README.md#calendar-scenes) ran in Debug at scale 1 on Windows build 26300 with SDK 10.0.302 and Ubuntu 22.04.5 under WSL with SDK 10.0.114. The Linux run used a disposable Linux-filesystem copy and private Xvfb, D-Bus, Openbox and XDG profile. PID-scoped UI Automation and AT-SPI located targets for native keyboard and pointer input.

Inspected captures on both systems showed the two months at 1040 DIP and stacked, scrollable months at 560 DIP. Shift+click extended Friday 30 October through Monday 2 November 2026. The synthetic availability marks distinguished absent Saturday from Sunday. Typing `esh` showed March 2027. On Linux, Enter and Shift+Right extended the selection and displayed focused-day detail. A temporary invalid AXAML property triggered a reload error on each platform. Correcting it and resetting in the same process restored interaction. A reverse drag preserved both endpoints and the corrected orange Open action. [Production checks](../../docs/workspace-validation.md#two-month-selector)

In the `conflict` scene on both systems, typing `nqz6` put the two exact NQZ6 entries ahead of MNQZ6 and kept Open disabled until a source was chosen. At 1040 DIP, Down opened the instrument list, two more Down presses moved to the backup and Enter accepted ID 8. After Ctrl+R and switching to 560 DIP, a pointer selection accepted the primary (ID 7). Inspected captures showed distinct entries, the selected source and the enabled action in each layout.

On both systems at 1040 DIP, clicking October 29, moving the pointer over October 12 and pressing Right then Left left only the October 29 detail visible after two seconds. Alternating hover and arrows then showed one tooltip at a time for November 4, November 1, October 30 and October 31. At 560 DIP, switching to ESH7 and dismissing the filtered list with Escape preserved the October 30 through November 2 range. After a reload error and a visible label correction in the same process, restoring the source and pressing Ctrl+R allowed a reverse drag from November 2 to October 30. Shift+Left extended the range to October 29.

## Earlier single-month picker

On 2026-12-27 the TAU-55 working changes on `1a499d7` ran in disposable Debug gallery copies with Avalonia 12.1.5 at scale 1. Windows 11 Pro 10.0.26300 used SDK 10.0.302, PID-scoped UI Automation and native input. Ubuntu 22.04.5 under WSL2 used SDK 10.0.114, a private Xvfb display, D-Bus, Openbox and XDG directories with PID-scoped AT-SPI and XTEST.

On both platforms the [calendar scenes](README.md#calendar-scenes) opened at 560 DIP. Clicking 30 October 2023, moving right twice and pressing Enter in range mode included 1 November and left one missing day. The accessible starting label included the ISO date, UTC recording day, provisional status, unknown end and cache state. Reset returned to one date. Ctrl+5 showed the empty message and Ctrl+7 required a source. Inspected captures at 560 and 1040 DIP showed aligned weekday columns and a scrollable calendar above the fixed summary. Tab from the conflict date reached the dated source selector. A keyboard choice enabled Open and Reset disabled it again.

In the same gallery process on each platform a temporary shared AXAML edit changed **Open chart** to **Open selection**. An invalid button property produced a reload error. Correcting it to **View selection**, restoring **Open chart** and exercising the picker again verified recovery.

After the refresh and focus changes, both compact galleries reported no matches for `xyz`. Ctrl+R restored the sample, the cross-month range again showed two recordings and one missing day, and Ctrl+7 showed the source selector. These checks cover native controls and accessible names. Screen-reader speech, physical DPI changes, GPU latency and Wayland remain unverified. [Production chart and timing checks](../../docs/workspace-validation.md#recording-calendar)

# Data Library

2026-12-27, TAU-51 working changes on `cb44470`, Debug, Avalonia 12.1.5. The [library scene](README.md#data-library-scene) ran from disposable source copies at scale 1. Windows 11 build 26300 used SDK 10.0.302, PID-scoped UI Automation and native input. Ubuntu 22.04.5 under WSL2 used SDK 10.0.114 with isolated Xvfb, Openbox, D-Bus, XDG profile, AT-SPI and XTEST.

On each platform, startup selected the synthetic folder. Pointer input added the unavailable example, started the simulated scan, canceled it and selected Compact. Ctrl+R restored the November inventory. Inspected wide and compact captures showed readable filenames, wrapping and scrollable lists. Changing the shared Rescan label to “Scan now” appeared in the running process. An invalid button property reported a reload error. Correcting it to “Retry scan” then restoring “Rescan” recovered in the same process. Rescan and Cancel worked again. Both processes exited normally. [Production workspace checks and limits](../../docs/workspace-validation.md#data-library)

# Compact chart toolbar

Recorded 2026-12-19 for TAU-38, Debug on `7b3fceb` plus working changes,
Avalonia 12.1.5. The native [toolbar scene](README.md) exercised the shared
AXAML before Desktop integration on Windows 11 Pro at 100% and Ubuntu 22.04.5
under WSL/X11 at 100% and 200%. Windows used UI Automation with native input.
Linux used a private Xvfb display, Openbox, D-Bus, temporary profile, AT-SPI
and XTEST. See [Desktop measurements](../../docs/workspace-validation.md#compact-chart-toolbar)
for the environment and scale limits.

At 1040 and 560 DIP the invented SYN chart showed one dark 32 DIP toolbar.
The compact split kept Play/Pause, the pin and pane menu in the first pane,
and a shortened symbol, timeframe, target and Select range in the other.
Hovering the second symbol exposed its full name. The runs exercised Play
and Pause, group and pin popups, history, width changes, split and Reset.
Linux at 200% also exercised keyboard entry in the UTC seek field.

Changing the shared color, introducing invalid AXAML and correcting it showed
an edit, visible error and recovery in the same process on each system.
Inspected local captures include `wgedit`, `wgerr`, `wgrecover` (PID 33260),
`lgedit2`, `lgerror2`, `lgrecover2` (PID 151591), `lgprice`, `gwfinal` and
`g2final`. A later Windows test host sent a simulated 192 DPI change to the
gallery window at compact width and exercised Play/Pause (`wg2`). Physical
Windows 200% and scaled popup behavior remain open. No fixtures or captures
were added to the repository.

The TAU-38 keyboard recheck at 100% used the compact toolbar on both
systems. Tab reached Play, Enter started playback and Space opened the
read-only timeframe. Escape and Tab returned to transport for a keyboard
pause. Inspected `gtime`, `gpause`, `wgtime` and `wgpause`. The Linux
200% run repeated the keyboard sequence (`g2time`). On Linux at 100%,
changing Fit to All, adding an invalid button property, correcting it and
resetting the scene restored the original toolbar in PID 176053
(`gedit2`, `gerror`, `grecovered2`).

# Content tabs and widget chooser

Recorded 2026-12-13 for TAU-37 on base `45384688` plus the working changes.
Both native Debug runs used the toolbar scene at 1040 and 560 DIP, scale 1,
with pointer and keyboard input and inspected captures. The UI suite passed
11 tests on each platform.

- **Windows** — UI Automation and native input exercised the add menu, two
  independent choosers, a second synthetic chart, the Load workspace sample
  request and Ctrl+R. An invalid property on the shared chooser produced the
  reload diagnostic. Correcting it showed **Choose chart sample**, then
  **Choose a widget** again. The chooser still worked in the same process.
- **Linux** — WSL Ubuntu 22.04 on private Xvfb with Openbox and D-Bus exercised
  the add menu, pane selection, Save workspace sample request and reset.
  The watcher missed a change on the Windows mount. A copy on the Linux
  filesystem passed the same invalid-edit, corrected-label, restore and input
  sequence without restarting the gallery.

The [Desktop checks](../../docs/workspace-validation.md#content-tabs-and-workspace-replacement)
cover actual layout replacement. Physical mixed-DPI coverage remains open.

# TAU-13 integrated header checks

Recorded 2026-11-21. The toolbar scene and gallery window use the shared production
`WindowHeader`, content tabs and compact `ChartToolbar`. Windows native UI
Automation and pointer/keyboard input exercised startup/reset, 560/1040 DIP sizes,
tab context rename, Shift+F10, long/many-tab overflow with pinned +, blank-header
drag/double-click, caption buttons, native edge resize, Alt+Space/keyboard maximize
and Win+Left snapping. Native captures were opened and inspected at scale 1.

A shared Fit-label edit appeared in the same running gallery process. An invalid
AXAML property then produced the visible GalleryStatus reload diagnostic with
source/property/line details; correcting it rendered `Fit recovered` in the same
PID. The label was restored to `Fit` and observed again. These checks were not a
timed reload benchmark. C# changes used an incremental build and a new process.

The affected UI suite passes 9 tests on Windows and Linux. Native Linux Gallery
checks at scales 1 and 2 verified the corrected blank-header double-click/drag,
Shift+F10 and rename-by-click focus retention. Production checks also cover Tab
after rename and saved maximized-window restore geometry. Captures were inspected.
The complete gallery reload/error loop was not repeated on Linux for this task:
a Windows edit of the shared source under `/mnt/c` was not observed by the Linux
watcher in a bounded check, and no reload success is claimed for that attempt.
The observed Windows reload/error/recovery loop is recorded above. Physical Windows DPI,
mixed monitors and Wayland remain unverified. The
[workspace record](../../docs/workspace-validation.md) separates native application
flows, focused tests and remaining scenarios. All synthetic files, profiles,
drivers and captures remain outside Git.

Windows Shift+F10 was rechecked with a full press/release: the focused inactive
tab's context menu remained visible after release. Linux native system-menu
maximize followed by header Restore retained the latest resized geometry; saved
maximized startup and another double-click cycle at scale 2 also retained it.
These sequences pass automated regressions on both platforms. Native captures
were inspected; owned applications exited 0.

# TAU-12 validation and provisional design (historical)

Recorded 2026-11-09 on **aquila**, Ubuntu 24.04.5 x64, Linux 6.8.0-147-generic. SDK **10.0.114**, net10.0, Avalonia/Dock **12.1.5**, HotAvalonia **3.1.5**, runtime XAML loader **12.1.5**, bundled Inter. Native X11/Skia under an owned Openbox/Xvfb screen 1600×1100×24 with GLX disabled, scale **1**, separate D-Bus and temporary XDG profiles. This is software/virtual-display evidence, not physical-monitor or GPU performance evidence.

## Default reload choice and compatibility gate

The initial shared toolbar/settings slice was built and operated before expanding the gallery or integrating the desktop. Shared control text, resource padding/color, native text input and malformed-markup recovery were observed in PID 3829308. HotAvalonia 3.1.5 is MIT licensed and needs no entitlement or IDE. It was chosen because that actual cross-project native probe passed on this pinned stack. Official Avalonia hot reload and DevTools MCP were not installed or licensed.

Two setup failures matter for reproduction: a URI-only style include initially failed to find precompiled markup; using an explicit `Theme : Styles` class gave the resource a stable identity. A C#-only Application root then recompiled resources without updating live controls. Moving the gallery Application styles to `GalleryApp.axaml` allowed HotAvalonia's global resource reload to reapply the application and dependent scenes. Merely installing the package or starting dotnet watch would not have proved this.

## Timing and successive warm edits

Cold launch was measured separately after the initial build: **5.650 s** from starting the built gallery to the mapped native window, with `GALLERY_READY` emitted and controls subsequently inspected. This is one cold process launch, not a filesystem-cache flush or presented-frame measurement. Restore/build time is excluded.

The final uninterrupted measured series used gallery PID **3832005**, private display **:107**, initially the toolbar scene (1040×820 DIP), then settings. From each source write, the driver waited for the tool's reload activity, expected accessible text/bounds or resource pixels, and a native capture update. Captures were opened for inspection. These are polling-based development timings, not instrumented render-frame timestamps.

| Edit | Shared source change | Save to observed update (s) |
| --- | --- | ---: |
| 1 | shared text: Open label | 0.358 |
| 2 | shared text: Fit label | 0.405 |
| 3 | add existing TextBlock | 0.461 |
| 4 | remove existing TextBlock | 0.670 |
| 5 | shared toolbar layout margin | 0.426 |
| 6 | shared color resource | 0.472 |
| 7 | shared padding resource | 0.405 |
| 8 | control template corner treatment | 0.439 |
| 9 | shared settings heading | 0.459 |
| 10 | shared spacing resource | 0.606 |

**n=10; median 0.449 s; worst 0.670 s.** All ten valid saves appeared in the same PID; zero reload failures or process restarts in this measured series. No restore, MSBuild invocation, normal application launcher or tests ran during it. HotAvalonia performed runtime XAML compilation internally. Scene selection remained available; resource reloads recreated dependent views. This small sample establishes the observed loop, not a general performance guarantee.

The disposable driver first needed a bounds-condition correction. An earlier successful series overlapped a separate incremental Release build and is excluded from the reported timing sample. The final series above was repeated without that build. Temporary text, margins, colors and corner changes were then restored to authored source; these experiments are not saved design choices.

After the series, an invalid `Broken` property in shared `SettingsPanel.axaml` produced `Failed to reload`, the source URI and property/type plus line/position. Correcting it displayed a changed recovery heading in the same PID. A separate error check verified the visible `GalleryStatus` diagnostic and recovery. The process stayed alive; no stale success was accepted. Native reset and a later restart check also verified that resetting a scene does not erase the last reload diagnostic.

## Native interactions and reuse

Passed on Linux through PID-scoped AT-SPI targeting, current screen bounds and actual XTEST input, with opened native captures:

- Scene selection/reset and settings startup; compact 560 DIP and wide 1040 DIP sizes, long selected display text, ordinary content tabs.
- Real keyboard Tab focus, hover tooltip and held button press (pressed resource pixels checked), disabled example, checkbox/toggle, text/numeric fields, native selector popup and menu.
- Settings empty-name validation and disabled Apply, editing, selecting the long price-display choice, Apply, changing a draft and Cancel restoring the applied sample, then Reset restoring defaults.
- The existing custom chart with clearly identified synthetic immutable bars, a gap and zero volume; native wheel zoom, inspection crosshair and Fit.
- One saved `TauSurface` change to `#ECF7EF` appeared in the running gallery and in a newly built **Release** desktop toolbar loaded from the exact shared implementation/resources. Same OS/display/scale and idle button state; the resource pixels agreed. Desktop contract-year input enabled Open, the existing indicator manager opened and closed, and desktop normal shutdown returned **0**. The experiment was restored to source afterward.
- Normal gallery close returned **0**. The direct process and its in-process watcher exited; the session wrappers stopped the owned WM/display/bus. No owned gallery/desktop windows were left behind.
- Explicit restart path: a C# gallery-shell change (including a new field and revised reset status) was followed by the incremental build and direct `--scene settings` launch in a new PID. The requested scene and new C# status appeared, the committed inspection helper found its IDs/captured pixels, and error/reset/recovery plus normal close were rechecked. No direct-launch C# hot reload is claimed.

The durable [inspection helper](tools/inspect-linux.py) was executed against the native gallery using its own display/bus/Xauthority and generated a capture outside Git. Disposable drivers, JSON timing data, captures and logs are under `/tmp/tau12-native` on aquila. They are ephemeral evidence, not repository fixtures or test dependencies.

## Automated and packaging checks

Passed: locked solution restore; Debug solution build (zero warnings/errors); final Debug solution tests **215/215** (MarketData 25, adapter 99, Charting 42, Desktop/indicators 43, new UI/gallery 6). UI/gallery tests cover two-way bindings, availability, action dispatch, draft validation/Apply/Cancel, deterministic startup/reset and invalid startup options. Existing desktop tests retain import/error/cancellation, active-chart and indicator ownership checks.

Release desktop dependency-graph build passed with zero warnings/errors. Its files and `.deps.json` contain no HotAvalonia, runtime XAML loader, Fody, gallery or synthetic-data runtime dependency. The Release desktop also launched and was exercised natively without a tooling license/inspector. Central versions and affected lock files were updated deliberately; ordinary restore passes `--locked-mode`.

The local guides' relative links and root discovery pointers were checked (64 local links across the affected entry points/guides). The Linux startup and incremental restart commands ran from the documented repository root; the helper passed syntax and native execution checks. Windows PowerShell command spelling was inspected but not executed here.

## Unverified and limited coverage

| Requirement/environment | Result |
| --- | --- |
| Linux X11 isolated launch, input, shared reload, invalid recovery, shutdown | Passed |
| Windows native launch/input, shared reload, invalid recovery, shutdown | **Not run: no Windows session available** |
| Windows PowerShell commands / UI Automation route | Documented; **not run** |
| Physical DPI/scaling transitions, mixed monitors | **Not run: virtual display only** |
| Linux full desktop/Wayland/portal dialogs; GPU/presented-frame performance | Not run |
| Optional .NET C# hot reload via dotnet watch | Documented separately; not measured or verified |
| Licensed official reload / DevTools MCP | Not used; no entitlement assumed |

Cross-platform native acceptance remains unverified. No pixel-identical Windows/Linux rendering or broader performance guarantee is claimed.

The pale surface, blue accent, Inter text, spacing and small corners are provisional source-backed choices. The library guide owns [component/resource conventions](../../src/TauTick.UI/README.md#resources-fonts-and-component-authoring); the gallery has no runtime visual editor or automatic write-back. No final application-wide redesign is established by this task.


## TAU-11 shared content strip — 2026-11-09

The toolbar scene now uses production `ContentTabBar`/`ContentTabHeader` with
synthetic chart and empty tabs. On Ubuntu 24.04 x64, X11/Skia software rendering,
private Xvfb 2400×1800, Openbox, separate D-Bus/profile and scale 1: native selection,
+, drag reorder and keyboard activation passed with inspected captures. An AXAML
minimum-height edit (38 → 44 → 38) reloaded in the same PID; + and Space activation
still worked after reload. Normal gallery close returned process code 0. Source
was restored, and captures/drivers remain outside Git at
`/tmp/tautick-tau11-gallery/`. Windows, physical DPI/monitors and Wayland were not
verified. The [workspace validation](../../docs/workspace-validation.md) records
cross-window application checks separately.

### Replay group presentation — 2026-12-01

On Ubuntu/Aquila Debug (.NET 10.0.115), isolated native X11 gallery sessions at
100% and 200% exercised the shared membership create/leave actions, event Step
and typed UTC Seek. AT-SPI targets supplied bounds for XTEST input. Inspected
compact-window captures showed wrapped, reachable controls and the expected
synthetic result text. Windows, full keyboard traversal and physical mixed-DPI
behavior remain unverified. Desktop group evidence is in `docs/workspace-validation.md`.

### Selected-price history — 2026-12-01

The toolbar scene displayed a synthetic pin at 100.25. On Windows 11 x64 at
100% and on Ubuntu 22.04.5 x64 under WSL2/X11 at 100% and 200%, selecting the
first history row identified event 5. Clear removed the pin and Reset restored
the initial readout. Windows used UI Automation and pointer input. Linux used
AT-SPI and XTEST on private Xvfb displays.

On Windows, a shared-control AXAML button-label edit appeared in the running
Debug gallery. An invalid property produced a visible reload error. Fixing the
AXAML displayed the repaired label in the same process. The source was restored
after the check. The [workspace validation](../../docs/workspace-validation.md#selected-price-history)
records price picking, exact-event Step and persisted replay with production charts.
