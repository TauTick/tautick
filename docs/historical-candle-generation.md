# Generating historical candles from MBO recordings

The workspace and Replay Inspector share a cache of 15-second intervals for one UTC day. On the October 28 ESZ6 recording, streaming completed trades and coverage reduced median cache-miss time from **14.07 s to 10.08 s**. Range replay reconstructs the opening book from the recording. [Day import and replay](replay-inspector.md#browse-a-recording)

## Multi-day workspace import

The [desktop picker](workspace.md#browse-several-daily-recordings) accepts a set of daily recordings. It checks metadata before preparing the days, orders them by UTC start and rejects two inputs for the same UTC day. Each must map the same outright symbol and instrument ID unambiguously and contain completed events for it. Maturities and known tick sizes must agree. If any day lacks a verified tick size, the chart leaves it unknown for the whole selection.

An abbreviated symbol can open with its full year unknown when the year is the only missing information and the selection does not cross a possible maturity. Both the workspace and the [headless reader](local-history.md#range-and-cursor-contract) check from the earliest of all header starts and first selected exchange events through the latest selected exchange event. A day without selected exchange activity contributes its header start at both ends. This includes quiet coverage before the first event and prints executed before the recording began. Adding a snapshot-only day after a possible expiry can therefore prevent an earlier range from opening with an unresolved year. If conflicting or incomplete definitions leave the maturity ambiguous, the workspace identifies the affected recordings and rejects the selection, even on a cache hit. The workspace does not assign a contract year from a filename or stitch expiries.

On each open or restore, the adapter reads matching instrument definitions once from each selected folder. Every day uses that shared history up to its own exclusive receive-time cutoff. Later amendments supersede earlier terms at their receipt times. Definitions received together must all permit the selected activity, even when stored in different folders.

The importer compares known increments for the resolved maturity across the selection, including increments that apply to only part of a recording. Different known increments cause a rejection naming the affected recordings. A late definition, an early expiration or a missing increment can leave the chart tick unknown even when all observed increments agree.

For a resolved month the adapter checks the selected instrument’s exchange activity against its lifetime, including any explicit expiration. An event at the expiration is already outside the lifetime. The cache keeps the first and last selected exchange timestamps in nanoseconds. Lifetime coverage must be continuous between those times within each recording. An extension received after expiration can therefore cause a rejection even if no trades fell in the gap. Snapshots, receive times and other instruments’ channel-gap notices do not extend that activity. The gap notices still affect coverage. [Definition and tick rules](../src/TauTick.Adapters.Databento/README.md#price-increments)

If one header cannot be read or contains a blank mapped symbol, the importer still checks the other recordings that map the chosen contract. It reports header, mapping and decoding failures together with any identity conflicts it can establish. The current chart stays open until the whole selection passes.

All multi-file charts share a limit of four readers across header inspection, definition lookups and daily imports, including during simultaneous workspace restores. Waiting for a reader is cancellable. The contract prompt holds no reader.

Each daily import hashes the compressed file and checks the cache. A miss streams completed events in source order and hashes the bytes again during decoding. A revision mismatch prevents cache publication. A completed cache entry survives cancellation. Reopening verifies all inputs and reuses matching days. Explicitly opening a changed selection rebuilds only missing revisions.

Each worker projects its cached 15-second grid to all five workspace timeframes. The workspace keeps those projections, releases the day and publishes one chart after all files succeed. The [time-bar rules](time-bars.md#recorded-day-and-replay-footprints) and [native measurements](workspace-validation.md#multi-day-historical-candles) describe the result.

## Production day import on Linux

On November 30, 2026, both Release builds read the same 228,180,060-byte GLBX.MDP3 MBO file for ESZ6 (instrument 10252, 14,955,606 source records). Its compressed SHA-256 matched the [October 28 reference](esz6-candle-verification.md). The baseline was `5474bcd`. The TAU-27 build used that base and produced a MarketData assembly with SHA-256 `4672ceea66d3a6471b6610310c16eacab7242f3fa869ba6b00ff7e68fc57935e`. Both ran on the same Ubuntu 24.04.5 x86-64 host with a Broadwell virtual CPU and .NET SDK 10.0.115.

| Production cache miss, one worker | Run 1 | Run 2 | Run 3 | Median |
| --- | ---: | ---: | ---: | ---: |
| Sequential replay with resting book | 13.92 s | 16.33 s | 14.07 s | 14.07 s |
| Streaming day import | 10.08 s | 10.04 s | 10.67 s | 10.08 s |

Each sample used a fresh process, an empty application cache and the compressed input warm in the OS file cache. Each build had one warm-up run. The table shows the next three pairs, executed sequentially with the streaming build first in the second pair. Wall time covered one call to `RecordedDayCache.OpenRecordingAsync` on an open stream, including revision hashing, decompression, contract selection, normalization, aggregation and publication of the cache file. Process startup, result comparison, chart rendering and interval replay were outside the timer. This measures a headless day import on Linux. Native first-candle and replay timings have their own [Inspector record](replay-inspector.md#day-comparison-and-measurements).

Every run produced a byte-identical version 6 cache entry. This covers the selected contract, exchange watermark, all 5,760 slots (OHLCV, coverage, closure and correction), all 5,761 boundaries, all 288 five-minute correction records and the file-index metadata. Both results placed the 12:00:00 UTC interval’s opening cursor at completed record 2,110,317 and its last cursor at 2,113,205. The streaming build also reopened the baseline entry as a cache hit.

The independent DBN decoder matched prices, volume and coverage on both a fresh import and a cached reopen of this recording. It found 5,499 priced and 261 known-quiet intervals. The selected noon interval also matched uninterrupted replay at its opening and ending cursors. [Day comparison procedure](replay-inspector.md#day-comparison-and-measurements)

## Windows month prototype

The input comprised 26 daily Databento `GLBX.MDP3` MBO files for ESZ6, October 28 through November 26, 2026. Both paths decompressed all 8.10 GB. The engine read 515,744,355 records and produced 120,176 priced 15-second candles. The tests ran headlessly in Release on Windows, on an AMD Ryzen 7 2700X with 32 GiB RAM, using .NET SDK 10.0.302 and engine revision `fc1867e`. The four-worker prototype processed the month 5.7× as fast as single-worker book replay.

| Calculation | Daily files processed concurrently | Month elapsed |
| --- | ---: | ---: |
| Replay with resting book and cursor candles | 1 | 190.96 s |
| Replay with resting book and cursor candles | 4 | 61.70 s |
| Candle-only prototype | 1 | 90.15 s |
| Candle-only prototype | 4 | 33.79 s |

Each worker preserved record order within its file. The replay benchmark collected the latest published candle for each UTC interval through `MarketDataSession.ForCursorInspection`. The prototype used the same production reader, buffered trades until the event closed, and accumulated OHLCV directly. This avoided maintaining resting orders and constructing a display update at every event. [Databento reader](../src/TauTick.Adapters.Databento/DatabentoMboReader.cs) · [Market data session](../src/TauTick.MarketData/MarketDataSession.cs)

These are single wall-clock measurements of in-memory preparation with uncontrolled OS file caching. The sequential replay run peaked at 47.3 MiB working set. The four-worker replay and candle-only measurements also included computing per-day comparison hashes. Disk-cache writes, chart rendering, reopen latency and Linux performance require separate measurements.

### What matched in the month prototype

For each file, the benchmark compared the input record count, priced candle count and a SHA-256 digest of the ordered OHLCV values across all 5,760 UTC slots. Both candle-only runs matched four-worker replay on all 26 days. That comparison covers interval placement, candle presence, prices and observed volume. Both paths share a decoder, and the digest omits coverage, closure and correction metadata.

A separate Windows check used Databento’s Python decoder against the production historical bar query for October 28. The TAU-19 report at revision `f32ffdb` records 5,760 intervals checked, 5,499 priced candles, 261 known quiet intervals and zero differences. That gives independent evidence for the production calculation on one day. [October 28 verification report and reproduction command](esz6-candle-verification.md)

## Proposed chart import

The original design below motivated the recorded-day path. The Inspector implements day import, local cache reuse and cursor-limited interval replay. The workspace implements bounded background preparation for selected files. The [headless history reader](local-history.md) reuses the SQLite catalog and indexed daily files for multi-day range reads. The [Research window](research-workspace.md) connects that reader to historical charts. The [Inspector record](replay-inspector.md#day-comparison-and-measurements) reports the comparisons and native timings for the delivered scope.

1. **Read every record once on a cache miss.** The adapter resolves the contract and preserves ordering, event boundaries and quality flags. Count each non-snapshot Trade once when its event completes. Fill details identify the orders involved in the same execution. Adds, modifies and cancels can be processed for timing and coverage without rebuilding resting depth.
2. **Use the engine’s time-bar rules.** Assign trades to half-open 15-second UTC intervals by exact exchange timestamp. Use source order to break timestamp ties for open and close, and sum executed size for volume. Share these rules with replay. Preserve late corrections, forming bars and trade coverage. An empty interval has no prices. Its volume is zero with complete coverage and unknown with incomplete coverage. [Time-bar contract](time-bars.md)
3. **Cache the requested day locally.** Store bars and coverage outside Git, keyed by input revision, instrument, bar definition and calculation version. Publish a completed day atomically so a canceled import can resume. On reopen, read the requested range from a matching cache entry. The workspace uses up to four workers and version 9 daily entries. The [headless month catalog](market-data-engine.md#bars-and-the-month-catalog) stores its series separately.
4. **Keep browsing and replay consistent.** Historical browsing can show the completed interval. At a replay cursor, build the forming candle only from trades published by that position. Use book reconstruction when the caller needs resting depth. The chart consumes prepared bars, with interval coverage available alongside them. [Chart dataset projection](time-bars.md#headless-queries)

For extensions of this path, compare their candles against the independent reference and exercise feed gaps, tied timestamps, late prints and a file ending inside an event. Verify that cancellation and input replacement cannot publish stale cached bars. Measure the time to the first visible day, completed cache write, and cold and warm reopen on the target platforms. These checks establish what the user will experience when opening a chart.
