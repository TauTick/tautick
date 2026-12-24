# A year of candles and a month of executions in C#

[TAU-41](https://linear.app/mitjasiska/issue/TAU-41/evaluate-local-storage-for-a-year-of-candles-and-a-month-of-trade) · Headless Linux research, 20 December 2026 · [Loading proposal](local-market-data.md) · [Reproduce the study](#reproduction)

The [follow-up comparison](history-research-evaluation.md) includes the merged indexed reader, catalog and clock verification, and DuckDB queries that return only matching intervals or ranked configurations. The timings below measure the earlier layouts and conversion of complete rows.

## What to build first

**Decision.** The [local market data library](local-market-data.md#storage-decision) will use C# and standard .NET file I/O to read and write indexed binary files for candles and trade ticks. SQLite will hold the catalog. Keep the original Databento recordings untouched.

**Candles.** Use a versioned, fixed-width file per source segment and timeframe, read into C# value types with `FileStream.ReadExactly`. Open M15 directly when that's what the provider supplies. On the synthetic year, the [verified reopen](#opening-each-year-from-its-source) took 66 ms for M15 or 324 ms for M1, including hashing. Storing the M1 year cost 22 MB more than Parquet. Keep the existing JSON cache for its replay boundaries. A historical projection alone cannot replace it.

**Executions.** Start with one source-ordered binary file per verified recording and contract. Index each block by its minimum and maximum exchange nanosecond. On a hit, read just overlapping blocks, filter by both exchange interval and completed cursor, then retain only the requested rows. On an interactive miss against these compressed daily files, default to caching the entire day's executions when space permits. [Automated backtests](local-market-data.md#disk-cache-during-automated-backtests) reuse compatible files and stream uncached inputs. Traders can opt into cache writes for a run.

**SQLite catalog.** Track file locations, source revisions, coverage, gaps and cache metadata in one place. This lets the library update which ranges are available without rewriting market data. The [SQLite benchmark](#readers-and-costs-of-ownership) stored each bar or execution as a database row. In the chosen design, SQLite locates files and C# reads market data directly from them. Catalog lookup and update costs remain unmeasured.

**Deferred options.** Apache Parquet with Parquet.Net reduced this month's disk use by 69% compared with binary. Revisit it for compressed historical storage or data exchange. Defer DuckDB for analytical queries and Apache Arrow for columnar processing until a concrete workload justifies the extra dependencies.

**Verify on first load and reuse the catalog across restarts.** Reading the 298 trades at noon took 0.80 ms warm from binary. Hashing the original took a median 1,301 ms for that day and 53.9 seconds for all 26 files. The [regular chart loader](local-history.md#regular-chart-overviews) now reuses a verified revision when metadata for the selected original matches. Under the [agreed design](local-market-data.md#when-to-verify-a-recording), folder registration only catalogs metadata. The first request that needs a recording triggers its verification. An ordinary open or workspace restore checks file metadata and reuses compatible cached data for the recorded revision. Rehash affected originals on a change, on an explicit integrity check or when a rerun requires fresh verification.

## What was compared

The [isolated .NET probe](../scripts/storage-study/StorageStudy.csproj) used TauTick at `540e2a1d9b9faa37f7b197f16f04fddb36f7f43e`. No application project references it. This is a cache experiment. It excludes the chart, order book, strategy, contract rollover and live updates.

| Input | Rows and meaning |
| --- | --- |
| Synthetic M15 and M1 | Two independent, deterministic, provider-style receive-time sources for SYN-YEAR, 2025 UTC. 35,040 and 525,600 slots, including explicit gaps and quiet slots. Dense calendar year for scale, with no futures calendar or inferred executions. Each process opened only the requested series. |
| Recorded bars | October 28 ESZ6, exchange time. All 1,440 M1 slots and 720 of 5,760 15-second slots from 11:00 through 14:00 UTC exclusive. The [production importer](../src/TauTick.Adapters.Databento/RecordedDayCache.cs) built v8 from the DBN. The timed JSON baseline deserialized the whole entry and projected or sliced it. Other readers used saved projections. JSON contains no individual executions or independent M15 source. |
| Recorded trades | All 26 locally available GLBX.MDP3 daily extracts, October 28 to November 26, 2026. ESZ6, instrument 10252. 8,095,954,798 compressed bytes, 515,744,355 input records, 444,283,928 completed events, 16,089,384 individual executions, 42,833,008 contracts. Largest day 1,275,775 prints. The four absent dates contribute no inferred coverage. |

### Equivalence gate

The [extractor](../scripts/storage-study/Inputs.cs) hashed compressed bytes, decoded with `DatabentoMboReader`, and checked a second digest on the decode stream. It buffered prints up to each closing record, ignored fill attribution and rejected unfinished events. October 28 matched the [published hash](esz6-candle-verification.md), 14,955,606 records, 520,118 executions, 1,535,372 contracts and first print at 9,416 published at 9,422. The SHA-256 of the 26 lowercase source hashes, in date order with an LF after each, was `59954b91f7a4eafd5384848a718ad22e182ab897ff058ba636a0b409d99a61b9`.

All four readers passed [ordered, field-by-field comparison](../scripts/storage-study/Trial.cs) against the direct rows for the entire month, the six windows, three first-event cursors and all requested bars. Each segment carries file identity and SHA-256, symbol, instrument, definition and version, width, UTC origin, final cursor, coverage and count. The check compared that metadata too. Recorded bars use the production day and M1 projection as the oracle. A separate aggregation from the direct trades sorted by exchange nanosecond and record also matched OHLCV and quiet slots on both complete day grids. Readers share a decoder, so this tests storage fidelity. The [independent decoder check](esz6-candle-verification.md#linux-comparison-on-two-recording-dates) is separate evidence.

- Each 70-byte trade retains the one-based record, exchange and receive nanoseconds, sequence, quality flags, exact billionth-unit price, integer quantity, aggressor including unknown, and the same position fields for the event close. File positions restart per source. Blocks may split an event. A batch boundary gives no permission to publish it.
- A 57-byte bar carries UTC start, exact OHLC, volume, correction record and coverage, closure and price-presence bits. Absent prices have no numeric meaning. Known quiet volume is zero, unavailable volume uses a separate encoding. The final coverage union and finished bars are historical only. An earlier cursor needs coverage and corrections known **then**, including events without trades. See the [time-bar contract](time-bars.md#publication-and-clocks).
- The [synthetic regression](../scripts/storage-study/Edges.cs) used a real headless session. A tie of 16,385 executions one nanosecond before the edge crosses both batch and row-group boundaries. Receipt falls after the edge. Two prints share a later closing record. A print exactly on the edge starts the next minute, a late print corrects the first, and a final unfinished event stays invisible. Covered quiet and missing minutes remain distinct. All four rejected a changed source byte, an instrument mismatch and a receive/exchange basis mismatch. The receive-time series is a separate fixture, never a rollup of exchange bars.

### Readers and costs of ownership

All timed paths include conversion into the same usable C# structs. [Reader and writer source](../scripts/storage-study/Layouts.cs) · [Locked dependencies](../scripts/storage-study/packages.lock.json).

| Candidate | Physical read and maintenance implications |
| --- | --- |
| Indexed binary | Packed little-endian structs and 16 bytes of extrema per 4,096 rows. Seek by block number and read into a reusable span. No extra library. The prototype assumes trusted files and host layout. Shipping it requires an explicit wire format, version and length checks, corruption detection and rebuild tests. |
| Indexed SQLite | Microsoft.Data.Sqlite 10.0.11, one database per segment. Integer primary key on bar start or trade record, secondary trade time index. [Prepared inserts in one transaction](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/bulk-insert), then build the index. Range reads order by record. Typed `GetInt64` per field, pooling off. The [native bundle](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/custom-versions) adds 1.47 MB Linux x64 or 1.98 MB Windows x64. These measurements cover row storage only. |
| Parquet.Net | [6.1.0](https://www.nuget.org/packages/Parquet.Net/6.1.0), managed writer for both Parquet paths, ZstdSharp.Port 0.8.8 Fastest, 16,384 rows per group, integer columns in input order. Skip disjoint groups using footer extrema. Decode selected groups into typed arrays. Standard format, extra codecs and footer overhead, no new native engine. |
| DuckDB.NET with Arrow | Data.Full 2.0.1 and Apache.Arrow 23.0.0 on those exact files. One connection per worker, one query thread, one file at a time. [Order-preserving](https://duckdb.org/docs/2.0/sql/dialect/order_preservation.html) projection and filter. Set [UseStreamingMode](https://duckdb.net/docs/arrow.html), read `ExecuteArrowStream`, convert arrays and dispose every batch. The query engine adds SQL flexibility and a native binary of 96.53 MB Linux x64 or 61.96 MB Windows x64 before managed DLLs. |

Native sizes are unpacked files from this restore. Windows binaries were inspected only. The [earlier storage study, section 7.3](https://github.com/mitjasiska/trading-platform-research/blob/98e5fa60d5c3e75c625420295596b7b6f6c9071c/research/nautilus-trader/architecture.md#73-streaming-and-large-file-caveats) motivated checking the actual stream path and process memory. A batch API alone gives no bound on retained allocations.

## Read measurements

Ubuntu 24.04.5 x86-64, kernel 6.8.0-147, KVM Broadwell, six virtual CPUs, 11.7 GiB RAM, no swap. SDK 10.0.116, runtime 10.0.16, Release. Originals, scratch and cache on the same ext4 `/dev/sda1`, QEMU disk reporting nonrotating. Physical medium and host cache unknown. No controlled SATA HDD, SATA SSD, NVMe, separate-drive or Windows runs. No native UI measurements.

The driver varied workload and candidate order across three rounds. Each round hashed the original inputs once for all readers, then started a fresh process per candidate and workload against that accepted manifest. The test corpus stayed fixed. The timer starts at the read call, includes cache metadata, file and connection open, in-call first-use costs, conversion, consumption and reader cleanup, and excludes process launch, loading the expected manifest, full correctness comparison and final GC. First means the first nonempty converted batch, at most 4,096 rows. Full includes owning the returned rows except for scans. A count and timestamp sum guard the timed results.

For restart reads, the driver flushed and [requested eviction](https://www.man7.org/linux/man-pages/man2/posix_fadvise.2.html) of just the derived files. It checked guest page residency with [mincore](https://www.man7.org/linux/man-pages/man2/mincore.2.html). Warm repeats reopen files in the same process, reusing DuckDB's connection. The OS may retain only the pages touched. Source verification has separate timings with uncontrolled original-file residency. These are elapsed times on a shared VM. Each reader used one logical worker. The contention test added a second worker. The runtime could use helper threads.

### Candles

Times in milliseconds are **median / slowest** of three restarts or 21 warm reads (seven per process). The last column gives median process peak / resident after unload in MiB across three processes, including native allocations and runtime. Peak covers all repeats. After the call returned, the probe closed connections and requested full GC. RSS can include reusable heap pages.

| Request | Reader | Restart first | Restart full | Warm first | Warm full | MiB peak / after |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| M15 year | Binary | 11.9 / 19.6 | 19.3 / 28.8 | 0.44 / 1.18 | 2.88 / 4.69 | 46 / 43 |
| M15 year | SQLite | 104.5 / 134.5 | 223.2 / 271.9 | 11.48 / 21.69 | 100.88 / 182.52 | 54 / 50 |
| M15 year | Parquet.Net | 293.4 / 374.1 | 313.0 / 406.6 | 11.94 / 21.22 | 28.69 / 46.65 | 58 / 57 |
| M15 year | DuckDB | 204.3 / 253.6 | 252.3 / 301.0 | 14.69 / 21.30 | 51.36 / 67.09 | 106 / 91 |
| M1 year | Binary | 14.0 / 19.0 | 102.0 / 134.0 | 0.78 / 2.26 | 49.89 / 91.97 | 133 / 103 |
| M1 year | SQLite | 122.1 / 134.2 | 1638.1 / 1766.6 | 10.41 / 17.62 | 1289.93 / 1705.04 | 170 / 137 |
| M1 year | Parquet.Net | 311.3 / 317.2 | 688.5 / 777.9 | 10.53 / 25.16 | 251.32 / 396.37 | 184 / 122 |
| M1 year | DuckDB | 240.0 / 301.2 | 665.6 / 755.2 | 50.91 / 90.01 | 261.54 / 338.29 | 195 / 106 |
| M1 day | Binary | 13.8 / 19.1 | 13.9 / 19.2 | 0.44 / 0.94 | 0.45 / 0.99 | 43 / 43 |
| M1 day | SQLite | 93.2 / 106.9 | 96.6 / 110.3 | 4.91 / 5.65 | 4.98 / 5.74 | 48 / 48 |
| M1 day | Parquet.Net | 260.5 / 287.9 | 261.0 / 288.6 | 7.64 / 23.97 | 7.88 / 24.23 | 52 / 52 |
| M1 day | DuckDB | 190.5 / 243.9 | 193.8 / 247.4 | 6.13 / 8.17 | 6.34 / 8.41 | 94 / 91 |
| M1 day | JSON v8 | 240.7 / 289.0 | 240.8 / 289.1 | 127.60 / 225.45 | 127.63 / 225.50 | 62 / 61 |
| 15 s × 3 h | Binary | 11.8 / 15.8 | 11.9 / 15.9 | 1.03 / 7.21 | 1.04 / 7.25 | 43 / 43 |
| 15 s × 3 h | SQLite | 93.3 / 99.6 | 97.3 / 104.4 | 2.84 / 3.41 | 2.93 / 3.55 | 47 / 47 |
| 15 s × 3 h | Parquet.Net | 298.2 / 329.2 | 298.9 / 330.2 | 9.53 / 12.13 | 10.35 / 16.11 | 55 / 52 |
| 15 s × 3 h | DuckDB | 188.1 / 255.7 | 191.6 / 259.9 | 6.82 / 8.09 | 6.99 / 8.31 | 94 / 91 |
| 15 s × 3 h | JSON v8 | 239.8 / 265.0 | 239.8 / 265.0 | 107.38 / 165.97 | 107.40 / 166.01 | 59 / 59 |

Binary delivered 10.54 million M1 slots/s warm. Parquet.Net, DuckDB and SQLite delivered 2.09, 2.01 and 0.41 million/s respectively. For the shorter selections, JSON also loads replay metadata and M1 projection work that a saved, directly readable series avoids.

### Trade windows

October 28, exchange time `[start,end)` at the final completed record. Each cell gives warm full latency in ms, **median / slowest** of 21. The probe rotated the six requests within each warm series.

| Start UTC | Minutes | Trades | Binary | SQLite | Parquet.Net | DuckDB |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 01:00 | 1 | 576 | 0.37 / 0.77 | 3.99 / 7.12 | 20.68 / 40.79 | 15.45 / 18.31 |
| 01:00 | 15 | 2616 | 0.72 / 2.18 | 15.08 / 22.80 | 22.97 / 43.29 | 18.05 / 34.33 |
| 12:00 | 1 | 298 | 0.80 / 1.87 | 2.29 / 3.46 | 17.43 / 29.05 | 14.10 / 17.04 |
| 12:00 | 15 | 2977 | 1.32 / 2.73 | 17.58 / 32.51 | 32.85 / 43.98 | 22.26 / 40.66 |
| 23:00 | 1 | 158 | 0.41 / 0.86 | 1.74 / 2.75 | 16.07 / 21.88 | 13.71 / 18.36 |
| 23:00 | 15 | 1450 | 0.41 / 1.81 | 8.51 / 12.39 | 16.70 / 25.56 | 16.05 / 24.43 |

The 01:00 minute opened each new process. Median first batch / full ms were 12.7 / 12.8 binary, 94.3 / 98.8 SQLite, 320.1 / 325.6 Parquet.Net and 210.9 / 214.7 DuckDB. Peak / after MiB for all windows were 45 / 43, 51 / 49, 61 / 61 and 106 / 94 respectively. The other five first-pass requests may share pages. [TAU-40’s 29 ms](nautilustrader-evaluation.md#what-one-recorded-day-showed) covered five minutes, a different schema, group size, writer and DuckDB version.

### A month in memory or in batches

All runs consumed all 16,089,384 rows. Load kept owned arrays alive through the end. Scan summed timestamps and released each borrowed span. It retained no monthly collection. Each reader opened one file at a time in source order. Application batches were at most 4,096 rows. Parquet.Net decoded one 16,384-row group at a time and DuckDB used its streaming mode. These bounds describe the consumer. They exclude internal library state, so process measurements matter.

Times are **median / slowest** of three fresh processes, with one warm repeat in each. First batch is in ms, full month in seconds. Throughput is millions of rows per second at the median warm time. Memory is median process peak / resident after unload in MiB across the pair of reads.

| Mode | Reader | Restart first ms | Restart full s | Warm first ms | Warm full s | M rows/s | MiB peak / after |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Scan | Binary | 13.4 / 13.8 | 2.83 / 3.92 | 0.9 / 0.9 | 0.34 / 0.36 | 47.29 | 48 / 46 |
| Scan | SQLite | 126.9 / 160.0 | 58.84 / 66.66 | 16.9 / 18.3 | 57.72 / 57.98 | 0.28 | 59 / 56 |
| Scan | Parquet.Net | 325.5 / 351.6 | 9.57 / 12.57 | 12.2 / 15.0 | 8.70 / 8.89 | 1.85 | 71 / 71 |
| Scan | DuckDB | 355.0 / 484.0 | 11.37 / 11.89 | 50.7 / 64.1 | 10.62 / 11.00 | 1.52 | 169 / 94 |
| Load | Binary | 14.8 / 15.7 | 3.57 / 4.77 | 1.3 / 1.6 | 1.05 / 1.30 | 15.27 | 1366 / 1335 |
| Load | SQLite | 108.2 / 169.9 | 61.31 / 64.77 | 15.8 / 16.8 | 56.52 / 58.62 | 0.28 | 1340 / 1309 |
| Load | Parquet.Net | 336.9 / 421.1 | 12.40 / 12.62 | 8.5 / 15.5 | 8.53 / 10.81 | 1.89 | 2718 / 2488 |
| Load | DuckDB | 288.6 / 408.6 | 12.91 / 14.05 | 45.4 / 50.4 | 11.55 / 11.62 | 1.39 | 1566 / 1484 |

The payload itself is 1,126,256,880 bytes. After the two full loads, median live managed memory reported by `GC.GetTotalMemory(true)` was 0.23 MiB binary, 0.26 MiB SQLite, 1.28 MiB Parquet.Net and 0.28 MiB DuckDB. Process RSS stayed much higher. The peak covers two successive loads with no forced collection between them. The measurement cannot attribute the difference to a leak or predict what the OS will reclaim later. Prefer a bounded scan even when a whole month technically fits.

All retained restart samples had zero resident pages for the derived data and metadata before opening. One interrupted SQLite load pair had 47 of 350,372 pages resident and ended before its second measurement. It was excluded. The remaining loads resumed after a new source verification and the complete replacement pair started with zero resident pages. Candidate and workload order varied across the study, although the six-window and contention sets each kept a fixed reader order.

### Looking up a minute during a scan

The driver preloaded each candidate's files into the guest page cache. A second worker warmed the 12:00 lookup and repeated it from the first scan batch onward, waiting 10 ms after each lookup. Only requests completed during the scan counted. Each query owns all 298 rows. The number of observations depends on scan and lookup speed.

| Reader | Idle median ms | Overlapping queries | Busy median ms | Busy p95 ms | Slowest ms | Scan median / max s | MiB peak / after |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Binary | 0.80 | 124 | 1.02 | 3.87 | 12.03 | 0.49 / 0.52 | 48 / 45 |
| SQLite | 2.29 | 13,209 | 3.30 | 5.19 | 38.48 | 60.70 / 62.12 | 63 / 60 |
| Parquet.Net | 17.43 | 1,120 | 14.39 | 22.99 | 58.95 | 9.44 / 10.10 | 90 / 79 |
| DuckDB | 14.10 | 1,335 | 15.54 | 21.75 | 36.79 | 12.09 / 12.12 | 182 / 101 |

The binary median stayed close to 1 ms but its slowest lookup reached 12 ms. These are three prewarmed scans with pooled, nearest-rank lookup percentiles. Idle values come from the shorter six-window test. More repetitions can change JIT and cache behavior. The lower Parquet.Net median under load is insufficient evidence of a speedup. This does not measure a second disk queue, eviction under pressure or an interactive frame deadline.

## Verification and preparation

A fresh process used the production SHA-256 identification path. The synthetic sources are normalized binary bar rows, so this measures rechecking those exact inputs. The recording check reads the compressed original. All candidates shared the same accepted input revisions per round.

| Original | Hash median / max ms | Samples |
| --- | ---: | ---: |
| Synthetic M15 year | 51 / 89 | 3 |
| Synthetic M1 year | 244 / 261 | 3 |
| October 28 DBN, 228.18 MB | 1,301 / 1,790 | 3 |
| All 26 DBNs, 8.10 GB | 53,919 / 56,598 | 4 |

**What the timings mean for the proposal.** The verified restarts below include full hashing. The [reader timings](#read-measurements) start with an accepted revision. Neither measures an end-to-end catalog reopen. A metadata match can miss edits that preserve file identity, size and timestamps. The [changed-byte test](#equivalence-gate) rejected a different digest once computed. It did not test detection by metadata alone.

### Building a cache

In three separate warm-source trials, the trade-only October 28 path took **6.92 / 7.31 s** (median / max) to produce the verified day's prints. Initial hashing took 1.19 / 1.20 s and decoding with the second hash, collecting executions and merging coverage took 5.73 / 6.11 s. Peak RSS was 118 MiB at the median. No index file had been written yet. The probe then staged the direct rows for comparison in 176 / 184 ms. Each writer reread that staging file in a median 38–57 ms. A fused importer could skip staging. Its performance remains unmeasured.

For comparison, three calls in fresh processes to production `RecordedDayCache.OpenRecordingAsync` with that original resident took **8.49 / 8.51 s** on a miss and **1.60 / 1.81 s** on a verified hit. They include hashing and produce a 15-second grid with replay boundaries. The shorter projection timings above exclude hashing.

**Preparation from identical rows in memory**, median / max ms across three new processes per cell. Includes encoding, index creation, file close, rename and metadata. SQLite uses its default transaction durability. Ordinary file close does not time a forced media flush. The original source and the shared staging step are outside these times.

| Input | Binary | SQLite | Parquet.Net writer for both readers |
| --- | ---: | ---: | ---: |
| M15 year | 24 / 25 | 436 / 436 | 387 / 393 |
| M1 year | 86 / 89 | 3,226 / 3,361 | 841 / 869 |
| M1 day | 16 / 23 | 136 / 155 | 324 / 348 |
| 15-second day | 16 / 16 | 188 / 198 | 335 / 343 |
| October 28 executions | 77 / 118 | 4,801 / 4,824 | 1,253 / 1,327 |

For the month, three independent extractors processed up to three files concurrently. Across those 26 jobs, initial verification summed to 65.71 worker-seconds, extraction to 257.95 and staging to 7.44. The largest single extractor peaked at 274 MiB. Jobs overlapped, so these sums overstate elapsed month time. Each writer then processed the 26 staged days sequentially in one process. Summed write times were 2.03 s binary, 150.04 s SQLite and 14.98 s Parquet, with peak RSS of 418, 320 and 417 MiB respectively. Reading the staged arrays added 1.29, 1.78 and 1.65 s. These are one-off preparation observations. Some correctness checks overlapped SQLite preparation. Use the isolated repeats above for latency comparisons.

### Opening each year from its source

Each trial directory contained only the requested synthetic source and its manifest. Each first load hashed the source, populated an empty cache and returned all bars in owned arrays. A new process then rehashed the source and read the saved result after eviction of the derived files. These are measured totals in ms, **median / slowest** across three pairs per cell. They exclude process launch and include reading the new file back even though a future importer could transfer already prepared values. DuckDB used the same Parquet.Net writer. The source rows were already normalized, so a provider-specific CSV parse would cost extra.

| Reader | M15 first load | M15 verified restart | M1 first load | M1 verified restart |
| --- | ---: | ---: | ---: | ---: |
| Binary | 99 / 120 | 66 / 93 | 348 / 397 | 324 / 340 |
| SQLite | 658 / 685 | 279 / 320 | 4,775 / 4,945 | 1,663 / 1,897 |
| Parquet.Net | 639 / 660 | 350 / 362 | 1,563 / 1,867 | 780 / 978 |
| DuckDB | 656 / 774 | 319 / 342 | 2,092 / 2,190 | 1,106 / 1,112 |

## Storage, eviction and the SSD budget

Actual ext4 allocations in **decimal MB**, including one small metadata file per segment, the binary block indexes, SQLite B-trees or Parquet footers. The two Parquet readers share one copy. A year is one file per series in this test. The shorter series use day files. Both trade and bar sources remain separate from the cache.

| On disk | Binary | SQLite | Parquet |
| --- | ---: | ---: | ---: |
| M15 year | 2.003 | 1.708 | 0.537 |
| M1 year | 29.966 | 25.428 | 7.819 |
| M1 day | 0.090 | 0.082 | 0.029 |
| 15-second day | 0.336 | 0.283 | 0.086 |
| October 28 executions | 36.418 | 46.174 | 10.908 |
| 26 recording days of executions | 1,126.490 | 1,435.124 | 344.191 |

A fresh transaction or replacement needs headroom. The largest completed data file was 89.31 MB binary, 114.38 MB SQLite and 26.95 MB Parquet. Writes used a temporary file renamed in place. Sampling open file descriptors every 10 ms during the month build showed up to 134.35 MB of SQLite temporary allocation including the new file and up to 22.22 MB of journal or sort space. Binary and Parquet showed no additional scratch file. Sampling can miss short-lived files. Keep room for the old and new segments at once. The probe also staged 1,126 MB of unindexed trade rows for equality testing. Shipping the staging copy would defeat part of the saving.

**Clearing a range.** Unlinking closed copies of the October 28 data and metadata took their allocated file blocks to zero. This returned 36,417,536 bytes binary, 46,174,208 SQLite or 10,907,648 Parquet. The v8 JSON copy returned 2,039,808 bytes. These are attributable block counts, excluding directory entries and filesystem metadata.

| Alternative for 12:00–12:01 UTC | Binary | SQLite | Parquet |
| --- | ---: | ---: | ---: |
| Cache only the 298 prints with their own metadata | 28 KiB | 48 KiB | 16 KiB |
| Net reduction if replacing the day with a freshly written file of the other 519,820 prints | 20 KiB | 24 KiB | 4 KiB |

The second row subtracts the measured replacement allocation from the intact day. Rewriting needs scratch and removes a minute the next reader may want. A logical invalidation alone returns zero file blocks. Prefer whole-file eviction after readers close. If a trader explicitly clears a smaller interval, either rewrite and expose the resulting gap or explain the larger unit before removing it.

Cache only the selected interval for isolated requests under pressure, or for sources that can cheaply produce an exact slice. On these daily recordings a late correction can appear past the selected end. Even when retaining 298 prints, the reader may have to decode to EOF. Reuse an entire verified day's prints on disk when likely to revisit, keep just active detail in memory and separate availability from loaded state. Never treat unused cached bytes as a request to change resolution.

**Projection, assuming a 100 GB cap.** At the measured mix, 100 billion bytes could hold 88 such binary months, 69 SQLite months or 290 Parquet months, with no other data or reserve. With 10 GB left for headroom, the corresponding ceilings are 79, 62 and 261. Three years at 12 such months per year would take 40.55 GB binary or 12.39 GB Parquet per comparable stream. These are capacity illustrations. Contract activity, revisions, other instruments, catalogs and simultaneous writes change the answer. Preserve originals outside the cap, enforce a separate free-space floor, protect active readers and skip optional writes when safe eviction cannot make enough room.

## Smallest implementation step

The subsequent [single-recording implementation and timings](local-history.md#linux-validation-and-timings) cover the combined SQLite and indexed lookup on Linux. The original recommendation follows.

Import one UTC recording, write its executions to an indexed binary file and register the file, verified source revision and coverage in SQLite. In a fresh headless process, locate the file through SQLite and read the reference minute in C#. Measure time to the first usable batch and the full result including the catalog lookup. On an unchanged cache hit, assert that the adapter reads zero bytes of the original recording's contents.

Use a disposable fixture to test changes. Update only the modification time and confirm that rehashing preserves the cache. Replace the contents and confirm that the old entry cannot serve the new revision. Repeat with a same-size edit and restored timestamp to show that **Check integrity** detects a change the metadata check can miss.

Keep revision checks and file I/O in the adapter. Use completed-event trade semantics and return owned rows in source order with provenance and explicit coverage. Add a versioned header, checked lengths, block extrema, integrity checks and atomic publication only after the decode hash matches. Test the cursor immediately before the first publication, a late print, corruption, cancellation and a gap. Leave the v8 replay cache intact.

Validate the combined design on Windows and representative physical disks, measure a bounded writer, and test unloading several ranges in a long-lived process. A production catalog also needs cross-file late-print routing, definition and session validation and a policy for conflicting coverage. The per-file probe does not establish those guarantees.

## Reproduction

Run from the repository root on x64 Linux with the [.NET SDK](../global.json), Python 3.12 and ext4. The [driver](../scripts/storage-study/measure.py) uses Linux page-residency and open-file diagnostics. The probe stays out of the application solution. Keep all scratch directories and logs outside Git. The synthetic route needs no private files and completes the M15 check before creating M1.

```bash
study=scripts/storage-study
dotnet restore "$study/StorageStudy.csproj" --locked-mode
dotnet build "$study/StorageStudy.csproj" -c Release --no-restore
synthetic=$(mktemp -d)
python3 -B "$study/measure.py" "$synthetic" - synthetic
python3 -B "$study/summarize.py" "$synthetic"
```

For the recorded runs, use the [local recording setup](sample-data/README.md#verify-a-local-daily-mbo-recording) to set `TAUTICK_DATABENTO_DIR`. The driver expects the exact October 28 to November 26 set and checks the corpus digest. Use a fresh directory on the target volume with at least 8 GB free for staged data, indexes, repeated builds and logs. Allow several GiB of RAM and tens of minutes for the full matrix.

```bash
study=scripts/storage-study
scratch=$(mktemp -d)
python3 -B "$study/measure.py" "$scratch" "${TAUTICK_DATABENTO_DIR:?set the daily recording directory}"
python3 -B "$study/summarize.py" "$scratch"
```

The driver runs the isolated Release executable. The [summary](../scripts/storage-study/summarize.py) checks timed counts and timestamp sums and reports median and maximum. The private JSON-lines log contains individual observations. `initial` is the first pass through a workload. Only its first request starts with a new process. The reported trials ran in stages, including the resumed load pair. The driver combines those stages for reproduction. Timings depend on the machine and cache state. Keep the original recordings separate when discarding scratch data.
