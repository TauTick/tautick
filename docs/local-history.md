# Read candles and trades across daily recordings

Use the headless `history` command with one dated contract and daily Databento GLBX.MDP3 MBO files. No desktop session or network connection is needed after building. Desktop and Inspector continue to use their separate [v8 recorded-day cache](../src/TauTick.Adapters.Databento/README.md).

## Try the bundled synthetic recording

From the repository root in Bash, with the [.NET 10 SDK](../README.md#installation) installed, run the following commands. Each invocation starts a new process. The temporary directory holds the SQLite catalog and derived files.

```bash
dotnet build src/TauTick.Replay -c Release
cache=$(mktemp -d)
cli=src/TauTick.Replay/bin/Release/net10.0/TauTick.Replay.dll
dotnet "$cli" history register "$cache" tests/TauTick.Desktop.Tests/Fixtures
dotnet "$cli" history bars "$cache" ESZ2023 2023-11-14T11:59Z 2023-11-14T12:02Z
dotnet "$cli" history bars "$cache" ESZ2023 2023-11-14T12:00Z 2023-11-14T12:01Z --seconds 15 --batch 2
dotnet "$cli" history trades "$cache" ESZ2023 2023-11-14T12:00Z 2023-11-14T12:01Z --batch 2
dotnet "$cli" history bars "$cache" ESZ2023 2023-11-14T12:00Z 2023-11-14T12:05Z --minutes 5 --at 6 --check
```

Registration scans the immediate folder for `*.dbn.zst` recordings, skipping sibling `*definition.dbn.zst` files. It records file metadata and reads DBN headers, leaving unspecified ends null. Declared bounds describe the extract. Only completed events establish trade coverage. If more than one recording maps the requested symbol on that day, select one with `--source PATH`. Register again after adding or moving recordings.

Each explicit load prepares missing clocks and requested series. Progress and warnings go to standard error. Ctrl+C cancels work. Standard output contains JSON lines with row batches followed by the request summary. Check the exit status before accepting a complete result. A quiet or missing trade interval includes an empty batch. The summary identifies the recording, instrument, compressed SHA-256 revision, last verification time, completed position, confirmed ranges, cache use, original bytes read and timings. Use `--summary` to consume every row without printing batches. With `--repeat N`, each run reopens the catalog in the same process and reports its own times and cumulative process peak working set in bytes.

## Browse a month and inspect one minute

With the [26 private ESZ6 daily files](sample-data/README.md#verify-a-local-daily-mbo-recording), use Bash and `jq` to capture a month cursor. Start with the Release build and `cli` variable above. The exclusive end is midnight after 26 November.

```bash
cache=$(mktemp -d)
dotnet "$cli" history register "$cache" "$TAUTICK_DATABENTO_DIR"
dotnet "$cli" history bars "$cache" ESZ6 2026-10-28T00:00Z 2026-11-27T00:00Z \
  --batch 1024 --summary > "$cache/month.json"
cursor=$(jq -c '.source.Cursor' "$cache/month.json")
for series in bars trades; do
  dotnet "$cli" history "$series" "$cache" ESZ6 2026-10-28T12:00Z 2026-10-28T12:01Z \
    --cursor "$cursor" --batch 64
done
```

To inspect 15 minutes at the same completed event, reuse the cursor from the month. This returns 60 consecutive candles. Use `--minutes 15` for one M15 candle over the same range. The two width options are mutually exclusive.

```bash
dotnet "$cli" history bars "$cache" ESZ6 2026-10-28T12:00Z 2026-10-28T12:15Z \
  --seconds 15 --cursor "$cursor" --batch 16
```

For a new browse through the last selected day, use `--through 2026-11-26` in place of `--cursor "$cursor"`. To choose another event against the current catalog, use `--at RECORD --recording PATH SHA256` with a local closing record and that file’s `source.Segments[].Origin`. Add `--first-day YYYY-MM-DD` to include earlier recordings. This creates a new selection. To reproduce a saved read, pass the entire returned cursor.

## Range and cursor contract

The adapter's [LocalMarketData](../src/TauTick.Adapters.Databento/History/LocalMarketData.cs) implements [IHistoryReader](../src/TauTick.MarketData/History.cs). Pass a `HistoryRequest` to `GetTradesAsync` or `StreamTradesAsync`. For `GetBarsAsync` and `StreamBarsAsync`, also pass a `TimeSpan`. Snapshots collect the same owned batches that streams return. Choose a batch size from 1 to 65,536 rows. The revision, cursor and visible coverage repeat on each batch. Use the last batch for final cache use, byte counts and warnings. It can contain zero rows when a repair finishes after the last matching trade.

Use a nonempty half-open UTC range. Trades use exact exchange nanoseconds and retain source order, both clocks, quality and publication identity. Request endpoints use .NET ticks. Bars include each whole UTC candle intersecting the range. Use those aligned edges to retrieve its trades. Pass `TimeSpan.FromSeconds(15)` for execution-based candles. For example, a request from 12:00:14 to 12:00:16 returns both whole intervals starting at 12:00:00 and 12:00:15. A print at 12:00:14.999999999 belongs to the first, and one at 12:00:15 belongs to the second. M1 is the CLI default. M5, M15, M30, H1 and H4 roll up compatible minute versions on demand.

- **Browse.** The catalog selects recordings mapping the raw symbol, ordered by UTC receive day. By default it considers the days intersecting the query. A range touching the last UTC minute also checks the following day for a midnight publication. To include arbitrarily delayed prints through a later recording, pass the inclusive `ThroughDay` (`--through`). It can also restrict the last minute to its own day. No delay bound is assumed beyond the selected recordings.
- **Replay.** Set `HistoryRequest.AsOf` to the returned `Source.Cursor` to inspect a smaller range at that position. It carries the first selected day, final recording path, SHA-256 revision, completed record and a digest over the contract and every ordered recording path and revision. The reader includes earlier selected recordings, clips the cursor file to its preceding completed event and excludes all later files. The saved cursor must include `Record`. An explicit zero means before that file’s first event. A record beyond the final event fails. A saved cursor also fails if the selection changes, including when a non-final input is replaced. Browse again to use the new revisions.
- **Single recording.** `AsOfRecord` (`--at RECORD` alone) and `SourcePath` (`--source PATH`) keep the original file-local behavior on one UTC day. A cursor captured with `--source` remembers that explicit file choice. Pass it with `--cursor` alone to retrieve trades even if another recording maps the same day. An unqualified record is ambiguous across days and is rejected. The command never advances a replay session.
- **Provenance.** `Source.Segments` lists the selected files in order with declared bounds, verified revision and time, visible event, clipped coverage, cache status, original bytes, warnings and series blocks read. `Source` reports the cursor file, combined coverage and request totals. For multiple recordings, `PublishedTrade.Origin` qualifies both the print and publication records. `TimeBarInterval.CorrectionOrigin` qualifies the latest correction record. For one file the source itself gives the identity. `OriginalBytesRead` counts compressed MBO content, including header reads. The total includes header checks for other symbols, potential overlaps and mapping conflicts. It excludes SQLite, derived series and sibling instrument definitions.
- **Identity.** Exactly one recording per selected UTC day can map the symbol. Each must unambiguously map the same instrument ID. Multi-file loads apply the [outright, maturity, lifetime and tick checks](historical-candle-generation.md#multi-day-workspace-import) using selected activity and matching definitions from the selected folders. Multi-file loads require completed events. If the year remains unresolved, the selection cannot span a possible expiry, including during quiet coverage before the first event. No maturity is inferred from filenames and contracts never roll.

### Finding a late print

A header describes receive time. It cannot rule out a trade executed earlier. Each recording’s checksummed clock metadata indexes the first publication for every exchange minute and 15-second interval containing trades, including intervals outside its UTC day. The reader checks the selected clocks before opening individual series. An unprepared later recording may require a clock scan to establish whether it contributed. Once indexed, a 15-second interval with no visible contribution needs no execution file from that recording. Older version 2 clocks still work. With only a minute index, a print elsewhere in the minute can require checking that recording’s executions. This lookup uses the same source selection on cold and cached reads.

The [time-bar rules](time-bars.md#publication-and-clocks) apply across files. The reader clips each file’s confirmed ranges at its completed event before merging them. A later event can advance the watermark and close a bar without proving coverage. Missing days, unobserved tails and channel gaps retain unknown coverage. An unpriced interval has zero volume only with complete coverage. EOF cannot close a bar. A truncated event fails preparation.

The clock metadata also records the first completed event and any exchange timestamp still pending from channel notices at EOF. That pending time stays invisible at record zero in the next recording. Its first completed event can close a candle using the notice. Only a later publication can correct a candle closed by that event.

For 15-second candles the reader uses the same indexed files as `history trades`. It aggregates visible executions in source order, preserving exchange nanoseconds. For each priced interval in a recording, it looks up the completed clock just before the last visible publication. A print in the event that first crosses the interval end is on time. A later publication can correct that interval while M1 is still open. No separate 15-second series is stored. If detail is missing and the original is offline, the error names the recording. Cached M1 and higher timeframes remain available without opening execution files.

Every priced minute stores successive OHLCV contributions with its publication record, pre-event watermark and first and last exchange nanoseconds. At every width the latest visible contribution per recording enters the candle once. Earlier source order wins a tie for open and later order wins for close. The reader combines the preceding recordings’ watermark with the local pre-event watermark to decide whether the publication corrected each timeframe. An M1 correction need not correct an open M5.

## Verification and recovery

The first load computes SHA-256 on the compressed source. Each preparation hashes the bytes again as the adapter decodes them. The digest and metadata must match before the validated temporary files can be published. SQLite commits the finished entries for each recording together. Cancellation discards staging files. Retry reuses completed entries, including a clock prepared before requesting more detail. Replacing a recording selects new contributions and recalculates dependent candles on read, including neighboring days. Other daily files remain reusable. No operation edits the original.

Normal reopens check length, last modification time and read access on the underlying file, including when a symbolic link points to it. Within the selected UTC days the reader also checks metadata for recordings previously mapped to other symbols. It rechecks changed headers before excluding a candidate or reporting a conflict. If an inaccessible candidate was mapped to another symbol, an ordinary read uses its last registered mapping. The progress log and `Source.Warning` name that file because its current mapping could overlap the selection. It contributes no segment. A malformed replacement header fails the request with the file named. The next online read rechecks that header even if the length and timestamp match the registered values. Explicit `--source` selection limits the check to that recording.

The verified headers determine the instrument ID. All selected files must agree before the reader prepares any series. This lets a restored recording on the same UTC day reuse its cached revision without re-registration, including when selected with `--source`. Register again if a recording moves to a different UTC day. Changed metadata for a selected input triggers verification. Identical bytes reuse the entry. A new digest selects a separate revision and produces a warning.

A same-size edit with a restored timestamp can evade the metadata check. Use `--check` to refresh candidate headers and sibling definitions, force a new recording digest and inspect every block of the requested series and its clock. This fails if any candidate header is unavailable, even when it previously mapped to another symbol. A digest mismatch disables metadata-only reuse immediately. This persists across restarts even if the new header is unreadable or preparation fails. The next online load must verify the recording before reusing or preparing either series. When the original is offline an ordinary load can reuse valid cached data with a warning and its previous verification time. Fresh verification and missing detail require the named recording.

SQLite retains timestamped instrument definition updates for each contract and folder, including conflicting evidence. Unchanged definitions need only metadata checks. When the reader cannot list a folder, it warns and applies the same receipt cutoffs to the saved evidence. It checks any reachable files in the saved inventory and stops if they have changed. An explicit `--check` requires access to the directory listing. Disconnecting a folder cannot clear a known conflict. A broken link to a previously inventoried definition uses the saved evidence with a warning if the remaining files are unchanged. An unknown broken link stops the request. Offline reads also fail when some definitions are missing and others have changed. If a folder is offline and has no intact inventory for the contract, restore the folder and run a multi-file load. Separate single-file reads do not verify cross-day identity.

The multi-day reader uses format and calculation version 2. Earlier history entries remain separate and need preparation on first use. Files are keyed by format and calculation versions, revision, mapped symbol, instrument ID and series. Each has a fixed identity header and a checksummed index of Zstandard blocks. Execution blocks hold up to 512 prints with minimum and maximum exchange times, including out-of-order prints. A normal read validates the header and index, then reads and verifies overlapping blocks only. The reader quarantines an entry that fails an integrity check. It tries one rebuild of a missing or damaged file against the selected revision. A failed repair ends the request. Retry after restoring the original. A lock or permission error on a cache file stops the current read and leaves the entry available for retry once access returns. Back up the recordings separately. The catalog is local working state.

Projection combines one UTC day of bars at a time. Preparation holds at most 65,536 distinct exchange minutes per recording with up to four 15-second index entries each, the current event (limit 1,048,576 prints), up to 65,536 coverage ranges and bounded blocks and indexes (262,144 blocks per file, 4,096 clocks or 512 series rows per block). Exceeding a limit stops preparation. Rollover, sharing concurrent builds, eviction, pinning and UI integration remain [design work](local-market-data.md).

## Linux validation and timings

### Fifteen-second candles

On 21 December 2026 the uncommitted TAU-44 Release build based on `f3a0838b27774bd8c4ce8854e7c304a9eb02208d` reopened the [26-recording ESZ6 month](#multi-day-history) on Ubuntu 24.04.5 x64 with .NET SDK 10.0.116 and runtime 10.0.16. The 43,200 M1 intervals required no execution files. At that cursor, the [15-minute example](#browse-a-month-and-inspect-one-minute) returned 60 complete intervals totaling 8,096 contracts. Grouping each four by exchange minute reproduced OHLCV, coverage and closure for all 15 minutes.

The first detail request prepared executions for 28 October alone, reading 228,180,060 original bytes. Repeating the lookup in a fresh process with `--batch 1` instead of `--batch 16` returned identical candles and cursor. A Linux system call trace showed metadata opens for the 26 originals with zero content bytes read. The seven execution blocks read (79,586 compressed bytes) matched the seven overlapping bounds in the file’s 1,016-block index. Windows remains unverified.

The [single-file tests](../tests/TauTick.Adapters.Databento.Tests/LocalHistoryTests.cs) cover nanosecond edges, publication across block boundaries, correction within an open minute, offline access and clock repair. The [multi-day tests](../tests/TauTick.Adapters.Databento.Tests/MultiDayHistoryTests.cs) compare each cursor with sequential replay, including a late publication after midnight and a channel notice carried into the next recording.

### Multi-day history

Measured 21 December 2026 on an uncommitted TAU-43 build based on `778de36d106b1e60a4b37ac667f7e5bb5601c027`, format and calculation version 2. Ubuntu 24.04.5 x64 VM, six Intel Broadwell virtual CPUs, 11.7 GiB RAM, .NET SDK 10.0.116, runtime 10.0.16, Release, temporary local cache. No OS page-cache flush. Synthetic tests ran concurrently with part of the initial preparation. These are headless measurements. Windows and physical disk performance remain unverified.

The private GLBX.MDP3 MBO inputs span 28 October through 26 November 2026, ESZ6 instrument 10252. The 26 files contain 515,744,355 records in 8,095,954,798 compressed bytes. SHA-256 of the ordered input revisions is `8f4e9855036583ec0418fdeabbba97145d9fa6b8085265cc52eeea4a8c1ccb70`. Reproduce it from the month summary with `jq -r '.source.Segments[].Origin.Revision' "$cache/month.json" | sha256sum` (uppercase digests, one LF per line).

Use the Release CLI above, a new empty catalog and the same recording folder. Each command reopens SQLite. The month prepares the clocks and M1 files. The first minute request adds executions for 28 October only. Each repeated command starts a fresh process, then measures three warm reads within that process.

```bash
cache=$(mktemp -d)
dotnet "$cli" history register "$cache" "$TAUTICK_DATABENTO_DIR"
month=(bars "$cache" ESZ6 2026-10-28T00:00Z 2026-11-27T00:00Z --summary --batch 1024)
minute=(trades "$cache" ESZ6 2026-10-28T12:00Z 2026-10-28T12:01Z --through 2026-11-26 --summary --batch 64)
dotnet "$cli" history "${month[@]}"
dotnet "$cli" history "${minute[@]}"
dotnet "$cli" history "${month[@]}" --repeat 4
dotnet "$cli" history "${minute[@]}" --repeat 4
```

| Request | Through last preparation (ms) | First batch (ms) | Full result (ms) | Original bytes | Peak MiB |
| --- | ---: | ---: | ---: | ---: | ---: |
| Month M1, initial | 670,211 | 670,911 | 677,559 | 16,195,317,546 | 109.6 |
| Minute trades, initial | 7,716 | 8,180 | 8,198 | 228,180,060 | 80.7 |
| Month M1, fresh process | — | 1,355 | 7,167 | 0 | 86.7 |
| Minute trades, fresh process | — | 837 | 850 | 0 | 76.6 |
| Month M1, warm | — | 368 | 6,093 | 0 | 98.3 |
| Minute trades, warm | — | 155 | 156 | 0 | 80.0 |

Registration took 537 ms separately. Times include catalog access, preparation, validation and enumeration through the indicated batch. They exclude process launch and summary serialization. Warm times are medians, with the highest reported process peak across the three reads. All runs used Replay binary SHA-256 `6157752e4f9f192079b83f8f99ef9e8fb30a1a6b49699ec4c3a4a2e74fcc1f1d`.

The final cache used 6,281,300,252 bytes. Clocks accounted for 6,046,286,582, M1 for 222,519,517, executions for 11,494,729 and SQLite for 999,424. Each full month read opened 26 clocks and 26 M1 files, read 31,437 M1 blocks and opened no executions. Each minute trade lookup opened 26 clocks and one execution file, reading two execution blocks.

The month returned 43,200 intervals with 36,878 minutes of complete coverage, 26 partial minutes and 6,296 missing minutes. The last bar remained open. The [cursor example](#browse-a-month-and-inspect-one-minute) returned the same candle as the month at 12:00 UTC on 28 October. Stable exchange-time sorting of the 298 prints reproduced open 7766.25, high 7767.50, low 7765.75, close 7767.25 and volume 798.

In a separate check at the month cursor, aggregating the M1 values reproduced OHLCV for all 8,640 M5 and 2,880 M15 intervals, including which intervals had no price. Sorting all 520,118 trades on 28 October by exchange time with source-order ties and aggregating them directly also reproduced all 1,440 M1, 288 M5 and 96 M15 intervals for that day.

The [multi-day tests](../tests/TauTick.Adapters.Databento.Tests/MultiDayHistoryTests.cs) use invented DBN data to compare sequential events, snapshots and bounded streams across midnight. They also exercise fresh processes, identity failures, missing coverage, interrupted loads, replacement during a stream and offline repair. Run `dotnet test tests/TauTick.Adapters.Databento.Tests -c Release --filter FullyQualifiedName~HistoryTests` for both single- and multi-file checks.

### Single recording baseline

Measured 21 December 2026 on the uncommitted TAU-42 implementation based on `ac8282eddf38107026c555305cd837c04d5e1bb8`, format and calculation version 1. Ubuntu 24.04.5 x64 VM, Intel Broadwell virtual CPU, .NET SDK 10.0.116, runtime 10.0.16, Release build and a local temporary cache. Registration of 26 private daily headers took 588 ms. Only 28 October was verified and prepared.

For reproduction with that [private input folder](sample-data/README.md#verify-a-local-daily-mbo-recording), use a fresh catalog and the same CLI as above. The first pair prepares M1 with the shared clock, then trades. Each subsequent pair reopens both in fresh processes.

```bash
cache=$(mktemp -d)
dotnet "$cli" history register "$cache" "$TAUTICK_DATABENTO_DIR"
for run in 1 2 3 4; do
  for series in bars trades; do
    dotnet "$cli" history "$series" "$cache" ESZ6 2026-10-28T12:00Z 2026-10-28T12:01Z --batch 64 --summary
  done
done
```

Input ESZ6, instrument 10252, 228,180,060 compressed bytes, 14,955,606 records, SHA-256 `83FBAA55F35CBA1290552B413C68B7BD1569A20909D4E2F2D0A93646F2E27B79`. Sorting the 298 returned prints by exchange time and source record reproduced the complete candle at the same final publication. Open 7766.25, high 7767.50, low 7765.75, close 7767.25, volume 798.

| Request | Through publication of files (ms) | First batch (ms) | Full result (ms) | Original bytes read |
| --- | ---: | ---: | ---: | ---: |
| First M1 | 17,441 | 17,470 | 17,485 | 456,491,195 |
| First trades | 7,530 | 7,550 | 7,558 | 228,180,060 |
| Cached M1, median of three | — | 382 | 391 | 0 |
| Cached trades, median of three | — | 389 | 417 | 0 |

Elapsed times start in the command before catalog access and include runtime initialization inside the command, validation and batch enumeration. They exclude process launch and summary serialization. No OS page-cache flush. The initial M1 read includes hashing, a header reread and decoding. The shared clock cost 168,854,188 bytes, minute versions 4,700,919 bytes and executions 11,494,729 bytes. The event clock dominates storage on this recording. These measurements do not establish Windows performance, physical disk behavior or multi-file scaling.

[Automated integration tests](../tests/TauTick.Adapters.Databento.Tests/LocalHistoryTests.cs) use invented daily DBN data and disposable copies. They compare snapshot and batch reads against the session at every record, exercise offline and integrity failures, and run fresh CLI processes. Run `dotnet test tests/TauTick.Adapters.Databento.Tests -c Release --filter FullyQualifiedName~LocalHistoryTests`.
