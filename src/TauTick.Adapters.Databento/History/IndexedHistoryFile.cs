using static System.Buffers.Binary.BinaryPrimitives;
using System.Security.Cryptography;
using System.Text;
using TauTick.MarketData;
using ZstdSharp;

namespace TauTick.Adapters.Databento;

// The catalog holds the SHA-256 of the fixed header and complete index. Each index
// entry includes the hash of one compressed block. No untrusted allocation sizes.
internal readonly record struct Block(long Offset, int Bytes, int Count, ulong Min, ulong Max, ReadOnlyMemory<byte> Hash)
{
    internal const int Size = 64;

    public static Block At(ReadOnlyMemory<byte> index, int position)
    {
        var entry = index.Slice(Size * position, Size);
        var bytes = entry.Span;
        return new(ReadInt64LittleEndian(bytes), ReadInt32LittleEndian(bytes[8..]),
            ReadInt32LittleEndian(bytes[12..]), ReadUInt64LittleEndian(bytes[16..]),
            ReadUInt64LittleEndian(bytes[24..]), entry[32..]);
    }
}

internal sealed record FileKey(string Revision, string Symbol, uint Instrument, string Series)
{
    private byte[] Identity(int version) => SHA256.HashData(Encoding.UTF8.GetBytes(
        FormattableString.Invariant($"TauTick/format{version}/calculation{version}/{Series}/{Revision}/{Instrument}/{Symbol}")));
    public byte[] Header => Identity(2);
    public string LegacyName => $"{Convert.ToHexString(Identity(1))}.{Series}.bin";
    public string Name => $"{Convert.ToHexString(Header)}.{Series}.bin";

    // A well-formed basename allows accounting for a file's length. Ownership
    // additionally requires the full key and evidence from the binary itself.
    public static bool IsName(string name) => name.Length > 64 &&
        name[64..] is ".clock.bin" or ".m1.bin" or ".trades.bin" && IsDigest(name.AsSpan(0, 64));

    private static bool IsDigest(ReadOnlySpan<char> text) =>
        text.Length == 64 && !text.ContainsAnyExcept("0123456789ABCDEF");

    public bool Matches(string name) => Series is "clock" or "m1" or "trades" &&
        IsDigest(Revision) && Symbol.Length != 0 && (name == Name || name == LegacyName);
}

// Never infer ownership from a name, journal intent or a previous inspection.
// Only a committed file (including a retired generation) can supply an index
// digest as additional evidence when its identity header has been damaged.
internal sealed record HistoryFileEvidence(string Identity, byte[]? IndexDigest = null)
{
    public static string? ReadIdentity(FileInfo file)
    {
        try
        {
            file.Refresh();
            if (!file.Exists || file.LinkTarget != null || file.Length < 32) return null;
            using var input = File.Open(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            Span<byte> header = stackalloc byte[32];
            input.ReadExactly(header);
            return Convert.ToHexString(header);
        }
        catch (FileNotFoundException) { return null; }
    }

    public bool Matches(FileInfo file)
    {
        if (IndexDigest == null) return ReadIdentity(file) == Identity;
        try
        {
            file.Refresh();
            if (!file.Exists || file.LinkTarget != null) return false;
            using var input = File.Open(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var expected = Convert.FromHexString(Identity);
            Span<byte> actual = stackalloc byte[(int)Math.Min(input.Length, expected.Length)];
            input.ReadExactly(actual);
            // For a truncated committed entry require at least 32 surviving
            // bits, and require every remaining byte of the prefix to match.
            if (actual.Length >= 4 && expected.AsSpan().StartsWith(actual)) return true;
            return IndexedHistoryFile.MatchesIndex(input, expected, IndexDigest);
        }
        catch (FileNotFoundException) { return false; }
    }
}

internal sealed class HistoryWriter : IDisposable
{
    internal const int MaximumBlocks = 262_144;
    internal const int MaximumBytes = 512 * 1024;
    private readonly FileStream? file;
    private readonly List<Block> blocks = [];
    private readonly MemoryStream buffer = new();
    private readonly BinaryWriter rows;
    private readonly Compressor compressor = new(1);
    private readonly byte[] header;
    private int count;
    private ulong min = ulong.MaxValue, max;
    public string TemporaryPath { get; }
    public Guid Id { get; } = Guid.NewGuid();
    public SourceStamp SealedStamp => sealedFile!.Value.Stamp;
    public FileKey Key { get; }

    private readonly Func<int, bool> reserve;
    private readonly HistoryFileEvidence evidence;
    private readonly Func<string, bool>? registered;
    private bool ownsTemporaryPath;
    private long reservedLength;
    private string? writtenIdentity;
    private FileSnapshot? sealedFile;
    public bool Discarded { get; private set; }

    public HistoryWriter(string root, FileKey key, Func<int, bool> reserve, Func<string, bool>? registered = null,
        Action<Guid>? recordStage = null)
    {
        this.reserve = reserve;
        this.registered = registered;
        Key = key;
        header = key.Header;
        evidence = new(Convert.ToHexString(header));
        TemporaryPath = Path.Combine(root, $"history-{Id:D}.tmp");
        rows = new BinaryWriter(buffer);
        if (!reserve(header.Length))
        {
            Discarded = true;
            return;
        }
        recordStage?.Invoke(Id);
        file = new FileStream(TemporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try
        {
            file.Write(header);
            // Even a process exit during the first block must leave evidence.
            file.Flush();
        }
        catch
        {
            file.Dispose();
            throw;
        }
        ownsTemporaryPath = true;
    }

    // A speculative series must never displace a required clock block.
    public void Discard()
    {
        if (!ownsTemporaryPath) return;
        Discarded = true;
        file!.Dispose();
        if (registered?.Invoke(TemporaryPath) != true && evidence.Matches(new(TemporaryPath)))
            File.Delete(TemporaryPath);
        ownsTemporaryPath = false;
    }

    // Take the metadata after closing the writer (Windows can defer its
    // last-write update until then). Match it to the file we actually wrote.
    public void Seal()
    {
        var staged = new FileInfo(TemporaryPath);
        if (!ownsTemporaryPath || !evidence.Matches(staged))
            throw new IOException($"Staging file ownership changed: {TemporaryPath}");
        if (staged.Length != reservedLength)
            throw new IOException($"Staging file length changed: {TemporaryPath}");
        sealedFile = FileSnapshot.Read(TemporaryPath);
        if (sealedFile.Value.Stamp.Identity != writtenIdentity)
            throw new IOException($"Staging file ownership changed: {TemporaryPath}");
    }

    private void RequireSealed(FileSnapshot current)
    {
        if (current != sealedFile || new FileInfo(TemporaryPath).LinkTarget != null)
            throw new IOException($"Staging file changed before publication: {TemporaryPath}");
    }

    // Do this under the final write transaction, after all callbacks and
    // lock waits. Check the compressed payload without a second decompression.
    public void VerifyStaging(byte[] digest, CancellationToken cancellation)
    {
        using var staged = new IndexedHistoryFile(TemporaryPath, Key, digest);
        RequireSealed(staged.Opened);
        staged.CheckBlockHashes(cancellation);
        RequireSealed(FileSnapshot.Read(TemporaryPath));
    }

    // Transfer ownership as soon as the rename succeeds. A later transaction
    // failure or callback must not make disposal unlink a newly reused name.
    public void Publish(string target, string? backup = null)
    {
        RequireSealed(FileSnapshot.Read(TemporaryPath));
        if (backup == null) File.Move(TemporaryPath, target);
        else File.Replace(TemporaryPath, target, backup);
        ownsTemporaryPath = false;
        // The rename itself can advance change time.
        if (SourceStamp.Read(target) != sealedFile?.Stamp || new FileInfo(target).LinkTarget != null)
            throw new IOException($"Published file identity changed: {target}");
    }

    public void Clock(HistoryClock clock)
    {
        Position(clock.Position);
        rows.Write(clock.Watermark);
        rows.Write(clock.ConfirmedThrough);
        Added((ulong)clock.Position.Record, 4096);
    }

    public void Trade(PublishedTrade trade)
    {
        if (Discarded) return;
        Position(trade.Print.Position);
        Position(trade.VisibleAt);
        rows.Write(trade.Print.PriceNanos);
        rows.Write(trade.Print.Quantity);
        rows.Write((byte)trade.Print.AggressorSide);
        Added(trade.Print.Position.EventNanoseconds, 512);
    }

    // Keep only the newest version of each minute pending (bounded by Build).
    // Within a minute all versions still appear in publication order, including
    // ties. A completed recording needs only the blocks containing the tail.
    private readonly Dictionary<ulong, CandleVersion> latest = [];
    public MinuteIndex? Minutes { get; private set; }

    public void Minute(CandleVersion version)
    {
        if (Discarded) return;
        if (latest.TryGetValue(version.Start, out var previous))
            WriteMinute(previous);
        latest[version.Start] = version;
    }

    private void WriteMinute(CandleVersion version)
    {
        if (Discarded) return;
        rows.Write(version.Start);
        rows.Write(version.Record);
        rows.Write(version.PreviousWatermark);
        rows.Write(version.Open);
        rows.Write(version.High);
        rows.Write(version.Low);
        rows.Write(version.Close);
        rows.Write(version.Volume);
        rows.Write(version.FirstTime);
        rows.Write(version.LastTime);
        Added(version.Start, 512);
    }

    private void Position(ReplayPosition p)
    {
        rows.Write(p.Record);
        rows.Write(p.EventNanoseconds);
        rows.Write(p.ReceiveNanoseconds);
        rows.Write(p.Sequence);
        rows.Write(p.IsSnapshot);
        rows.Write(p.ReceiveTimeUnreliable);
    }

    private void Added(ulong key, int capacity)
    {
        min = Math.Min(min, key);
        max = Math.Max(max, key);
        if (++count == capacity)
            FlushBlock();
    }

    private void FlushBlock()
    {
        if (Discarded || count == 0)
            return;
        if (blocks.Count == MaximumBlocks)
            throw new InvalidDataException("Daily history block limit exceeded.");
        var bytes = compressor.Wrap(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
        blocks.Add(new(file!.Position, bytes.Length, count, min, max, SHA256.HashData(bytes)));
        if (!reserve(bytes.Length))
        {
            Discard();
            return;
        }
        file.Write(bytes);
        buffer.SetLength(0);
        count = 0;
        min = ulong.MaxValue;
        max = 0;
    }

    public byte[] Finish()
    {
        if (latest.Count != 0)
        {
            Minutes = new(blocks.Count);
            foreach (var version in latest.Values)
                WriteMinute(version);
        }
        FlushBlock();
        if (Discarded) return [];
        using var index = new MemoryStream();
        using var writer = new BinaryWriter(index);
        index.Write(header);
        foreach (var b in blocks)
        {
            writer.Write(b.Offset);
            writer.Write(b.Bytes);
            writer.Write(b.Count);
            writer.Write(b.Min);
            writer.Write(b.Max);
            writer.Write(b.Hash.Span);
        }
        writer.Write(blocks.Count);
        var data = index.GetBuffer().AsSpan(0, (int)index.Length);
        if (!reserve(data.Length - header.Length))
        {
            Discard();
            return [];
        }
        file!.Write(data[header.Length..]);
        reservedLength = file.Position;
        file.Flush(true);
        try { writtenIdentity = SourceStamp.Read(file.SafeFileHandle).Identity; }
        finally { file.Dispose(); }
        return SHA256.HashData(data);
    }

    public void Dispose()
    {
        compressor.Dispose();
        rows.Dispose();
        Discard();
    }
}

// Only proven damage or a missing file warrants automatic rebuilding. A lock,
// permission error or other I/O failure must leave the catalog entry intact.
internal sealed class HistoryCacheException(string message, Exception? inner = null) : IOException(message, inner)
{
    public bool Missing => InnerException is FileNotFoundException;
}

internal sealed class IndexedHistoryFile : IDisposable
{
    private readonly FileStream file;
    // Retain the checked index itself. Opening a clock usually touches only its
    // last block, even when there are thousands of entries.
    private readonly ReadOnlyMemory<byte> index;
    private int BlockCount => index.Length / Block.Size;
    private readonly Decompressor decoder;
    private readonly int rowSize;
    private readonly bool isClock, scan;
    private int clockBlock = -1;
    private byte[] compressed = [];
    private byte[] decoded = [];
    private BlockReader? clockRows;

    private readonly HistoryCache? cache;
    private readonly HistoryLease indexLease = new();
    private readonly record struct Version(string Path, string Digest, FileSnapshot File, long Generation);
    private readonly Version version;
    internal FileSnapshot Opened => version.File;

    public IndexedHistoryFile(string path, FileKey key, byte[] expected, HistoryCache? cache = null, long generation = 0, bool scan = false)
    {
        this.scan = scan;
        isClock = key.Series == "clock";
        rowSize = key.Series switch { "clock" => 46, "trades" => 73, "m1" => 80, _ => throw new ArgumentException() };
        // Disable read-ahead so a seek cannot pull in a neighboring execution block.
        try
        {
            file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1);
        }
        catch (FileNotFoundException ex)
        {
            throw new HistoryCacheException(ex.Message, ex);
        }
        try
        {
            this.cache = cache;
            version = new(path, Convert.ToHexString(expected), FileSnapshot.Read(file.SafeFileHandle), generation);
            index = cache == null ? ReadIndex(file, key.Header, expected) :
                cache.Acquire(version, () => ReadIndex(file, key.Header, expected), bytes => bytes.Length + 36,
                    indexLease, "index");
            decoder = new Decompressor();
        }
        catch
        {
            indexLease.Dispose();
            file.Dispose();
            throw;
        }
    }

    private static void ReadExactly(FileStream file, Span<byte> destination)
    {
        try
        {
            file.ReadExactly(destination);
        }
        catch (EndOfStreamException ex)
        {
            throw new HistoryCacheException("Truncated cache file.", ex);
        }
    }

    // A damaged identity header is repairable when the remaining index still
    // proves that this is the catalogued file. Never use these bytes for a read.
    internal static bool MatchesIndex(FileStream file, byte[] header, byte[] expected)
    {
        try
        {
            // With zero blocks, the reconstructed header and a four-byte zero
            // count would match any 36-byte replacement ending in zeroes.
            return !ReadIndex(file, header, expected, reconstructHeader: true).IsEmpty;
        }
        catch (HistoryCacheException) { return false; }
    }

    private static ReadOnlyMemory<byte> ReadIndex(FileStream file, byte[] header, byte[] expected,
        bool reconstructHeader = false)
    {
        Span<byte> footer = stackalloc byte[4];
        if (file.Length < header.Length + 4)
            throw new HistoryCacheException("Truncated header.");
        file.Position = file.Length - 4;
        ReadExactly(file, footer);
        int count = ReadInt32LittleEndian(footer);
        if (count is < 0 or > HistoryWriter.MaximumBlocks || file.Length < header.Length + Block.Size * count + 4)
            throw new HistoryCacheException("Invalid block count.");
        long indexStart = file.Length - Block.Size * count - 4;
        byte[] index = new byte[header.Length + Block.Size * count + 4];
        file.Position = 0;
        if (reconstructHeader) header.CopyTo(index, 0);
        else ReadExactly(file, index.AsSpan(0, header.Length));
        file.Position = indexStart;
        ReadExactly(file, index.AsSpan(header.Length));
        if (!index.AsSpan(0, header.Length).SequenceEqual(header) || !SHA256.HashData(index).SequenceEqual(expected))
            throw new HistoryCacheException("Header or index checksum mismatch.");
        var entries = index.AsMemory(header.Length, Block.Size * count);
        long next = header.Length;
        for (int i = 0; i < count; i++)
        {
            var b = Block.At(entries, i);
            if (b.Offset != next || b.Bytes is <= 0 or > HistoryWriter.MaximumBytes
                || b.Count is <= 0 or > 4096 || b.Max < b.Min)
                throw new HistoryCacheException("Invalid block bounds.");
            next += b.Bytes;
        }
        if (next != indexStart)
            throw new HistoryCacheException("Invalid cache file length.");
        return entries;
    }

    public bool Validate(CancellationToken cancellation, Action<int> progress, Func<bool>? stillNeeded = null)
    {
        for (int i = 0; i < BlockCount; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            using var block = Read(Block.At(index, i));
            if (i % 128 != 0) continue;
            progress(i + 1);
            if (stillNeeded != null && !stillNeeded()) return false;
        }
        return true;
    }

    private sealed class BlockReader(byte[] bytes, int rowSize, HistoryLease? lease) : IDisposable
    {
        public ReadOnlySpan<byte> Row(int index) => bytes.AsSpan(index * rowSize, rowSize);
        public void Dispose() => lease?.Dispose();
    }

    private BlockReader Read(Block block)
    {
        int length = block.Count * rowSize;
        if (cache == null)
        {
            if (decoded.Length < length) decoded = new byte[length];
            Decode(block, decoded.AsSpan(0, length));
            return new BlockReader(decoded, rowSize, null);
        }
        var lease = new HistoryLease();
        var data = cache.AcquireBlock((version, block.Offset), length, bytes => Decode(block, bytes), lease, isClock, scan);
        return new BlockReader(data, rowSize, lease);
    }

    public void CheckBlockHashes(CancellationToken cancellation)
    {
        for (int i = 0; i < BlockCount; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            ReadCompressed(Block.At(index, i));
        }
    }

    private ReadOnlySpan<byte> ReadCompressed(Block block)
    {
        file.Position = block.Offset;
        // A file has a single sequential consumer. Rows own their values before
        // the next read, so only one compressed and one decoded block are live.
        if (compressed.Length < block.Bytes)
            compressed = new byte[block.Bytes];
        var bytes = compressed.AsSpan(0, block.Bytes);
        ReadExactly(file, bytes);
        if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(block.Hash.Span))
            throw new HistoryCacheException($"Block checksum mismatch at offset {block.Offset}.");
        return bytes;
    }

    private void Decode(Block block, Span<byte> raw)
    {
        var bytes = ReadCompressed(block);
        try
        {
            if (decoder.Unwrap(bytes, raw) != raw.Length)
                throw new HistoryCacheException("Invalid decoded block length.");
        }
        catch (ZstdException ex)
        {
            throw new HistoryCacheException($"Invalid compressed block at offset {block.Offset}.", ex);
        }
    }

    public bool HasRows => BlockCount != 0;
    public long LastRecord => HasRows ? (long)Block.At(index, BlockCount - 1).Max : 0;

    public HistoryClock At(long? requested)
    {
        long limit = requested ?? long.MaxValue;
        if (requested > LastRecord)
            throw new ArgumentOutOfRangeException(nameof(requested), "Cannot query beyond the published cursor.");
        int low = 0, high = BlockCount;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (Block.At(index, middle).Min <= (ulong)limit)
                low = middle + 1;
            else
                high = middle;
        }
        if (low == 0)
            return default;
        var block = Block.At(index, low - 1);
        // Adjacent candles often need the same clock block. Keep just that block
        // and find the last completed record at or before each publication limit.
        if (low - 1 != clockBlock)
        {
            clockRows?.Dispose();
            clockRows = Read(block);
            clockBlock = low - 1;
        }
        var input = clockRows!;
        int first = 0, end = block.Count;
        while (end - first > 1)
        {
            int mid = (first + end) / 2;
            if (ReadInt64LittleEndian(input.Row(mid)) <= limit)
                first = mid;
            else
                end = mid;
        }
        var row = input.Row(first);
        return new(Position(row), ReadUInt64LittleEndian(row[30..]), ReadUInt64LittleEndian(row[38..]));
    }

    // Each aligned boundary belongs to the event which first reaches it.
    // Range replay starts immediately before that event. A clock block is
    // sorted by publication and its watermark never decreases.
    public IReadOnlyList<long> ReplayBoundaries(DateTimeOffset midnight, CancellationToken cancellation)
    {
        var records = new long[RecordedDay.IntervalCount + 1];
        ulong edge = HistoryProjection.Nanos(midnight);
        int next = 0;
        long previous = 0;
        for (int i = 0; i < BlockCount && next < records.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var block = Block.At(index, i);
            using var input = Read(block);
            ulong last = ReadUInt64LittleEndian(input.Row(block.Count - 1)[30..]);
            int low = 0;
            while (next < records.Length && edge <= last)
            {
                int high = block.Count - 1;
                while (low < high)
                {
                    int mid = (low + high) / 2;
                    if (ReadUInt64LittleEndian(input.Row(mid)[30..]) < edge) low = mid + 1;
                    else high = mid;
                }
                records[next++] = low == 0 ? previous : ReadInt64LittleEndian(input.Row(low - 1));
                edge += HistoryProjection.FifteenSeconds;
            }
            previous = (long)block.Max;
        }
        Array.Fill(records, previous, next, records.Length - next);
        return Array.AsReadOnly(records);
    }

    public IEnumerable<T> Rows<T>(ulong from, ulong to, Func<ReadOnlySpan<byte>, T> decode,
        Action<int> progress, CancellationToken cancellation, MinuteIndex? minutes = null)
    {
        int read = 0;
        int first = minutes?.FirstFinalBlock ?? 0;
        if (minutes != null && (uint)first >= BlockCount)
            throw new HistoryCacheException("Invalid final minute index.");
        for (int iBlock = first; iBlock < BlockCount; iBlock++)
        {
            var block = Block.At(index, iBlock);
            cancellation.ThrowIfCancellationRequested();
            if (block.Max < from || block.Min >= to)
                continue;
            using var input = Read(block);
            progress(++read);
            for (int i = 0; i < block.Count; i++)
                yield return decode(input.Row(i));
        }
    }

    public static CandleVersion Minute(ReadOnlySpan<byte> row) => new(ReadUInt64LittleEndian(row),
        ReadInt64LittleEndian(row[8..]), ReadUInt64LittleEndian(row[16..]), ReadInt64LittleEndian(row[24..]),
        ReadInt64LittleEndian(row[32..]), ReadInt64LittleEndian(row[40..]), ReadInt64LittleEndian(row[48..]),
        ReadInt64LittleEndian(row[56..]), ReadUInt64LittleEndian(row[64..]), ReadUInt64LittleEndian(row[72..]));

    // HistoryWriter.Trade writes two 30-byte positions (print and publication)
    // followed by price, quantity and side. Candle scans need just four fields.
    public static PublishedTrade Trade(ReadOnlySpan<byte> row, uint instrument) =>
        new(new(instrument, Position(row), ReadInt64LittleEndian(row[60..]), ReadUInt32LittleEndian(row[68..]),
            (OrderSide)row[72]), Position(row[30..]));

    public static CandlePrint Print(ReadOnlySpan<byte> row) => new(ReadUInt64LittleEndian(row[8..]),
        ReadInt64LittleEndian(row[30..]), ReadInt64LittleEndian(row[60..]), ReadUInt32LittleEndian(row[68..]));

    private static ReplayPosition Position(ReadOnlySpan<byte> row) => new(ReadInt64LittleEndian(row),
        ReadUInt64LittleEndian(row[8..]), ReadUInt64LittleEndian(row[16..]), ReadUInt32LittleEndian(row[24..]),
        row[28] != 0, row[29] != 0);

    public void Dispose()
    {
        clockRows?.Dispose();
        indexLease.Dispose();
        file.Dispose();
        decoder.Dispose();
    }
}
