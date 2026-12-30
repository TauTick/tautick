# Read candles and trades across daily recordings

The headless `history` command, [Research window](research-workspace.md) and regular charts use the same local reader for daily Databento GLBX.MDP3 MBO recordings. The command needs no desktop session or network connection after building. Desktop’s [synthetic recipes](workspace.md#generate-synthetic-data-offline) bypass this catalog.

## Regular chart overviews

[Import MBO or CSV…](workspace.md#browse-several-daily-recordings) looks up or registers each selected file individually in `TauTick/history` under local application data. Research can use those registrations. A regular chart passes the exact paths as `HistoryRequest.SourcePaths` and requires a readable original for each. The picker can reuse a verified header. After contract selection the adapter checks each live file against its last verified identity, length, modification time and change time. A new or uncertain match requires hashing the compressed bytes. [Verification and recovery](#verification-and-recovery) describes these checks and the explicit `--check` option. Missing originals and changed saved revisions require recovery, even when a prepared copy or another recording for that date is available. For a single verified recording, the saved year can still resolve an abbreviated symbol if a sibling definition disappears. A conflicting definition blocks restore.

[ReadChartHistory](../src/TauTick.Adapters.Databento/History/ChartHistory.cs) holds one selection while it reads the shared M1 series. New M1 entries include checksummed coverage, publication and contract evidence plus the final completed clock. This lets a regular overview use them even if the event clock file has been evicted. A quiet day can use the clock summary alone. Older compatible caches use the clock index and last block to establish the final cursor. For each exchange day it uses the final version of each selected recording’s minute contribution. The same projection as the final history read combines prices, coverage, closure and corrections. Opening another pane or restarting can reuse compatible series. Each chart retains M1, M5, M15, M30, H1 and H4 in memory. A timeframe change needs no file access. The [M15 comparison](workspace-validation.md#cached-overview-measurements) favored deriving wider bars from the selected minute contributions over storing separate combinations of revisions. Only the complete result replaces the current chart.

For a single recording, selecting a replay range or restoring playback loads the completed record before each 15-second boundary from the indexed clock on a worker. If necessary the adapter rebuilds the clock against the accepted revision. A saved Overview can show its selected UTC interval without this scan. The worker verifies its saved record numbers before starting playback, stepping or seeking. Conflicting saved group copies still require recovery checks. Opening candles alone opens no execution series. [Range replay and footprint detail](workspace.md#replay-a-recorded-range) verify the original revision again when requested. Regular overviews and their timelines bypass the separate recorded-day cache used in [decoder comparisons](replay-workflow.md#portable-checks). [Validation and limits](workspace-validation.md#shared-history-in-regular-charts)

## Calendar selection

The [regular chart calendar](workspace.md#open-a-chart-by-date) calls [RecordingCalendars](../src/TauTick.Adapters.Databento/History/RecordingCalendar.cs) on the shared inventory, including direct registrations. It reads stored headers, catalog evidence and current file stamps. It never enumerates source folders or reads DBN content. Changing contracts and months uses the same snapshot. A later manual scan or load can change the next snapshot. A matching clock or saved M1 overview can supply checked coverage, gaps and quiet intervals. Cached M1 availability is independent of original availability. Neither a header nor a cache entry alone proves continuous coverage.

The picker groups outright mappings by raw symbol and instrument ID. When a symbol has several mappings, search requires an explicit source choice. Each selection uses one ID across all days. It can start at different recording years for reused short codes. A range can cross month and year boundaries. Stale headers, ambiguous mappings and inaccessible originals cannot supply a choice. A changed recording with a freshly registered header needs verification on load.

**Expiry.** Four-digit symbols identify their own maturity. For abbreviated codes, [CalendarObservation](../src/TauTick.Adapters.Databento/History/CalendarObservation.cs) first checks matching definitions from the selected directories with each recording’s receipt cutoff. Browsing can consult checksummed catalog evidence while the known definition files retain their stamps. New siblings are discovered only on explicit load. Conflicting applicable definitions block the selection. The same rules apply to identifiers that recur decades later.

Without a matching definition the first compatible expiry is provisional. The earlier of the declared start and the first checked exchange event locates the interval between possible expirations of the same suffix. For October 2026, ESZ6 points to December 2026 and ESH7 to March 2027, independently of today’s date. The [product lifetime rules](../src/TauTick.Adapters.Databento/README.md#price-increments) supply the expected expiration when no source expiration exists. An explicit source lifetime or a late publication can refine the provisional month on first load. A matching lifetime can identify an exchange event before expiration even when the definition arrives after expiration. This applies both to full-day recordings and to recordings that start at expiration. The definition must arrive before the exclusive receipt cutoff. A newly registered revision can use a cached definition covering the header start for preview. If activation falls inside the recording and the only compatible maturity was reported after expiration, the header alone cannot place the first trade. The date remains selectable for provisional verification. Opening rechecks actual exchange activity against the lifetime. A definition covering only the earlier event supplies no tick for the receive window. A tick superseded before the recording started cannot conflict with the opening tick. Receive time alone never verifies a decade.

The loader repeats automatic resolution with current definitions and checked activity, including on clock and M1 cache hits. Only a preview with neither an applicable definition nor a checked day can change maturity on open. A verified month anchors the entire range, including any newly selected unchecked recordings. If the evidence now identifies another maturity, opening fails and the user can review a fresh selection. All sources must agree. Actual activity must fit the lifetime, and the selected start cannot cross another possible maturity. If unchecked days straddle a possible rollover, or a checked snapshot has neither activity nor a definition, confirm a verified year. If first discovered on load, reopen the selector to confirm. An explicit year still has to fit the suffix and lifetime. Without activity, the recording start must fit. An accepted year is reusable for the same verified revisions and choices subject to fresh checks. Restore always checks the saved year. Direct file imports retain their [separate unresolved-year behavior](workspace.md#replay-a-recorded-range).

**Availability.** The inventory retains the exact raw coverage, quiet ranges and uncovered intervals. The MBO reader starts coverage at the declared start. Only a channel loss can leave a hole before the observed exchange boundary, including before the first covered span or after the last one. The calendar uses checked event times and same-channel notices from the stored clock or M1 overview. It separates the interruption from the unconfirmed remainder to the declared end. A pending notice does not advance candle closure. A quiet covered span or a short EOF tail alone never proves loss. A caller supplying a versioned exchange schedule can distinguish fully closed intervals. The regular workspace supplies no schedule and makes no closure inference from weekdays. A solid mark means usable checked coverage without a proven interruption. Partial, unchecked and missing marks describe different evidence. None fills a missing interval or changes a candle.

`RecordingCalendar.Preview` takes inclusive UTC receive dates, an optional confirmation and a path or omission per competing day. `Reopen` reconciles the accepted paths and revisions with this snapshot. It preserves empty days even if a single new recording is now available. If any accepted path, mapping or revision cannot be verified, the saved selection remains visible as unavailable. A missing original cannot silently become an omission or be replaced by a different catalog entry. `ReadChartHistory` checks the previewed stamps and selected headers against the verified originals. The same projection and midnight correction rules apply as for direct files. The workspace stores the inclusive dates in `CalendarDates` alongside the exact path and revision list, instrument, year and timeframe. Empty leading and trailing days extend the chart extent without adding bars. Restore never reselects from the current catalog. [Regression and native evidence](workspace-validation.md#recording-calendar)

## Manual folder scans

The [Data Library](workspace.md#data-library) calls [LocalMarketData.AddFolder and RescanFolders](../src/TauTick.Adapters.Databento/History/FolderDiscovery.cs) on a worker. AddFolder remembers the normalized absolute directory before scanning it. The existing RegisterFile and RegisterFolder calls share registrations but do not add folder preferences. Nothing watches these directories.

On Windows, direct opens, folder scans and Research share one registration across case variants of the same absolute path. The catalog indexes existing spellings without rewriting saved origins, pins or cursors. The library displays the name found by the latest scan. A case-only rename can advance the file change time and require verification on load. Linux keeps case-distinct paths separate. On both platforms, separate paths remain separate candidates even when they contain identical bytes.

Each scan lists immediate `*.dbn.zst` files except sibling definitions. The adapter compares the open file's identity, length, modification time and change time with the shared registration. A match reuses even a header-only entry. A new or stale entry needs a stable header read. A failed header check invalidates the metadata shortcut and reports the individual path. Scanning neither hashes recordings nor decodes events, reads definition records, creates series or evicts data. The [verification rules](#verification-and-recovery) still apply on load. Old verified revisions and pins retain their existing lifetimes.

Each fully enumerated folder publishes its results and accepted headers in one SQLite transaction. Rows compare against the previous manual scan, falling back to existing registrations on first discovery. A missing row requires a completed directory listing. Loss of directory access or cancellation records the attempt and keeps the previous file list. Other completed folders remain committed. A later successful scan replaces the report. FolderInventory reads the saved results with current registered headers without opening originals. The catalog orders overlapping attempts by their start observations. Cancellation is cooperative between files, compressed reads and registration writes. A blocking filesystem call must return first.

Desktop stores folder paths in `TauTick/folders.sqlite` under local application data, outside the rebuildable `TauTick/history` directory. Scan reports and registrations live in `history/history.sqlite`. A rebuilt catalog shows the remembered locations pending a manual rescan. Deleting the history directory would also discard its pins. Library callers can supply a separate `folderDatabase` path or keep preferences in the catalog by default. [Synthetic regression tests](../tests/TauTick.Adapters.Databento.Tests/FolderDiscoveryTests.cs)

## Cache maintenance

The [Data Library](workspace.md#manage-cache) uses [PreviewCache and ManageCache](../src/TauTick.Adapters.Databento/History/CacheMaintenance.cs) separately from folder discovery. The preview opens SQLite read-only and inspects catalogued files and lease availability. It never visits the source folders or runs writer recovery. A null folder includes every registered path, including direct opens. An explicit recording list narrows the scope, even when empty. Folder matching uses the immediate parent directory and the platform’s path comparison.

- **Count physical entries once.** The [inventory](../src/TauTick.Adapters.Databento/History/CacheInventory.cs) groups verified copies by compressed revision, raw symbol, instrument ID and series. It includes known prior revisions at a path. Unverified copies have no proven association. The estimate sums eligible file lengths, excluding SQLite, lock files and protected data. The live total can change after the preview.
- **Include entries without a recording path only in Whole library.** A prior writer could replace a path’s verification while retaining files from the earlier revision. A null folder and null recording list include these entries even when no registrations remain. `CacheItem.Paths` is empty and `CacheResult.Path` is an empty string. Check can validate a current-format file on its own. Clear still requires ownership and protection checks. Rebuild requires an exact verified source.
- **Protect damaged catalog entries.** The stored revision, symbol, instrument ID and series must reproduce the complete filename for the corresponding format. Both checksums must be 32-byte SQLite blobs, coverage must be text and the damage flag must be an integer zero or one. A mismatch excludes the entry from reclaimable bytes, discovery evidence and reads. A known revision that reproduces the name can identify the recording for reporting only, including on the first check of a new copy. A writer rechecks the fields before recovery, replacement, clearing or eviction, even if the row ID has stayed the same. A disputed binary still counts toward disk usage. Other eligible entries remain manageable.
- **Keep contributions with their publishing recording.** Exchange dates come from checked first-publication metadata where available. A late print can contribute to the previous day’s candles. Its clock, executions and minute versions belong to the later revision. Chart loads recombine contributions across the selected recordings. There is no separate cached multi-day rollup to invalidate. A [pin](#share-reads-and-keep-a-range-offline) on the earlier minute protects its required later files too.
- **Check integrity.** Stream the compressed bytes through SHA-256 and the [MBO reader](../src/TauTick.Adapters.Databento/DatabentoMboReader.cs) even on a metadata hit. Check the header, record framing, publisher, receive day, mapped order fields and event endings. A truncated record or unfinished event makes the original unreadable. Compare the open handle with the live path. In one catalog transaction, check the latest verified identity and observation order before accepting the verification. A conflicting hash disables metadata reuse and retains the last identity. Only an explicit load can accept a new revision.
- **Recover an older catalog.** A header change can leave only a path and digest in `previous_recordings`. When there is no newer verification for that path, preview shows a single prior digest with its verification time unknown. Check and rebuild compare against that digest. Multiple prior digests have no recorded order. Even a match with one of them requires opening the intended recording before retrying.
- **Recover a failed import.** An older writer could record a digest before decoding failed. If Check confirms a malformed payload, it finishes hashing the compressed bytes on the same stable handle. Only a matching rejected digest loses its role as a recovery identity. Discovery keeps its invalidated stamp and original verification time. Preview and rebuild use the same prior-revision rules as for an older catalog. A failure to access the file or a different unreadable replacement cannot disqualify the last verified revision.
- **Check newly identified copies in the same pass.** First verification can connect an apparently unprepared recording to existing series. Resolve those associations for the selected paths and check each physical file once, including shared files. Validate current-format catalog metadata, header, index and all blocks, bypassing memory block hits. Quarantine damaged entries. Report source failures and cache damage separately. Checking performs no repair and adds nothing to a pending clear or rebuild.
- **Legacy files.** Preview recognizes format-one identities even before catalog migration. Its estimate includes eligible files under the same ownership, sharing, pin and reader rules. The current reader cannot validate or publish format-one series. Check verifies any associated originals and reports the skipped files. Clear removes the old entries without creating rebuild requests. Open a chart to prepare the current format. Both formats can coexist for the same recording.
- **Clear cache.** Remove only the previewed, owned files under the writer and exclusive use handles. Recheck the generation, file identity, registrations, sharing and pins at mutation. Keep current-format revision and series keys in SQLite so an explicit rebuild can restore cleared entries. Clearing leaves folder preferences, workspaces, [research references](research-references.md) and original bytes alone.
- **Rebuild.** Verify only recordings associated with eligible series. Decode each requested series from an exact verified revision, using the [normal staging and validation path](../src/TauTick.Adapters.Databento/History/HistoryLoad.cs). Reserve space for the staged bytes without evicting other days. Validate the staged index and payload, recheck the original and protection, then replace one file at a time. Canceling or failing a stage retains the prior file. Completed files stay published. Refresh the preview before retrying.
- **Retry an interrupted rebuild.** Preview inspects pending publication records without changing the catalog or files. If a cleared series has an unfinished file with the expected identity, Check explains the interruption. Choose **Rebuild** to retry. The writer rechecks the preview, ownership and protections before reclaiming the unfinished file. An unknown file at that path stays protected.

Clear and rebuild skip files needed by a verified copy outside the selection, a disk pin or an active reader. A regular chart retains disk leases for its clock and M1 files until replacement or close. Active reads keep their existing leases. Check the per-entry reason and retry after closing the chart or including the other copies. A mismatched recording cannot rebuild an older revision. Restore an exact copy for that revision or explicitly load the new recording. [Regression coverage](../tests/TauTick.Adapters.Databento.Tests/CacheMaintenanceTests.cs) · [Native checks](workspace-validation.md#cache-maintenance)

## Try the bundled synthetic recording

From the repository root in Bash, with the [.NET 10 SDK](../README.md#installation) installed, run the following commands. Each invocation starts a new process. The temporary directory holds the SQLite catalog and derived files.

```bash
dotnet build src/TauTick.Replay -c Release
cache=$(mktemp -d)
cli=src/TauTick.Replay/bin/Release/net10.0/TauTick.Replay.dll
dotnet "$cli" history register "$cache" tests/TauTick.Desktop.Tests/Fixtures
dotnet "$cli" history list "$cache" ESZ2023
dotnet "$cli" history bars "$cache" ESZ2023 2023-11-14T11:59Z 2023-11-14T12:02Z
dotnet "$cli" history bars "$cache" ESZ2023 2023-11-14T12:00Z 2023-11-14T12:01Z --seconds 15 --batch 2
dotnet "$cli" history trades "$cache" ESZ2023 2023-11-14T12:00Z 2023-11-14T12:01Z --batch 2
dotnet "$cli" history bars "$cache" ESZ2023 2023-11-14T12:00Z 2023-11-14T12:05Z --minutes 5 --at 6 --check
```

Registration scans the immediate folder for `*.dbn.zst` recordings, skipping sibling `*definition.dbn.zst` files. It records file metadata and reads DBN headers, leaving unspecified ends null. Declared bounds describe the extract. Only completed events establish trade coverage. For competing recordings, inspect the [selection](#select-and-inspect-recordings) or choose one with `--source PATH`. Register again after adding or moving recordings.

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

For a new browse through the last selected day, use `--through 2026-11-26` in place of `--cursor "$cursor"`. To choose another event against the current catalog, use `--at RECORD --recording PATH SHA256` with a local closing record and that file’s `source.Segments[].Origin`. Add `--first-day YYYY-MM-DD` to include earlier recordings. This creates a new selection. Only the final recording is fixed. For earlier days the reader can try another matching recording if the first clock proves empty. To reproduce a saved read, pass the entire returned cursor.

Saved research uses a separate [portable dataset identity and durable reference store](research-references.md). Pass the same `source.Cursor` to `research save --cursor` to capture an inspected position. This is required when compatible recordings compete for a day. Local history cursors below remain path-sensitive.

## Range and cursor contract

The adapter's [LocalMarketData](../src/TauTick.Adapters.Databento/History/LocalMarketData.cs) implements [IHistoryReader](../src/TauTick.MarketData/History.cs). Pass a `HistoryRequest` to `GetTradesAsync` or `StreamTradesAsync`. For `GetBarsAsync` and `StreamBarsAsync`, also pass a `TimeSpan`. Snapshots collect the same owned batches that streams return. Choose a batch size from 1 to 65,536 rows. The revision, cursor and visible coverage repeat on each batch. Use the last batch for final cache use, byte counts and warnings. It can contain zero rows when a repair finishes after the last matching trade.

Use a nonempty half-open UTC range. Trades use exact exchange nanoseconds and retain source order, both clocks, quality and publication identity. Request endpoints use .NET ticks. Bars include each whole UTC candle intersecting the range. Use those aligned edges to retrieve its trades. Pass `TimeSpan.FromSeconds(15)` for execution-based candles. For example, a request from 12:00:14 to 12:00:16 returns both whole intervals starting at 12:00:00 and 12:00:15. A print at 12:00:14.999999999 belongs to the first, and one at 12:00:15 belongs to the second. M1 is the CLI default. M5, M15, M30, H1 and H4 roll up compatible minute versions on demand.

- **Browse.** The catalog selects recordings mapping the raw symbol, ordered by UTC receive day. By default it considers the days intersecting the query. A range touching the last UTC minute also checks the following day for a midnight publication. To include arbitrarily delayed prints through a later recording, pass the inclusive `ThroughDay` (`--through`). It can also restrict the last minute to its own day. No delay bound is assumed beyond the selected recordings.
- **Replay.** Set `HistoryRequest.AsOf` to the returned `Source.Cursor` to inspect a smaller range at that position. It carries the first selected day, final recording path, SHA-256 revision, completed record and a digest over the contract and every ordered recording path and revision. The reader includes earlier selected recordings, clips the cursor file to its preceding completed event and excludes all later files. The saved cursor must include `Record`. An explicit zero means before that file’s first event. A record beyond the final event fails. A saved cursor also fails if the selection changes, including when a non-final input is replaced. Browse again to use the new revisions.
- **Single recording.** `AsOfRecord` (`--at RECORD` alone) and `SourcePath` (`--source PATH`) keep the original file-local behavior on one UTC day. A cursor captured with `--source` remembers that explicit file choice. Pass it with `--cursor` alone to retrieve trades even if another recording maps the same day. An unqualified record is ambiguous across days and is rejected. The command never advances a replay session.
- **Provenance.** `Source.Segments` lists the selected files in order with declared bounds, verified revision and time, visible event, clipped coverage, cache status, original bytes, warnings and series blocks read. `Source` reports the cursor file, combined coverage and request totals. For multiple recordings, `PublishedTrade.Origin` qualifies both the print and publication records. Use `Source.Contributors(bar)` for the segments that supplied the candle’s visible prices and volume, even when their confirmed coverage falls outside it. Multi-recording bars carry zero-based indexes in `Contributors.Segments`. An unpriced bar has no print contributors. `TimeBarInterval.CorrectionOrigin` qualifies the latest correction record. For one file the source itself gives the identity. `OriginalBytesRead` counts compressed MBO content, including header reads. The total includes header checks for other symbols, potential overlaps and mapping conflicts. It also counts verification reads of candidates that lost the comparison. Those candidates have no segment in the result. It excludes SQLite, derived series and sibling instrument definitions.
- **Identity.** Each selected receive day contributes one recording. Each must unambiguously map the same instrument ID. Multi-file loads apply the [outright, maturity, lifetime and tick checks](historical-candle-generation.md#multi-day-workspace-import) using selected activity and matching definitions from the selected folders. Multi-file loads require completed events from recordings whose declared bounds overlap the requested interval or included trading sessions. A recording outside those bounds can map the contract without publishing events for it. This includes earlier days retained by a narrowed cursor and later days checked for corrections. It remains in the verified selection, passes the same mapping and identity checks, and contributes neither prints nor coverage. Its cursor position is zero. If the year remains unresolved, the selection cannot span a possible expiry, including during quiet coverage before the first event. No maturity is inferred from filenames and a single-symbol request never rolls.

### Select and inspect recordings

Use `RegisterFile` for one recording or `RegisterFolder` for a directory. Both read headers and file metadata only. `Discover("ESZ2023")` and `history list CACHE ESZ2023` show the registered mappings, receive bounds, schema, supported series and catalog status. Omit the symbol to list all mappings. Discovery never prepares a file. It distinguishes missing originals from changed metadata and reports the last verified revision separately. Re-register after moving or adding files.

- `CoverageChecked` requires saved clock evidence. Until then, empty coverage and gaps mean unknown. `Coverage` lists confirmed exchange intervals. `Quiet` identifies covered portions of 15-second buckets with no published trades in this recording (minute buckets on older clocks). A later file can still correct a quiet interval. `Gaps` lists unconfirmed holes and tails out to a known declared end. Receive bounds alone cannot establish exchange coverage.
- Automatic selection uses **one recording per UTC receive day**. Mixing two copies by exchange timestamp could double count events, split a publication or discard corrections. Resolve one compatible instrument ID across the days. Among usable inputs, prefer a candidate that can publish completed events for the instrument over one verified to have none. For a file-local position the reader seeks each prepared clock to the last completed event at or before that record. Only detail and coverage visible at that completion enter the comparison and the reported overlap. A clock ending before the requested position cannot satisfy the read. An offline clock can be sufficient before the first matching print. If a clock proves empty or ends before the requested position, the reader tries each remaining viable alternative at most once before returning any rows. An explicit recording or saved selection never switches to an alternative. An empty later file can still establish that no correction arrived after a roll. The remaining tie breakers are verified overlap, evidence of a visible completion at the requested position, declared overlap (up to midnight for an unknown end), available prepared detail, an online original and finally the ordinal path. A new browse can change as the catalog learns more. Selection uses available evidence without decoding every candidate to compare them. Once selection finishes, rejected headers and comparison metadata are eligible for memory reclamation even while the stream remains open.
- Use `SourcePaths` for an explicit list of registered inputs in the selection, at most one per receive day. Use `SourcePath` or `--source` for a single day. Omitted days and holes remain uncovered. Each segment reports `Origin`, `SelectionReason`, declared bounds, coverage and the physical `Series` needed. A clock alone can establish that there are no visible contributions. With `--check`, a recording on an included receive day also needs the requested series, even for a quiet interval or record zero. The reader accounts for that cost when it ranks recordings. The supported input here is daily GLBX.MDP3 MBO. No minute price series supplies executions.
- New cursors include `Selection.Origins`, the ordered paths and revisions. The same selection survives registration of another same-day recording, even when narrowing to one minute or using a [reopened research cursor](research-references.md#headless-contract-and-ownership). Exact selections filter the catalog before decoding headers. Only those paths participate in verification. Older cursors still check the selection digest. If their earlier choices cannot be recovered, the read fails rather than substituting a new revision.

### Share reads and keep a range offline

```csharp
var library = new LocalMarketData(cacheDirectory);
library.ConfigureCache(new HistoryCacheOptions(MemoryBytes: 64L << 20,
    DiskBytes: 20_000_000_000, FreeSpaceReserveBytes: 2_000_000_000));
var pin = await library.PinAsync("overview", request, TimeSpan.FromMinutes(1), cancellation);
var pinned = pin.Request();
var bars = await library.GetBarsAsync(pinned, pin.Interval!.Value, cancellation);
```

`PinAsync` consumes the request before saving its name, instrument, interval, series and cursor in SQLite. Omit the width for trades. Use `Pins()` after restart and `Unpin(name)` to release protection. Reusing a name replaces the selection on successful publication. A short selection protects entire daily files, including necessary clocks. M1 and higher widths share minutes, while 15 seconds and trades share executions. `DiskUsage()` counts the protected bytes once. Pinning preserves gaps. Use `pin.Request()` to restore the saved distinction between a complete recording and a position limited to the last completed event. Only the complete recording includes trailing channel notices. Pins created before that distinction was stored retain the explicit event limit. The pin saves the verified input headers, revisions and resolved instrument separately from live registration. Use `pin.Request()` to select that named pin's definitions. Two pins can have the same MBO cursor and different tick sizes if a sibling definition changed. A drill-down from a named pin retains its definitions across timeframes. Protection still covers only the pinned series and period. An ordinary Research chart resolves definitions independently of existing pins. Reuse its exact cursor and series for the pinned period or a subrange, even if a different recording has since occupied the path. Ordinary browsing follows the current registration. If the catalog has verified a different revision at that path, the pinned read warns that it is using the saved data even when length and modification time match. A pin cannot repair offline corruption or restore the original. A full integrity check still requires the original.

Readers of the same absolute cache directory in a process share ordinary verification, construction and repair. An explicit integrity check opens and hashes its own view of the original because equal length and modification time cannot rule out replacement during another check. Readers that verify the same revision can still share preparation and repair. Each wait has independent cancellation.

Repairs share work only for the same failed generation of a clock or series. A new failure after publication starts a separate repair, even if the previous writer is still reporting completion. The writer releases its lock before notifying listeners. If a reader sees that another writer has already replaced its failed generation, it reopens the current entry before deciding whether a rebuild is needed.

If a registered recording takes the place of a required cache file between publication and the next open, the read stops and names the conflicting path. Repair and eviction leave that recording untouched. Keep recordings outside the cache directory. To recover from a conflict, register the recordings in a fresh cache.

A shared repair can use an online copy from another reader with the same verified revision, even if the reader that supplied it cancels. The worker checks the compressed digest and the metadata of the open file. If its path disappears or changes during decoding, the reader invalidates metadata reuse for that path. The validated bytes still belong to the requested revision. If reading or verifying the input fails, the worker discards the whole attempt before trying another offered copy of that revision. It never combines partial decodes. A caller bound to a path receives an error if its input fails verification. A [portable research reference](research-references.md#headless-contract-and-ownership) can use any freshly verified copy of the exact revision until it exports a local cursor.

The clock and requested series can share one decode, including for an integrity check at record zero. If space runs short, the writer drops the optional series first so readers needing only the clock can finish. It rechecks demand during validation and after waiting for the publication lock. If the last reader needing that series leaves, the writer discards its staging and can still publish the clock. Leaving the final wait stops the worker and cleans staging. Once the writer has validated the files still needed under the final lock, publication finishes as one unit. The worker reports progress through the initiating reader. Each consumer independently applies its cursor to immutable bytes. Dispose streams when finished, including after a partial read.

The default RAM target is one sixteenth of the runtime's available memory, clamped to 16–256 MiB. `MemoryUsage` charges a shared entry once, estimates managed metadata from serialized sizes and counts index and decoded payload bytes. A block reserves its decoded size before the read starts. Other readers of that block wait for the same result. Reads and decompression for unrelated blocks can proceed concurrently. A failed fill releases its charge and permits a retry.

A request longer than 24 hours can otherwise replace the whole cache with the tail of a scan. The reader retains up to a quarter of the target for execution and minute blocks used only by these longer requests. A shorter read promotes a shared block to the regular cache. Under pressure the reader evicts idle scan blocks first, then regular blocks, then routing metadata and clock seeks, in least-recently-used order within each group. Active entries can exceed either target. An evicted buffer can go directly to a same-size fill only after the last reader releases it. `ReleaseUnusedMemory()` drops all idle entries.

Snapshots, per-request projection and decoder buffers, temporary build state and runtime overhead also contribute to process memory. Measure the process separately. Segment `BlocksRead` counts logical series blocks, including memory hits. `MemoryUsage.BlockReads` and `IndexReads` count successful shared cache fills, excluding staging and full integrity checks. See the [repeated scan measurements](shared-history-validation.md#repeated-scan-comparison).

Limits apply to the live library in this process. Supply overrides again on restart. The default disk limit is 100 GB, with a separate 1 GB free-space reserve. The writer accounts for published binary lengths and staged output, including replacement space. It checks available space at block and index reservations and again before publication. Other programs can still allocate space between filesystem checks.

Before renaming files the writer records new names in SQLite. Once it holds the final write transaction, it verifies the complete set of staged files against the identities of the files it wrote, their indexes and every compressed block hash. This can delay other catalog writers. A replacement during the lock wait stops publication before any rename. The writer also checks identity and change time before each rename and confirms the destination identity before committing.

Before creating a staging file, the writer records its GUID and expected series name in `staging`. It flushes the identity header when it starts the file. Disk accounting and the next writer can recognize abandoned output by that record and the matching binary header even if the new recording has never been accepted. Older `<guid>.tmp`, `history-<guid>.tmp` and unpublished series can also be identified by headers matching current or previous verified mappings. A filename or publication record alone cannot establish ownership.

For a replacement, the writer records the previous and incoming file identities in `replacing` before the rename. The same SQLite transaction that publishes the new index digest clears the intent. Until that transaction commits, the backup belongs to the prior entry. The next writer, or a read before it takes its leases, [restores the prior file](../src/TauTick.Adapters.Databento/History/HistoryRecovery.cs) if the target is missing or still holds the identified replacement. Recovery verifies the backup against the catalog and leaves an already restored file in place. An active lease, a registered original or an unidentified occupant can delay recovery for that file. Repair, eviction and backup cleanup preserve the pending entry.

After all validation callbacks finish, the writer rechecks each staged file's reserved length, identity, index digest and compressed block hashes before publishing any file. This extra pass reads the staged output without decompressing it again. The writer checks identity and length again at the rename and relinquishes the temporary name immediately after a move or discard.

Repair, eviction and retired-file cleanup check the current bytes against the committed identity. A matching header establishes ownership. A truncated header must retain at least four matching bytes and the entire remaining prefix must agree. With a damaged header, a checksummed nonempty block index can independently establish ownership. An empty index cannot. With less evidence, **Manage cache** identifies the disputed cache path and protects the file. Leave originals in place. Only if you can independently confirm that the occupant is derived cache data, move that file outside the cache, preview again and rebuild. If unsure, leave the file alone and register the originals in a fresh cache.

An unidentified replacement at a committed path still counts toward the limit. Registering an original at a previously committed path excludes it from both cache charges and prepared data. Both version 1 and version 2 binaries count toward the limit. SQLite, coordination files, originals and saved observations are separate.

Readers reserve clocks and the series needed at their cursor, including known dependencies of later segments. Rollover streams reserve the selected dependencies of all contracts before preparing the first leg. A completed leg releases its reservation. Disposing the stream releases all pending reservations. On a cold read, protection starts before publication and continues for each required series until the reader finishes. A clock-only read leaves unused executions eligible for eviction. If a repair replaces a file still open in another reader, the writer keeps that version under a separate name and charges its length. The next writer reclaims it after the last handle closes. Under pressure the writer tries eligible files by filesystem access time with name as a tie-breaker. If pins or active reads prevent reclamation, the operation reports insufficient space. Increase the budget, free space or release readers and pins before retrying. Eviction preserves registered revisions and the research store.

### Trading sessions and contract rolls

The [calendar](../src/TauTick.MarketData/ExchangeCalendar.cs) takes a name, version, time zone, weekday hours and optional exceptions keyed by trading date. An absent weekday or null exception is closed. An hours exception can shorten a session. An open at or after the close falls on the preceding local date. Boundaries convert separately to UTC, so elapsed duration follows daylight saving. Skipped or ambiguous boundary times require an explicit schedule adjustment. `TradingDate(instant)` uses half-open sessions and returns null outside trading hours. Supply the actual exchange schedule and holidays for the period.

The [session reader](../src/TauTick.Adapters.Databento/History/SessionHistory.cs) accepts a first trading date, an exclusive end date and ordered `FuturesRoll` entries. For example, `[new FuturesRoll(first, "ESZ2023", 2023), new FuturesRoll(rollDate, "ESH2024", 2024)]` changes the contract at the first included opening on or after the specified trading date. Supply increasing dates and maturities for one product. The adapter checks each declared contract year against the symbol, lifetime and definition evidence. Session trades retain the resolved instrument of their recording. A priced session bar reports the tick size only when its contributing recordings agree on a known tick. A definition received too late to certify the opening tick leaves it unknown. There is no inferred roll date or price adjustment.

Every leg searches the same UTC receive days, starting with the opening of the first included session. The exchange-time filter stays specific to each leg. For example, an incoming trade executed at midnight can appear in the previous recording with an unreliable receive timestamp. Its position there also determines its order relative to an outgoing correction. The incoming cursor retains that recording.

The default publication cutoff includes the UTC receive day of the last session’s final instant, plus the usual next-day lookup when that session touches the last UTC minute. Set `throughDay` to an inclusive UTC date to include still later corrections or to specify the exact last receive day. It must cover the final session. Earlier legs can therefore use publications from after their roll while retaining their original exchange-time bounds.

Selection, detail requirements and reported coverage use the [included session intervals](../src/TauTick.Adapters.Databento/History/HistoryWindow.cs). A holiday recording stays in the publication sequence. When replaying only a later session, ordinary trade and bar reads retain the holiday origin and check its identity without requiring a completed event during the closure. Its clock can confirm that no detail is needed even if there were trades during the closure. A late print for an included session still requires its execution or minute data and contributes in the original publication order. The usual cross-day contract evidence checks apply before using offline clocks.

- `StreamDailyBarsAsync` returns the dated contract, session and one bar for its actual UTC span. Whole-minute boundaries allow the projection to use the indexed M1 versions. Closure and corrections use the session end. `GetSessionBarAsync` takes the exact session range and can use a saved cursor or explicit selection.
- `StreamSessionTradesAsync` scans each contract in publication order and filters executions by exchange nanoseconds. A late publication can refer to an earlier trading date. For a shared receive day the reader merges the contract streams by completed event and print position within each recording. Independent recordings have no common record numbers, so the first leg using each recording determines their order that day. Each row retains the dated contract, source, print and completed event. Each contract has its own cursor within the shared cutoff. Missing coverage remains visible in the batch source. A leg without a matching source fails with the symbol and selection error.

[Tests for cancellation, pins and discovery](../tests/TauTick.Adapters.Databento.Tests/SharedHistoryTests.cs) · [Overnight and rollover fixtures](../tests/TauTick.Adapters.Databento.Tests/SessionHistoryTests.cs) · [Measured overlap and restart behavior](shared-history-validation.md)

### Finding a late print

A header describes receive time. It cannot rule out a trade executed earlier. Each recording’s checksummed clock metadata indexes the first publication for every exchange minute and 15-second interval containing trades, including intervals outside its UTC day. The reader checks the selected clocks before opening individual series. An unprepared later recording may require a clock scan to establish whether it contributed. Once indexed, a 15-second interval with no visible contribution needs no execution file from that recording. Older version 2 clocks still work. With only a minute index, a print elsewhere in the minute can require checking that recording’s executions. This lookup uses the same source selection on cold and cached reads.

The [time-bar rules](time-bars.md#publication-and-clocks) apply across files. The reader clips each file’s confirmed ranges at its completed event before merging them. A later event can advance the watermark and close a bar without proving coverage. Missing days, unobserved tails and channel gaps retain unknown coverage. An unpriced interval has zero volume only with complete coverage. EOF cannot close a bar. A truncated event fails preparation.

For a resolved research selection, `HistorySource.Contract` reports a tick size only when it holds across the recordings. A later or partial definition can still constrain the selection through `HistorySource.TickConstraint`. For tick-dependent requests, `HistoryRequest.ExpectedTickSize` checks the chart setting against that evidence before returning results. Named pins preserve it. Portable reopen derives it from the saved definitions and verified recording windows.

The clock metadata also records the first completed event and any exchange timestamp still pending from channel notices at EOF. That pending time stays invisible at record zero in the next recording. Its first completed event can close a candle using the notice. Only a later publication can correct a candle closed by that event.

For 15-second candles the reader uses the same indexed files as `history trades`. It aggregates visible executions in source order, preserving exchange nanoseconds. The clock metadata records the first publication that corrected each locally closed 15-second interval. A print in the event that first crosses the interval end is on time. A later publication can correct that interval while M1 is still open. Since the watermark never moves backwards, the last visible publication is a local correction exactly when it reaches or passes that first correction record. The reader also checks preceding recordings and pending notices across midnight. With older metadata it looks up the completed clock just before the last visible publication instead. No separate 15-second series is stored. If detail is missing and the original is offline, the error names the recording. Cached M1 and higher timeframes remain available without opening execution files.

Every priced minute stores successive OHLCV contributions with its publication record, pre-event watermark and first and last exchange nanoseconds. At every width the latest visible contribution per recording enters the candle once. Earlier source order wins a tie for open and later order wins for close. For M1 and higher timeframes the reader combines the preceding recordings’ watermark with the local pre-event watermark to decide whether the publication corrected that timeframe. An M1 correction need not correct an open M5.

### Reading the final version of a minute

During preparation the writer keeps the newest version of each priced minute pending. When a new contribution arrives, it writes the superseded version. At the end it writes the pending versions and saves the first block containing them in the checksummed M1 catalog metadata. The first such block can also contain earlier versions. Each minute retains its original publication order, including ties.

At the final completed event of a recording the reader can skip all earlier blocks. An earlier cursor still reads overlapping version blocks and selects the last visible contribution per minute. In a multi-day selection only the cursor recording can need this earlier history. Integrity checks still inspect every block. Repair can repack an older file, so a failed M1 read restarts the daily calculation for that recording. The projection replaces each contribution by minute before emitting any bars for that day.

## Verification and recovery

The first load computes SHA-256 on the compressed source. SQLite orders checks before they read the original. If two checks finish in reverse order, the older result cannot overwrite the newer verification or restore a shortcut invalidated by that check. Each preparation hashes the bytes again as the adapter decodes them. The digest and metadata must match before the validated temporary files can be published. SQLite commits the finished entries for each recording together. Cancellation discards staging files. Retry reuses completed entries, including a clock prepared before requesting more detail. Replacing a recording selects new contributions and recalculates dependent candles on read, including neighboring days. Other daily files remain reusable. No operation edits the original.

Every fresh verification saves the identity, length, modification time and change time of the open file that supplied the digest. This applies to ordinary loads, explicit integrity checks and research reads, even when they overlap. The adapter reads the device, inode and available birth time on Linux and the volume and file ID on Windows. The filesystem must provide file identity and change time. Normal reopens check read access and compare this metadata on the underlying file, including when a symbolic link points to it.

Older catalog entries missing identity or change time need one verification on the next online read. An unchanged digest reuses the prepared data. An invalidated digest needs a successful decode or matching preparation before the reader reinstates verification. A saved chart that rejects a replacement before preparation leaves its invalidated verification time unchanged. Subsequent unchanged reads can skip the original content. While the original is offline, ordinary headless reads can use compatible cached data with a warning. Regular charts require the original.

Verification reads the header again from the same open file after hashing. If a replacement has detached that file from its path, an ordinary reader can finish only after confirming the digest again on the same stable handle. This distinguishes a rename from a rewrite followed by a rename. Research path binding still requires a live match. If the header fails to decode or the file changes in place during this check, the catalog drops the metadata shortcut even if the digest matched the previous revision. Discovery reports the available file as changed until a successful check. An older failure cannot invalidate a newer verification.

Discovery, source selection and later reads compare the saved metadata across processes. A replacement with a distinct identity or an in-place edit that advances change time invalidates reuse even when length and modification time are restored. An active reader can finish with its verified bytes. A rename can also advance change time and cause an extra verification.

Header-only registration stores the file identity, length, modification time and change time from the open recording. Discovery marks a stale registration as `Changed` before the first full read. An older header without change time needs a refresh unless a matching verification already supplies it. Registration still reads only the header.

Within the selected UTC days the reader also checks metadata for recordings previously mapped to other symbols. It rechecks changed headers before excluding a candidate or reporting a conflict. When the contract mapping or declared bounds disagree with the registered header, the catalog disables reuse of the previous verification even if another recording wins selection. It preserves the digest for recovery. If an inaccessible candidate was mapped to another symbol, an ordinary read uses its last registered mapping. The progress log and `Source.Warning` name that file because its current mapping could overlap the selection. It contributes no segment. A malformed replacement header fails the request. A failed file registration, folder scan or candidate header check invalidates the affected path's metadata shortcut in SQLite. The next online read rechecks that header even if the length and timestamp match the registered values. Explicit `--source` selection limits the check to that recording.

The verified headers determine the instrument ID. A verified replacement on the same UTC day updates discovery even if it no longer maps the requested symbol. The old request then fails, and an ordinary request for the new symbol can use the updated registration. A conflicting digest disables reuse of a header-only registration until the reader checks the header again. All selected files must agree before the reader prepares any series. This lets a restored recording on the same UTC day reuse its cached revision without re-registration, including when selected with `--source`. Register again if a recording moves to a different UTC day. Changed metadata for a selected input triggers verification. Identical bytes reuse the entry. A new digest selects a separate revision and produces a warning.

Verification applies to the whole recording. When checking a new digest or forcing verification of a multi-contract recording, the reader validates records and event endings for every mapped instrument before accepting the revision, even on a hit for the requested series. An unreadable second contract prevents the first from certifying the file. This can add a decode pass during verification. Ordinary warm reads with matching metadata still reuse the verified revision without reading the original.

Metadata checks depend on the filesystem reporting a distinct change time for an in-place edit. Use `--check` to refresh candidate headers and sibling definitions, force a new recording digest and inspect every block of the requested series and its clock. When compatible recordings compete, the reader checks each previously verified candidate before ranking coverage and preparation cost. With `--check` this includes hashing those originals, even if they lose the comparison. The selected file uses that same verification. A new revision can use only its own prepared clock. Header-only candidates still need no full scan unless selected. The check fails if any candidate header is unavailable, even when it previously mapped to another symbol.

A digest mismatch disables metadata-only reuse immediately. If the file then disappears during verification, callers that observed a different revision fail the request instead of falling back to the prior cache. This persists across restarts even if the new header is unreadable or preparation fails. The next online load must verify the recording before reusing or preparing either series. When the original is offline a headless load that permits offline access can reuse valid cached data with a warning and its previous verification time. Fresh verification and missing detail require the named recording.

An ordinary load accepts a new digest after it can use the prepared data or successfully decode the recording. If the requested symbol disappeared, the reader validates the payload before accepting the new mapping. A decoding failure leaves the last verified revision available for recovery across rescans and restarts. Publication records which path owns each prepared revision. The original observation order controls updates to the verified identity, so a late load can leave reusable files without displacing a newer verification.

SQLite retains timestamped instrument definition updates for each contract and folder, including conflicting evidence. Each definition file uses the same identity, length, modification time and change time checks as a recording header. After decoding, the reader checks both the decoder's open handle and the current path against that inventory. This detects a symlink redirected only during the open. Older inventories without change time refresh when online. An ordinary read can still use intact evidence when the files are offline. When the reader cannot list a folder, it warns and applies the same receipt cutoffs to the saved evidence. It checks any reachable files in the saved inventory and stops if they have changed. An explicit `--check` requires access to the directory listing. Disconnecting a folder cannot clear a known conflict. A broken link to a previously inventoried definition uses the saved evidence with a warning if the remaining files are unchanged. An unknown broken link stops the request. Offline reads also fail when some definitions are missing and others have changed. If a folder is offline and has no intact inventory for the contract, restore the folder and run a multi-file load. Separate single-file reads do not verify cross-day identity. Research sets `HistoryRequest.ResolveContract` to apply the definition checks to individual outright recordings as well. A pin keeps the resolved identity with the original input headers.

The multi-day reader uses format and calculation version 2. Older v2 clocks whose first completed event is after record one need the original once to check for preceding channel notices. Those notices can delay a publication and change when candles close. TauTick rebuilds that clock and preserves the pin and prepared series. Other v2 clocks remain usable offline. Missing correction or final-block indexes select the original lookup paths. To measure both optimizations on an existing library, register the recordings in a new empty cache and prepare it with this build. A normal reopen leaves valid older entries alone. Pre-v2 entries remain separate and need preparation on first use. Files are keyed by format and calculation versions, revision, mapped symbol, instrument ID and series. Each has a fixed identity header and a checksummed index of Zstandard blocks. Execution blocks hold up to 512 prints with minimum and maximum exchange times, including out-of-order prints. On a miss the reader validates the header and index, then reads and verifies overlapping blocks only. Memory hits require the same file key, catalog generation, digest, file identity, length, modification time and change time. An integrity check bypasses these memory hits. The reader quarantines an entry that fails an integrity check. It tries one rebuild of a missing or damaged file against the selected revision. A failed repair ends the request. Retry after restoring the original. A lock or permission error on a cache file stops the current read and leaves the entry available for retry once access returns. Back up the recordings separately. The catalog is local working state.

Projection combines one UTC day of bars at a time. The stream retains the selected recordings’ coverage and publication indexes, daily contributions and output batch. Readers share checked binary indexes and immutable decoded blocks. Each open file reuses a compressed block buffer. The caller owns returned rows. A snapshot additionally collects every row in the range. Preparation holds at most 65,536 distinct exchange minutes per recording with a pending M1 version and up to four first-publication and four first-correction entries each, the current event (limit 1,048,576 prints), up to 65,536 coverage ranges and bounded blocks and indexes (262,144 blocks per file, 4,096 clocks or 512 series rows per block). Exceeding a limit stops preparation. The [desktop Research window](research-workspace.md) displays provisional prefixes while the full projection is prepared.

## Linux validation and timings

### Cached query performance

The [Parquet and DuckDB comparison](history-research-evaluation.md#opening-history-and-seeking) measures the subsequent merged reader against an isolated alternative, including short requests during background searches.

TAU-45 compared the merged reader at `b3d89ef1f25c5001cef40e7c7432c3fa10a869f6` with the uncommitted changes based on it, on 21 December 2026. Both used the [same 26 ESZ6 recordings](#multi-day-history), including the ordered revision digest there, and ended at record 4,494,423 of 26 November. Ubuntu 24.04.5 x64, six Intel Broadwell virtual CPUs, 11.7 GiB RAM, .NET SDK 10.0.116, runtime 10.0.16, Release. Originals and temporary caches were on the same ext4 QEMU virtual disk. No OS page-cache flush. A restart means a new process with an existing cache. Windows, physical drives and cold-disk behavior remain unverified.

#### Reproduce the comparison

Use Bash, Git, jq and the private recording directory from the [sample guide](sample-data/README.md#verify-a-local-daily-mbo-recording). Run from the repository root. The [study client](../scripts/history-study/Program.cs) uses the public reader from each build. It checks row counts, cursor equality, cache hits, zero original content bytes and the absence of execution opens for M1. Use a fresh cache for each build. Keep outputs private because summaries include local paths.

```bash
set -euo pipefail
out=$(mktemp -d)
mkdir -p "$out/base/scripts/history-study"
git archive b3d89ef1f25c5001cef40e7c7432c3fa10a869f6 | tar -x -C "$out/base"
cp scripts/history-study/{HistoryStudy.csproj,Program.cs,packages.lock.json} "$out/base/scripts/history-study/"
dotnet build src/TauTick.Replay -c Release
cli=src/TauTick.Replay/bin/Release/net10.0/TauTick.Replay.dll
for build in base changed; do
  root="$out/base"
  if [[ $build == changed ]]; then root=$PWD; fi
  dotnet restore "$root/scripts/history-study" --locked-mode
  dotnet build "$root/scripts/history-study" -c Release --no-restore
  study="$root/scripts/history-study/bin/Release/net10.0/HistoryStudy.dll"
  dir="$out/$build-results"
  mkdir "$dir"
  cache="$dir/cache"
  dotnet "$cli" history register "$cache" "$TAUTICK_DATABENTO_DIR" > "$dir/register.json"
  dotnet "$study" "$cache" - prepare-minutes 0 > "$dir/m1.json"
  dotnet "$study" "$cache" "$dir/m1.json" prepare-detail 0 > "$dir/detail.json"
  jq -r '.source.Segments[].Origin.Revision' "$dir/m1.json" | sha256sum
  for kind in clock m1 trades; do
    stat -c %s "$cache"/*."$kind".bin | awk -v kind="$kind" '{n+=$1} END{print kind,n}'
  done
  stat -c %s "$cache/history.sqlite"
  dotnet "$cli" history bars "$cache" ESZ6 2026-10-28T00:00Z 2026-10-29T00:00Z \
    --through 2026-10-28 --summary > "$dir/single.json"
  dotnet "$study" "$cache" "$dir/m1.json" verify 0
  for test in short hour shift switch day minutes month; do
    n=11
    case "$test" in day|minutes|month) n=5;; esac
    DOTNET_TieredCompilation=0 dotnet "$study" "$cache" "$dir/m1.json" "$test" "$n" > "$dir/$test.jsonl"
  done
  DOTNET_TieredCompilation=0 dotnet "$study" "$cache" "$dir/single.json" short 11 > "$dir/single.jsonl"
done
dotnet "$study" "$cache" "$dir/m1.json" retained 0
```

Preparation uses runtime defaults. Cached timings disable tiered compilation on both builds to limit code changes during short runs. Each scenario starts a fresh process. Each timed request creates a new stream and opens its own catalog. The consumer counts and discards batches, retaining only the latest source diagnostics. Times begin before the reader call, after loading the saved cursor. They include initialization inside the reader, source checks, projection and enumeration, excluding process launch and summary serialization. Allocations are process-wide managed byte deltas. Peak is the highest process working set sampled after a request, including runtime overhead. There are no timing thresholds in tests.

#### Why change the reads

On 28 October alone, the original 15-second reader read 114 MB of clock data alongside 11.5 MB of executions for a UTC day. The reader looked up the clock before the last visible publication of each priced interval, often decompressing an entire block for one record. On M1 the reader decoded 520,118 cumulative versions to emit 1,440 intervals. The final state of each minute was interleaved with earlier versions for replay.

Separate managed stack samples used dotnet-trace 10.0.750501 and the `dotnet-sampled-thread-time` profile, exporting Speedscope files. The following totals in milliseconds include startup and repeated requests. They estimate time on the sampled call paths, including waits. They do not sum to elapsed time. Count a nested block decode under `At` as clock time, and attribute parsing and aggregation outside the file reader to projection.

| Single-day baseline, CLI | Catalog selection | Catalog entry lookup and JSON | Index read | Clock lookup | Series block read and decode | Series row iteration | Candle projection |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 15 s, 3 reads | 225 | 208 | 11 | 7,183 | 1,194 | 314 | 307 |
| M1, 12 reads | 221 | 237 | 23 | 30 | 2,170 | 699 | 739 |

Trace a cached day in a separate run. Use the CLI from the build being profiled and its corresponding cache. For the M1 profile replace `--seconds 15 --repeat 3` with `--minutes 1 --repeat 12`. To inspect read system calls on Linux, run the second command with the study client. Count successful opens and reads by file suffix. Each derived file has three reads for the footer, header and index. Compare the remaining offsets and sizes with the 64-byte index entries. Each starts with the little-endian offset (8 bytes), compressed length and row count (4 each) and minimum and maximum keys (8 each).

```bash
dotnet-trace collect -o "$dir/day.nettrace" --format Speedscope --profile dotnet-sampled-thread-time -- \
  dotnet "$cli" history bars "$cache" ESZ6 2026-10-28T00:00Z 2026-10-29T00:00Z \
    --through 2026-10-28 --summary --seconds 15 --repeat 3
strace -ff -qq -yy -s 0 -e trace=openat,pread64,read -o "$dir/short.trace" \
  dotnet "$study" "$cache" "$dir/m1.json" short 0
```

The [sparse correction index](#finding-a-late-print) removes the per-candle clock lookups. The [grouped M1 versions](#reading-the-final-version-of-a-minute) avoid decoding superseded history when the cursor includes a whole file. Both keep exact replay positions and avoid a persisted 15-second price series. The clock still dominates disk use. Compacting it would require separate evidence on preparation and random access.

#### Cached I/O

Each open reads one complete derived index. Counts below are per request on a fresh process, with identical recording revisions. The switch rows split one alternating pair. Every selected original was opened once for metadata and contributed zero content bytes. M1 opened no executions. Execution offsets and compressed lengths matched the blocks whose bounds overlapped the requested range. For example, the short query read 79,586 compressed bytes from seven of the daily execution file’s 1,016 blocks.

| Window | Clock opens before / after | Clock blocks before / after | Series opens | Series blocks before / after |
| --- | ---: | ---: | --- | ---: |
| 15 s, 15 minutes, single-day cursor | 2 / 1 | 16 / 1 | 1 execution file | 7 / 7 |
| 15 s, 15 minutes, month cursor or switch | 27 / 26 | 41 / 26 | 1 execution file | 7 / 7 |
| 15 s, hour | 27 / 26 | 77 / 26 | 1 execution file | 21 / 21 |
| 15 s, UTC day | 27 / 26 | 2,074 / 26 | 1 execution file | 1,016 / 1,016 |
| M1, 15-minute switch | 26 / 26 | 26 / 26 | 1 M1 file | 7 / 2 |
| M1, month | 26 / 26 | 26 / 26 | 26 M1 files | 31,437 / 80 |
| 15 s, month | 52 / 26 | 60,872 / 26 | 26 execution files | 31,437 / 31,437 |

Shifted windows used six or seven execution blocks on both builds. For the 15-second month, compressed clock block reads dropped from 3,427,960,349 to 735,823 bytes. Execution block reads stayed at 361,858,660 bytes. SHA-256 comparisons of CLI row batches (1,024 rows, summary excluded) matched across builds for the M1 month and the first UTC day of 15-second candles. Both passed the noon check at the month cursor, including when opening the other build’s cache. All 60 complete intervals grouped into the same 15 complete M1 candles with 8,096 contracts.

#### Preparation and disk usage

One initial read per series per build, with separate empty caches. Registration took 516 ms before and 552 ms after. M1 prepared all clocks and minutes together. A fresh process then prepared executions for all 26 recordings at the saved cursor. The preparation column ends at publication of the last series. First and full times include preparation. The two builds prepared their own caches concurrently. The timing runs used independently prepared caches. For each build all 78 catalog index and metadata checksums and derived file lengths agreed between the timing and preparation caches. Other study activity shared the VM, including profiling, independent preparation and tests. Time through execution preparation rose by 14.5 seconds. That stage still decodes every original and validates every output block. One concurrent run cannot distinguish a preparation regression from machine load. The faster subsequent projection more than recovered the difference.

| Request | Build | Preparation (ms) | First batch (ms) | Full (ms) | MBO bytes | Allocated MiB | Peak MiB |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| M1 month | Before | 679,014 | 679,661 | 685,907 | 16,195,317,546 | 77,572 | 112.5 |
| M1 month | After | 670,540 | 670,831 | 671,335 | 16,195,317,546 | 49,367 | 111.8 |
| 15 s month | Before | 243,750 | 247,361 | 332,778 | 8,095,954,798 | 49,924 | 129.7 |
| 15 s month | After | 258,235 | 259,040 | 268,381 | 8,095,954,798 | 30,567 | 112.7 |

For M1 each build opened and validated 26 staged clocks (108,481 blocks) and 26 staged M1 files (31,437 blocks). Preparing detail added 26 staged execution files (31,437 blocks). These validation reads are additional to the query I/O above. Buffer reuse reduces cumulative allocation during validation. Allocation measures bytes produced over the whole run, including short-lived objects. It can greatly exceed the live heap.

| Cache component, file lengths in bytes | Before | After |
| --- | ---: | ---: |
| Clocks | 6,046,286,582 | 6,046,286,582 |
| M1 | 222,519,517 | 223,408,172 |
| Executions | 363,871,564 | 363,871,564 |
| SQLite | 4,632,576 | 4,632,576 |
| Total | 6,637,310,239 | 6,638,198,894 |

The new order changes M1 compression, adding 888,655 bytes across the month (0.013% of the cache). Row counts are unchanged. The new metadata fit within the same SQLite page count.

#### Restart and warm reads

All ranges start on 28 October. Use noon UTC for the short window and hour, midnight for the day and 30-day month. Shift advances the 15-minute window by one minute per run. Switch alternates M1 then 15 seconds at noon. Its first 15-second read follows M1 in the restarted process. Each later leg measures a single switch. Only the single-day row uses the 28 October cursor. All others use the saved month cursor.

Times are milliseconds. Run zero gives first batch / full result on restart. The two warm columns give median / nearest-rank p95 for first batch and full enumeration respectively. With these sample sizes p95 is the slowest warm run. Short, shifted, hour and switch requests used 16-row batches and 11 warm runs per case and width. Day and month requests used 1,024 rows and five warm runs. Allocation is the warm median in MiB. Peak is the maximum across the process in MiB.

| Request | Build | Restart first / full | Warm first median / p95 | Warm full median / p95 | Allocated | Peak |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| 15 s, 15 min, single day | Before | 642.1 / 657.1 | 38.2 / 45.2 | 38.4 / 45.5 | 8.8 | 72.6 |
| 15 s, 15 min, single day | After | 612.3 / 624.1 | 9.6 / 12.8 | 9.8 / 13.0 | 1.6 | 70.2 |
| 15 s, 15 min, month cursor | Before | 1,097 / 1,114 | 203.7 / 278.1 | 203.9 / 278.3 | 65.5 | 101.2 |
| 15 s, 15 min, month cursor | After | 1,046 / 1,059 | 216.0 / 242.0 | 216.2 / 242.2 | 35.4 | 86.6 |
| 15 s, shifted | Before | 1,242 / 1,255 | 219.3 / 278.4 | 219.6 / 279.0 | 66.1 | 107.8 |
| 15 s, shifted | After | 1,154 / 1,165 | 171.7 / 195.4 | 171.9 / 195.6 | 35.4 | 87.3 |
| 15 s, hour | Before | 1,326 / 1,336 | 242.8 / 332.6 | 243.4 / 333.5 | 75.9 | 106.9 |
| 15 s, hour | After | 1,016 / 1,027 | 156.2 / 190.8 | 156.6 / 191.2 | 35.7 | 87.3 |
| 15 s, UTC day | Before | 3,607 / 3,624 | 2,717 / 2,860 | 2,720 / 2,864 | 661.3 | 101.2 |
| 15 s, UTC day | After | 1,370 / 1,401 | 432.0 / 453.1 | 437.0 / 455.8 | 41.6 | 107.0 |
| 15 s, month | Before | 4,142 / 102,413 | 2,834 / 3,103 | 90,743 / 93,128 | 18,052.4 | 118.2 |
| 15 s, month | After | 1,389 / 11,575 | 432.5 / 542.9 | 10,499 / 11,059 | 169.8 | 105.5 |
| M1, month | Before | 1,313 / 8,138 | 464.6 / 600.8 | 6,873 / 7,444 | 1,534.0 | 105.0 |
| M1, month | After | 1,056 / 1,248 | 150.2 / 192.6 | 241.8 / 302.7 | 62.1 | 91.9 |
| Switch to M1 | Before | 1,077 / 1,088 | 175.2 / 267.4 | 175.3 / 267.6 | 59.4 | 112.0 |
| Switch to M1 | After | 1,227 / 1,242 | 152.9 / 214.1 | 153.1 / 214.3 | 35.3 | 89.8 |
| Switch to 15 s | Before | 370.6 / 370.9 | 223.9 / 262.6 | 224.2 / 262.8 | 65.6 | 112.0 |
| Switch to 15 s | After | 248.2 / 248.5 | 152.8 / 222.8 | 153.0 / 223.1 | 35.4 | 90.4 |

Warm medians met the provisional targets for one hour (under 200 ms), one day (under 500 ms), the M1 month (under 1 s) and each switch (under 200 ms). Restart timings include JIT and initialization. The first switch to M1 took longer on restart even with fewer blocks. The UTC day’s process peak also rose by 5.8 MiB despite the fall in allocations. These single-process high-water marks include runtime and GC behavior. They do not measure bytes retained by the chart or reader alone.

The fixed 15-minute window missed the 100 ms target. Its first comparison even showed a slower median despite fewer clock reads. To check variation, repeat the `short` command three more times per build, alternating which build runs first. Across all four processes per build (44 warm requests each), median / p95 went from 208.5 / 278.3 to 162.4 / 232.5 ms. This includes the first comparison. The same seven execution blocks at a single-day cursor took 9.8 ms after the change. Every month request still checks all 26 revisions, reads and verifies the clock indexes and decodes the publication maps. A separate sampled trace of 24 revised short requests attributed about 3.5 s to catalog entry lookups including JSON, 1.1 s to reading and checking indexes, 0.45 s to clock lookups and 0.19 s to catalog selection. These fixed costs outweigh decoding seven execution blocks. A stored 15-second price series would leave those checks in place.

The larger improvements exceeded run-to-run variation here. The slowest revised warm month read took 11.1 s for 15-second candles and 303 ms for M1, versus 82.5 s and 6.27 s respectively for the fastest warm baseline runs.

The separate `retained` run forced a full collection while the revised stream was suspended after 1,024, 87,040 and 172,800 intervals. The live managed heap was 9.3, 10.5 and 9.2 MiB. Holding the full snapshot through collection gave 31.0 MiB. These process-wide samples include the reader and runtime. They support the daily projection bound and exclude native allocations. The [month stream test](../tests/TauTick.Adapters.Databento.Tests/MultiDayHistoryTests.cs) cancels after the first batch before a later execution file opens, then retries at the same cursor.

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
