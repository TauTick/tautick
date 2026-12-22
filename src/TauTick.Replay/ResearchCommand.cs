using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using DatabentoDotNet.Dbn;
using Microsoft.Data.Sqlite;
using TauTick.Adapters.Databento;
using TauTick.MarketData;
using ZstdSharp;

namespace TauTick.Replay;

internal static class ResearchCommand
{
    private const string Usage = """
        TauTick.Replay research save STORE NAME CACHE SYMBOL START_UTC END_UTC SEGMENT RECORD DESCRIPTION [--cursor JSON] [--year YYYY]
        TauTick.Replay research inspect STORE NAME
        TauTick.Replay research reopen STORE NAME CACHE LOCATION [LOCATION ...]
        SEGMENT is zero-based; -1 selects the last recording. RECORD must close an event.
        LOCATION is a file or a folder of .dbn.zst recordings. Output is JSON lines.
        Supply the full history source.Cursor to bind the inspected recordings. Required for competing sources.
        An explicit year is retained as caller-declared evidence, never inferred from filenames.
        """;
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        using var stop = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs e) { e.Cancel = true; stop.Cancel(); }
        Console.CancelKeyPress += Cancel;
        try
        {
            if (args is ["--help"]) { output.WriteLine(Usage); return 0; }
            if (args.Length < 3) throw new ArgumentException(Usage);
            var store = new ResearchReferenceStore(args[1]);
            void Write(object value) => output.WriteLine(JsonSerializer.Serialize(value, Json));
            LocalMarketData Reader(string cache) => new(cache, p => error.WriteLine($"{p.Stage} {p.Count} {p.Path} {p.Message}"));
            if (args is ["inspect", _, var name]) { Write(store.Read(name)); return 0; }
            if (args is ["save", _, var saveName, var cache, var symbol, var start, var end, var segment, var record, var description, .. var options])
            {
                int? year = null;
                HistoryCursor? cursor = null;
                for (int i = 0; i < options.Length; i += 2)
                {
                    if (i + 1 == options.Length) throw new ArgumentException(Usage);
                    switch (options[i])
                    {
                        case "--year" when year == null:
                            year = int.Parse(options[i + 1], CultureInfo.InvariantCulture);
                            break;
                        case "--cursor" when cursor == null:
                            cursor = HistoryCommand.ParseCursor(options[i + 1]);
                            break;
                        default: throw new ArgumentException(Usage);
                    }
                }
                var reference = await Reader(cache).CaptureResearchAsync(new(symbol, Utc(start), Utc(end), AsOf: cursor),
                    int.Parse(segment, CultureInfo.InvariantCulture), long.Parse(record, CultureInfo.InvariantCulture),
                    description, stop.Token, year);
                store.Save(saveName, reference, stop.Token);
                Write(reference);
                return 0;
            }
            if (args is ["reopen", _, var openName, var openCache, .. var locations] && locations.Length > 0)
            {
                var reference = store.Read(openName);
                var files = locations.SelectMany(p => Directory.Exists(p)
                    ? Directory.EnumerateFiles(p, "*.dbn.zst") : [p]);
                var history = await Reader(openCache).ReopenResearchAsync(reference, files, stop.Token);
                await foreach (var batch in history.StreamTradesAsync(cancellation: stop.Token)) Write(new { trades = batch.Rows });
                foreach (var interval in new[] { TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(1) })
                    await foreach (var batch in history.StreamBarsAsync(interval, cancellation: stop.Token))
                        Write(new { interval, bars = batch.Rows, coverage = batch.Source.Coverage });
                Write(new { reference, cursor = history.LocalCursor });
                return 0;
            }
            throw new ArgumentException(Usage);
        }
        catch (OperationCanceledException) { error.WriteLine("Research request canceled."); return 130; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or FormatException or OverflowException or JsonException or SqliteException
            or NotSupportedException or KeyNotFoundException or DbnException or ZstdException)
        { error.WriteLine(ex.Message); return 1; }
        finally { Console.CancelKeyPress -= Cancel; }
    }

    private static DateTimeOffset Utc(string text) => DateTimeOffset.ParseExact(text,
        ["yyyy-MM-dd'T'HH:mm'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"], CultureInfo.InvariantCulture,
        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
}
