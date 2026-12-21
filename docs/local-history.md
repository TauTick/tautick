# Read a candle and its trades from a local recording

Use the headless `history` command with one raw contract symbol and one UTC day of GLBX.MDP3 MBO. No desktop session or network connection is needed after building. Desktop and Inspector continue to use their separate [v8 recorded-day cache](../src/TauTick.Adapters.Databento/README.md).

## Try the bundled synthetic recording

From the repository root in Bash, with the [.NET 10 SDK](../README.md#installation) installed, run the following commands. Each invocation starts a new process. The temporary directory holds the SQLite catalog and derived files.

```bash
dotnet build src/TauTick.Replay -c Release
cache=$(mktemp -d)
cli=src/TauTick.Replay/bin/Release/net10.0/TauTick.Replay.dll
dotnet "$cli" history register "$cache" tests/TauTick.Desktop.Tests/Fixtures
dotnet "$cli" history bars "$cache" ESZ2023 2023-11-14T11:59Z 2023-11-14T12:02Z
dotnet "$cli" history trades "$cache" ESZ2023 2023-11-14T12:00Z 2023-11-14T12:01Z --batch 2
dotnet "$cli" history bars "$cache" ESZ2023 2023-11-14T12:00Z 2023-11-14T12:05Z --minutes 5 --at 6 --check
```

Registration scans the immediate folder for `*.dbn.zst` files. It records file metadata and reads DBN headers, leaving unspecified ends null. Declared bounds describe the extract. Only completed events establish trade coverage. If more than one recording maps the requested symbol on that day, select one with `--source PATH`. Register again after adding or moving recordings.

Each explicit load prepares the missing series for the day. Progress and warnings go to standard error. Ctrl+C cancels work. Standard output contains JSON lines with row batches followed by the request summary. Check the exit status before accepting a complete result. A quiet or missing trade interval includes an empty batch. The summary identifies the recording, instrument, compressed SHA-256 revision, last verification time, completed position, confirmed ranges, cache use, original bytes read and timings. Use `--summary` to consume every row without printing batches.

## Range and cursor contract

The adapter's [LocalMarketData](../src/TauTick.Adapters.Databento/History/LocalMarketData.cs) implements [IHistoryReader](../src/TauTick.MarketData/History.cs). Pass a `HistoryRequest` to `GetTradesAsync` or `StreamTradesAsync`. For `GetBarsAsync` and `StreamBarsAsync`, also pass a `TimeSpan`. Snapshots collect the same owned batches that streams return. Choose a batch size from 1 to 65,536 rows. The revision, cursor and visible coverage repeat on each batch. Use the last batch for final cache use, byte counts and warnings. It can contain zero rows when a repair finishes after the last matching trade.

- Use a nonempty half-open UTC range within the recording's UTC day. Trades use exact exchange nanoseconds and retain source order, both clocks, quality and publication identity. Request endpoints use .NET ticks. Bars include each whole UTC candle intersecting the range. Use those aligned edges to retrieve its trades. M1 is the default. M5, M15, M30, H1 and H4 roll up compatible minute versions on demand.
- Omit `AsOfRecord` for the latest publication. For a replay read, copy the completed record into the immutable request once. The CLI equivalent is `--at RECORD`. Zero returns the initial state, an interior record selects the preceding completed event, and a cursor beyond the last event is rejected. Cursors are local to the selected recording, revision and contract. This command does not control a replay session.
- The [time-bar rules](time-bars.md#publication-and-clocks) apply to prices, closure and corrections. A separate event clock indexes source positions, the exchange watermark and confirmed coverage through each publication, including events with no trades. The reader clips the merged coverage ranges at that boundary. A gap can leave an interval closed with unknown volume. EOF alone cannot close a bar. A truncated event fails preparation.
- Each priced minute stores successive OHLCV versions tagged with the completed record and pre-event watermark. At a requested cursor the latest visible version per minute supplies the prices and volume. A parent is corrected only if its end was already reached before a contributing publication. Reading candles never opens the execution file.

## Verification and recovery

The first load computes SHA-256 on the compressed source. Each preparation hashes the bytes again as the adapter decodes them. The digest and metadata must match before the validated temporary files can be published. SQLite commits the references together. An interrupted preparation can be retried. No operation edits the original.

Normal reopens check length, last modification time and read access on the underlying file, including when a symbolic link points to it. Changed metadata triggers verification. Identical bytes reuse the entry. A new digest selects a separate revision and produces a warning. A same-size edit with a restored timestamp can evade this fast check. Use `--check` to force a new digest and inspect every block of the requested series and its clock. A digest mismatch disables metadata-only reuse immediately. This persists across restarts even if the new header is unreadable or preparation fails. The next online load must verify the recording before reusing or preparing either series. When the original is offline an ordinary load can reuse valid cached data with a warning and its previous verification time. Fresh verification and missing detail require the named recording.

Files are keyed by format and calculation versions, revision, mapped symbol, instrument ID and series. Each has a fixed identity header and a checksummed index of Zstandard blocks. Execution blocks hold up to 512 prints with minimum and maximum exchange times, including out-of-order prints. A normal read validates the header and index, then reads and verifies overlapping blocks only. The reader quarantines an entry that fails an integrity check. It tries one rebuild of a missing or damaged file against the selected revision. A failed repair ends the request. Retry after restoring the original. A lock or permission error on a cache file stops the current read and leaves the entry available for retry once access returns. Back up the recordings separately. The catalog is local working state.

Preparation holds at most one day's 1,440 candle accumulators, the current event (limit 1,048,576 prints), up to 65,536 coverage ranges and bounded blocks and indexes (262,144 blocks per file, 4,096 clocks or 512 series rows per block). Exceeding a limit stops preparation. Cross-file routing of late trades, rollover, sharing concurrent builds, eviction, pinning and UI integration remain [design work](local-market-data.md).

## Linux validation and timings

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
