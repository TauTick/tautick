using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using DatabentoDotNet.Dbn;
using Microsoft.Data.Sqlite;
using TauTick.Adapters.Databento;
using TauTick.MarketData;
using ZstdSharp;

namespace TauTick.Replay;

internal static class HistoryCommand
{
    private const string Usage = """
        TauTick.Replay history register CACHE FOLDER
        TauTick.Replay history bars CACHE SYMBOL START_UTC END_UTC [--minutes N] [options]
        TauTick.Replay history trades CACHE SYMBOL START_UTC END_UTC [options]
        Options: --at RECORD --batch COUNT --source PATH --check --summary
        Use ISO 8601 UTC times ending in Z. Minute widths: 1 (default), 5, 15, 30, 60, 240.
        """;
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        if (args is ["--help"])
        {
            output.WriteLine(Usage);
            return 0;
        }
        using var stop = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            stop.Cancel();
        }
        Console.CancelKeyPress += Cancel;
        try
        {
            if (args.Length < 2)
                throw new ArgumentException(Usage);
            var timer = Stopwatch.StartNew();
            double? preparedMs = null;
            var library = new LocalMarketData(args[1], p =>
            {
                if (p.Stage == "prepared")
                    preparedMs = timer.Elapsed.TotalMilliseconds;
                error.WriteLine($"{p.Stage} {p.Count} {p.Path} {p.Message}");
            });
            if (args is ["register", _, var folder])
            {
                var files = library.RegisterFolder(folder, stop.Token);
                output.WriteLine(JsonSerializer.Serialize(new { files, fullMs = timer.Elapsed.TotalMilliseconds }, Json));
                return 0;
            }
            if (args is not ["bars" or "trades", _, var symbol, var start, var end, ..])
                throw new ArgumentException(Usage);
            int minutes = 1, size = 1024;
            long? at = null;
            string? path = null;
            bool check = false, summary = false;
            for (int i = 5; i < args.Length; i++)
            {
                string Value() => ++i < args.Length ? args[i] : throw new ArgumentException(Usage);
                switch (args[i])
                {
                    case "--minutes" when args[0] == "bars": minutes = int.Parse(Value(), CultureInfo.InvariantCulture); break;
                    case "--at": at = long.Parse(Value(), CultureInfo.InvariantCulture); break;
                    case "--batch": size = int.Parse(Value(), CultureInfo.InvariantCulture); break;
                    case "--source": path = Value(); break;
                    case "--check": check = true; break;
                    case "--summary": summary = true; break;
                    default: throw new ArgumentException(Usage);
                }
            }
            var request = new HistoryRequest(symbol, Utc(start), Utc(end), at, check, path);
            if (args[0] == "bars")
                await Write(library.StreamBarsAsync(request, TimeSpan.FromMinutes(minutes), size, stop.Token));
            else
                await Write(library.StreamTradesAsync(request, size, stop.Token));
            return 0;

            async Task Write<T>(IAsyncEnumerable<HistoryBatch<T>> batches)
            {
                double? firstMs = null;
                long count = 0;
                HistorySource? source = null;
                await foreach (var batch in batches)
                {
                    firstMs ??= timer.Elapsed.TotalMilliseconds;
                    source = batch.Source;
                    count += batch.Rows.Count;
                    if (!summary)
                        output.WriteLine(JsonSerializer.Serialize(new { rows = batch.Rows }, Json));
                }
                output.WriteLine(JsonSerializer.Serialize(new
                {
                    source, count, preparedMs, firstMs, fullMs = timer.Elapsed.TotalMilliseconds
                }, Json));
            }
        }
        catch (OperationCanceledException)
        {
            error.WriteLine("History request canceled.");
            return 130;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or FormatException or OverflowException or DbnException or ZstdException or SqliteException)
        {
            error.WriteLine(ex.Message);
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= Cancel;
        }
    }

    private static DateTimeOffset Utc(string text) => DateTimeOffset.ParseExact(text,
        ["yyyy-MM-dd'T'HH:mm'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"],
        CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
}
