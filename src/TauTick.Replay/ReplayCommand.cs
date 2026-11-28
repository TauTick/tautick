using System.Globalization;
using System.Text.Json;
using DatabentoDotNet.Dbn;
using TauTick.Adapters.Databento;
using TauTick.MarketData;
using ZstdSharp;

namespace TauTick.Replay;

public static class ReplayCommand
{
    private const decimal PriceScale = 1_000_000_000m;
    private const string Usage = "Usage: TauTick.Replay <file.dbn.zst> [--symbol RAW] [--at RECORD]... [--price PRICE]...";

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args is ["--help"])
        {
            output.WriteLine(Usage);
            return 0;
        }
        var requested = new SortedSet<long>();
        var prices = new SortedSet<long>();
        string? symbol = null;
        if (args.Length == 0 || args.Length % 2 != 1 || string.IsNullOrWhiteSpace(args[0]))
        {
            error.WriteLine(Usage);
            return 2;
        }
        for (int i = 1; i < args.Length; i += 2)
        {
            var value = args[i + 1];
            switch (args[i])
            {
                case "--symbol" when symbol is null && !string.IsNullOrWhiteSpace(value):
                    symbol = value;
                    break;
                case "--at" when long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture,
                        out long position) && position > 0:
                    requested.Add(position);
                    break;
                case "--price" when TryPrice(value, out long nanos):
                    prices.Add(nanos);
                    break;
                default:
                    error.WriteLine(Usage);
                    return 2;
            }
        }

        try
        {
            using var file = File.OpenRead(args[0]);
            using var reader = new DatabentoMboReader(file, symbol);
            var book = new RestingOrderBook(reader.InstrumentId);
            long events = 0;
            long unavailableEvents = 0;
            while (reader.TryRead(out var update))
            {
                if (!book.Apply(update))
                    continue;
                events++;
                if (book.Status != DepthStatus.Available)
                    unavailableEvents++;
                if (requested.Remove(update.Position.Record))
                    WriteBook("event");
            }
            WriteBook("end");
            if (requested.Count > 0)
                error.WriteLine($"No complete event for this contract at record(s) {string.Join(", ", requested)}.");
            if (book.Status != DepthStatus.Available)
                error.WriteLine($"Depth at end of file is unavailable ({book.Status}).");
            return requested.Count == 0 && book.Status == DepthStatus.Available ? 0 : 1;

            void WriteBook(string kind) => output.WriteLine(JsonSerializer.Serialize(new
            {
                kind,
                symbol = reader.Symbol,
                instrumentId = reader.InstrumentId,
                recordsRead = reader.RecordsRead,
                events,
                unavailableEvents,
                lastComplete = book.LastComplete,
                depth = book.Status.ToString(),
                bestBid = Quote(book.BestBid),
                bestAsk = Quote(book.BestAsk),
                levels = prices.Select(price => new
                {
                    price = price / PriceScale,
                    bid = book.QuantityAt(OrderSide.Bid, price),
                    ask = book.QuantityAt(OrderSide.Ask, price)
                })
            }));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or DbnException or ZstdException)
        {
            error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static object? Quote(BookLevel? level) => level is { } best
        ? new { price = best.PriceNanos / PriceScale, quantity = best.Quantity }
        : null;

    private static bool TryPrice(string value, out long nanos)
    {
        nanos = 0;
        int point = value.IndexOf('.');
        if (point >= 0 && value.Length - point - 1 > 9)
            return false;
        if (!decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var price)
            || price < long.MinValue / PriceScale || price > long.MaxValue / PriceScale)
            return false;
        nanos = (long)(price * PriceScale);
        return true;
    }
}
