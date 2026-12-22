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
        TauTick.Replay history register CACHE FILE_OR_FOLDER
        TauTick.Replay history list CACHE [SYMBOL]
        TauTick.Replay history bars CACHE SYMBOL START_UTC END_UTC [--seconds 15 | --minutes N] [options]
        TauTick.Replay history trades CACHE SYMBOL START_UTC END_UTC [options]
        Options: --cursor JSON | --at RECORD [--recording PATH SHA256 [--first-day YYYY-MM-DD]] | --through YYYY-MM-DD
                 --batch COUNT --source PATH --check --summary --repeat COUNT
        Use ISO 8601 UTC times ending in Z. Minute widths: 1 (default), 5, 15, 30, 60, 240.
        """;
    private static readonly JsonSerializerOptions Json = new()
    {
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter() }
    };

    internal static HistoryCursor ParseCursor(string json)
    {
        var saved = JsonSerializer.Deserialize<HistoryCursor>(json, Json);
        if (saved?.Origin == null || string.IsNullOrEmpty(saved.SelectionRevision)
            || saved.FirstDay == null || string.IsNullOrWhiteSpace(saved.Origin.Path))
            throw new ArgumentException("Expected a complete source.Cursor object.");
        return saved;
    }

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
                var files = File.Exists(folder) ? [library.RegisterFile(folder, stop.Token)] : library.RegisterFolder(folder, stop.Token);
                output.WriteLine(JsonSerializer.Serialize(new { files, fullMs = timer.Elapsed.TotalMilliseconds }, Json));
                return 0;
            }
            if (args is ["list", _] or ["list", _, _])
            {
                output.WriteLine(JsonSerializer.Serialize(library.Discover(args.Length == 3 ? args[2] : null, stop.Token), Json));
                return 0;
            }
            if (args is not ["bars" or "trades", _, var symbol, var start, var end, ..])
                throw new ArgumentException(Usage);
            TimeSpan? interval = null;
            int size = 1024, repeat = 1;
            HistoryOrigin? origin = null;
            HistoryCursor? saved = null;
            DateOnly? firstDay = null, through = null;
            long? at = null;
            string? path = null;
            bool check = false, summary = false;
            for (int i = 5; i < args.Length; i++)
            {
                string Value() => ++i < args.Length ? args[i] : throw new ArgumentException(Usage);
                switch (args[i])
                {
                    case "--minutes" when args[0] == "bars" && interval == null:
                        interval = TimeSpan.FromMinutes(int.Parse(Value(), CultureInfo.InvariantCulture));
                        break;
                    case "--seconds" when args[0] == "bars" && interval == null:
                        if (Value() != "15")
                            throw new ArgumentException(Usage);
                        interval = TimeSpan.FromSeconds(15);
                        break;
                    case "--at": at = long.Parse(Value(), CultureInfo.InvariantCulture); break;
                    case "--batch": size = int.Parse(Value(), CultureInfo.InvariantCulture); break;
                    case "--recording": origin = new(Value(), Value()); break;
                    case "--cursor": saved = ParseCursor(Value()); break;
                    case "--first-day": firstDay = DateOnly.ParseExact(Value(), "yyyy-MM-dd", CultureInfo.InvariantCulture); break;
                    case "--through": through = DateOnly.ParseExact(Value(), "yyyy-MM-dd", CultureInfo.InvariantCulture); break;
                    case "--repeat": repeat = int.Parse(Value(), CultureInfo.InvariantCulture); break;
                    case "--source": path = Value(); break;
                    case "--check": check = true; break;
                    case "--summary": summary = true; break;
                    default: throw new ArgumentException(Usage);
                }
            }
            if (repeat < 1 || origin != null && at == null || firstDay != null && origin == null
                || saved != null && at != null)
                throw new ArgumentException(Usage);
            var request = new HistoryRequest(symbol, Utc(start), Utc(end), origin == null ? at : null, check, path,
                origin == null ? saved : new(origin, at!.Value, firstDay), through);
            for (int run = 0; run < repeat; run++)
            {
                if (run > 0)
                    timer.Restart();
                preparedMs = null;
                if (args[0] == "bars")
                    await Write(library.StreamBarsAsync(request, interval ?? TimeSpan.FromMinutes(1), size, stop.Token));
                else
                    await Write(library.StreamTradesAsync(request, size, stop.Token));
            }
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
                    source, count, preparedMs, firstMs, fullMs = timer.Elapsed.TotalMilliseconds,
                    peakBytes = Process.GetCurrentProcess().PeakWorkingSet64
                }, Json));
            }
        }
        catch (OperationCanceledException)
        {
            error.WriteLine("History request canceled.");
            return 130;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or FormatException or OverflowException or JsonException or DbnException or ZstdException or SqliteException)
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
