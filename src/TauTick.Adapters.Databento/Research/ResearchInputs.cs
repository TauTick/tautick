using System.Security.Cryptography;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento;

public sealed partial class LocalMarketData
{
    // A chart instant has no publication record. Bind its complete selection, without
    // pretending the last visible event happened at the selected instant.
    public async Task<ResearchDataset> CaptureDatasetAsync(HistoryRequest request, int? year, CancellationToken stop,
        ResearchDataset? previous = null)
    {
        if (request.AsOf?.Selection == null) throw new ArgumentException("Expected a verified history selection.");
        var (_, dataset) = await ReadDataset(request with { CheckIntegrity = true }, previous, year, stop);
        return dataset;
    }

    public async Task<HistorySource> ReopenDatasetAsync(ResearchDataset dataset, IEnumerable<string> paths,
        long? throughRecord, CancellationToken stop)
    {
        var id = dataset.ComputeId();
        var inputs = await VerifyInputs(dataset, paths, stop, bindPaths: true);
        var (reader, request) = throughRecord is { } limit ? Bind(dataset, inputs, inputs.Length - 1, limit) :
            (new LocalMarketData(root, progress) { pinnedRecordings = inputs },
                new HistoryRequest(dataset.Symbol, dataset.StartUtc, dataset.EndUtc));
        var (source, rebuilt) = await reader.ReadDataset(request, dataset, dataset.DeclaredContractYear, stop);
        if (rebuilt.ComputeId() != id) throw new InvalidDataException("Recordings do not reproduce the saved dataset.");
        return source;
    }
}

public static class ResearchInputs
{
    /// <summary>Warm from the beginning of the continuous recording run. Never join across an
    /// unknown tail. Compare the digest of the bytes actually fed to the decoder.</summary>
    public static IEnumerable<RecordingUpdate> Read(HistorySource source, DateTimeOffset? start, DateTimeOffset end,
        CancellationToken stop)
    {
        var files = source.Segments;
        bool Continuous(int i) => i > 0 && files[i - 1].DeclaredEnd == files[i].DeclaredStart;
        int first = 0;
        if (start is { } warmup)
            while (first + 1 < files.Count && Day(first + 1) <= HistoryProjection.Nanos(warmup)) first++;
        while (Continuous(first)) first--;
        // Headers describe receive bounds. An exchange event can precede the declared start.
        ulong Day(int i) => files[i].DeclaredStart / HistoryProjection.Day * HistoryProjection.Day;
        for (int i = first; i < files.Count && Day(i) < HistoryProjection.Nanos(end); i++)
        {
            var origin = files[i].Origin;
            using var snapshot = Snapshot(origin, stop);
            foreach (var update in DatabentoMboReader.ReadForReplay(snapshot, source.Symbol, source.InstrumentId, stop))
            {
                if (source.IsCursorLimited && i == files.Count - 1 && update.Position.Record > source.Cursor.Record)
                    yield break;
                yield return new(i, update, Continuous(i));
            }
        }
    }

    private static FileStream Snapshot(HistoryOrigin origin, CancellationToken stop)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Share = FileShare.None, Access = FileAccess.ReadWrite,
            Options = FileOptions.DeleteOnClose | FileOptions.SequentialScan
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var copy = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), options);
        try
        {
            using var file = File.OpenRead(origin.Path);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[128 * 1024];
            int n;
            while ((n = file.Read(buffer)) > 0)
            {
                stop.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, n);
                copy.Write(buffer, 0, n);
            }
            if (Convert.ToHexString(hash.GetHashAndReset()) != origin.Revision)
                throw new InvalidDataException($"Recording changed: {origin.Path} (expected {origin.Revision}).");
            copy.Position = 0;
            return copy;
        }
        catch { copy.Dispose(); throw; }
    }

    public static async Task<(string Revision, IReadOnlyList<BarDataset> Contracts)> CandlesAsync(
        string path, CancellationToken stop)
    {
        await using var file = File.OpenRead(path);
        string revision = Convert.ToHexString(await SHA256.HashDataAsync(file, stop));
        file.Position = 0;
        var contracts = await new DatabentoMinuteCsvReader().ReadContractsAsync(file, Path.GetFileName(path), stop);
        file.Position = 0;
        if (Convert.ToHexString(await SHA256.HashDataAsync(file, stop)) != revision)
            throw new InvalidDataException("CSV changed during load.");
        return (revision, contracts);
    }
}
