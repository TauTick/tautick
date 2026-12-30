"""Compare the headless reader's output against an explicit local Databento minute CSV.

No network requests, downloads, or data files are created. Run from any directory
after building samples/TauTick.Databento.Verify. Defaults to its Debug output;
--reader selects a Release/external-artifacts DLL. Python standard library only.
"""

import argparse
import csv
from datetime import datetime, timedelta
from decimal import Decimal
import hashlib
import json
from pathlib import Path
import subprocess


def check_equal(field, actual, expected):
    if actual != expected:
        raise SystemExit(f"Verification failed for {field}: expected {expected!r}, got {actual!r}")


def utc_minute(value, field):
    # Check all fractional digits before datetime can truncate them to microseconds.
    main, _, offset = value.replace("Z", "+00:00").partition("+")
    seconds, _, fraction = main.partition(".")
    check_equal(f"{field} UTC offset", offset, "00:00")
    instant = datetime.fromisoformat(seconds + "+00:00")
    if instant.second or fraction.strip("0"):
        raise SystemExit(f"Verification failed for {field}: {value!r} is not on a UTC minute boundary")
    return instant


parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("csv", type=Path)
parser.add_argument("contract_year", type=int)
parser.add_argument("--reader", type=Path, help="Built verifier DLL (for Release or external artifacts directories)")
args = parser.parse_args()
root = Path(__file__).resolve().parents[1]
path = args.csv.resolve()
reference_hash = "cab4d4c81f7c8ac1ae1c109614f892ac22886ea14f49cbdbbeb68aaa1309d1d7"
actual_hash = hashlib.sha256(path.read_bytes()).hexdigest()
run = subprocess.run(
    ["dotnet", str(args.reader.resolve() if args.reader else root / "samples/TauTick.Databento.Verify/bin/Debug/net10.0/TauTick.Databento.Verify.dll"),
     str(path), str(args.contract_year)],
    check=True, capture_output=True, text=True,
)
data = json.loads(run.stdout, parse_float=Decimal)
check_equal("SHA-256", data["Sha256"], actual_hash)
with path.open(encoding="utf-8-sig", newline="") as stream:
    rows = list(csv.DictReader(stream))
bars = data["Bars"]
instrument = data["Instrument"]
source = data["Source"]
coverage = data["Coverage"]
check_equal("Count", data["Count"], len(rows))
check_equal("number of bars", len(bars), len(rows))
if not rows:
    raise SystemExit("Verification failed: no CSV data rows")

for row, bar in zip(rows, bars, strict=True):
    timestamp = row["ts_event"]
    start = utc_minute(timestamp, "ts_event")
    check_equal(f"{timestamp} StartUtc", utc_minute(bar["StartUtc"], "StartUtc"), start)
    check_equal(f"{timestamp} EndUtc", utc_minute(bar["EndUtc"], "EndUtc"), start + timedelta(minutes=1))
    check_equal(f"{timestamp} Interval", bar["Interval"], "00:01:00")
    for field in ("open", "high", "low", "close"):
        check_equal(f"{timestamp} {field}", bar[field.capitalize()], Decimal(row[field]))
    check_equal(f"{timestamp} volume", bar["Volume"], int(row["volume"]))
    check_equal(f"{timestamp} symbol", instrument["Symbol"], row["symbol"])
    check_equal(f"{timestamp} instrument_id", source["InstrumentId"], row["instrument_id"])
    check_equal(f"{timestamp} rtype", row["rtype"], "33")
    check_equal(f"{timestamp} publisher_id", row["publisher_id"], "1")

check_equal("Source.Provider", source["Provider"], "Databento")
check_equal("Source.Dataset", source["Dataset"], "GLBX.MDP3")
check_equal("Source.Schema", source["Schema"], "ohlcv-1m")
check_equal("Instrument.Venue", instrument["Venue"], "GLBX")
check_equal("Coverage.StartUtc", coverage["StartUtc"], bars[0]["StartUtc"])
check_equal("Coverage.EndUtc", coverage["EndUtc"], bars[-1]["EndUtc"])
has_gaps = any(
    current["StartUtc"] != previous["EndUtc"]
    for previous, current in zip(bars, bars[1:])
)
check_equal("Coverage.HasGaps", coverage["HasGaps"], has_gaps)

is_reference = actual_hash == reference_hash
if is_reference:
    check_equal("reference Count", data["Count"], 960)
    check_equal("reference Symbol", instrument["Symbol"], "ESZ5")
    check_equal("reference ContractMonth", instrument["ContractMonth"], "2025-12-01")
    check_equal("reference Coverage.StartUtc", coverage["StartUtc"], "2025-09-22T00:00:00+00:00")
    check_equal("reference last StartUtc", bars[-1]["StartUtc"], "2025-09-22T15:59:00+00:00")
    check_equal("reference Coverage.EndUtc", coverage["EndUtc"], "2025-09-22T16:00:00+00:00")

print(f"SHA-256: {actual_hash}")
print("Recorded reference sample" if is_reference else "Different sample revision; reference acceptance not established")
print(f"Verified all {data['Count']} bars exactly against source; {instrument['Symbol']}, "
      f"contract month {instrument['ContractMonth']}, source instrument {source['InstrumentId']}")
print(f"Coverage: [{coverage['StartUtc']}, {coverage['EndUtc']}), "
      f"gaps={coverage['HasGaps']}; no session-completeness claim")
