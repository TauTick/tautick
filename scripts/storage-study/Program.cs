using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using TauTick.Adapters.Databento;
using TauTick.MarketData;

if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException();
var root = args[0];
var op = args[1];
var tag = args[2];
var source = Path.Combine(root, "direct");
Directory.CreateDirectory(source);
var clock = Stopwatch.StartNew();

switch (op)
{
    case "open":
        // Synthetic provider bars are already normalized. Include verification every time.
        string series = args[3];
        var expected = Load(source, series);
        string layout = tag == "duck" ? "pq" : tag;
        string folder = Path.Combine(root, layout);
        string target = Path.Combine(folder, series);
        clock.Restart();
        if (Inputs.Revision(Path.Combine(source, series)) != expected.Revision)
            throw new InvalidDataException("Source changed");
        double verify = clock.Elapsed.TotalMilliseconds;
        bool miss = !File.Exists(target);
        if (miss)
        {
            Directory.CreateDirectory(folder);
            Build<Candle>(series, target, expected, layout);
        }
        double ready = clock.Elapsed.TotalMilliseconds;
        var open = new Trial<Candle>(root, tag, [new(series, expected)], Window.All).Run(true);
        var full = clock.Elapsed.TotalMilliseconds;
        if (open.Count != expected.Count) throw new InvalidDataException("Short series");
        DuckSession.Close();
        Report(new { op, series, tag, miss, verify, ready, full, open.Sum, open.Count });
        break;
    case "edges":
        Edges.Check(root);
        Report(new { op, passed = true });
        break;
    case "verify":
        var names = args[3] == "all" ? Ids(source, "month") : [args[3]];
        var revisions = names.Select(id => Load(source, id)).ToArray();
        clock.Restart();
        foreach (var meta in revisions)
        {
            string file = Path.Combine(meta.Origin.EndsWith(".zst") ? tag : source, meta.Origin);
            if (Inputs.Revision(file) != meta.Revision) throw new InvalidDataException("Source changed");
        }
        Report(new { op, id = args[3], ms = clock.Elapsed.TotalMilliseconds, peak = Process.GetCurrentProcess().PeakWorkingSet64 });
        break;
    case "extract":
        Inputs.Extract(tag, source);
        break;
    case "json":
        using (var stream = File.OpenRead(tag))
        {
            var cache = new RecordedDayCache(Path.Combine(root, "json"));
            var (entry, hit) = await cache.OpenRecordingAsync(stream, "ESZ6", default, 10252, Inputs.Reference);
            double ms = clock.Elapsed.TotalMilliseconds;
            var day = entry.Day;
            Report(new { op, hit, ms, peak = Process.GetCurrentProcess().PeakWorkingSet64 });
            if (day.Bars.Count(b => b.Values != null) != 5499 || day.Bars.Sum(b => b.Volume) != 1535372)
                throw new InvalidDataException();
            var meta = Load(source, "20261028");
            foreach (var seconds in new[] { 15, 60 })
            {
                var bars = seconds == 15 ? day.Bars : ChartTimeframe.M1.Project(day);
                Save(seconds == 15 ? "seconds" : "day", bars.Select(Candle.From).ToArray(),
                    meta with { Basis = "GLBX.MDP3/MBO/exchange/v8", Seconds = seconds, Count = bars.Count });
            }
        }
        break;
    case "generate":
        int width = int.Parse(tag);
        var start = Inputs.Ns(DateTimeOffset.UnixEpoch.AddYears(55));
        var state = 123456789u;
        uint Next() => state = unchecked(state * 1664525u + 1013904223u);
        var barsYear = new Candle[365 * 86400 / width];
        long price = 5000_000_000_000;
        for (int i = 0; i < barsYear.Length; i++)
        {
            long t = start + (long)i * width * 1_000_000_000;
            long delta = (Next() % 9 - 4L) * 250_000_000;
            barsYear[i] = i % 997 == 0 ? new(t, 0, 0, 0, 0, -1, 0, 4)
                : i % 101 == 0 ? new(t, 0, 0, 0, 0, 0, 0, 6)
                : new(t, price, price + Math.Max(0, delta) + 250_000_000, price + Math.Min(0, delta) - 250_000_000,
                    price + delta, 1 + Next() % 5000, 0, 14);
            if (barsYear[i].Volume > 0) price += delta;
        }
        var name = width == 900 ? "m15" : "m1";
        Save(name, barsYear, new(name, "", "SYN-YEAR", 1, "synthetic/OHLCV/receive/v1",
            width, start, 0, [], barsYear.Length));
        break;
    case "build":
        var output = Path.Combine(root, tag);
        Directory.CreateDirectory(output);
        foreach (var id in Ids(source, args[3]))
        {
            var meta = Load(source, id);
            string file = Path.Combine(output, id);
            if (meta.Seconds == 0) Build<Tick>(id, file, meta, tag);
            else Build<Candle>(id, file, meta, tag);
        }
        break;
    case "check":
    case "read":
        var task = args[3];
        string key = task switch { "stream" or "load" or "busy" => "month", "windows" => "20261028", _ => task };
        Part[] parts = Ids(source, key).Select(id => new Part(id, Load(source, id))).ToArray();
        if (parts.Length == 0) throw new InvalidDataException();
        if (parts[0].Metadata.Seconds == 0) Test<Tick>(parts);
        else Test<Candle>(parts);
        DuckSession.Close();
        if (op == "read")
        {
            long managed = GC.GetTotalMemory(true);
            using var process = Process.GetCurrentProcess();
            Report(new { op = "memory", tag, task, managed, peak = process.PeakWorkingSet64,
                rss = process.WorkingSet64 });
        }
        break;
    default:
        throw new ArgumentException(op);
}

void Save(string id, Candle[] bars, Source meta)
{
    var file = Path.Combine(source, id);
    using (var f = File.Create(file)) f.Write(MemoryMarshal.AsBytes(bars.AsSpan()));
    if (meta.Revision == "") meta = meta with { Revision = Inputs.Revision(file) };
    File.WriteAllText(file + ".json", JsonSerializer.Serialize(meta));
}

static string[] Ids(string folder, string id) => id == "month"
    ? Directory.GetFiles(folder, "20??????.json").Select(p => Path.GetFileNameWithoutExtension(p)).Order().ToArray()
    : [id];

static Source Load(string folder, string id) =>
    JsonSerializer.Deserialize<Source>(File.ReadAllText(Path.Combine(folder, id + ".json")))!;

static void Report(object result) => Console.WriteLine(JsonSerializer.Serialize(result));

void Build<T>(string id, string file, Source meta, string format) where T : unmanaged, IRow<T>
{
    var watch = Stopwatch.StartNew();
    var rows = new T[meta.Count];
    using (var input = File.OpenRead(Path.Combine(source, id))) input.ReadExactly(MemoryMarshal.AsBytes(rows.AsSpan()));
    var stage = watch.Elapsed.TotalMilliseconds;
    watch.Restart();
    Layout<T>.Write(format, file + ".tmp", rows);
    File.Move(file + ".tmp", file);
    File.WriteAllText(file + ".json", JsonSerializer.Serialize(meta));
    var ms = watch.Elapsed.TotalMilliseconds;
    if (op == "build") Report(new { op, tag, id, stage, ms, meta.Count, peak = Process.GetCurrentProcess().PeakWorkingSet64 });
}

void Test<T>(Part[] parts) where T : unmanaged, IRow<T>, IEquatable<T>
{
    var task = args[3];
    long midnight = parts[0].Metadata.Start;
    Window Range(int hour, int mins) => new(midnight + hour * 3600_000_000_000L,
        midnight + (hour * 60L + mins) * 60_000_000_000L);
    var cases = new Dictionary<string, Window>();
    if (task == "windows")
    {
        foreach (int hour in new[] { 1, 12, 23 })
            foreach (int length in new[] { 1, 15 })
                cases.Add($"{hour}-{length}", Range(hour, length));
        if (op == "check")
            foreach (var cursor in new[] { 9415, 9421, 9422 })
                cases.Add(cursor.ToString(), Range(0, 1) with { Cursor = cursor });
    }
    else cases.Add(task, task == "seconds" ? Range(11, 180) : Window.All);

    if (op == "check")
    {
        foreach (var w in cases.Values) new Trial<T>(root, tag, parts, w).Compare();
        Report(new { op, tag, task, matched = parts.Sum(p => (long)p.Metadata.Count) });
        return;
    }

    int repeats = int.Parse(args[4]);
    for (int i = 0; i < repeats; i++)
    {
        foreach (var (label, w) in cases.Skip(i % cases.Count).Concat(cases.Take(i % cases.Count)))
        {
            var trial = new Trial<T>(root, tag, parts, w);
            var result = task == "busy" ? Contend(trial, parts[0], Range(12, 1)) :
                trial.Run(task != "stream");
            if (w == Window.All && result.Count != parts.Sum(p => p.Metadata.Count))
                throw new InvalidDataException("Count mismatch");
            Report(new { op, tag, task, label, i, result });
        }
    }
}

Result Contend<T>(Trial<T> scan, Part part, Window window) where T : unmanaged, IRow<T>, IEquatable<T>
{
    using var ready = new ManualResetEventSlim();
    using var go = new ManualResetEventSlim();
    using var done = new ManualResetEventSlim();
    var probe = Task.Factory.StartNew(() =>
    {
        var reader = new Trial<T>(root, tag, [part], window);
        var warm = reader.Run(true);
        var times = new List<double>();
        ready.Set();
        go.Wait();
        while (!done.IsSet)
        {
            var r = reader.Run(true);
            if (r.Count != warm.Count || r.Sum != warm.Sum) throw new InvalidDataException();
            if (!done.IsSet) times.Add(r.Ms);
            if (done.Wait(10)) break;
        }
        DuckSession.Close();
        return times;
    }, TaskCreationOptions.LongRunning);
    WaitHandle.WaitAny([ready.WaitHandle, ((IAsyncResult)probe).AsyncWaitHandle]);
    if (probe.IsFaulted) throw probe.Exception!;
    Result result = scan.Run(false, go.Set);
    done.Set();
    var times = probe.GetAwaiter().GetResult();
    Report(new { op = "contention", tag, times });
    return result;
}
