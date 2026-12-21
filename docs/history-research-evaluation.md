# Where Parquet and DuckDB help TauTick

[TAU-46](https://linear.app/mitjasiska/issue/TAU-46/evaluate-parquet-and-duckdb-for-tautick-history-replay-and-research) · 21 December 2026 · [Reproduce the study](../scripts/query-study/README.md) · [Storage decision](local-market-data.md#storage-decision)

**Keep the indexed reader for interactive history and replay.** DuckDB finished the multi-year synthetic search 2.66× faster on Linux and [2.23× faster on Windows](#native-windows-checks). The indexed reader delivered the first matches sooner on both systems. For repeated retrospective searches, try an optional Parquet export queried by DuckDB in a research worker. Keep the durable experiment record separate from both caches. A trader must be able to inspect a past result even after deleting every derived market file.

This is a research recommendation. The [isolated probe](../scripts/query-study/QueryStudy.csproj) changes no host, strategy, production dependency or cache format.

## Which option to use

| Workload | Recommendation | What could change it |
| --- | --- | --- |
| Open saved candles, switch detail, inspect trades | Keep SQLite and indexed Zstandard blocks. First measure reuse of a validated selection across related requests, with invalidation on source or catalog change. | A competing read path should improve the end-to-end tail with equivalent verification, partial candles, cancellation, repair and memory limits on both target systems. |
| Seek and evaluate stateful rules | Keep the event clock, sequential C# evaluator and original recordings. Treat SQL matches as research leads. | Require ordered equality at every trigger, including gaps, revisions and rollover, plus faster reconstruction of the required state. A fast file lookup alone cannot restore the book. |
| Ask many retrospective questions over the same archive | Pilot Parquet and DuckDB as a separate, optional export. Filter, project and aggregate before crossing into C#. | Measure on several real years, including the first export, refreshes, changes to coverage, spill and concurrent interactive reads. Adopt when cumulative savings exceed those costs on the trader's workload. |
| Compare saved runs | Start with C# aggregation over saved outcomes. Export immutable tables for exchange or more complex SQL joins. | Reconsider when joins, ad hoc grouping or result volume justify a native dependency. This comparison tests a simple top ten. |

### Three designs

1. **Indexed throughout.** The current [reader](local-history.md#range-and-cursor-contract) verifies original revisions and definitions, resolves an ordered contract selection in SQLite and reads checked indexes and overlapping blocks. It retains publication versions, coverage and clock data for earlier cursors. Keep the format and calculation versions in the file key, quarantine bad blocks and rebuild from the verified original. External consumers need a decoder or an export.
2. **Parquet primary.** The prototype replaces the queried series with Parquet while keeping SQLite and indexed clocks. It reads final candles or cursor-filtered executions with DuckDB. A file footer cannot identify the right recording or the last completed event. A complete replacement would need versioned minute contributions, pre-publication watermarks, pending notices across recordings and coverage clipped at the cursor. A Parquet-only clock would need its own measured seek index. The prototype explicitly refuses earlier candle snapshots. It does not implement a new importer, block integrity or autonomous repair.
3. **Hybrid.** Use the first path for every interaction and replay and the second for analytical scans. Idle timings are shared by construction. The contention run actually combines the two readers. A research export can omit both final bar files for a trade-only study. It consumes extra space, competes for memory and must be refreshed whenever its input or calculation changes. The export can be deleted without removing results or disabling the interactive reader.

Keep the provider decoder, catalog, clock lookup, codecs and SQL in adapters behind [IHistoryReader](../src/TauTick.MarketData/History.cs) and a separate retrospective search interface. Keep projection and strategy evaluation in headless code. Give charts prepared batches with coverage and provenance, and strategies events and an as-of reader bound to their cursor. Do not expose unrestricted SQL, file paths or final aggregates to the evaluator. An optional results adapter can return typed comparisons keyed by immutable run IDs.

## Linux measurements

Linux Release on the uncommitted study based on `65cda871ce8d709085a02d3bac8688cde6e1b7be`. Ubuntu 24.04.5 x64, kernel 6.8.0-147, six Broadwell virtual CPUs under KVM, 11.7 GiB RAM, no swap, ext4 on one nonrotating QEMU virtual disk. Physical storage and host caching are unknown. .NET SDK 10.0.116, runtime 10.0.16. [Locked dependencies](../scripts/query-study/packages.lock.json) include SQLite through Microsoft.Data.Sqlite 10.0.11, ZstdSharp.Port 0.8.8, Parquet.Net 6.1.0, DuckDB.NET.Data.Full 2.0.1 and Apache.Arrow 23.0.0. DuckDB reported v2.0.1.

The [26 private ESZ6 extracts](local-history.md#multi-day-history) cover 28 October through 26 November 2026, instrument 10252. The ordered revision digest matched the reference. The month cursor ends at record 4,494,423 of 26 November. The four absent days receive no invented coverage. The scale dataset, saved runs and boundary cases below are synthetic.

The [driver](../scripts/query-study/measure.py) starts a separate process for each workload and reader, then reverses reader order for the second pass. Timed reads disable tiered compilation. The clock starts before loading the request and opening the catalog or files. It includes in-call initialization, conversion, enumeration and reader disposal, excluding process launch, reporting and separate correctness checks. Restart means a new process against prepared files. No page-cache flush. Warm requests reopen files and reuse the DuckDB connection. One foreground worker, one additional worker for contention, one DuckDB thread per connection with a 512 MB engine memory setting. Runtime helper threads and native allocations can exceed those limits.

**Reading the tables.** All latencies are milliseconds. Restart shows median first converted batch / full request. Warm shows median first / median full / slowest full. Small samples support observed maxima, not population tail estimates. Peak is the largest process peak working set across runs, including runtime, managed and native buffers. Allocation is the median warm process-wide managed byte delta. Read is the corresponding Linux `rchar` delta including indexes, metadata and runtime reads. These last three columns use MiB. A low managed allocation count does not bound DuckDB's native memory. A streaming result still permits blocking sort or aggregation.

## Opening history and seeking

The [Parquet path](../scripts/query-study/ParquetHistory.cs) uses the same catalog, definition checks, original metadata and completed clocks as C#. It issues a 100 ns empty lookup beyond the corpus with the saved cursor. This loads the same recording prefix without opening indexed execution data. The measured gate includes reading the export manifest and comparing its ordered origins. It does not recompute the original content hashes on a normal cache hit. Both paths reject unexpected source reads and warnings in the benchmark. The gate's empty coverage cannot serve as coverage for the requested interval. Candle rows carry their own final coverage. This trade probe compares rows at a cursor and does not implement an independent trade coverage API.

The [existing performance study](local-history.md#cached-query-performance) found fixed catalog and clock work on narrow queries. Here the month returns 43,200 M1 slots in batches of 1,024. The switch opens that month before each timed 15-second view of 12:00–12:15 UTC on 28 October, 60 slots in batches of 16. The standalone detail case reads the same window. The minute returns 298 trades at noon in batches of 64. Both use the full month cursor. The seek uses only the first recording and returns the matching exchange minute through a completed event, also in batches of 64. It measures historical lookup, excluding evaluator warmup and depth reconstruction.

Two fresh processes per cell, ten warm samples for open and switch and fourteen for each other cell. The first switch in each process already benefits from opening the month. Opening time is excluded from that row.

| Workload | Reader | Restart first / full | Warm first / full / max | Peak | Allocated | Read |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Month M1 | Indexed | 1,266.7 / 1,394.0 | 147.0 / 238.3 / 294.1 | 88.5 | 62.1 | 15.1 |
| Month M1 | DuckDB | 1,569.3 / 1,610.9 | 197.2 / 228.1 / 252.3 | 150.3 | 42.2 | 12.5 |
| Switch to 15 s | Indexed | 192.9 / 197.3 | 141.1 / 141.3 / 196.5 | 89.9 | 35.4 | 12.0 |
| Switch to 15 s | DuckDB | 189.1 / 195.1 | 168.1 / 168.5 / 200.8 | 150.1 | 35.3 | 12.1 |
| 15 s alone | Indexed | 1,239.1 / 1,256.8 | 150.4 / 150.6 / 192.6 | 85.8 | 35.4 | 12.0 |
| 15 s alone | DuckDB | 1,481.5 / 1,492.2 | 191.4 / 191.7 / 219.7 | 142.3 | 35.3 | 12.1 |
| Minute trades | Indexed | 1,189.5 / 1,217.7 | 149.9 / 150.8 / 190.7 | 87.4 | 35.5 | 11.9 |
| Minute trades | DuckDB | 1,521.8 / 1,533.1 | 189.5 / 190.0 / 212.9 | 140.9 | 35.3 | 12.3 |
| Event seek | Indexed | 777.4 / 798.7 | 10.6 / 12.1 / 26.5 | 70.9 | 1.9 | 0.6 |
| Event seek | DuckDB | 1,066.8 / 1,079.5 | 31.9 / 32.9 / 43.2 | 127.6 | 1.8 | 0.9 |

The final Parquet M1 snapshot completed about 10 ms sooner warm, with a later first batch, a slower restart and 62 MiB more peak memory. That small full-result difference does not warrant a format change. DuckDB's median warm gate alone took 170 ms for M1, 152 ms for the switch, 178 ms for standalone detail, 166 ms for the minute and 14 ms for the single-file seek. Even precomputing the 15-second candles left the shared work in place. None of the month-cursor detail paths reached the [100 ms goal](local-history.md#cached-query-performance). The minute and seek use different selections and row counts. Their difference is not a controlled estimate of clock overhead.

### Short requests during a scan

A dedicated worker performs a complete synthetic search before signaling readiness and then searches continuously through the last foreground request. Each cell has one fresh process and eleven warm repeats. The first request starts after the scan worker has warmed up. Indexed runs both sides in C#, DuckDB uses two independent connections and hybrid serves the foreground from indexed files while DuckDB scans. The two workers share CPU, process memory and the virtual disk but read different files. Peak, allocations and I/O below include both workers. The last scan can finish after the final sample.

| Workload | Reader | Restart first / full | Warm first / full / max | Peak | Allocated | Read |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| 15 s | Indexed | 1,229.4 / 1,263.6 | 166.5 / 166.7 / 213.1 | 93.3 | 70.4 | 16.6 |
| 15 s | DuckDB | 1,530.2 / 1,539.7 | 183.2 / 183.4 / 220.2 | 193.9 | 35.3 | 21.0 |
| 15 s | Hybrid | 1,285.4 / 1,308.4 | 152.2 / 152.7 / 208.3 | 196.6 | 35.4 | 18.7 |
| Minute trades | Indexed | 1,221.6 / 1,248.6 | 160.1 / 160.7 / 207.7 | 94.9 | 69.3 | 16.4 |
| Minute trades | DuckDB | 1,620.5 / 1,631.0 | 206.4 / 206.7 / 257.1 | 194.1 | 35.3 | 22.0 |
| Minute trades | Hybrid | 1,326.4 / 1,347.5 | 157.6 / 158.6 / 208.6 | 195.0 | 35.5 | 18.7 |
| Event seek | Indexed | 733.6 / 753.7 | 8.7 / 10.1 / 14.2 | 79.0 | 4.2 | 0.9 |
| Event seek | DuckDB | 1,080.5 / 1,094.2 | 26.7 / 27.5 / 40.7 | 176.6 | 1.8 | 2.1 |
| Event seek | Hybrid | 835.0 / 859.0 | 12.9 / 14.8 / 21.2 | 177.5 | 1.9 | 1.2 |

The hybrid minute took 159 ms warm versus 161 ms with both paths indexed. Their observed maxima were nearly identical. Hybrid peak memory rose from 95 to 195 MiB. The native engine can keep substantial memory outside managed allocations. The worker completed two or three searches in each process, including warmup and drain. This small, fixed-order contention trial cannot establish a latency improvement, demonstrate behavior on a saturated disk or predict a rendered frame rate.

## Analytical scans

**Retrospective rule.** Use half-open five-minute UTC exchange intervals. Require complete, closed coverage, at least 100 contracts sold and a high–low range of at most four 0.25-point ticks. Count Ask aggressors as sellers, Bid as buyers, and track unknown size separately. Unknown prints affect the price range but supply no selling evidence. A quiet interval cannot pass. Group by concrete contract and slot, with one contract in each trial. A later correction can change the retrospective answer. Evaluating this result before its inputs were published would leak future information.

[The synthetic workload](../scripts/query-study/Analytics.cs) begins on 1 January 2023 and spans 36 consecutive 30-day partitions, 311,040 slots and 9,854,720 invented trades for SYN. Every 97th slot starting at zero lacks full coverage even when priced. Every 101st has no prints. All other slots have 32 prints with adjacent exchange times reversed. The fixture fixes coverage independently of prints. The C# reader checks production Zstandard indexes and blocks, decodes full prints and holds 8,640 buckets per partition. The partition boundary guarantees no later contribution in this fixture. On real data merge all contributing recordings before finalizing a slot. DuckDB reads only required columns, filters, groups, applies HAVING and orders in SQL. Only 8,708 matches cross the boundary in batches of 64. All ordered slots, seller and unknown quantities and price extrema agreed.

For the saved-run trial, 1,048,576 synthetic outcomes span 1,024 configurations. Exclude every thirteenth run starting at zero as incomplete. Rank by summed integer score descending and then configuration ID ascending. Return ten configuration IDs, totals and completed counts. The C# path reads [packed rows](../scripts/storage-study/Layouts.cs) in 4,096-row blocks and holds one accumulator per configuration. DuckDB groups and limits the Parquet result in SQL. All ten rows agreed. Scores are invented and have no financial meaning.

**Recorded check.** The same rule on the ESZ6 month returned 18 identical matches among 7,358 eligible slots. The indexed reader supplied the complete M5 mask to both scans. C# accumulated trades by slot across all 26 files. DuckDB used the same mask in SQL across the Parquet files. This is a correctness check, separate from the synthetic timings.

**Price limitation.** Both datasets use positive prices. The C# search accumulator uses zero for an unset low and starts the high at zero. It can misclassify intervals containing zero or negative prices. Initialize both extrema from the first observed trade and repeat the comparison before extending the search to such instruments.

Two fresh processes per cell, six warm searches and fourteen warm rankings per reader. Inputs were already prepared. These synthetic scans use a fixed recipe and coverage mask without catalog or original verification. Both SQL architectures use the same search and ranking path.

| Workload | Reader | Restart first / full | Warm first / full / max | Peak | Allocated | Read |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Search | Indexed | 332.6 / 5,357.6 | 147.7 / 4,959.8 / 5,513.2 | 63.7 | 1,286.7 | 169.7 |
| Search | DuckDB | 2,285.3 / 2,298.6 | 1,861.5 / 1,863.1 / 2,099.0 | 156.9 | 0.3 | 89.8 |
| Rank | C# packed | 67.9 / 75.4 | 11.5 / 11.6 / 12.5 | 45.7 | 0.2 | 32.0 |
| Rank | DuckDB | 227.1 / 239.4 | 61.1 / 61.4 / 73.1 | 100.4 | <0.1 | 0.7 |

DuckDB processed 5.29 million synthetic prints/s versus 1.99 million for C# at the median warm full time, a 2.66× advantage. It read fewer logical bytes and returned only matches. The ordered aggregate delayed the first 64 matches to 1.86 s versus 148 ms for C#. C# partitioning lets it yield early here. A real archive with late publications may require more work before that first batch. On ranking, C# processed 90.7 million input rows/s versus 17.1 million for SQL. The packed run file is a scan baseline, without the indexes or transaction costs of a durable results store.

The warm search saved about 3.10 s per repetition on this fixture. For a deployment, divide measured export and refresh cost by per-query savings **on the same data** to estimate how many reuses pay for a copy. The ESZ6 export below and this synthetic speedup cannot supply that estimate together. A research scan should reuse a verified export when present and respect the [default no-cache policy](local-market-data.md#disk-cache-during-automated-backtests) when absent.

Across all timed queries Linux charged 0 MiB of storage reads for the idle history suite, 41.1 MiB for contention and 11.6 MiB for analytics, with zero storage writes. Most reads hit cached pages. These are process counters over request windows, excluding preparation. They cannot establish cold-drive performance.

## Replay equivalence

[The evaluator](../scripts/query-study/Recorded.cs) resets at the beginning of the 28 October recording. This is a recording-day trade VWAP, with no claim about exchange sessions or prior warmup. For each trade-bearing completed event it adds every published price × quantity, retains cumulative quantity, and tests the last price against the updated average by cross multiplication. A move from above to at or below triggers once. Events without trades cannot trigger this rule. This deliberately narrow rule has no book, timer or quote dependencies.

On Linux the [audit](../scripts/query-study/Recorded.cs) compared all 16,089,384 trades in source order and all 43,200 M1 and 172,800 15-second intervals, including missing prices, closure and coverage. Prices and sizes, exchange and receive nanoseconds, record and sequence, aggressor, quality, publication positions and origins agreed. The Parquet conversion shares the production decoder and exports the reader's bars. This establishes round-trip fidelity. The [independent decoder checks](esz6-candle-verification.md) address a different question.

| Input to the same C# rule | Ordered triggers | Missed | Extra |
| --- | ---: | ---: | ---: |
| Sequential DBN through MarketDataSession | 661 | Reference | Reference |
| Indexed, batches of 1,024 | 661 | 0 | 0 |
| DuckDB over Parquet, ordered by source record | 661 | 0 | 0 |

The comparison requires exact ordered equality of event positions, last price, cumulative quantity and notional. The sequential session commits at event completion. Both scans carry an unfinished group across batches and evaluate it before applying the next group. SQL does no candidate pruning. This tests the [shared evaluator requirement](adr/0006-share-strategy-evaluation-between-scans-and-replay.md) for a single rule.

The first crossing after noon was in the **13:38 UTC minute, ESZ6, 28 October, closing record 2,874,924**. Replaying only the Parquet prefix through that close reproduced the complete trigger prefix from the reset boundary. The indexed lookup reopened the same recording and completed position. Both returned the same 683 visible prints in the minute. No later print contributed. These results cover a trade-only rule on one recording. They do not establish parity for order-book reconstruction, timers, manual actions or rollover.

The [synthetic regression](../scripts/query-study/Fixture.cs) put 16,385 tied trades one nanosecond before midnight in the next receive-day file. The last two span a 16,384-row Parquet group boundary and share a later close. Neither appears at either unclosed record. A no-trade event closes the previous minute before the late publications. The final correction belongs to the second file at record 16,387. The last price is 99.000016385. A covered quiet minute has volume zero and a missing minute has no volume. The indexed reader exposes prior bar versions. The Parquet reader rejects every tested earlier bar cursor and agrees on visible trades and final candles. The hybrid inherits indexed replay behavior.

## Portable experiment identity

The [production portable reference contract](research-references.md) implements the dataset and exact-event portion below with a separate durable observation store. Experiment revisions and runs remain proposed.

The current [selection digest](../src/TauTick.Adapters.Databento/History/LocalMarketData.cs#L113) hashes JSON containing symbol, instrument and ordered origins. Each [origin](../src/TauTick.MarketData/History.cs) contains path and revision. Preserve this local stale-cursor check. Use a separate portable identity when saving research.

1. **Dataset v1.** Hash a canonical, length-delimited manifest with a type and version, provider, dataset, schema, timestamp units and meaning, normalization and coverage policy versions, concrete contract, venue, instrument and definition evidence. Include the ordered list of compressed source SHA-256 values, source ordinals, selected intervals, confirmed coverage and gaps. Fix field order, integer encoding and ordering of ranges. Store machine paths, verification times and cache keys separately as replaceable locators. A cursor is the dataset ID, segment ordinal and completed local record. Retain the exchange and receive clocks for inspection. Neither clock uniquely orders events.
2. **Experiment revision v1.** Bind that ID and exact interval, playback start, reset and warmup boundaries, session and calendar rules, virtual clock and tie policy, ordered actions with their positions and revisions, effective settings and code/build identities. Hash the canonical specification. Retain earlier revisions. A separate configuration digest allows comparisons without losing the common interval and actions.
3. **Run v1.** Assign each attempt an immutable ID referencing the experiment revision and configuration. Store preflight, overrides, skips, readiness, missing ranges, cancellation, traces, no-signal results, triggers and any later fills separately from market caches. Give each trace event its original cursor. Keep durable outcomes and their schema versions when rebuilding analytical indexes. See [saved experiment requirements](recorded-session-research.md#what-a-saved-experiment-must-retain).

**Demonstration.** The fixture exercises a fixed-schema subset with a versioned ASCII header and ordered uppercase hashes, a saved rule, volume and exact event. It copied and renamed both invented DBNs from ext4 to tmpfs, rehashed them, registered them in a new catalog and rebuilt the cache. The path-sensitive digest changed. The portable identity and reopened volume matched. Flipping one byte of the non-final copy failed revision resolution. Removing a required copy yielded offline status while the saved JSON remained readable. This was a change of filesystem, not a physical disk benchmark. A real resolver should present the unavailable revision, allow results-only viewing and require verified bytes for a reproducible rerun. Never silently substitute the newest matching symbol.

## Preparation, deployment and migration

**One fresh preparation per stage.** Registration took 574 ms. Measured elapsed seconds include validation through file publication, followed by reading the result. The first two stages used the production CLI with default runtime settings. The incremental export starts with the verified indexed cache. Some builds, synthetic trials and tests shared the VM during initial cache preparation. These are one-off costs, with no forced media flush for the Parquet writer.

| Stage | Prepared | First output | Full | Original GB read | Peak MiB |
| --- | ---: | ---: | ---: | ---: | ---: |
| Clocks and M1, 1,024 intervals per batch | 636.45 | 636.72 | 636.99 | 16.20 | 114.0 |
| Add executions, 16,384 trades per batch | 232.86 | 233.10 | 252.68 | 8.10 | 133.5 |
| Export final candles and all executions | — | 15.19 | 50.38 | — | 344.2 |

Export first output means the first trade file closed, after writing both bar snapshots. The process read 749 MiB logically and wrote 331 MiB to storage. It allocated 6,491 MiB of managed memory cumulatively. It collects the bar grids and buffers a recording's trades before encoding, so its peak can grow with the largest recording. A production writer should feed bounded row groups. No timing here estimates a direct DBN-to-Parquet importer.

| Month component | File lengths, decimal MB |
| --- | ---: |
| Shared event clocks and SQLite | 6,046.29 + 4.63 |
| Indexed M1 versions and executions | 223.41 + 363.87 |
| Parquet final M1, final 15 s, executions and manifest | 0.64 + 2.27 + 344.02 + 0.007 |

The indexed layout occupies 6.638 GB. Keeping every export alongside it costs 6.985 GB. Removing both indexed series would leave about 6.398 GB by addition, while losing earlier candle versions. This projection retains the existing catalog size. The [earlier study](local-storage-evaluation.md#storage-eviction-and-the-ssd-budget) compared **uncompressed** binary executions. Here Parquet saves only 5.5% of the compressed execution bytes. Budget staging space and backups separately.

**Synthetic generation.** The 36 partitions occupied 177.78 MB indexed including digest files and 328.70 MB Parquet. The run tables occupied 33.56 MB packed and 1.78 MB Parquet. Generating both series and runs took 9.98 s and 91.3 MiB peak for C#, 12.51 s and 299.1 MiB peak for Parquet in one paired run during preparation. A second generation produced byte-identical files. These repetitive synthetic rows have different compression characteristics from ESZ6.

**Packaging.** Framework-dependent Release publish produced x64 outputs of 101.92 MB for Linux and 67.94 MB for Windows, including debug symbols. The DuckDB native files alone accounted for 96.53 and 61.96 MB respectively. The Linux executable passed the synthetic fixture and paired result checks. A separate native Windows run used the same study sources and locked dependencies.

### Native Windows checks

The [deployment check](../scripts/query-study/README.md#deployment-checks) ran on Windows 11 Pro x64 build 26300, Ryzen 7 2700X (8 cores, 16 logical processors), 31.95 GiB usable RAM and a 500 GB Samsung 970 EVO Plus NVMe drive with NTFS. Locked restore and framework-dependent `win-x64` Release publish succeeded with .NET SDK 10.0.302, runtime 10.0.10 and DuckDB v2.0.1. The published executable passed the synthetic midnight, visibility, coverage, relocation, rebuild, changed-input and offline checks in 3.31 s at 129.5 MiB peak. Relocation used another directory on the same volume.

The two readers returned the same 8,708 matches from 9,854,720 synthetic trades and the same ten ranks from 1,048,576 runs. Generation took 6.10 s indexed and 5.15 s Parquet, peaking at 73.4 and 306.3 MiB. File lengths matched Linux. The analytical comparison used two fresh processes per cell with reversed reader order on the second pass, six warm searches and fourteen warm rankings per reader, one worker, tiered compilation disabled and no page-cache flush.

| Workload | Reader | Restart first / full ms | Warm first / full / max ms | Peak MiB | Allocated MiB | Million input rows/s warm |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Search | Indexed | 162.13 / 2,768.88 | 71.74 / 2,658.56 / 3,066.95 | 43.27 | 1,286.90 | 3.71 |
| Search | DuckDB | 1,260.39 / 1,270.81 | 1,190.32 / 1,191.47 / 1,274.69 | 109.35 | 0.34 | 8.27 |
| Rank | C# packed | 34.15 / 39.07 | 10.11 / 10.11 / 12.57 | 33.74 | 0.20 | 103.7 |
| Rank | DuckDB | 136.68 / 143.92 | 37.44 / 37.70 / 44.32 | 60.09 | <0.01 | 27.8 |

Windows whole-process logical reads for four searches totaled 678.2 MiB indexed and 1,075–1,164 MiB DuckDB per process. Eight rankings read 256.0 and 5.85 MiB respectively. These counters include startup and use a different measurement window from Linux. They cannot establish physical disk traffic.

**Synthetic seek under load.** The same two-file midnight fixture returned 16,386 visible prints at record 16,387 on every path. Each cell used one fresh process and three warm repeats. The busy cases ran the multi-year search concurrently.

| Foreground | Background | Warm full median / max ms | Peak MiB |
| --- | --- | ---: | ---: |
| Indexed | Idle | 15.89 / 17.54 | 54.89 |
| DuckDB | Idle | 28.73 / 29.94 | 82.99 |
| Indexed | Indexed | 16.12 / 17.60 | 55.39 |
| DuckDB | DuckDB | 28.22 / 29.29 | 132.11 |
| Indexed | DuckDB | 15.28 / 17.00 | 121.46 |

Both platforms favored DuckDB for full searches and C# for ranking. Compare readers within each host because the machines, storage and runtimes differ. The Windows seek used invented data. Recorded ESZ6 month performance and replay equivalence were checked only on Linux. Cold-disk reads and relocation between physical drives remain unverified.

### Migration

First add portable identities and a durable outcome store behind the headless APIs. Backfill by resolving and verifying local revisions. Preserve unresolved references. Next export only demanded immutable segments under a key including the dataset, projection schema and calculation version. Write to staging, validate count, schema, checksum and ordered results, then publish a manifest atomically. Pin one generation per reader. Replace changed segments and invalidate dependent aggregates across midnight. Keep old generations until readers release them. Quarantine corrupt exports and regenerate from the verified revision. If originals are offline, label stale evidence and reject fresh verification. Reserve space for simultaneous generations and enforce the [cache budget](adr/0009-share-market-data-and-pin-selected-ranges.md).

Keep exchange schemas explicit, with named columns, units, side codes, null semantics, quality flags and versioned manifests. The study's positional columns are private implementation details. Pin writer, binding, Arrow and native engine versions as a tested set. Test old fixtures and both operating systems on upgrade, including runtime discovery, memory pressure, interrupted writes, open-file replacement and spill cleanup. Retain an indexed-only fallback and disable optional exports without deleting experiment history. No dual write is needed on the interactive path.
