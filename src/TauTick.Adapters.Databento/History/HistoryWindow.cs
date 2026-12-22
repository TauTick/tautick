using TauTick.MarketData;

namespace TauTick.Adapters.Databento;

// Receive days span the entire request, including days that can publish late
// corrections. Only exchange times within the requested sessions contribute.
internal sealed class HistoryWindow
{
    private readonly (ulong Start, ulong End)[]? sessions;
    private readonly bool checkIntegrity;
    public ulong From { get; }
    public ulong To { get; }
    public long FirstReceiveDay { get; init; }

    public HistoryWindow(HistoryRequest request, TimeSpan? interval, TradingSession[]? included)
    {
        (From, To) = HistoryProjection.Range(request, interval);
        checkIntegrity = request.CheckIntegrity;
        FirstReceiveDay = (long)(From / HistoryProjection.Day);
        sessions = included?.Select(s => (HistoryProjection.Nanos(s.StartUtc), HistoryProjection.Nanos(s.EndUtc))).ToArray();
    }

    // The calendar returns ordered, non-overlapping sessions.
    private int FirstEndingAfter(ulong start)
    {
        int low = 0, high = sessions!.Length;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (sessions[middle].End <= start) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    public ulong Overlap(ulong start, ulong end)
    {
        start = Math.Max(From, start);
        end = Math.Min(To, end);
        if (start >= end) return 0;
        if (sessions == null) return end - start;
        ulong total = 0;
        for (int i = FirstEndingAfter(start); i < sessions.Length && sessions[i].Start < end; i++)
            total += Math.Min(sessions[i].End, end) - Math.Max(sessions[i].Start, start);
        return total;
    }

    public ulong DeclaredOverlap(RecordingHeader header) => Overlap(header.DeclaredStart, header.DeclaredEnd ??
        (header.DeclaredStart / HistoryProjection.Day + 1) * HistoryProjection.Day);

    private bool IncludesDay(RecordingHeader header)
    {
        ulong day = header.DeclaredStart / HistoryProjection.Day * HistoryProjection.Day;
        return Overlap(day, day + HistoryProjection.Day) != 0;
    }

    // Before the clock is known, stage a possible dependency in the same decode.
    public bool CanStageSeries(RecordingHeader header, long? limit) =>
        (checkIntegrity || limit != 0) && IncludesDay(header);

    // Ranking, eviction protection, publication and execution must agree.
    // Integrity checks include the whole requested series on an in-range day,
    // even at record zero. Cross-day prints can still require other days.
    public bool NeedsSeries(RecordingHeader header, RecordingFacts? facts, string series, long? limit) =>
        checkIntegrity && IncludesDay(header) ||
        facts != null && HasPrints(facts, series, limit ?? long.MaxValue);

    private bool HasPrints(RecordingFacts facts, string series, long record)
    {
        if (sessions == null) return facts.HasPrints(series, record, From, To);
        bool fine = series == "trades" && facts.FirstPrint15 != null;
        var first = fine ? facts.FirstPrint15! : facts.FirstPrint;
        ulong width = fine ? HistoryProjection.FifteenSeconds : HistoryProjection.Minute;
        return first.Any(print => print.Value <= record && Overlap(print.Key, print.Key + width) != 0);
    }

    public IReadOnlyList<TradeCoverageRange> VisibleCoverage(RecordingFacts facts, HistoryClock clock)
    {
        var visible = HistoryProjection.VisibleCoverage(facts.Coverage, clock, From, To);
        if (sessions == null || visible.Count == 0) return visible;
        var clipped = new List<TradeCoverageRange>();
        foreach (var range in visible)
        {
            for (int i = FirstEndingAfter(range.StartNanoseconds); i < sessions.Length && sessions[i].Start < range.EndNanoseconds; i++)
                clipped.Add(new(Math.Max(range.StartNanoseconds, sessions[i].Start), Math.Min(range.EndNanoseconds, sessions[i].End)));
        }
        return clipped.AsReadOnly();
    }
}
