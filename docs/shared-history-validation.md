# Shared history validation on Linux

On 21–22 December 2026 the headless [history reader](local-history.md#share-reads-and-keep-a-range-offline) reused all day indexes and blocks on the second read. Two overlapping month readers fetched the execution blocks once between them, but the pair finished **slower** than the baseline and used more memory. The entire decoded month exceeded the automatic 256 MiB cache target. A second sequential month scan reused the metadata, indexes and clock seeks, then reread every execution block.

## Inputs and measurement

The baseline is `c2f5ff08292281727e79428037309aaab0602048`. The comparison used the uncommitted TAU-48 work based on it. The shared build includes verification of staged file lengths and compressed block hashes immediately before publication. Cold preparations used new caches. Restarted, warm and overlapping runs used the same build and those caches. The benchmark uses ordinary reads of one contract with no competing sources, interrupted publications or disk pressure. The timings precede changes to automatic selection of earlier days, narrowed holiday reads, pin warnings, the final check of portable research paths, filesystem identity checks and moving compressed block verification inside the final SQLite transaction. They exclude the extra hashing for portable reopen and for comparing competing revisions with `--check`. No event-clock format changed.

The input is the [documented ESZ6 month](local-history.md#cached-query-performance) and its first day, 28 October 2026 UTC. The month spans 30 UTC days through 26 November, with 26 private daily MBO files. SHA-256 of the ordered uppercase revisions, each followed by LF, was `8f4e9855036583ec0418fdeabbba97145d9fa6b8085265cc52eeea4a8c1ccb70` on both builds. Both returned 5,760 and 172,800 intervals with total volume 1,535,372 and 42,833,008 respectively. The shifted reads returned 5,520 and 172,560 intervals with volume 1,524,167 and 42,821,803. Row counts, totals and selected cursor positions agree.

The prepared clock and trade files matched byte for byte across builds. The day had two files totaling 180,348,917 bytes and the month had 52 files totaling 6,410,158,146 bytes. SQLite catalogs differed in size. A separate restart check replayed the baseline’s exported cursor against the new cache. The day and month matched the baseline on every 15-second candle, including coverage, closure and correction fields. The comparison excluded the new contributor indexes. SHA-256 of compact, key-sorted JSON rows with LF separators was `fc469ae41bad79f5a77f6bcf36bef54d75f08dde3fd5da0b546b2bb628310cc9` for the day and `b1a7ca9b388092ea142b7062e84b848165653aa1003a0cd7d2f0926519aeee38` for the month. These checks do not compare every private print.

Ubuntu 24.04.5 x64 VM, six virtual CPUs, 11.7 GiB RAM, .NET SDK 10.0.116, runtime 10.0.16, Release. One observation per case, no OS cache flush. The baseline month preparation overlapped an earlier shared build’s preparation. Tests and builds shared the VM during the shared build’s day preparation and the beginning of month preparation. These timings describe the runs and cannot establish a stable speedup. Windows and physical-drive behavior remain unverified.

## Results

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
