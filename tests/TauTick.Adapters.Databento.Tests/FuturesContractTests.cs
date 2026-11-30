using System.Buffers.Binary;
using System.Runtime.InteropServices;
using DatabentoDotNet.Dbn;
using ZstdSharp;

namespace TauTick.Adapters.Databento.Tests;

public sealed class FuturesContractTests
{
    [Theory]
    [InlineData("match.definition.dbn.zst", "conflict.definition.dbn.zst")]
    [InlineData("match.definition.DBN.ZST", "conflict.definition.dbn.zst")]
    [InlineData("match.definition.dbn.zst", "conflict.Definition.DbN")]
    public void SiblingDefinitionMustAgreeOnPublisherSymbolIdAndMaturity(string match, string conflict)
    {
        var dir = Directory.CreateTempSubdirectory();
        var input = Path.Combine(dir.FullName, "invented.mbo.dbn.zst");
        try
        {
            var contract = new RecordedContract("ESH1", 7);
            File.WriteAllBytes(Path.Combine(dir.FullName, "truncated.definition.dbn.zst"), [0x28, 0xb5, 0x2f]);
            Write("other.definition.dbn.zst", 8, "ESH1", 2031);
            Write("venue.definition.dbn.zst", 7, "ESH1", 2031, publisher: 2);
            Write("symbol.definition.dbn.zst", 7, "NQH1", 2031);
            Assert.Null(FuturesContract.Resolve(contract, input, null, TestContext.Current.CancellationToken).ContractMonth);
            Write(match, 7, "ESH1", 2031);
            Assert.Equal(new DateOnly(2031, 3, 1), FuturesContract.Resolve(contract, input, null, TestContext.Current.CancellationToken).ContractMonth);
            Write(conflict, 7, "ESH1", 2021);
            Assert.Null(FuturesContract.Resolve(contract, input, null, TestContext.Current.CancellationToken).ContractMonth);
        }
        finally { dir.Delete(true); }

        void Write(string name, uint id, string raw, ushort year, ushort publisher = 1)
        {
            var metadata = MetadataEncoder.Encode(new Metadata
            {
                Version = 3, Dataset = "GLBX.MDP3", Schema = Schema.Definition, SymbolCstrLength = 71,
                StypeIn = SType.RawSymbol, StypeOut = SType.InstrumentId, Start = 1_609_113_600_000_000_000
            });
            var record = new byte[InstrumentDefMsg.WireSize];
            record[0] = checked((byte)(record.Length / 4));
            record[1] = (byte)RType.InstrumentDef;
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(2), publisher);
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(4), id);
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(Offset(nameof(InstrumentDefMsg.MaturityYear))), year);
            record[Offset(nameof(InstrumentDefMsg.MaturityMonth))] = 3;
            System.Text.Encoding.ASCII.GetBytes(raw, record.AsSpan(Offset(nameof(InstrumentDefMsg.RawSymbol))));
            using var compressor = new Compressor(1);
            byte[] bytes = [.. metadata, .. record];
            if (name.EndsWith(".zst", StringComparison.OrdinalIgnoreCase)) bytes = compressor.Wrap(bytes).ToArray();
            File.WriteAllBytes(Path.Combine(dir.FullName, name), bytes);
        }
        static int Offset(string field) => (int)Marshal.OffsetOf<InstrumentDefMsg>(field);
    }
}
