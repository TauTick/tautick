using System.Diagnostics;
using System.Text.Json;
using TauTick.Adapters.Databento;
using TauTick.MarketData;

// Run one scenario per process. Read only the saved cursor before starting the timer.
if (args is not [var cache, var summary, var scenario, var repeats] || !int.TryParse(repeats, out int warm) || warm < 0)
    throw new ArgumentException("Expected CACHE CLI_SUMMARY SCENARIO WARM_REPEATS.");

bool preparing = scenario is "prepare-minutes" or "prepare-detail";
using var json = scenario == "prepare-minutes" ? null : JsonDocument.Parse(File.ReadAllText(summary));
var cursor = json?.RootElement.GetProperty("source").GetProperty("Cursor").Deserialize<HistoryCursor>();
var day = new DateTimeOffset(2026, 10, 28, 0, 0, 0, TimeSpan.Zero);
var noon = day.AddHours(12);
var window = new HistoryRequest("ESZ6", noon, noon.AddMinutes(15), AsOf: cursor);
var month = window with { StartUtc = day, EndUtc = day.AddDays(30) };
var m1 = TimeSpan.FromMinutes(1);
var seconds = TimeSpan.FromSeconds(15);

if (preparing)
{
    await Measure(month, scenario == "prepare-minutes" ? m1 : seconds, 1024, 0);
    return;
}

if (scenario is "shared-day" or "shared-month")
{
    int opens = 0;
    var reader = new LocalMarketData(cache, p =>
    {
        if (p.Stage.StartsWith("open-", StringComparison.Ordinal)) Interlocked.Increment(ref opens);
    });
    // The same study client builds against the baseline, before MemoryUsage existed.
    var usage = typeof(LocalMarketData).GetProperty("MemoryUsage");
    var active = usage?.PropertyType.GetProperty("ActiveBytes");
    var full = month with { EndUtc = scenario == "shared-day" ? day.AddDays(1) : day.AddDays(30) };
    for (int run = 0; run <= warm + 1; run++)
    {
        opens = 0;
        var before = usage?.GetValue(reader);
        long allocated = GC.GetTotalAllocatedBytes(true);
        long start = Stopwatch.GetTimestamp();
        async Task<object> Scan(HistoryRequest range)
        {
            double? first = null;
            int count = 0;
            long volume = 0;
            long sampledActive = 0;
            HistorySource? last = null;
            await foreach (var batch in reader.StreamBarsAsync(range, seconds))
            {
                first ??= Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (active != null)
                    sampledActive = Math.Max(sampledActive, (long)active.GetValue(usage!.GetValue(reader))!);
                last = batch.Source;
                foreach (var bar in batch.Rows) volume += bar.Volume ?? 0;
                count += batch.Rows.Count;
            }
            if (count != (range.EndUtc - range.StartUtc) / seconds || last == null ||
                !last.CacheHit || last.OriginalBytesRead != 0 || last.Cursor.SelectionRevision != cursor!.SelectionRevision
                || last.Cursor.Record != cursor.Record)
                throw new InvalidDataException("Unexpected prepared selection.");
            return new { first, total = Stopwatch.GetElapsedTime(start).TotalMilliseconds, count, volume, sampledActive,
                last.OriginalBytesRead, seriesBlocks = last.Segments.Sum(s => s.BlocksRead) };
        }
        var scans = new List<Task<object>> { Scan(full) };
        if (run > warm) scans.Add(Scan(full with { StartUtc = day.AddHours(1) }));
        var results = await Task.WhenAll(scans);
        using var process = Process.GetCurrentProcess();
        var after = usage?.GetValue(reader);
        if (active?.GetValue(after) is long remaining && remaining != 0)
            throw new InvalidDataException("Active cache entries remain after enumeration.");
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            scenario, run, results, opens, before, after, peak = process.PeakWorkingSet64,
            allocated = GC.GetTotalAllocatedBytes(true) - allocated
        }));
    }
    return;
}

if (scenario == "retained")
{
    // Intrusive, separate from timings. Sample live managed memory while the
    // enumerator is suspended. Then keep a caller-owned snapshot through GC.
    var reader = new LocalMarketData(cache);
    int rows = 0;
    await foreach (var batch in reader.StreamBarsAsync(month, seconds, 1024))
    {
        rows += batch.Rows.Count;
        if (rows is 1024 or 87040 or 172800)
            Console.WriteLine(JsonSerializer.Serialize(new { rows, live = GC.GetTotalMemory(true) }));
    }
    var snapshot = await reader.GetBarsAsync(month, seconds);
    if (rows != 172800 || rows != snapshot.Rows.Count || snapshot.Source.Cursor != cursor)
        throw new InvalidDataException("Unexpected retained-memory sample.");
    Console.WriteLine(JsonSerializer.Serialize(new { snapshot = rows, live = GC.GetTotalMemory(true) }));
    GC.KeepAlive(snapshot);
    return;
}

if (scenario == "verify")
{
    var reader = new LocalMarketData(cache);
    var detail = await reader.GetBarsAsync(window, seconds);
    var parent = await reader.GetBarsAsync(window, m1);
    if (parent.Source.Cursor != cursor || detail.Source.Cursor != cursor || detail.Rows.Count != 60
        || parent.Rows.Count != 15 || detail.Rows.Sum(b => b.Volume) != 8096)
        throw new InvalidDataException("Unexpected reference window.");
    foreach (var (group, minute) in detail.Rows.Chunk(4).Zip(parent.Rows))
    {
        var values = group.Select(b => b.Values).OfType<Bar>().ToArray();
        if (group[0].StartUtc != minute.StartUtc || !minute.IsComplete || !group.All(b => b.IsComplete)
            || minute.Values != new Bar(minute.StartUtc, m1, values[0].Open, values.Max(b => b.High),
                values.Min(b => b.Low), values[^1].Close, values.Sum(b => b.Volume)))
            throw new InvalidDataException($"Mismatch at {minute.StartUtc:O}.");
    }
    Console.WriteLine("All 15 complete minutes agree, 8,096 contracts.");
    return;
}

for (int run = 0; run <= warm; run++)
{
    switch (scenario)
    {
        case "short": await Measure(window, seconds, 16, run); break;
        case "hour": await Measure(window with { EndUtc = noon.AddHours(1) }, seconds, 16, run); break;
        case "day": await Measure(window with { StartUtc = day, EndUtc = day.AddDays(1) }, seconds, 1024, run); break;
        case "month": await Measure(month, seconds, 1024, run); break;
        case "minutes": await Measure(month, m1, 1024, run); break;
        case "shift":
            await Measure(window with { StartUtc = noon.AddMinutes(run), EndUtc = noon.AddMinutes(run + 15) },
                seconds, 16, run);
            break;
        case "switch":
            await Measure(window, m1, 16, run);
            await Measure(window, seconds, 16, run);
            break;
        default: throw new ArgumentException("Unknown scenario.");
    }
}

async Task Measure(HistoryRequest request, TimeSpan width, int batchSize, int run)
{
    int clocks = 0, minutes = 0, trades = 0, count = 0;
    long start = 0;
    double? prepared = null;
    var reader = new LocalMarketData(cache, p =>
    {
        switch (p.Stage)
        {
            case "prepared": prepared = Stopwatch.GetElapsedTime(start).TotalMilliseconds; break;
            case "open-clock": clocks++; break;
            case "open-m1": minutes++; break;
            case "open-trades": trades++; break;
        }
    });
    HistorySource? source = null;
    double? first = null;
    long before = GC.GetTotalAllocatedBytes(precise: true);
    start = Stopwatch.GetTimestamp();
    await foreach (var batch in reader.StreamBarsAsync(request, width, batchSize))
    {
        first ??= Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        count += batch.Rows.Count;
        source = batch.Source;
    }
    double full = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    long allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
    using var process = Process.GetCurrentProcess();
    if (source == null || cursor != null && source.Cursor != cursor || preparing != prepared.HasValue
        || !preparing && (!source.CacheHit || source.OriginalBytesRead != 0)
        || count != (request.EndUtc - request.StartUtc) / width || width == m1 && trades != 0)
        throw new InvalidDataException("Unexpected cache, cursor or row count.");
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        scenario, run, prepared, source = preparing ? source : null, width = width.TotalSeconds,
        count, first, full, allocated, peak = process.PeakWorkingSet64,
        clocks, minutes, trades, blocks = source.Segments.Sum(s => s.BlocksRead), source.OriginalBytesRead
    }));
}
