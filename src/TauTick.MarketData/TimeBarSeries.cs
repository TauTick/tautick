namespace TauTick.MarketData;

public enum TradeCoverageStatus { Missing, Partial, Complete }

/// <summary>No prices are invented for empty intervals. Volume zero is known only with
/// complete coverage. IsClosed describes clock progress; IsComplete also requires coverage.</summary>
public sealed record TimeBarInterval(DateTimeOffset StartUtc, TimeSpan Interval, Bar? Values,
    TradeCoverageStatus Coverage, bool IsClosed, long? CorrectionRecord)
{
    /// <summary>Qualifies CorrectionRecord when reading multiple recordings.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public HistoryOrigin? CorrectionOrigin { get; init; }
    /// <summary>Zero-based source segment indexes for prices and volume in a multi-recording bar.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public BarContributors? Contributors { get; init; }
    public bool IsComplete => IsClosed && Coverage == TradeCoverageStatus.Complete;
    public bool IsKnownQuiet => Values is null && Coverage == TradeCoverageStatus.Complete;
    public long? Volume => Values?.Volume ?? (IsKnownQuiet ? 0L : null);
}

/// <summary>Owned, cursor-limited series. All intervals share exchange time, UTC alignment,
/// the session source, and the no-invented-price empty interval policy.</summary>
public sealed class TimeBarSeries
{
    internal TimeBarSeries(string symbol, uint instrumentId, ReplayPosition? asOf,
        TimeSpan interval, IEnumerable<TimeBarInterval> bars)
    {
        Symbol = symbol;
        InstrumentId = instrumentId;
        AsOf = asOf;
        Interval = interval;
        Bars = Array.AsReadOnly(bars.ToArray());
    }

    public Guid SessionId { get; internal init; }
    public string Symbol { get; }
    public uint InstrumentId { get; }
    public ReplayPosition? AsOf { get; }
    public TimeSpan Interval { get; }
    public IReadOnlyList<TimeBarInterval> Bars { get; }

    /// <summary>Project priced intervals into the existing chart/study contract. Coverage and
    /// finalization remain on this series; BarDataset alone does not describe them.</summary>
    public BarDataset? ToBarDataset(InstrumentIdentity instrument, DataSourceIdentity source)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        ArgumentNullException.ThrowIfNull(source);
        if (instrument.Symbol != Symbol || (source.InstrumentId is not null
            && source.InstrumentId != InstrumentId.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            throw new ArgumentException("Dataset identity must match the session instrument.");
        var priced = Bars.Where(item => item.Values is not null).Select(item => item.Values!).ToArray();
        return priced.Length == 0 ? null : new BarDataset(instrument, source, priced);
    }
}
