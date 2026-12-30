"""Offline CLI checks with the invented SYNZ5 minute from ReaderTests.cs."""

import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest


SCRIPT = Path(__file__).with_name("verify-databento-sample.py")
CSV = (
    b"ts_event,rtype,publisher_id,instrument_id,open,high,low,close,volume,symbol\n"
    b"2025-09-22T00:00:00.000000000Z,33,1,123,100.125000000,101.250000000,99.500000000,100.750000000,42,SYNZ5\n"
)
START = "2025-09-22T00:00:00+00:00"
END = "2025-09-22T00:01:00+00:00"
MODES = ("normal", "-O", "PYTHONOPTIMIZE=1")

# Run the script under the child interpreter's optimization settings. Only
# replace the dotnet invocation, supplying its JSON on stdin.
WITH_STUB_READER = """
import runpy
import sys
from unittest.mock import patch

sys.argv.pop(0)
with patch("subprocess.run") as reader:
    reader.return_value.stdout = sys.stdin.read()
    runpy.run_path(sys.argv[0], run_name="__main__")
"""


class SampleVerificationTests(unittest.TestCase):
    def setUp(self):
        self.csv = Path(self.enterContext(TemporaryDirectory())) / "synthetic minute.csv"
        self.csv.write_bytes(CSV)
        self.data = {
            "Sha256": hashlib.sha256(CSV).hexdigest(),
            "Instrument": {"Symbol": "SYNZ5", "Venue": "GLBX", "ContractMonth": "2025-12-01"},
            "Source": {
                "Provider": "Databento", "Dataset": "GLBX.MDP3", "Schema": "ohlcv-1m",
                "SourceName": self.csv.name, "InstrumentId": "123",
            },
            "Count": 1,
            "Coverage": {"StartUtc": START, "EndUtc": END, "HasGaps": False},
            "Bars": [{
                "StartUtc": START, "EndUtc": END, "Interval": "00:01:00",
                "Open": 100.125, "High": 101.25, "Low": 99.5, "Close": 100.75, "Volume": 42,
            }],
        }

    def run_verifier(self, mode):
        env = os.environ.copy()
        env.pop("PYTHONOPTIMIZE", None)
        if mode == "PYTHONOPTIMIZE=1":
            env["PYTHONOPTIMIZE"] = "1"
        flags = ["-O"] if mode == "-O" else []
        return subprocess.run(
            [sys.executable, "-B", *flags, "-c", WITH_STUB_READER, str(SCRIPT), str(self.csv),
             "2025", "--reader", "stub.dll"],
            env=env, input=json.dumps(self.data), capture_output=True, text=True,
        )

    def test_matching_sample(self):
        for mode in MODES:
            with self.subTest(mode=mode):
                run = self.run_verifier(mode)
                self.assertEqual(run.returncode, 0, run.stderr)
                self.assertIn("Verified all 1 bars exactly against source", run.stdout)
                self.assertIn("Different sample revision", run.stdout)
                self.assertNotIn("Recorded reference sample", run.stdout)

    def check_rejected(self, *details):
        for mode in MODES:
            with self.subTest(mode=mode):
                run = self.run_verifier(mode)
                self.assertNotEqual(run.returncode, 0, run.stdout)
                self.assertNotIn("Verified all", run.stdout + run.stderr)
                for detail in details:
                    self.assertIn(detail, run.stderr)

    def test_changed_close(self):
        self.data["Bars"][0]["Close"] = 101
        self.check_rejected("close", "2025-09-22T00:00:00")

    def test_incorrect_coverage_end(self):
        self.data["Coverage"]["EndUtc"] = "2025-09-22T00:02:00+00:00"
        self.check_rejected("Coverage", "EndUtc")
