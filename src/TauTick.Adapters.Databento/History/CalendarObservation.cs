using DatabentoDotNet.Dbn;
using NodaTime;

namespace TauTick.Adapters.Databento;

internal readonly record struct CalendarResolution(DateOnly Month, bool Ambiguous, bool Provisional);

/// <summary>Minimal maturity evidence from one revision. Keep the publication
/// indexes out of the calendar snapshot. Never infer activity from a header.</summary>
internal readonly record struct CalendarObservation
{
    private readonly Interval window;
    private readonly ulong start;
    private readonly ulong? first, last;
    private readonly bool inspected;

    internal CalendarObservation(RecordingHeader header, RecordingFacts? facts)
    {
        window = FuturesContract.RecordingWindow(header.DeclaredStart, header.DeclaredEnd,
            facts?.FirstIndex, facts?.LastIndex, facts?.AllIndexed == true);
        first = facts?.FirstActivity;
        last = facts?.LastActivity;
        start = Math.Min(header.DeclaredStart, first ?? header.DeclaredStart);
        inspected = facts != null;
    }

    // Only called for one- and two-digit suffixes. Without a source-defined
    // expiration, adjacent occurrences bracket the possible lifetime.
    private DateOnly Candidate(string symbol)
    {
        var time = DbnTime.ToInstant(start);
        int from = time.InUtc().Year;
        for (int year = from; year <= from + 100; year++)
            if (FuturesContract.TryResolve(symbol, year, out var identity) &&
                !FuturesContract.AtOrAfterExpectedExpiry(symbol, identity.ContractMonth!.Value, time))
                return identity.ContractMonth.Value;
        throw new InvalidDataException($"No compatible expiry for {symbol}.");
    }

    internal static CalendarResolution Resolve(RecordedContract contract,
        CalendarObservation[] days, FuturesContract.Definition[] evidence, CancellationToken stop)
    {
        var definitions = new FuturesContract.HistoryDefinitions(contract, evidence);
        DateOnly? dated = null;
        foreach (var day in days)
        {
            stop.ThrowIfCancellationRequested();
            // Only the receive window can certify a tick. The resolver can still
            // identify a source-defined lifetime from a late exchange event.
            var (identity, _) = definitions.Resolve(day.window, day.first, day.last, stop, day.start,
                headerOnly: !day.inspected);
            if (identity.ContractMonth is not { } known) continue;
            if (dated.HasValue && dated != known)
                throw new InvalidDataException("The selected definitions identify different maturities.");
            dated = known;
        }

        // Each unchecked day is provisional. The full load repeats this with
        // live definitions, checked exchange events and their receipt cutoffs.
        var month = dated ?? days.MinBy(d => d.start).Candidate(contract.Symbol);
        var check = new FuturesContract.HistoryDefinitions(contract, evidence, month.Year);
        bool ambiguous = false;
        foreach (var day in days)
        {
            stop.ThrowIfCancellationRequested();
            if (dated == null && (day.inspected && day.first == null || day.Candidate(contract.Symbol) != month))
                ambiguous = true;
            if (!day.inspected) continue;
            check.Resolve(day.window, day.first, day.last, stop, day.start);
        }
        // One checked recording or an applicable definition anchors the whole range.
        return new(month, ambiguous, Provisional: dated == null && !days.Any(d => d.inspected));
    }
}
