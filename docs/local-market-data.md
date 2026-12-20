# Local market data library

**Design proposal.** [The trader controls loading and can override the source](adr/0007-load-history-and-choose-its-source.md). The same C# library would serve interactive research and long strategy runs.

The [first implementation](#storage-decision) will use indexed binary files for candles and trade ticks and SQLite for the catalog. It will [reuse the revision verified at import](#when-to-verify-a-recording) across restarts.

Today the workspace [combines daily market-by-order (MBO) recordings for one contract](historical-candle-generation.md#multi-day-workspace-import), hashes each original on every open and reuses cached 15-second intervals. [Platform status](platform-status.md) describes the current limits on timeframes, footprints and replay.

## From a year of candles to one minute of trades

1. Open a year of M15 candles. A source containing only M15 is sufficient. With a compatible M1 source, TauTick can aggregate the bars and keep just the M15 overview loaded.
2. Select a day and choose **Load data → M1**. For a closer look, request 15-second bars for a few hours. Each request can go straight to the desired detail. The trader can also start with a year of M1.
3. Spot a possible VWAP bounce. Select one minute and load its executed trades. Request order-by-order depth for that minute only if resting liquidity matters. Inspecting the trades leaves the overview's VWAP definition intact. [Exact session VWAP needs earlier trades or a verified accumulator](recorded-session-research.md#warmup-and-seeking).
4. Unload the selected detail to release its memory. Keep the candles, markers, other intervals and disk cache. Opening the interval in replay is a [separate action](adr/0005-browse-candles-as-soon-as-ready.md).

Show thin strips under the chart aligned to its time axis. Give each relevant timeframe or kind of detail its own strip. Distinguish **available from source**, **cached on disk**, **loaded in memory** and **loading**. These can overlap. A day cached on disk might have only a minute in memory. Show missing sources and known gaps separately from [covered intervals with no trades](time-bars.md#coverage-and-quiet-intervals).

If requested detail is absent from memory, offer **Load data** for the selection. Let the trader see availability and cancel preparation. Rapid scrolling must leave the set of requested ranges unchanged. A background load must preserve the overview's position and zoom, the selected contract and any replay cursor. Discard superseded results.

## How TauTick chooses the data

Register local files or folders once. Each provider adapter describes what its files contain, which contracts they cover and which clocks and ordering rules apply. The catalog can list likely coverage from metadata before decoding the records. Report verified coverage separately. The chart receives prepared data from the [headless engine](market-data-engine.md#who-owns-what).

A **provider** such as Databento can supply several **sources** for the same dates. A source might span hundreds of daily files. A **series** is the result the trader uses, such as M1 bars supplied directly or calculated from trades. Candle timeframe and market detail are independent choices.

| Request | Examples of suitable inputs | Limits |
| --- | --- | --- |
| M15, M1 or 15-second candles | Matching bars, aligned finer bars or eligible trades | M1 bars cannot reveal the four 15-second bars inside them. |
| Individual trades or footprints | Trade prints, including those in suitable top-of-book or MBO recordings | OHLCV and periodic quote snapshots cannot recover individual executions. |
| Every change to the best bid and ask | Databento MBP-1 or a valid reconstructed book | Quotes sampled periodically or only at trades miss intervening changes. |
| Resting orders and their changes | MBO with valid opening state and continuous updates | Aggregate depth cannot identify individual orders. |

Use the [recorded schema](https://databento.com/docs/schemas/whats-a-schema) and actual coverage to determine capabilities. A DBN extension or a label such as “Level 1” alone is insufficient. Apply the same checks to other providers and formats.

**Automatic** first checks the contract, required fields, clock, session, bar boundaries, trade rules and coverage. Among equivalent choices, prefer a reusable result or the least expensive compatible input. For example, use the smaller candle source for an overview and open MBO for the selected depth request. If building the overview requires decoding a year of orders, make that cost visible before starting.

Present compatible files as one timeline while retaining each segment's origin. Respect source order, avoid double counting overlaps and flag unresolved conflicts or gaps. Never assume that the next file starts a trading session or that a matching symbol proves contract identity. Across a [futures roll](adr/0003-run-across-contract-rollovers.md), retain the concrete contract for every interval.

## Inspect, change and compare sources

In chart properties or analytics, show the selected policy, the source used for each interval and the alternatives for that series. For example, **Automatic** might resolve to **Databento OHLCV-1m**. The trader could instead select **M1 calculated from Databento MBO**. Keep the viewport, timeframe, drawings and study settings while recalculating dependent values. An explicit selection with missing coverage shows the gap even if another source could fill it.

Let the trader trace a candle or range to its provider, dataset, schema, original files and content revisions, dated contract, coverage and gaps. Include the timestamp basis, session, aggregation and correction rules, and calculation version. Preserve source positions and timestamp precision for event data. Keep results from different inputs distinct in the cache. Save the actual inputs for each [experiment](recorded-session-research.md#what-a-saved-experiment-must-retain), including choices made automatically. A later addition to the library must not change a rerun.

A future quality comparison could align two M1 series, report missing bars, price differences in ticks and volume differences, and open a discrepancy with its underlying evidence. First check whether the definitions agree. Comparing strategy results across sources would be a separate investigation.

For example, consider a synthetic trade at 10:14:59.999 UTC received at 10:15:00.001 UTC. [Databento OHLCV](sample-data/README.md#verified-sample-inventory) uses trade receive time, so the trade contributes to the 10:15 bar. [TauTick's MBO bars](time-bars.md#publication-and-clocks) use exchange time, placing it in the 10:14 bar. Both sources can be complete. Check this distinction before attaching a footprint from one source to a candle from the other.

## Storage decision

Keep the original Databento recordings untouched. The first implementation will combine a SQLite catalog with indexed binary files. [TAU-41](local-storage-evaluation.md#what-to-build-first) measured reads from each storage format separately.

| Component | Responsibility |
| --- | --- |
| Indexed binary files | Store fixed-width bars separately by source segment and timeframe. Store individual executions in source order by daily recording and contract. Index blocks by their minimum and maximum exchange timestamps so a lookup can find late prints. |
| C# and .NET file I/O | Write and read the binary files. Load only the requested detail into memory for browsing and stream bounded batches for longer scans. |
| SQLite catalog | Track original and cache file locations, verified source revisions, contract and series definitions, coverage, gaps and which ranges are cached. |

For a one-minute lookup, use SQLite to locate the matching day's file. The C# reader seeks to overlapping blocks and filters executions by exchange time and completed-event cursor. Clearing that file removes its cached range from SQLite and preserves the original recording's revision.

Apache Parquet with Parquet.Net remains an option for compressed history or data exchange. Defer DuckDB for analytical queries and Apache Arrow for columnar processing until a specific workload justifies them.

## When to verify a recording

**Verify at import. Reuse the catalog on ordinary opens and workspace restores.** For the [26-day study](local-storage-evaluation.md#verification-and-preparation), restoring cached candles would check 26 files' metadata without rereading 8.10 GB of recordings. If one file's metadata changes, rehash just that file.

| Action | What the library does |
| --- | --- |
| Import a recording | Compute SHA-256 over the original bytes. Record the digest and verification time in the catalog alongside the file location, size, last modification time and file identity where available. Tie derived data to that content revision. |
| Open or restore | Compare inexpensive file metadata with the catalog. If it matches, read compatible cached ranges for the recorded revision without hashing the original again. Continue to check contract, series definition, cache version and coverage. |
| Metadata changed or cannot be compared | Rehash the affected file before treating cached results as current. If the digest matches, refresh the metadata and reuse the cache. If it differs, register a new revision and invalidate [dependent results](market-data-engine.md#bars-and-the-month-catalog) for that source. Report a missing or unreadable original explicitly. |
| Check integrity or require a freshly verified rerun | Hash the requested originals even if metadata matches. Compare against the expected revisions and report any mismatch. Never silently substitute a new revision for a [saved experiment](recorded-session-research.md#what-a-saved-experiment-must-retain). |

This assumes archival files normally stay unchanged. A same-size edit with a preserved modification time can escape the metadata check. Show when the contents were last verified and offer **Check integrity** on demand. When building new cache entries from an original, check the bytes consumed during decoding against the accepted revision before publishing. A change during import must leave the previous entry intact.

## What a load reads and retains

Plan for a trader to browse a year of candles, load up to a month of trade ticks and inspect minutes to a day of MBO at a time. These are representative workloads. A scan can span much longer periods by releasing completed batches as it advances.

| Location | Proposed use |
| --- | --- |
| Original storage, possibly a large SATA drive | Keep provider recordings such as DBN.zst intact and outside the cache budget. |
| Configurable disk cache, possibly on a separate SSD | Reuse derived bars, trades, indexes, event chunks and book checkpoints. A 100 GB allowance is an example. |
| Bounded RAM | Hold active detail, display data, working state and limited read buffers. Account for concurrent charts, replay and scans. |

**Unload** releases memory. **Clear cache** removes rebuildable data for a selection or the whole cache. Protect active ranges from automatic eviction and defer removal of files still in use. Enforce both the configured cap and a free-space reserve. If there is no safe space to reclaim, skip optional cache writes. Preserve original recordings, catalog revisions and saved research.

One minute on screen can require a much larger read. The [daily files inspected so far](replay-workflow.md#es-replay-acceptance-scenarios) each contain one Zstandard frame. An offset alone cannot restart decompression inside it. A first visit may read from the beginning of the file. A full revision check can also read the entire file.

For MBO, reconstruct from a valid initialization or verified earlier book checkpoint and apply intervening events in order. A gap can invalidate depth until recovery. For faster revisits, test independently readable event chunks alongside checkpoints at exact completed events. The checkpoint restores book state. The chunks let the reader resume near that state. Neither establishes strategy warmup by itself.

## Two or three years of backtesting

Once the trader starts a scan, the engine reads the strategy's declared inputs sequentially without further prompts. Stream bounded batches, carry warmup and state across file boundaries, and release consumed data. A request for additional history can see only data published through the current completed event. Isolate scan buffers and cache writes so a long scan cannot evict the trader's active detail.

Use the [same evaluator as replay](adr/0006-share-strategy-evaluation-between-scans-and-replay.md). Publish closed bars and corrections only when known, including events without trades. Keep missing required inputs explicit and reopen each trigger at its original contract and event. A complete historical candle on disk must never reveal the future to a strategy.

For a rule that first requires a closed M1 signal and only then examines trades, a bar scan can locate candidate intervals if it cannot miss a trigger and the required starting state can be restored. An intrabar VWAP touch or a rule tracking changing liquidity may need every relevant event. Compare the **entire trigger list** against uninterrupted replay. Checking only the matches found would hide missed setups.

## First experiment and open choices

When the original is a single compressed daily file, preparing one minute can still require decoding the day to find late prints. Prefer retaining the day's executions on disk when the budget allows. Read only the requested detail into memory. For a long scan, consume bounded batches.

The [first implementation step](local-storage-evaluation.md#smallest-implementation-step) is a headless trade lookup that reuses the SQLite catalog after restart. Measure the complete path from catalog lookup to the first usable batch. Windows and physical drive comparisons remain open, along with source ranking, rollover rules and eviction policy.

Later, measure how long it takes to restore depth within one day from the original recording. Compare book state with uninterrupted replay and test checkpoints with seekable chunks if rereading dominates. Separately, exercise source overrides and invalidation with two synthetic sources and a deliberate gap. Verify the [VWAP scan and replay trace](nautilustrader-evaluation.md#proposed-follow-up-work-and-acceptance-checks) before relying on an accelerated scan.
