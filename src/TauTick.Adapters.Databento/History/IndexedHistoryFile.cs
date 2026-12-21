using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using TauTick.MarketData;
using ZstdSharp;

namespace TauTick.Adapters.Databento;

// The catalog holds the SHA-256 of the fixed header and complete index. Each index
// entry includes the hash of one compressed block. No untrusted allocation sizes.
internal sealed record Block(long Offset, int Bytes, int Count, ulong Min, ulong Max, byte[] Hash);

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

    public void Minute(CandleVersion version)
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
            writer.Write(b.Hash);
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
    private readonly Block[] blocks;
    private readonly Decompressor decoder;
    private readonly int rowSize;
    private Block? clockBlock;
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
            blocks = ReadIndex(key.Header, expected);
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

    private Block[] ReadIndex(byte[] header, byte[] expected)
    {
        Span<byte> footer = stackalloc byte[4];
        if (file.Length < header.Length + 4)
            throw new HistoryCacheException("Truncated header.");
        file.Position = file.Length - 4;
        ReadExactly(footer);
        int count = BinaryPrimitives.ReadInt32LittleEndian(footer);
        if (count is < 0 or > HistoryWriter.MaximumBlocks || file.Length < header.Length + 64 * count + 4)
            throw new HistoryCacheException("Invalid block count.");
        long indexStart = file.Length - 64 * count - 4;
        byte[] index = new byte[header.Length + 64 * count + 4];
        file.Position = 0;
        ReadExactly(index.AsSpan(0, header.Length));
        file.Position = indexStart;
        ReadExactly(index.AsSpan(header.Length));
        if (!index.AsSpan(0, header.Length).SequenceEqual(header) || !SHA256.HashData(index).SequenceEqual(expected))
            throw new HistoryCacheException("Header or index checksum mismatch.");
        using var reader = new BinaryReader(new MemoryStream(index));
        reader.BaseStream.Position = header.Length;
        var result = new Block[count];
        long next = header.Length;
        for (int i = 0; i < count; i++)
        {
            var b = new Block(reader.ReadInt64(), reader.ReadInt32(), reader.ReadInt32(),
                reader.ReadUInt64(), reader.ReadUInt64(), reader.ReadBytes(32));
            if (b.Offset != next || b.Bytes is <= 0 or > HistoryWriter.MaximumBytes
                || b.Count is <= 0 or > 4096 || b.Max < b.Min)
                throw new HistoryCacheException("Invalid block bounds.");
            next += b.Bytes;
            result[i] = b;
        }
        if (next != indexStart)
            throw new HistoryCacheException("Invalid cache file length.");
        return result;
    }

    public void Validate(CancellationToken cancellation, Action<int> progress)
    {
        for (int i = 0; i < blocks.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            using var block = Read(blocks[i]);
            if (i % 128 == 0)
                progress(i + 1);
        }
    }

    private BinaryReader Read(Block block)
    {
        file.Position = block.Offset;
        var bytes = new byte[block.Bytes];
        ReadExactly(bytes);
        if (!SHA256.HashData(bytes).SequenceEqual(block.Hash))
            throw new HistoryCacheException($"Block checksum mismatch at offset {block.Offset}.");
        byte[] raw = new byte[block.Count * rowSize];
        try
        {
            if (decoder.Unwrap(bytes, raw) != raw.Length)
                throw new HistoryCacheException("Invalid decoded block length.");
        }
        catch (ZstdException ex)
        {
            throw new HistoryCacheException($"Invalid compressed block at offset {block.Offset}.", ex);
        }
        return new BinaryReader(new MemoryStream(raw));
    }

    public bool HasRows => blocks.Length != 0;

    public HistoryClock At(long? requested)
    {
        long limit = requested ?? long.MaxValue;
        var block = blocks.LastOrDefault(b => b.Min <= (ulong)limit);
        if (requested > (long)(blocks.LastOrDefault()?.Max ?? 0))
            throw new ArgumentOutOfRangeException(nameof(requested), "Cannot query beyond the published cursor.");
        if (block == null)
            return default;
        // Adjacent candles often need the same clock block. Keep just that block
        // and find the last completed record at or before each publication limit.
        if (block != clockBlock)
        {
            clockRows?.Dispose();
            clockRows = Read(block);
            clockBlock = block;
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
        Action<int> progress, CancellationToken cancellation)
    {
        int read = 0;
        foreach (var block in blocks)
        {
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

    public static PublishedTrade Trade(BinaryReader input, uint instrument)
    {
        var position = Position(input);
        var visible = Position(input);
        return new(new(instrument, position, input.ReadInt64(), input.ReadUInt32(), (OrderSide)input.ReadByte()), visible);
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
