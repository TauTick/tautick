using System.Security.Cryptography;
using DatabentoDotNet.Dbn;
using TauTick.MarketData;
using ZstdSharp;

namespace TauTick.Adapters.Databento;

public sealed record HistoryProgress(string Stage, string Path, long Count, string? Message = null);

/// <summary>One recording in a request. Pin the verified revision and completed clock before streaming.</summary>
internal sealed class HistoryLoad(string root, HistoryRequest request, HistoryCatalog catalog,
    Action<HistoryProgress>? progress, CancellationToken cancellation)
{
    private long bytes;
    private int blocksRead;
    private bool offline;
    private bool prepared;
    private readonly HashSet<FileKey> validated = [];
    private bool needsData;
    private bool complete;
    private readonly HashSet<FileKey> repairs = [];
    private string? warning;
    private string path = "";
    private Verification verified = null!;
    private FileKey clockKey = null!;
    private FileKey dataKey = null!;
    public RecordingHeader Header { get; private set; } = null!;
    public RecordingFacts Facts { get; private set; } = null!;
    public HistoryOrigin Origin { get; private set; } = null!;
    public HistoryClock Clock { get; private set; }
    public bool Offline => offline;
    public bool HasEvents { get; private set; }
    public uint Instrument => clockKey.Instrument;
    public IReadOnlyList<TradeCoverageRange> Coverage { get; private set; } = [];
    public HistorySegment Segment => new(Origin, Header.DeclaredStart, Header.DeclaredEnd, verified.VerifiedUtc,
        Clock.Position.Record == 0 ? null : Clock.Position, Coverage, !prepared, bytes, warning, blocksRead);

    public void Select(Recording recording, string series, bool cursorFile)
    {
        path = recording.Header.Path;
        Header = Resolve(recording);
        // A registered mapping may describe an intervening replacement. Key the
        // series by the mapping verified with these bytes (or the offline revision).
        if (Header.DeclaredStart / HistoryProjection.Day != recording.Header.DeclaredStart / HistoryProjection.Day
            || Header.UniqueInstrument(request.Symbol) is not { } instrument)
            throw new InvalidDataException($"Recording {path} no longer uniquely maps {request.Symbol} on this UTC day. Register again.");
        if (verified != recording.Verification)
            catalog.Register(Header, verified);
        Origin = new(path, verified.Revision);
        if (cursorFile && request.AsOf is { } cursor && cursor.Origin.Revision != verified.Revision)
            throw new InvalidDataException($"Cursor revision {cursor.Origin.Revision} no longer matches {path} ({verified.Revision}).");

        clockKey = new(verified.Revision, request.Symbol, instrument, "clock");
        dataKey = clockKey with { Series = series };
    }

    public void Initialize(ulong from, ulong to, long? limit)
    {
        ulong day = Header.DeclaredStart / HistoryProjection.Day * HistoryProjection.Day;
        bool inRange = day < to && day + HistoryProjection.Day > from;
        var entry = catalog.Find(clockKey);
        if (entry == null)
        {
            // Stage both series in one decode. Keep executions only if this recording
            // published detail in the selection, or a full integrity check requested it.
            Prepare(clock: true, data: inRange && limit != 0 && catalog.Find(dataKey) == null,
                keepData: facts => dataKey.Series != "trades" || request.CheckIntegrity
                    || HasPrints(facts, limit ?? long.MaxValue, from, to));
        }
        Clock = ReadClock(entry, (file, facts) =>
        {
            HasEvents = file.HasRows;
            Facts = facts;
            var clock = file.At(limit);
            complete = clock.Position.Record == file.LastRecord;
            return clock;
        });
        Coverage = HistoryProjection.VisibleCoverage(Facts.Coverage, Clock, from, to);
        needsData = HasPrints(Facts, Clock.Position.Record, from, to) || request.CheckIntegrity && inRange;
        if (needsData && catalog.Find(dataKey) == null)
            Prepare(clock: false, data: true);
    }

    private T ReadClock<T>(Entry? entry, Func<IndexedHistoryFile, RecordingFacts, T> read)
    {
        while (true)
        {
            try
            {
                entry ??= catalog.Find(clockKey)!;
                using var file = Open(clockKey, entry);
                return read(file, entry.Facts!);
            }
            catch (HistoryCacheException ex)
            {
                Repair(clockKey, ex);
                entry = null;
            }
        }
    }

    private bool HasPrints(RecordingFacts facts, long record, ulong from, ulong to) =>
        dataKey.Series == "trades" && facts.FirstPrint15 is { } index
            ? HistoryProjection.HasVisiblePrints(index, record, from, to, HistoryProjection.FifteenSeconds)
            : HistoryProjection.HasVisiblePrints(facts.FirstPrint, record, from, to);

    private bool ShouldRead(ulong from, ulong to) =>
        needsData && (request.CheckIntegrity && !validated.Contains(dataKey)
            || HasPrints(Facts, Clock.Position.Record, from, to));

    public IEnumerable<PublishedTrade> Trades(ulong from, ulong to) =>
        ShouldRead(from, to) ? VisibleTrades(from, to) : [];

    private IEnumerable<PublishedTrade> VisibleTrades(ulong from, ulong to) =>
        HistoryProjection.Trades(Rows(from, to, r => IndexedHistoryFile.Trade(r, Instrument)), Clock, from, to);

    public IEnumerable<CandleVersion> CandleVersions(ulong from, ulong to)
    {
        if (!ShouldRead(from, to))
            return [];
        if (dataKey.Series == "m1")
            return Rows(from, to, IndexedHistoryFile.Minute);
        if (Facts.FirstCorrection15 is { } corrections)
            return HistoryProjection.FifteenSecondVersions(Rows(from, to, IndexedHistoryFile.Print),
                Clock, from, to, corrections);
        return ReadClock(null, (file, _) => HistoryProjection.FifteenSecondVersions(VisibleTrades(from, to), record =>
        {
            cancellation.ThrowIfCancellationRequested();
            return file.At(record);
        }));
    }

    private IEnumerable<T> Rows<T>(ulong from, ulong to, Func<BinaryReader, T> decode)
    {
        var entry = catalog.Find(dataKey)
            ?? throw new InvalidDataException($"Missing catalog entry for {dataKey.Series}: {path}");
        IEnumerable<T> Read(Entry current)
        {
            using var file = Open(dataKey, current);
            foreach (var row in file.Rows(from, to, decode, Block, cancellation, complete ? current.Minutes : null))
                yield return row;
        }

        // A later block can fail after earlier batches have been delivered. Retry only
        // on this revision and discard exactly the prefix already passed to the projection.
        int delivered = 0;
        while (true)
        {
            using var rows = Read(entry).Skip(delivered).GetEnumerator();
            while (true)
            {
                try
                {
                    if (!rows.MoveNext())
                        yield break;
                }
                catch (HistoryCacheException ex)
                {
                    Repair(dataKey, ex);
                    // Repair can repack legacy minutes in a new order. Replay the
                    // whole day into the projection's latest-per-minute map.
                    if (dataKey.Series == "m1")
                        delivered = 0;
                    entry = catalog.Find(dataKey)!;
                    break;
                }
                delivered++;
                yield return rows.Current;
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
            if (request.CheckIntegrity && !validated.Contains(key))
            {
                file.Validate(cancellation, n => Report($"check-{key.Series}", n));
                validated.Add(key);
            }
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private void Block(int count)
    {
        blocksRead++;
        if (count == 1 || count % 128 == 0)
            Report($"read-{dataKey.Series}", count);
    }

    private void Repair(FileKey key, HistoryCacheException error)
    {
        if (!error.Missing)
            catalog.Quarantine(key);
        string condition = error.Missing ? "Missing" : "Damaged";
        string reason = $"{condition} {key.Series} cache for {key.Symbol} ({path}): {error.Message}";
        if (!repairs.Add(key))
            throw new InvalidDataException($"{reason} Already attempted repair.", error);
        Report("repair", 0, reason);
        try
        {
            Prepare(key == clockKey, key == dataKey);
            Warn($"{reason} Repaired from revision {verified.Revision}.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidDataException($"{reason} Repair failed: {ex.Message}", ex);
        }
    }

    private RecordingHeader Resolve(Recording recording)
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
        return header;
    }

    private void Prepare(bool clock, bool data, Func<RecordingFacts, bool>? keepData = null)
    {
        if (offline)
            throw new IOException($"Original recording required for {dataKey.Series}: {path}");
        Report("prepare", 0);
        using var events = clock ? new HistoryWriter(root, clockKey) : null;
        using var series = data ? new HistoryWriter(root, dataKey) : null;
        RecordingFacts facts;
        long records;
        try
        {
            (facts, records) = Decode(events, series);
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
            if (writer == series && keepData?.Invoke(facts) == false)
                continue;
            var checksum = writer.Finish();
            using var staged = new IndexedHistoryFile(writer.TemporaryPath, writer.Key, checksum);
            staged.Validate(cancellation, n => Report($"validate-{writer.Key.Series}", n));
            files.Add((writer, checksum));
        }
        catalog.Publish(root, files, facts, cancellation);
        prepared = true;
        Report("prepared", records);
    }

    private (RecordingFacts Facts, long Records) Decode(HistoryWriter? events, HistoryWriter? series)
    {
        using var source = File.OpenRead(path);
        using var digest = SHA256.Create();
        using var observed = new ObservedStream(source, n => Observe("decode", n));
        using var hashed = new CryptoStream(observed, digest, CryptoStreamMode.Read);
        using var reader = new DatabentoMboReader(hashed, request.Symbol, cancellation: cancellation,
            instrumentId: dataKey.Instrument);
        var firstPrint = new Dictionary<ulong, long>();
        var firstPrint15 = new Dictionary<ulong, long>();
        var firstCorrection15 = new Dictionary<ulong, long>();
        var (coverage, boundary) = HistoryProjection.Build(reader, events == null ? null : events.Clock,
            series != null && dataKey.Series == "trades" ? series.Trade : null,
            series != null && dataKey.Series == "m1" ? series.Minute : null, cancellation,
            events != null ? firstPrint : null, events != null ? firstPrint15 : null, events != null ? firstCorrection15 : null);
        if (hashed.ReadByte() != -1 || Convert.ToHexString(digest.Hash!) != verified.Revision || SourceStamp.Read(path) != verified.Stamp)
            throw new InvalidDataException($"Original changed during preparation of {path}. Expected {verified.Revision}.");
        return (new(coverage, firstPrint, boundary, reader.FirstFileIndexNanoseconds, reader.LastFileIndexNanoseconds,
            reader.AllRecordsIndexed, reader.FirstSelectedEventNanoseconds, reader.LastSelectedEventNanoseconds, firstPrint15, firstCorrection15),
            reader.RecordsRead);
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

    public void Warn(string message)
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
