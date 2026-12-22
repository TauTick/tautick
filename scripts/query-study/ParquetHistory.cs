using System.Text.Json;
using Apache.Arrow;
using TauTick.Adapters.Databento;
using TauTick.MarketData;

// Only two final bar snapshots. Prints carry the closing record for arbitrary earlier seeks.
// Ordinals are positions in the manifest, never filenames or exchange-time ranks.
sealed record Segment(HistoryOrigin Origin, long Min, long Max);
sealed record Attribution(long From, BarContributors Contributors);
sealed record Projection(int Seconds, Dictionary<long, HistoryOrigin> Corrections, Attribution[] Sources);
sealed record ParquetHistory(HistoryRequest Range, uint Instrument, Segment[] Parts, Projection[] Bars)
{
    const string Manifest = "history.json";

    public static ParquetHistory Read()
    {
        var history = JsonSerializer.Deserialize<ParquetHistory>(File.ReadAllText(Manifest))!;
        if (history.Bars.Any(b => b.Sources == null))
            throw new InvalidDataException("This study export lacks candle source indexes. Export again in fresh scratch.");
        return history;
    }

    public static async Task Export(LocalMarketData reader, HistoryRequest range, Probe probe)
    {
        if (File.Exists(Manifest)) throw new IOException("Use fresh scratch for each export.");
        var result = new List<Projection>();
        var source = (await reader.GetBarsAsync(range, TimeSpan.FromMinutes(1))).Source;
        range = range with { AsOf = source.Cursor };
        foreach (int width in new[] { 60, 15 })
        {
            var bars = await reader.GetBarsAsync(range, TimeSpan.FromSeconds(width));
            var values = bars.Rows.Select(Candle.From).ToArray();
            Layout<Candle>.Write("pq", $"bars-{width}.parquet", values);
            // Consecutive priced bars normally come from the same recording.
            // Keep just the changes in the study manifest, including mixed bars.
            var sources = new List<Attribution>();
            foreach (var bar in bars.Rows)
                if (bar.Contributors is { } contributors && !contributors.Equals(sources.LastOrDefault()?.Contributors))
                    sources.Add(new(Inputs.Ns(bar.StartUtc), contributors));
            result.Add(new(width, bars.Rows.Where(b => b.CorrectionOrigin != null)
                .ToDictionary(b => Inputs.Ns(b.StartUtc), b => b.CorrectionOrigin!), sources.ToArray()));
        }

        var parts = new List<Segment>();
        var ticks = new List<Tick>();
        void Flush(HistoryOrigin origin)
        {
            if (ticks.Count == 0) throw new InvalidDataException("This export requires prints in every segment.");
            Layout<Tick>.Write("pq", $"ticks-{parts.Count}.parquet", ticks.ToArray());
            parts.Add(new(origin, ticks.Min(t => t.Time), ticks.Max(t => t.Time)));
            probe.Batch(ticks.Count);
            ticks.Clear();
        }
        await foreach (var batch in reader.StreamTradesAsync(range, 16384))
        {
            foreach (var trade in batch.Rows)
            {
                var origin = trade.Origin ?? source.Cursor.Origin;
                if (origin != source.Segments[parts.Count].Origin)
                    Flush(source.Segments[parts.Count].Origin);
                if (origin != source.Segments[parts.Count].Origin) throw new InvalidDataException("Unexpected source order.");
                ticks.Add(Tick.From(trade.Print, trade.VisibleAt));
            }
        }
        Flush(source.Segments[parts.Count].Origin);
        if (parts.Count != source.Segments.Count) throw new InvalidDataException("Incomplete export.");
        var history = new ParquetHistory(range, source.InstrumentId, parts.ToArray(), result.ToArray());
        File.WriteAllText(Manifest, JsonSerializer.Serialize(history));
    }

    // Public reader as a catalog and clock gate. Request an empty 100 ns slice beyond the
    // corpus. FirstDay and the cursor still select and validate the entire relevant prefix.
    public HistorySource Check(LocalMarketData reader, HistoryRequest request)
    {
        var empty = Range.EndUtc.AddDays(1);
        var source = reader.GetTradesAsync(new(request.Symbol, empty, empty.AddTicks(1), AsOf: request.AsOf))
            .GetAwaiter().GetResult().Source;
        if (source.InstrumentId != Instrument || source.Symbol != Range.Symbol || !source.CacheHit ||
            source.OriginalBytesRead != 0 || source.Warning != null ||
            !source.Segments.Select(s => s.Origin).SequenceEqual(Parts.Take(source.Segments.Count).Select(p => p.Origin))
            || request.StartUtc < Range.StartUtc || request.EndUtc > Range.EndUtc)
            throw new InvalidDataException("Unverified or incompatible selection.");
        return source;
    }

    public IEnumerable<PublishedTrade> Trades(HistoryRequest request, HistorySource source)
    {
        long from = Inputs.Ns(request.StartUtc), to = Inputs.Ns(request.EndUtc);
        for (int i = 0; i < source.Segments.Count; i++)
        {
            if (Parts[i].Min >= to || Parts[i].Max < from) continue;
            long limit = source.Segments[i].AsOf?.Record ?? 0;
            foreach (var t in Query<Tick>($"ticks-{i}", from, to, limit))
            {
                var position = new ReplayPosition(t.Record, (ulong)t.Time, (ulong)t.Received, t.Sequence,
                    (t.Quality & 4) != 0, (t.Quality & 1) != 0);
                var visible = new ReplayPosition(t.Published, (ulong)t.EndTime, (ulong)t.EndReceived,
                    t.EndSequence, (t.Quality & 8) != 0, (t.Quality & 2) != 0);
                yield return new(new(Instrument, position, t.Price, t.Size, (OrderSide)t.Side), visible)
                    { Origin = source.Segments.Count == 1 ? null : Parts[i].Origin };
            }
        }
    }

    public IEnumerable<TimeBarInterval> Candles(HistoryRequest request, HistorySource source, int width)
    {
        if (source.Cursor != Range.AsOf) throw new NotSupportedException("Final projection at an earlier cursor.");
        var interval = TimeSpan.FromSeconds(width);
        var (from, to) = HistoryProjection.Range(request, interval);
        var projection = Bars.Single(b => b.Seconds == width);
        int attribution = -1;
        foreach (var b in Query<Candle>($"bars-{width}", (long)from, (long)to))
        {
            while (attribution + 1 < projection.Sources.Length && projection.Sources[attribution + 1].From <= b.Time)
                attribution++;
            var utc = DateTimeOffset.UnixEpoch.AddTicks(b.Time / 100);
            const decimal scale = 1_000_000_000m;
            Bar? values = (b.State & 8) == 0 ? null : new(utc, interval, b.Open / scale, b.High / scale,
                b.Low / scale, b.Close / scale, b.Volume);
            yield return new(utc, interval, values, (TradeCoverageStatus)(b.State & 3), (b.State & 4) != 0,
                b.Correction == 0 ? null : b.Correction)
            {
                CorrectionOrigin = projection.Corrections.GetValueOrDefault(b.Time),
                Contributors = values == null || attribution < 0 ? null : projection.Sources[attribution].Contributors
            };
        }
    }

    static IEnumerable<T> Query<T>(string file, long from, long to, long? record = null) where T : unmanaged, IRow<T>
    {
        string filter = record.HasValue ? $" AND v4 <= {record} ORDER BY v1" : " ORDER BY v0";
        using var cmd = Study.Command($"SELECT * FROM read_parquet('{file}.parquet') WHERE v0 >= {from} AND v0 < {to}" + filter);
        using var stream = cmd.ExecuteArrowStream();
        var columns = new Int64Array[T.Fields];
        var values = new long[T.Fields];
        while (stream.ReadNextRecordBatchAsync().GetAwaiter().GetResult() is { } batch)
        {
            using (batch)
            {
                for (int k = 0; k < columns.Length; k++) columns[k] = (Int64Array)batch.Column(k);
                for (int j = 0; j < batch.Length; j++)
                {
                    for (int k = 0; k < columns.Length; k++) values[k] = columns[k].Values[j];
                    yield return T.Join(values);
                }
            }
        }
    }
}
