"""Compare fresh and cached Inspector days to the independent DBN decoder, in separate processes."""
import hashlib
import sys
import tempfile
from datetime import date

from reference import DAY, INTERVAL, decode
from verify_candles import (
    ES_DAY, ES_SHA256, VerificationArgumentParser, build_verifier, recording_path, run_verifier, utc,
)


def verify(args):
    path = recording_path(args.file)
    with path.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    es = (args.symbol, args.day) == ("ESZ6", ES_DAY)
    if es and digest != ES_SHA256:
        raise ValueError(f"October 28, 2026 ESZ6 reference recording requires SHA-256 {ES_SHA256}, found {digest}.")
    midnight = (args.day - date(1970, 1, 1)).days * DAY
    ref = decode(path, args.symbol, args.day, midnight)
    assembly = build_verifier()
    previous = None
    with tempfile.TemporaryDirectory() as cache:
        for hit in (False, True):
            result = run_verifier(assembly, "day-cache", path, args.symbol, cache, args.interval, args.price)
            if (result.pop("hit"), result["Revision"], result["Symbol"], result["InstrumentId"]) != (
                    hit, digest, args.symbol, ref.instrument):
                raise ValueError("Incorrect cache state or source identity")
            rows = result.pop("bars")
            if len(rows) != DAY // INTERVAL:
                raise ValueError(f"Unexpected interval count {len(rows)}")
            priced = quiet = 0
            for i, row in enumerate(rows):
                start = midnight + INTERVAL * i
                expected = ref.candle(start)
                coverage = ("Complete" if ref.coverage.covers(start) else "Partial" if
                            any(a < start + INTERVAL and b > start for a, b in ref.coverage.spans) else "Missing")
                actual = {field: row[field] for field in expected}
                if row["ticks"] * 100 != start or row["coverage"] != coverage or actual != expected:
                    raise ValueError(f"Mismatch at {utc(start)}: expected {coverage} {expected}, observed {row}")
                priced += expected["open"] is not None
                quiet += expected["volume"] == 0
            if es and (priced, quiet) != (5499, 261):
                raise ValueError(f"Unexpected ES day counts: {priced} priced, {quiet} quiet")
            if hit and previous != result:
                raise ValueError("Selected interval replay changed after cached process restart")
            previous = result
            print(f"cache hit={hit}, {len(rows)} intervals matched, {priced} priced, {quiet} quiet")
    print(f"{digest}, {args.interval} UTC, cursors {previous['selected']['BeforeRecord']} to "
          f"{previous['selected']['ThroughRecord']}, signal {previous['Signal']}")


def main():
    parser = VerificationArgumentParser(description=__doc__)
    parser.add_argument("file")
    parser.add_argument("symbol")
    parser.add_argument("day", type=date.fromisoformat)
    parser.add_argument("interval", help="priced later UTC interval start, HH:MM:SS")
    parser.add_argument("price", help="decimal price for resting bid and offer quantities")
    args = parser.parse_args()
    try:
        verify(args)
    except ImportError:
        print("Install the Python decoder dependencies from docs/sample-data/README.md.", file=sys.stderr)
    except OSError:
        print("Could not access the recording or verifier. Check the local file and read permissions.",
              file=sys.stderr)
    except (ValueError, RuntimeError, Warning) as error:
        print(error, file=sys.stderr)
    else:
        print("PASS")
        return 0
    print("FAIL")
    return 1


if __name__ == "__main__":
    sys.exit(main())
