# Developer guide

Start with [platform status](platform-status.md) to find the host that delivers a workflow. Use the [architecture reference](architecture.md) to trace its data flow and project dependencies. This guide owns development procedures, verification routes and the shared CSV bar/reader contract.

Use the [PR verification guide](pr-verification.md) to plan checks by changed behavior, arrange Windows access and report results in the handoff and PR. The wider [Windows release and Aquila development proposal](development-platform-proposal.md) remains under discussion.

## Documentation ownership and delivery

Use the same references for contributors and agents. Follow the row that matches the change and link to the authoritative detail from shorter summaries.

| When a change affects… | Read and maintain |
| --- | --- |
| Who the product serves, what visitors can try, installation or navigation | The public [README](../README.md). Keep its examples runnable and its capability claims consistent with platform status. |
| Where a workflow works, which inputs it accepts, an integration gap or validation coverage | [Platform status](platform-status.md). Name the host, limits, detailed contract, evidence and any related proposal. |
| Responsibility, a project dependency or a significant data flow | [Architecture](architecture.md), including the editable diagram and its export when the drawing changes. Check actual project references and the host's composition. |
| Behavior, usage or an integration contract | The owning subsystem guide linked from [platform status](platform-status.md). Shared CSV bar and reader contracts live [below](#bar-and-dataset-contract). For shared UI, use the [library](../src/TauTick.UI/README.md) and [gallery](../samples/TauTick.UI.Gallery/README.md) guides. |
| A domain term or the meaning of a result | Use the [glossary](../GLOSSARY.md). Raise a conflict or proposed addition with the owner. An agreed term can describe a future capability. |
| Build, verification or contributor procedures | This guide and its linked runbooks. [Root agent guidance](../AGENTS.md) and component instructions own mandatory reading and completion obligations. |
| An unresolved design question or a delivered part of a proposal | The relevant proposal, such as the [chart design](charting-mvp.md), [engine design](market-data-engine.md) or [experiment brief](recorded-session-research.md). Point delivered parts to current references and retain outstanding scenarios, alternatives and decisions. |
| Significant acceptance or performance evidence | The subsystem's validation record. Identify revision, environment, input, scope, outcome and limits. Preserve older results with their original context and leave unknown metadata unknown. Routine test output belongs in the handoff. |

**Before implementation**, identify the requested outcome, affected hosts and contracts. Read their current references and any relevant proposal. The owner sets requirements and resolves product decisions. An optional proposal develops scenarios, constraints, alternatives and open questions. A self-contained Linear task can define the work and acceptance directly. A proposal may lead to one substantial end-to-end change or several tasks.

**During delivery**, update affected references with the implementation. Resolve contradictions between source and the agreed contract explicitly. If the code is wrong, fix it within scope or report the defect. If a design decision changes the contract, record the decision and update its consumers. Reconcile proposals as questions are settled or work lands. Keep a brief decision record only for a consequential choice whose alternatives and reasoning would otherwise be lost. Link superseded decisions to their replacements and keep the earlier rationale.

**At review**, check the requested outcome and repository standards. For a substantial vertical, trace the combined workflow across components, exercise the integration, and follow the same route through the documentation. Check claims, links and examples. Distinguish source inspection, synthetic or headless tests, native checks on each platform and measured performance. Report documents changed, or explain why the current references still describe the result (for example, a fix that restores documented behavior).

These obligations apply with or without an issue or PR. Bounded development normally uses a Linear task and PR. For closely supervised documentation or process work the owner may separately authorize coherent, reviewed commits directly to `main`. That route needs no retrospective issue and grants no standing permission to commit or push. Issues and PRs retain delivery discussion. Refine references when implementation, integration, ambiguity or a resolved question changes what readers need. If a mistake recurs, propose a focused policy improvement or deterministic check to the owner. Changing operating instructions requires owner authorization.

## Build, test and launch

For shared UI design and native warm reload, use the [library guide](../src/TauTick.UI/README.md) and [gallery runbook](../samples/TauTick.UI.Gallery/README.md).

Install [a stable .NET 10.0 SDK, version 10.0.114 or newer](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
for your platform. `global.json` sets the minimum version and uses `latestFeature`
roll-forward to select the newest installed stable 10.0 feature band and patch.
Routine 10.0 SDK updates do not require changing the minimum.
All projects target `net10.0`; `Directory.Packages.props` centrally pins Avalonia
12.2.2, Dock 12.2.0, xUnit v3 and the test tools. Each project's `packages.lock.json` records
transitive versions and hashes. `NuGet.Config` selects the public NuGet feed.

The [installation instructions](../README.md#installation) use
`powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\run.ps1` on Windows
and `bash ./run.sh` on Linux. Both build a small [helper](../scripts/BuildHelper/Program.cs)
with the installed SDK, restore Desktop in locked mode, build only its Debug project
graph and run the resulting DLL once. The console waits for Desktop to close.
The [temporary build](#temporary-builds) is disposable, so each launch recompiles
the application even if you kept a previous build. The NuGet package cache is shared.
Temporary builds disable automatic MSBuild response files, including
`Directory.Build.rsp` above the checkout. The bootstrap, restore, build and test
commands inherit only the [SDK environment](../scripts/BuildHelper/sdk-environment.txt)
needed for system paths, .NET, NuGet, networking, locale and tests. This keeps
inherited properties such as `OutDir`, `PdbFile` and `ErrorLog` from redirecting
output into shared builds. Use `TAUTICK_*` for project-specific test variables.
Desktop receives the original environment. Direct SDK and IDE builds keep
their normal settings.

For incremental development, use your IDE or run these stages from the repository
root in Bash or PowerShell. These commands reuse the usual project `bin` and `obj`
directories. After a restore, repeat just the stages you need.

```sh
dotnet restore TauTick.slnx --locked-mode
dotnet build TauTick.slnx --configuration Debug --no-restore
dotnet test TauTick.slnx --configuration Debug --no-build --no-restore
dotnet run --project src/TauTick.Desktop --configuration Debug --no-build --no-restore
```

On Windows, restore, build and test can run unattended. To launch the application,
use an [interactive session](pr-verification.md#windows-access) and close the window
using its title-bar close button. On Linux, use an X11 or XWayland desktop. See the [Avalonia Linux guide](https://docs.avaloniaui.net/docs/platform-specific-guides/linux) for other distributions. On Ubuntu 24.04 install the runtime libraries with:

```sh
sudo apt-get install libx11-6 libice6 libsm6 libfontconfig1 libxrandr2 libxi6 libxcursor1
```

Both desktop launchers resolve paths relative to their own location. From another directory, pass a quoted path to the script. PowerShell's `-ExecutionPolicy Bypass` applies to that launch process.

The application uses Avalonia's default platform renderer and bundled Inter font.
No workloads, provider SDK or API key are needed. Tests need no market data;
opening the reference file requires the external download in the sample-data guide.

For a Linux machine without a desktop session, install `xvfb`, `xauth` and Python 3
in addition to the native libraries, then run:

```sh
xvfb-run -a python3 scripts/smoke-linux.py
```

This needs the conventional Debug build above. It starts the built executable, checks that its native X11 window is mapped,
sends `WM_DELETE_WINDOW`, and requires normal process exit with code 0. Use a
dedicated Xvfb display as shown. It is a native lifecycle check, not a visual
review, interactive desktop test, or performance measurement. The xUnit chart
tests use Avalonia.Headless and separately verify wiring; they do not prove native
startup. On Windows, perform the launch/close check manually using the run command.

To update dependencies deliberately, edit the central file, run `dotnet restore
TauTick.slnx --force-evaluate`, and include the changed lock files with the change.
For Avalonia or Dock changes, also update the two native hosts outside the solution
and check their locks alongside the solution.

```sh
dotnet restore tests/TauTick.Charting.Native --force-evaluate
dotnet restore tests/TauTick.Desktop.Native --force-evaluate
dotnet restore tests/TauTick.Charting.Native --locked-mode
dotnet restore tests/TauTick.Desktop.Native --locked-mode
```

Ordinary validation uses locked mode. Release builds use `-c Release` consistently
on build, test and run commands.

### Temporary builds

For a worktree check or CI job, run either command from the repository root.
Use the same Git and SDK installation as for Desktop.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\run.ps1 verify
```

```sh
bash ./run.sh verify
```

`verify` does a locked solution restore, Debug build and solution test without
repeating earlier stages or opening Desktop. All stages share one absolute
`--artifacts-path`. Collect each test project's `<project>.trx`, `<project>.log`
and test host logs from the printed `Reports` directory. The parallel runners
write separate files there. They survive build cleanup. Archive or remove
that directory yourself when finished. For the CSV sample verifier you can pass
`--reader` with a retained build's `artifacts/bin/TauTick.Databento.Verify/debug/TauTick.Databento.Verify.dll`.
The candle verifier still builds its own conventional Release executable.

The scripts accept the same arguments on both platforms. Omit the command to
launch Desktop. Optional `--task` and `--pr` labels use letters, digits, dots,
underscores and hyphens. Reusing them is safe, including on a detached HEAD.

```sh
bash ./run.sh --retention keep
bash ./run.sh verify --retention on-failure --task TAU-72 --pr 123
```

The first applicable setting wins. Use `--retention` for one invocation,
`git config --local buildhelper.retention on-failure` for this clone (normally
shared by linked worktrees), or `git config --global buildhelper.retention discard`
for your user. Use `git config --local --unset buildhelper.retention` or the
corresponding `--global` command to clear a preference. The helper reads these
settings without writing them and prints the value and source. An invalid
selected value stops the run before the application or solution is built.

- `discard` (default) removes the run directory even on failure.
- `on-failure` retains failed or interrupted runs.
- `keep` retains every run. Remove a retained directory manually when finished.

The printed `Run` path is under `TauTick.Build` in local application data
(`%LOCALAPPDATA%` on Windows, `$XDG_DATA_HOME` or `~/.local/share` on Linux).
The parent directories identify the host and absolute worktree path. Each run
owns a unique directory. Use a separate profile for each simultaneous Desktop
session if you need independent workspace settings. Build isolation leaves
Desktop's normal workspace location unchanged.

Close Desktop normally to save the workspace. Use Ctrl+C to cancel a command
when necessary. Cancellation can terminate the child process before it saves.
If you signal only the Bash launcher during the initial helper build, it waits
for the SDK to finish, removes the temporary build and exits without launching Desktop.
In Windows PowerShell, Ctrl+Break can open the debugger.

After a forced stop or file lock, run `bash ./run.sh list` in the same checkout
and profile. Run `bash ./run.sh clean` to retry removal of abandoned disposable
runs there. On Windows append `list` or `clean` to the PowerShell launch command.
The helper checks its ownership record, exclusive access and recorded processes.
It disables shared build servers for the temporary SDK commands. Workers inherit
a lock on `workers.lock`, so even if their parent exits unexpectedly, cleanup
waits for the last handle to close. A short Desktop session can finish while a
background build tool is still running. After success the helper waits up to
one minute for workers to exit. After failure or cancellation it waits up to
one second. If cleanup skips an active worker, retry `clean` after that worker
exits. The helper also skips retained or uncertain
runs (including older ownership records without a worker lock) and refuses
links and junctions.
Release file locks before retrying. Cleanup errors identify the path separately
and do not replace the original command's exit code. The scripts also remove
their own temporary helper builds on exit. A hard kill of the shell itself can
leave a small `tautick-helper-*` directory in system temp, which these commands
do not scan.

To check the helper itself, run `python -B scripts/test_build_helper.py -v`
with Python 3 (use `python3` on Linux). It uses disposable Git repositories and
a small console project in place of Desktop.

## Native visual checks on Linux

Agents can drive the real viewer and visually inspect charts without a graphical
login. Verified on Ubuntu 24.04, 2026-11-08: GTK CSV selection, candles/metadata,
wheel zoom, drag, Fit, resize and normal close at application scales 1 and 2,
including concurrent isolated sessions. Use focused tests for behavior and native
checks for affected UI; documentation edits need no full test run.

On Ubuntu, provision these helpers once, alongside the SDK/native libraries above:

```sh
sudo apt-get install xvfb xauth dbus openbox xdotool at-spi2-core libgtk-3-0t64 \
  gir1.2-atspi-2.0 gir1.2-freedesktop python3-gi python3-pil
```

Without sudo, extract helpers outside Git and expose their binaries, libraries,
typelibs and data via `PATH`, `LD_LIBRARY_PATH`, `GI_TYPELIB_PATH`, `XDG_DATA_DIRS`
and configuration via `XDG_CONFIG_DIRS`.

After the build above, start a private display, bus and profile per agent from the
repository root. Artifacts stay outside Git; the caller's environment is restored:

```sh
(
  export TAUTICK_UI=$(mktemp -d /tmp/tautick-ui.XXXXXX)
  export XDG_CONFIG_HOME="$TAUTICK_UI/config" XDG_CACHE_HOME="$TAUTICK_UI/cache"
  export XDG_DATA_HOME="$TAUTICK_UI/data" XDG_RUNTIME_DIR="$TAUTICK_UI/runtime"
  mkdir -m 700 "$XDG_CONFIG_HOME" "$XDG_CACHE_HOME" "$XDG_DATA_HOME" "$XDG_RUNTIME_DIR"
  printf 'Evidence directory: %s\n' "$TAUTICK_UI"
  env -u WAYLAND_DISPLAY -u AT_SPI_BUS_ADDRESS -u NO_AT_BRIDGE GDK_BACKEND=x11 \
    xvfb-run -a -s '-screen 0 2400x1800x24 -nolisten tcp -extension GLX' \
    dbus-run-session -- bash --noprofile --norc
)
```

Inside that shell, launch the WM and the built Debug viewer:

```sh
openbox --sm-disable >"$TAUTICK_UI/wm.log" 2>&1 &
TAUTICK_WM_PID=$!
trap 'kill "$TAUTICK_WM_PID" 2>/dev/null || true' EXIT
dotnet src/TauTick.Desktop/bin/Debug/net10.0/TauTick.Desktop.dll >"$TAUTICK_UI/viewer.log" 2>&1 &
TAUTICK_APP_PID=$!
TAUTICK_WINDOW=$(timeout 20s xdotool search --sync --onlyvisible \
  --pid "$TAUTICK_APP_PID" --name '^TauTick — Workspace$')
xdotool windowactivate --sync "$TAUTICK_WINDOW"
```

Use AT-SPI (`gi.repository.Atspi`) to find controls by PID, role and ID. Scope
each `ChartToolbar` to its pane and wait for usable bounds and expected state.
Use `OpenCsv` on an empty chart or `Instrument` once loaded. Both open the
[selector](workspace.md#open-a-chart-by-date). Check `SymbolFilter`, `PickerTimeframe`,
`Date-YYYY-MM-DD`, `PickerStart`, `PickerEnd` and `OpenHistory`. For a CSV or
individual recordings choose `ManageFolders` then `ImportFile`. Open `PaneMenu` for
`DatasetSummary`. Open `ChartStatus` for full feedback
(including `LoadStatus` during import) and recovery actions. For MBO, use
`SelectRange`, pick a candle, then open `ReplayPosition` for `ReplayRange`
and, during replay, `ReplayClock`. Look for flyout descendants in the open
popup, which can be a separate native window of the same process. Reacquire
targets after closing a popup or resizing a pane. If `FitData` or
`OpenIndicators` is absent, open `PaneMenu` for `MenuFit` or `MenuIndicators`.
The [toolbar guide](workspace.md#chart-toolbar) describes the other overflow actions.

The GTK picker is a separate accessible application with the same PID. Press
Ctrl+L, type a clearly synthetic CSV's absolute path, then press Return.
Full-desktop portal dialogs may need different targeting.

Each chart exposes a `BarChart` surface; scope repeated control IDs to the intended
chart tab or window. A content tab's selection button uses the tab ID. Use the chart surface's current screen bounds for
`xdotool mousemove`, `click` (1 primary, 4/5 wheel), `mousedown`/`mouseup`, `type`
and `key`; omit the `--window` input option to use XTEST. Capture native pixels:

```sh
python3 - <<'PY'
import os
from PIL import ImageGrab
ImageGrab.grab(xdisplay=os.environ['DISPLAY']).save(os.path.join(os.environ['TAUTICK_UI'], 'chart.png'))
PY
```

Open the PNG with the agent's image viewer; check candles, gaps, axes, metadata and
the changed interaction. The [existing chart host](chart-control.md#reproducible-checks)
has synthetic fixtures and `--trace-input` diagnostics for events, viewport and
capture. `AVALONIA_GLOBAL_SCALE_FACTOR=2` on launch scales Avalonia, not GTK.

Close with `xdotool key alt+F4`, require `wait "$TAUTICK_APP_PID"` to return 0,
then exit the shell. The trap/wrappers stop the WM, display and bus; check for any
remaining owned helpers. Keep PNGs/logs and disposable automation outside Git.
This uses native X11 with software rendering. Headless tests do not verify native
input/dialogs; these captures do not establish physical DPI, GPU performance,
latency or Windows compatibility. Full-desktop/Wayland checks remain separate.

## Plan whole-project verification

Start from the [workflows and hosts](platform-status.md) and the [production ownership map](architecture.md#current-ownership). Match the checkout's [solution](../TauTick.slnx) to the project files under [src](../src), [tests](../tests) and [samples](../samples). A new component or command may need a route beyond this list. The locked restore, build and solution test commands [above](#build-test-and-launch) are the deterministic .NET starting point. For a focused pass substitute the relevant test project in the test command and use the same build configuration.

The [automated suite validation record](test-suite-validation.md) documents an earlier six-project run and the two offline Python suites. The solution now has five test projects. It includes the Release commands, focused cancellation and chart checks, and how to separate verifier build time from test execution.

| Route | Inputs, checks and expected outcome |
| --- | --- |
| Desktop import → chart | MarketData.Tests covers bar/reader invariants, Adapters.Databento.Tests parses invented CSVs, Charting.Tests exercises viewport/input/raster behavior and Desktop.Tests composes the production reader and chart. Check failed replacement retains data and drag/zoom preserves bar boundaries. The [adapter verifier](../src/TauTick.Adapters.Databento/README.md#separate-local-sample-verification) compares a downloaded public CSV with every imported value. The [chart host](chart-control.md#reproducible-checks) uses synthetic bars. The [desktop host](desktop-shell.md#focused-and-native-validation) drives controlled reads, failures and cancellation through the shell. Restore these two native projects separately, outside the solution. |
| Content tab → chart document → restored study | Desktop.Tests exercises layout persistence, migration, chart lifetime and study calculation. UI.Tests exercises shared controls and gallery bindings. Run the [workspace walkthrough](workspace.md#controls-and-acceptance-walkthrough) and [indicator walkthrough](indicators.md) with a disposable profile and CSV. Detach, restore and reopen, then check the intended chart, viewport, input and VWAP anchor. Exercise shared controls and Debug reload in the [native gallery](../samples/TauTick.UI.Gallery/README.md). [Workspace](workspace-validation.md), [indicator](indicators-validation.md) and [gallery](../samples/TauTick.UI.Gallery/VALIDATION.md) records identify platform-specific gaps. |
| Daily MBO → engine → CLI | MarketData.Tests covers the book/session and time bars. Adapters.Databento.Tests includes generated DBN, CLI output, adapter/session parity and cache checks. Use the [synthetic CLI comparison](replay-workflow.md#portable-checks) to query the bid at 99 after record 6. Expect 7 and an EOF observation. Use the [time-bar checks](time-bars.md#scope-and-verification) for tied timestamps, partial coverage and corrections. For a real file compare completed positions and identify the source revision. [Private reference-day record](replay-workflow.md#private-reference-day-verification) |
| Recipe → Desktop → replay | Run Desktop’s `GeneratedDayTests` and follow the [native synthetic workflow](workspace-validation.md#synthetic-days-in-desktop). Compare a range with a single day, check restart, selected-price depth and cancellation, then open a recording. Adapters.Databento.Tests covers simulated-live parity and recorded-day cache regression. |
| Independent utilities and external inputs | The [candle verifier](esz6-candle-verification.md#synthetic-regression) uses Python with a separate DBN decoder and the .NET verification executable. Run its synthetic regression, then follow the [local recording setup](sample-data/README.md#verify-a-local-daily-mbo-recording) to check a daily recording. The [October 28 ESZ6 reference check](esz6-candle-verification.md#reproduce-on-windows) requires the matching input hash. The [quote utility](../scripts/databento/README.md) has offline stub-client tests via `python -B -m unittest discover -s scripts/databento`. Keep credentials and recordings outside Git. The [.NET verifier](../samples/TauTick.Databento.Verify) and [synthetic fixture library](../samples/TauTick.SyntheticData) are development projects. |

Plan native Windows and Linux checks separately. Use a graphical Windows session and the [isolated Linux procedure](#native-visual-checks-on-linux) for native input and inspected captures. A solution test run alone leaves file pickers, physical monitors and native window interactions unverified. For a performance question, choose a procedure that measures the relevant workload. See [CSV import to chart](mvp-validation.md#reproduce-the-small-measurement), [software chart redraw](chart-control.md#reproducible-checks), [book-only CLI throughput](replay-workflow.md#private-reference-day-verification), [month prototype](historical-candle-generation.md) or [local history reads](local-history.md#linux-validation-and-timings). Record cache state and distinguish processing time from a visible frame. Hardware presentation latency and complete cross-platform acceptance remain open.

**Example vertical.** For a change to an anchored study, start with the workspace row in [platform status](platform-status.md), then read the [indicator contract](indicators.md#extension-contracts-and-ownership) and the [chart-host interface](workspace.md#chart-host-interface). Trace the definition in Studies through the chart document's calculation and saved settings in Desktop to the prepared result in Charting. Use Desktop.Tests' [indicator cases](../tests/TauTick.Desktop.Tests/IndicatorTests.cs), the native indicator walkthrough and a restart with the same verified CSV. Check that a chosen anchor and its values survive. Update the contract with the feature and revisit status if its availability or limits change.

## Bar and dataset contract

`Bar` is an immutable reference record. Its constructor enforces:

* A zero-offset `DateTimeOffset` start and positive `TimeSpan` interval with a
  representable end. The interval is **[StartUtc, EndUtc)**. Timestamp precision
  is 100 ns; it preserves the supplied minute bars and is not a nanosecond MBO
  storage decision. Nonzero offsets are rejected rather than silently converted.
* Exact `decimal` OHLC prices and `low <= open/close <= high`. Negative prices,
  flat bars and doji are valid. There is no inferred tick rounding.
* Nonnegative signed 64-bit integer volume. Zero means known zero. Missing values
  cannot be represented as a valid bar and must produce a reader failure.

`InstrumentIdentity` separates `DatedContract` from `GenericSymbol`. A dated contract
requires a contract month (`DateOnly` with day 1); this is not an expiry date.
A generic symbol cannot carry a contract month. `TickSize` is nullable (unknown)
or positive, never an invented zero. Symbol/venue strings are retained verbatim.

`DataSourceIdentity` retains provider, source dataset, schema, source name and an
optional source instrument ID. These are provenance, not authentication or a file
handle. A reader must validate that its bars belong to the declared instrument,
source and timeframe; the model cannot authenticate this metadata.

`BarDataset` takes instrument, source and a nonempty sequence of bars. It copies
the sequence into its own read-only collection of immutable values. The producer
must not mutate the input during construction; afterwards it can reuse/change
its collection without changing the dataset. No mutable array is exposed.
For a verified recording copy, `WithSourceName` shares those immutable bars and
coverage while retaining the filename accepted by that chart.

The constructor rejects null bars, different intervals, duplicate/out-of-order
starts and overlapping bars. It never sorts or fills. Gaps are valid and preserved.
`Coverage` is derived from first start to last end, with `HasGaps` describing
interior discontinuities only. Neither `HasGaps == false` nor successful import
claims a complete trading session or proves source completeness. An empty file
is a validation failure; an empty chart is represented by clearing its dataset.

## Historical reader and failures

`IHistoricalBarReader.ReadAsync(Stream input, string sourceName, CancellationToken)`
returns `Task<BarReadResult>`. The caller opens/owns a readable stream, retains it
until the awaited operation finishes, then disposes it. Reading begins at its
current position, with no requirement to seek. The reader must never close it,
including on failure/cancellation. The final position is unspecified. `sourceName`
is a provenance/display label, never a path the reader opens.

The CSV reader owns format/schema checks, required fields, exact parsing,
identity consistency and row-level validation. It must reject out-of-range values
and excess precision it cannot preserve (rather than rounding), including volume
outside `Int64` and timestamps finer than 100 ns. Validate shared invariants while
row context is available, before constructing a successful dataset. Reject invalid
ordering; preserve gaps. Source-specific timestamp conventions must be documented
by that adapter (see [the sample guide](sample-data/README.md)).

`BarReadResult` is a closed union:

* `Success` contains exactly one complete accepted `BarDataset`.
* `Failure` contains a nonempty, defensively copied list of `ImportError`, and has
  no dataset property. Errors carry `Format`, `Validation` or `Io`, a message, and
  optional row/field. Rows are one-based physical lines including the header;
  missing context is null. Returning the first useful error is sufficient.

Expected input, validation and I/O problems return Failure. Invalid API arguments
throw; unexpected implementation errors are not disguised as input failures.
Cancellation throws `OperationCanceledException` with the caller's token, not a
failure result or partial success. Check before work, during long processing and
before publishing. Cancellation after completion does not revoke that result.
CPU-heavy parsing must not block the UI thread; asynchronous I/O alone does not
move parsing off it. A completed Task is permitted and must still be awaited.

## Synthetic handoff and chart lifetime

`SyntheticBars.Create()` contains three invented minute bars, including a doji,
a flat bar with known zero volume, and a missing minute. Its contract and provider
are explicitly synthetic; tick size is unknown. This is independent of downloaded
market data. `InMemoryBarReader` returns a supplied immutable result, deliberately
ignoring input bytes and the source label; configure the fixture's source name to
match the call when demonstrating provenance. The pending-Task constructor allows
deterministic cancellation tests. The fake does not implement CSV validation.

For a direct synthetic handoff, publish on the Avalonia UI thread:

```csharp
var data = SyntheticBars.Create();
IHistoricalBarReader reader = new InMemoryBarReader(new BarReadResult.Success(data));
using var input = new MemoryStream();
var result = await reader.ReadAsync(input, data.Source.SourceName, cancellationToken);
if (result is BarReadResult.Success accepted)
    chart.SetDataset(accepted.Dataset);
```

`BarChart.SetDataset` accepts a non-null snapshot and replaces the entire previous
input. `Dataset` reads, replacement and `ClearDataset()` require the UI thread;
the guard rejects worker-thread access. Null replacement throws without clearing.
Clear is idempotent. Assignment/clear invalidate the control for future rendering;
the chart fits and draws the supplied candles (see the chart control guide). The
control holds a managed reference, owns no file/stream, and does not dispose data. Readers can safely retain
an old snapshot after replacement/clear. The desktop shell releases its reference on close.

## Parallel-task handoff

The adapter, chart and shell share these foundation types and fixtures. Their
integration checks are:

* CSV adapter: read synthetic CSVs into `BarReadResult`, assert exact values,
  identity/coverage, contextual errors, cancellation and stream ownership. Keep
  provider parsing in its module; no chart calls.
* Chart: feed `SyntheticBars.Create()` through `SetDataset`, then replace and clear
  it while validating drawing/interaction. Preserve bar boundaries/timeframe.
* Shell: compose the real adapter and `BarChart` through the same asynchronous
  result boundary. Keep source errors/cancellation distinct from successful input.

The [CSV-to-candle integration report](mvp-validation.md) records the composed checks.
Coordinate changes to
MarketData and central package/solution files; do not invent parallel shared types.

## Validation record

On 2026-11-06, a fresh source copy without build outputs passed the documented
locked restore, Debug build (zero warnings/errors), and tests on Ubuntu 24.04 x64
with .NET SDK 10.0.114: 25 model/reader tests and 4 headless chart/wiring tests.
The native smoke command mapped the 900×560 X11 window under Xvfb and closed it
through `WM_DELETE_WINDOW` with exit code 0. At that revision the MarketData and Databento projects
also reported no direct or transitive package references.

That foundation pass did not verify Windows native startup, interactive Linux
desktop behavior, Wayland, high DPI or chart performance. Later chart checks and
their remaining platform limits are recorded in the [chart guide](chart-control.md).
Build/test success alone does not establish cross-platform UI acceptance.

### Combined reader and chart validation — 2026-11-06

After combining TAU-2 and TAU-3, locked solution restore and Release build passed
with zero warnings/errors on Windows 11 and Ubuntu 22.04.5 under WSL2, using SDK
10.0.114 and separate `--artifacts-path` directories. The solution passed **145
tests on each platform**: 99 adapter, 25 market-data and 21 chart tests. This includes
the adapter's actual-file ownership cases with spaces and non-ASCII paths on both
platforms, plus the chart's existing handoff, coordinate and software raster checks.

A separate temporary synthetic probe also passed on both platforms: the actual
CSV reader produced a dataset that was supplied to `BarChart` and rasterized under
Avalonia.Headless/Skia. It checked exact decimal values, instrument identity, stream
ownership, interval-gap placement, replacement and clearing. That probe exercised the reader/chart boundary before desktop file loading was integrated. No native windows or performance measurements were repeated
for this documentation-only reconciliation; the chart guide's recorded native
checks and outstanding platform limits remain applicable.
