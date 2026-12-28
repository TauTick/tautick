using DatabentoDotNet.Dbn;
using NodaTime;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento;

public sealed record RecordedContract(string Symbol, uint Id)
{
    public override string ToString() => $"{Symbol} · {Id}";
}

public static class FuturesContract
{
    public static string? FriendlyName(string symbol)
    {
        if (!TryResolve(symbol, null, out _)) return null;
        int end = symbol.Length;
        while (char.IsAsciiDigit(symbol[end - 1])) end--;
        return symbol[..(end - 1)] switch
        {
            "ES" => "E-mini S&P 500", "MES" => "Micro E-mini S&P 500",
            "NQ" => "E-mini Nasdaq-100", "MNQ" => "Micro E-mini Nasdaq-100",
            "CL" => "Crude Oil", "GC" => "Gold", _ => null
        };
    }

    public static bool TryResolve(string symbol, int? year, out InstrumentIdentity instrument)
        => TryResolve(symbol, year, out instrument, out _);

    private static bool TryResolve(string symbol, int? year, out InstrumentIdentity instrument, out bool esOrNq)
    {
        instrument = new(symbol, "GLBX", InstrumentKind.GenericSymbol);
        esOrNq = false;
        int end = symbol.Length;
        while (end > 0 && char.IsAsciiDigit(symbol[end - 1])) end--;
        int digits = symbol.Length - end;
        int month = end > 0 ? "FGHJKMNQUVXZ".IndexOf(symbol[end - 1]) + 1 : 0;
        if (end < 2 || digits is not (1 or 2 or 4) || month == 0 ||
            symbol.AsSpan(0, end - 1).ContainsAnyExcept("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789")) return false;
        int suffix = int.Parse(symbol.AsSpan(end), System.Globalization.CultureInfo.InvariantCulture);
        if (digits == 4) year ??= suffix;
        // CME outright futures rules 35802.C (ES) and 35902.C (NQ).
        esOrNq = symbol.AsSpan(0, end - 1) is "ES" or "NQ";
        decimal? productTick = esOrNq ? 0.25m : null;
        if (year is null)
        {
            instrument = new(symbol, "GLBX", InstrumentKind.GenericSymbol, tickSize: productTick);
            return true;
        }
        if (year is < 1 or > 9999 || year % (digits switch { 1 => 10, 2 => 100, _ => 10000 }) != suffix) return false;
        instrument = new(symbol, "GLBX", InstrumentKind.DatedContract, new DateOnly(year.Value, month, 1), productTick);
        return true;
    }

    /// <summary>Reject reuse of an abbreviated year code across a possible maturity.
    /// This does not assign a contract year from the recording dates.</summary>
    public static bool CrossesPossibleMaturity(string symbol, Instant first, Instant last)
    {
        for (int year = first.InUtc().Year; year <= last.InUtc().Year; year++)
        {
            if (!TryResolve(symbol, year, out var candidate, out var esOrNq)) continue;
            var limit = MissingExpirationLimit(candidate.ContractMonth!.Value, esOrNq);
            if (first < limit && limit <= last) return true;
        }
        return false;
    }

    internal static bool CrossesEarlierMaturity(string symbol, Instant first, DateOnly maturity) =>
        CrossesPossibleMaturity(symbol, first, new LocalDate(maturity.Year, maturity.Month, 1).AtMidnight().InUtc().ToInstant());

    internal static bool AtOrAfterExpectedExpiry(string symbol, DateOnly maturity, Instant time)
    {
        TryResolve(symbol, maturity.Year, out _, out bool esOrNq);
        return time >= MissingExpirationLimit(maturity, esOrNq);
    }

    public static Interval RecordingWindow(ulong start, ulong? end, CachedRecording? recording)
        => RecordingWindow(start, end, recording?.FirstFileIndexNanoseconds, recording?.LastFileIndexNanoseconds,
            recording?.AllRecordsIndexed == true);

    internal static Interval RecordingWindow(ulong start, ulong? end, ulong? firstIndex, ulong? lastIndex, bool allIndexed)
    {
        var from = DbnTime.ToInstant(Math.Min(start, firstIndex ?? start));
        var last = DbnTime.ToInstant(Math.Max(start, lastIndex ?? start)) + Duration.Epsilon;
        if (end is { } declared) return new(from, Instant.Max(DbnTime.ToInstant(declared), last));
        if (allIndexed && lastIndex.HasValue) return new(from, last);
        // A missing receive index can follow every observed index in this daily extract.
        return new(from, from.InUtc().Date.PlusDays(1).AtMidnight().InUtc().ToInstant());
    }

    // Without a recording window sibling definitions can resolve the maturity only.
    public static InstrumentIdentity Resolve(RecordedContract contract, string? inputPath, int? verifiedYear,
        CancellationToken stop) => Resolve(contract, inputPath, verifiedYear, stop, null);

    public static InstrumentIdentity Resolve(RecordedContract contract, string? inputPath, int? verifiedYear,
        CancellationToken stop, Interval? recording)
        => Resolve(contract, inputPath, verifiedYear, stop, recording, out _);

    public static InstrumentIdentity Resolve(RecordedContract contract, string? inputPath, int? verifiedYear,
        CancellationToken stop, Interval? recording, out bool missingYearOnly)
    {
        missingYearOnly = false;
        bool outright = TryResolve(contract.Symbol, verifiedYear, out var identity);
        if (!outright && verifiedYear.HasValue) throw new InvalidDataException("The saved maturity conflicts with the selected contract.");
        if (!outright || inputPath is null) return identity;
        stop.ThrowIfCancellationRequested();
        var definitions = new List<Definition>();
        bool complete;
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(inputPath))!;
            complete = ReadDirectory(directory, contract, identity.ContractMonth, recording, definitions, stop);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return definitions.Count == 0 ? identity : new(identity.Symbol, identity.Venue, identity.Kind, identity.ContractMonth);
        }
        var resolved = ResolveDefinitions(identity, definitions, complete, recording, stop);
        missingYearOnly = resolved.MissingYearOnly;
        return resolved.Instrument;
    }

    /// <summary>One read-only set of matching definitions shared by all days in a selection.</summary>
    public sealed class HistoryDefinitions
    {
        private readonly List<Definition> matches = [];
        private readonly bool complete = true;
        private readonly InstrumentIdentity product;
        private readonly bool hasDeclaredYear;
        public RecordedContract Contract { get; }

        private HistoryDefinitions(RecordedContract contract)
        {
            Contract = contract;
            if (!TryResolve(contract.Symbol, null, out product))
                throw new InvalidDataException($"Expected an outright futures contract for {contract}.");
        }

        internal HistoryDefinitions(RecordedContract contract, IEnumerable<Definition> evidence, int? declaredYear = null) : this(contract)
        {
            matches.AddRange(evidence);
            hasDeclaredYear = declaredYear.HasValue;
            if (declaredYear.HasValue && !TryResolve(contract.Symbol, declaredYear, out product))
                throw new InvalidDataException("The declared year conflicts with the contract symbol.");
        }

        public HistoryDefinitions(RecordedContract contract, IEnumerable<string> recordingPaths, CancellationToken stop)
            : this(contract)
        {
            var directories = recordingPaths.Select(p => Path.GetDirectoryName(Path.GetFullPath(p))!).Distinct();
            foreach (var directory in directories)
            {
                stop.ThrowIfCancellationRequested();
                try
                {
                    complete &= ReadDirectory(directory, contract, product.ContractMonth, null, matches, stop);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidDataException($"Cannot check instrument definitions in {directory}.", ex);
                }
            }
        }

        /// <summary>ApplicableTick can rule out a combination even when the instrument
        /// has no certified tick covering the whole recording.</summary>
        public (InstrumentIdentity Instrument, decimal? ApplicableTick) Resolve(
            ulong start, ulong? end, CachedRecording recording, CancellationToken stop)
            => Resolve(RecordingWindow(start, end, recording), recording.FirstSelectedEventNanoseconds,
                recording.LastSelectedEventNanoseconds, stop);

        internal (InstrumentIdentity Instrument, decimal? ApplicableTick) Resolve(
            Interval window, ulong? firstActivity, ulong? lastActivity, CancellationToken stop, ulong? calendarStart = null,
            bool headerOnly = false)
        {
            // A definition beside any selected file is evidence for this contract. Apply
            // the same receipt cutoff as a single-file lookup, even on a daily cache hit.
            var definitions = matches.Where(d => d.Received is null || d.Received < window.End).ToArray();
            if (hasDeclaredYear && product.ContractMonth is { } declared)
            {
                var start = window.Start;
                if (calendarStart is { } nanos)
                {
                    // A header can begin at expiry while a late print belongs to the previous
                    // contract. Check the supplied year without changing the tick's receive window.
                    var earliest = DbnTime.ToInstant(nanos);
                    if (CrossesEarlierMaturity(Contract.Symbol, earliest, declared))
                        throw new InvalidDataException($"Selected activity or coverage conflicts with the declared maturity for {Contract}.");
                    // A snapshot alone cannot establish a late exchange event for an
                    // abbreviated code. Its recording start must fit the supplied lifetime.
                    if (firstActivity == null && TryResolve(Contract.Symbol, null, out var raw) && raw.ContractMonth == null &&
                        !WithinLifetime(Contract.Symbol, declared, definitions, earliest, earliest))
                        throw new InvalidDataException($"Cannot verify the declared maturity for {Contract} without exchange activity.");
                    start = Instant.Min(start, earliest);
                }
                if (definitions.Any(d => d.Month is { } month && month != declared && !d.Deleted && d.Overlaps(start, window.End)))
                    throw new InvalidDataException($"Instrument definitions conflict with the declared maturity for {Contract}.");
            }
            // Before the first decode only a matching definition covering the
            // header can identify a lifetime. Recheck against the actual event on open.
            Instant? lifetimeStart = calendarStart is { } startTime ? DbnTime.ToInstant(firstActivity ?? startTime) : null;
            var (identity, missingYearOnly, ticks) = ResolveDefinitions(product, definitions, complete, window, stop, lifetimeStart, headerOnly);
            if (ticks.Conflicting)
                throw new InvalidDataException($"Conflicting tick sizes for {Contract}. Check the local instrument definitions.");
            if (identity.ContractMonth is not { } month)
            {
                if (!missingYearOnly)
                    throw new InvalidDataException($"Cannot verify one maturity for {Contract}. Check the local instrument definitions.");
            }
            else if (firstActivity is { } first && lastActivity is { } last &&
                !WithinLifetime(Contract.Symbol, month, definitions, DbnTime.ToInstant(first), DbnTime.ToInstant(last)))
                throw new InvalidDataException($"Selected activity falls outside the maturity lifetime for {Contract}.");
            return (identity, ticks.Increment ?? identity.TickSize);
        }
    }

    private static bool ReadDirectory(string directory, RecordedContract contract, DateOnly? knownMonth,
        Interval? recording, List<Definition> definitions, CancellationToken stop)
    {
        bool complete = true;
        foreach (var path in Directory.EnumerateFiles(directory))
        {
            stop.ThrowIfCancellationRequested();
            if (!IsDefinition(path)) continue;
            int firstMatch = definitions.Count;
            try
            {
                using var input = File.OpenRead(path);
                ReadDefinitions(input, contract, knownMonth, recording, definitions, stop);
            }
            catch (Exception ex) when (ex is DbnDecodeException or ZstdSharp.ZstdException or InvalidDataException
                or IOException or UnauthorizedAccessException)
            {
                // A decoded update can contradict a constant tick even if later bytes fail.
                // Keep the matches for their own maturity and time without certifying from this file.
                complete = false;
                for (int i = firstMatch; i < definitions.Count; i++)
                    definitions[i] = definitions[i] with { IncompleteFile = true };
            }
        }
        return complete;
    }

    private readonly record struct TickEvidence(decimal? Increment, bool Conflicting)
    {
        public TickEvidence Include(decimal? value) => value is null ? this :
            new(Increment ?? value, Conflicting || Increment.HasValue && Increment != value);
    }

    private static (InstrumentIdentity Instrument, bool MissingYearOnly, TickEvidence Ticks) ResolveDefinitions(
        InstrumentIdentity identity, IReadOnlyList<Definition> definitions, bool complete, Interval? recording,
        CancellationToken stop, Instant? lifetimeStart = null, bool headerOnly = false)
    {
        if (definitions.Count == 0)
            return (identity, complete && identity.ContractMonth is null, default);
        var maturities = definitions.GroupBy(d => d.Month);
        DateOnly? month = identity.ContractMonth;
        decimal? tick = null;
        TickEvidence evidence = default;
        if (recording is { } window)
        {
            var candidates = maturities.Select(group => (Month: group.Key, State: DuringRecording(group, window, stop)))
                .Where(candidate => candidate.State.Possible).ToArray();
            if (candidates.Length == 1)
            {
                if (candidates[0].State.IdentifiesMonth) month ??= candidates[0].Month;
                tick = candidates[0].State.Tick;
            }
            else if (candidates.Length == 0)
            {
                // A definition received after expiration has no effective tick segment.
                // Its lifetime can still identify the first exchange event, wherever
                // the receive window starts. WithinLifetime checks subsequent activity.
                var lifetimes = lifetimeStart is { } first
                    ? definitions.Where(d => d.Overlaps(first, first + Duration.Epsilon)).ToArray() : [];
                if (lifetimes.Length == 0)
                {
                    var overlapping = definitions.Where(d => d.Overlaps(window.Start, window.End)).ToArray();
                    // An unchecked header can precede activation. A single compatible
                    // lifetime reported after expiry must await the actual exchange
                    // event. A decoded snapshot without activity gets no such deferral.
                    if (overlapping.Length == 0 || headerOnly &&
                        overlapping.All(d => d.Month.HasValue && !d.Deleted && !d.IncompleteFile && !d.InvalidLifetime &&
                            d.Activation > window.Start && d.Received >= d.End && d.Month == overlapping[0].Month))
                        return (identity, complete && identity.ContractMonth is null, default);
                }
                var months = lifetimes.Select(d => d.Month).Distinct().ToArray();
                if (months.Length == 1 && lifetimes.Any(d => !d.Deleted && !d.IncompleteFile && !d.InvalidLifetime))
                    month ??= months[0];
            }
            // A malformed candidate can prevent tick certification, but cannot erase
            // the increments for a month already established by the raw symbol.
            if (month.HasValue)
                evidence = candidates.FirstOrDefault(c => c.Month == month).State.Evidence;
        }
        else
        {
            var months = maturities.Select(group => group.Key).ToArray();
            if (months.Length == 1 && definitions.Any(d => !d.IncompleteFile)) month ??= months[0];
        }
        return (new(identity.Symbol, identity.Venue, month.HasValue ? InstrumentKind.DatedContract : identity.Kind, month, tick),
            false, evidence);
    }

    internal sealed record Definition(Instant? Received, DateOnly? Month, Instant? Activation, Instant? End,
        bool InvalidLifetime, bool Deleted, decimal? Tick)
    {
        public bool IncompleteFile { get; init; }

        public bool Overlaps(Instant start, Instant end) =>
            InvalidLifetime || !(Activation >= end || End <= start);

        public bool Covers(Instant start, Instant end) => !InvalidLifetime && !(Activation > start || End < end);
    }

    private static bool WithinLifetime(string symbol, DateOnly month, IReadOnlyList<Definition> definitions,
        Instant first, Instant last)
    {
        var updates = definitions.Where(d => d.Month == month).GroupBy(d => d.Received).OrderBy(g => g.Key).ToArray();
        if (updates.Length == 0)
        {
            return !AtOrAfterExpectedExpiry(symbol, month, last);
        }

        // The first definition can identify a lifetime even if it arrived too late
        // to certify the opening tick. Amendments supersede it at their receive time.
        var until = last + Duration.Epsilon;
        for (int i = 0; i < updates.Length; i++)
        {
            var from = i == 0 ? first : Instant.Max(first, updates[i].Key!.Value);
            var to = i + 1 == updates.Length ? until : Instant.Min(until, updates[i + 1].Key!.Value);
            if (from < to && updates[i].Any(d => d.Deleted || !d.Covers(from, to))) return false;
        }
        return true;
    }

    private static (bool Possible, bool IdentifiesMonth, decimal? Tick, TickEvidence Evidence) DuringRecording(
        IEnumerable<Definition> maturity, Interval window, CancellationToken stop)
    {
        bool possible = false;
        bool identifiesMonth = false;
        bool continuous = true;
        TickEvidence evidence = default;
        // Walk backwards so each update has an exact exclusive end: the next
        // update for this maturity. Same-time records must agree in any file order.
        var end = window.End;
        foreach (var update in maturity.GroupBy(d => d.Received).OrderByDescending(group => group.Key))
        {
            stop.ThrowIfCancellationRequested();
            if (update.Key is not { } received)
            {
                foreach (var unknown in update.Where(d => d.Overlaps(window.Start, window.End)))
                {
                    if (unknown.Month is null || !unknown.Deleted)
                    {
                        possible = true;
                        identifiesMonth |= !unknown.IncompleteFile;
                        evidence = evidence.Include(unknown.Tick);
                    }
                    continuous = false;
                }
                continue;
            }
            if (end == window.Start) continue; // Older, superseded opening states.
            var start = Instant.Max(window.Start, received);
            foreach (var definition in update)
            {
                if ((definition.Month is null || !definition.Deleted) && definition.Overlaps(start, end))
                {
                    possible = true;
                    identifiesMonth |= !definition.IncompleteFile;
                    evidence = evidence.Include(definition.Tick);
                }
                continuous &= !definition.IncompleteFile && definition.Tick.HasValue && definition.Covers(start, end);
            }
            end = start;
        }
        bool certified = continuous && !evidence.Conflicting && end == window.Start;
        return (possible, identifiesMonth, certified ? evidence.Increment : null, evidence);
    }

    internal static bool IsDefinition(string path) =>
        path.EndsWith("definition.dbn.zst", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith("definition.dbn", StringComparison.OrdinalIgnoreCase);

    internal static void ReadDefinitions(Stream input, RecordedContract contract, DateOnly? knownMonth,
        Interval? recording, List<Definition> matches, CancellationToken stop)
    {
        using var decoder = new DbnDecoder(input, leaveOpen: true);
        if (decoder.Metadata?.Dataset != "GLBX.MDP3" || decoder.Metadata.Schema != Schema.Definition) return;
        while (decoder.TryNextRecord(out var record))
        {
            stop.ThrowIfCancellationRequested();
            if (!record.TryGet(out InstrumentDefMsg def) || def.Header.PublisherId != 1 ||
                def.Header.InstrumentId != contract.Id || def.RawSymbol.ToString() != contract.Symbol) continue;
            Instant? received = DbnTime.TryToInstant(def.TsRecv, out var at) ? at : null;
            if (recording is { } window && received >= window.End) continue;
            bool validMaturity = TryResolve(contract.Symbol, def.MaturityYear, out var candidate, out var esOrNq) &&
                candidate.ContractMonth?.Month == def.MaturityMonth;
            if (validMaturity && knownMonth.HasValue && knownMonth != candidate.ContractMonth) continue;
            Instant? activation = DbnTime.TryToInstant(def.Activation, out var active) ? active : null;
            Instant? expiration = DbnTime.TryToInstant(def.Expiration, out var expiry) ? expiry : null;
            var end = expiration;
            if (end is null && validMaturity && candidate.ContractMonth is { } month)
                end = MissingExpirationLimit(month, esOrNq);
            matches.Add(new(received, validMaturity ? candidate.ContractMonth : null, activation, end, activation >= expiration,
                def.SecurityUpdateAction == SecurityUpdateAction.Delete, validMaturity ? ConstantTick(def) : null));
        }
    }

    private static Instant MissingExpirationLimit(DateOnly month, bool esOrNq)
    {
        if (esOrNq)
        {
            // CME 35802.G/35803.A and 35902.G/35903.A. Holidays can move termination earlier.
            var friday = LocalDate.FromYearMonthWeekAndDay(month.Year, month.Month, 3, IsoDayOfWeek.Friday);
            return friday.At(new LocalTime(9, 30)).InZoneStrictly(DateTimeZoneProviders.Tzdb["America/New_York"]).ToInstant();
        }
        // Without a product rule or source expiration, carry this definition only through
        // its stated contract month. An explicit source lifetime can cover a later recording.
        if (month.Year == 9999 && month.Month == 12) return Instant.MaxValue;
        return new LocalDate(month.Year, month.Month, 1).PlusMonths(1).AtMidnight().InUtc().ToInstant();
    }

    private static decimal? ConstantTick(in InstrumentDefMsg def)
    {
        if (def.SecurityUpdateAction is not (SecurityUpdateAction.Add or SecurityUpdateAction.Modify) ||
            def.InstrumentClass != InstrumentClass.Future || def.LegCount != 0 ||
            def.SecurityType.ToString() is not ("" or "FUT") || def.TickRule != byte.MaxValue ||
            def.MinPriceIncrement is <= 0 or DbnConstants.UndefPrice) return null;
        return (decimal)def.MinPriceIncrement / DbnConstants.FixedPriceScale;
    }
}
