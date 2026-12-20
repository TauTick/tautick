"""Linux driver for the isolated TAU-41 study. All data and logs live under a fresh scratch directory."""
import ctypes
import hashlib
import shutil
import struct
import json
import mmap
import os
from pathlib import Path
import subprocess
import sys
import time

root, recordings = (Path(arg).resolve() for arg in sys.argv[1:3])
exe = Path(__file__).resolve().parent / "bin/Release/net10.0/StorageStudy"
ref = recordings / "glbx-mdp3-20261028.mbo.dbn.zst"
kinds = ["bin", "sql", "pq", "duck"]
bars = ["m15", "m1", "day", "seconds"]


def run(op, tag, *args, scratch=root, monitor=False):
    cmd = [exe, scratch, op, str(tag), *map(str, args)]
    env = dict(os.environ, TMPDIR=str(scratch), SQLITE_TMPDIR=str(scratch))
    with (root / "log").open("a") as log:
        proc = subprocess.Popen(cmd, stdout=log, env=env)
        if monitor:
            # Include anonymous SQLite sort files, visible as deleted paths via /proc.
            peak = temp = 0
            while proc.poll() is None:
                staged = extra = 0
                for fd in Path(f"/proc/{proc.pid}/fd").glob("*"):
                    try:
                        name = os.readlink(fd)
                        if not name.startswith(str(scratch) + "/"):
                            continue
                        size = fd.stat().st_blocks * 512
                        if name.endswith((".tmp", "-journal", "(deleted)", "-wal")):
                            staged += size
                            if not name.endswith(".tmp"):
                                extra += size
                    except (FileNotFoundError, PermissionError):
                        pass
                peak, temp = max(peak, staged), max(temp, extra)
                time.sleep(.01)
            print(json.dumps(dict(op="scratch", tag=str(tag), args=args, peak=peak, extra=temp)), file=log)
        if proc.wait():
            raise RuntimeError(cmd)


def check_corpus():
    files = sorted((root / "direct").glob("20??????.json"))
    revisions = "".join(json.loads(f.read_text())["Revision"] + "\n" for f in files)
    digest = hashlib.sha256(revisions.encode()).hexdigest()
    if digest != "59954b91f7a4eafd5384848a718ad22e182ab897ff058ba636a0b409d99a61b9":
        raise ValueError("Different corpus, inspect the source revisions before comparing")


def check_candles():
    # Build OHLCV directly from the ordered prints, without the JSON projection.
    direct = root / "direct"
    origin = json.loads((direct / "20261028.json").read_text())["Start"]
    trades = sorted((t, rec, price, qty) for t, rec, _, price, _, _, _, _, qty, *_ in
                    struct.iter_unpack("<7q3I2B", (direct / "20261028").read_bytes()))
    for name, seconds in [("day", 60), ("seconds", 15)]:
        width = seconds * 10**9
        bars = list(struct.iter_unpack("<7qB", (direct / name).read_bytes()))
        if len(bars) != 86400 // seconds:
            raise ValueError(name)
        j = 0
        for i, (start, o, h, low, c, volume, _, state) in enumerate(bars):
            if start != origin + width * i:
                raise ValueError("Wrong UTC grid")
            first = j
            while j < len(trades) and trades[j][0] < start + width:
                j += 1
            prints = trades[first:j]
            if not prints:
                if state & 8 or volume != 0 or state & 3 != 2:
                    raise ValueError("Expected known quiet slot")
                continue
            prices = [v[2] for v in prints]
            expected = prices[0], max(prices), min(prices), prices[-1], sum(v[3] for v in prints)
            if not state & 8 or (o, h, low, c, volume) != expected or prints[0][0] < start:
                raise ValueError(f"{name} OHLCV differs at {i}")
        if j != len(trades):
            raise ValueError("Trades past end")


def prepare():
    check_corpus()
    run("json", ref)
    check_candles()
    run("generate", 900)
    run("generate", 60)
    for k in ["pq", "bin", "sql"]:
        for name in [*bars, "month"]:
            run("build", k, name, monitor=True)


def mark(**fields):
    with (root / "log").open("a") as log:
        print(json.dumps(fields), file=log)


def pages(files, evict):
    total = resident = 0
    libc = ctypes.CDLL(None, use_errno=True)
    for path in files:
        with path.open("rb") as f:
            if evict:
                if root in path.parents:
                    os.fsync(f.fileno())
                os.posix_fadvise(f.fileno(), 0, 0, os.POSIX_FADV_DONTNEED)
            with mmap.mmap(f.fileno(), 0, access=mmap.ACCESS_COPY) as mapping:
                count = (len(mapping) + mmap.PAGESIZE - 1) // mmap.PAGESIZE
                vec = (ctypes.c_ubyte * count)()
                addr = ctypes.addressof(ctypes.c_char.from_buffer(mapping))
                if libc.mincore(ctypes.c_void_p(addr), ctypes.c_size_t(len(mapping)), vec):
                    raise OSError(ctypes.get_errno())
                total += count
                resident += sum(vec)
    return [resident, total]


def paths(k, name):
    folder = root / ("pq" if k == "duck" else k)
    if k == "json":
        return list(folder.glob("*.json"))
    if name in ("load", "stream", "busy"):
        return sorted(folder.glob("20*"))
    if name == "windows":
        name = "20261028"
    return [folder / name, folder / (name + ".json")]


def checks(candidates):
    for k in candidates:
        for name in (["day", "seconds"] if k == "json" else [*bars, "windows", "stream"]):
            run("check", k, name)


def rotate(items, i):
    i %= len(items)
    return list(items[i:]) + list(items[:i])


def reads(group):
    for i in range(3):
        mark(op="round", i=i, group=group)
        if group == "small":
            for id in ["m15", "m1", "20261028"]:
                run("verify", recordings, id)
            workloads = [*bars, "windows"]
        else:
            run("verify", recordings, "all")
            workloads = ["stream", "load", "busy"]
        for j, task in enumerate(rotate(workloads, i)):
            options = kinds + (["json"] if task in ("day", "seconds") else [])
            for k in rotate(options, i + j):
                files = paths(k, task)
                if task == "busy":
                    for file in files:
                        with file.open("rb") as f:
                            while f.read(1024 * 1024):
                                pass
                before = pages(files, task != "busy")
                print(i, task, k, before, flush=True)
                repeats = 8 if group == "small" else 1 if task == "busy" else 2
                run("read", k, task, repeats)
                mark(op="pages", task=task, tag=k, before=before, after=pages(files, False))


def allocated(files):
    return sum(f.stat().st_blocks * 512 for f in files)


def clear_day():
    # Operate only on a private copy. Close all handles, then count the change
    # in allocated blocks owned by the directory, not global free-space noise.
    for kind in ["bin", "sql", "pq", "json"]:
        folder = root / ("clear-" + kind)
        folder.mkdir()
        for f in paths(kind, "windows"):
            shutil.copyfile(f, folder / f.name)
        for f in folder.iterdir():
            with f.open("rb") as stream:
                os.fsync(stream.fileno())
        before = allocated(folder.iterdir())
        for f in folder.iterdir():
            f.unlink()
        mark(op="clear", kind=kind, before=before, after=allocated(folder.iterdir()))


def subset():
    # Independent size and eviction trial. No trading data are printed.
    directory = root / "subset"
    source = directory / "direct"
    source.mkdir(parents=True)
    metadata = json.loads((root / "direct/20261028.json").read_text())
    noon = metadata["Start"] + 43200 * 10**9
    rows = (root / "direct/20261028").read_bytes()
    tick = struct.Struct("<7q3I2B")
    minute, rest = bytearray(), bytearray()
    end = noon + 60 * 10**9
    for i in range(0, len(rows), tick.size):
        destination = minute if noon <= struct.unpack_from("<q", rows, i)[0] < end else rest
        destination.extend(rows[i:i+tick.size])
    if len(minute) != 298 * tick.size:
        raise ValueError("Wrong noon window")
    lo, hi = metadata["Coverage"]
    for name, body, coverage in [("minute", minute, [noon, end]), ("rest", rest, [lo, noon, end, hi])]:
        meta = dict(metadata, Count=len(body)//tick.size, Coverage=coverage, Basis=metadata["Basis"] + "/subset")
        (source / name).write_bytes(body)
        (source / (name + ".json")).write_text(json.dumps(meta))
        for k in ["bin", "sql", "pq"]:
            run("build", k, name, scratch=directory)
            run("check", k, name, scratch=directory)
            files = list((directory / k).glob(name + "*"))
            for f in files:
                with f.open("rb") as stream:
                    os.fsync(stream.fileno())
            mark(op="subset", tag=k, name=name, allocated=allocated(files))


def costs():
    for k in ["bin", "sql", "pq", "json"]:
        for name in (["day"] if k == "json" else [*bars, "windows", "stream"]):
            files = paths(k, name)
            mark(op="disk", kind=k, name=name, logical=sum(f.stat().st_size for f in files),
                 allocated=allocated(files), largest=max(f.stat().st_size for f in files))
    clear_day()
    subset()
    for i in range(3):
        mark(op="prep-round", i=i)
        scratch = root / f"miss{i}"
        (scratch / "direct").mkdir(parents=True)
        for name in bars:
            for ext in ["", ".json"]:
                shutil.copyfile(root / "direct" / (name + ext), scratch / "direct" / (name + ext))
        shutil.copyfile(root / "direct/20261028.json", scratch / "direct/20261028.json")
        # Alternate the production baseline and the trade-only extractor.
        for op in rotate(["extract", "json"], i):
            with ref.open("rb") as f:
                while f.read(1024 * 1024):
                    pass
            mark(op="original", state=pages([ref], False))
            if op == "extract":
                run(op, ref, scratch=scratch)
                for ext in ["", ".json"]:
                    original = root / "direct" / ("20261028" + ext)
                    if (scratch / "direct" / original.name).read_bytes() != original.read_bytes():
                        raise ValueError("Different direct decode")
            else:
                run(op, ref, scratch=scratch)
                run(op, ref, scratch=scratch)
        for k in rotate(["bin", "sql", "pq"], i):
            for name in ["20261028", *bars]:
                run("build", k, name, scratch=scratch, monitor=True)
    for k in kinds:
        for name in ["20261028", *bars]:
            run("check", k, name, scratch=scratch)


def year_opens():
    for i in range(3):
        for name in ("m15", "m1"):
            for k in rotate(kinds, i):
                scratch = root / f"{name}-{i}-{k}"
                direct = scratch / "direct"
                direct.mkdir(parents=True)
                for ext in ["", ".json"]:
                    os.link(root / "direct" / (name + ext), direct / (name + ext))
                run("open", k, name, scratch=scratch)
                folder = scratch / ("pq" if k == "duck" else k)
                mark(op="evict", tag=k, name=name, pages=pages(folder.iterdir(), True))
                run("open", k, name, scratch=scratch)
                run("check", k, name, scratch=scratch)


def run_study():
    from concurrent.futures import ThreadPoolExecutor
    if root.is_relative_to(Path(__file__).resolve().parents[2]) or any(root.iterdir()):
        raise ValueError("Use a new empty scratch folder outside the checkout")
    (root / "edge").mkdir()
    run("edges", "all", scratch=root / "edge")
    if len(sys.argv) == 4 and sys.argv[3] == "synthetic":
        for name, seconds in [("m15", 900), ("m1", 60)]:
            run("generate", seconds)
            run("verify", recordings, name)
            for k in kinds:
                if k != "duck":
                    run("build", k, name)
                run("check", k, name)
                run("read", k, name, 2)
        return
    files = sorted(recordings.glob("glbx-mdp3-2026????.mbo.dbn.zst"))
    files = [f for f in files if "20261028" <= f.name.split("-")[2][:8] <= "20261126"]
    if ref not in files or len(files) != 26:
        raise ValueError("Expected the 26 daily reference recordings")
    with ThreadPoolExecutor(3) as pool:
        list(pool.map(lambda f: run("extract", f), files))
    prepare()
    checks([*kinds, "json"])
    reads("small")
    reads("month")
    costs()
    year_opens()


if __name__ == "__main__":
    run_study()
