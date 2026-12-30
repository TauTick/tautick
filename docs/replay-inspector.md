# Replay Inspector historical validation

The standalone application and its UI tests were retired in TAU-69. The measurements below describe the builds identified in each entry. For current instructions use [Desktop synthetic data](workspace.md#generate-synthetic-data-offline), [recorded range replay](workspace.md#replay-a-recorded-range) and [headless comparison checks](replay-workflow.md#portable-checks).

## Day comparison and measurements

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
