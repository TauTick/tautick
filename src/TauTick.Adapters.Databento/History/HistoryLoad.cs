using System.Security.Cryptography;
using DatabentoDotNet.Dbn;
using TauTick.MarketData;
using ZstdSharp;

namespace TauTick.Adapters.Databento;

public sealed record HistoryProgress(string Stage, string Path, long Count, string? Message = null);

/// <summary>One request holds one revision and clock across all batches, including a repair.</summary>
internal sealed class HistoryLoad(string root, HistoryRequest request, Action<HistoryProgress>? progress,
    CancellationToken cancellation)
{
    private long bytes;
    private bool offline;
    private bool repaired;
    private string? warning;
    private string path = "";
    private Verification verified = null!;
    private FileKey clockKey = null!;
    private FileKey dataKey = null!;

    public IEnumerable<HistoryBatch<T>> Read<T>(TimeSpan? interval, int size,
        Func<IndexedHistoryFile, HistoryClock, HistorySource, ulong, ulong, IEnumerable<T>> project)
    {
        if (size is < 1 or > 65_536)
            throw new ArgumentOutOfRangeException(nameof(size));
        var (from, to) = HistoryProjection.Range(request, interval);
        using var catalog = new HistoryCatalog(root);
        var recording = catalog.Select(request);
        path = recording.Header.Path;
        var header = Resolve(catalog, recording);
        var contracts = header.Contracts.Where(c => c.Symbol == request.Symbol).ToArray();
        if (contracts.Length != 1 || header.DeclaredStart / HistoryProjection.Day != from / HistoryProjection.Day)
            throw new InvalidDataException($"Recording {path} no longer uniquely maps this contract and UTC day. Register again.");
        clockKey = new(verified.Revision, request.Symbol, contracts[0].Id, "clock");
        dataKey = clockKey with { Series = interval == null ? "trades" : "m1" };
        bool needClock = catalog.Find(clockKey) == null, needData = catalog.Find(dataKey) == null;
        if (needClock || needData)
            Prepare(catalog, needClock, needData);

        FileKey reading = clockKey;
        IEnumerable<HistoryBatch<T>> Batches(int alreadyDelivered)
        {
            reading = clockKey;
            var clockEntry = catalog.Find(clockKey)!;
            HistoryClock clock;
            using (var file = Open(clockKey, clockEntry))
                clock = file.At(request.AsOfRecord);
            var coverage = HistoryProjection.VisibleCoverage(clockEntry.Coverage, clock, from, to);
            reading = dataKey;
            using var data = Open(dataKey, catalog.Find(dataKey)!);
            var source = new HistorySource(path, request.Symbol, dataKey.Instrument, verified.Revision,
                verified.VerifiedUtc, clock.Position.Record == 0 ? null : clock.Position, coverage,
                !needData && !needClock && !repaired, bytes, warning);
            bool any = false;
            foreach (var batch in project(data, clock, source, from, to).Chunk(size).Skip(alreadyDelivered))
            {
                cancellation.ThrowIfCancellationRequested();
                any = true;
                yield return new(source, Array.AsReadOnly(batch));
            }
            // A repaired overlapping block may have no further matching rows.
            // Deliver the final diagnostics even when all rows preceded the repair.
            if (!any)
                yield return new(source, Array.Empty<T>());
        }

        // A later block can fail after earlier batches have already been delivered.
        // Restart only on the identical revision, suppressing the delivered prefix.
        int delivered = 0;
        while (true)
        {
            using var iterator = Batches(delivered).GetEnumerator();
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                bool more;
                try
                {
                    more = iterator.MoveNext();
                }
                catch (HistoryCacheException ex)
                {
                    Repair(catalog, reading, ex);
                    break;
                }
                if (!more)
                    yield break;
                delivered++;
                yield return iterator.Current;
            }
        }
    }

    private IndexedHistoryFile Open(FileKey key, Entry entry)
    {
        if (entry.Damaged)
            throw new HistoryCacheException("Entry failed validation.");
        Report($"open-{key.Series}", 0);
        var file = new IndexedHistoryFile(Path.Combine(root, key.Name), key, entry.Digest);
        try
        {
            if (request.CheckIntegrity)
                file.Validate(cancellation, n => Report($"check-{key.Series}", n));
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public void Block(int count)
    {
        if (count == 1 || count % 128 == 0)
            Report($"read-{dataKey.Series}", count);
    }

    private void Repair(HistoryCatalog catalog, FileKey key, HistoryCacheException error)
    {
        if (!error.Missing)
            catalog.Quarantine(key);
        string condition = error.Missing ? "Missing" : "Damaged";
        string reason = $"{condition} {key.Series} cache for {key.Symbol} on {request.StartUtc:yyyy-MM-dd} ({path}): {error.Message}";
        if (repaired)
            throw new InvalidDataException($"{reason} Already attempted repair.", error);
        repaired = true;
        Report("repair", 0, reason);
        try
        {
            Prepare(catalog, key == clockKey, key == dataKey);
            Warn($"{reason} Repaired from revision {verified.Revision}.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidDataException($"{reason} Repair failed: {ex.Message}", ex);
        }
    }

    private RecordingHeader Resolve(HistoryCatalog catalog, Recording recording)
    {
        var old = recording.Verification;
        SourceStamp stamp;
        string? digest = null;
        RecordingHeader header;
        try
        {
            stamp = SourceStamp.Read(path);
            if (!request.CheckIntegrity && old?.Stamp == stamp)
            {
                verified = old;
                return recording.Header;
            }
            using var file = File.OpenRead(path);
            using (var input = new ObservedStream(file, n => Observe("verify", n)))
                digest = Convert.ToHexString(SHA256.HashData(input));
            if (old != null && old.Revision != digest)
            {
                catalog.RequireReverification(path, old.Revision);
                Warn($"Recording revision changed from {old.Revision} to {digest}.");
            }
            file.Position = 0;
            using var metadata = new ObservedStream(file, n => bytes += n);
            header = LocalMarketData.ReadHeader(path, metadata);
            if (SourceStamp.Read(path) != stamp)
                throw new InvalidDataException($"Recording changed during verification: {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (old == null || request.CheckIntegrity || digest != null && digest != old.Revision)
                throw new IOException($"Original recording unavailable for verification: {path}", ex);
            offline = true;
            verified = old;
            Warn($"Original recording unavailable. Using cached data. {path}"
                + (old.Stamp == null ? " The recording must be reverified when available." : ""));
            return recording.Header;
        }
        verified = new(stamp, digest, DateTimeOffset.UtcNow);
        catalog.Register(header, verified);
        return header;
    }

    private void Prepare(HistoryCatalog catalog, bool clock, bool data)
    {
        if (offline)
            throw new IOException($"Original recording required for {dataKey.Series}: {path}");
        Report("prepare", 0);
        using var events = clock ? new HistoryWriter(root, clockKey) : null;
        using var series = data ? new HistoryWriter(root, dataKey) : null;
        IReadOnlyList<TradeCoverageRange> coverage;
        long records;
        try
        {
            (coverage, records) = Decode(events, series);
        }
        catch (Exception ex) when (ex is InvalidDataException or DbnException or ZstdException or EndOfStreamException)
        {
            // Even a malformed replacement can have the old length and timestamp and
            // stop decoding before the final digest comparison.
            catalog.RequireReverification(path, verified.Revision);
            throw;
        }
        var files = new List<(HistoryWriter, byte[])>();
        foreach (var writer in new[] { events, series }.OfType<HistoryWriter>())
        {
            var checksum = writer.Finish();
            using var staged = new IndexedHistoryFile(writer.TemporaryPath, writer.Key, checksum);
            staged.Validate(cancellation, n => Report($"validate-{writer.Key.Series}", n));
            files.Add((writer, checksum));
        }
        catalog.Publish(root, files, coverage, cancellation);
        Report("prepared", records);
    }

    private (IReadOnlyList<TradeCoverageRange> Coverage, long Records) Decode(HistoryWriter? events, HistoryWriter? series)
    {
        using var source = File.OpenRead(path);
        using var digest = SHA256.Create();
        using var observed = new ObservedStream(source, n => Observe("decode", n));
        using var hashed = new CryptoStream(observed, digest, CryptoStreamMode.Read);
        using var reader = new DatabentoMboReader(hashed, request.Symbol, cancellation: cancellation,
            instrumentId: dataKey.Instrument);
        var coverage = HistoryProjection.Build(reader, HistoryProjection.Nanos(reader.DayStartUtc),
            events == null ? null : events.Clock,
            series != null && dataKey.Series == "trades" ? series.Trade : null,
            series != null && dataKey.Series == "m1" ? series.Minute : null, cancellation);
        if (hashed.ReadByte() != -1 || Convert.ToHexString(digest.Hash!) != verified.Revision || SourceStamp.Read(path) != verified.Stamp)
            throw new InvalidDataException($"Original changed during preparation of {path}. Expected {verified.Revision}.");
        return (coverage, reader.RecordsRead);
    }

    private void Observe(string stage, int count)
    {
        cancellation.ThrowIfCancellationRequested();
        long before = bytes;
        bytes += count;
        const int stride = 8 * 1024 * 1024;
        if (before == 0 || bytes / stride != before / stride)
            Report(stage, bytes);
    }

    private void Warn(string message)
    {
        warning = warning == null ? message : $"{warning} {message}";
        Report("warning", 0, message);
    }

    private void Report(string stage, long count, string? message = null)
    {
        progress?.Invoke(new(stage, path, count, message));
        cancellation.ThrowIfCancellationRequested();
    }
}

internal sealed class ObservedStream(Stream input, Action<int> received) : Stream
{
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer)
    {
        int count = input.Read(buffer);
        received(count);
        return count;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
