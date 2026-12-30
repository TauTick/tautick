# Databento file adapters

`DatabentoMboReader` streams one local Zstandard-compressed GLBX.MDP3 MBO daily
file through the managed DBN codec. It resolves the contract from dated symbol
mappings and translates CME records into ordered updates for recorded-day preparation and book replay. The reader checks each available MBO index timestamp (`ts_recv`) against the file’s UTC day before selecting the instrument. Exchange time (`ts_event`) determines candle membership and replay pacing. A trade received after midnight can retain a previous-day exchange timestamp. [Offline command and event contract](../../docs/replay-workflow.md#offline-replay-command)

For research replay, the first selected row identifies the instrument’s channel. If earlier records on that channel flagged a loss, the reader rewinds the verified private copy once and streams those notices in original record order. This avoids collecting an unbounded prefix while the channel is unknown. Ordinary history preparation retains only the initial loss and timing constraints needed for aggregate coverage.

On a recorded-day cache miss, MarketData streams those updates to aggregate completed trades, confirmed coverage and replay boundaries. The cache stores the compressed revision, selected contract and 15-second intervals alongside the first and last observed file index timestamps and whether every record has a reliable index. Version 7 added the crossing event for each boundary. Version 8 added the earliest and latest non-snapshot exchange times from the selected instrument, excluding channel notices from other instruments. Version 9 includes initial same-channel gap notices in the exchange watermark at the first completed event. The first open rebuilds older entries under a new key. [Headless cache and replay checks](../../docs/replay-workflow.md#portable-checks) · [Production day import on Linux](../../docs/historical-candle-generation.md#production-day-import-on-linux)

For [regular historical charts](../../docs/local-history.md#regular-chart-overviews), [ReadChartHistory](History/ChartHistory.cs) checks the selected paths, revisions and contract against the shared history catalog. Saved revision mismatches stop preparation of the changed recording. Matching file metadata permits reuse of verified M1 contributions and their final publication context. A single file supplies range boundaries from its indexed clock for range selection and playback. The workspace keeps sequential replay and on-demand footprint preparation on the verified recording.

## Local history

The [folder discovery API](History/FolderDiscovery.cs) adds manual, incremental inventory to the same registrations. See [manual folder scans](../../docs/local-history.md#manual-folder-scans) for storage, cancellation and header reuse.

The separate [maintenance API](History/CacheMaintenance.cs) previews registered paths and their prepared series by revision. A check reads each selected recording through its final event and validates newly identified shared files in the same run. [Cache maintenance](../../docs/local-history.md#cache-maintenance) covers verification, explicit clearing, legacy files, staged rebuilds and the protection checks repeated at publication.

[LocalMarketData](History/LocalMarketData.cs) registers daily headers and serves bar and execution requests across recordings through a separate SQLite catalog and indexed files. Each recording’s clock indexes exchange minutes and 15-second intervals containing trades so a narrow query can find late publications without opening every execution file. The reader supplies indexed executions and completed clocks to MarketData for 15-second bars. M1 and higher timeframes use saved minute versions. The history catalog also stores matching definition updates to check the selected contract when a recording folder goes offline. The [command guide](../../docs/local-history.md) describes the range contract, source checks, recovery and Linux measurements. This path does not use or change the recorded-day replay files.

The [shared reader](../../docs/local-history.md#share-reads-and-keep-a-range-offline) coordinates preparation and repair, caches immutable indexes and data, and supports persistent pins. [Session reads](../../docs/local-history.md#trading-sessions-and-contract-rolls) use explicit exchange calendars and trading-date rollover rules. Portable research adds verified relocation and a separate durable observation store. Exported cursors retain every selected path and revision. [Save, inspect and reopen](../../docs/research-references.md)

## Minute CSV

`DatabentoMinuteCsvReader` implements the shared `IHistoricalBarReader` contract.
It reads one outright futures contract from a local Databento **GLBX.MDP3
OHLCV-1m CSV** into a complete immutable `BarDataset`. CSV parsing uses the
base class library and the shared `TauTick.MarketData` contracts.
See the [shared contract guide](../../docs/development.md) for the model boundary.

## Call the reader

```csharp
using TauTick.Adapters.Databento;
using TauTick.MarketData;

// A full contract year from known source metadata, not the filename or today's date.
IHistoricalBarReader reader = new DatabentoMinuteCsvReader(contractYear: 2025);
await using var input = new FileStream(localPath, FileMode.Open, FileAccess.Read,
    FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
BarReadResult result = await reader.ReadAsync(input, Path.GetFileName(localPath), token);
if (result is BarReadResult.Success accepted)
{
    BarDataset dataset = accepted.Dataset;
    // The desktop can supply this stable snapshot to the chart on its UI thread.
}
```

The parameterless reader keeps the recorded symbol and ID when the decade is unresolved. Four-digit symbol years resolve directly. A caller with a verified full year can use the explicit constructor, which checks the suffix. The workspace also looks beside the recording or CSV for files ending in `definition.dbn` or `definition.dbn.zst`, matching those suffixes case-insensitively. A GLBX.MDP3 instrument definition must match publisher, raw symbol, ID, month code and year suffix. Regular MBO charts reject conflicting definitions, including on a single file. Direct imports can retain an unresolved abbreviated year when matching evidence is absent. The [chart calendar](../../docs/local-history.md#calendar-selection) also considers the selected historical period and checks the provisional expiry against verified activity and lifetime. The recording date and the contract month are independent.

The local contract resolver also reports when a short outright has only its year
missing. Desktop uses this distinction for explicit same-recording replay groups.
Conflicting applicable maturities and unreadable definition files do not qualify.

For regular MBO overviews, `FuturesContract.HistoryDefinitions` collects the
chosen contract’s matching updates across all selected directories once per
open or restore. It applies the recording window separately for each day, so
an update received after that window cannot change the earlier day’s result.
Same-time updates share precedence regardless of directory or selection order.
The multi-file importer checks increments for the resolved month even when
an additional definition has an invalid month. An increment that applies for
part of a day can conflict with another day’s increment. Only a constant
increment verified throughout every recording can label the chart. The
calendar can identify a late trade from a lifetime reported after expiry
but before the exclusive recording cutoff. The recording can begin at
midnight or at expiration. If the header precedes activation and the only
overlapping definitions identify one valid maturity reported at or after
expiry, an unchecked revision can await verification on open. The definition
must cover the actual exchange event. A decoded snapshot alone cannot
establish a late trade. The definition cannot certify an increment outside
its effective receive interval.

### Price increments

The stream-only CSV reader sets a 0.25-point fallback for the outright roots ES
and NQ, including short year suffixes. Other roots keep an unknown tick until a
matching definition supplies one. For ES and NQ, a definition without an
expiration can apply at most through the scheduled market opening on the third
Friday of its delivery month. This upper bound rules out an expired decade
without choosing the contract year from the input date. [CME ES rules 35802.C/G and 35803.A](https://www.cmegroup.com/rulebook/CME/IV/350/358/358.pdf) · [CME NQ rules 35902.C/G and 35903.A](https://www.cmegroup.com/rulebook/CME/IV/350/359/359.pdf)

For other futures, the adapter requires a source expiration to carry a
definition beyond its stated contract month. For example, an open-ended
December 2013 definition for `CLZ3` cannot supply a tick for November 2023
or obscure a matching December 2023 definition. An explicit source expiration
can establish coverage beyond the month in the raw symbol. [Databento definition fields](https://databento.com/docs/schemas/instrument-definitions)

For local files, Desktop checks the decoded sibling definitions
even when the full year is known. A constant tick uses the outright definition's
positive `min_price_increment` in billionths of a point. The adapter resolves
the time-ordered updates for each matching maturity independently. Exactly one
maturity must apply, with the same tick from the opening through the exclusive
end. Each definition covers its portion up to the next update. An extension
received before expiration can preserve continuity. A gap, deletion or conflicting
update breaks it. A correction that retires an older maturity cannot supersede a
different contract. Definitions received after the input are excluded. Without recording
bounds, the sibling lookup can resolve maturity only. Missing opening evidence with an in-range update,
conflicting ticks, undefined increments, deletions and variable tick rules leave
the tick unknown. If a sibling fails partway through decoding, matching records
already read still count as conflicting evidence. An incomplete file alone
cannot establish the maturity or a constant tick. The fallback applies when there is no applicable matching
definition. MBO definition lookup covers both the declared bounds and every
observed receive index. For daily MBO files without a declared end, a complete receive
index bounds the lookup at the last record. When any receive index is missing
or flagged unreliable, the tick must stay constant through the rest of the UTC
file day. The displayed exclusive end stays unknown. Chart drawing uses this
resolved identity for the overview and replay.
[Databento definitions](https://databento.com/docs/schemas/instrument-definitions) · [Point-in-time increments](https://databento.com/blog/tick-sizes-and-values)

The input stream belongs to the caller and remains open on success, failure and
cancellation. Reading starts at its current position; nonseekable readable streams
are supported. `sourceName` is only a provenance label. The reader opens no files
and disposes its own text wrapper with `leaveOpen: true`. Opening errors belong to
the caller; errors while reading become structured I/O failures. Keep the stream
exclusively available until the awaited operation finishes, then dispose it.

Both parsing and I/O run in a worker task, including when a memory stream completes
reads synchronously. The reader has no mutable per-read state and can be reused
with separately owned streams. It checks cancellation before work, while reading
and scanning fields, between records and before publishing. Cancellation throws
`OperationCanceledException` with the caller's token; it is never an import failure
or successful partial dataset. The underlying stream must cooperate with canceled
asynchronous reads to interrupt pending I/O promptly. No background read is abandoned.

## Supported input

The header must contain exactly these ten case-sensitive names, each once; order
may vary:

```text
ts_event,rtype,publisher_id,instrument_id,open,high,low,close,volume,symbol
```

* UTF-8 with an optional BOM; LF, CRLF and CR line endings; an optional final line
  ending. CSV fields may be quoted, with doubled quotes for embedded quotes and
  line endings inside quotes. The tokenizer preserves those characters, then the
  field's schema decides whether they are valid. It does not trim values or skip
  blank records. Each decoded field is limited to 4096 characters.
* `rtype` must be **33**, the one-minute schema. `publisher_id` must be **1**,
  mapping to dataset **GLBX.MDP3** and venue **GLBX**. Other schemas/publishers fail,
  including a change after valid rows. These mappings follow Databento's
  [OHLCV schema](https://databento.com/docs/schemas/ohlcv) and
  [publisher definitions](https://github.com/databento/dbn/blob/main/rust/dbn/src/publishers.rs).
* `instrument_id` is an unsigned 32-bit decimal integer. Its original text is
  retained. The single-dataset reader requires the same identifier text and symbol throughout. `ReadContractsAsync` groups multiple contracts for selection and validates each contract’s source order. `symbol`
  is an uppercase alphanumeric root, a standard futures month letter
  (`FGHJKMNQUVXZ`), and one, two or four year digits. Generic/continuous symbols,
  spreads and options are unsupported. A resolved maturity uses the first day of the contract month. See [price increments](#price-increments) for the tick source.
* `ts_event` is an ISO UTC timestamp (`yyyy-MM-ddTHH:mm:ss`, optional 1–9 fractional
  digits, then `Z` or `+00:00`). Fractions finer than 100 ns must be zero beyond
  the seventh digit; no precision is rounded away. One-minute bars must start on
  a UTC minute boundary. Numeric epoch timestamps and nonzero offsets fail.
* OHLC fields are exact decimal prices with optional leading sign, digits and an
  optional decimal point/fraction. No locale grouping, exponent, whitespace, NaN
  or missing value is accepted. Values outside .NET `decimal`'s exact range or
  precision fail; insignificant trailing fractional zeros are allowed. **No DBN
  integer scaling is applied.** Negative, flat and doji prices are valid when
  `low <= open/close <= high` holds.
* Volume must be an integer in `[0, Int64.MaxValue]`. Zero is known zero; a missing
  field is never substituted with zero. Out-of-range or fractional values fail.
* Rows must be strictly increasing with unique starts and representable interval
  ends. Missing minutes remain gaps. The reader never sorts, deduplicates or fills.

Coverage is the first start through the last bar's exclusive end, with the shared
`HasGaps` flag. It describes available data, never a complete trading session.
The dataset preserves source identity (`Databento`, `GLBX.MDP3`, `ohlcv-1m`, source
label, source instrument ID) and retains the original CSV symbol.

## Errors

The first useful error returns `BarReadResult.Failure`, which has no dataset:

| Kind | Examples |
| --- | --- |
| `Format` | Bad header/CSV/UTF-8, unsupported schema/publisher, missing fields, nonrepresentable number or timestamp |
| `Validation` | Empty file or header-only file, invalid OHLC/negative volume, unsupported or inconsistent instrument, invalid minute alignment, duplicate/out-of-order starts |
| `Io` | An `IOException` or `UnauthorizedAccessException` during stream reading |

Errors carry a one-based **physical line** (including the header) and a field when
known. Record errors use the record's first line even for quoted multiline values;
I/O/decoding errors report the line reached by the tokenizer. Shared OHLC failures
use field `ohlc`; structural CSV errors may have no field. Header mismatches identify
`header`. Invalid API arguments throw; unexpected implementation errors propagate.

## Deterministic validation

With the pinned .NET SDK installed, from the repository root:

```sh
dotnet restore TauTick.slnx --locked-mode
dotnet build TauTick.slnx --no-restore
dotnet test tests/TauTick.Adapters.Databento.Tests --no-build --no-restore
dotnet test TauTick.slnx --no-build --no-restore
dotnet list src/TauTick.Adapters.Databento package --include-transitive --no-restore
```

The CSV cases exercise values, identity, coverage, culture and precision, quoting, tiny reads, nonseekable streams, malformed input, ordering, cancellation, file ownership and controlled I/O failures. Other adapter tests use synthetic DBN recordings for CLI book queries, trade/bar publication and recorded-day caching. The ordinary suite needs no downloaded market data. See the [whole-project verification routes](../../docs/development.md#plan-whole-project-verification) for the independent decoders and native hosts.

## Separate local sample verification

From the repository root, run the [offline regression tests](../../scripts/test_verify_databento_sample.py)
with Python 3.12 and its standard library. They use an invented SYNZ5 minute and
simulate the reader's JSON output. Normal Python, `python -O` and
`PYTHONOPTIMIZE=1` each accept the match and reject a changed close or coverage end.

```sh
python3 -B -m unittest discover -s scripts -p test_verify_databento_sample.py
```

To check a local CSV with the real reader, build the Debug console program and
pass the file path and known full contract year. Keep the
[public minute sample](../../docs/sample-data/README.md#download-the-bars-locally)
**outside the checkout**. The year below applies to the recorded ESZ5 sample.

```sh
dotnet restore samples/TauTick.Databento.Verify --locked-mode
dotnet build samples/TauTick.Databento.Verify --configuration Debug --no-restore
python3 scripts/verify-databento-sample.py "/absolute/path/to/sample.ohlcv-1m.csv" 2025
```

On Windows, use `python scripts/verify-databento-sample.py "C:\outside-checkout\sample.ohlcv-1m.csv" 2025`.
Append `--reader <path-to-TauTick.Databento.Verify.dll>` to select another build.

The [verifier](../../scripts/verify-databento-sample.py) independently reads the CSV
and compares it with the console program's JSON. It checks SHA-256, row counts,
source and instrument identifiers, every UTC minute interval, exact decimal OHLC
prices, integer volume, coverage and gaps. These checks stay active under Python
optimization. A mismatch exits nonzero before the success message. A price
mismatch identifies the field and the CSV timestamp.

If the SHA-256 matches the [recorded reference](#validation-record-and-integration-handoff),
the verifier also checks for 960 ESZ5 bars, the contract month, coverage bounds
and last bar start. For any other SHA-256, a successful comparison reports
`Different sample revision`. Neither tool downloads or writes market data.
To inspect the reader output alone, run the console program directly.

```sh
dotnet run --project samples/TauTick.Databento.Verify --no-build --no-restore -- /absolute/path/to/sample.csv 2025
```

This prints the entire dataset as JSON. Keep any redirected output outside Git too.
The verifier disposes the file it opens on success, failure and cancellation.

## Validation record and integration handoff

On 2026-11-06, Ubuntu 24.04 x64 with SDK 10.0.114: Debug solution build passed with
zero warnings/errors; **99 adapter tests**, **25 existing market-data tests** and
**4 existing headless chart tests** passed. Commands above were used for the build,
focused/solution tests, locked restore and dependency check. At the time of that CSV-only pass, the adapter reported no direct or transitive packages.

The separate local check matched reference SHA-256
`cab4d4c81f7c8ac1ae1c109614f892ac22886ea14f49cbdbbeb68aaa1309d1d7` and compared all
**960 ESZ5** bars exactly with source. Contract month was **2025-12**, instrument ID
**294973**, first start **2025-09-22 00:00 UTC**, last start **15:59 UTC**, coverage
**[00:00, 16:00) UTC**, with no interior gaps. The downloaded CSV remains outside Git.

That adapter-only pass exercised build/test and actual-file ownership with spaces
and non-ASCII paths on Linux only. The later [combined validation record](../../docs/development.md#combined-reader-and-chart-validation--2026-11-06)
also covers Windows build/test and file ownership. No desktop UI, native window
check or chart performance test was performed for this headless adapter task.
The subsequent [CSV integration record](../../docs/mvp-validation.md) covers the production handoff and its native limits. See the [desktop guide](../../docs/desktop-shell.md) for the current import contract.
