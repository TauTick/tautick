using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using DuckDB.NET.Data;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args is not [var root, var workload, "cs" or "sql" or "hybrid", var repetitions] ||
    !int.TryParse(repetitions, out int warm) || warm < 0)
    throw new ArgumentException("SCRATCH WORKLOAD cs|sql|hybrid WARM_REPEATS");
Directory.SetCurrentDirectory(root);
bool sql = args[2] == "sql";
bool busy = workload.StartsWith("busy-", StringComparison.Ordinal);
string scenario = busy ? workload[5..] : workload;
if (scenario == "compare")
{
    if (!Analytics.Search(false).SequenceEqual(Analytics.Search(true)) ||
        !Analytics.Ranking(false).SequenceEqual(Analytics.Ranking(true)))
        throw new InvalidDataException("Analytical results differ.");
    using var version = Study.Command("SELECT version()");
    Console.WriteLine($"All matches and ranks agree. DuckDB {version.ExecuteScalar()}");
    return;
}

using var stop = new CancellationTokenSource();
var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var worker = busy ? Task.Factory.StartNew(() =>
{
    int scans = 0;
    var watch = Stopwatch.StartNew();
    try
    {
        do
        {
            if (Analytics.Search(args[2] != "cs").Count() == 0) throw new InvalidDataException();
            scans++;
            ready.TrySetResult();
        } while (!stop.IsCancellationRequested);
        Console.Error.WriteLine($"{scans} scans in {watch.Elapsed.TotalSeconds:F3} s");
    }
    catch (Exception e) { ready.TrySetException(e); throw; }
    finally { DuckSession.Close(); }
}, TaskCreationOptions.LongRunning) : null;

try
{
    if (busy) await ready.Task;
    for (int run = 0; run <= warm; run++)
    {
        if (scenario == "switch")
            await Recorded.Execute("open", sql, new Probe());
        var probe = new Probe();
        switch (scenario)
        {
            case "generate": Analytics.Generate(sql); break;
            case "search": probe.Consume(Analytics.Search(sql), 64); break;
            case "rank": probe.Consume(Analytics.Ranking(sql), 10); break;
            default: await Recorded.Execute(scenario == "switch" ? "detail" : scenario, sql, probe); break;
        }
        probe.Report(workload, args[2], run);
    }
}
finally
{
    stop.Cancel();
    if (worker != null) await worker;
    DuckSession.Close();
}

static class Study
{
    [ThreadStatic] static bool configured;
    public static DuckDBCommand Command(string query)
    {
        var db = DuckSession.Get(); // one thread per connection
        if (!configured)
        {
            using var setup = db.CreateCommand();
            setup.CommandText = "SET memory_limit='512MB'";
            setup.ExecuteNonQuery();
            configured = true;
        }
        var cmd = db.CreateCommand();
        cmd.UseStreamingMode = true;
        cmd.CommandText = query;
        return cmd;
    }
}

sealed class Probe
{
    static long[] Io() => !OperatingSystem.IsLinux() ? [] :
        File.ReadLines("/proc/self/io").Where(line => line.StartsWith("rchar:") ||
            line.StartsWith("read_bytes:") || line.StartsWith("write_bytes:"))
            .Select(line => long.Parse(line.Split(' ')[1])).ToArray();
    readonly long[] io = Io();
    readonly long before = GC.GetTotalAllocatedBytes(true);
    readonly Stopwatch watch = Stopwatch.StartNew();
    int count;
    double? first;
    public double? Gate { get; set; }
    public double Milliseconds => watch.Elapsed.TotalMilliseconds;
    public void Batch(int length)
    {
        first ??= Milliseconds;
        count += length;
    }
    public void Consume<T>(IEnumerable<T> rows, int batch)
    {
        foreach (var chunk in rows.Chunk(batch)) Batch(chunk.Length);
    }
    public void Report(string workload, string reader, int run)
    {
        double full = Milliseconds;
        long allocated = GC.GetTotalAllocatedBytes(true) - before;
        using var process = Process.GetCurrentProcess();
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            workload, reader, run, first, full, gate = Gate, count, allocated, peak = process.PeakWorkingSet64,
            io = Io().Zip(io, (end, start) => end - start)
        }));
    }
}
