using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TauTick.Adapters.Databento;
using TauTick.Adapters.Databento.Tests;
using TauTick.MarketData;

static class Fixture
{
    const ulong Edge = 1_699_920_000_000_000_000;
    const ulong Minute = HistoryProjection.Minute;
    const string Symbol = "ESZ2023";
    const int N = 16_385;
    static readonly DateTimeOffset Midnight = DateTimeOffset.FromUnixTimeSeconds((long)(Edge / 1_000_000_000));
    static readonly HistoryRequest Range = new(Symbol, Midnight.AddMinutes(-1), Midnight.AddMinutes(4));
    static readonly TimeSpan M1 = TimeSpan.FromMinutes(1);

    // All values here are fixed ASCII tokens, integers and hashes. The schema fixes field order.
    static string Dataset(IEnumerable<string> revisions) => Convert.ToHexString(SHA256.HashData(
        Encoding.ASCII.GetBytes("v1/GLBX.MDP3/MBO/ESZ2023/7/exchange/normalize2/coverage2\n" +
            string.Join("\n", revisions) + "\n")));

    sealed record Saved(string Dataset, long Record, int Segment, string Rule, long Volume);

    public static async Task Check()
    {
        if (Directory.Exists("original") || File.Exists("saved.json"))
            throw new IOException("Use a fresh scratch directory for the fixture.");
        Directory.CreateDirectory("original");
        using (var a = new SyntheticMboFile(Edge - HistoryProjection.Day, symbol: Symbol))
        {
            a.Row('T', price: 100, size: 4, eventTime: Edge - 1, receiveTime: Edge - 1);
            File.WriteAllBytes("original/z.dbn.zst", a.Compress());
        }
        using (var b = new SyntheticMboFile(Edge, symbol: Symbol))
        {
            b.Row('N', eventTime: Edge, receiveTime: Edge);
            for (int i = 1; i <= N; i++)
                b.Row('T', 'A', price: 99 + i / 1_000_000_000m, size: (uint)i,
                    flags: i >= N - 1 ? (byte)0 : SyntheticMboFile.Last, eventTime: Edge - 1, receiveTime: Edge + (ulong)i);
            b.Row('N', eventTime: Edge, receiveTime: Edge + N + 1);
            b.Row('N', eventTime: Edge + 2 * Minute, receiveTime: Edge + 2 * Minute);
            b.Row('N', flags: SyntheticMboFile.Last | SyntheticMboFile.Gap,
                eventTime: Edge + 3 * Minute, receiveTime: Edge + 3 * Minute);
            b.Row('T', price: 106, size: 2, eventTime: Edge + 3 * Minute + 1, receiveTime: Edge + 3 * Minute + 2);
            File.WriteAllBytes("original/a.dbn.zst", b.Compress());
        }
        var reader = new LocalMarketData("fixture-cache");
        reader.RegisterFolder("original");
        await ParquetHistory.Export(reader, Range, new Probe());
        var history = ParquetHistory.Read();
        var end = history.Range.AsOf!;
        foreach (long limit in new long[] { 0, 1, N - 1, N, N + 1, N + 2, end.Record })
        {
            var query = Range with { AsOf = end with { Record = limit } };
            var indexed = await reader.GetTradesAsync(query);
            var source = history.Check(reader, query);
            long count = 1 + (limit >= N + 2 ? N : Math.Clamp(limit - 1, 0, N - 2)) + (limit == end.Record ? 1 : 0);
            if (source.Cursor != indexed.Source.Cursor || indexed.Rows.Count != count ||
                !indexed.Rows.SequenceEqual(history.Trades(query, source)))
                throw new InvalidDataException($"Publication or order mismatch at {limit}.");
            var bars = (await reader.GetBarsAsync(query, M1)).Rows;
            if (bars[0].IsClosed != (limit >= 1) || limit >= N + 2 &&
                (bars[0].CorrectionRecord != N + 2 || bars[0].CorrectionOrigin != end.Origin ||
                 bars[0].Values!.Close != 99.000016385m || bars[0].Volume != 4 + N * (N + 1L) / 2))
                throw new InvalidDataException("Incorrect midnight correction.");
            if (limit == end.Record)
            {
                if (!bars[2].IsKnownQuiet || bars[2].Volume != 0 || bars[3].Volume != null ||
                    !bars.SequenceEqual(history.Candles(query, source, 60)))
                    throw new InvalidDataException("Lost coverage or correction.");
            }
            else
            {
                try { history.Candles(query, source, 60).First(); throw new InvalidDataException("Future bar."); }
                catch (NotSupportedException) { }
            }
        }
        var original = await reader.GetBarsAsync(history.Range, M1);
        var id = Dataset(original.Source.Segments.Select(s => s.Origin.Revision));
        File.WriteAllText("saved.json", JsonSerializer.Serialize(new Saved(id, end.Record, 1,
            "v1/last-pre-midnight-volume", original.Rows[0].Volume!.Value)));
        var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText("saved.json"))!;
        string relocated = Path.Combine(Environment.GetEnvironmentVariable("TAU46_RELOCATION") ??
            Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(relocated);
        try
        {
            var inputs = original.Source.Segments.Select((s, i) =>
            {
                string dest = Path.Combine(relocated, $"{i}.dbn.zst");
                File.Copy(s.Origin.Path, dest);
                return dest;
            }).ToArray();
            string Status() => !inputs.All(File.Exists) ? "offline" :
                Dataset(inputs.Select(f => Inputs.Revision(f).ToUpperInvariant())) == saved.Dataset ? "verified" : "changed";
            if (Status() != "verified") throw new InvalidDataException("Relocation failed.");
            var rebuilt = new LocalMarketData("rebuilt");
            rebuilt.RegisterFolder(relocated);
            var moved = await rebuilt.GetBarsAsync(Range, M1);
            if (moved.Source.Cursor.SelectionRevision == end.SelectionRevision ||
                Dataset(moved.Source.Segments.Select(s => s.Origin.Revision)) != saved.Dataset ||
                moved.Source.Segments[saved.Segment].Origin != moved.Source.Cursor.Origin)
                throw new InvalidDataException("Invalid binding after relocation.");
            var result = await rebuilt.GetBarsAsync(Range with { AsOf = moved.Source.Cursor with { Record = saved.Record } }, M1);
            if (result.Rows[0].Volume != saved.Volume) throw new InvalidDataException("Changed result.");
            var bytes = File.ReadAllBytes(inputs[0]);
            bytes[^1] ^= 1;
            File.WriteAllBytes(inputs[0], bytes);
            if (Status() != "changed") throw new InvalidDataException("Accepted changed non-final input.");
            File.Delete(inputs[1]);
            if (Status() != "offline" || JsonSerializer.Deserialize<Saved>(File.ReadAllText("saved.json")) != saved)
                throw new InvalidDataException("Lost offline result.");
        }
        finally { Directory.Delete(relocated, recursive: true); }
        Console.Error.WriteLine("Passed tied publications, midnight, coverage, relocation, changed and offline inputs.");
    }
}
