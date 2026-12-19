using DatabentoDotNet.Dbn;
using NodaTime;
using ZstdSharp;

namespace TauTick.Adapters.Databento.Tests;

/// <summary>Invented prices, IDs and times written in DBN v3 wire order.</summary>
internal sealed class SyntheticMboFile : IDisposable
{
    public const byte Last = 0x80, Snapshot = 0x28, Gap = 0x04;
    public const ulong Time = 1_700_000_000_000_000_039;
    private readonly MemoryStream bytes = new();
    private readonly BinaryWriter writer;
    private uint recordCount;

    public SyntheticMboFile(ulong start = Time, bool singleContract = false, ulong? end = null, string symbol = "SYN",
        string other = "OTHER")
    {
        writer = new BinaryWriter(bytes, System.Text.Encoding.UTF8, leaveOpen: true);
        var date = DbnTime.ToInstant(start).InUtc().Date;
        var metadata = new Metadata
        {
            Version = 3, SymbolCstrLength = 71, Dataset = "GLBX.MDP3", Schema = Schema.Mbo,
            StypeIn = SType.RawSymbol, StypeOut = SType.InstrumentId, Start = start, End = end,
            Symbols = singleContract ? [symbol] : [symbol, other],
            Mappings = singleContract ? [Mapping(symbol, "7")] : [Mapping(symbol, "7"), Mapping(other, "8")]
        };
        writer.Write(MetadataEncoder.Encode(metadata));

        SymbolMapping Mapping(string symbol, string id) => new()
        {
            RawSymbol = symbol, Intervals = [new MappingInterval(date, date.PlusDays(1), id)]
        };
    }

    public void Row(char action, char side = 'N', ulong order = 0, decimal price = 0, uint size = 0,
        byte flags = Last, uint instrument = 7, byte channel = 0,
        ulong eventTime = Time - 200, ulong receiveTime = Time)
    {
        recordCount++;
        writer.Write((byte)14); // 56 bytes in units of four
        writer.Write((byte)0xA0);
        writer.Write((ushort)1);
        writer.Write(instrument);
        writer.Write(eventTime);
        writer.Write(order);
        writer.Write((long)(price * 1_000_000_000m));
        writer.Write(size);
        writer.Write(flags);
        writer.Write(channel);
        writer.Write((byte)action);
        writer.Write((byte)side);
        writer.Write(receiveTime);
        writer.Write(0);
        writer.Write(recordCount * 23); // sequence jumps in this extract
    }

    public byte[] Compress(bool partialRecord = false)
    {
        if (partialRecord)
            writer.Write((byte)14);
        using var compressor = new Compressor(1);
        return compressor.Wrap(bytes.ToArray()).ToArray();
    }

    public void Dispose()
    {
        writer.Dispose();
        bytes.Dispose();
    }
}
