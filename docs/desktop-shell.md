# Desktop file import

Each chart in the desktop workspace has its own file selection, loading, error recovery and cancellation. The shell publishes an accepted dataset to the chart on the UI thread. The [workspace guide](workspace.md) owns chart-document lifetime, restoration and the chart-host interface.

## Launch and checks

Use a compatible .NET SDK on Windows or Linux as described in the
[developer guide](development.md#build-test-and-launch):

```sh
dotnet restore TauTick.slnx --locked-mode
dotnet build TauTick.slnx --no-restore
dotnet test TauTick.slnx --no-build --no-restore
dotnet run --project src/TauTick.Desktop --no-build --no-restore
```

**Open Databento file…** accepts one or more local daily GLBX.MDP3 MBO recordings
or one Databento one-minute OHLCV CSV. A single contract opens automatically.
For several contracts the picker lists the raw symbols and instrument IDs.
Choose once for the whole selection. [Multi-day charts](workspace.md#browse-several-daily-recordings)
open as historical M5 candles fitted to the full range. One recording also
supports [replay and footprints](workspace.md#replay-a-recorded-range).
Minute CSV stays at M5. Open the symbol for source dates, identity, partial
intervals and file actions. The [chart toolbar](workspace.md#chart-toolbar)
shows errors and coverage. [Adapter conventions](../src/TauTick.Adapters.Databento/README.md)

Open is disabled from picker invocation until the attempt finishes. During a
multi-file import, progress and **Cancel** appear over the chart. Canceling
the picker or the import leaves the previous chart intact. Only a successful
read replaces the chart, instrument, timeframe, UTC coverage and source metadata
in one UI turn. On failure, open the status message to see the affected
recordings or the first CSV error with available row and field context.
The chart retains its accepted data and enables another attempt. A known file extent
uses a start-inclusive, end-exclusive UTC range. When an MBO file omits its
exclusive end, the summary labels the start and the last indexed record time
when available. The latter is an observed receive timestamp. Trade coverage
within the displayed time span can be partial or missing.
**Fit to data** fits the accepted snapshot; it also remains available while a
replacement is loading. The ES reference is partial-session data.

## Composition and lifetime

`App.OnFrameworkInitializationCompleted` creates `MainWindow` with a local workspace
store. Each `ChartDocument` owns its `CsvViewerSession`. Docking recreates controls
without closing documents. The native picker is the default. Tests can supply
an `ICsvFilePicker` or pass an explicit reader to `MainWindow`.

For one file, `CsvFile` wraps the selected storage handle, display name and
stream opener. The session keeps the handle until reading ends. Production
loading verifies and decodes a private snapshot of a local file.

For multiple files, the native picker collects local paths and releases all
storage handles before returning the selection. Workers open and dispose their
own streams. They verify the compressed revisions, reuse matching daily caches
and check the contract against each recording, including on restore. The session
publishes one combined overview only after all days pass.
[Multi-day import and cache](historical-candle-generation.md#multi-day-workspace-import)

`MainWindow.Chart` remains a first-chart seam for legacy development hosts. Features
use `MainWindow.ChartHost` and stable document IDs. Each `BarChart` receives the exact accepted
dataset reference through `SetDataset`; no bars are copied into UI objects. A chart
replacement must preserve that shared input/clear API. No renderer internals or
provider parsing are implemented by the shell.

`CsvViewerSession` is owned by the Avalonia UI thread. Native selection and
contract prompts run there. Stream opening and decoding run on workers, including
any synchronous work before the reader returns its Task.
Closing marks the session closed, releases the chart reference and requests
cancellation without running reader cancellation callbacks on the UI thread. Late
picker selections, read results and errors cannot update a closed chart document. A reader
that ignores cancellation must still finish before its borrowed stream is disposed;
the UI does not wait for it. Production readers must honor the shared cancellation
contract. Unexpected exceptions are reported distinctly from format failures and
are not logged with local paths or file contents.

## Focused and native validation

[Multi-file tests](../tests/TauTick.Desktop.Tests/RecordingSelectionTests.cs)
cover daily projections, contract definitions, cancellation, failures, cache
reuse and restoration. See the [native checks and timings](workspace-validation.md#multi-day-historical-candles)
for the Windows and Linux environments and remaining checks.

`tests/TauTick.Desktop.Tests` includes production-composition integration checks
using invented CSV bytes and the actual parser/chart, plus controlled readers and
selections through the published contracts. It covers success/replacement, metadata consistency,
picker cancellation, repeated Open, structured failures and recovery, missing and
unreadable files, unexpected exceptions, synchronous reader work, close during
selection/read, cancellation, ignored cancellation and resource ownership. These
are Avalonia.Headless tests, not native file-dialog validation. The production
checks additionally cover exact values and interval positions, invalid schema,
contract identity and selection, failed replacement with retained viewport/metadata, fit,
control resizing and closing while real parser I/O awaits cancellation.

The [CSV integration record](mvp-validation.md) describes the real-data/native checks, measurement mode and Windows scenarios outstanding at that revision. The following
legacy scenario mode and platform record describe the earlier shell-only checks.

The separate native host composes the same shell and native picker with a controlled
reader. It is intentionally outside the solution's ordinary test run:

```sh
dotnet restore tests/TauTick.Desktop.Native --locked-mode
dotnet run --project tests/TauTick.Desktop.Native --no-restore
```

Use a graphical desktop (X11/XWayland on Linux) and a disposable synthetic CSV
outside the repository. The host ignores its contents and never logs its path.

1. Open the picker and cancel; verify the empty/current chart is unchanged.
2. Select the file. The first read performs two seconds of deliberately synchronous
   worker work, then succeeds. Verify loading, disabled Open, metadata and candles.
3. Select it again. The second read returns a synthetic validation error at row 7,
   field `volume`; verify the chart and metadata remain and Open re-enables.
4. Select it a third time; success clears the error. Resize the window and verify
   both the metadata and chart remain usable.
5. Select it a fourth time. This read waits until cancellation. Resize/move the window
   during loading, then close it. Require prompt close and exit code 0.

For an isolated close-during-read check, append `-- --close-during-read` to the run
command; then the first read waits until canceled by closing the window.

The host checks chart/metadata consistency and retained data on each transition,
and checks cancellation/clearing on close. Its console reports `ACCEPTED`,
`FAILURE_RETAINED`, `CLOSED` and window sizes. This is shell validation with synthetic
data, not production CSV integration or a performance benchmark.

## Platform record

On 2026-11-06, .NET SDK 10.0.114 and Avalonia 12.1.5:

- Ubuntu 22.04.5 x64 under WSLg/XWayland, scale 1: exercised the GTK native picker,
  cancellation, accepted data/metadata, contextual failure with retained chart,
  successful retry, maximize/restore (1000×680 to 1908×1119 client size), animated
  loading and resize during a synchronous worker read. The isolated indefinite-read
  check closed through the title-bar button, verified cancellation and exited 0.
- Windows desktop, scale 1: exercised native picker cancellation and selection,
  visible loading/disabled Open, successful data/metadata delivery, maximize
  (1000×680 to 1920×1129 client size), and native close. The host reported `CLOSED`
  and the process exited without error output.
- Locked restore, Debug build and all 160 tests (including 16 shell tests) passed
  on both platforms. Build
  outputs were placed in separate external artifact directories to avoid sharing
  Windows/Linux intermediates. The native validation host was also built on both.

The initial WSLg session emitted GTK/dconf warnings about its missing settings bus.
The later isolated run used the process-local `GSETTINGS_BACKEND=memory`; no system
settings were changed. Headless tests and these synthetic native checks do not
establish production CSV integration, general Linux desktop/portal behavior,
Wayland-only support or performance capacity. High-DPI/mixed-DPI, minimum-size
visual checks, the full Windows failure/recovery/close-during-read matrix and real
reader/file-dialog edge cases remain for final integration. No market data was used.
