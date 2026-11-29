"""Compare every UTC 15-second interval with TauTick's production replay."""

import argparse
from collections import defaultdict
from datetime import UTC, date, datetime
from decimal import Decimal
import hashlib
from importlib.metadata import version
import json
import os
from pathlib import Path, PureWindowsPath
import subprocess
import sys

from reference import DAY, INTERVAL, SECOND, decode


ROOT = Path(__file__).resolve().parents[2]
PROJECT = ROOT / "samples" / "TauTick.Databento.Verify"
DATABENTO_DIR = "TAUTICK_DATABENTO_DIR"
ES_DAY = date(2026, 10, 28)
ES_SHA256 = "83fbaa55f35cba1290552b413c68b7bd1569a20909d4e2f2d0a93646f2e27b79"


class VerificationArgumentParser(argparse.ArgumentParser):
    def error(self, message):
        # Argparse can include private path fragments in its error message.
        self.print_usage(sys.stderr)
        self.exit(2, "Invalid verifier arguments. Quote the recording path or filename, "
                     "use a UTC date in YYYY-MM-DD format, and see --help for the required arguments.\n")


def utc(start):
    seconds, nanos = divmod(start, SECOND)
    stamp = datetime.fromtimestamp(seconds, UTC).strftime("%Y-%m-%dT%H:%M:%S")
    return f"{stamp}.{nanos:09d}Z" if nanos else f"{stamp}Z"


def recording_path(file, from_databento_dir=False):
    path = Path(file)
    if from_databento_dir:
        directory = os.environ.get(DATABENTO_DIR)
        if not directory:
            raise ValueError(f"Set {DATABENTO_DIR} to your local Databento MBO recordings directory. "
                             "See docs/sample-data/README.md.")
        root = Path(directory)
        if not root.is_dir():
            raise ValueError(f"{DATABENTO_DIR} must point to an existing directory. Check its value and access.")
        if not file or path.name != file or PureWindowsPath(file).name != file:
            raise ValueError(f"Pass the recording filename within {DATABENTO_DIR}, "
                             "or omit --from-databento-dir to pass a path.")
        path = root / path
        if not path.is_file():
            raise ValueError(f"Recording not found in {DATABENTO_DIR}. "
                             "Check the filename and that the daily DBN file is extracted there.")
    elif not path.is_file():
        raise ValueError("Recording file not found. Check the explicit path to the daily DBN file.")
    # Give Python and .NET the same path through symlinks and parent components.
    return path.resolve(strict=True)


def build_verifier():
    project = PROJECT.relative_to(ROOT)
    build_command = ["dotnet", "build", str(project), "-c", "Release", "-p:RestoreLockedMode=true", "--nologo"]
    try:
        build = subprocess.run(build_command, cwd=ROOT, capture_output=True)
    except FileNotFoundError:
        raise ValueError("Install the .NET 10 SDK specified in README.md and make dotnet available on PATH.") from None
    if build.returncode:
        raise ValueError("Could not build the .NET verifier. Check the SDK and NuGet restore. "
                         f"Run `{' '.join(build_command)}` locally for build details.")
    return PROJECT / "bin" / "Release" / "net10.0" / "TauTick.Databento.Verify.dll"


def run_verifier(assembly, *args):
    # Child process output and command arguments can contain the private input path.
    result = subprocess.run(["dotnet", assembly, *args], cwd=ROOT, capture_output=True, text=True)
    if result.returncode:
        raise ValueError(f"TauTick replay failed (exit {result.returncode}). "
                         "Check the daily GLBX.MDP3 MBO recording and verifier arguments.")
    return json.loads(result.stdout, parse_float=Decimal)


def replay(path, symbol, day, reference):
    assembly = build_verifier()
    args = ["candles", path, symbol, day.isoformat()]
    if boundary := reference.publication:
        args += [str(boundary["before"]["cursor"]), str(reference.publication_bucket // SECOND)]
    return run_verifier(assembly, *args)


def compare(reference, actual, symbol, midnight, reference_day):
    errors = []
    for field, expected in (("symbol", symbol), ("instrumentId", reference.instrument),
                            ("records", reference.records), ("lastComplete", reference.last_complete)):
        if actual[field] != expected:
            errors.append(f"{field} expected {expected}, actual {actual[field]}")
    if reference_day:
        trade = reference.first_trade
        boundary = reference.publication
        first_price = 7_760_750_000_000
        if (reference.instrument != 10252 or trade is None or
            trade.values() != dict(record=9416, price=first_price, size=3) or
            boundary["before"]["cursor"] != 9415 or boundary["after"]["cursor"] != 9422 or
            boundary["after"]["candle"] != dict(open=first_price, high=first_price, low=first_price,
                                                close=first_price, volume=3)):
            errors.append(f"ESZ6 first publication expected ID 10252, records 9415/9416/9422, "
                          f"3 at 7760.75; decoded ID {reference.instrument}, trade {trade}, boundary {boundary}")
    if actual["publication"] != reference.publication:
        bucket = utc(reference.publication_bucket) if reference.publication_bucket is not None else "no expected interval"
        errors.append(f"first publication at {bucket} "
                      f"expected {reference.publication}, actual {actual['publication']}")

    # Retain duplicate rows so a repeated or missing start can never pass the grid check.
    rows = defaultdict(list)
    for row in actual["bars"]:
        rows[row["startUnixTicks"] * 100].append(row["candle"])
    starts = range(midnight, midnight + DAY, INTERVAL)
    mismatches = priced = quiet = unavailable = volume = 0
    first_difference = None
    for start in sorted(set(starts).union(rows)):
        expected = reference.candle(start) if start in starts else "no interval"
        candles = rows.get(start, [])
        observed = candles[0] if len(candles) == 1 else candles
        if expected != observed:
            mismatches += 1
            if first_difference is None:
                first_difference = (f"First differing UTC interval {utc(start)}\n"
                                    f"  expected {expected}\n  actual   {observed}\n"
                                    f"  source: {reference.source_positions(start)} (prices in billionths)")
        elif expected["open"] is not None:
            priced += 1
        elif expected["volume"] == 0:
            quiet += 1
        else:
            unavailable += 1
        if start in starts:
            volume += expected["volume"] or 0

    print(f"{symbol} instrument {reference.instrument}, EOF record {reference.records}, "
          f"last completed record {reference.last_complete}")
    if reference.publication:
        print(f"First trade {reference.first_trade.values()}, completed cursors "
              f"{reference.publication['before']['cursor']} -> {reference.publication['after']['cursor']}")
    print(f"Intervals checked {len(starts)}, priced candles matched {priced}, known quiet matched {quiet}, "
          f"unavailable volume matched {unavailable}, total observed volume {volume}, interval mismatches {mismatches}")
    if first_difference:
        errors.append(first_difference)
    for message in errors:
        print(message, file=sys.stderr)
    return not errors and mismatches == 0


def main(argv=None):
    parser = VerificationArgumentParser(description=__doc__)
    parser.add_argument("--from-databento-dir", action="store_true",
                        help=f"choose a filename in {DATABENTO_DIR}")
    parser.add_argument("--general", action="store_true",
                        help="compare with the independent decoder without the October 28 ESZ6 reference assertions")
    parser.add_argument("file", help="recording path, or filename with --from-databento-dir")
    parser.add_argument("symbol")
    parser.add_argument("day", type=date.fromisoformat, help="UTC date YYYY-MM-DD")
    args = parser.parse_args(argv)
    try:
        path = recording_path(args.file, args.from_databento_dir)
        with path.open("rb") as stream:
            digest = hashlib.file_digest(stream, "sha256").hexdigest()
        print(f"Compressed SHA-256 {digest}", flush=True)
        reference_day = not args.general and (args.symbol, args.day) == ("ESZ6", ES_DAY)
        if reference_day and digest != ES_SHA256:
            raise ValueError(f"October 28, 2026 ESZ6 reference recording requires SHA-256 {ES_SHA256}. "
                             "Select that recording or pass --general to compare a different extract.")
        print(f"Python databento {version('databento')}, databento-dbn {version('databento-dbn')}", flush=True)
        midnight = (args.day - date(1970, 1, 1)).days * DAY
        reference = decode(path, args.symbol, args.day, midnight)
        print(f"GLBX.MDP3 MBO recording for UTC date {args.day}", flush=True)
        actual = replay(path, args.symbol, args.day, reference)
        passed = compare(reference, actual, args.symbol, midnight, reference_day)
    except ImportError:
        print("Install the Python decoder dependencies from docs/sample-data/README.md.", file=sys.stderr)
        passed = False
    except OSError:
        print("Could not access the recording or verifier. Check the local file and read permissions.",
              file=sys.stderr)
        passed = False
    except (ValueError, RuntimeError, Warning) as error:
        print(error, file=sys.stderr)
        passed = False
    print("PASS" if passed else "FAIL")
    return 0 if passed else 1


if __name__ == "__main__":
    sys.exit(main())
