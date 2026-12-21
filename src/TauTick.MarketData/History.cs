namespace TauTick.MarketData;

/// <summary>One UTC day. Null cursor browses the latest publication. Zero selects the empty history.</summary>
public sealed record HistoryRequest(string Symbol, DateTimeOffset StartUtc, DateTimeOffset EndUtc,
    long? AsOfRecord = null, bool CheckIntegrity = false, string? SourcePath = null);

public sealed record HistorySource(string Path, string Symbol, uint InstrumentId, string Revision,
    DateTimeOffset VerifiedUtc, ReplayPosition? AsOf, IReadOnlyList<TradeCoverageRange> Coverage,
    bool CacheHit, long OriginalBytesRead, string? Warning);

/// <summary>The last batch carries final diagnostics. Its rows can be empty for an empty
/// range or when a repair completes after the last matching row.</summary>
public sealed record HistoryBatch<T>(HistorySource Source, IReadOnlyList<T> Rows);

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
