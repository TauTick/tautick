using System.Buffers.Binary;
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
        return new(BinaryPrimitives.ReadInt64LittleEndian(bytes), BinaryPrimitives.ReadInt32LittleEndian(bytes[8..]),
            BinaryPrimitives.ReadInt32LittleEndian(bytes[12..]), BinaryPrimitives.ReadUInt64LittleEndian(bytes[16..]),
            BinaryPrimitives.ReadUInt64LittleEndian(bytes[24..]), entry[32..]);
    }
}

internal sealed record FileKey(string Revision, string Symbol, uint Instrument, string Series)
{
    public byte[] Header => SHA256.HashData(Encoding.UTF8.GetBytes(
        FormattableString.Invariant($"TauTick/format2/calculation2/{Series}/{Revision}/{Instrument}/{Symbol}")));
    public string Name => $"{Convert.ToHexString(Header)}.{Series}.bin";
}

internal sealed class HistoryWriter : IDisposable
{
    internal const int MaximumBlocks = 262_144;
    internal const int MaximumBytes = 512 * 1024;
    private readonly FileStream file;
    private readonly List<Block> blocks = [];
    private readonly MemoryStream buffer = new();
    private readonly BinaryWriter rows;
    private readonly Compressor compressor = new(1);
    private readonly byte[] header;
    private int count;
    private ulong min = ulong.MaxValue, max;
    public string TemporaryPath { get; }
    public FileKey Key { get; }

    public HistoryWriter(string root, FileKey key)
    {
        Key = key;
        header = key.Header;
        TemporaryPath = Path.Combine(root, Guid.NewGuid() + ".tmp");
        rows = new BinaryWriter(buffer);
        file = new FileStream(TemporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(header);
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
        if (latest.TryGetValue(version.Start, out var previous))
            WriteMinute(previous);
        latest[version.Start] = version;
    }

    private void WriteMinute(CandleVersion version)
    {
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
        if (count == 0)
            return;
        if (blocks.Count == MaximumBlocks)
            throw new InvalidDataException("Daily history block limit exceeded.");
        var bytes = compressor.Wrap(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
        blocks.Add(new(file.Position, bytes.Length, count, min, max, SHA256.HashData(bytes)));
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
        file.Write(data[header.Length..]);
        file.Flush(true);
        file.Dispose();
        return SHA256.HashData(data);
    }

    public void Dispose()
    {
        file.Dispose();
        compressor.Dispose();
        rows.Dispose();
        File.Delete(TemporaryPath);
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
    private int clockBlock = -1;
    private byte[] compressed = [];
    private byte[] decoded = [];
    private BinaryReader? clockRows;

    public IndexedHistoryFile(string path, FileKey key, byte[] expected)
    {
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
            index = ReadIndex(key.Header, expected);
            decoder = new Decompressor();
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private void ReadExactly(Span<byte> destination)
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

    private ReadOnlyMemory<byte> ReadIndex(byte[] header, byte[] expected)
    {
        Span<byte> footer = stackalloc byte[4];
        if (file.Length < header.Length + 4)
            throw new HistoryCacheException("Truncated header.");
        file.Position = file.Length - 4;
        ReadExactly(footer);
        int count = BinaryPrimitives.ReadInt32LittleEndian(footer);
        if (count is < 0 or > HistoryWriter.MaximumBlocks || file.Length < header.Length + Block.Size * count + 4)
            throw new HistoryCacheException("Invalid block count.");
        long indexStart = file.Length - Block.Size * count - 4;
        byte[] index = new byte[header.Length + Block.Size * count + 4];
        file.Position = 0;
        ReadExactly(index.AsSpan(0, header.Length));
        file.Position = indexStart;
        ReadExactly(index.AsSpan(header.Length));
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

    public void Validate(CancellationToken cancellation, Action<int> progress)
    {
        for (int i = 0; i < BlockCount; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            using var block = Read(Block.At(index, i));
            if (i % 128 == 0)
                progress(i + 1);
        }
    }

    private BinaryReader Read(Block block)
    {
        file.Position = block.Offset;
        // A file has a single sequential consumer. Rows own their values before
        // the next read, so only one compressed and one decoded block are live.
        if (compressed.Length < block.Bytes)
            compressed = new byte[block.Bytes];
        var bytes = compressed.AsSpan(0, block.Bytes);
        ReadExactly(bytes);
        if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(block.Hash.Span))
            throw new HistoryCacheException($"Block checksum mismatch at offset {block.Offset}.");
        int length = block.Count * rowSize;
        if (decoded.Length < length)
            decoded = new byte[length];
        var raw = decoded.AsSpan(0, length);
        try
        {
            if (decoder.Unwrap(bytes, raw) != raw.Length)
                throw new HistoryCacheException("Invalid decoded block length.");
        }
        catch (ZstdException ex)
        {
            throw new HistoryCacheException($"Invalid compressed block at offset {block.Offset}.", ex);
        }
        return new BinaryReader(new MemoryStream(decoded, 0, length, writable: false));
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
            input.BaseStream.Position = mid * rowSize;
            if (input.ReadInt64() <= limit)
                first = mid;
            else
                end = mid;
        }
        input.BaseStream.Position = first * rowSize;
        return new(Position(input), input.ReadUInt64(), input.ReadUInt64());
    }

    public IEnumerable<T> Rows<T>(ulong from, ulong to, Func<BinaryReader, T> decode,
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
                yield return decode(input);
        }
    }

    public static CandleVersion Minute(BinaryReader input) => new(input.ReadUInt64(), input.ReadInt64(),
        input.ReadUInt64(), input.ReadInt64(), input.ReadInt64(), input.ReadInt64(), input.ReadInt64(), input.ReadInt64(),
        input.ReadUInt64(), input.ReadUInt64());

    private static (ReplayPosition Position, ReplayPosition Visible, long Price, uint Quantity, OrderSide Side)
        Execution(BinaryReader input) =>
        (Position(input), Position(input), input.ReadInt64(), input.ReadUInt32(), (OrderSide)input.ReadByte());

    public static PublishedTrade Trade(BinaryReader input, uint instrument)
    {
        var row = Execution(input);
        return new(new(instrument, row.Position, row.Price, row.Quantity, row.Side), row.Visible);
    }

    public static CandlePrint Print(BinaryReader input)
    {
        var row = Execution(input);
        return new(row.Position.EventNanoseconds, row.Visible.Record, row.Price, row.Quantity);
    }

    private static ReplayPosition Position(BinaryReader input) => new(input.ReadInt64(), input.ReadUInt64(),
        input.ReadUInt64(), input.ReadUInt32(), input.ReadBoolean(), input.ReadBoolean());

    public void Dispose()
    {
        clockRows?.Dispose();
        file.Dispose();
        decoder.Dispose();
    }
}
