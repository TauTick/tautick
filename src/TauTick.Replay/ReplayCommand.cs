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
            output.WriteLine($"{Usage} [--inspect-cursor]");
            output.WriteLine("  --inspect-cursor  Include the 15-second candle and latest trade at each reported cursor.");
            return 0;
        }
        var requested = new SortedSet<long>();
        var prices = new SortedSet<long>();
        string? symbol = null;
        bool inspectCursor = false;
        if (args.Length == 0 || string.IsNullOrWhiteSpace(args[0]))
        {
            error.WriteLine(Usage);
            return 2;
        }
        for (int i = 1; i < args.Length;)
        {
            var option = args[i++];
            if (option == "--inspect-cursor" && !inspectCursor)
            {
                inspectCursor = true;
                continue;
            }
            var value = i < args.Length ? args[i++] : null;
            switch (option)
            {
                case "--symbol" when symbol is null && !string.IsNullOrWhiteSpace(value):
                    symbol = value;
                    break;
                case "--at" when long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture,
                        out long position) && position > 0:
                    requested.Add(position);
                    break;
                case "--price" when value is not null && TryPrice(value, out long nanos):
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
            var reader = new DatabentoMboReader(file, symbol);
            using var session = inspectCursor ? MarketDataSession.ForCursorInspection(reader)
                : new MarketDataSession(reader, retainTradeHistory: false);
            long events = 0;
            long unavailableEvents = 0;
            session.EventCompleted += position =>
            {
                events++;
                if (session.Status != DepthStatus.Available)
                    unavailableEvents++;
                if (requested.Remove(position.Record))
                    WriteReport("event");
            };
            session.RunToEnd();
            WriteReport("end");
            if (requested.Count > 0)
                error.WriteLine($"No complete event for this contract at record(s) {string.Join(", ", requested)}.");
            if (session.Status != DepthStatus.Available)
                error.WriteLine($"Depth at end of file is unavailable ({session.Status}).");
            return requested.Count == 0 && session.Status == DepthStatus.Available ? 0 : 1;

            void WriteReport(string kind)
            {
                var report = new Dictionary<string, object?>
                {
                    ["kind"] = kind,
                    ["symbol"] = session.Symbol,
                    ["instrumentId"] = session.InstrumentId,
                    ["recordsRead"] = session.RecordsRead,
                    ["events"] = events,
                    ["unavailableEvents"] = unavailableEvents,
                    ["lastComplete"] = session.LastComplete,
                    ["depth"] = session.Status.ToString(),
                    ["bestBid"] = Quote(session.BestBid),
                    ["bestAsk"] = Quote(session.BestAsk),
                    ["levels"] = prices.Select(price => new
                    {
                        price = price / PriceScale,
                        bid = session.QuantityAt(OrderSide.Bid, price),
                        ask = session.QuantityAt(OrderSide.Ask, price)
                    })
                };
                if (inspectCursor)
                {
                    report["candle"] = Candle(session.CursorCandle);
                    report["latestTrade"] = Trade(session.LatestTrade);
                }
                output.WriteLine(JsonSerializer.Serialize(report));
            }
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

    private static object? Candle(TimeBarInterval? bar) => bar is null ? null : new
    {
        startUtc = bar.StartUtc,
        endUtc = bar.StartUtc + bar.Interval,
        open = bar.Values?.Open,
        high = bar.Values?.High,
        low = bar.Values?.Low,
        close = bar.Values?.Close,
        volume = bar.Volume,
        coverage = bar.Coverage.ToString(),
        isClosed = bar.IsClosed
    };

    private static object? Trade(PublishedTrade? trade) => trade is null ? null : new
    {
        price = trade.Print.PriceNanos / PriceScale,
        size = trade.Print.Quantity,
        aggressorSide = trade.Print.AggressorSide.ToString(),
        position = trade.Print.Position,
        visibleAt = trade.VisibleAt
    };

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
