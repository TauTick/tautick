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
    private readonly CancellationToken cancellation;
    private readonly byte[] buffer;
    private readonly int recordSize;
    private const ulong NanosecondsPerDay = 86_400_000_000_000;
    private readonly ulong utcDay;
    private readonly bool tsOut;
    private readonly Dictionary<byte, ReplayPosition> initialChannelGaps = [];
    private byte? selectedChannel;
    private int offset;
    private int length;
    private ulong coverageThrough;
    private ulong eventTime;
    private bool coverageGapPending;
    private ulong coverageRecoveryAfter;

    public string Symbol { get; }
    internal bool HasSingleContract { get; }
    internal ulong? FirstFileIndexNanoseconds { get; private set; }
    internal ulong? LastFileIndexNanoseconds { get; private set; }
    internal ulong? FirstSelectedEventNanoseconds { get; private set; }
    internal ulong? LastSelectedEventNanoseconds { get; private set; }
    internal bool AllRecordsIndexed { get; private set; } = true;
    public uint InstrumentId { get; }
    public DateTimeOffset DayStartUtc { get; }
    public long RecordsRead { get; private set; }

    public DatabentoMboReader(Stream compressed, string? symbol = null, int bufferRecords = 1024,
        CancellationToken cancellation = default, uint? instrumentId = null)
    {
        if (bufferRecords <= 0 || bufferRecords > 1_048_576)
            throw new ArgumentOutOfRangeException(nameof(bufferRecords));
        this.cancellation = cancellation;
        input = new DecompressionStream(compressed, checkEndOfStream: true, leaveOpen: true);
        try
        {
            var metadata = MetadataDecoder.Decode(input);
            var contracts = Contracts(metadata);
            var selected = contracts.Where(c => (symbol is null || c.Symbol == symbol)
                && (instrumentId is null || c.Id == instrumentId)).ToArray();
            if (selected.Length != 1)
                throw new InvalidDataException("Expected one mapped contract for the UTC day. Select it with --symbol.");
            (Symbol, InstrumentId) = selected[0];
            HasSingleContract = contracts.Length == 1;
            utcDay = metadata.Start / NanosecondsPerDay;
            DayStartUtc = DateTimeOffset.UnixEpoch.AddDays(utcDay);
            coverageThrough = metadata.Start;
            tsOut = metadata.TsOut;
            recordSize = MboMsg.WireSize + (tsOut ? sizeof(ulong) : 0);
            buffer = new byte[recordSize * bufferRecords];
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
            cancellation.ThrowIfCancellationRequested();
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
            // The DBN MBO file index is receive time, including for other instruments.
            // An exchange event can belong to an earlier UTC date and still arrive in this file.
            if (mbo.IndexTs == DbnConstants.UndefTimestamp || mbo.Flags.HasFlag(FlagSet.BadTsRecv))
                AllRecordsIndexed = false;
            if (mbo.IndexTs != DbnConstants.UndefTimestamp)
            {
                if (mbo.IndexTs / NanosecondsPerDay != utcDay)
                    throw new InvalidDataException($"Select an MBO file covering a single UTC day. Record {RecordsRead} has a receive time outside that day.");
                FirstFileIndexNanoseconds = Math.Min(FirstFileIndexNanoseconds ?? mbo.IndexTs, mbo.IndexTs);
                LastFileIndexNanoseconds = Math.Max(LastFileIndexNanoseconds ?? 0, mbo.IndexTs);
            }
            if (mbo.Header.InstrumentId != InstrumentId)
            {
                // A channel gap also affects this book when another instrument carries the flag.
                // Its F_LAST still belongs exclusively to the instrument on the wire.
                if (selectedChannel is null && mbo.Flags.HasFlag(FlagSet.MaybeBadBook))
                {
                    var gap = Position(mbo, RecordsRead);
                    if (!initialChannelGaps.TryGetValue(mbo.ChannelId, out var previous)
                        || CoverageTime(gap) >= CoverageTime(previous))
                        initialChannelGaps[mbo.ChannelId] = gap;
                }
                if (mbo.ChannelId == selectedChannel && mbo.Flags.HasFlag(FlagSet.MaybeBadBook))
                {
                    MarkCoverageGap(Position(mbo, RecordsRead));
                    update = new OrderBookUpdate(InstrumentId, Position(mbo, RecordsRead), OrderAction.GapNotice,
                        OrderSide.None, 0, 0, 0, EndsEvent: false, HasGap: true);
                    return true;
                }
                continue;
            }

            if (selectedChannel is null)
            {
                if (initialChannelGaps.TryGetValue(mbo.ChannelId, out var gap))
                    MarkCoverageGap(gap);
                initialChannelGaps.Clear();
            }
            selectedChannel = mbo.ChannelId;
            update = Normalize(mbo, RecordsRead);
            update = WithTradeCoverage(update);
            return true;
        }
    }

    public void Dispose() => input.Dispose();

    private OrderBookUpdate WithTradeCoverage(OrderBookUpdate update)
    {
        if (update.HasGap)
            MarkCoverageGap(update.Position);
        if (!update.Position.IsSnapshot && update.Position.EventNanoseconds != ulong.MaxValue)
        {
            // Only selected rows pass here. Other instruments' gap notices affect coverage
            // but cannot establish contract activity. Unfinished events fail the import.
            ulong time = update.Position.EventNanoseconds;
            FirstSelectedEventNanoseconds = Math.Min(FirstSelectedEventNanoseconds ?? time, time);
            LastSelectedEventNanoseconds = Math.Max(LastSelectedEventNanoseconds ?? time, time);
            eventTime = Math.Max(eventTime, time);
        }
        if (!update.EndsEvent)
            return update;

        // A gap conservatively leaves the entire span since the preceding boundary uncovered.
        // A subsequent continuous event can certify new coverage; depth initialization is separate.
        TradeCoverageRange? coverage = !coverageGapPending && eventTime > coverageThrough
            ? new TradeCoverageRange(coverageThrough, eventTime) : null;
        if (eventTime > coverageThrough && (!coverageGapPending || eventTime >= coverageRecoveryAfter))
        {
            coverageThrough = eventTime;
            coverageGapPending = false;
        }
        // Snapshots and older timestamps cannot establish the post-gap boundary.
        eventTime = 0;
        return update with { TradeCoverage = coverage };
    }

    private void MarkCoverageGap(ReplayPosition position)
    {
        coverageGapPending = true;
        coverageRecoveryAfter = Math.Max(coverageRecoveryAfter, Math.Max(coverageThrough, eventTime));
        coverageRecoveryAfter = Math.Max(coverageRecoveryAfter, CoverageTime(position));
        eventTime = 0;
    }

    private static ulong CoverageTime(ReplayPosition position) =>
        !position.IsSnapshot && position.EventNanoseconds != ulong.MaxValue ? position.EventNanoseconds : 0;

    public static (RecordedContract[] Contracts, ulong Start, ulong? End) ReadHeader(Stream compressed)
    {
        using var input = new DecompressionStream(compressed, leaveOpen: true);
        var metadata = MetadataDecoder.Decode(input);
        return (Contracts(metadata), metadata.Start, metadata.End);
    }

    private static RecordedContract[] Contracts(Metadata metadata)
    {
        if (metadata.Dataset != "GLBX.MDP3" || metadata.Schema != Schema.Mbo
            || metadata.StypeIn != SType.RawSymbol || metadata.StypeOut != SType.InstrumentId)
            throw new InvalidDataException("Expected GLBX.MDP3 MBO with raw-symbol to instrument-ID mappings.");
        if (!DbnTime.TryToInstant(metadata.Start, out var start))
            throw new InvalidDataException("The file has no UTC start date for symbol mapping.");

        var date = start.InUtc().Date;
        if (metadata.End is { } end && (end <= metadata.Start || DbnTime.ToInstant(end - 1).InUtc().Date != date))
            throw new InvalidDataException("Select an MBO file covering a single UTC day.");
        var mapped = (from mapping in metadata.Mappings
                      from interval in mapping.Intervals
                      where interval.StartDate <= date && date < interval.EndDate
                      select (mapping.RawSymbol, interval.Symbol)).Distinct().ToArray();
        if (mapped.Any(m => string.IsNullOrWhiteSpace(m.RawSymbol)))
            throw new InvalidDataException("Invalid mapped raw symbol. Check the recording's contract mappings.");
        return mapped.Select(m => uint.TryParse(m.Symbol, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? new RecordedContract(m.RawSymbol, id) : throw new InvalidDataException("Invalid mapped instrument ID.")).ToArray();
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
        TradePrint? trade = null;
        if (action == OrderAction.Trade && !mbo.Flags.HasFlag(FlagSet.Snapshot))
        {
            if (mbo.Price == DbnConstants.UndefPrice || mbo.Size == 0 || mbo.Header.TsEvent == ulong.MaxValue)
                throw new InvalidDataException($"Invalid trade at record {record}.");
            trade = new TradePrint(mbo.Header.InstrumentId, Position(mbo, record), mbo.Price, mbo.Size, side);
        }
        return new OrderBookUpdate(mbo.Header.InstrumentId, Position(mbo, record), action, side, mbo.OrderId,
            mbo.Price, mbo.Size, mbo.Flags.HasFlag(FlagSet.Last), mbo.Flags.HasFlag(FlagSet.MaybeBadBook), trade);
    }

    private static ReplayPosition Position(in MboMsg mbo, long record) => new(record, mbo.Header.TsEvent, mbo.TsRecv,
        mbo.Sequence, mbo.Flags.HasFlag(FlagSet.Snapshot), mbo.Flags.HasFlag(FlagSet.BadTsRecv));
}
