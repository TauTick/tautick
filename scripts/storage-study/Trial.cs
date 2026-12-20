using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using TauTick.Adapters.Databento;
using TauTick.MarketData;

record Part(string Id, Source Metadata);

class Trial<T>(string root, string kind, Part[] parts, Window window) where T : unmanaged, IRow<T>, IEquatable<T>
{
    static bool Same(Source x, Source y) =>
        (x with { Coverage = y.Coverage }) == y && x.Coverage.SequenceEqual(y.Coverage);

    public void Read(ReadOnlySpanAction<T, Window> emit)
    {
        foreach (var part in parts)
        {
            if (kind == "json")
            {
                using var input = File.OpenRead(Directory.GetFiles(Path.Combine(root, "json"), "*.json").Single());
                var day = JsonSerializer.Deserialize<CachedRecording>(input)!.Day;
                if (day.Revision != part.Metadata.Revision || day.InstrumentId != part.Metadata.Instrument ||
                    day.Symbol != part.Metadata.Contract || Inputs.Ns(day.StartUtc) != part.Metadata.Start)
                    throw new InvalidDataException("Stale JSON");
                var bars = part.Metadata.Seconds == 15 ? day.Bars : ChartTimeframe.M1.Project(day);
                var result = bars.Where(b => Inputs.Ns(b.StartUtc) >= window.From && Inputs.Ns(b.StartUtc) < window.To)
                    .Select(Candle.From).ToArray();
                emit(MemoryMarshal.Cast<Candle, T>(result.AsSpan()), Window.All);
                continue;
            }
            string file = Path.Combine(root, kind == "duck" ? "pq" : kind, part.Id);
            var actual = JsonSerializer.Deserialize<Source>(File.ReadAllText(file + ".json"))!;
            if (!Same(actual, part.Metadata)) throw new InvalidDataException("Stale segment");
            Layout<T>.Read(kind, file, window, emit);
        }
    }

    public void Compare()
    {
        foreach (var part in parts)
        {
            var expected = new T[part.Metadata.Count];
            using var input = File.OpenRead(Path.Combine(root, "direct", part.Id));
            input.ReadExactly(MemoryMarshal.AsBytes(expected.AsSpan()));
            int pos = 0;
            var trial = new Trial<T>(root, kind, [part], window);
            trial.Read((block, w) =>
            {
                foreach (ref readonly var row in block)
                {
                    if (!w.Contains(row)) continue;
                    while (pos < expected.Length && !window.Contains(expected[pos])) pos++;
                    if (pos == expected.Length || !row.Equals(expected[pos++]))
                        throw new InvalidDataException($"{kind} {part.Id} differs near {pos}");
                }
            });
            while (pos < expected.Length && !window.Contains(expected[pos])) pos++;
            if (pos != expected.Length) throw new InvalidDataException("Short read");
        }
    }

    // Work on borrowed spans. Only the load path owns a copy after each callback returns.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public Result Run(bool keep, Action? startProbe = null)
    {
        long start = Stopwatch.GetTimestamp();
        double first = -1;
        int count = 0;
        long sum = 0;
        List<T[]>? owned = keep ? [] : null;
        Read((block, w) =>
        {
            T[]? selected = null;
            if (w != Window.All)
            {
                int n = 0;
                foreach (ref readonly var row in block)
                {
                    if (!w.Contains(row)) continue;
                    selected ??= new T[block.Length];
                    selected[n++] = row;
                }
                if (n == 0) return;
                block = selected.AsSpan(0, n);
            }
            if (owned != null) owned.Add(block.ToArray());
            foreach (ref readonly var row in block) sum = unchecked(sum + row.Time);
            count += block.Length;
            if (first < 0)
            {
                first = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                startProbe?.Invoke();
            }
        });
        double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        GC.KeepAlive(owned);
        return new(first, elapsed, count, sum);
    }
}
record Result(double First, double Ms, int Count, long Sum);
