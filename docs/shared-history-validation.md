# Shared history validation

The [repeated scan comparison](#repeated-scan-comparison) covers the revised cache on Linux. The earlier measurements below document the original regression, preparation costs and validation work. The [headless tests](#headless-tests) exercise correctness with synthetic recordings.

On 21–22 December 2026 the first shared version of the headless [history reader](local-history.md#share-reads-and-keep-a-range-offline) reused all day indexes and blocks on the second read. Two overlapping month readers fetched the execution blocks once between them, but the pair finished **slower** than the baseline and used more memory. The entire decoded month exceeded the automatic 256 MiB cache target. A second sequential month scan reused the metadata, indexes and clock seeks, then reread every execution block.

## Inputs and measurement

The baseline is `c2f5ff08292281727e79428037309aaab0602048`. The comparison used the uncommitted TAU-48 work based on it. The shared build includes verification of staged file lengths and compressed block hashes immediately before publication. Cold preparations used new caches. Restarted, warm and overlapping runs used the same build and those caches. The benchmark uses ordinary reads of one contract with no competing sources, interrupted publications or disk pressure. The timings precede changes to automatic selection of earlier days, narrowed holiday reads, pin warnings, the final check of portable research paths, filesystem identity checks and moving compressed block verification inside the final SQLite transaction. They exclude the extra hashing for portable reopen and for comparing competing revisions with `--check`. No event-clock format changed.

The input is the [documented ESZ6 month](local-history.md#cached-query-performance) and its first day, 28 October 2026 UTC. The month spans 30 UTC days through 26 November, with 26 private daily MBO files. SHA-256 of the ordered uppercase revisions, each followed by LF, was `8f4e9855036583ec0418fdeabbba97145d9fa6b8085265cc52eeea4a8c1ccb70` on both builds. Both returned 5,760 and 172,800 intervals with total volume 1,535,372 and 42,833,008 respectively. The shifted reads returned 5,520 and 172,560 intervals with volume 1,524,167 and 42,821,803. Row counts, totals and selected cursor positions agree.

The prepared clock and trade files matched byte for byte across builds. The day had two files totaling 180,348,917 bytes and the month had 52 files totaling 6,410,158,146 bytes. SQLite catalogs differed in size. A separate restart check replayed the baseline’s exported cursor against the new cache. The day and month matched the baseline on every 15-second candle, including coverage, closure and correction fields. The comparison excluded the new contributor indexes. SHA-256 of compact, key-sorted JSON rows with LF separators was `fc469ae41bad79f5a77f6bcf36bef54d75f08dde3fd5da0b546b2bb628310cc9` for the day and `b1a7ca9b388092ea142b7062e84b848165653aa1003a0cd7d2f0926519aeee38` for the month. These checks do not compare every private print.

Ubuntu 24.04.5 x64 VM, six virtual CPUs, 11.7 GiB RAM, .NET SDK 10.0.116, runtime 10.0.16, Release. One observation per case, no OS cache flush. The baseline month preparation overlapped an earlier shared build’s preparation. Tests and builds shared the VM during the shared build’s day preparation and the beginning of month preparation. These timings describe the runs and cannot establish a stable speedup. Windows and physical-drive performance remain unverified.

## Initial results

All queries stream 15-second candles in 1,024-row batches. First and total are elapsed milliseconds from before the query through first batch and full enumeration. Paired rows show the full and shifted request from one common start. Peak is the process high-water working set in MiB through completion, including both readers in paired runs. The cache's own accounting excludes temporary allocations, private buffers, caller results and runtime memory.

Cold starts with only registered headers. Each run builds clocks and executions together, including verification and staged-file validation. Disk counts final file lengths including SQLite and excludes originals. Query opens and block reads exclude validation and the short ownership checks.

Each staging pass reads the entire checked index and all compressed blocks. The baseline validates once. The shared build validates once and checks the lengths and hashes again before publication. Per pass that adds 2 indexed file opens and 4,044 block reads for the day, or 52 opens and 139,918 block reads for the month. These counts come from the prepared files' block counts and the validation loops. Both passes are included in the shared build’s elapsed time.

| Range | Build | First / total ms | Peak MiB | Original bytes | Disk bytes | Query opens / blocks |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Day | Base | 18,743 / 18,759 | 85.9 | 456,491,195 | 180,598,773 | 2 / 1,017 |
| Day | Shared | 22,635 / 22,653 | 117.7 | 456,491,195 | 180,656,117 | 2 / 1,017 |
| Month | Base | 652,597 / 661,445 | 120.3 | 16,195,317,546 | 6,414,782,530 | 52 / 31,463 |
| Month | Shared | 658,952 / 669,632 | 556.3 | 16,195,317,546 | 6,414,839,874 | 52 / 31,463 |

Restart opens the prepared cache in another process. Warm repeats the full query. The overlap case runs a full query alongside one starting an hour later. All read **zero original content bytes**. Opens include clock and execution handles for metadata checks. Reads count checked file indexes and data blocks fetched from files, irrespective of the OS page cache. Baseline and cold counts use the logical series block counts plus one final clock block and one index per corresponding open file, following the [baseline I/O checks](local-history.md#cached-io). Shared cached reads use the differences in the reader's fill counters.

| Range | Request | Build | First / total ms | Peak MiB | Opens | Index / block reads |
| --- | --- | --- | ---: | ---: | ---: | ---: |
| Day | Restart | Base | 1,053 / 1,068 | 67.4 | 2 | 2 / 1,017 |
| Day | Restart | Shared | 1,218 / 1,236 | 107.1 | 2 | 2 / 1,017 |
| Day | Warm | Base | 331 / 333 | 71.5 | 2 | 2 / 1,017 |
| Day | Warm | Shared | 166 / 169 | 113.8 | 2 | 0 / 0 |
| Day | Overlap | Base | 473 / 479 and 373 / 376 | 76.3 | 4 | 4 / 2,025 |
| Day | Overlap | Shared | 144 / 148 and 204 / 207 | 123.6 | 4 | 0 / 0 |
| Month | Restart | Base | 1,773 / 13,339 | 94.0 | 52 | 52 / 31,463 |
| Month | Restart | Shared | 1,560 / 12,581 | 519.2 | 52 | 52 / 31,463 |
| Month | Warm | Base | 536 / 11,270 | 100.6 | 52 | 52 / 31,463 |
| Month | Warm | Shared | 410 / 12,584 | 524.7 | 52 | 0 / 31,437 |
| Month | Overlap | Base | 468 / 10,693 and 523 / 10,722 | 152.1 | 104 | 104 / 62,917 |
| Month | Overlap | Shared | 478 / 13,571 and 478 / 13,582 | 544.0 | 104 | 0 / 31,437 |

The reader charged 39,201,545 bytes after the day and 268,402,830 after the month. Active charges returned to zero after each case. The [shared history fixtures](../tests/TauTick.Adapters.Databento.Tests/SharedHistoryTests.cs) hold two readers open under a tiny budget, release them independently, force eviction and reopen a disk pin offline. Other fixtures check that a surviving reader can repair from a verified duplicate and that replaced files still in use count toward the disk limit. [Replacement and integrity tests](../tests/TauTick.Adapters.Databento.Tests/LocalHistoryTests.cs) check changed revisions, metadata-preserving edits with forced verification, corruption and repair. [Research fixtures](../tests/TauTick.Adapters.Databento.Tests/ResearchReferenceTests.cs) reopen a durable observation after eviction and export an exact multi-day cursor among competing inputs.

A separate upgrade check used copies of the shared build’s SQLite catalogs from before file identities were stored, together with the same derived files. Replaying the baseline cursors read 228,311,135 original bytes for the day and 8,099,362,748 for the month to verify the registrations once. Both reported cache hits. On a subsequent restart, warm read and overlapping pair, each request read zero original bytes. The day and month candle hashes still matched the baseline. This check covers reuse and correctness. The earlier latency measurements above exclude the upgrade.

After adding change-time checks for explicit integrity and research reads to the same TAU-48 worktree, the Linux Release reader replayed the baseline cursors against isolated copies of the prepared caches. Both candle hashes above matched. Restart, warm and overlapping reads returned the same counts and volumes, read zero original content bytes and released all active cache charges. This recheck preceded the [one-time verification of older entries without change time](local-history.md#verification-and-recovery). It used existing indexes and did not repeat cold preparation or replace the timings above.

The [synthetic integrity tests](../tests/TauTick.Adapters.Databento.Tests/ResearchReferenceTests.cs) rewrote a recording in place during decoding, clock or trade validation and trade enumeration. The replacement preserved length and modification time. The active stream returned the original trade. While that stream was still open, a fresh CLI process reported the file as changed and another read returned the replacement price. The next unchanged read used zero original content bytes.

A separate two-day Linux Release check overlapped an ordinary refresh with an integrity check of the second day. Before ordinary verification always saved change time, the refresh could erase that evidence. Rewriting the 157-byte synthetic original in place and restoring its modification time then left price 101 marked verified after restart. With the fix, the active reader kept 101, a new process reported `Changed` and the next read returned the replacement revision. A warm read returned 120 with zero original bytes read. The [overlap and upgrade tests](../tests/TauTick.Adapters.Databento.Tests/SharedHistoryTests.cs) cover both observation orders and catalogs with missing or null change times.

A separate recovery check used the baseline CLI with the bundled synthetic ESZ2023 recording. A SQLite trigger aborted the second entry insertion. Both renames survived rollback, leaving two unindexed files totaling 664 bytes. The revised reader reported 664 bytes and removed both at a zero-byte budget. The [storage tests](../tests/TauTick.Adapters.Databento.Tests/SharedHistoryTests.cs) also check that cleanup preserves registered originals, including recordings with staging-like names, and that publication refuses to overwrite an unrelated file at a derived path.

## Where overlapping readers waited

Two additional Release runs used a disposable instrumented build and the prepared month. In each process the study client ran one restart, one warm scan and the overlapping pair. For execution blocks, the probes used `Stopwatch.GetTimestamp()` immediately before and inside the locks in [HistoryCache.Acquire and its release callback](../src/TauTick.Adapters.Databento/History/HistoryCache.cs), and around the block read inside the lock. Counters reset between scenarios. Both pairs reproduced the row counts and volumes above with 62,865 block requests and 31,437 reads.

The pairs finished in 13.10 and 12.76 seconds. Across both readers, entering the lock to acquire blocks took 49 and 58 ms in total. Entering it to **release** blocks took 5.93 and 5.74 seconds, compared with 13 and 12 ms for the single warm scans. Block reads and decompression held the lock for 6.71 and 6.72 seconds in the paired runs. These are aggregate durations that include scheduling delays and can overlap across threads. They identify contention during release but cannot establish how much elapsed time a different locking strategy would save.

## Repeated scan comparison

On 22 December 2026 we repeated the cached reads on the same Linux VM, SDK and runtime, with the ESZ6 input revisions and volumes above. **Before** is the shared TAU-48 reader immediately before the cache and cursor changes, including change-time verification (Git tree `9f4f1729ab2cfc099b2b6241ca93fbfa69786d3d` with the updated study client). **After** uses per-block fills, a bounded retention policy for scans longer than a day, direct reuse of idle buffers and little-endian reads from the checked row spans. The 15-second projection reads the print's exchange time, publication record, price and quantity. Both builds use the same file format and automatic 256 MiB budget.

We ran three pairs in order before/after, after/before, before/after. Each build started a fresh Release process for the day, then a fresh process for the month. Each process streamed the full range once after restart, repeated it once warm, then ran the full and one-hour-shifted reads together. The consumer discarded each completed batch after counting rows and volume. These runs used the same prepared catalogs after one-time migration, with no OS page cache flush. They measure neither cold preparation nor physical drive performance.

The following values give the median and minimum–maximum over the three processes. Times are milliseconds. For overlap the first column of timings measures when **both** readers had delivered a batch, and completion measures when both finished. Peak is the process high-water mark through that step, including earlier steps. Allocated is cumulative managed allocation during that step, which can exceed peak live memory.

| Range | Build | Read | First ms | Complete ms | Peak MiB | Allocated MiB |
| --- | --- | --- | ---: | ---: | ---: | ---: |
| Day | Before | restart | 1324 (1301–1460) | 1343 (1323–1478) | 107.8 (107.6–107.9) | 45.2 |
| Day | Before | warm | 156 (154–158) | 159 (157–161) | 113.7 (113.7–113.9) | 6.3 |
| Day | Before | overlap | 169 (161–183) | 173 (166–187) | 123.9 (123.7–123.9) | 13.2 |
| Day | After | restart | 1253 (1216–1296) | 1273 (1234–1318) | 107.9 (107.9–108.0) | 45.3 |
| Day | After | warm | 90 (88–102) | 95 (91–105) | 113.6 (113.6–113.9) | 6.2 |
| Day | After | overlap | 90 (87–105) | 100 (95–114) | 121.6 (121.3–121.7) | 13.0 (12.9–13.0) |
| Month | Before | restart | 1802 (1781–1854) | 14732 (14516–15955) | 519.2 (516.6–520.6) | 1320.6 |
| Month | Before | warm | 413 (409–469) | 12753 (11528–12980) | 520.1 (519.6–527.9) | 1285.4 (1284.8–1285.5) |
| Month | Before | overlap | 498 (467–527) | 13244 (12976–13664) | 547.1 (533.4–550.9) | 1445.7 (1445.6–1446.3) |
| Month | After | restart | 1605 (1522–1740) | 10026 (9648–10713) | 212.0 (211.9–212.3) | 266.8 (266.8–267.4) |
| Month | After | warm | 295 (282–362) | 8542 (8196–8740) | 220.9 (220.4–224.0) | 167.5 |
| Month | After | overlap | 342 (296–349) | 9814 (9671–9884) | 234.4 (232.1–237.0) | 325.1 (325.1–325.4) |

Individual overlap timings use the same common start.

| Range | Build | Full first / complete ms | Shifted first / complete ms |
| --- | --- | ---: | ---: |
| Day | Before | 169 (140–183) / 173 (144–187) | 143 (142–161) / 148 (146–166) |
| Day | After | 90 (74–105) / 99 (78–114) | 87 (83–90) / 95 (87–100) |
| Month | Before | 496 (467–527) / 13234 (12976–13662) | 498 (448–526) / 13244 (12976–13664) |
| Month | After | 337 (296–349) / 9809 (9671–9877) | 342 (291–348) / 9814 (9671–9884) |

The revised pair finished about **26% sooner** at the median with **57% less peak memory**. All three runs of the revised pair finished inside 10 seconds, with a lower peak than any of the three earlier runs. Day reads stayed responsive. Day restart memory barely changed and ranges overlap. The original, non-sharing reader in the initial comparison used 152 MiB for the month pair, still below this shared reader. That earlier run used different code and is not one of these paired measurements.

Both readers returned the counts and volumes above with zero original bytes for every timed read. For the day, restart, warm and overlap opened 2, 2 and 4 files and filled 2/1,017, 0/0 and 0/0 indexes/blocks. For the month they opened 52, 52 and 104 files and filled 52/31,463, 0/31,437 and 0/31,437. The pair shared all 31,437 execution block fills in each run. Widely separated readers can still miss a block after eviction. The prepared files including SQLite occupied 180,656,117 and 6,414,848,066 bytes.

At batch boundaries the maximum sampled active charge was 0.79 MiB for one day reader and up to 0.89 MiB for the day pair. It was 17.37 MiB and up to 17.55 MiB for the month. These samples can miss brief peaks. After each enumeration active bytes returned to zero. Retained day data was 37.4 MiB on both builds. Retained month data fell from 256.0 to 92.2 MiB. Process peaks also include projection, decoder, runtime and other memory outside this accounting.

A separate CLI pass compared full and shifted requests on both builds with the exported cursors. Every compact, key-sorted JSON candle row matched, including coverage, corrections and contributor indexes. SHA-256 over the LF-separated month rows was `70ee7d16c4ed535fb44766fe41319f8d1443be4e4a7410bb7c5df3934368d5fc` for the full range and `0d46898a1f63f2fa62bd9be14ff838add19f0f8f989c33c85ec44237fde30523` for the shifted range. These checks cover projected candles. Individual private executions were outside the comparison.

The [cache tests](../tests/TauTick.Adapters.Databento.Tests/HistoryCacheTests.cs) hold a fill open while reading another block, lower the budget, keep active bytes safe across eviction, promote a short read, recycle an idle buffer and retry a failed fill. The [research capture tests](../tests/TauTick.Adapters.Databento.Tests/ResearchReferenceTests.cs) move the last of three registrations before the middle one. The CLI identifies the changed recording by its original segment, revision and path, without creating or changing an observation.

### Metadata and pressure rechecks

The paired measurements used tree `c0198f46f34e8f887bc53923cff95437d1395866`. A separate run used the same prepared catalogs after extending change-time checks to header-only registrations and sibling instrument definitions. In that run the revised month pair finished in 9.13 s with a 233.8 MiB peak, 31,437 block fills, unchanged counts and volumes, zero original content bytes and zero active charges at completion. This observation is separate from the three pairs above.

A separate stress check held the first 1,024-row batch open with a 1 MiB cache target while a second reader streamed the shifted month. The check released idle entries, canceled the first reader after five shifted batches and released idle entries every 17 batches thereafter. The surviving reader returned 172,560 intervals and volume 42,821,803 without rereading original content. Active charges returned to zero, with 697,732 bytes retained. Dropping idle data released the remainder.

In synthetic tests an in-place, same-size rewrite with restored modification time changed an unverified registration from ESZ2023 to NQZ2023. A new CLI process reported the old mapping as changed and an ordinary request found the new symbol. A separate [session test](../tests/TauTick.Adapters.Databento.Tests/SessionHistoryTests.cs) changed a definition's tick from 0.50 to 0.125 with the same length and modification time. The ordinary and forced reads agreed on 0.125.

### Repeat the paired measurements

To repeat, use the same version of the study client on both builds. Prepare the two catalogs once with the commands below, then run only the `DOTNET_TieredCompilation=0` study command for each period and build in the order above. Pass `1` as the final positional argument for one warm repeat. Subtract cumulative index and block counters across each step. For row comparisons, repeat the CLI reads at 00:00 and 01:00 UTC on 28 October and use `jq -cS '.rows[]?'` without dropping contributor indexes.

## Headless tests

Run both suites from the repository root with .NET 10. They generate their own inputs in temporary directories.

```sh
dotnet restore TauTick.slnx --locked-mode
dotnet build TauTick.slnx -c Release --no-restore
dotnet test tests/TauTick.Adapters.Databento.Tests -c Release --no-build
dotnet test tests/TauTick.MarketData.Tests -c Release --no-build
```

On 22 December 2026 both suites passed with no failures on Linux and Windows. We used commit `efd560c5692466c79ffa9f22c9c835f7f4b07e61` for the adapter tests. The Linux MarketData run used the same sources at `2e4f87c`. The later commit changed only adapter test fixtures.

| Environment | Databento passed | MarketData passed | Skipped |
| --- | ---: | ---: | ---: |
| Ubuntu 24.04.5 x64 VM, SDK 10.0.116, runtime 10.0.16 | 463 | 60 | 0 |
| Windows 11 Pro 26H2 x64, build 26300.10251, SDK 10.0.302, runtime 10.0.10 | 446 | 60 | 17 |

Windows skipped four Unix permission cases and ten attempts to rewrite files while the reader holds them open. The Windows account lacked symbolic link privileges for three more cases. All 17 ran on Linux. Both systems exercised shared repair, cancellation, eviction, recovery after interruption and reopening a saved cursor in a fresh process.

The [recording replacement fixtures](../tests/TauTick.Adapters.Databento.Tests/HistoryTestFiles.cs) pause a reader while changing the file at its path. Linux can replace the open destination in one rename. Windows allows renaming the open file aside and moving the replacement into place before the reader resumes. These tests check that the reader finishes against the original bytes, that the next read sees the replacement and that a saved research cursor still requires the selected revision.

## Reproduce

From the repository root in Bash, set the [private recording directory](sample-data/README.md#verify-a-local-daily-mbo-recording). Keep summaries private because they contain local paths. The [study client](../scripts/history-study/Program.cs) also builds against the baseline. Its optional memory counters are absent there. Run the following on each build with separate output directories and a copy of the current study client.

```bash
set -euo pipefail
out=$(mktemp -d)
dotnet build src/TauTick.Replay -c Release
dotnet build scripts/history-study -c Release
cli=src/TauTick.Replay/bin/Release/net10.0/TauTick.Replay.dll
study=scripts/history-study/bin/Release/net10.0/HistoryStudy.dll
for period in day month; do
  end=2026-10-29 through=2026-10-28
  if [[ $period == month ]]; then end=2026-11-27 through=2026-11-26; fi
  dotnet "$cli" history register "$out/$period" "$TAUTICK_DATABENTO_DIR" > "$out/$period-register.json"
  dotnet "$cli" history bars "$out/$period" ESZ6 2026-10-28T00:00Z "${end}T00:00Z" \
    --through "$through" --seconds 15 --summary > "$out/$period.json"
  stat -c %s "$out/$period"/* | awk '{total+=$1} END{print total}'
  DOTNET_TieredCompilation=0 dotnet "$study" "$out/$period" "$out/$period.json" "shared-$period" 1
  cursor=$(jq -c '.source.Cursor' "$out/$period.json")
  dotnet "$cli" history bars "$out/$period" ESZ6 2026-10-28T00:00Z "${end}T00:00Z" \
    --cursor "$cursor" --seconds 15 --batch 1024 | jq -cS '.rows[]? | del(.Contributors)' | sha256sum
done
```
