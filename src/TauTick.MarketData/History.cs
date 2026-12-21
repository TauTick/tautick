namespace TauTick.MarketData;

public sealed record HistoryOrigin(string Path, string Revision);

/// <summary>FirstDay preserves the start of the source selection when narrowing the exchange range.
/// Returned cursors bind the contract and the entire ordered selection. Omit SelectionRevision
/// only when specifying a new position against the current catalog. ExplicitSource
/// retains a single-file choice on a day with overlapping recordings.</summary>
public sealed record HistoryCursor(HistoryOrigin Origin, long Record, DateOnly? FirstDay = null,
    string? SelectionRevision = null, bool ExplicitSource = false);

/// <summary>Exchange-time range. AsOf selects a file-local event in the ordered recordings.
/// ThroughDay extends browsing to include later publications. AsOfRecord and SourcePath select one day.</summary>
public sealed record HistoryRequest(string Symbol, DateTimeOffset StartUtc, DateTimeOffset EndUtc,
    long? AsOfRecord = null, bool CheckIntegrity = false, string? SourcePath = null,
    HistoryCursor? AsOf = null, DateOnly? ThroughDay = null);

public sealed record HistorySegment(HistoryOrigin Origin, ulong DeclaredStart, ulong? DeclaredEnd,
    DateTimeOffset VerifiedUtc, ReplayPosition? AsOf, IReadOnlyList<TradeCoverageRange> Coverage,
    bool CacheHit, long OriginalBytesRead, string? Warning, int BlocksRead);

/// <summary>Path, revision, verification and position identify the cursor recording.
/// Coverage and I/O totals span the request. Segments are in publication order.</summary>
public sealed record HistorySource(string Path, string Symbol, uint InstrumentId, string Revision,
    DateTimeOffset VerifiedUtc, ReplayPosition? AsOf, IReadOnlyList<TradeCoverageRange> Coverage,
    bool CacheHit, long OriginalBytesRead, string? Warning)
{
    public IReadOnlyList<HistorySegment> Segments { get; init; } = [];
    public HistoryCursor Cursor { get; init; } = new(new(Path, Revision), AsOf?.Record ?? 0);
}

/// <summary>The last batch carries final diagnostics. Its rows can be empty for an empty
/// range or when a repair completes after the last matching row.</summary>
public sealed record HistoryBatch<T>(HistorySource Source, IReadOnlyList<T> Rows);

/// <summary>Read ordered daily segments for a single contract, capturing one cursor for all batches.
/// Bars return whole intersecting UTC intervals. Fifteen seconds uses executions, while
/// M1, M5, M15, M30, H1 and H4 use minute versions.</summary>
public interface IHistoryReader
{
    Task<HistoryBatch<PublishedTrade>> GetTradesAsync(HistoryRequest request, CancellationToken cancellation = default);
    Task<HistoryBatch<TimeBarInterval>> GetBarsAsync(HistoryRequest request, TimeSpan interval,
        CancellationToken cancellation = default);
    IAsyncEnumerable<HistoryBatch<PublishedTrade>> StreamTradesAsync(HistoryRequest request,
        int batchSize = 1024, CancellationToken cancellation = default);
    IAsyncEnumerable<HistoryBatch<TimeBarInterval>> StreamBarsAsync(HistoryRequest request, TimeSpan interval,
        int batchSize = 1024, CancellationToken cancellation = default);
}
