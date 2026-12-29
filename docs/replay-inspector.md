# Replay Inspector

From the repository root on Windows or Linux, launch the native inspector with:

```sh
dotnet run --project src/TauTick.ReplayInspector
```

Drag the title to move the window. The caption buttons share Desktop's
minimize, maximize/restore and close behavior. At the 680 DIP minimum width,
source and replay actions wrap onto additional lines. The interface follows
the system palette. Set `TAUTICK_THEME` to `light` or `dark` before launch
to override it without changing candle colors or the control size.
[Native window and replay checks](workspace-validation.md#fluent-2-desktop-and-replay-inspector)

The window opens paused on the first completed event of the invented SYN recording. **Step event** advances to the next completed event for this contract. **Play** advances one event about every 400 ms for inspection. **Pause** lets a step already in progress finish. The status reads **Finishing event** until that cursor is published and stepping becomes available. Enter a decimal price and press Enter or **Apply price** to inspect resting bid and offer quantities at the displayed cursor.

Drag across the readout area to select an individual value or an excerpt spanning multiple lines, then press **Ctrl+C** to copy it. Click the readout and press **Ctrl+A**, then **Ctrl+C**, to copy all displayed readout lines together, including the instrument header, status, historical candle summary and notices. Pause replay to hold values steady while selecting them. The clipboard preserves the displayed text, line breaks and precision.

## Browse a recording

Enter the raw symbol when the file maps multiple contracts. Choose **Open day…** and select a local daily GLBX.MDP3 MBO file. **Browse synthetic day** opens the built-in SYN sample through the same cache.

On a cache miss, a worker streams normalized records and uses completed events to build the 5,760 UTC-aligned 15-second intervals. It saves bars, coverage, corrections and replay boundaries under the user's local application data directory in `TauTick/RecordedDays`. Resting-book reconstruction begins when you replay a selection. Regular workspace overviews use the [shared history library](local-history.md#regular-chart-overviews). [Production import measurement](historical-candle-generation.md#production-day-import-on-linux)

Reopening hashes the compressed bytes and reads the matching cache entry. The Inspector and workspace share version 9. It includes initial channel notices when calculating boundary crossings and retains the selected contract’s exchange activity bounds. Older entries remain on disk when the recording is rebuilt. The key includes the contract and calculation version. On a single-contract recording, leaving the symbol blank and entering it explicitly use the same entry. A different recording revision requires a new selection.

The chart initially fits midnight to midnight. Wheel to zoom, drag to pan, or choose **Fit trades** to frame sparse activity. Double-click the price labels to resume automatic price fitting, or double-click the plot to fit the day. Both resets preserve the selected interval and replay cursor. Gaps occupy their original UTC positions. A day with no priced intervals retains its navigable time axis. Click a priced interval to highlight it and read its historical OHLC, volume, coverage and UTC boundaries. **Replay this interval** prepares the book sequentially from the recording. Until preparation finishes, the historical day stays available to browse.

The starting cursor is the completed record immediately before the first event whose exchange-time watermark reaches the interval start. The ending cursor uses the same rule at the exclusive end, or the last completed event when the recording ends first. Snapshots initialize the book without advancing this clock. Record zero represents the state before the first completed event. A late correction published after the ending cursor can appear in the historical overview. All replay observations stop at their displayed cursor.

**Step event** publishes one whole event. **Play** runs the interval on the worker, and **Pause** stops at a completed event. The chart keeps the historical day on screen. In the readout, **Historical** describes the selected candle across the interval. **15 s candle** gives the prices, volume and coverage known at the displayed cursor, alongside the latest published trade, best quotes and resting quantities at the selected price.

The first individual trade of at least three contracts in the interval receives a gold chart marker when its event closes. The readout identifies both the trade record and the closing record. In this window “signal” refers to that three-contract example. The [glossary](../GLOSSARY.md) uses the term for the proposed Entry Trigger detector's conclusion. If replay ends without a marker, the readout reports what was observed through the ending cursor. Selecting a different candle or choosing **Back to browsing** clears replay observations and the marker. **Back to browsing** also cancels a pending replacement import and keeps the current selection.

The original **Synthetic replay**, **Simulated live** and **Trades only** modes inspect the interval containing the closing record. A missing exchange time leaves that interval unavailable. The latest published trade can precede the displayed interval. **Close session** releases the source.

### Go to a UTC time

With a day open, enter a 24-hour time as `HH:mm:ss` in **Go to time (UTC)** and choose **Go** or press Enter. The Inspector selects the 15-second interval containing that time. For example, `11:00:17` selects `11:00:15–11:00:30 UTC`; `11:00:30` selects the next interval. The historical OHLC, volume, coverage and **Replay this interval** boundaries are the same as selecting that candle by chart click. This works with local MBO recordings, **Browse synthetic day** and generated days.

A successful jump centers the candle in a view of at most five minutes, retaining a closer time zoom and restoring automatic price fitting. Near midnight the view stays inside the open UTC day. Selecting a candle stops active replay, as a chart click does; use **Replay this interval** to start replay at the new selection.

An interval without prices reports its UTC bounds and actual coverage. **Known quiet** means complete coverage with no trades and zero volume. Partial or missing coverage leaves volume unavailable. These results keep the current selection and viewport. Invalid input, including `24:00:00`, also keeps them and shows the expected format. A time always refers to the currently open day; use the date controls to change a generated day first.

## Generate synthetic data

Choose **Generate synthetic data…**, select a period and press **Generate**. **One UTC day** takes a date such as `2028-02-29`. **Calendar month** takes `2028-02` for all 29 days of that month. **Custom range** includes both dates. For example, `2028-01-01` through `2028-03-30` includes 90 days. The default seed is 34. Enter another signed 32-bit integer to change the activity.

The Inspector opens the first day for the invented symbol **SYN-GEN**. The range, day count and seed stay visible as you browse. Use **First day**, **Last day**, or enter an included UTC date and press **Open date**. Click a candle and choose **Replay this interval** to inspect trades and resting quantities at each completed event. **Cancel opening** keeps the accepted chart and selection. Choosing another day supersedes the pending request.

Generation saves a small JSON recipe in `TauTick/SyntheticRecipes` under the user's local application data directory. The readout shows the file path. After restarting, choose **Open recipe…**, select that file and open the day you want. Its five fields are `generatorVersion`, `seed`, `instrument`, `firstDay` and `lastDay`. Only the requested day is generated in memory. The same recipe and UTC date reproduce the original prices, sizes, timestamps and record positions. [Generated source and fixture](market-data-engine.md#generated-utc-days)

## Native checks

Use the same sequence on Windows and Linux. The [depth fixture](../src/TauTick.ReplayInspector/Fixtures/depth.dbn.zst) and [trades-only fixture](../src/TauTick.ReplayInspector/Fixtures/trades.dbn.zst) are tiny synthetic DBN v3 recordings. They use invented prices, order IDs and symbol mappings, with contract SYN mapped to ID 7.

1. Open **Synthetic replay** and inspect price 99. The snapshot closes at record 4. The best bid is 5 at 100, the best offer is 7 at 101, and the bid at 99 is 12.
2. Step to record 5. The latest print is 2 at 100. At record 6 a cancellation drops the bid at 99 to 7. The best quotes and the forming candle stay the same. Select 98 to see zero resting quantity on both sides.
3. Step to record 9. The trade from record 7 and its fill attribution have now completed. The new candle opens at 101 with volume 3. At record 10 the tied-time print of 1 at 99 lowers the candle low and close to 99 and increases volume to 4.
4. Reopen **Synthetic replay**, play and pause. Check that the cursor, latest trade and candle hold steady while paused. Switch to **Simulated live** during playback. The feed follows incoming batches, disables replay commands and ends at the same record 10 values. Reopen replay and check that its paused snapshot stays at record 4.
5. Open **Trades only**. The first print produces a candle with volume 2 and the selected resting quantities read “unavailable”. Close the session, enter raw symbol SYN and open the local depth fixture through **Open day…**. Choose **Fit trades**, click the second candle at 12:00:15 UTC and choose **Replay this interval**. Compare its initial record 6 with the CLI. Step once for the marker at record 9, then play to record 10. Return to the first candle and play it to the end to verify the no-signal case.

```sh
dotnet run --project src/TauTick.Replay -- src/TauTick.ReplayInspector/Fixtures/depth.dbn.zst --symbol SYN --at 6 --price 99
dotnet test tests/TauTick.ReplayInspector.Tests
```

The CLI emits the requested event followed by an end-of-file observation. For native Linux input and chart inspection see the [private display and session setup](development.md#native-visual-checks-on-linux).

To check time navigation, generate a day and enter `11:00:17`, then `11:00:30`. Check the highlighted candle and historical readout against chart selection, repeat from a panned view, and try `00:00:00` and `23:59:59` at the day edges. Invalid input must retain the selection and view. With **Browse synthetic day**, enter `12:00:17`, choose **Replay this interval** and check the paused record 6; **Step event** reaches record 9. Try `11:00:17` on that sparse fixture to see missing coverage without changing the selection. The focused Inspector tests also cover known-quiet and partially covered unpriced intervals.


## Day comparison and measurements

Run the following from the repository root with the Python dependencies in the [local recording setup](sample-data/README.md#verify-a-local-daily-mbo-recording). The verifier uses a disposable cache, starts a fresh .NET process for each open, and compares UTC starts, coverage, OHLC and observed volume with the independent decoder. For the specified later interval it compares starting and ending observations with uninterrupted book replay, including both quantities at the specified price. The opening interval check at records 9,415 and 9,422 uses the [hash-verified October 28 ESZ6 reference recording](esz6-candle-verification.md).

```sh
dotnet test tests/TauTick.ReplayInspector.Tests -c Release
dotnet test tests/TauTick.Charting.Tests -c Release
python -B scripts/verify-candles/verify_day.py src/TauTick.ReplayInspector/Fixtures/depth.dbn.zst SYN 2023-11-14 12:00:15 99
```

For the private acceptance run, pass the read-only path, a priced later UTC start and the price to inspect. With the PowerShell setup above, select the local October 28 reference file and run the verifier.

```powershell
$recording = Join-Path $env:TAUTICK_DATABENTO_DIR 'glbx-mdp3-20261028.mbo.dbn.zst'
& $python -B scripts/verify-candles/verify_day.py "$recording" ESZ6 2026-10-28 12:00:00 7760.75
```

For native measurements, build the Inspector in Release, start it in a fresh local profile, and use **Open day…**. Time from confirming the file to the first visible candle, then from **Replay this interval** to the prepared, paused cursor. Close and restart the application with the same profile and file for the cached run. Keep recordings, cache files and captures outside Git. On Linux use the [isolated X11 procedure](development.md#native-visual-checks-on-linux).

### UTC time navigation validation on Linux

On December 2, 2026, the Release Inspector with TAU-35 changes on base `201aa29f2388e83a6d6b56437d0093b09431f1fc` ran on Ubuntu 24.04.5 x86-64, .NET SDK 10.0.115, a private 1350×1000 Xvfb display at scale 1, Openbox, D-Bus and a temporary XDG profile. Inspector assembly SHA-256 was `ffebd73a56a0c3fd1a464b2aeb7b71d78fe56b06e2a1664c02824556767db80f`.

Native Go and Enter input selected `11:00:15–11:00:30` on the generated February 29, 2028 day with seed 34: OHLC 84.75 / 84.75 / 84.5 / 84.5, volume three and complete coverage. A chart click matched the readout; `11:00:30` selected the next candle. Inspected captures showed the selected candle after panning, at both day edges and at the minimum 680×660 window size. Invalid `24:00:00` retained the selection and time view. On the built-in SYN day, `12:00:17` selected the second candle; an unpriced `11:00:17` request reported missing coverage and retained it. Replay opened paused at record 6 and stepped to record 9 with the trade marker. Normal window close exited with code 0. Windows native time navigation remains unverified.

### Generated-day validation on Linux

On December 1, 2026, the Release Inspector on base `62c7e5ac1c1a10c8baa5e94c0bb6620da48109bc` ran on Ubuntu 24.04.5 x86-64 with .NET SDK 10.0.115, a private 1350×1000 Xvfb display at scale 1, Openbox, D-Bus and a temporary XDG profile. Inspector assembly SHA-256 was `71befa88a618ccbac26976033c74750c0d7fd16ae3c8772da97eec755e2f16c8`.

Native input generated February 29, the 29 days of February 2028, and a 90-day recipe from January 1 through March 30 with seed 314. A reversed range kept the February chart and showed which date to correct. The 90-day recipe occupied 124 bytes. From its first day, **Last day** opened March 30 in **0.225 s** in one observation, timed from sending the click through logging the new date from the accessibility readout. An inspected capture showed the March 30 chart. A headless import of March 30 read 34,564 records and produced 5,760 bars for either the 90-day recipe or a single-day recipe with the same seed. Each import allocated about 5.44 MB on its calling thread after warmup.

At 11:00:15 UTC on March 30, the selected candle had historical OHLC 91.25 at all four prices and volume eight. The prepared cursor was record 15,849. One step to 15,852 published five at 91.25 and showed 23 bid at 91. Play ended at 15,855 with a last trade of three at 91.25, 16 bid at 91, zero offered there and candle volume eight. Uninterrupted headless replay agreed at those cursors. After a process restart and **Open recipe…**, the opening, stepped and final readouts matched the original run. The chart and selected marker remained visible at the minimum 680×660 window size. Windows native generation and recipe reopening remain unverified.

### Linux validation, November 29, 2026

Release build of the TAU-20 worktree based on `db48f347570e1b04bf0fc55298e94c0377582dda`, Inspector assembly SHA-256 `3d9ea0c28f0c1facc13453a6fb4708b6545c7908cfe5f94c0e9ea28d63a55dc3`. Ubuntu 24.04.5 x86-64, .NET SDK 10.0.115, Xvfb 1300×960 at scale 1 with a private D-Bus session, Openbox and XDG profile. The SYN input was the 266-byte depth fixture, SHA-256 `f7f098708ed4a3f7e6d2b99852c32272f4982ac42511b6b3bada098d03a30af0`.

| Native measurement | Fresh import | Process restart and cached reopen |
| --- | ---: | ---: |
| Confirm file in GTK picker to first captured frame containing a candle | 0.987 s | 2.183 s |
| Click replay to visible paused cursor at 12:00:15 UTC | 0.256 s | 0.178 s |

Each column is one observation with the OS file cache warm. The first duration includes picker dismissal and pixel polling. The second includes polling the cursor's AT-SPI peer. This tiny fixture and these end-to-end timings cannot establish production-day throughput.

The native flow used AT-SPI to locate controls and XTEST for file selection, chart clicks, wheel zoom, drag, Fit, step and play. Captured frames showed the UTC day extent, the selected candle highlight, and the gold marker at 101. At the prepared record 6 the bid was 5 at 100, the offer 7 at 101, and depth at 99 was 7 bid and 0 offered. Record 9 published record 7's trade of three at 101 and a volume-three candle with all four prices at 101. At record 10 the close was 99 and volume four. Play after restart reproduced the same end state. The 12:00:00 interval ended without a signal.

The independent comparison (Python `databento==0.90.0`, `databento-dbn==0.73.0`) matched all 5,760 starts on both reads, with two priced intervals, total volume six, and 5,758 empty intervals with unavailable volume. The Release tests also exercised cache invalidation, a hit using a stream that rejects decoding, individual tied prints and exclusive boundaries.

### October 28 ESZ6 recording

Linux read the compressed GLBX.MDP3 MBO input (228,180,060 bytes) with SHA-256 `83fbaa55f35cba1290552b413c68b7bd1569a20909d4e2f2d0a93646f2e27b79`. The independent decoder and both Inspector cache paths matched all 5,760 UTC interval starts, exact OHLC, observed volume and coverage. There were 5,499 priced candles and 261 known-quiet intervals, with 1,535,372 contracts observed. Raw symbol ESZ6 mapped to instrument 10252.

In the native window, selecting 00:00:00 UTC prepared the opening snapshot at record 9,378. At record 9,415 the latest trade, candle prices and marker were absent. One step closed the event at 9,422, published the three-contract trade from 9,416 at 7760.75, and showed that price for all four candle prices with volume three.

At 12:00:00 UTC the prepared cursor was 2,110,317. Best bid was 19 at 7766.25 and best offer was 14 at 7766.50. Depth at 7760.75 was 30 bid and 0 offered. The first qualifying print was 19 at 7766.25, record 2,110,318, published at 2,110,373. The interval ended at record 2,113,205 with OHLC 7766.25 / 7767.25 / 7766 / 7766.50 and volume 309. The forming candle had partial coverage at that cursor. Its historical counterpart had complete coverage. Fresh and cached replay agreed with uninterrupted replay on cursors, quotes, selected-price depth, latest trade, signal and candle.

The native run used the same Ubuntu/Xvfb setup with a new XDG profile, a Release Inspector built on `db48f347570e1b04bf0fc55298e94c0377582dda` with the TAU-20 changes, and Inspector assembly SHA-256 `7725da3a2e14bb3c88a3ad181480f302170a843a6bf1713dc4b7564a6abab99b`. The first open specified ESZ6. The second process left the symbol blank and reused the same cache entry.

| Native ESZ6 measurement | Fresh import | Cached reopen |
| --- | ---: | ---: |
| Confirm file to first captured day chart | 16.817 s | 3.007 s |
| Replay request to paused 12:00:00 UTC cursor | 3.061 s | 3.801 s |

Each column represents one run on a shared host with the compressed file warm in the OS cache. The chart timing includes GTK picker dismissal and native pixel polling. Preparation includes verifying the compressed revision, reconstructing the opening book and preceding events, and observing the paused cursor through AT-SPI.

In a separate native check, choosing **Back to browsing** during a fresh ESZ6 import kept the selected SYN interval. Replaying it again produced its signal at record 9. Only the SYN cache entry existed after the application exited. All 298 Linux Release tests passed, including a check that a trade observer can query the closing cursor as soon as the trade is published.

**Windows handoff.** Run the focused .NET tests and the private comparison above on Windows. Repeat the native opening and later selections on a Windows desktop and record pointer accuracy, readability, responsiveness and timings.
