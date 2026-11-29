# Generating historical candles from MBO recordings

This record compares two ways to prepare historical candles. The standalone [Replay Inspector](replay-inspector.md#browse-a-recording) now prepares one requested UTC day and caches its 15-second intervals. The month-wide import described below remains a proposal. In a Windows benchmark, a candle-only prototype processed a month of ESZ6 in **33.79 seconds** with four daily files in flight. Sequential replay with order-book reconstruction took **190.96 seconds**. This was a 5.7× speedup on the same machine. Both paths read and decompressed the entire 8.10 GB input.

## What we measured

The input comprised 26 daily Databento `GLBX.MDP3` MBO files for ESZ6, October 28 through November 26, 2026. The engine read 515,744,355 records and produced 120,176 priced 15-second candles. The tests ran headlessly in Release on Windows, on an AMD Ryzen 7 2700X with 32 GiB RAM, using .NET SDK 10.0.302 and engine revision `fc1867e`.

| Calculation | Daily files processed concurrently | Month elapsed |
| --- | ---: | ---: |
| Replay with resting book and cursor candles | 1 | 190.96 s |
| Replay with resting book and cursor candles | 4 | 61.70 s |
| Candle-only prototype | 1 | 90.15 s |
| Candle-only prototype | 4 | 33.79 s |

Each worker preserved record order within its file. The replay benchmark collected the latest published candle for each UTC interval through `MarketDataSession.ForCursorInspection`. The prototype used the same production reader, buffered trades until the event closed, and accumulated OHLCV directly. This avoided maintaining resting orders and constructing a display update at every event. [Databento reader](../src/TauTick.Adapters.Databento/DatabentoMboReader.cs) · [Market data session](../src/TauTick.MarketData/MarketDataSession.cs)

These are single wall-clock measurements of in-memory preparation with uncontrolled OS file caching. The sequential replay run peaked at 47.3 MiB working set. The four-worker replay and candle-only measurements also included computing per-day comparison hashes. Disk-cache writes, chart rendering, reopen latency and Linux performance require separate measurements.

## What matched

For each file, the benchmark compared the input record count, priced candle count and a SHA-256 digest of the ordered OHLCV values across all 5,760 UTC slots. Both candle-only runs matched four-worker replay on all 26 days. That comparison covers interval placement, candle presence, prices and observed volume. Both paths share a decoder, and the digest omits coverage, closure and correction metadata.

A separate Windows check used Databento’s Python decoder against the production historical bar query for October 28. The TAU-19 report at revision `f32ffdb` records 5,760 intervals checked, 5,499 priced candles, 261 known quiet intervals and zero differences. That gives independent evidence for the production calculation on one day. [October 28 verification report and reproduction command](esz6-candle-verification.md)

## Proposed chart import

The original design below motivated the recorded-day path. The Inspector implements day import, local cache reuse and cursor-limited interval replay. Background month preparation, reusable range reads and their concurrency limits remain open. The [Inspector record](replay-inspector.md#day-comparison-and-measurements) reports the comparisons and native timings for the delivered scope.

1. **Read every record once on a cache miss.** The adapter resolves the contract and preserves ordering, event boundaries and quality flags. Count each non-snapshot Trade once when its event completes. Fill details identify the orders involved in the same execution. Adds, modifies and cancels can be processed for timing and coverage without rebuilding resting depth.
2. **Use the engine’s time-bar rules.** Assign trades to half-open 15-second UTC intervals by exact exchange timestamp. Use source order to break timestamp ties for open and close, and sum executed size for volume. Share these rules with replay. Preserve late corrections, forming bars and trade coverage. An empty interval has no prices. Its volume is zero with complete coverage and unknown with incomplete coverage. [Time-bar contract](time-bars.md)
3. **Cache the requested day locally.** Store bars and coverage outside Git, keyed by input revision, instrument, bar definition and calculation version. Publish a completed day atomically so a canceled import can resume. On reopen, read the requested range from a matching cache entry. Offer background month preparation with bounded concurrency. Four workers are a measured starting point on this machine. The cache format and worker limit remain design choices. [Month catalog proposal](market-data-engine.md#bars-and-the-month-catalog)
4. **Keep browsing and replay consistent.** Historical browsing can show the completed interval. At a replay cursor, build the forming candle only from trades published by that position. Use book reconstruction when the caller needs resting depth. The chart consumes prepared bars, with interval coverage available alongside them. [Chart dataset projection](time-bars.md#headless-queries)

For extensions of this path, compare their candles against the independent reference and exercise feed gaps, tied timestamps, late prints and a file ending inside an event. Verify that cancellation and input replacement cannot publish stale cached bars. Measure the time to the first visible day, completed cache write, and cold and warm reopen on the target platforms. These checks establish what the user will experience when opening a chart.
