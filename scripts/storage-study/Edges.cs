using System.Runtime.InteropServices;
using System.Text.Json;
using TauTick.MarketData;

// No market files needed. The tie spans application buffers, Parquet groups and Arrow batches.
static class Edges
{
    public static void Check(string root)
    {
        const int n = 16385;
        const ulong edge = 60_000_000_000;
        static OrderBookUpdate Update(int i, ulong stamp, bool end, bool trade)
        {
            var p = new ReplayPosition(i, stamp, edge + (ulong)i, (uint)i, false, i == 2);
            return new(7, p, trade ? OrderAction.Trade : OrderAction.None, OrderSide.None, 0, 0, 0, end,
                false, trade ? new(7, p, 100_000_000_001L + i, 3, (OrderSide)(i % 3)) : null);
        }
        var updates = Enumerable.Range(1, n).Select(i => Update(i, edge - 1, i < n - 1, true))
            .Concat([
                Update(n + 1, edge, true, false) with { TradeCoverage = new(0, edge) },
                Update(n + 2, edge, true, true),
                Update(n + 3, edge - 1, false, true),
                Update(n + 4, 3 * edge, true, false) with { TradeCoverage = new(edge, 3 * edge) },
                Update(n + 5, 4 * edge, true, false),
                Update(n + 6, 4 * edge, false, true)
            ]);
        using var session = new MarketDataSession(new InMemoryOrderBookSource("SYN", 7, updates));
        session.RunToEnd();
        var ticks = session.ReadTrades().Select(t => Tick.From(t.Print, t.VisibleAt)).ToArray();
        var bars = session.ReadTimeBars(TimeSpan.FromMinutes(1), DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddMinutes(4)).Bars;
        if (ticks.Length != n + 2 || ticks[0].Received <= (long)edge ||
            ticks[n - 2].Published != n + 1 || ticks[n - 1].Published != n + 1 ||
            bars[0].CorrectionRecord != n + 4 || bars[1].Volume != 3 ||
            !bars[2].IsKnownQuiet || bars[2].Volume != 0 || bars[3].Volume != null)
            throw new InvalidDataException("Unexpected direct trace");
        RoundTrip(root, "ticks", ticks, 0, [Window.All, new(0, (long)edge, n),
            new(0, (long)edge, n + 1), new(0, (long)edge, n + 3), new(0, (long)edge, n + 4),
            new((long)edge, (long)edge + 1)]);
        RoundTrip(root, "bars", bars.Select(Candle.From).ToArray(), 60, [Window.All]);
        DuckSession.Close();
    }

    static void RoundTrip<T>(string root, string id, T[] rows, int seconds, Window[] windows)
        where T : unmanaged, IRow<T>, IEquatable<T>
    {
        string original = Path.Combine(root, "direct", id);
        File.WriteAllBytes(original, MemoryMarshal.AsBytes(rows.AsSpan()).ToArray());
        var meta = new Source(id, Inputs.Revision(original), "SYN", 7, "synthetic/exchange/v1",
            seconds, 0, 16390, [0, 180_000_000_000], rows.Length);
        foreach (string kind in new[] { "bin", "sql", "pq", "duck" })
        {
            if (kind != "duck")
            {
                Directory.CreateDirectory(Path.Combine(root, kind));
                var file = Path.Combine(root, kind, id);
                Layout<T>.Write(kind, file, rows);
                File.WriteAllText(file + ".json", JsonSerializer.Serialize(meta));
            }
            foreach (var w in windows) new Trial<T>(root, kind, [new(id, meta)], w).Compare();
        }
        using (var stream = File.Open(original, FileMode.Open))
        {
            byte different = (byte)(stream.ReadByte() ^ 1);
            stream.Position = 0;
            stream.WriteByte(different);
        }
        string changed = Inputs.Revision(original);
        if (meta.Revision == changed) throw new InvalidDataException();
        foreach (var bad in new[] { meta with { Revision = changed }, meta with { Instrument = 8 },
            meta with { Basis = "synthetic/receive/v1" } })
        foreach (string kind in new[] { "bin", "sql", "pq", "duck" })
        {
            try { new Trial<T>(root, kind, [new(id, bad)], Window.All).Read((_, _) => { }); }
            catch (InvalidDataException ex) when (ex.Message == "Stale segment") { continue; }
            throw new InvalidDataException("Accepted incompatible data");
        }
    }
}
