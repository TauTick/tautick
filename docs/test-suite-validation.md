# Automated test suite validation

TAU-58 compared `67f1f93353f7b32c561ee3e3d3b9f2f2c82f1be2` with the test changes described here on 27–28 December 2026. Both include the navigation and cache maintenance changes from TAU-56 and TAU-57. Tests used generated inputs and checked-in fixtures. No live quotes, private recordings or native desktop sessions were used.

These counts include the retired Replay Inspector tests. For the current five projects and headless fixture checks, use [whole-project verification](development.md#plan-whole-project-verification).

## Reproduce the comparison

Use the [development setup](development.md#build-test-and-launch) and [Python 3.12 environment](sample-data/README.md#verify-a-local-daily-mbo-recording) with `databento==0.91.0` and `databento-dbn==0.75.0`. From the repository root, restore and build once before timing the test commands at each revision. Use a fresh results directory outside the checkout for each test command. The example uses PowerShell and assumes the Python environment is active.

```powershell
dotnet restore TauTick.slnx --locked-mode
dotnet build TauTick.slnx -c Release --no-restore

$results = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
dotnet test TauTick.slnx -c Release --no-build --no-restore --logger trx --results-directory $results
python -B -m unittest discover -v -s scripts/databento
python -B -m unittest discover -v -s scripts/verify-candles
```

On Windows, time the last three commands in order for three rounds at each revision. Measure elapsed time at process boundaries, including runner startup. Keep default test parallelism. For project timings replace `TauTick.slnx` in the test command with `tests/TauTick.<name>.Tests/TauTick.<name>.Tests.csproj`. Start Desktop, Adapters.Databento and Charting together as independent commands, wait for all three and repeat once. These project times overlap.

For five further paired attempts, run only the Desktop and Charting commands together. Append `--filter` and the corresponding quoted expression to each command. The chart filter includes the former resize and scale test for baseline runs. The combined test covers those gestures after the change.

- Desktop — `FullyQualifiedName~DesktopCancellationAndBack|FullyQualifiedName~PausingDuringAdvance|FullyQualifiedName~ChangingSpeedThenCancelingPlayback`
- Charting — `FullyQualifiedName~NavigationNextToASingleClick|FullyQualifiedName~ClickSelectsTheOriginalCandle|FullyQualifiedName~PlotDragMovesWick`

The candle suite invokes `dotnet build samples/TauTick.Databento.Verify -c Release -p:RestoreLockedMode=true --nologo` internally. A Python `sitecustomize` observer at both revisions timed each such `subprocess.run` call with `time.perf_counter`, including those in child processes. It forwarded the original arguments and returned the original process result. Subtract the sequential build intervals within each round before taking medians.

## Windows

Windows 11 Pro x64 build 26300, Ryzen 7 2700X (8 cores, 16 logical processors), 32 GB RAM, .NET SDK 10.0.302, runtime 10.0.10, xUnit 3.2.2, Avalonia 12.1.5, Python 3.12.10 and zstandard 0.25.0. Locked restore took 4.10 s before and 2.35 s after. The initial solution build took 21.33 s. The incremental build after focused checks took 3.24 s. Neither is included in test times.

Times are median seconds, with minimum and maximum in parentheses.

| Command or group | Before | After |
| --- | ---: | ---: |
| Full round, including nested builds | 248.61 (241.54–271.73) | 235.60 (214.47–251.38) |
| Full round, excluding nested builds | 238.88 (231.39–260.67) | 228.47 (207.65–244.18) |
| .NET solution | 205.79 (196.79–221.50) | 200.95 (181.50–216.77) |
| Offline quotes | 1.26 (1.25–1.27) | 1.33 (1.32–1.46) |
| Offline candles, including nested builds | 43.47 (41.56–48.97) | 33.18 (31.65–33.27) |
| Nested builds alone | 10.15 (9.73–11.06) | 7.13 (6.82–7.20) |
| Offline candles, excluding nested builds | 33.33 (31.83–37.91) | 26.05 (24.83–26.07) |
| Desktop project | 204.62 (201.16–208.09) | 212.52 (197.64–227.39) |
| Adapters.Databento project | 153.29 (151.78–154.81) | 165.91 (148.68–183.13) |
| Charting project | 12.29 (12.13–12.45) | 11.25 (10.48–12.02) |

Median elapsed time fell 5.2% for the whole round and 4.4% after subtracting nested builds. Both the full-round and solution ranges overlap, so the observed gains may vary with system load. The candle suite's range fell entirely below baseline. It saved 10.29 s at the median, including two fewer builds per round. It still launches separate processes for all privacy checks. Package caches were warm after setup. The corrected Windows and Linux timing runs were separate. In the two concurrent project rounds, Desktop and Adapters.Databento had higher medians and wider ranges after cleanup. Neither showed a consistent speedup.

Every full run had zero failures. Each Windows solution run passed 1,181 of 1,198 .NET cases before and 1,176 of 1,193 after. Five fewer test names reflect six chart scenarios sharing one test. Each round also passed 17 of 18 Python tests.

| Project or script | Passed before | Passed after | Skipped in each run |
| --- | ---: | ---: | ---: |
| MarketData | 60 | 60 | 0 |
| Adapters.Databento | 529 | 529 | 17 |
| Charting | 76 | 71 | 0 |
| Desktop | 468 | 468 | 0 |
| ReplayInspector | 25 | 25 | 0 |
| UI | 23 | 23 | 0 |
| scripts/databento | 7 | 7 | 0 |
| scripts/verify-candles | 10 | 10 | 1 |

All 17 .NET skips were in Adapters.Databento. Four require Unix directory permissions, three require symlink creation privileges missing on this host and ten require rewriting an open file denied by Windows sharing rules. The Python skip exercises traversal through a POSIX symlink followed by `..`.

Neither suspected flake reproduced. Each fraction gives failures over tests run in one attempt. All attempts ran to completion with zero skips or retries.

| Focused command | Before, attempts 1–5 | After, attempts 1–5 | Median seconds before → after |
| --- | --- | --- | --- |
| Desktop | 0/4, 0/4, 0/4, 0/4, 0/4 | 0/4, 0/4, 0/4, 0/4, 0/4 | 8.76 (8.38–9.41) → 7.85 (6.88–8.55) |
| Charting | 0/7, 0/7, 0/7, 0/7, 0/7 | 0/2, 0/2, 0/2, 0/2, 0/2 | 8.79 (8.75–9.07) → 5.02 (4.97–5.73) |

The previous desktop sleeps of 60 ms and 100 ms could expire before a canceled worker finished. Waiting for completion raised the median summed time for these cases by 0.33 s in solution runs. The chart cases still observe the full platform double-tap time plus 100 ms. Their observation periods overlap. Timing-sensitive checks in these builds included the Inspector's check for late selection after double-click and workspace checks for stale replay frames after replacement. Passing runs cannot rule out rare scheduling failures.

## What the timings exposed

The five most expensive fixtures in the Windows baseline retained their order after cleanup.

| Fixture | Median summed seconds before | After |
| --- | ---: | ---: |
| `ResearchReferenceTests` | 151.41 | 144.32 |
| `ResearchWorkspaceTests` including the extracted UTC rows | 148.01 | 131.75 |
| `SharedHistoryTests` | 136.77 | 129.25 |
| `CacheMaintenanceTests` | 111.17 | 102.54 |
| `RecordingSelectionTests` | 97.19 | 95.69 |

The slowest individual baseline cases were `FreshProcessesReuseClocksAndOnlyOpenOverlappingExecutionBlocks` (7.27 s), the three `RelocatedMultiDayReplayRecapturesWithItsOwnDefinitions` variants (6.73, 6.55 and 6.08 s), and `CliReopensInFreshProcessAfterDeletingCatalogAndRenamingFiles` (6.07 s). After cleanup the leading cases were the fresh-process clock check (7.90 s), catalog deletion and rename (6.85 s) and the CLZ3 relocation case with one local definition (6.30 s).

| Targeted work across all rows | Before (s) | After (s) |
| --- | ---: | ---: |
| UTC text conversion | 9.78 | 0.17 |
| Chart single-click and study checks | 5.52 | 1.71 |
| Active memory with 40 unrelated files | 5.12 | 4.08 |
| Desktop cancellation and pause | 5.04 | 5.36 |

Fixture and case figures use medians of the sums of individual TRX durations within each solution run. Parallel work overlaps, so these numbers cannot be added to predict wall time. The costliest checks exercise fresh processes, deleted catalogs, cold and warm opens, file relocation with different definitions, and recovery after failed writes. Sharing their caches or replacing the processes would lose the conditions under test. The quote stub keeps the provider request offline. SQL damage injection and serialized evidence assertions cover persistent recovery contracts. No obsolete expectation, excess mock layer or product defect was established.

## Regression coverage

- [Chart interaction](../tests/TauTick.Charting.Tests/ChartInteractionTests.cs) — `NavigationNextToASingleClickSelectsExactlyOnce` opens six independent headless windows. It checks drag before click, drag after click, wheel and Fit with their original zoom and manual price range assertions. Both scenarios from `ClickSelectsTheOriginalCandleOnceWhenChartSizeOrScaleChanges` check the original candle once after resizing or changing render scale, including the missing layout at narrow width. Each gesture starts its own observation and captures all selections when its platform double-tap interval plus 100 ms expires. `PlotDragMovesWickWithPointerAndOnlyACompletedClickSelectsAStudyOrBar` uses that same interval to count study clicks before checking direct bar picking.
- [Workspace and replay](../tests/TauTick.Desktop.Tests/ResearchWorkspaceTests.cs) — `CandleOnlyPublishesAtClose(false)` retains the candle step. The `true` row replaces `CancelingCsvInspectionOrReplayDoesNotPublishOrAdvance` and still requires both canceled calls to throw, followed by a direct advance to close. Both rows check unavailable candle values, depth and latest trade before close and exact OHLCV at close. The 13 [UTC input rows](../tests/TauTick.Desktop.Tests/ResearchWorkspaceTests.TimeEntry.cs) moved unchanged to `UtcEntryTests`. Tests now write the paired recording only when needed and register it only for readers using that library.
- Cancellation and pause use control changes for readiness and track the dispatched asynchronous click until the superseded worker returns. The cancel button alone becomes idle too soon. The checks still cover drill and Back, unloading during a load, the held tie after Pause or dragging the playhead, and an immediate Step after canceling playback.
- [Shared history](../tests/TauTick.Adapters.Databento.Tests/SharedHistoryTests.cs) — `OnlyChosenHeadersAndEvidenceRemainActiveDuringEnumeration` registers 40 unrelated files in one folder scan. Both exact and automatic source choices must retain the same active memory and release it after enumeration.
- [Offline candles](../scripts/verify-candles/test_verify_candles.py) — the same tests exercise volume, one-tick misalignment and both EOF outcomes through the real driver and .NET replay. They share only the locked build. All three configured-directory errors and five quoting cases run in subprocesses and check exit codes, guidance and redaction on the captured streams. Process-level checks also cover success, directory paths with spaces, exact hash and general mode, missing or empty inputs and POSIX traversal.
- Independent coverage remains for source order across notices, corrections and gaps across timeframes, interrupted advance without future trades, restored windows and paused cursors, rapid width selections, pinned revisions after disconnection, damaged blocks and interrupted publication including a killed writer.

## Fault checks

The first test revision ended observation at the first click callback and redirected Python streams in the test process. Both choices missed injected regressions. With the corrected tests, four disposable copies outside Git produced the following expected failures. The timing runs used the unchanged product.

| Injected behavior | Detection in the corrected tests |
| --- | --- |
| Add one second to the click delay when manual prices are active | Both the study and drag-then-click checks reported no selection at their deadlines. |
| Dispatch the same bar again 50 ms later | Drag then click reported two selections. |
| Deliver a second study click 50 ms later | The study check counted two clicks. |
| Bind a standard logger at import and log invalid arguments and missing configured paths | Three argument subtests and one missing-file subtest failed on the leaked synthetic text. |

## Linux and other limits

A separate WSL2 pass used Ubuntu 22.04.5 x64, SDK 10.0.114, runtime 10.0.14 and an isolated Python 3.12.16 environment with the same decoder pins. All .NET commands for a revision shared a fresh Linux artifacts directory via `--artifacts-path` and `DefaultItemExcludes=bin/**;obj/**` to avoid Windows outputs. For Python, each revision used a fresh export of the tracked verifier dependencies and synthetic fixture. The second export included the updated test driver.

| Linux command, one run per revision | Before (s) | After (s) |
| --- | ---: | ---: |
| Locked restore | 5.80 | 6.28 |
| Release build | 19.64 | 22.65 |
| Solution test | 318.03 | 268.46 |
| Offline quotes | 0.54 | 0.46 |
| Offline candles | 64.79 | 47.67 |
| Of which verifier builds | 24.36 (8 calls) | 19.09 (6 calls) |
| Offline candles excluding builds | 40.42 | 28.58 |

Linux passed 1,196 of 1,198 .NET cases before and 1,191 of 1,193 after. Only the Windows catalog upgrade and case-only rename cases skipped. Both Python runs passed all 18 cases, including POSIX traversal. No tests failed. Every skipped case passed on the other platform. These are individual checks with no repeated Linux project measurements. The initial solution run overlapped focused Windows checks, so the two Linux observations provide limited timing evidence.

The [native chart and desktop hosts, gallery and external-data procedures](development.md#plan-whole-project-verification) remain separate. These results establish automated behavior on the measured hosts only. They leave native input, graphics, file pickers, hardware latency and real-recording throughput unverified.
