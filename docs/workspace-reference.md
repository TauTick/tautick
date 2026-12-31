# Workspace reference and docking choice

The current interaction contract is the user's explicit **workspace → windows →
tabs** clarification in TAU-11, retrieved 2026-11-09. It supersedes the TAU-8
multiple-workspace-tab interpretation. [TAU-37](https://linear.app/mitjasiska/issue/TAU-37/use-one-content-tab-strip-choose-widgets-in-split-panes-and-load-whole)
records a Windows observation of ATAS X 8.0.16.689 on 2026-12-12. Its **New Tab**
opened two equal choosers. Selecting a type under **New Widget** placed the
widget beside a full-width chart. [TAU-64](https://linear.app/mitjasiska/issue/TAU-64/start-tabs-with-one-full-width-pane-and-close-widgets-in-one-click)
revises the TauTick default to one full-width chooser. **New Widget → Chart**
still adds a chart beside a full-width chart. Closing a pane reclaims its
space in the same split. Whole-workspace commands remain in Menu.

The following external evidence was inspected **2026-11-08** for the earlier task.

## ATAS X evidence and limits

The [ATAS X Beta product page](https://atas.net/atas-x/) explicitly describes tabs
containing charts and widgets and a compact analytical interface. Its
[primary promotional image](https://atas.net/wp-content/uploads/2026/05/atas-x.webp)
was inspected: it shows an upper tab strip and chart-first content, but cannot
establish drag, close or redocking semantics. The page supplies no build number.

The [official changelog](https://feedback.atas.net/changelog), entry **Beta 8.0.15,
2026-09-04**, distinguishes ATAS X from Classic and reports remembering the last
workspace. This is a dated published reference, **not a claim that an installed
ATAS X build was exercised**. The linked Windows bootstrapper returned
Last-Modified 2026-08-07; that timestamp does not identify the current installed
application. No authenticated Windows/macOS ATAS X runtime was available here.

The [general workspaces page](https://atas.net/modules/workspaces/) describes
independent layouts and adjustable proportions but does not identify its build
or establish every ATAS X gesture. Classic docking documentation and Classic-only
changelog entries are not evidence for X. Exact current X tear-off, target visuals,
rename and close gestures remain unverified.

TauTick follows TAU-11 for the window/tab model and
[TAU-65](https://linear.app/mitjasiska/issue/TAU-65/dock-charts-on-any-edge-and-drag-tabs-into-other-tabs-or-windows)
for [chart and tab docking](workspace.md#dock-a-chart-or-tab). Desktop uses
native pointer capture and screen coordinates to find the foreground workspace
window. The shared strip distinguishes the insertion line from a highlighted
header. Desktop previews the destination without committing a selection.
It validates the proposed layout tree before transferring live documents.
Releasing a tab on a highlighted header defers the transfer until the user
chooses a side. Dock remains inside content tabs for chart grouping and splits. Other local choices are explicit
Detach tab, per-chart CSV/year controls and versioned layouts with verified inputs. No
ATAS account, synchronized price axes, trading controls or market connections are
introduced. The acceptance walkthrough documents TauTick's gestures directly.

## Dock evaluation

The current [Dock 12.2.0 package](https://www.nuget.org/packages/Dock.Avalonia/12.2.0)
is MIT licensed. Its net10.0 assets require Avalonia 12.2.0 or newer. The repository
pins Avalonia 12.2.2. [Dock source at the package commit](https://github.com/wieslawsoltes/Dock/tree/903b4b2d37a249f90846c694d72303c1217f130d)
and [native gallery checks](../samples/TauTick.UI.Gallery/VALIDATION.md#fluent-2-catalog)
cover the version used for the preview.

The [upstream guide](https://wieslawsoltes.github.io/Dock/articles/README.html) and
pinned source expose tabbed documents, proportional horizontal/vertical containers,
drag targets, floating native hosts and close-versus-move callbacks. TAU-11 retains rebuildable
chart documents and Dock tab/split containers inside each content tab. Workspace
windows and top-level tabs are owned by the desktop controller; inner Dock roots
cannot create native windows. Desktop owns workspace docking and never deserializes arbitrary runtime types.
The development gallery composes its own synthetic split without loading Desktop.

Package/source compatibility is preliminary evidence. Application tests and native
checks must establish the actual integration; Windows and physical multi-monitor
acceptance cannot be inferred from package targets or Xvfb. See the workspace guide
for the resulting checks and outstanding limits.
