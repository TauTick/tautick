# Shared native UI

TauTick.UI is the shared visual design system and a small set of reusable Avalonia controls. It has no reference to market data, adapters, calculations, persistence, application services or gallery fixtures. Read [local agent guidance](AGENTS.md) and the [gallery runbook](../../samples/TauTick.UI.Gallery/README.md) before UI work.

## Where UI belongs

1. Reuse an existing style, control or standard Avalonia primitive first. For example, give an ordinary action a `Button` with the `tau` class.
2. Keep screens, feature controls, menu contents, commands and workflows in the application that uses them. When in doubt, start there.
3. Extend TauTick.UI for a shared design rule or a reusable control. Name its production uses and explain what existing controls cannot express. A gallery example, a test or possible future reuse alone is insufficient.

**Example — adding a Desktop command.** Follow **Research & replay…** in
[WorkspaceMenu.axaml](../TauTick.Desktop/Workspace/WorkspaceMenu.axaml).
Give the `MenuItem` a name, access key and automation ID, then wire its click to the
owning [MainWindow](../TauTick.Desktop/MainWindow.cs). Check the command in
[Desktop tests](../../tests/TauTick.Desktop.Tests/WorkspaceMenuTests.cs) and
exercise it in Desktop. The shared header and gallery need no edits.

| What | Owner and next change |
| --- | --- |
| Light and Dark resources, typography, spacing, icons, common control styles | TauTick.UI. Change the shared resource or template once. For example, Desktop and the gallery use the same keyboard focus treatment on `Button.tau`. |
| Window decorations | TauTick.UI. Desktop windows need native hit testing, drag regions and restore geometry around their client content. A row of ordinary buttons alone cannot provide those behaviors. Each host supplies its own menu or title. |
| `ChartToolbar`, `ContentTabBar`, `ContentTabHeader`, `WidgetChooser` | Desktop owns chart actions, content tabs and widget choices. Keep new actions there. When changing these compositions, separate the workspace choices from reusable styling and window behavior. Preserve tab identity and drag handling. |
| `DataLibraryPanel`, instrument picker (`HistoryPicker`, `RecordingMonth`) | Desktop owns the inventory, recipe, cache and selection flows. Keep changes to those screens with their Desktop windows. Extract a calendar primitive only if production consumers need the same interaction. |
| `ReplayGroupControl`, `ReplayPriceControl` and toolbar transport | Desktop owns group, seek and price interactions. Use shared icon and button styles. |
| `SettingsPanel`, sample drafts and `PresentationCommand` | Preview only. The gallery owns the drafts. Move the panel and command adapter there when revisiting them. Desktop has its own indicator editor. |

The feature controls and sample panel above still live in TauTick.UI.
As a feature changes, move its composition and behavior into its owner in
small steps, carrying the relevant tests and preserving automation IDs,
keyboard access and appearance. Keep shared styles and reusable parts here.
Replace any dependent scene with a synthetic example of the remaining shared
state or retire it when there is nothing shared to demonstrate.

Test a feature in its owning project and running app. For shared changes, run
[the affected checks](#design-decisions-and-checks) and check each consuming
app. Update the [native gallery](../../samples/TauTick.UI.Gallery/README.md)
when a shared visual state needs coverage. Test scene setup, reset and
markup reload there with synthetic data.

## Presentation API and ownership

Desktop and the toolbar scene use one `ChartToolbar` per chart. Its 24 DIP row uses local `chartAction` styles and the pane's arranged width. Keep essential controls on the row, put secondary actions in **Chart actions** (the ellipsis) and expose full labels through tooltips, automation names and flyouts. Reserve 20 DIP on the left for the six-dot `ChartGrip` and 24 DIP on the right for **×** (`CloseChart`). The Viewbox scales only the middle actions when space runs out. Desktop handles [dragging the grip](../TauTick.Desktop/MainWindow.Docking.cs) before Dock can change the focused chart. The close button stays 24 × 24 DIP and raises `CloseRequested`. The host calls `ShowSource`, `ShowReplay(ToolbarReplay)`, `ShowPrice` and `ShowFeedback` with formatted values and availability. It supplies membership choices through `Membership` and history through `Inspection`. Desktop owns validation, transport, market state, docking and chart targeting.

Pass the full zone with the replay time or range in `ToolbarReplay.Position`, including offset minutes. The row reserves space for the complete text, falls back to the clock icon when space is tight and can use the short prompt during range selection. Keep the full interval and clock in the popup. The host owns the [display time zone](../../docs/workspace.md#display-time-zone) and UTC seek parsing.

Use `CanOpen`, `CanFit` and either `OpenCommand`, `FitCommand`, `IndicatorsCommand` or the corresponding request events. Assigning both invokes both. Overflow buttons share the direct commands and availability. Requests for timeframe, range, transport, seek, recovery and pane actions are events. Layout and binding refresh must never dispatch a request. Reacquire children after markup reload.

Scope IDs by pane. `OpenCsv` is the empty chart’s **Choose instrument…** button. Once loaded, `Instrument` opens the same selector directly. Open `PaneMenu` for `DatasetSummary`, `ChooseTimeframe` for `Timeframe`, `ReplayTarget` for membership, `ReplayPosition` for interval, clock and seek, `InspectPrice` for the pin and `ChartStatus` for full feedback. `PaneMenu` exposes `MenuOpen` and overflow equivalents such as `MenuFit` and `MenuIndicators` when `FitData` and `OpenIndicators` are hidden.

Flyout content has its own keyboard route. Subscribe to `FlyoutKeyDown` to
handle pane shortcuts there. The sender is the open `Flyout`, so the host can
dismiss it before opening a dialog. Leave unrelated keys to the focused control.
Keep a focusable target in read-only popups so Escape returns to the opener.
`ShowFeedback` closes the status popup when the last message clears and
focuses `PaneMenu` only if the popup still has keyboard focus.
The shared Play/Pause panel can hold focus while both actions are disabled.
It stays out of the tab order and hands focus to the next available action
only if focus remains inside the panel.

`SettingsPanel` exposes `DisplayNameText`, nullable `StrokeWidth`, `PriceDisplayIndex`, `ErrorText`, `CanApply` and Apply/Cancel commands. The caller owns drafts, validation and persistence; the gallery's `GalleryState` supplies deterministic sample behavior. The selector demonstrates two display choices; this initial panel is not the production indicator editor. `PresentationCommand` is a synchronous action adapter. An owner starting async work must retain its own cancellation/error lifetime, as the desktop already does.

`WindowHeader` hosts an optional Avalonia `Menu` through `ApplicationMenu`,
`ContentTabBar`, a reserved drag area and caption buttons. Desktop supplies
its workspace menu. The gallery supplies **Gallery → Reset scene**. `ConfigureWindow`
uses Avalonia 12.2.2 `WindowDecorations.BorderOnly`, extended client area and
`WindowDecorationProperties.ElementRole`. `WindowDragRegion` uses native title-bar
hit testing on Windows. On Linux it distinguishes a double-click from a drag before
calling native `BeginMoveDrag`: Avalonia 12.2.2 X11 consumes TitleBar presses before
managed click recognition. Interactive children use their own roles. Caption buttons retain native
hit testing, accessible names, tooltips and keyboard invocation.
The host retains a normal native Window and its
close policy. The tab bar instance survives header markup reload. `SetRestoreBounds`
accepts the host's restored normal geometry; subsequent normal moves/resizes update
the retained bounds after native state and layout events settle. Saved geometry
remains pending through maximized startup until the window returns to normal,
including restore through native keyboard/system-menu actions. Geometry is applied
after the state transition and decoration insets settle; this preserves normal
bounds on Windows and avoids retained maximized dimensions or cumulative inset
loss on Linux at scale 2.

The header also supports `TitleOnly="True"`. The title
acts as a drag handle and the workspace menu and tabs stay hidden. The caption
targets, decoration roles and maximize/restore state follow the same code path.

`ContentTabBar` and its AXAML `ContentTabHeader` present ordered content tabs,
selection, the **Add tab or widget** button, context actions and insertion feedback. `SetTabs` accepts presentation-only
`ContentTabItem` values and retains controls by tab ID, including during rename commits
that occur inside a focus/press event. Add/Selection/Close/Detach/Rename and drag events are requests; the owner
commits transfers. In screen coordinates, `HeaderAt` identifies the middle
half of a visible header. `InsertionAt` returns the adjacent boundary over
the outer quarters and appends on + or unused strip space. `ShowDrop` displays
the highlight or insertion line. Desktop owns hover, tiling and transfers. Overflow scrolls inside the strip while
Menu, + and caption buttons stay available. Tab context menus support Shift+F10,
deferring to Avalonia when the platform registers that gesture and supplying a fallback otherwise;
Rename uses an inline editor with Enter/blur to commit and Escape to cancel.
`IsTabPressed` tracks a primary press from the selection button through
release or cancellation. The button handles ordinary clicks. After the
movement threshold the strip takes pointer capture and `IsDragging` becomes
true. Capture loss ends the press at either stage. Hosts handle Escape in the window’s
tunneling key handler and call `CancelDrag` during a drag so cancellation
also works after focus moves to Menu. No document, window ownership or persistence lives here. The
gallery toolbar scene exercises this exact strip with synthetic chart/empty tabs.

The **+** button (`AddContentTab`) follows the last tab and stays visible on
overflow. **New Tab** (`NewTab`) raises `AddRequested`. **New Widget** (`NewWidget`)
only opens a submenu. Choosing **Chart** (`NewChart`) raises `NewChartRequested`.
Each empty pane presents its own `WidgetChooser`. Its **Choose a widget** button
(`ChooseWidget`) opens a menu whose **Chart** item (`ChooseChart`) raises
`ChartRequested` on that instance. The upper-right **×** (`ClosePane`) raises
`CloseRequested`. Set `CanClose` for panes in a split. The sole empty pane
keeps its button disabled. Scope repeated IDs to the intended pane.
The host decides where to place each chart and supplies the displayed tab title.

For split panes, add `FluentDesign.PaneSplitter<T>` to the host styles with
Dock's splitter type and thickness property. The shared `TauPaneSplitter`
template draws a 1 DIP line. A transparent hit area extends 3 DIP into each
neighbor. Keep splitter presenters above both panes and allow overflow.
After a Dock template upgrade, check the empty content host fills its pane
and drag just beside the line in both [gallery scenes](../../samples/TauTick.UI.Gallery/README.md).

Decoration API references: [Avalonia 12 migration](https://docs.avaloniaui.net/docs/avalonia12-breaking-changes),
[12.2.2 attached-role source](https://github.com/AvaloniaUI/Avalonia/blob/12.2.2/src/Avalonia.Controls/Chrome/WindowDecorationProperties.cs),
and [12.2.2 Window source](https://github.com/AvaloniaUI/Avalonia/blob/12.2.2/src/Avalonia.Controls/Window.cs).
The removed `ExtendClientAreaChromeHints` and obsolete `SystemDecorations` are not used.
On Windows, the pinned `BorderOnly` implementation drops `WS_SYSMENU`.
`ConfigureWindow` retains that flag through the public
[12.2.2 window-style callback](https://github.com/AvaloniaUI/Avalonia/blob/12.2.2/src/Avalonia.Controls/Platform/Win32Properties.cs)
so Alt+Space keeps its native menu without adding another title bar. Avalonia ignores
the callback on other platforms.

### Data Library

`ChartToolbar.OpenRequested` supplies the opener as sender for focus return. `OpenCsv`, `Instrument`, `MenuOpen` and recovery use one selector and share `CanOpen`. Desktop owns the modal window and chart replacement.

Call `HistoryPicker.BeginRefresh` and `FocusFilter` before awaiting catalog retrieval. The filter and Cancel stay available while the previous selection is unavailable. The host owns native window activation. Completing a refresh applies the current filter and leaves focus where the user moved it.

When only part of the list is available, pass the usable choices and an optional `warning` to `HistoryPicker.ShowContracts`. The warning stays in `PickerSummary` alongside selection feedback during searches and date edits. `BeginRefresh` clears it. For a blocking error, `ShowError` clears the selection, hides the dates and disables Open. Changing the timeframe cannot restore a hidden choice. The user can search or select a source from the list to see its dates again.

`HistoryPicker.ShowContracts` receives symbols, friendly names, presentation labels, timeframe names, optional saved dates and callbacks for descriptions and preview. `RecordingMonth` presents each Monday-first grid. At widths below 640 DIP the months stack. Both palettes use teal availability marks, an amber outline at each endpoint and a muted fill between. Day tooltips and accessible names share the host’s detail. The picker shows one tooltip across both months. Keyboard navigation cancels pending hover detail and a stationary pointer leaves focus detail visible. `PickerDates` reports both inclusive dates, a year only on confirmation, timeframe and explicit choices by date. A choice key is opaque to the control. The filter puts exact case-insensitive symbol matches ahead of substring matches. Closing the list with the same contract preserves the range, its anchor, source choices and timeframe. When competing instrument entries have a `SourceLabel`, the filter waits for an explicit list choice, even for an exact match. A verified saved choice can still be selected on entry. Desktop supplies a disabled preview for a saved selection whose recordings cannot be verified. Desktop supplies the adapter’s valid choices, omission option and final validation. The picker raises `OpenRequested`, `FoldersRequested` and `Canceled`. Use the [calendar scenes](../../samples/TauTick.UI.Gallery/README.md#calendar-scenes) to check keyboard traversal, labels and reset.

Desktop handles **Menu → Data Library…**. `DataLibraryPanel` raises `ImportRequested` for **Import MBO or CSV…** (`ImportFile`), `AddRequested` with the optional path text, `RescanRequested` and `CancelRequested`. Enter in the path field also requests Add. The host owns the picker, scan lifetime and formatting. `ShowInventory` displays presentation-only `FolderItem` and `InventoryItem` rows, retaining the selected path when possible. `ShowStatus` publishes text through a polite live region and changes button availability without replacing the lists. Exercise it in the [library scene](../../samples/TauTick.UI.Gallery/README.md#data-library-scene).

The inventory supports multiple recording selections. **Manage cache…** (`ManageCache`) opens an inline preview. `PreviewRequested` carries a `CacheScope` with the selected folder and file names when applicable. The host supplies formatted `CacheLine` rows, totals and availability through `ShowCache`. Use `ShowCacheProgress` during work. The panel raises separate `CheckRequested`, `ClearRequested` and `RebuildRequested` events. Cancel uses the existing cancellation event. `CacheClosed` returns to inventory. No path, revision, protection or storage decisions live in the panel. [Gallery walkthrough](../../samples/TauTick.UI.Gallery/README.md#data-library-scene)

## Resources, fonts and component authoring

Desktop and the [gallery](../../samples/TauTick.UI.Gallery/README.md#fluent-2-catalog) load `Fluent2Theme`, `DockFluentTheme`, `TauTick.UI.Theme` and `TauTick.UI.FluentDesign` in that order. Both call `.WithInterFont()` on the native AppBuilder. Consumers supply `Avalonia.Fonts.Inter`. The `TauFont` resource addresses the same bundled font. No external asset download is needed.

`Theme.axaml` defines the base font, body size, gap, panel and control padding, minimum button height, border width, corner radius and chart action brushes. `TauButton` owns the button template and real hover, pressed, disabled and keyboard-focus feedback. `Button.tau` selects it; `UserControl.tau` applies shared typography. Toggle selection and error examples use shared values while native input, editing, focus navigation, selectors, popups and accessibility retain Avalonia's foundations. Unclassified existing product controls retain their framework themes.

Use AXAML for iterated structure. Prefer dynamic resources for authored design values and styled properties for values a host binds. Preserve input/focus behavior and automation IDs when changing templates. Keep editable controls accessible through native input.

The explicit `Theme : Styles` class gives the resource source a stable reload identity. Gallery `GalleryApp.axaml` is also essential: HotAvalonia needs an AXAML Application root to reapply global resources. A C#-only app root can leave resources stale even when the tool reports recompilation. Production loads the same resources normally and does not require live reload.

## Fluent 2 conventions

Desktop owns [Menu → Appearance and startup preferences](../../docs/workspace.md#change-appearance).
It sets the application's `RequestedThemeVariant`. Use `ActualThemeVariant` to
show which mode is active, including when the system chooses it. The gallery
sets its own window palette and density independently. Neither changes saved
chart colors, prices or layout state.

The light and dark dictionaries in [FluentDesign.axaml](FluentDesign.axaml) supply canvas, surface, ink, muted text, border, accent and error brushes. Use dynamic resources for both text and backgrounds. The Dock aliases give document tabs themed foregrounds and selected surfaces. Dock itself remains a host dependency. Its document overflow buttons must stay inside the 24 DIP tab row. After a Dock template upgrade, recheck both arrows in a narrow pane and verify that changing tabs leaves room for the chart. Keep the chart's dark drawing surface and 24 DIP action strip stable as the surrounding palette changes.

| Use | Resource or class | Default |
| --- | --- | --- |
| Page title, heading, label | `tauTitle`, `tauHeading`, `tauLabel` | Inter semibold 24, 18, 14 DIP |
| Body, secondary text | `UserControl.tau`, `tauCaption` | 13, 12 DIP |
| Fixed spacing | `TauSpaceXS` through `TauSpaceXL` | 4, 8, 12, 16, 24 DIP |
| Group of related controls | `Border.tauPanel`, `TauGap` | 16 DIP padding and 12 DIP gaps |
| Actions | `Button.tau` plus `primary`, `quiet` or `quiet navigation` | 32 DIP minimum height |
| Labeled replay actions | `Button.tau` plus `tauPlay`, `tauPause` or `tauStep` | Shared icon and text from the button content |

For compact density, merge [CompactDensity.axaml](CompactDensity.axaml) into the window resources and set [Fluent2Theme.DensityStyle](https://github.com/AvaloniaUI/Avalonia/blob/12.2.2/src/Avalonia.Themes.Fluent2/Fluent2Theme.axaml.cs) to `Compact`. Remove that dictionary and return the theme to `Normal` to reverse it. Compact panels use 12 DIP padding, 8 DIP gaps and 28 DIP action buttons. Width determines overflow independently.

In a reloadable host, declare the compact dictionary as a keyed `ResourceInclude` in [window AXAML](../../samples/TauTick.UI.Gallery/GalleryWindow.axaml). Resolve the current resource when applying density and replace any previously merged instance. HotAvalonia rebuilds the window resources while the same window object survives. A constructor-cached include retains its original values across edits. [Check compact resource reload](../../samples/TauTick.UI.Gallery/README.md#warm-editing-and-recovery)

[VectorIcon](VectorIcon.cs) presents stroked paths from [VectorIcons.axaml](VectorIcons.axaml) on a 24-unit grid in a 16 DIP box. Leave the icon out of hit testing. Keep a stable automation ID, accessible name and tooltip on the owning button. The caption marks use a thinner stroke, the same center and a 38 DIP button target. The `restoring` class switches the maximize button's graphic with its name. Preserve the native decoration roles. Toolbar buttons use the same icon grid. Range, price picking, status and clock slots switch between text and icons as space permits. Keep the full label on the owning button.

Paths prefixed with `Lucide` are adapted from [lucide-static 1.96.0](https://www.npmjs.com/package/lucide-static/v/1.96.0) SVGs. Keep the [Lucide and Feather notices](Lucide-LICENSE.txt) with redistributed copies. The shared project copies them to build output. [Upstream licenses](https://lucide.dev/license) cover Lucide under ISC and Feather-derived icons under MIT. The `Caption` and `Tau` paths are authored here.

## Design decisions and checks

Edit shared values and templates here. Exercise the affected gallery scenes at compact and wide sizes with real input, then check Desktop. The gallery never writes preview settings back to source.

From the repository root, after the [initial gallery setup](../../samples/TauTick.UI.Gallery/README.md#setup-and-launch):

```sh
dotnet test tests/TauTick.UI.Tests --no-build --no-restore
dotnet test tests/TauTick.Desktop.Tests --no-build --no-restore
```

Build affected projects first after C# changes. Tests cover meaningful bindings, availability, commands, settings drafts and deterministic scene setup/reset; desktop tests cover the production import/chart/indicator seam. AXAML/template/resource changes also require the native edit → reload → inspect → exercise → refine loop. Source inspection and headless tests cannot establish native behavior. See the [validation record](../../samples/TauTick.UI.Gallery/VALIDATION.md) for actual checks and platform limits.

HotAvalonia and the matching runtime XAML loader are pinned, private development dependencies. HotAvalonia's build targets disable weaving and remove their runtime references for Release (`HotAvaloniaIncludeXamlLoader=false`). The production Release output must contain neither reload binaries nor gallery/fixture dependencies. Do not add developer inspectors, endpoints or license requirements to production composition.

`ReplayGroupControl` presents membership choices and create/leave requests. Its owner can disable membership while transport remains available. It keeps IDs `ReplayMembership`, `CreateReplayGroup`, `LeaveReplayGroup`. The toolbar owns `StepEvent` and the clock popup's `SeekUtc` and `SeekReplay`. Step and seek have independent availability. The gallery demonstrates these requests with invented data.

`ReplayPriceControl` presents exact entry, chart picking, clearing, a resting-quantity readout and a recent-event selector. The host supplies formatted values and a selection action per row. An open selector updates with the readout as playback advances. The desktop validates prices and owns the resulting seek. The control exposes `ReplayPriceEntry`, `PinReplayPrice`, `PickReplayPrice`, `ClearReplayPrice`, `ReplayPriceReadout` and `ReplayPriceHistory` for native automation.
