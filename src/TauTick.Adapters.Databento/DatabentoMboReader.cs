using System.Globalization;
using DatabentoDotNet.Dbn;
using DatabentoDotNet.Dbn.Publishers;
using TauTick.MarketData;
using ZstdSharp;
using DbnAction = DatabentoDotNet.Dbn.Action;

namespace TauTick.Adapters.Databento;

/// <summary>Sequential reader for a local Zstandard-compressed GLBX.MDP3 MBO daily extract.
/// The caller owns the input. Record numbers count all instruments in the original file.</summary>
public sealed class DatabentoMboReader : IOrderBookSource
{
    private readonly DecompressionStream input;
    private readonly byte[] buffer;
    private readonly int recordSize;
    private readonly bool tsOut;
    private byte? selectedChannel;
    private int offset;
    private int length;

    public string Symbol { get; }
    public uint InstrumentId { get; }
    public long RecordsRead { get; private set; }

    public DatabentoMboReader(Stream compressed, string? symbol = null)
    {
        input = new DecompressionStream(compressed, checkEndOfStream: true, leaveOpen: true);
        try
        {
            var metadata = MetadataDecoder.Decode(input);
            (Symbol, InstrumentId) = ResolveInstrument(metadata, symbol);
            tsOut = metadata.TsOut;
            recordSize = MboMsg.WireSize + (tsOut ? sizeof(ulong) : 0);
            buffer = new byte[recordSize * 1024];
        }
        catch
        {
            input.Dispose();
            throw;
        }
    }

    public bool TryRead(out OrderBookUpdate update)
    {
        while (true)
        {
            if (offset == length)
            {
                length = input.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                offset = 0;
                if (length == 0)
                {
                    update = default;
                    return false;
                }
            }
            if (length - offset < recordSize)
                throw new InvalidDataException($"Truncated MBO record {RecordsRead + 1}. Depth at EOF is unavailable.");

            var record = new RecordRef(buffer.AsSpan(offset, recordSize), tsOut);
            if (!record.TryGet(out MboMsg mbo) || record.SizeInBytes != recordSize)
                throw new InvalidDataException($"Expected a full MBO record at {RecordsRead + 1}.");
            offset += recordSize;
            RecordsRead++;
            if (mbo.Header.PublisherId != (ushort)Publisher.GlbxMdp3Glbx)
                throw new InvalidDataException($"Unexpected publisher at record {RecordsRead}.");
            if (mbo.Header.InstrumentId != InstrumentId)
            {
                // A channel gap also affects this book when another instrument carries the flag.
                // Its F_LAST still belongs exclusively to the instrument on the wire.
                if (mbo.ChannelId == selectedChannel && mbo.Flags.HasFlag(FlagSet.MaybeBadBook))
                {
                    update = new OrderBookUpdate(InstrumentId, Position(mbo, RecordsRead), OrderAction.GapNotice,
                        OrderSide.None, 0, 0, 0, EndsEvent: false, HasGap: true);
                    return true;
                }
                continue;
            }

            selectedChannel = mbo.ChannelId;
            update = Normalize(mbo, RecordsRead);
            return true;
        }
    }

    public void Dispose() => input.Dispose();

    private static (string, uint) ResolveInstrument(Metadata metadata, string? symbol)
    {
        if (metadata.Dataset != "GLBX.MDP3" || metadata.Schema != Schema.Mbo
            || metadata.StypeIn != SType.RawSymbol || metadata.StypeOut != SType.InstrumentId)
            throw new InvalidDataException("Expected GLBX.MDP3 MBO with raw-symbol to instrument-ID mappings.");
        if (!DbnTime.TryToInstant(metadata.Start, out var start))
            throw new InvalidDataException("The file has no UTC start date for symbol mapping.");

        var date = start.InUtc().Date;
        if (metadata.End is { } end && (end <= metadata.Start || DbnTime.ToInstant(end - 1).InUtc().Date != date))
            throw new InvalidDataException("Select an MBO file covering a single UTC day.");
        var contracts = (from mapping in metadata.Mappings
                         where symbol is null || symbol == mapping.RawSymbol
                         from interval in mapping.Intervals
                         where interval.StartDate <= date && date < interval.EndDate
                         select (mapping.RawSymbol, interval.Symbol)).Distinct().ToArray();
        if (contracts.Length != 1 || !uint.TryParse(contracts[0].Symbol, NumberStyles.None,
                CultureInfo.InvariantCulture, out var id))
            throw new InvalidDataException("Expected one mapped contract for the UTC day. Select it with --symbol.");
        return (contracts[0].RawSymbol, id);
    }

    private static OrderBookUpdate Normalize(in MboMsg mbo, long record)
    {
        if ((mbo.Flags & (FlagSet.Tob | FlagSet.Mbp)) != 0)
            throw new InvalidDataException($"Record {record} contains aggregated depth instead of individual orders.");
        var action = mbo.Action switch
        {
            DbnAction.Add => OrderAction.Add,
            DbnAction.Modify => OrderAction.Modify,
            DbnAction.Cancel => OrderAction.Cancel,
            DbnAction.Clear => OrderAction.Clear,
            DbnAction.Trade => OrderAction.Trade,
            DbnAction.Fill => OrderAction.Fill,
            DbnAction.None => OrderAction.None,
            _ => throw new InvalidDataException($"Unknown order action at record {record}.")
        };
        var side = mbo.Side switch
        {
            Side.Bid => OrderSide.Bid,
            Side.Ask => OrderSide.Ask,
            Side.None => OrderSide.None,
            _ => throw new InvalidDataException($"Unknown order side at record {record}.")
        };
        if (action is OrderAction.Add or OrderAction.Modify or OrderAction.Cancel && mbo.Price == DbnConstants.UndefPrice)
            throw new InvalidDataException($"Missing resting price at record {record}.");
        return new OrderBookUpdate(mbo.Header.InstrumentId, Position(mbo, record), action, side, mbo.OrderId,
            mbo.Price, mbo.Size, mbo.Flags.HasFlag(FlagSet.Last), mbo.Flags.HasFlag(FlagSet.MaybeBadBook));
    }

    private static ReplayPosition Position(in MboMsg mbo, long record) => new(record, mbo.Header.TsEvent, mbo.TsRecv,
        mbo.Sequence, mbo.Flags.HasFlag(FlagSet.Snapshot), mbo.Flags.HasFlag(FlagSet.BadTsRecv));
}
