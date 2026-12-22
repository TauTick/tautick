# Reproduce the history and research comparison

Read the [results and limits](../../docs/history-research-evaluation.md) before interpreting a timing. Run from the repository root with .NET 10, Python 3.12 and, for the recorded route, Bash and jq. Use **new private scratch directories outside Git** on the volume under test. The study writes files with fixed names, opens the local history catalog read/write and trusts its own exports. Do not point it at a library or someone else's data. Paths, manifests, matches, logs and exports stay private. Allow 12 GB free beyond the originals for the recorded route. Keep the computer otherwise idle for timed reads.

## Synthetic route

The [generator](Analytics.cs) builds both representations independently from the same deterministic recipe. No market data or application changes are required.

```bash
set -euo pipefail
p=scripts/query-study
dotnet restore "$p" --locked-mode
dotnet build "$p" -c Release --no-restore
dll="$p/bin/Release/net10.0/QueryStudy.dll"
d=$(mktemp -d)
fx=$(mktemp -d)
TAU46_RELOCATION=/dev/shm dotnet "$dll" "$fx" fixture cs 0
for reader in cs sql; do
  DOTNET_TieredCompilation=0 dotnet "$dll" "$d" generate "$reader" 0
done
DOTNET_TieredCompilation=0 dotnet "$dll" "$d" compare cs 0
python3 -B "$p/measure.py" "$d" analytics
```

`fixture` tests both readers on invented DBNs. It builds a separate catalog after copying to a new location. Set `TAU46_RELOCATION` to an existing directory on another disk to test physical relocation. Omit it for a temporary location. The fixture changes and removes only its disposable copies. `compare` streams the results in order and fails on a missing, extra or different row. Expect 8,708 matches and ten ranks. Both commands exercise DuckDB regardless of the reader argument.

## ESZ6 and contention

Use a fresh export with this version of the study. Its manifest now records which source segments supplied each priced candle. The audit checks these indexes along with the prices, coverage and corrections. Earlier study exports lack this information.

Use the same shell and synthetic datasets. Set [TAUTICK_DATABENTO_DIR](../../docs/sample-data/README.md#verify-a-local-daily-mbo-recording) to the directory containing the exact [26 inputs](../../docs/local-history.md#multi-day-history). Preparation can take tens of minutes. These commands use the ordinary CLI to create the catalog and both indexed series. For Linux resource counters prefix each CLI process with `/usr/bin/time -v`.

```bash
dotnet build src/TauTick.Replay -c Release
cli=src/TauTick.Replay/bin/Release/net10.0/TauTick.Replay.dll
mkdir "$d/cache"
dotnet "$cli" history register "$d/cache" "${TAUTICK_DATABENTO_DIR:?set the daily recording directory}" > "$d/register.json" 2> "$d/register.log"
month=(ESZ6 2026-10-28T00:00Z 2026-11-27T00:00Z)
dotnet "$cli" history bars "$d/cache" "${month[@]}" --batch 1024 --summary > "$d/bars.json" 2> "$d/bars.log"
cursor=$(jq -c .source.Cursor "$d/bars.json")
dotnet "$cli" history trades "$d/cache" "${month[@]}" --batch 16384 --summary --cursor "$cursor" > "$d/trades.json" 2> "$d/trades.log"
dotnet "$dll" "$d" export sql 0
dotnet "$dll" "$d" audit cs 0
python3 -B "$p/measure.py" "$d" history
python3 -B "$p/measure.py" "$d" busy
```

`export` writes two final bar projections, one trade file per recording and the manifest. `audit` checks the ordered source digest, compares all published rows, reruns the five-minute search on the month and compares the VWAP traces with replay. Only continue on success. Use a fresh directory for a new build or a different selection. See [the recorded checks](Recorded.cs) and [the Parquet reader](ParquetHistory.cs).

The [driver](measure.py) requires a new log for each suite. Pass an existing log as the only argument to reprint its summary, for example `python3 -B "$p/measure.py" "$d/history.jsonl"`. Times are milliseconds. Peak is the maximum process high-water mark. Managed allocations and Linux process I/O are warm medians. The three I/O counters are logical bytes read, storage bytes read and storage bytes written. Inspect apparent file lengths separately with `du -ab "$d"`. To run one scenario use `DOTNET_TieredCompilation=0 dotnet "$dll" "$d" busy-minute hybrid 11`. The last argument counts warm repeats after the initial request. Only the contention tests have a distinct hybrid path.

## Deployment checks

Publish in a disposable copy because RID-specific restore can rewrite project lock files. On Linux use the same commands as below with `linux-x64`, paths appropriate to Bash and the executable `QueryStudy`. On Windows x64, run PowerShell from the copy's root. Set `TAU46_RELOCATION` if a separate volume is available. Verify a successful exit after every command.

```powershell
$p = 'scripts/query-study'
$root = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
$fx = Join-Path $root 'fixture'
$data = Join-Path $root 'data'
New-Item -ItemType Directory -Path $fx,$data -Force | Out-Null
dotnet restore $p --locked-mode
dotnet publish $p -c Release -r win-x64 --no-self-contained -o "$root/app"
$q = "$root/app/QueryStudy.exe"
& $q $fx fixture cs 0
$env:DOTNET_TieredCompilation = '0'
foreach ($r in 'cs','sql') { & $q $data generate $r 0 }
& $q $data compare cs 0
foreach ($order in ('cs','sql'),('sql','cs')) {
    foreach ($r in $order) { & $q $data search $r 3 }
    foreach ($r in $order) { & $q $data rank $r 7 }
}
```

For the [native Windows measurements](../../docs/history-research-evaluation.md#native-windows-checks), capture each process's JSON lines, grouping by workload, reader and initial versus warm request. Windows omits Linux I/O fields. The separate Windows read totals use `GetProcessIoCounters` on each process handle after exit, before closing it. Each total includes the initial request and all repeats.

To reproduce the supplemental synthetic seek, continue in the same shell with Python 3.12. Keep the fixture directory in place because the catalog refers to its original files. The query ends at midnight and includes only trades published through the closing record of the tied pair. Expect 16,386 prints per request.

```powershell
@'
import json, shutil, sys
from pathlib import Path
data, fixture = map(Path, sys.argv[1:])
shutil.copytree(fixture / "fixture-cache", data / "cache")
for path in [fixture / "history.json", *fixture.glob("*.parquet")]:
    shutil.copyfile(path, data / path.name)
request = json.loads((data / "history.json").read_text(encoding="utf-8"))["Range"]
request["EndUtc"] = "2023-11-14T00:00:00+00:00"
request["AsOf"]["Record"] = 16387
with (data / "seek.json").open("x", encoding="utf-8") as output:
    json.dump(request, output)
'@ | python -B - $data $fx
foreach ($r in 'cs','sql') { & $q $data seek $r 3 }
foreach ($r in 'cs','sql','hybrid') { & $q $data busy-seek $r 3 }
```
