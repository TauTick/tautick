using System.Globalization;
using System.Text.Json;
using TauTick.Adapters.Databento;
using TauTick.MarketData;

internal static class CandleVerification
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    // The driver identifies the cursor immediately preceding the first trade event.
    public static int Run(string[] args)
    {
        if (args.Length is not (3 or 5) || !DateOnly.TryParseExact(args[2], "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            Console.Error.WriteLine("Usage: candles <MBO file> <symbol> <UTC date> [previousRecord bucketUnixSeconds]");
            return 2;
        }

        try
        {
            using var input = File.OpenRead(args[0]);
            using var session = new MarketDataSession(new DatabentoMboReader(input, args[1]));
            var start = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            object? publication = null;
            if (args.Length == 5)
            {
                long previous = long.Parse(args[3], CultureInfo.InvariantCulture);
                var bucket = DateTimeOffset.FromUnixTimeSeconds(long.Parse(args[4], CultureInfo.InvariantCulture));
                while ((session.LastComplete?.Record ?? 0) < previous && session.Step()) { }
                var before = AtCursor(session, bucket);
                session.Step();
                var after = AtCursor(session, bucket);
                publication = new { before, after };
            }

            session.RunToEnd();
            if (session.Status == DepthStatus.IncompleteEvent)
                throw new InvalidDataException($"Unfinished {session.Symbol} event at EOF record {session.RecordsRead}, "
                    + $"last completed record {session.LastComplete?.Record ?? 0}.");
            var series = session.ReadTimeBars(Interval, start, start.AddDays(1));
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                symbol = series.Symbol, instrumentId = series.InstrumentId, records = session.RecordsRead,
                lastComplete = series.AsOf?.Record ?? 0, publication,
                bars = series.Bars.Select(b => new
                {
                    startUnixTicks = (b.StartUtc - DateTimeOffset.UnixEpoch).Ticks, candle = Values(b)
                })
            }));
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or FormatException or OverflowException)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private static object AtCursor(MarketDataSession session, DateTimeOffset bucket)
    {
        long reached = session.LastComplete?.Record ?? 0;
        var bar = session.ReadTimeBars(Interval, bucket, bucket + Interval, reached).Bars.Single();
        var trade = session.LatestTrade?.Print;
        return new
        {
            cursor = reached,
            latest = trade is null ? null : new { record = trade.Position.Record, price = trade.PriceNanos, size = trade.Quantity },
            candle = Values(bar)
        };
    }

    // DBN fixed prices are billionths. Preserve the session's nullable empty-interval volume.
    private static object Values(TimeBarInterval bar) => new
    {
        open = Nanos(bar.Values?.Open), high = Nanos(bar.Values?.High),
        low = Nanos(bar.Values?.Low), close = Nanos(bar.Values?.Close), volume = bar.Volume
    };

    private static decimal? Nanos(decimal? price) => price * 1_000_000_000m;
}
