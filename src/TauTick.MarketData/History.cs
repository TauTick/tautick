namespace TauTick.MarketData;

public sealed record HistoryOrigin(string Path, string Revision);

/// <summary>Ordered, immutable choices for a path-sensitive cursor, including earlier days.</summary>
public sealed class HistorySelection(IReadOnlyList<HistoryOrigin> origins) : IEquatable<HistorySelection>
{
    public IReadOnlyList<HistoryOrigin> Origins { get; } = Array.AsReadOnly(origins.ToArray());
    public bool Equals(HistorySelection? other) => other != null && Origins.SequenceEqual(other.Origins);
    public override bool Equals(object? obj) => Equals(obj as HistorySelection);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var origin in Origins) hash.Add(origin);
        return hash.ToHashCode();
    }
}

/// <summary>FirstDay preserves the start of the source selection when narrowing the exchange range.
/// Returned cursors bind the contract and the entire ordered selection. Omit SelectionRevision
/// only when specifying a new position against the current catalog. ExplicitSource
/// retains a single-file choice on a day with overlapping recordings.</summary>
public sealed record HistoryCursor(HistoryOrigin Origin, long Record, DateOnly? FirstDay = null,
    string? SelectionRevision = null, bool ExplicitSource = false, HistorySelection? Selection = null);

/// <summary>Exchange-time range. AsOf selects a file-local event in the ordered recordings.
/// ThroughDay extends browsing to include later publications. AsOfRecord and SourcePath select one day.</summary>
public sealed record HistoryRequest(string Symbol, DateTimeOffset StartUtc, DateTimeOffset EndUtc,
    long? AsOfRecord = null, bool CheckIntegrity = false, string? SourcePath = null,
    HistoryCursor? AsOf = null, DateOnly? ThroughDay = null, IReadOnlyList<string>? SourcePaths = null)
{
    /// <summary>Apply sibling contract evidence even to a single outright recording.</summary>
    public bool ResolveContract { get; init; }

    /// <summary>Reject a conflicting definition when preparing tick-dependent
    /// detail or verifying a bookmark against freshly resolved recordings.</summary>
    public decimal? ExpectedTickSize { get; init; }

    /// <summary>Use this local pin's saved contract evidence with its exact cursor.
    /// The cursor alone identifies recordings, not sibling instrument definitions.</summary>
    public string? PinName { get; init; }

    /// <summary>AsOf binds a full selection, including any terminal channel loss.
    /// Only honored at the final completed record of the verified selection.</summary>
    public bool IncludeTrailingNotices { get; init; }
}

public sealed record HistorySegment(HistoryOrigin Origin, ulong DeclaredStart, ulong? DeclaredEnd,
    DateTimeOffset VerifiedUtc, ReplayPosition? AsOf, IReadOnlyList<TradeCoverageRange> Coverage,
    bool CacheHit, long OriginalBytesRead, string? Warning, int BlocksRead)
{
    public ulong ExchangeWatermark { get; init; }
    public string SelectionReason { get; init; } = "";
    public string Series { get; init; } = "";
}

public sealed class BarContributors(IReadOnlyList<int> segments) : IEquatable<BarContributors>
{
    public IReadOnlyList<int> Segments { get; } = Array.AsReadOnly(segments.ToArray());
    public bool Equals(BarContributors? other) => other != null && Segments.SequenceEqual(other.Segments);
    public override bool Equals(object? obj) => Equals(obj as BarContributors);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (int index in Segments) hash.Add(index);
        return hash.ToHashCode();
    }
}

/// <summary>Path, revision, verification and position identify the cursor recording.
/// Coverage and I/O totals span the request. Segments are in publication order.</summary>
public sealed record HistorySource(string Path, string Symbol, uint InstrumentId, string Revision,
    DateTimeOffset VerifiedUtc, ReplayPosition? AsOf, IReadOnlyList<TradeCoverageRange> Coverage,
    bool CacheHit, long OriginalBytesRead, string? Warning)
{
    /// <summary>An explicit publication limit excludes even channel notices after the cursor.
    /// A complete recording can have a trailing gap after its last completed event.</summary>
    public bool IsCursorLimited { get; init; }
    public InstrumentIdentity? Contract { get; init; }
    /// <summary>A tick verified for part of the selection constrains overrides
    /// even when the contract tick is unknown for the selection as a whole.</summary>
    public decimal? TickConstraint { get; init; }
    public string? PinName { get; init; }
    public IReadOnlyList<HistorySegment> Segments { get; init; } = [];
    /// <summary>Recordings that supplied visible prints, independent of coverage or clock progress.</summary>
    public IEnumerable<HistorySegment> Contributors(TimeBarInterval bar) =>
        bar.Values == null ? [] : bar.Contributors?.Segments.Select(i => Segments[i]) ?? Segments;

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
