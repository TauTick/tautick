# Save and reopen a research reference

The headless engine can save one selected interval, an exact completed event and an
observation of its visible trade count and volume. The reference stays readable when
recordings or the disposable history catalog are unavailable. This is the portable
reference portion of the [experiment proposal](recorded-session-research.md); it does
not include experiments, strategies or arming actions.

The [desktop journal](research-workspace.md#from-registration-to-a-bookmark) adds an append-only, checksummed bookmark table in the durable store. A chart point or interval carries a verified dataset manifest and optional price and note. If the chart came from a cursor-limited pin, the bookmark also retains the final recording’s publication limit. This bound applies after reopening, including at a timestamp shared by later records. An exact MBO capture also carries the event and observation described below. It stores the inspected replay interval, paused UTC clock and publication position separately. The observation counts prints from the earliest whole candle displayed through the saved event, within the replay end. The paused clock may round up to a later candle boundary. Older exact captures without a separate clock use their saved start. If a channel notice invalidated the displayed book after that event, the journal retains the notice’s segment and original position separately. Replay verifies that position before presenting the restored frame. Consecutive notices with the same timestamp and completed event are distinct capture positions. Stepping from the restored notice continues in source order. A capture without a notice resumes at the publication itself, even when the new replay range includes another recording at the same clock time. The bookmark can retain a user-supplied tick size in whole billionths for an instrument with an unknown tick. This display setting stays separate from the verified instrument identity. Reopening verifies the full dataset for continued replay, including recordings after an exact event. When saving a second observation from that replay, the reader checks the symbol, instrument ID and ordered revisions again. It rebuilds the observation with the original definition evidence, so moving a recording without its sibling definitions retains a verified tick size. Candle-only observations bind the CSV digest and contract instead. Their time is a chart instant.

The desktop verifies the stored name, version and checksum of each observation and validates its payload before listing it. Journal names any damaged or unsupported entries and leaves their bytes in place. Other observations remain usable. A failure to read the entire journal produces a separate warning. The independent market data catalog can still open and refresh.

## Try save, relocate and reopen

From the repository root in Bash, with `jq` and the [.NET SDK](development.md#build-test-and-launch),
run this example. The input is the repository's invented DBN fixture. All copies,
outputs and databases are disposable and outside Git. Each CLI invocation is a fresh process.

```bash
set -euo pipefail
dotnet build src/TauTick.Replay -c Release
cli=src/TauTick.Replay/bin/Release/net10.0/TauTick.Replay.dll
work=$(mktemp -d)
mkdir "$work/original"
cp tests/TauTick.Desktop.Tests/Fixtures/replay-price-history.mbo.dbn.zst "$work/original/"
dotnet "$cli" history register "$work/cache" "$work/original"
dotnet "$cli" history trades "$work/cache" ESZ2023 2023-11-14T11:59Z 2023-11-14T12:02Z \
  --summary > "$work/inspected.json"
cursor=$(jq -c '.source.Cursor' "$work/inspected.json")
dotnet "$cli" research save "$work/research.sqlite" observation "$work/cache" \
  ESZ2023 2023-11-14T11:59Z 2023-11-14T12:02Z 0 6 'Visible volume at event 6' --cursor "$cursor"
dotnet "$cli" research reopen "$work/research.sqlite" observation "$work/cache" \
  "$work/original" > "$work/before.jsonl"
mv "$work/original" "$work/relocated"
mv "$work/relocated/replay-price-history.mbo.dbn.zst" "$work/relocated/renamed.dbn.zst"
rm -rf "$work/cache"
dotnet "$cli" research inspect "$work/research.sqlite" observation
dotnet "$cli" research reopen "$work/research.sqlite" observation "$work/cache" \
  "$work/relocated" > "$work/after.jsonl"
```

`save` accepts `STORE NAME CACHE SYMBOL START_UTC END_UTC SEGMENT RECORD DESCRIPTION`
with optional `--cursor JSON` and `--year YYYY`. Pass the entire `source.Cursor` from
the inspected history result to bind its ordered recording paths and revisions.
If multiple compatible recordings map the same day, the CLI requires this cursor.
Without one, capture resolves the current unambiguous selection and cannot detect
which revisions were present during an earlier inspection.

The segment ordinal is zero-based in that ordered selection. Use `-1` for its
last recording. Obtain positions from `history` results. A record must close an event
for this instrument. Zero, an interior event record and a record past EOF fail.
The event must be visible at the supplied cursor. A missing input or a changed
revision on any selected day stops capture before it saves the observation.
With `--cursor`, the error identifies the affected segment, expected SHA-256
digest and path from the inspected selection, even if the catalog has since
registered a different revision or moved that path to an earlier UTC day.
If the days change order, the reported ordinals still refer to the inspected cursor.
For example, if the final recording moves before the middle one in a three-file
selection, capture checks the original paths and reports segment 2. The unchanged
middle recording is still available. A failed save leaves existing observations intact.
The selected exchange interval may extend beyond the saved event. Its full input
selection remains required, including files after that event. Browse selection uses
the [history range rules](local-history.md#range-and-cursor-contract), including the
next receive day for a selection touching midnight. There is no inferred delay bound.

The contract must have a concrete maturity. A fully dated symbol or applicable saved
instrument definitions can establish it. For abbreviated symbols with a known year,
append `--year 2026` (for example, the documented ESZ6 month). This is explicitly
**caller-declared year evidence**, retained in the identity. It is checked against the
symbol suffix, supplied definitions and activity lifetime. It is never inferred from
a recording date or filename. Omit it when definitions establish the maturity.

`reopen` accepts one or more files or folders supplied by the caller. Folder lookup
examines immediate `*.dbn.zst` files. An explicitly supplied file can have any name.
It hashes candidates and selects only exact required compressed revisions. Additional
same-symbol files cannot substitute for a missing revision. Errors identify each missing
or changed revision and segment. Restore a verified copy and retry the unchanged reference.
`inspect` needs only the reference database and opens no market files or cache.

Reopen writes batches of ordered trades, 15-second candles and M1 candles with visible
coverage, then the saved reference and fresh local cursor. Compare origins by revision
and file-local record across machines; local paths and the local selection digest change.
Check the command's exit status before accepting its output as complete.

## Headless contract and ownership

[ResearchDataset and ResearchReference](../src/TauTick.MarketData/ResearchReference.cs)
are provider-file-independent models. The adapter's
[CaptureResearchAsync and ReopenResearchAsync](../src/TauTick.Adapters.Databento/Research/ResearchHistory.cs)
use the existing history reader and projections. Capture accepts a `HistoryRequest`,
segment ordinal, completed record and description, plus an optional `declaredContractYear`.
Set `AsOf` to the inspected `HistorySource.Cursor` with its complete `Selection.Origins`.
For a new selection, explicit `SourcePath` or `SourcePaths` can resolve competing inputs.
It verifies every selected source, builds the manifest and counts visible trades in bounded
batches. It does not retain the entire month of trades in memory.

`ResearchReferenceStore.Save(name, reference)` commits the captured observation separately.
`Read(name)` validates its checksum, versions and manifest without requiring the originals.
`ReopenResearchAsync(reference, locations)` verifies all revisions before binding an exact
source selection. It rebuilds missing series, checks the manifest, both event clocks and
saved count/volume, then returns `ResearchHistory`. Its snapshot and streaming methods
keep the saved interval and event. Later candles, trades and corrections stay invisible.
Saved normalized definition evidence travels with the reference. After moving one or
more recordings, you can reopen the bookmark and capture another exact event without
copying the original definition files. The reader checks the symbol, instrument ID and
ordered revisions before resolving every segment against the saved evidence. Definitions
beside the relocated files apply to fresh chart loads. They cannot change the tick or
maturity of a capture made from the reopened replay.

The returned `LocalCursor` carries the [ordered paths and revisions](local-history.md#select-and-inspect-recordings)
through the saved event, alongside the path-sensitive selection digest. Export the entire
cursor for use with `history --cursor`. A competing same-day file cannot replace an
earlier or final segment. A missing required revision fails explicitly. Automatic
eviction preserves the durable store. A history pin protects prepared files, while
portable reopen still requires verified originals. Research reads use the exact
verified selection even if the cache catalog also contains competing recordings.

Explicit reopen first hashes the supplied files to identify exact compressed
revisions. A conflicting digest disables metadata-only reuse of that path in the
shared catalog, even when another copy matches or reopening fails. The catalog
orders checks of relocated files before their first registration, too. Each matching
file is registered once verified, even if a different required file is unavailable.
When several locations contain the same required bytes, preparation can use any
of those verified copies. If a copy disappears or fails verification, a retry
starts at the beginning of another copy. A completed decode of an open file
remains usable after a rename.

Before exporting the local cursor, reopen reads the surviving candidates again
and checks their SHA-256 digests. It compares each open file’s identity and
change time with the live path after hashing and checks the bindings again
after scanning all copies. A file replaced during verification cannot supply
the cursor path, even if its length and modification time match.
If a header becomes unreadable after hashing, the reader invalidates that
copy’s verification and continues checking the remaining candidates.
Each segment binds to the first surviving verified copy in caller order. If no
copy remains for a required revision, reopen reports the segment and revision
and leaves the saved observation intact. A newer verification takes precedence
over an older scan still in progress.

Keep the recordings immutable after verification. The local cursor requires
the chosen paths. Subsequent queries use the ordinary [history cache checks](local-history.md#verification-and-recovery)
without hashing all inputs again. If the file’s change time differs from the
saved value, the reader verifies it again even if its modification time was restored.
Each read through an existing `ResearchHistory`
checks the shared catalog before reusing a verification. If another check invalidates
the digest or finds different bytes, the reader rechecks the available original
even when its file identity, length and modification time match. A different
revision stops the read. If the original is missing, the reader can return
the exact cached result with a warning. If preparation needs an unavailable recording, the error
identifies the segment and expected SHA-256 digest. To relocate, reopen the portable
reference.

## Canonical dataset v1

The dataset ID is uppercase SHA-256 over an explicit binary manifest. JSON is the storage
and inspection representation, not the hash encoding. The encoding is fixed by
`ResearchDataset.ComputeId` and pinned by an independently encoded synthetic fixture in
[ResearchDatasetTests](../tests/TauTick.MarketData.Tests/ResearchDatasetTests.cs).

Integers are little-endian fixed width: counts, ordinals, versions, string lengths,
instrument kind and declared year are 32-bit; timestamps and UTC ticks are 64-bit.
Strings are UTF-8 bytes preceded by a signed 32-bit byte count; null is length `-1`.
Booleans are one byte. Optional declared-end nanoseconds use a presence byte followed
by the value when present. Optional declared year uses zero for absent. Dates use
`yyyy-MM-dd`; decimal ticks use invariant `G29`. Definition instants preserve nanoseconds
in extended ISO form. Collections have a count followed by ordered items.

Field order is: type marker `TauTick.ResearchDataset`, manifest version, provider,
dataset, schema, timestamp semantics, normalization and coverage policy versions,
symbol, provider instrument ID, declared year, selected start/end UTC ticks, normalized
definition evidence, ordered source segments, combined coverage and explicit gaps.
Definitions are deduplicated and sorted by their serialized normalized fields at capture.
Each retains receive instant, maturity, activation/end instants, invalid-lifetime and
deletion flags, tick and incomplete-file flag. Each segment contains ordinal, compressed
SHA-256 revision, declared bounds, concrete instrument identity and confirmed coverage
clipped to the selected interval. Coverage and gaps partition that interval. Manifest
coverage describes the selected inputs through EOF; visible coverage remains event-bound
and is returned by history reads. The event is separate from the dataset ID.

Timestamp semantics explicitly bind Unix nanoseconds, exchange-time candle membership,
receive-time extract indexing, segment/record ordering and completed-event publication.
Normalization version 2 follows the current history calculation contract; coverage
policy version 1 retains missing data and channel gaps. Paths, modification times,
verification times and cache keys never enter this identity. A reference records its
own version, dataset manifest, dataset ID, event segment and full `ReplayPosition`
(including both clocks), plus description, visible count and volume. The observation sums visible prints; it does not claim complete interval volume when coverage is missing.

## Durability and validation

The durable SQLite database belongs outside the disposable cache directory. It contains
named, append-only reference and bookmark payloads, versions and checksums. Duplicate names fail;
saving another name preserves the earlier observation. There is no experiment schema,
background write queue or analytical dependency. `Save` returns only after a transaction
commits with rollback journaling and `synchronous=EXTRA`. A canceled or failed transaction
does not report success. Reads permit SQLite hot-journal recovery, so opening the store
requires write access. Back up the database while closed, or with a SQLite-aware backup.
Deleting the history catalog cannot delete observations stored separately. Durability
relies on the filesystem and storage honoring SQLite's flush requests.

Focused tests cover relocation, deleted caches, fresh processes, tied nanosecond clocks,
late midnight publications, coverage and closure, correction origins, exact positions,
missing/changed non-final and future inputs, restored copies, definition evidence,
unsupported versions, failed writes and process termination with an uncommitted journal.
Run:

```bash
dotnet test tests/TauTick.MarketData.Tests -c Release --filter FullyQualifiedName~ResearchDatasetTests
dotnet test tests/TauTick.Adapters.Databento.Tests -c Release --filter FullyQualifiedName~ResearchReferenceTests
```

The [Linux and Windows headless tests](shared-history-validation.md#headless-tests)
cover replacement, relocation, cursor binding and process termination. Power loss on
physical storage remains unverified.

## ESZ6 month validation on Linux

On 21 December 2026, the uncommitted TAU-47 implementation based on
`1ccc1fdbc5c7ff888c9569e391b9d8dae9f8d3a2` used Ubuntu 24.04 x64 and .NET SDK
10.0.116 to check the [documented 26-recording month](local-history.md#multi-day-history).
The ordered revision digest was
`8f4e9855036583ec0418fdeabbba97145d9fa6b8085265cc52eeea4a8c1ccb70`.
The selection was ESZ6, instrument 10252, `[2026-10-28, 2026-11-27)` UTC, with
explicit caller-declared year 2026. No instrument definitions were available.

The reference selected segment 0, record 14,955,606, before the remainder of the
month. Exchange and receive clocks were respectively `1793231999936634105` and
`1793231999936728102` Unix nanoseconds. The observation held 520,118 visible prints
totaling 1,535,372 contracts. Dataset ID:
`1959EFB13928167C62472FA14828638E26A9A2A4CF6A8A146BFB788ACD3BB6B0`.

The initial save used a disposable copy of an existing history cache. Original inputs
were copied and renamed to numbered files outside Git, and that disposable cache and
catalog were deleted. A fresh process rehashed all 26 copies and rebuilt history.
All 520,118 ordered trades, 172,800 fifteen-second intervals and 43,200 minute intervals
matched, including unavailable future intervals, visible coverage, closure and correction
origins. The comparison retained source revisions and records while excluding local
paths and the path-sensitive selection digest. The complete normalized JSON-lines
output digest was `3c0ae9702635ccb3d258a8c855b5a2b9447e7fe5a256e1f5e19723be0540658d`
across 721 batches/summary lines. Dataset ID, exact event and observation also matched.
Original recordings were left untouched. This was relocation on one Linux filesystem,
not a different physical disk or Windows acceptance check. Interrupted-write and damage
checks used invented fixtures, separate from these private recordings.

To reproduce, use the build and `cli` variable above, a new `work` directory and
`TAUTICK_DATABENTO_DIR` from the sample-data guide. Allow space for input copies and
the rebuilt cache. The first save can prepare the whole month from scratch.

```bash
work=$(mktemp -d)
mkdir -p "$work/renamed"
dotnet "$cli" history register "$work/cache" "$TAUTICK_DATABENTO_DIR"
dotnet "$cli" research save "$work/month.sqlite" month "$work/cache" \
  ESZ6 2026-10-28T00:00Z 2026-11-27T00:00Z 0 14955606 \
  'First completed ESZ6 day within the selected month' --year 2026
dotnet "$cli" research reopen "$work/month.sqlite" month "$work/cache" \
  "$TAUTICK_DATABENTO_DIR" > "$work/before.jsonl"
python3 - "$TAUTICK_DATABENTO_DIR" "$work/renamed" <<'PY'
import pathlib, shutil, sys
for i, source in enumerate(sorted(pathlib.Path(sys.argv[1]).glob('*.mbo.dbn.zst'))):
    shutil.copyfile(source, pathlib.Path(sys.argv[2]) / f'{i}.dbn.zst')
PY
rm -rf "$work/cache"
dotnet "$cli" research reopen "$work/month.sqlite" month "$work/cache" \
  "$work/renamed" > "$work/after.jsonl"
python3 - "$work/before.jsonl" "$work/after.jsonl" <<'PY'
import hashlib, json, sys
def portable(value):
    if isinstance(value, dict):
        return {k: portable(v) for k, v in value.items() if k not in ('Path', 'SelectionRevision')}
    if isinstance(value, list):
        return [portable(v) for v in value]
    return value
def digest(path):
    result = hashlib.sha256()
    with open(path) as rows:
        for row in rows:
            result.update(json.dumps(portable(json.loads(row)), sort_keys=True, separators=(',', ':')).encode())
    return result.hexdigest()
assert digest(sys.argv[1]) == digest(sys.argv[2])
print('Ordered trades, candles, provenance and saved reference match.')
PY
```
