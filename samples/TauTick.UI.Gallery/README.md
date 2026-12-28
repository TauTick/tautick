# Native UI gallery

The gallery is a standalone Avalonia desktop executable for developing the [shared UI library](../../src/TauTick.UI/README.md). It uses deterministic samples without downloaded market data, credentials, a saved workspace or a live service. Read [local agent guidance](AGENTS.md), the [library guidance](../../src/TauTick.UI/AGENTS.md) and the [native Linux procedure](../../docs/development.md#native-visual-checks-on-linux).

## Setup and launch

Use the repository's stable .NET 10 SDK policy (`global.json`, minimum 10.0.114), Avalonia/Dock 12.1.5 and committed package locks. Linux needs the X11/font libraries in the developer guide. Native agent inspection additionally needs its Xvfb, D-Bus, Openbox, XTEST, AT-SPI, Python GI and Pillow helpers. Windows needs a graphical desktop and the .NET SDK; UI Automation can inspect ordinary controls. No commercial IDE, license key or connected inspector is required.

From the repository root, one-time locked restore and initial build, in either Linux Bash or Windows PowerShell:

```sh
dotnet restore TauTick.slnx --locked-mode
dotnet build TauTick.slnx --no-restore
```

Daily startup after that build, Linux Bash:

```bash
dotnet samples/TauTick.UI.Gallery/bin/Debug/net10.0/TauTick.UI.Gallery.dll --scene toolbar
```

Windows PowerShell, from the same repository root:

```powershell
dotnet .\samples\TauTick.UI.Gallery\bin\Debug\net10.0\TauTick.UI.Gallery.dll --scene toolbar
```

Use `--scene controls|toolbar|settings|library|empty|calendar|conflict`, optionally `--compact`. Unknown/missing option values exit with usage and code 2. Closing the native window stops this direct process and its in-process watcher. The default is `controls`. Scene changes and Reset create a fresh deterministic sample. Ctrl+1 through Ctrl+7 select the scenes in order. Ctrl+R resets. The header also offers scene selection, Reset, Compact (560 DIP) and Wide (1040 DIP). Resize normally for other sizes. Vertical scrolling is available. There are no runtime design overrides or saved gallery settings.

In the toolbar scene choose **Menu → Research & replay…** to exercise `ResearchRequested`. The scene reports the request and owns no market data.

An ordinary interactive launch uses the user's desktop and identifies its PID/display/scale in the gallery header. An isolated agent launch uses a private virtual display/bus/profile as described below; it does not appear on the user's physical desktop. The gallery never reads/writes the production workspace store.

## Data Library scene

Use `--scene library`, Ctrl+4 or **Menu → Data Library…**. Choose **Import MBO or CSV…** (`ImportFile`) to see a synthetic request. Check **Add folder** (`AddFolder`) or Enter in `LibraryPath` selects the synthetic unavailable folder. Use the arrow keys in `LibraryFolders` to return to November and inspect `LibraryFiles`. **Rescan** (`RescanFolders`) holds the simulated scan open. Check `LibraryStatus`, the retained list and enabled **Cancel** (`CancelScan`). Cancel and reset. The scene uses the real shared panel and never visits a filesystem path. Check compact and wide widths. [Native results](VALIDATION.md#data-library)

Reset, select November and choose **Manage cache…** (`ManageCache`). The **Selected folder** preview lists 32 KiB eligible and 84 KiB pinned. Choose **Rebuild** (`RebuildCache`) then **Cancel** (`CancelCache`) and check the previous data is retained. **Preview again** (`RefreshCache`) returns to preview. **Clear cache** (`ClearCache`) reduces the next estimate to zero. Ctrl+R restores the sample. Select one or more files before opening the panel to make **Selected recordings** available in `CacheScope`. Review the rows in `CacheDetails` at both widths. These commands only simulate results. [Native checks](VALIDATION.md#cache-maintenance)

## Calendar scenes

Start with `--scene calendar --compact`. These scenes use the shared [HistoryPicker](../../src/TauTick.UI/README.md#data-library) and invented availability. **Data Library…** switches to the library scene. Open and Cancel return focus to search.

- **Ctrl+5** (`empty`) shows the empty catalog and disabled **Open chart**.
- **Ctrl+6** (`calendar`) starts at ESZ6 on Friday 30 October 2026. Search for **S&P** or **ESH7** in `SymbolFilter` and check `PickerContract`, `PickerExpiry` and `PickerTimeframe`. Reset with Ctrl+R. Click `Date-2026-10-30` then Shift+click `Date-2026-11-02`. Check two outlined endpoints and the intervening fill. Saturday has no bar. Repeat by dragging backward. Move by keyboard with Shift+arrows and edit `PickerStart` and `PickerEnd` as ISO dates. Navigate past December with the outer arrow or a header menu, then Shift+click to extend. Check stacked and side-by-side layouts and solid, interrupted and dashed marks.
- Type `esz6`, select October 30 through November 2 and return to the search field. Press Down then Escape. Confirm the range and timeframe remain. Click October 29, move the pointer over October 12 and press Right then Left. Wait two seconds and check that only October 29 shows a tooltip. Hover November 4, press Right three times, hover October 30 and press Left. Check for one tooltip each time, for November 4, November 1, October 30 and October 31 in order.
- **Ctrl+7** (`conflict`) starts with `OpenHistory` disabled. Scroll to `Source-2026-10-30`, choose primary or backup and check Open. Ctrl+R must require the choice again. Search for **NQZ6** to exercise two different mappings. Both should precede the **MNQZ6** substring match. Open should stay disabled until a source is chosen. Press Down to open the list, move to the synthetic backup and press Enter. Check the selected label and repeat using the pointer.

[Native calendar checks](VALIDATION.md#recording-calendar)

## Warm editing and recovery

The default mechanism is **HotAvalonia 3.1.5 (MIT)** with **Avalonia.Markup.Xaml.Loader 12.1.5**. It auto-enables in Debug and watches the real source paths encoded in the build. It is installed in both startup and shared-control projects, private to each. Its runtime compiler applies AXAML; this avoids a solution build on each save, not all compilation. The [project documentation](https://github.com/Kira-NT/HotAvalonia/tree/v3.1.5) describes its hooks. [Our compatibility evidence](VALIDATION.md) establishes the tested scope for TauTick's pinned stack.

1. Select/reset a known scene and choose the desired width.
2. Edit the actual shared `src/TauTick.UI/*.axaml` or gallery scene AXAML. For a first visible experiment, switch to Wide and change `Content="Fit"` to `Content="All"` in `ChartToolbar.axaml`, then save. Restore it after inspecting.
3. Observe terminal `Reloading`/`Recompiling` output and the `GalleryStatus` surface. These report tool activity, not proof that an intended edit rendered. Wait for the expected label, property/bounds or pixels to change; fail a bounded check (for example 15 seconds) rather than silently accepting a stale preview.
4. Inspect native rendering and relevant structured targets, then exercise hover/focus/input/commands. Refine and save again. Do not invoke the solution restore/build, normal application launchers or full tests after each visual edit.
5. Convert feedback into the library's authored resources/templates. A runtime inspector property experiment becomes durable only after an equivalent source edit and recheck.

Supported and observed in the same process: shared text/layout, control additions/removals, button template and color/spacing resources. Resource recompilation reloads the AXAML Application and dependent scenes. Keep `GalleryApp.axaml` and the explicit shared `Theme` class: a C#-only Application root left resource updates stale in the initial compatibility probe. The C# gallery shell keeps scene selection; selected scenes remain available. A recreated view can lose focus, popup state, tab selection, transient input and chart viewport. Reset is the deterministic recovery; model-bound settings survive many local reloads but are not a persistence promise. `InitializeComponentState` reconnects layout-dependent toolbar/chart behavior to recreated children.

For an intentional error check, add an invalid property such as `Broken="true"` to a TextBlock in shared `SettingsPanel.axaml`. Terminal output includes the source URI, property error and line/position; the status surface shows a reload error. The tool may keep the previous rendering or leave a partial view. Correct the source, save, and verify a new visible edit in the same PID; Reset can then restore sample state. Missing reload activity or a control that never returns is a failed check, not success. Startup errors appear on stderr and terminate the process.

This direct launch does **not** apply C# edits. Supported method-body changes can use the optional .NET driver below; standard .NET hot-reload limitations apply and that path is not part of the measured AXAML loop:

```sh
dotnet watch --project samples/TauTick.UI.Gallery run --no-restore -- --scene settings
```

See [dotnet watch](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-watch). Keep its terminal attached and stop the driver with Ctrl+C when done; it owns any child process. Adding types/fields, changing dependencies/project files, unsupported code edits, new AXAML files unknown to the original build, moved source paths or reload-tool startup changes should use the explicit restart path. After correcting malformed source, close the gallery, build only the gallery dependency graph, and reopen the chosen scene:

```sh
dotnet build samples/TauTick.UI.Gallery --no-restore
dotnet samples/TauTick.UI.Gallery/bin/Debug/net10.0/TauTick.UI.Gallery.dll --scene settings
```

Dependency changes first require deliberate central pin/lock updates and a locked restore check. Never call restart-on-every-save a warm reload. [Official Avalonia hot reload](https://docs.avaloniaui.net/tools/hot-reload/) and [DevTools MCP](https://docs.avaloniaui.net/tools/developer-tools/mcp) are optional licensed alternatives, not installed defaults or assumed connected tools. No license was used here.

## Native inspection and session isolation

Follow the [existing Linux procedure](../../docs/development.md#native-visual-checks-on-linux) from the repository root: create a unique temporary evidence directory and XDG profile, then start a private Xvfb, D-Bus session and Openbox. Inside that shell, replace the viewer command with the direct gallery startup above. Redirect its stdout/stderr to that directory, retain `$!` as the gallery PID, and wait for `GALLERY_READY` plus usable scene controls. Keep its DISPLAY, XAUTHORITY and D-Bus environment when invoking helpers. Concurrent agents must use separate displays/buses/profiles; never target by window title alone.

The small read-only helper waits up to 15 seconds for PID-scoped targets and optionally captures native pixels. In that same shell (Python with GI/Pillow available):

```sh
python3 samples/TauTick.UI.Gallery/tools/inspect-linux.py --pid "$TAUTICK_APP_PID" \
  --id SceneSelector --id GalleryStatus --id FitData --capture "$TAUTICK_UI/gallery.png"
```

Replace `FitData` with `DisplayName` for settings or `StateAction` for controls. Captures must be outside Git. Open the PNG with the agent's image viewer; a capture saved but never inspected is not a visual check. The helper's JSON supplies current screen bounds for XTEST mouse/keyboard input using `xdotool`, following the developer guide. A matching label alone does not prove pixels or real interaction.

Important IDs: `SceneSelector`, `ResetScene`, `CompactPreview`, `WidePreview`, `GalleryStatus`, `CurrentScene`; toolbar `Instrument`, `ChooseTimeframe`, `ReplayTarget`, `ReplayPosition`, `InspectPrice`, `PaneMenu`, `FitData`, `OpenIndicators`, `BarChart`, `ContentTabs`; settings `DisplayName`, `LineWidth`, `PriceDisplay`, `SettingsError`, `ApplySettings`, `CancelSettings`; controls `StateAction`, `IconAction`, `StateToggle`, `StateCheckbox`, `StateText`, `StateInvalid`, `StateNumber`, `StateSelector`, `StateMenu`; result `SceneResult`. Scope repeated template peers to the intended scene/window/process. Popup peers can be separate native windows belonging to that PID.

The toolbar scene includes the production selected-price control. Its invented level at 100.25 has 12 bid and zero offered. Open **Inspect price** on the toolbar, expand the history and select record 5 to exercise inspection, then clear the pin or pick on the chart. Reset restores the sample. [Shared control](../../src/TauTick.UI/README.md)

The gallery's first row uses the production `WindowHeader`, including caption
buttons and native drag regions. In the toolbar scene, open **+ → New Widget**
and press Escape. Reopen it and choose **Chart** to show the second synthetic
chart. Choose **+ → New Tab** for two empty panes. In one pane choose **Choose
a widget → Chart** and check the other chooser remains. The preview has two
slots per tab. Desktop owns actual docking and resizing.

Use Rename/Close/Detach through the context menu (also Shift+F10), reorder with
a real drag and cancel with Escape. Long labels
truncate and overflow arrows scroll without hiding + or the caption buttons.
Reset reconstructs deterministic synthetic tabs. Detach reports a sample request;
cross-window ownership is exercised in Desktop. Menu → Add chart selects the
synthetic chart. **Save workspace…** and **Load workspace…** report sample
requests in `SceneResult`. **Exit application** closes the gallery. Click the symbol or use **… → Choose instrument…** to exercise the selection request. Other scenes retain the same window chrome.

Exercise normal/maximized states, blank-header dragging and double-click restore,
and native resizing. Use distinct pointer presses/releases for native double-click
checks and inspect the resulting state and pixels. On Linux the shared drag region
recognizes the double-click before handing an actual drag to the window manager.

Exercise real Tab/Shift+Tab/Space/Return, hover, held press, typing, selector/menu navigation, settings Apply/Cancel and chart wheel/Fit. The red input is a labeled demonstration state; Settings supplies actual draft validation. Test compact/wide sizes and the long selector/tab labels. Xvfb checks do not prove physical DPI, GPU performance, Windows or Wayland behavior.

On Windows, inspect the gallery PID through UI Automation (Accessibility Insights or PowerShell `UIAutomationClient`) and query `AutomationId` before supplying native input. Repeat launch, selection/reset, shared style edit, malformed-edit recovery and close. The [validation record](VALIDATION.md) distinguishes observed Windows/Linux checks from outstanding scenarios.

Close with the window close button or Alt+F4, require process exit code 0, then exit the isolated shell so its traps/wrappers stop the owned WM, bus and Xvfb. Confirm that the owned PID/windows/helpers are gone. Direct HotAvalonia has no separate watcher server here. Do not kill another user's/agent's processes or reuse their profile. Generated logs/captures and disposable drivers stay outside Git.

## Adding scenes and reusing components

Add an AXAML UserControl under `Scenes`, using real shared controls and a typed `GalleryState` or a separate gallery-owned sample model. Add its stable key to `GalleryOptions.SceneNames` and the `GalleryWindow.ResetScene` factory; keep startup and reset deterministic, then add a focused setup/state test. Restart after adding a file/class. Use existing `SyntheticBars.Create` and `BarChart.SetDataset` for chart context; fixtures are explicitly invented, immutable and prepared before rendering.

Extend the library through presentation APIs, demonstrate the exact implementation here, then integrate at a narrow desktop seam. The production chart toolbar already uses `ChartToolbar` and `Theme`, with the same base theme order and Inter font. Do not copy its appearance into a gallery lookalike. Design values remain provisional; record accepted source-backed conventions in the [library guide](../../src/TauTick.UI/README.md), and measurements/limitations in [VALIDATION.md](VALIDATION.md).

In the toolbar scene, toggle Play and Pause. Open the replay target to create,
join or leave the synthetic group. Step an event, then open the clock and enter
a UTC seek value. Inspect `SceneResult` for the Step and Seek requests. Add the
second chart and switch to Compact. Check both 32 DIP rows, the second symbol's
full tooltip, **Select range**, and **…** for actions that moved off the row.
Resize to Wide and reset. The scene uses synthetic presentation state. Desktop
owns file handling, endpoint validation and replay reconstruction.
