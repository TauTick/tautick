"""Summarize the TAU-41 JSON-lines log. Durations are milliseconds unless marked."""
from collections import defaultdict
import json
from math import ceil
from pathlib import Path
from statistics import median
import sys

log = [json.loads(line) for line in (Path(sys.argv[1]) / "log").read_text().splitlines()]
reads, memory, probes, builds = (defaultdict(list) for _ in range(4))
opens, prep, month = (defaultdict(list) for _ in range(3))
checks = {}
repeated = False
for r in log:
    op = r["op"]
    if op == "read":
        x = r["result"]
        signature = (x["Count"], x["Sum"])
        if checks.setdefault(r["label"], signature) != signature:
            raise ValueError(f'Timed result mismatch {r}')
        reads[r["task"], r["label"], r["tag"], "repeat" if r["i"] else "initial"].append(x)
    elif op == "memory":
        memory[r["task"], r["tag"]].append(r)
    elif op == "contention":
        probes[r["tag"]].extend(r["times"])
    elif op == "prep-round":
        repeated = True
    elif op == "build":
        if repeated:
            builds[r["id"], r["tag"]].append(r)
        elif r["id"].isdigit():
            month[r["tag"]].append(r)
    elif op == "verify":
        prep["verify", r["id"]].append(r["ms"])
    elif op == "json" and repeated:
        prep["json", "hit" if r["hit"] else "miss"].append(r["ms"])
    elif op == "extract" and repeated:
        for field in ("verify", "extract", "stage"):
            prep["reference", field].append(r[field])
    elif op == "open":
        if checks[r["series"]] != (r["Count"], r["Sum"]):
            raise ValueError(f'Year open mismatch {r}')
        opens[r["series"], r["tag"], "first" if r["miss"] else "restart"].append(r["full"])
    elif op in ("clear", "subset", "disk", "original", "scratch", "pages", "evict"):
        print(r)


def stats(v):
    return " ".join(f"{x:.3f}" for x in [median(v), max(v)])


print("task case reader phase n rows first_med first_max full_med full_max Mrows/s")
for key, data in sorted(reads.items()):
    full = [x["Ms"] for x in data]
    count = data[0]["Count"]
    print(*key, len(data), count, stats([x["First"] for x in data]), stats(full),
          round(count / median(full) / 1000, 3))
print("task reader n peak_RSS post_GC_RSS post_GC_managed (MiB median max)")
for key, data in sorted(memory.items()):
    print(*key, len(data), *(stats([x[f]/1048576 for x in data]) for f in ("peak", "rss", "managed")))
print("reader n contention (ms median max p95)")
for key, times in sorted(probes.items()):
    print(key, len(times), stats(times), sorted(times)[ceil(.95 * len(times))-1])
print("id writer n stage_ms encode_ms (median max)")
for key, data in sorted(builds.items()):
    print(*key, len(data), stats([x["stage"] for x in data]), stats([x["ms"] for x in data]))
print("month writer segments stage_ms encode_ms peak_MiB")
for k, data in month.items():
    print(k, len(data), sum(x["stage"] for x in data), sum(x["ms"] for x in data),
          max(x["peak"] for x in data)/1048576)
for series in (prep, opens):
    for key, data in sorted(series.items()):
        print(*key, len(data), stats(data))
