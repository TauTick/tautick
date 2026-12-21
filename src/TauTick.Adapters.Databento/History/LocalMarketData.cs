using System.Runtime.CompilerServices;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento;

/// <summary>Explicit, single-recording history loads. Each request owns its connection and file readers.</summary>
public sealed class LocalMarketData(string directory, Action<HistoryProgress>? progress = null) : IHistoryReader
{
    private readonly string root = Path.GetFullPath(directory);

    public IReadOnlyList<RecordingHeader> RegisterFolder(string folder, CancellationToken cancellation = default)
    {
        using var catalog = new HistoryCatalog(root);
        var results = new List<RecordingHeader>();
        foreach (var path in Directory.EnumerateFiles(Path.GetFullPath(folder), "*.dbn.zst"))
        {
            cancellation.ThrowIfCancellationRequested();
            using var file = File.OpenRead(path);
            var header = ReadHeader(path, file);
            catalog.Register(header);
            results.Add(header);
            progress?.Invoke(new("register", path, file.Position));
        }
        return results.AsReadOnly();
    }

    internal static RecordingHeader ReadHeader(string path, Stream input)
    {
        var (contracts, start, end) = DatabentoMboReader.ReadHeader(input);
        return new(path, contracts, start, end);
    }

    public Task<HistoryBatch<PublishedTrade>> GetTradesAsync(HistoryRequest request, CancellationToken cancellation = default)
        => Collect(StreamTradesAsync(request, cancellation: cancellation));

    public Task<HistoryBatch<TimeBarInterval>> GetBarsAsync(HistoryRequest request, TimeSpan interval,
        CancellationToken cancellation = default) => Collect(StreamBarsAsync(request, interval, cancellation: cancellation));

    public async IAsyncEnumerable<HistoryBatch<PublishedTrade>> StreamTradesAsync(HistoryRequest request,
        int batchSize = 1024, [EnumeratorCancellation] CancellationToken cancellation = default)
    {
        var load = new HistoryLoad(root, request, progress, cancellation);
        var batches = load.Read<PublishedTrade>(null, batchSize, (file, clock, source, from, to) =>
            HistoryProjection.Trades(file.Rows(from, to, r => IndexedHistoryFile.Trade(r, source.InstrumentId),
                load.Block, cancellation), clock, from, to));
        await foreach (var batch in Stream(batches, cancellation).ConfigureAwait(false))
            yield return batch;
    }

    public async IAsyncEnumerable<HistoryBatch<TimeBarInterval>> StreamBarsAsync(HistoryRequest request,
        TimeSpan interval, int batchSize = 1024, [EnumeratorCancellation] CancellationToken cancellation = default)
    {
        var load = new HistoryLoad(root, request, progress, cancellation);
        var batches = load.Read<TimeBarInterval>(interval, batchSize, (file, clock, source, from, to) =>
            HistoryProjection.Bars(file.Rows(from, to, IndexedHistoryFile.Minute, load.Block, cancellation),
                clock, source.Coverage, from, to, interval));
        await foreach (var batch in Stream(batches, cancellation).ConfigureAwait(false))
            yield return batch;
    }

    private static async IAsyncEnumerable<HistoryBatch<T>> Stream<T>(IEnumerable<HistoryBatch<T>> batches,
        [EnumeratorCancellation] CancellationToken cancellation)
    {
        using var iterator = batches.GetEnumerator();
        while (await Task.Run(iterator.MoveNext, cancellation).ConfigureAwait(false))
            yield return iterator.Current;
    }

    private static async Task<HistoryBatch<T>> Collect<T>(IAsyncEnumerable<HistoryBatch<T>> stream)
    {
        var rows = new List<T>();
        HistorySource? source = null;
        await foreach (var batch in stream.ConfigureAwait(false))
        {
            source = batch.Source;
            rows.AddRange(batch.Rows);
        }
        return new(source!, rows.AsReadOnly());
    }
}
