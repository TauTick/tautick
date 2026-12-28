# Local market data library

The [desktop research workflow](research-workspace.md) now implements folder registration, selection, pins, progressive MBO charts, interval detail and replay. The remaining multi-schema and strategy scenarios below describe proposed behavior.

**Design proposal.** The library will help [discretionary futures traders](adr/0004-build-an-extensible-research-framework.md) investigate a setup visually, turn it into a rule and test it across sessions. The same C# library will serve interactive research and headless scans. [The trader controls loading and can override the source](adr/0007-load-history-and-choose-its-source.md).

The [headless implementation](local-history.md) uses indexed binary files and SQLite to reopen candles and trades across daily recordings of one contract. It builds 15-second candles from indexed executions and uses saved minutes for M1 and higher timeframes. It [routes late publications](local-history.md#finding-a-late-print) and identifies the verified revision and visible coverage of each segment. The same reader now [selects daily MBO inputs](local-history.md#select-and-inspect-recordings), [shares builds and cached data and protects pins](local-history.md#share-reads-and-keep-a-range-offline), and [supports exchange sessions and explicit contract rolls](local-history.md#trading-sessions-and-contract-rolls). The proposed library extends beyond the desktop subset.

Regular workspace panes and Research use the [shared local catalog](local-history.md#regular-chart-overviews) and its prepared series. Regular charts apply the [verification policy](#when-to-verify-a-recording) on reopen and restore, with one restriction. They require the selected originals to be readable. [Platform status](platform-status.md) describes the current limits on timeframes, footprints and replay.

## From a year of candles to one minute of trades

1. Open a year of M15 candles. A source containing only M15 is sufficient. With a compatible M1 source, TauTick can aggregate the bars and keep just the M15 overview loaded.
2. Select a day and choose **Load data → M1**. For a closer look, request 15-second bars for a few hours. Each request can go straight to the desired detail. The trader can also start with a year of M1.
3. Spot a possible VWAP bounce. Load a [snapshot of one minute of trades](market-data-engine.md#reading-history-in-browsing-and-replay) to inspect how far price moved beyond the level. Request order-by-order depth for that minute only if resting liquidity matters. Inspecting the trades leaves the overview's VWAP definition intact. [Exact session VWAP needs earlier trades or a verified accumulator](recorded-session-research.md#warmup-and-seeking).
4. Open the same minute in another chart. Both charts reuse the same compatible trades. Unload the detail in one chart and keep the other chart, candles, markers and disk cache intact. Opening the interval in replay is a [separate action](adr/0005-browse-candles-as-soon-as-ready.md).

Make availability visible across charts. The proposed display uses thin strips below the chart, aligned to its time axis, one per timeframe or kind of detail. Distinguish **available from source**, **cached on disk**, **loaded in memory** and **loading**. Mark **pinned** ranges independently. A day can be cached on disk with only one minute loaded. Show missing sources and known gaps separately from [covered intervals with no trades](time-bars.md#coverage-and-quiet-intervals).

**Load data** starts [automatic preparation](adr/0008-share-history-reads-between-browsing-and-replay.md) for the selection without a second prompt. Reuse compatible data in memory, then on disk, then prepare missing detail from the selected inputs. Report progress and allow cancellation. Panning and zooming only reveal loaded detail. Preserve the overview's position and zoom, the selected contract and any replay cursor during preparation. Discard superseded results.

## Registering a folder

The [regular workspace Data Library](workspace.md#data-library) implements manual registration and incremental rescans for daily GLBX.MDP3 MBO folders. Regular charts also support [calendar selection](local-history.md#calendar-selection) by symbol or instrument name, with consecutive months, checked expiry and one inclusive UTC range. Other schemas, exchange-session selection and strategy loads remain proposals.

Adding a file or folder to the library [registers metadata only](adr/0007-load-history-and-choose-its-source.md). Leave the originals in place. Record paths, sizes, modification times and file identities where available. Read provider headers for the dataset, data type, contract mappings and time bounds they supply. Skip full-file hashing, market event decoding and cache generation during registration.

Show what the catalog knows. The existing [Databento MBO header reader](../src/TauTick.Adapters.Databento/DatabentoMboReader.cs) returns contract mappings, a start time and an optional end time for supported daily recordings. Show declared ranges as provisional. Leave missing details unknown until the relevant records are checked. A header alone cannot establish continuous coverage for every contract.

Show a brief notice when registering a folder. Warn again if the trader tries to load the whole archive into a chart.

> TauTick catalogs your recordings and leaves them in place. Loading the whole archive into a chart can take a long time. Select a smaller interval to inspect, or run a strategy over the full period.

## How TauTick chooses the data

Each adapter describes the available inputs and their clocks and ordering rules. The chart receives prepared data from the [headless engine](market-data-engine.md#who-owns-what).

A **provider** such as Databento can supply several **sources** for the same dates. A source might span hundreds of daily files. A **series** is the result the trader uses, such as M1 bars supplied directly or calculated from trades. Candle timeframe and market detail are independent choices.

| Request | Examples of suitable inputs | Limits |
| --- | --- | --- |
| M15, M1 or 15-second candles | Matching bars, aligned finer bars or eligible trades | M1 bars cannot reveal the four 15-second bars inside them. |
| Individual trades or footprints | Trade prints, including those in suitable top-of-book or MBO recordings | OHLCV and periodic quote snapshots cannot recover individual executions. |
| Every change to the best bid and ask | Databento MBP-1 or a valid reconstructed book | Quotes sampled periodically or only at trades miss intervening changes. |
| Resting orders and their changes | MBO with valid opening state and continuous updates | Aggregate depth cannot identify individual orders. |

Use the [recorded schema](https://databento.com/docs/schemas/whats-a-schema) and actual coverage to determine capabilities. A DBN extension or a label such as “Level 1” alone is insufficient. Apply the same checks to other providers and formats.

**Automatic** considers the current requests across a replay group. Check the contract, required fields, clock, session, bar boundaries, trade rules and coverage for each series. Honor explicit choices and saved experiment inputs. For the remaining series, prefer a reusable result or the least expensive compatible input.

- **Candles only.** Use suitable cached or supplied bars, including aligned finer bars. Skip MBO decoding when bars suffice.
- **One minute of trades.** Prefer compatible cached executions or a trade recording. Decode MBO if it is the only suitable source. A [conditional request](market-data-engine.md#conditional-dependencies) only affects the choice when it fires.
- **M1 candles and a heatmap.** The heatmap needs order history. If the same MBO recording can supply the requested candles, [read it once for both views](market-data-engine.md#sharing-a-recording-during-replay).

Present compatible files as one timeline while retaining each segment's origin. Respect source order, avoid double counting overlaps and flag unresolved conflicts or gaps. Never assume that the next file starts a trading session or that a matching symbol proves contract identity. Across a [futures roll](adr/0003-run-across-contract-rollovers.md), retain the concrete contract for every interval.

## Inspect, change and compare sources

Show the automatic choice and reason in the load status without requiring confirmation. A linked replay might show “Using Databento MBO for both charts because the heatmap needs order history.” Offer **Change source**. If the only way to build a year of candles is to decode a year of orders, show that cost before preparation starts and allow cancellation.

Keep the selected policy, actual source for each interval and alternatives visible in chart properties or analytics. For example, a trader can switch from **Databento OHLCV-1m** to **M1 calculated from Databento MBO**. Preserve the viewport, timeframe, drawings and study settings while recalculating dependent values. An explicit selection with missing coverage shows the gap even if another source could fill it.

Let the trader trace a candle or range to its provider, dataset, schema, original files and content revisions, dated contract, coverage and gaps. Include the timestamp basis, session, aggregation and correction rules, and calculation version. Preserve source positions and timestamp precision for event data. Keep results from different inputs distinct in the cache. Save the actual inputs for each [experiment](recorded-session-research.md#what-a-saved-experiment-must-retain), including choices made automatically. A later addition to the library must not change a rerun.

A future quality comparison could align two M1 series, report missing bars, price differences in ticks and volume differences, and open a discrepancy with its underlying evidence. First check whether the definitions agree. Comparing strategy results across sources would be a separate investigation.

For example, consider a synthetic trade at 10:14:59.999 UTC received at 10:15:00.001 UTC. [Databento OHLCV](sample-data/README.md#verified-sample-inventory) uses trade receive time, so the trade contributes to the 10:15 bar. [TauTick's MBO bars](time-bars.md#publication-and-clocks) use exchange time, placing it in the 10:14 bar. Both sources can be complete. Check this distinction before attaching a footprint from one source to a candle from the other.

## Choosing where to draw an indicator

Choose the initial range for each built-in or custom indicator from the data loaded on that chart.

| What the indicator needs | Default range | Example on a month of M1 candles |
| --- | --- | --- |
| Inputs the chart already supplies | **Entire loaded chart** | A moving average of closing prices or a bar-based VWAP approximation can use the month's candles. |
| Additional market data | **Selected trading session** | Exact session VWAP needs individual trades for the session under review. |

Let the trader choose the selected session, a custom range or the entire loaded chart in either case. Panning and zooming leave that choice in place. Trades cached on disk or loaded by another chart can speed up the request without expanding its range.

For example, a trader browsing a month of M1 candles selects a candle in the 14 October session and adds exact session VWAP. Show **Calculate for · 14 October session** before applying the study. Request trades for that session and leave the rest of the month’s candles in view. If no session is selected, one option is to let the trader pick a candle on the chart.

The trader chooses where to see values. The engine [works out the required inputs](market-data-engine.md#resolving-indicator-and-strategy-dependencies). Even for a ten-minute selection, exact session VWAP must account for eligible trades from the session open. Changing the displayed range preserves the reset rule. Requesting the whole month would produce a separate VWAP for each session.

Mark where the study has been calculated. A backtest uses its own requested period and warmup regardless of which part of the chart has the study drawn.

## Load cost and cancellation

Before expensive preparation starts, show a nonblocking warning explaining the required inputs, how far back the calculation must go and what remains to load. Include an estimate of rows or bytes when available. Start the requested work without a second confirmation. Base the warning on the work remaining after checking the cache and available calculation results.

For example, the trader selects one minute around a VWAP touch.

- **M1 approximation.** If the minute bars from the anchor are already loaded, the [bar-based study](indicators.md#meaning-and-numerical-limits) can use them directly. Building missing bars from an order recording may itself warrant a warning.
- **Exact session VWAP.** Without a matching accumulator, the calculation needs every eligible trade from the session reset to the replay position. If the only source is an uncached daily MBO file, the warning could read “Exact VWAP needs trades since the session opened. Preparing trades from the daily order recording.” Keep the trader's chosen calculation.

Run file reads, decoding and calculations off the UI thread. Show progress and keep **Cancel** available throughout. Check for cancellation between bounded units of work. Canceling a load or seek preserves the last consistent chart and replay position. Discard pending updates and incomplete results. Other callers can continue a [shared load](#sharing-a-load-in-progress).

## Storage decision

Keep the original Databento recordings untouched. The headless implementation combines a SQLite catalog with indexed binary files. [TAU-41](local-storage-evaluation.md#what-to-build-first) measured reads from each storage format separately.

| Component | Responsibility |
| --- | --- |
| Indexed binary files | Store fixed-width bars separately by source segment and timeframe. Store individual executions in source order by daily recording and contract. Index blocks by their minimum and maximum exchange timestamps so a lookup can find late prints. |
| C# and .NET file I/O | Write and read the binary files. Load only the requested detail into memory for browsing and stream bounded batches for longer scans. |
| SQLite catalog | Track original and cache file locations, verified source revisions, contract and series definitions, coverage, gaps and which ranges are cached. |

For a one-minute lookup, use SQLite to locate the matching day's file. The C# reader seeks to overlapping blocks and filters executions by exchange time and completed-event cursor. Clearing that file removes its cached range from SQLite and preserves the original recording's revision.

The [Parquet and DuckDB study](history-research-evaluation.md) recommends an optional research export for repeated retrospective scans. It compares filtering and grouping inside SQL with a bounded C# scan. Production adoption remains open. Keep the existing indexed path for interactive history and event replay.

## When to verify a recording

**Verify a recording when a request first needs it.** A chart load or an automated run can trigger this step. Reuse the catalog on ordinary opens and workspace restores. For the [26-day study](local-storage-evaluation.md#verification-and-preparation), restoring cached candles would check 26 files' metadata without rereading 8.10 GB of recordings. If one file's metadata changes, rehash just that file.

| Action | What the library does |
| --- | --- |
| First load of a required recording | Compute SHA-256 over the original bytes. Record the digest and verification time in the catalog alongside the file location, size, modification time, change time and file identity. Tie derived data to that content revision. Track which intervals and inputs have verified coverage separately. |
| Open or restore | Compare inexpensive file metadata with the catalog. If it matches, read compatible cached ranges for the recorded revision without hashing the original again. Continue to check contract, series definition, cache version and coverage. |
| Original is missing or unreadable | Allow access to compatible ranges from the last verified revision that pass the [cache checks](#checking-the-binary-cache). Show “Original recording unavailable. Using cached data.” Keep the last verification time and identify the recording needed for any uncached detail or fresh verification. |
| Original is readable but metadata changed or cannot be compared | Rehash the affected file before treating cached results as current. If the digest matches, refresh the metadata and reuse the cache. If it differs, register a new revision and invalidate [dependent results](market-data-engine.md#bars-and-the-month-catalog) for that source. |
| Check integrity or require a freshly verified rerun | Hash the requested originals even if metadata matches. Compare against the expected revisions and report any mismatch. Never silently substitute a new revision for a [saved experiment](recorded-session-research.md#what-a-saved-experiment-must-retain). |

This assumes archival files normally stay unchanged. The [indexed reader](local-history.md#verification-and-recovery) uses file identity to detect replacements and change time to detect in-place edits, including after overlapping checks. Show when the contents were last verified and offer **Check integrity** on demand. When building new cache entries from an original, check the bytes consumed during decoding against the accepted revision before publishing. A change during import must leave the previous entry intact.

## Checking the binary cache

The regular workspace now offers [Manage cache](workspace.md#manage-cache). Its explicit integrity check reports damage and leaves replacement to an explicit rebuild or a later ordinary read. The [maintenance contract](local-history.md#cache-maintenance) covers selected scopes, shared copies and protected files. The automatic repair below applies to normal reads.

When opening a cached file, verify the header and the entire block index before using it to locate trades or bars. A damaged timestamp in the index could otherwise hide a block containing a late trade.

On a normal lookup, verify each block as it is read, before returning any rows from it. A one-minute request can skip unrelated blocks. To detect damage in those blocks before a later read, the trader can run **Check integrity**. This checks every block in the selected cache files as well as [verifying the originals](#when-to-verify-a-recording).

### Repairing a damaged cache entry

If a cached binary file fails an integrity check, stop serving it. Notify the trader which contract, period and data type are affected and automatically rebuild just that entry. All callers waiting for it [share one attempt](#sharing-a-load-in-progress). Update the same notification with the outcome.

Leave the original recording and the trader's pins untouched. Verify the bytes read during decoding against the expected recording revision and validate the replacement before publishing it atomically. Then resume the requested read.

If the original is missing, unreadable or has changed, or the rebuild fails, keep the damaged entry unavailable and report the cause. End the load without retrying or switching sources. A failed repair establishes neither a gap in the recording nor a minute with zero trades.

## What a load reads and retains

With a [shared cache](adr/0009-share-market-data-and-pin-selected-ranges.md), charts, studies, replay and scans reuse immutable data when the contract, source revision and series definitions agree. The [range reader](market-data-engine.md#reading-history-in-browsing-and-replay) enforces each caller's visibility. Charts can share data while keeping independent viewports and replay cursors.

For interactive use, test a year of candles, up to a month of trades and minutes to a day of MBO at a time. These examples describe working sets. [Automated runs](#running-a-strategy-over-five-years-of-mbo) can span much longer periods.

| Location | What the library manages |
| --- | --- |
| Original storage, possibly a large SATA drive | Keep provider recordings such as DBN.zst intact and outside the cache budget. |
| Shared disk cache, possibly on a separate SSD | Allocate space as needed for derived bars, trades, indexes and any future event chunks or book checkpoints. Enforce a hard limit of **100 GB by default**, adjustable up or down. Maintain a separate free-space reserve and allow room for temporary files during writes. |
| Shared memory | Set a market data budget automatically based on available system RAM. Let the user override it. Account for active detail, replay state, display data and bounded read buffers across the application. |

One minute on screen can require a much larger read. The [daily files inspected so far](replay-workflow.md#es-replay-acceptance-scenarios) each contain one Zstandard frame. Finding late trades can require decoding the whole day. For interactive browsing, cache the day's executions for the requested contract when space permits. Retain only the requested minute in memory. Another minute from that day can then use the index.

Decoding a day of trades to find one minute does not authorize a day of indicator calculations. Limit work to the request and its required warmup. Evaluate [periodic replay checkpoints](market-data-engine.md#automatic-replay-checkpoints) separately from caching the trades.

### Sharing a load in progress

Suppose two charts request ESZ6 trades from 12:00 to 12:01 UTC on 28 October 2026. If the minute is already loaded, reuse it. If the same load is in progress, join it. Otherwise start one load. Check the contract, source revision, series definition and requested range before sharing. Apply each reader's [visibility limit](market-data-engine.md#reading-history-in-browsing-and-replay) before returning a result.

Canceling a request or closing a chart ends that caller's wait. Keep loading for any remaining chart, study or backtest. Cancel the underlying work when the last caller leaves. A later request can retry a canceled or failed load.

### Pinning and releasing data

- **Pin** protects a range from automatic disk eviction across restarts. For a given source and contract, a trader can independently pin six months of M1 bars, one month of trades and a single interval of depth. Pinned data counts towards the disk limit and can leave RAM.
- **Unload** releases the requesting chart's use of the range. Other readers retain access. A disk pin survives unloading.
- **Clear cache** removes rebuildable data for a selection or the whole cache. Preserve original recordings, catalog revisions and saved research. Defer file removal while readers still use it.

In memory, prioritize active charts and replay, followed by explicitly loaded ranges. Count [replay read-ahead](market-data-engine.md#read-ahead-and-seeking) against the shared budget even when the trader sets the buffer size manually. Release unused data under pressure and keep background work bounded. On disk, protect active readers and pinned ranges during automatic eviction. If there is no safe space to reclaim, skip optional cache writes.

The proposed eviction order starts with the least recently used eligible files. A pin can be smaller than a daily file. Account for the actual space retained and show the trader how much a selection protects. [Measured storage and eviction costs](local-storage-evaluation.md#storage-eviction-and-the-ssd-budget)

### Restoring depth

For MBO, reconstruct from a valid initialization or verified earlier book checkpoint and apply intervening events in order. A gap can invalidate depth until recovery. For faster revisits, test independently readable event chunks alongside checkpoints at exact completed events. The checkpoint restores book state. The chunks let the reader resume near that state. Neither establishes strategy warmup by itself.

## Running a strategy over five years of MBO

Support a single automated strategy run over five years of recorded MBO. The trader selects a market, period and strategy. The runner can process every required event without opening a chart or staging the entire archive in the cache. Five years is a design workload. Throughput and resource use remain unmeasured.

Run [preflight before every backtest](market-data-engine.md#backtest-preflight-and-missing-data), including warmup. Check the full requested range against the catalog and report known gaps and unverified periods. Verify required recordings on first use and check actual coverage as the run proceeds. Apply the same gap policy to problems discovered during processing. Show progress and allow cancellation throughout.

Stream bounded batches in source order. Carry valid book and calculation state across file boundaries and release consumed data. Respect [contract rollovers](adr/0003-run-across-contract-rollovers.md) and retain the actual contract and source revision for each segment. A request for additional history can see only data published through the current completed event. Isolate scan buffers and cache writes so a long scan cannot evict the trader's active detail.

Use the [same evaluator as replay](adr/0006-share-strategy-evaluation-between-scans-and-replay.md). Publish closed bars and corrections only when known, including events without trades. Keep missing required inputs explicit and reopen each trigger at its original contract and event. A complete historical candle on disk must never reveal the future to a strategy.

Indicators and strategies can [request trades conditionally](market-data-engine.md#conditional-dependencies) after a closed M1 bar identifies a candidate. The engine can use a bar scan for this step if it cannot miss a trigger and can restore the required starting state. A single request may still require [decoding the day's recording](#what-a-load-reads-and-retains). An intrabar VWAP touch or a rule tracking changing liquidity may need every relevant event. Compare the **entire trigger list** against uninterrupted replay. Checking only the matches found would hide missed setups.

### Disk cache during automated backtests

By default, reuse compatible entries and stream everything else from the selected recordings. An automated run alone creates no new disk cache entries for market data, including during warmup or conditional requests. This keeps a five-year scan from displacing data cached for interactive research. A later run may need to decode the same recordings again.

Let the trader enable **Cache prepared market data** for a run. Save eligible data as it is processed, within the [shared disk limit and free-space reserve](#what-a-load-reads-and-retains). Protect active readers and pinned ranges. If space runs out, skip optional writes and continue streaming.

Both settings preserve source verification, catalog updates, [repair of existing entries](#repairing-a-damaged-cache-entry) and saved run results. If a chart shares a load with the scan, its own request can still populate the cache.

## First experiment and open choices

The [CLI and validation record](local-history.md) cover the single-file bar and trade experiment below and its extension to a month of daily recordings. The first headless implementation extends the [one-minute trade lookup](local-storage-evaluation.md#smallest-implementation-step) to store and retrieve both time bars and individual trades. Exercise the workflow from a small command-line client using one dated contract and one daily Databento MBO recording. Keep the v8 replay cache intact.

1. Request a range of M1 candles. Build the bars using the existing [exchange-time rules](time-bars.md#publication-and-clocks) and save them in an indexed binary file. Record the bar definition, verified source revision and coverage in SQLite.
2. Select one candle and explicitly request its trades. Prepare a separate indexed execution file for the same recording revision if needed. Return the minute in source order and compare its exchange-time aggregation with the candle at the same completed event.
3. Restart the process and request both ranges again. Locate each file through SQLite. Browsing the saved candles must work without opening the execution file. On unchanged cache hits, read zero bytes of the original recording's contents. Measure time to the first usable batch and the full result for each request, including the catalog lookup.

Compare both snapshots and streamed batches with the [in-memory session](time-bars.md#headless-queries). Include a quiet minute, a gap, an unfinished candle and a late trade. Check the affected candle before and after the late trade becomes visible.

For folder registration, use several synthetic daily files, including one with no declared end. Verify that registration reads metadata, decodes zero market events and creates no content hashes or derived files. Request one minute covered by a single file. Only that file should be verified and prepared. Confirm that registration leaves unknown coverage visible.

Disconnect a disposable source after caching candles. Reopen the candles and verify identical values, the original revision and a visible warning. Request uncached depth and check that TauTick identifies the missing recording while keeping the candles available.

For the automated runner, compare a multi-file MBO run with uninterrupted replay across a session boundary, a rollover and a known gap. Test with more input than the cache can hold. Measure peak memory, cache writes and elapsed time as the period grows, then validate the five-year workload on representative recordings.

Run the same strategy with some inputs already cached. Verify reuse and zero new market data entries by default. Repeat with caching enabled, first with space and then with a full cache protected by pins. Check that the run writes only when space permits, preserves the pins and produces identical signals and coverage in all cases.

Use disposable copies to check [binary cache integrity](#checking-the-binary-cache). Damage the header or change an index timestamp to exclude a matching block. Verify that opening the file detects either fault. Damage an unrelated block and confirm that the minute lookup skips it while **Check integrity** detects it.

Damage a block containing the requested minute. Request it from two charts and verify one repair, one shared notification and results matching a direct read. Repeat with a missing or changed original and verify that both callers receive an explicit failure without a retry.

Test two charts requesting the same uncached minute while a scan runs. Count one load for the two charts. Close the first before completion and verify that the second gets the same trades and coverage as a direct read. Repeat with both requests canceled and no other reader, then retry. Check memory use after unloading and verify that pinned ranges survive a restart under disk pressure.

Compare a VWAP lookup using loaded M1 bars with an uncached trade-based calculation. Verify that only the second warns in this fixture. Cancel during decoding and warmup in separate runs. Check that the chart still responds to input, measure the wait for cancellation and confirm that a retry sees no partial state.

The [shared history contract](local-history.md#share-reads-and-keep-a-range-offline) specifies the headless defaults, file-granularity pins, eviction order and automatic selection ties. The first rollover rule uses explicit trading dates. The [headless tests](shared-history-validation.md#headless-tests) cover Linux and Windows. Windows performance, physical drives and integration with strategy workloads need further checks.

With synthetic M1 bars and a compatible MBO recording, verify that a candle-only request reads zero MBO records. Request the M1 chart and heatmap together and verify one shared decode, the displayed source and the reason for choosing it. Override the candle source and confirm that a deliberate gap remains visible. Repeat after changing a source revision to check invalidation.

Later, measure how long it takes to restore depth within one day from the original recording. Compare book state with uninterrupted replay and test checkpoints with seekable chunks if rereading dominates. Verify the [VWAP scan and replay trace](nautilustrader-evaluation.md#proposed-follow-up-work-and-acceptance-checks) before relying on an accelerated scan.
