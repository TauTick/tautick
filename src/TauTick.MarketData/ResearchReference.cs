using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace TauTick.MarketData;

/// <summary>Normalized instrument evidence retained independently of provider files and catalogs.</summary>
public sealed record ResearchDefinition(string? Received, DateOnly? Month, string? Activation, string? End,
    bool InvalidLifetime, bool Deleted, decimal? Tick, bool IncompleteFile);

public sealed record ResearchSegment(int Ordinal, string Revision, ulong DeclaredStart, ulong? DeclaredEnd,
    InstrumentIdentity Instrument, IReadOnlyList<TradeCoverageRange> Coverage);

/// <summary>Portable v1 identity. Coverage describes the selected inputs, not the saved event.</summary>
public sealed record ResearchDataset(int Version, string Provider, string Dataset, string Schema,
    string TimestampSemantics, int NormalizationVersion, int CoveragePolicyVersion,
    string Symbol, uint InstrumentId, int? DeclaredContractYear, DateTimeOffset StartUtc, DateTimeOffset EndUtc,
    IReadOnlyList<ResearchDefinition> Definitions, IReadOnlyList<ResearchSegment> Segments,
    IReadOnlyList<TradeCoverageRange> Coverage, IReadOnlyList<TradeCoverageRange> Gaps)
{
    public const string Clocks = "unix-ns;exchange=bar-membership;receive=extract-index;order=segment,record;publish=completed-event";

    public string ComputeId()
    {
        Validate();
        using var buffer = new MemoryStream();
        using var w = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
        void Text(string? value)
        {
            if (value == null) { w.Write(-1); return; }
            var bytes = Encoding.UTF8.GetBytes(value);
            w.Write(bytes.Length);
            w.Write(bytes);
        }
        void Ranges(IReadOnlyList<TradeCoverageRange> ranges)
        {
            w.Write(ranges.Count);
            foreach (var range in ranges) { w.Write(range.StartNanoseconds); w.Write(range.EndNanoseconds); }
        }
        Text("TauTick.ResearchDataset"); w.Write(Version);
        Text(Provider); Text(Dataset); Text(Schema); Text(TimestampSemantics);
        w.Write(NormalizationVersion); w.Write(CoveragePolicyVersion);
        Text(Symbol); w.Write(InstrumentId); w.Write(DeclaredContractYear ?? 0); w.Write(StartUtc.UtcTicks); w.Write(EndUtc.UtcTicks);
        w.Write(Definitions.Count);
        foreach (var d in Definitions)
        {
            Text(d.Received); Text(d.Month?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Text(d.Activation); Text(d.End); w.Write(d.InvalidLifetime); w.Write(d.Deleted);
            Text(d.Tick?.ToString("G29", CultureInfo.InvariantCulture)); w.Write(d.IncompleteFile);
        }
        w.Write(Segments.Count);
        foreach (var s in Segments)
        {
            w.Write(s.Ordinal); Text(s.Revision); w.Write(s.DeclaredStart);
            w.Write(s.DeclaredEnd.HasValue); if (s.DeclaredEnd.HasValue) w.Write(s.DeclaredEnd.Value);
            Text(s.Instrument.Symbol); Text(s.Instrument.Venue); w.Write((int)s.Instrument.Kind);
            Text(s.Instrument.ContractMonth?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Text(s.Instrument.TickSize?.ToString("G29", CultureInfo.InvariantCulture)); Ranges(s.Coverage);
        }
        Ranges(Coverage); Ranges(Gaps);
        w.Flush();
        return Convert.ToHexString(SHA256.HashData(buffer.ToArray()));
    }

    public void Validate()
    {
        if (Version != 1 || NormalizationVersion != 2 || CoveragePolicyVersion != 1
            || Provider != "Databento" || Dataset != "GLBX.MDP3" || Schema != "mbo/dbn"
            || TimestampSemantics != Clocks)
            throw new NotSupportedException("Unsupported research dataset version or semantics.");
        if (string.IsNullOrWhiteSpace(Symbol) || InstrumentId == 0 || StartUtc >= EndUtc
            || StartUtc < DateTimeOffset.UnixEpoch || DeclaredContractYear is < 1 or > 9999 || Definitions == null || Segments == null || Segments.Count == 0)
            throw new InvalidDataException("Invalid research dataset.");
        var from = checked((ulong)(StartUtc.UtcTicks - DateTimeOffset.UnixEpoch.Ticks) * 100);
        var to = checked((ulong)(EndUtc.UtcTicks - DateTimeOffset.UnixEpoch.Ticks) * 100);
        void Ranges(IReadOnlyList<TradeCoverageRange> ranges)
        {
            if (ranges == null) throw new InvalidDataException("Missing research ranges.");
            ulong previous = from;
            foreach (var r in ranges)
            {
                if (r == null || r.StartNanoseconds < previous || r.EndNanoseconds > to)
                    throw new InvalidDataException("Research ranges must be ordered within the selected interval.");
                previous = r.EndNanoseconds;
            }
        }
        if (Definitions.Any(d => d == null)) throw new InvalidDataException("Invalid definition evidence.");
        for (int i = 0; i < Segments.Count; i++)
        {
            var s = Segments[i];
            if (s == null || s.Ordinal != i || !IsDigest(s.Revision) || s.Instrument == null
                || s.Instrument.Symbol != Symbol || s.Instrument.Kind != InstrumentKind.DatedContract
                || s.Instrument.ContractMonth != Segments[0].Instrument.ContractMonth
                || DeclaredContractYear.HasValue && s.Instrument.ContractMonth?.Year != DeclaredContractYear
                || i > 0 && s.DeclaredStart / HistoryProjection.Day <= Segments[i - 1].DeclaredStart / HistoryProjection.Day)
                throw new InvalidDataException("Invalid ordered research source or dated contract.");
            Ranges(s.Coverage);
        }
        Ranges(Coverage); Ranges(Gaps);
        var combined = Coverage.Concat(Gaps).OrderBy(r => r.StartNanoseconds).ToArray();
        ulong end = from;
        foreach (var r in combined)
        {
            if (r.StartNanoseconds != end) throw new InvalidDataException("Coverage and gaps must partition the interval.");
            end = r.EndNanoseconds;
        }
        if (end != to) throw new InvalidDataException("Incomplete coverage and gap declaration.");
    }

    internal static bool IsDigest(string? text) => text is { Length: 64 }
        && text.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');
}

public sealed record ResearchEvent(string DatasetId, int SegmentOrdinal, ReplayPosition Position);
public sealed record ResearchObservation(string Description, long VisibleTradeCount, long VisibleTradeVolume);

/// <summary>One immutable saved observation. No local paths or cache identifiers are required to inspect it.</summary>
public sealed record ResearchReference(int Version, ResearchDataset Dataset, ResearchEvent Event,
    ResearchObservation Observation)
{
    public void Validate()
    {
        if (Version != 1) throw new NotSupportedException($"Unsupported research reference version {Version}.");
        if (Dataset == null || Event == null || Observation == null || Observation.Description == null
            || Observation.VisibleTradeCount < 0 || Observation.VisibleTradeVolume < 0)
            throw new InvalidDataException("Invalid research reference.");
        if (Event.DatasetId != Dataset.ComputeId()) throw new InvalidDataException("Research dataset ID does not match its manifest.");
        if (Event.SegmentOrdinal < 0 || Event.SegmentOrdinal >= Dataset.Segments.Count || Event.Position.Record <= 0)
            throw new InvalidDataException("Invalid research event position.");
    }
}
