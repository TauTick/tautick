"""Measure the Release probe from a prepared private scratch directory."""
import json
import os
from pathlib import Path
from statistics import median
import subprocess
import sys

dll = Path(__file__).parent / "bin/Release/net10.0/QueryStudy.dll"


def measure(root, suite):
    if suite == "analytics":
        jobs = {"search": 3, "rank": 7}
    elif suite == "history":
        jobs = {"open": 5, "switch": 5, "detail": 7, "minute": 7, "seek": 7}
    elif suite == "busy":
        jobs = {"busy-detail": 11, "busy-minute": 11, "busy-seek": 11}
    else:
        raise ValueError("Expected analytics, history or busy")
    readers = ["cs", "sql"]
    if suite == "busy":
        readers.append("hybrid")
    trials = []
    with (root / (suite + ".jsonl")).open("x", encoding="utf-8") as log:
        for iteration in range(1 if suite == "busy" else 2):
            for name, warm in jobs.items():
                for reader in readers:
                    print(name, reader, iteration, file=sys.stderr, flush=True)
                    process = subprocess.run(
                        ["dotnet", dll, root, name, reader, str(warm)],
                        env=dict(os.environ, DOTNET_TieredCompilation="0"),
                        check=True, stdout=subprocess.PIPE, text=True)
                    batch = [json.loads(line) for line in process.stdout.splitlines()]
                    if [row["run"] for row in batch] != list(range(warm + 1)):
                        raise ValueError("Missing or repeated sample")
                    for row in batch:
                        print(json.dumps(row), file=log, flush=True)
                    trials.extend(batch)
            readers.reverse()
    return trials


def summarize(trials):
    print("workload reader count samples restart(first/full) warm(first/full/max) "
          "gate peakMiB allocatedMiB readMiB diskReadMiB diskWriteMiB")
    counts = {}
    for key in dict.fromkeys((t["workload"], t["reader"]) for t in trials):
        samples = [t for t in trials if (t["workload"], t["reader"]) == key]
        for t in samples:
            if t["count"] <= 0 or t["count"] != counts.setdefault(key[0], t["count"]):
                raise ValueError("Inconsistent row counts")
        restart = [t for t in samples if not t["run"]]
        warm = [t for t in samples if t["run"]]
        times = [median(t[field] for t in group)
                 for group in (restart, warm) for field in ("first", "full")]
        times.append(max(t["full"] for t in warm))
        gate = median(t["gate"] or 0 for t in warm)
        mib = [max(t["peak"] for t in samples), median(t["allocated"] for t in warm)]
        mib.extend(median(values) for values in zip(*(t["io"] for t in warm)))
        print(*key, counts[key[0]], len(restart), len(warm),
              *(f"{v:.2f}" for v in times), f"{gate:.2f}" if gate else "-",
              *(f"{v / 2**20:.2f}" for v in mib))


if __name__ == "__main__":
    path = Path(sys.argv[1])
    if path.is_file():
        summarize([json.loads(line) for line in path.read_text().splitlines()])
    else:
        summarize(measure(path.resolve(), sys.argv[2]))
