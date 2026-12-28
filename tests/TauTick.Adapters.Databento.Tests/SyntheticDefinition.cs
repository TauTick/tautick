using System.Buffers.Binary;
using System.Runtime.InteropServices;
using DatabentoDotNet.Dbn;
using ZstdSharp;

namespace TauTick.Adapters.Databento.Tests;

/// <summary>One invented outright instrument definition, encoded in DBN v3 wire units.</summary>
internal static class SyntheticDefinition
{
    internal static void Write(string path, string symbol, uint id, ushort year, byte month, ulong received,
        long rawTick, byte rule = byte.MaxValue, ushort publisher = 1, string dataset = "GLBX.MDP3",
        ulong expiration = ulong.MaxValue, char instrumentClass = 'F', char action = 'A', ushort legCount = 0, string securityType = "FUT",
        ulong activation = ulong.MaxValue)
    {
        var metadata = MetadataEncoder.Encode(new Metadata
        {
            Version = 3, Dataset = dataset, Schema = Schema.Definition, SymbolCstrLength = 71,
            StypeIn = SType.RawSymbol, StypeOut = SType.InstrumentId, Start = received
        });
        var record = new byte[InstrumentDefMsg.WireSize];
        record[0] = checked((byte)(record.Length / 4));
        record[1] = (byte)RType.InstrumentDef;
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(2), publisher);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(4), id);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(8), received);
        BinaryPrimitives.WriteUInt64LittleEndian(Field(nameof(InstrumentDefMsg.TsRecv)), received);
        BinaryPrimitives.WriteUInt64LittleEndian(Field(nameof(InstrumentDefMsg.Activation)), activation);
        BinaryPrimitives.WriteUInt64LittleEndian(Field(nameof(InstrumentDefMsg.Expiration)), expiration);
        BinaryPrimitives.WriteInt64LittleEndian(Field(nameof(InstrumentDefMsg.MinPriceIncrement)), rawTick);
        BinaryPrimitives.WriteUInt16LittleEndian(Field(nameof(InstrumentDefMsg.MaturityYear)), year);
        Field(nameof(InstrumentDefMsg.MaturityMonth))[0] = month;
        BinaryPrimitives.WriteUInt16LittleEndian(Field(nameof(InstrumentDefMsg.LegCount)), legCount);
        Field(nameof(InstrumentDefMsg.TickRule))[0] = rule;
        Field(nameof(InstrumentDefMsg.RawInstrumentClass))[0] = (byte)instrumentClass;
        Field(nameof(InstrumentDefMsg.RawSecurityUpdateAction))[0] = (byte)action;
        System.Text.Encoding.ASCII.GetBytes(securityType, Field(nameof(InstrumentDefMsg.SecurityType)));
        System.Text.Encoding.ASCII.GetBytes(symbol, Field(nameof(InstrumentDefMsg.RawSymbol)));
        byte[] bytes = [.. metadata, .. record];
        using var compressor = new Compressor(1);
        if (path.EndsWith(".zst", StringComparison.OrdinalIgnoreCase)) bytes = compressor.Wrap(bytes).ToArray();
        File.WriteAllBytes(path, bytes);

        Span<byte> Field(string name) => record.AsSpan((int)Marshal.OffsetOf<InstrumentDefMsg>(name));
    }
}
