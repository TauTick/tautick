using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using TauTick.Adapters.Databento;
using TauTick.MarketData;

record Source(string Origin, string Revision, string Contract, uint Instrument, string Basis,
    int Seconds, long Start, long LastComplete, long[] Coverage, int Count);

[StructLayout(LayoutKind.Sequential, Pack = 1)]
readonly partial record struct Tick(long Time, long Record, long Received, long Price, long Published,
    long EndTime, long EndReceived, uint Sequence, uint Size, uint EndSequence, byte Side, byte Quality)
{
    public static Tick From(TradePrint t, ReplayPosition end)
    {
        var p = t.Position;
        return new((long)p.EventNanoseconds, p.Record, (long)p.ReceiveNanoseconds, t.PriceNanos, end.Record,
            (long)end.EventNanoseconds, (long)end.ReceiveNanoseconds, p.Sequence, t.Quantity, end.Sequence,
            (byte)t.AggressorSide, (byte)((p.ReceiveTimeUnreliable ? 1 : 0) | (end.ReceiveTimeUnreliable ? 2 : 0)
                | (p.IsSnapshot ? 4 : 0) | (end.IsSnapshot ? 8 : 0)));
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
readonly partial record struct Candle(long Time, long Open, long High, long Low, long Close, long Volume,
    long Correction, byte State)
{
    public static Candle From(TimeBarInterval b)
    {
        static long Price(decimal? p) => (long)((p ?? 0) * 1_000_000_000m);
        return new(Inputs.Ns(b.StartUtc), Price(b.Values?.Open), Price(b.Values?.High),
            Price(b.Values?.Low), Price(b.Values?.Close), b.Volume ?? -1, b.CorrectionRecord ?? 0,
            (byte)((int)b.Coverage | (b.IsClosed ? 4 : 0) | (b.Values != null ? 8 : 0)));
    }
}

static class Inputs
{
    public const string Reference = "83fbaa55f35cba1290552b413c68b7bd1569a20909d4e2f2d0a93646f2e27b79";
    public static long Ns(DateTimeOffset t) => checked((t - DateTimeOffset.UnixEpoch).Ticks * 100);
    public static string Revision(string file)
    {
        using var stream = File.OpenRead(file);
        return RecordedDayCache.IdentifyAsync(stream, default).GetAwaiter().GetResult();
    }

    public static void Extract(string file, string dest)
    {
        var timer = Stopwatch.StartNew();
        var revision = Revision(file);
        var verify = timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        using var stream = File.OpenRead(file);
        using var hash = SHA256.Create();
        using var checkedStream = new CryptoStream(stream, hash, CryptoStreamMode.Read);
        using var reader = new DatabentoMboReader(checkedStream, "ESZ6", instrumentId: 10252);
        var pending = new List<TradePrint>();
        var ticks = new List<Tick>();
        var coverage = new List<long>();
        bool unfinished = false;
        long cursor = 0, events = 0, volume = 0;
        while (reader.TryRead(out var update))
        {
            if (update.Action == OrderAction.GapNotice) continue;
            if (update.Trade is { } print) pending.Add(print);
            unfinished = !update.EndsEvent;
            if (unfinished) continue;
            events++;
            cursor = update.Position.Record;
            if (update.TradeCoverage is { } range)
            {
                if (coverage.Count > 0 && coverage[^1] == (long)range.StartNanoseconds)
                    coverage[^1] = (long)range.EndNanoseconds;
                else
                {
                    coverage.Add((long)range.StartNanoseconds);
                    coverage.Add((long)range.EndNanoseconds);
                }
            }
            if (pending.Count == 0) continue;
            foreach (var t in pending)
            {
                ticks.Add(Tick.From(t, update.Position));
                volume += t.Quantity;
            }
            pending.Clear();
        }
        if (unfinished || checkedStream.ReadByte() != -1 || Convert.ToHexStringLower(hash.Hash!) != revision)
            throw new InvalidDataException("Incomplete event or changed source");
        string day = reader.DayStartUtc.ToString("yyyyMMdd");
        if (day == "20261028" && (revision != Reference || reader.RecordsRead != 14955606 ||
            ticks.Count != 520118 || events != 12398988 || volume != 1535372 ||
            ticks[0].Record != 9416 || ticks[0].Published != 9422))
            throw new InvalidDataException("Wrong reference");
        var source = new Source(Path.GetFileName(file), revision, reader.Symbol, reader.InstrumentId,
            "GLBX.MDP3/MBO/exchange/v1", 0, Ns(reader.DayStartUtc), cursor, [..coverage], ticks.Count);
        var extract = timer.Elapsed.TotalMilliseconds;
        timer.Restart();
        var path = Path.Combine(dest, day);
        using (var output = File.Create(path))
            output.Write(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(ticks)));
        File.WriteAllText(path + ".json", JsonSerializer.Serialize(source));
        Console.WriteLine(JsonSerializer.Serialize(new { op = "extract", day, verify, extract, stage = timer.Elapsed.TotalMilliseconds,
            reader.RecordsRead, events, volume, ticks.Count, revision, spans = coverage.Count / 2,
            peak = Process.GetCurrentProcess().PeakWorkingSet64 }));
    }
}
