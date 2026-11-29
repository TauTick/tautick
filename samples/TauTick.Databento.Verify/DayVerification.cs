using System.Globalization;
using System.Text.Json;
using TauTick.Adapters.Databento;
using TauTick.MarketData;

internal static class DayVerification
{
    public static async Task Run(string path, string symbol, string cache, string laterStart, string depthPrice)
    {
        using var stream = File.OpenRead(path);
        var (day, hit) = await new RecordedDayCache(cache).OpenAsync(stream, symbol, default);
        var start = day.StartUtc + TimeOnly.ParseExact(laterStart, "HH:mm:ss", CultureInfo.InvariantCulture).ToTimeSpan();
        long price = checked((long)(decimal.Parse(depthPrice, CultureInfo.InvariantCulture) * 1_000_000_000m));
        var selected = day.Select(start);
        using var replaySession = OpenSession();
        var replay = new IntervalReplay(replaySession, selected, default);
        var before = Observe(replaySession);
        while (!replay.Ended) replay.Step();
        var after = Observe(replaySession);

        // Independently run from the opening book through the first event reaching each
        // exchange-time edge. Keep the immediately preceding completed position.
        using var baseline = OpenSession();
        long previous = 0;
        long? beforeRecord = null, throughRecord = null;
        PublishedTrade? signal = null;
        Observation? baselineBefore = null, baselineAfter = null;
        void CaptureBoundary()
        {
            if (previous == selected.BeforeRecord) baselineBefore = Observe(baseline);
            if (previous == selected.ThroughRecord) baselineAfter = Observe(baseline);
        }
        CaptureBoundary();
        baseline.TradePublished += trade =>
        {
            if (signal is null && trade.VisibleAt.Record <= selected.ThroughRecord && selected.Contains(trade.Print)
                && trade.Print.Quantity >= 3) signal = trade;
        };
        ulong from = checked((ulong)(start - DateTimeOffset.UnixEpoch).Ticks * 100);
        ulong to = from + 15_000_000_000;
        while (baseline.Step())
        {
            if (baseline.ExchangeWatermark >= from) beforeRecord ??= previous;
            if (baseline.ExchangeWatermark >= to) { throughRecord = previous; break; }
            previous = baseline.LastComplete!.Value.Record;
            CaptureBoundary();
        }
        if ((beforeRecord ?? previous) != selected.BeforeRecord || (throughRecord ?? previous) != selected.ThroughRecord ||
            before != baselineBefore || after != baselineAfter || signal != replay.Signal)
            throw new InvalidDataException($"Uninterrupted replay differs at {start:O}.");

        if (day.Revision == "83fbaa55f35cba1290552b413c68b7bd1569a20909d4e2f2d0a93646f2e27b79" && symbol == "ESZ6")
        {
            using var openingSession = OpenSession();
            var opening = new IntervalReplay(openingSession, day.Select(day.StartUtc), default);
            while ((openingSession.LastComplete?.Record ?? 0) < 9415 && !opening.Ended) opening.Step();
            if (openingSession.LastComplete?.Record != 9415 || openingSession.LatestTrade is not null ||
                opening.Signal is not null || opening.Candle.Values is not null)
                throw new InvalidDataException("Unexpected opening state at 9,415.");
            opening.Step();
            if (openingSession.LastComplete?.Record != 9422 || opening.Signal is not
                { Print: { Position.Record: 9416, PriceNanos: 7_760_750_000_000, Quantity: 3 }, VisibleAt.Record: 9422 }
                || openingSession.LatestTrade != opening.Signal ||
                opening.Candle.Values != new Bar(day.StartUtc, RecordedDay.Width, 7760.75m, 7760.75m, 7760.75m, 7760.75m, 3))
                throw new InvalidDataException("Unexpected first published trade at 9,422.");
        }
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            hit, day.Revision, day.Symbol, day.InstrumentId, selected, before, after, replay.Signal,
            bars = day.Bars.Select(bar => new
            {
                ticks = (bar.StartUtc - DateTimeOffset.UnixEpoch).Ticks,
                coverage = bar.Coverage.ToString(),
                open = Wire(bar.Values?.Open), high = Wire(bar.Values?.High), low = Wire(bar.Values?.Low),
                close = Wire(bar.Values?.Close), volume = bar.Volume
            })
        }));

        MarketDataSession OpenSession()
        {
            stream.Position = 0;
            return MarketDataSession.ForCursorInspection(new DatabentoMboReader(stream, symbol));
        }

        Observation Observe(MarketDataSession session) => new(session.LastComplete, session.Status,
            session.BestBid, session.BestAsk, session.QuantityAt(OrderSide.Bid, price), session.QuantityAt(OrderSide.Ask, price),
            session.LatestTrade, session.ReadCursorBar(start));
    }

    private static decimal? Wire(decimal? value) => value * 1_000_000_000m;
    private sealed record Observation(ReplayPosition? Cursor, DepthStatus Depth, BookLevel? Bid, BookLevel? Ask,
        long? BidAtPrice, long? AskAtPrice, PublishedTrade? Latest, TimeBarInterval Candle);
}
