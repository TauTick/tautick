using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TauTick.Adapters.Databento;
using TauTick.MarketData;

sealed record Hit(ReplayPosition Event, long Price, long Quantity, decimal Notional);

// Consume a whole publication even when a batch ends in the middle. One observation
// per trade-bearing event, including all aggressors. Compare without rounding VWAP.
sealed class Crossings
{
    readonly List<Hit> hits = [];
    ReplayPosition? pending;
    long price, volume;
    decimal notional;
    bool above;

    public void Add(PublishedTrade t)
    {
        if (pending != t.VisibleAt) Complete();
        pending = t.VisibleAt;
        price = t.Print.PriceNanos;
        volume += t.Print.Quantity;
        notional += (decimal)price * t.Print.Quantity;
    }

    public void Complete()
    {
        if (pending is not { } position) return;
        bool now = (decimal)price * volume > notional;
        if (above && !now) hits.Add(new(position, price, volume, notional));
        above = now;
        pending = null;
    }

    public List<Hit> Finish()
    {
        Complete();
        return hits;
    }
}

static class Recorded
{
    static readonly DateTimeOffset Day = new(2026, 10, 28, 0, 0, 0, TimeSpan.Zero);
    static readonly HistoryRequest Month = new("ESZ6", Day, Day.AddDays(30));
    static readonly DateTimeOffset Noon = Day.AddHours(12);

    public static async Task Execute(string name, bool sql, Probe probe)
    {
        var reader = new LocalMarketData("cache");
        switch (name)
        {
            case "fixture": await Fixture.Check(); return;
            case "export":
                await ParquetHistory.Export(reader, Month, probe);
                return;
            case "audit":
                await Audit(reader);
                return;
        }
        var range = JsonSerializer.Deserialize<HistoryRequest>(File.ReadAllText(name == "seek" ? "seek.json" : "month.json"))!;
        int width = name switch { "open" => 60, "detail" => 15, "minute" or "seek" => 0, _ => throw new ArgumentException(name) };
        if (name is "minute" or "detail")
            range = range with { StartUtc = Noon, EndUtc = Noon.AddMinutes(width == 15 ? 15 : 1) };
        int size = name == "open" ? 1024 : width == 15 ? 16 : 64;
        if (sql)
        {
            var history = ParquetHistory.Read();
            var source = history.Check(reader, range);
            if (source.Cursor != range.AsOf) throw new InvalidDataException("Cursor changed.");
            probe.Gate = probe.Milliseconds;
            if (width == 0) probe.Consume(history.Trades(range, source), size);
            else probe.Consume(history.Candles(range, source, width), size);
        }
        else
        {
            if (width == 0) await Count(reader.StreamTradesAsync(range, size));
            else await Count(reader.StreamBarsAsync(range, TimeSpan.FromSeconds(width), size));
        }
        async Task Count<T>(IAsyncEnumerable<HistoryBatch<T>> batches)
        {
            await foreach (var batch in batches)
            {
                if (batch.Source.Cursor != range.AsOf || !batch.Source.CacheHit ||
                    batch.Source.OriginalBytesRead != 0 || batch.Source.Warning != null)
                    throw new InvalidDataException("Expected a verified cache hit.");
                probe.Batch(batch.Rows.Count);
            }
        }
    }

    static async Task Audit(LocalMarketData reader)
    {
        var history = ParquetHistory.Read();
        var range = history.Range;
        var source = history.Check(reader, range);
        var revisions = string.Concat(source.Segments.Select(s => s.Origin.Revision + "\n"));
        if (range != (Month with { AsOf = source.Cursor }) || source.InstrumentId != 10252 ||
            Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(revisions))) !=
            "8f4e9855036583ec0418fdeabbba97145d9fa6b8085265cc52eeea4a8c1ccb70")
            throw new InvalidDataException("Wrong ESZ6 selection.");
        foreach (int width in new[] { 60, 15 })
        {
            var indexed = await reader.GetBarsAsync(range, TimeSpan.FromSeconds(width));
            if (!indexed.Rows.SequenceEqual(history.Candles(range, source, width)))
                throw new InvalidDataException($"Bar mismatch at {width} s.");
        }
        var m5 = (await reader.GetBarsAsync(range, TimeSpan.FromMinutes(5))).Rows;
        var buckets = new Analytics.Bucket[m5.Count];
        long startNs = Inputs.Ns(range.StartUtc);
        const long widthNs = 300_000_000_000;
        using (var sql = history.Trades(range, source).GetEnumerator())
        {
            int n = 0;
            await foreach (var batch in reader.StreamTradesAsync(range, 16384))
            foreach (var t in batch.Rows)
            {
                if (!sql.MoveNext() || t != sql.Current) throw new InvalidDataException($"Trade mismatch at {n}.");
                long slot = ((long)t.Print.Position.EventNanoseconds - startNs) / widthNs;
                if (m5[(int)slot].IsComplete) buckets[slot].Add(t.Print);
                n++;
            }
            if (n != 16_089_384 || sql.MoveNext()) throw new InvalidDataException($"Unexpected count {n}.");
        }
        // The retrospective query sees only fully covered, closed slots at the month cursor.
        var matches = buckets.Select((b, i) => (b, i)).Where(x => x.b.Qualifies)
            .Select(x => new Match(x.i, x.b.Sold, x.b.Unknown, x.b.Low, x.b.High)).ToArray();
        string eligible = string.Join(',', Enumerable.Range(0, m5.Count).Where(i => m5[i].IsComplete));
        if (!matches.SequenceEqual(Analytics.Query(startNs, "ticks-*.parquet", $"((v0 - {startNs}) // {widthNs}) IN ({eligible})")))
            throw new InvalidDataException("ESZ6 month search differs.");
        Console.Error.WriteLine($"ESZ6: {matches.Length} matches in {m5.Count(b => b.IsComplete)} complete slots.");
        File.WriteAllText("month.json", JsonSerializer.Serialize(range));

        var day = new HistoryRequest("ESZ6", Day, Day.AddDays(1), ThroughDay: DateOnly.FromDateTime(Day.Date));
        var direct = new Crossings();
        var first = history.Parts[0].Origin;
        if (!Inputs.Revision(first.Path).Equals(first.Revision, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Changed replay input.");
        using (var file = File.OpenRead(first.Path))
        using (var replay = MarketDataSession.ForCursorInspection(new DatabentoMboReader(file, day.Symbol, instrumentId: 10252)))
        {
            replay.TradePublished += direct.Add;
            replay.EventCompleted += _ => direct.Complete();
            replay.RunToEnd();
        }
        var expected = direct.Finish();
        var scan = new Crossings();
        HistoryCursor? cursor = null;
        await foreach (var batch in reader.StreamTradesAsync(day, 1024))
        {
            cursor = batch.Source.Cursor;
            foreach (var t in batch.Rows) scan.Add(t);
        }
        Compare("indexed", scan.Finish());
        day = day with { ThroughDay = null, AsOf = cursor };
        var duck = new Crossings();
        foreach (var t in history.Trades(day, history.Check(reader, day))) duck.Add(t);
        Compare("duck", duck.Finish());

        void Compare(string path, List<Hit> actual)
        {
            Console.Error.WriteLine($"{path}: replay={expected.Count} actual={actual.Count} " +
                $"missed={expected.Except(actual).Count()} extra={actual.Except(expected).Count()}");
            if (actual.Count == 0 || !expected.SequenceEqual(actual))
                throw new InvalidDataException("Ordered crossings differ.");
        }

        // Recreate the state from the reset boundary using only publications through this close.
        var hit = expected.First(h => h.Event.EventNanoseconds >= HistoryProjection.Nanos(Noon));
        var prefix = day with { AsOf = cursor! with { Record = hit.Event.Record } };
        var reopened = new Crossings();
        foreach (var t in history.Trades(prefix, history.Check(reader, prefix))) reopened.Add(t);
        if (!reopened.Finish().SequenceEqual(expected.TakeWhile(h => h.Event.Record <= hit.Event.Record)))
            throw new InvalidDataException("Reopened prefix differs.");
        var start = DateTimeOffset.FromUnixTimeSeconds((long)(hit.Event.EventNanoseconds / HistoryProjection.Minute) * 60);
        var seek = prefix with { StartUtc = start, EndUtc = start.AddMinutes(1) };
        var trades = await reader.GetTradesAsync(seek);
        if (trades.Source.AsOf != hit.Event || trades.Source.Cursor.Origin != first ||
            trades.Rows[^1].VisibleAt != hit.Event || !trades.Rows.SequenceEqual(history.Trades(seek, history.Check(reader, seek))))
            throw new InvalidDataException("Cannot reopen original event.");
        Console.Error.WriteLine($"Reopened {seek.Symbol} {start:O} record {hit.Event.Record}, {trades.Rows.Count} prints.");
        File.WriteAllText("seek.json", JsonSerializer.Serialize(seek));
    }
}
