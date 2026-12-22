using TauTick.Adapters.Databento;
using TauTick.MarketData;

// The linked production block codec needs just this catalog value type.
namespace TauTick.Adapters.Databento
{
    internal sealed record MinuteIndex(int FirstFinalBlock);
}

readonly record struct Run(long Id, long Configuration, long Complete, long Score) : IRow<Run>
{
    public long Time => Id;
    public long Published => 0;
    public static int Fields => 4;
    public void Split(Span<long> v) => (v[0], v[1], v[2], v[3]) = (Id, Configuration, Complete, Score);
    public static Run Join(ReadOnlySpan<long> v) => new(v[0], v[1], v[2], v[3]);
}

readonly record struct Match(long Slot, long Sold, long Unknown, long Low, long High);
readonly record struct Rank(long Configuration, long Score, long Count);

static class Analytics
{
    const long Start = 1_672_531_200_000_000_000; // 2023-01-01 UTC
    const long Width = 300_000_000_000;
    const int Slots = 30 * 288;
    const int Parts = 36;
    const int Configurations = 1024;
    const long TickSize = 250_000_000;
    const long MaxRange = 4 * TickSize;
    static FileKey Key(int part) => new($"synthetic-v1-{part}", "SYN", 7, "trades");

    public static void Generate(bool sql)
    {
        string directory = sql ? "column" : "indexed";
        Directory.CreateDirectory(directory);
        for (int part = 0; part < Parts; part++)
        {
            var key = Key(part);
            using var writer = sql ? null : new HistoryWriter(directory, key, _ => true);
            var ticks = new List<Tick>();
            long record = 0;
            for (int slot = part * Slots; slot < (part + 1) * Slots; slot++)
            {
                if (slot % 101 == 0) continue; // no observations, coverage is independent
                for (int j = 0; j < 32; j++)
                {
                    ulong ns = checked((ulong)(Start + slot * Width + (j ^ 1) * 1_000_000_003L));
                    var position = new ReplayPosition(++record, ns, ns + 77, (uint)record, false, false);
                    long price = (20_000 + slot % 251 + j % (slot % 5 == 0 ? 2 : 8)) * TickSize;
                    var side = j % 11 == 0 ? OrderSide.None :
                        j < (slot % 7 == 0 ? 28 : 12) ? OrderSide.Ask : OrderSide.Bid;
                    var trade = new TradePrint(7, position, price, (uint)(1 + (slot + j) % 8), side);
                    if (sql) ticks.Add(Tick.From(trade, position));
                    else writer!.Trade(new(trade, position));
                }
            }
            if (sql) Layout<Tick>.Write("pq", $"{directory}/{part:D2}.parquet", ticks.ToArray());
            else
            {
                var digest = writer!.Finish();
                writer.Seal();
                writer.VerifyStaging(digest, CancellationToken.None);
                writer.Publish(Path.Combine(directory, key.Name));
                File.WriteAllBytes($"{directory}/{part:D2}.index", digest);
            }
        }
        var runs = Enumerable.Range(0, 1_048_576)
            .Select(i => new Run(i, i % Configurations, i % 13 == 0 ? 0 : 1,
                (i * 7919L % 1009) - 504 + i % 19)).ToArray();
        Layout<Run>.Write(sql ? "pq" : "bin", sql ? "runs.parquet" : "runs.bin", runs);
    }

    // One accumulator per exchange slot in the partition. No ordering by exchange time assumed.
    public struct Bucket
    {
        public long Sold, Unknown, Low, High;
        public bool Qualifies => Sold >= 100 && High - Low <= MaxRange;
        public void Add(TradePrint t)
        {
            if (t.AggressorSide == OrderSide.Ask) Sold += t.Quantity;
            if (t.AggressorSide == OrderSide.None) Unknown += t.Quantity;
            Low = Low == 0 ? t.PriceNanos : Math.Min(Low, t.PriceNanos);
            High = Math.Max(High, t.PriceNanos);
        }
    }

    public static IEnumerable<Match> Query(long start, string files, string coverage)
    {
        using var cmd = Study.Command($"""
                SELECT (v0 - {start}) // {Width} AS slot,
                       sum(CASE WHEN v10 = 2 THEN v8 ELSE 0 END)::BIGINT AS sold,
                       sum(CASE WHEN v10 = 0 THEN v8 ELSE 0 END)::BIGINT AS unknown_size,
                       min(v3) AS lo, max(v3) AS hi
                FROM read_parquet('{files}')
                WHERE {coverage}
                GROUP BY slot HAVING sold >= 100 AND hi - lo <= {MaxRange}
                ORDER BY slot
                """);
        using var rows = cmd.ExecuteReader();
        while (rows.Read())
            yield return new(rows.GetInt64(0), rows.GetInt64(1), rows.GetInt64(2), rows.GetInt64(3), rows.GetInt64(4));
    }

    public static IEnumerable<Match> Search(bool sql)
    {
        if (sql)
        {
            foreach (var hit in Query(Start, "column/*.parquet", $"((v0 - {Start}) // {Width}) % 97 <> 0"))
                yield return hit;
            yield break;
        }
        var buckets = new Bucket[Slots];
        for (int part = 0; part < Parts; part++)
        {
            Array.Clear(buckets);
            var key = Key(part);
            using var file = new IndexedHistoryFile(Path.Combine("indexed", key.Name), key,
                File.ReadAllBytes($"indexed/{part:D2}.index"));
            foreach (var t in file.Rows(0, ulong.MaxValue, r => IndexedHistoryFile.Trade(r, 7), _ => { }, default))
            {
                long slot = ((long)t.Print.Position.EventNanoseconds - Start) / Width;
                if (slot % 97 != 0) buckets[slot - part * Slots].Add(t.Print);
            }
            for (int i = 0; i < Slots; i++)
            {
                var b = buckets[i];
                if (b.Qualifies)
                    yield return new(part * Slots + i, b.Sold, b.Unknown, b.Low, b.High);
            }
        }
    }

    public static IEnumerable<Rank> Ranking(bool sql)
    {
        if (sql)
        {
            using var cmd = Study.Command("""
                SELECT v1, sum(v3)::BIGINT AS score, count(*)
                FROM read_parquet('runs.parquet') WHERE v2 = 1
                GROUP BY v1 ORDER BY score DESC, v1 LIMIT 10
                """);
            using var rows = cmd.ExecuteReader();
            while (rows.Read()) yield return new(rows.GetInt64(0), rows.GetInt64(1), rows.GetInt64(2));
            yield break;
        }
        var totals = new Rank[Configurations];
        Layout<Run>.Read("bin", "runs.bin", Window.All, (block, _) =>
        {
            foreach (var r in block)
            {
                if (r.Complete == 0) continue;
                ref var result = ref totals[r.Configuration];
                result = new(r.Configuration, result.Score + r.Score, result.Count + 1);
            }
        });
        foreach (var rank in totals.OrderByDescending(r => r.Score).ThenBy(r => r.Configuration).Take(10))
            yield return rank;
    }
}
