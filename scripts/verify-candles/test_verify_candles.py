"""End-to-end exit status and mismatch diagnostics using the repository's synthetic DBN."""

from contextlib import redirect_stderr, redirect_stdout
from functools import cache
from io import StringIO
import os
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


def run_candles(*args):
    stdout, stderr = StringIO(), StringIO()
    with redirect_stdout(stdout), redirect_stderr(stderr):
        code = verifier.main(args)
    return subprocess.CompletedProcess(args, code, stdout.getvalue(), stderr.getvalue())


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
        return run_candles(*ARGS)


class CandleComparisonTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        # Reuse only the locked Release build. Each replay still launches the real
        # verifier, and the standalone CLI tests exercise their own build path.
        cls.enterClassContext(patch.object(verifier, "build_verifier", cache(verifier.build_verifier)))

    def run_python(self, *args, env=None):
        # Privacy checks need the process streams, including loggers bound at import.
        return subprocess.run([sys.executable, "-B", *args], cwd=verifier.ROOT / "scripts/verify-candles",
                              capture_output=True, text=True, env=env)

    def test_synthetic_day_matches(self):
        run = self.run_python("verify_candles.py", *ARGS)
        self.assertEqual(run.returncode, 0, run.stderr)
        self.assertIn("Intervals checked 5760, priced candles matched 2", run.stdout)
        self.assertIn("unavailable volume matched 5758, total observed volume 6, interval mismatches 0", run.stdout)
        self.assertIn("completed cursors 4 -> 5", run.stdout)

    def test_selects_named_file_in_configured_directory_with_spaces(self):
        with TemporaryDirectory(prefix="TauTick market data ") as directory:
            selected = Path(directory) / "selected day.dbn.zst"
            selected.write_bytes(FIXTURE.read_bytes())
            (selected.parent / "another day.dbn.zst").touch()
            env = {**os.environ, verifier.DATABENTO_DIR: directory}
            run = self.run_python("verify_candles.py", "--from-databento-dir", "--general",
                                  selected.name, *ARGS[1:], env=env)
        self.assertEqual(run.returncode, 0, run.stderr)
        self.assertIn("GLBX.MDP3 MBO recording for UTC date 2023-11-14", run.stdout)
        self.assertIn("SYN instrument 7, EOF record 10", run.stdout)
        self.assertIn("interval mismatches 0", run.stdout)
        self.assertNotIn(directory, run.stdout + run.stderr)
        self.assertNotIn(selected.name, run.stdout + run.stderr)

    @unittest.skipUnless(os.name == "posix", "exercises POSIX symlink traversal")
    def test_both_decoders_open_the_same_file_through_a_symlink_and_parent(self):
        with TemporaryDirectory() as directory:
            root = Path(directory)
            recordings = root / "recordings"
            nested = recordings / "nested"
            nested.mkdir(parents=True)
            selected = recordings / "selected.dbn.zst"
            selected.write_bytes(FIXTURE.read_bytes())
            alias = root / "link"
            alias.symlink_to(nested, target_is_directory=True)
            through_link = alias / ".."
            explicit_path = str(through_link / selected.name)
            env = {**os.environ, verifier.DATABENTO_DIR: str(through_link)}
            cases = [
                ("verify_candles.py", explicit_path, *ARGS[1:]),
                ("verify_candles.py", "--from-databento-dir", selected.name, *ARGS[1:]),
                ("verify_day.py", explicit_path, *ARGS[1:], "12:00:15", "99"),
            ]
            for args in cases:
                with self.subTest(command=args[0], directory_mode="--from-databento-dir" in args):
                    run = self.run_python(*args, env=env)
                    self.assertEqual(run.returncode, 0, run.stderr)
                    self.assertTrue(run.stdout.endswith("PASS\n"), run.stdout)

    def test_configured_directory_errors_give_setup_guidance_without_paths(self):
        with TemporaryDirectory(prefix="TauTick market data ") as directory:
            env = os.environ.copy()
            env.pop(verifier.DATABENTO_DIR, None)
            args = ("verify_candles.py", "--from-databento-dir", "missing.dbn.zst", *ARGS[1:])
            cases = [
                (None, f"Set {verifier.DATABENTO_DIR}"),
                (str(Path(directory) / "missing"), "must point to an existing directory"),
                (directory, f"Recording not found in {verifier.DATABENTO_DIR}"),
            ]
            for value, message in cases:
                with self.subTest(message=message):
                    case_env = env if value is None else {**env, verifier.DATABENTO_DIR: value}
                    run = self.run_python(*args, env=case_env)
                    self.assertEqual(run.returncode, 1, run.stdout)
                    self.assertIn(message, run.stderr)
                    self.assertNotIn(directory, run.stdout + run.stderr)
                    self.assertNotIn("missing.dbn.zst", run.stdout + run.stderr)
                    self.assertNotIn("PASS", run.stdout)

    def test_empty_recording_diagnostics_hide_delivery_filename(self):
        with TemporaryDirectory(prefix="TauTick market data ") as directory:
            empty = Path(directory) / "PRIVATE-DELIVERY-ID.mbo.dbn.zst"
            empty.touch()
            env = {**os.environ, verifier.DATABENTO_DIR: directory}
            run = self.run_python("verify_candles.py", "--from-databento-dir", "--general",
                                  empty.name, *ARGS[1:], env=env)
        self.assertEqual(run.returncode, 1, run.stdout)
        self.assertIn("Check that the daily file is intact and nonempty", run.stderr)
        self.assertNotIn(directory, run.stdout + run.stderr)
        self.assertNotIn(empty.name, run.stdout + run.stderr)
        self.assertNotIn("Traceback", run.stderr)

    def test_inspector_missing_recording_diagnostics_hide_explicit_path(self):
        with TemporaryDirectory(prefix="TauTick market data ") as directory:
            missing = Path(directory) / "PRIVATE-DELIVERY-ID.mbo.dbn.zst"
            run = self.run_python("verify_day.py", str(missing), *ARGS[1:], "12:00:15", "99")
        self.assertEqual(run.returncode, 1, run.stdout)
        self.assertIn("Check the explicit path to the daily DBN file", run.stderr)
        self.assertNotIn(directory, run.stdout + run.stderr)
        self.assertNotIn(missing.name, run.stdout + run.stderr)
        self.assertNotIn("Traceback", run.stderr)

    def test_argument_errors_hide_paths_and_filename_fragments(self):
        private_path = Path("Private Market Data") / "Example Daily PRIVATE-DELIVERY-ID.mbo.dbn.zst"
        unquoted_path = str(private_path).split()
        cases = [
            ("verify_candles.py", "--from-databento-dir", *private_path.name.split(), *ARGS[1:]),
            ("verify_candles.py", *unquoted_path, *ARGS[1:]),
            ("verify_candles.py", *ARGS, str(private_path)),
            ("verify_day.py", *unquoted_path, *ARGS[1:], "12:00:15", "99"),
            ("verify_day.py", *ARGS, "12:00:15", "99", str(private_path)),
        ]
        for index, args in enumerate(cases):
            with self.subTest(command=args[0], case=index):
                run = self.run_python(*args)
                self.assertEqual(run.returncode, 2, run.stdout)
                self.assertIn("usage:", run.stderr)
                self.assertIn("Quote the recording path or filename", run.stderr)
                self.assertNotIn("PRIVATE-DELIVERY-ID", run.stdout + run.stderr)
                self.assertNotIn("Private Market Data", run.stdout + run.stderr)

    def test_reference_assertions_require_the_exact_hash(self):
        args = ("verify_candles.py", str(FIXTURE), "ESZ6", "2026-10-28")
        exact = self.run_python(*args)
        self.assertEqual(exact.returncode, 1, exact.stdout)
        self.assertIn(f"requires SHA-256 {verifier.ES_SHA256}", exact.stderr)

        general = self.run_python(*args, "--general")
        self.assertEqual(general.returncode, 1, general.stdout)
        self.assertIn("does not contain the recording start", general.stderr)

    def test_wrong_volume_fails_at_its_utc_interval(self):
        run = run_with_changed_candle("volume")
        self.assertEqual(run.returncode, 1, run.stderr)
        self.assertIn("interval mismatches 1", run.stdout)
        self.assertIn("First differing UTC interval 2023-11-14T12:00:15Z", run.stderr)
        self.assertRegex(run.stderr, r"expected [^\n]*'volume': 4")
        self.assertRegex(run.stderr, r"actual [^\n]*'volume': 5")
        self.assertIn("first trade 7, last publication 10", run.stderr)

    def test_one_tick_early_fails_the_grid_check(self):
        run = run_with_changed_candle("start")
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
                    run = run_candles(str(path), *ARGS[1:])
                    self.assertEqual(run.returncode, expected_code, run.stderr)
                    if expected_code:
                        self.assertIn("last selected record 7, last completed record 6", run.stderr)
                    else:
                        self.assertIn("EOF record 7, last completed record 6", run.stdout)
