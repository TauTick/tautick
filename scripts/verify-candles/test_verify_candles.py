"""End-to-end exit status and mismatch diagnostics using the repository's synthetic DBN."""

import subprocess
import sys
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

import databento as db
import zstandard

import verify_candles as verifier


FIXTURE = verifier.ROOT / "src/TauTick.ReplayInspector/Fixtures/depth.dbn.zst"
ARGS = [str(FIXTURE), "SYN", "2023-11-14"]


def run_with_changed_candle(field):
    real_replay = verifier.replay

    def replay(*args):
        actual = real_replay(*args)
        # The later bucket holds the three-contract execution with a Fill and a one-contract trade.
        row = next(r for r in actual["bars"] if r["startUnixTicks"] == 1699963215 * 10_000_000)
        if field == "volume":
            row["candle"]["volume"] += 1
        elif field == "start":
            row["startUnixTicks"] -= 1
        else:
            raise ValueError(field)
        return actual

    with patch.object(verifier, "replay", replay):
        return verifier.main(ARGS)


class CandleComparisonTests(unittest.TestCase):
    def run_python(self, *args):
        return subprocess.run([sys.executable, "-B", *args], cwd=verifier.ROOT / "scripts/verify-candles",
                              capture_output=True, text=True)

    def test_synthetic_day_matches(self):
        run = self.run_python("verify_candles.py", *ARGS)
        self.assertEqual(run.returncode, 0, run.stderr)
        self.assertIn("Intervals checked 5760, priced candles matched 2", run.stdout)
        self.assertIn("unavailable volume matched 5758, total observed volume 6, interval mismatches 0", run.stdout)
        self.assertIn("completed cursors 4 -> 5", run.stdout)

    def test_wrong_volume_fails_at_its_utc_interval(self):
        run = self.run_python("-c", "from test_verify_candles import run_with_changed_candle; "
                                    "raise SystemExit(run_with_changed_candle('volume'))")
        self.assertEqual(run.returncode, 1, run.stderr)
        self.assertIn("interval mismatches 1", run.stdout)
        self.assertIn("First differing UTC interval 2023-11-14T12:00:15Z", run.stderr)
        self.assertRegex(run.stderr, r"expected [^\n]*'volume': 4")
        self.assertRegex(run.stderr, r"actual [^\n]*'volume': 5")
        self.assertIn("first trade 7, last publication 10", run.stderr)

    def test_one_tick_early_fails_the_grid_check(self):
        run = self.run_python("-c", "from test_verify_candles import run_with_changed_candle; "
                                    "raise SystemExit(run_with_changed_candle('start'))")
        self.assertEqual(run.returncode, 1, run.stderr)
        self.assertIn("First differing UTC interval 2023-11-14T12:00:14.999999900Z", run.stderr)

    def test_eof_requires_a_completed_event_for_the_selected_instrument(self):
        store = db.DBNStore.from_bytes(FIXTURE.read_bytes())
        records = list(store)
        other_close = records[-1]
        other_close.instrument_id = 8
        # The other instrument's F_LAST cannot close SYN's Trade at record 7.
        with TemporaryDirectory() as directory:
            path = Path(directory) / "prefix.dbn.zst"
            for count, expected_code in [(7, 1), (6, 0)]:
                with self.subTest(selected_records=count):
                    raw = bytes(store.metadata) + b"".join(bytes(r) for r in records[:count]) + bytes(other_close)
                    path.write_bytes(zstandard.ZstdCompressor().compress(raw))
                    run = self.run_python("verify_candles.py", str(path), *ARGS[1:])
                    self.assertEqual(run.returncode, expected_code, run.stderr)
                    if expected_code:
                        self.assertIn("last selected record 7, last completed record 6", run.stderr)
                    else:
                        self.assertIn("EOF record 7, last completed record 6", run.stdout)
