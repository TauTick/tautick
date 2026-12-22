using System.Runtime.CompilerServices;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento;

public sealed partial class LocalMarketData
{
    private sealed record Leg(InstrumentIdentity Contract, TradingSession[] Sessions, DateOnly? ThroughDay = null)
    {
        public HistoryPlan? Reservation { get; set; }
        public ulong EarliestPendingDay { get; set; }
        public HistoryRequest Request => new(Contract.Symbol, Sessions[0].StartUtc, Sessions[^1].EndUtc,
            ThroughDay: ThroughDay);
    }

    private Task ReserveLegs(Leg[] legs, TimeSpan? interval, HistoryLease lifetime, CancellationToken token)
    {
        if (legs.Length < 2) return Task.CompletedTask;
        // A build for one contract can evict another contract's only offline
        // copy. Reserve every selection before preparing or streaming any leg.
        return Task.Run(() =>
        {
            // Receive order can lead as well as lag exchange time. Search the
            // same receive days for every leg, but retain its own session filter.
            long firstDay = (long)(HistoryProjection.Nanos(legs[0].Sessions[0].StartUtc) / HistoryProjection.Day);
            foreach (var leg in legs)
            {
                token.ThrowIfCancellationRequested();
                var request = leg.Request;
                var window = new HistoryWindow(request, interval, leg.Sessions) { FirstReceiveDay = firstDay };
                var plan = new HistoryPlan(root) { ReservedWindow = window };
                lifetime.OnRelease(plan.Dispose);
                Reserve(plan, request, interval, window, token);
                leg.Reservation = plan;
            }

            // The first recording of a later contract can precede that of
            // an intervening contract. Bound the entire unopened suffix.
            ulong earliest = ulong.MaxValue;
            for (int i = legs.Length - 1; i >= 0; i--)
            {
                var header = legs[i].Reservation!.Loads[0].Header;
                earliest = Math.Min(earliest, header.DeclaredStart / HistoryProjection.Day);
                legs[i].EarliestPendingDay = earliest;
            }
        }, token);
    }

    private static IEnumerable<Leg> Legs(ExchangeCalendar calendar, DateOnly first, DateOnly endExclusive,
        IReadOnlyList<FuturesRoll> schedule, DateOnly? throughDay)
    {
        if (schedule.Count == 0 || schedule[0].EffectiveDate > first)
            throw new ArgumentException("A rollover schedule must cover the first trading date.");
        var rolls = schedule.ToArray();
        var contracts = new List<InstrumentIdentity>();
        string? root = null;
        foreach (var roll in rolls)
        {
            if (!FuturesContract.TryResolve(roll.Symbol, roll.ContractYear, out var contract)
                || contract.Kind != InstrumentKind.DatedContract)
                throw new ArgumentException($"Expected a dated contract for {roll.Symbol}.");
            var product = roll.Symbol.TrimEnd("0123456789".ToCharArray())[..^1];
            root ??= product;
            if (root != product || contracts.Count > 0 && (roll.EffectiveDate <= rolls[contracts.Count - 1].EffectiveDate
                || contract.ContractMonth <= contracts[^1].ContractMonth))
                throw new ArgumentException("Rolls must advance trading dates and maturities for one futures product.");
            contracts.Add(contract);
        }
        // Rolls change which contract supplies a session, never the publication
        // horizon. A correction to an old leg can arrive in a later leg's file.
        var included = calendar.Sessions(first, endExclusive).ToArray();
        if (included.Length == 0) yield break;
        var last = included[^1].EndUtc.AddTicks(-1);
        if (throughDay < DateOnly.FromDateTime(last.Date))
            throw new ArgumentException("The publication horizon must include the final session.", nameof(throughDay));
        throughDay ??= DateOnly.FromDateTime(last.AddMinutes(1).Date);
        int index = 0;
        var sessions = new List<TradingSession>();
        foreach (var session in included)
        {
            while (index + 1 < rolls.Length && rolls[index + 1].EffectiveDate <= session.TradingDate)
            {
                if (sessions.Count != 0) yield return new(contracts[index], sessions.ToArray(), throughDay);
                sessions.Clear();
                index++;
            }
            sessions.Add(session);
        }
        if (sessions.Count != 0) yield return new(contracts[index], sessions.ToArray(), throughDay);
    }

    /// <summary>Daily bars use unadjusted prices and the calendar's actual UTC bounds.
    /// Each leg captures its own ordered sources and completed-event cursor.</summary>
    public async IAsyncEnumerable<HistoryBatch<SessionBar>> StreamDailyBarsAsync(ExchangeCalendar calendar,
        DateOnly first, DateOnly endExclusive, IReadOnlyList<FuturesRoll> schedule,
        [EnumeratorCancellation] CancellationToken cancellation = default, DateOnly? throughDay = null)
    {
        var legs = Legs(calendar, first, endExclusive, schedule, throughDay).ToArray();
        using var lifetime = new HistoryLease();
        await ReserveLegs(legs, TimeSpan.FromMinutes(1), lifetime, cancellation).ConfigureAwait(false);
        foreach (var leg in legs)
        {
            await foreach (var batch in Daily(leg, leg.Request, cancellation)) yield return batch;
        }
    }

    public Task<HistoryBatch<SessionBar>> GetSessionBarAsync(TradingSession session, HistoryRequest request,
        int contractYear, CancellationToken cancellation = default)
    {
        if (session.StartUtc.Offset != TimeSpan.Zero || session.EndUtc.Offset != TimeSpan.Zero
            || request.StartUtc != session.StartUtc || request.EndUtc != session.EndUtc ||
            !FuturesContract.TryResolve(request.Symbol, contractYear, out var contract))
            throw new ArgumentException("Expected the session's exact interval and a dated contract.");
        return Collect(Daily(new(contract, [session]), request, cancellation));
    }

    private IAsyncEnumerable<HistoryBatch<SessionBar>> Daily(Leg leg, HistoryRequest request, CancellationToken token)
    {
        foreach (var s in leg.Sessions)
            if (s.StartUtc.UtcTicks % TimeSpan.TicksPerMinute != 0 || s.EndUtc.UtcTicks % TimeSpan.TicksPerMinute != 0)
                throw new ArgumentException("Session bar boundaries must be minute aligned.");
        return Stream(request, TimeSpan.FromMinutes(1), 1, Project, token,
            contractYear: leg.Contract.ContractMonth!.Value.Year, reservation: leg.Reservation, sessions: leg.Sessions);

        IEnumerable<SessionBar> Project(HistoryLoad[] loads, IReadOnlyList<TradeCoverageRange> coverage, ulong _, ulong __)
        {
            foreach (var s in leg.Sessions)
            {
                token.ThrowIfCancellationRequested();
                var start = HistoryProjection.Nanos(s.StartUtc);
                var end = HistoryProjection.Nanos(s.EndUtc);
                var segments = loads.Select(l => new CandleSegment(l.Origin, l.Clock, l.Facts.Boundary,
                    l.CandleVersions(start, end))).ToArray();
                var bar = HistoryProjection.Bars(segments, coverage, start, end, s.EndUtc - s.StartUtc).Single();
                // A definition can establish the maturity without certifying a
                // constant tick. Never restore the symbol fallback in that case.
                var inputs = bar.Contributors?.Segments.Select(i => loads[i]) ?? loads.Where(l =>
                    loads.Length == 1 || l.Coverage.Any(r => r.StartNanoseconds < end && r.EndNanoseconds > start)
                    || l.Header.DeclaredStart < end && (l.Header.DeclaredEnd ??
                        (l.Header.DeclaredStart / HistoryProjection.Day + 1) * HistoryProjection.Day) > start);
                var identities = inputs.Select(l => l.Contract).Distinct().ToArray();
                var contract = identities.Length == 1 ? identities[0] : new InstrumentIdentity(leg.Contract.Symbol,
                    leg.Contract.Venue, leg.Contract.Kind, leg.Contract.ContractMonth);
                yield return new(s, contract, bar);
            }
        }
    }

    /// <summary>Filter one source-ordered scan per contract. Late prints retain their
    /// original position even when they belong to an earlier trading date.</summary>
    public async IAsyncEnumerable<HistoryBatch<SessionTrade>> StreamSessionTradesAsync(ExchangeCalendar calendar,
        DateOnly first, DateOnly endExclusive, IReadOnlyList<FuturesRoll> schedule, int batchSize = 1024,
        [EnumeratorCancellation] CancellationToken cancellation = default, DateOnly? throughDay = null)
    {
        if (batchSize is < 1 or > 65_536) throw new ArgumentOutOfRangeException(nameof(batchSize));
        var legs = Legs(calendar, first, endExclusive, schedule, throughDay).ToArray();
        using var lifetime = new HistoryLease();
        await ReserveLegs(legs, null, lifetime, cancellation).ConfigureAwait(false);
        using var scheduleReader = legs.AsEnumerable().GetEnumerator();
        bool more = scheduleReader.MoveNext();
        var active = new List<LegReader>();
        // Records are comparable only within one recording. Assign different
        // recordings on one receive day their first appearance in the roll plan.
        var order = new Dictionary<string, (ulong Day, int Rank)>();
        try
        {
            while (more || active.Count != 0)
            {
                cancellation.ThrowIfCancellationRequested();
                var head = active.MinBy(r => r.Position);
                ulong until = more ? scheduleReader.Current.EarliestPendingDay : ulong.MaxValue;
                if (more && (head == null || until <= head.Position.Day))
                {
                    var reader = new LegReader(Read(scheduleReader.Current).GetAsyncEnumerator(cancellation), order);
                    active.Add(reader);
                    more = scheduleReader.MoveNext();
                    await Advance(reader);
                    continue;
                }

                // Yield runs from the same source, splitting only at a competing
                // publication or a day on which the next leg could contribute.
                var next = active.Where(r => r != head).MinBy(r => r.Position);
                yield return head!.Take(until, next);
                if (head.Exhausted) await Advance(head);
            }
        }
        finally
        {
            foreach (var reader in active) await reader.Stream.DisposeAsync();
        }

        async ValueTask Advance(LegReader reader)
        {
            if (await reader.MoveNextAsync()) return;
            active.Remove(reader);
            await reader.Stream.DisposeAsync();
        }

        IAsyncEnumerable<HistoryBatch<SessionTrade>> Read(Leg leg)
        {
            var starts = leg.Sessions.Select(s => HistoryProjection.Nanos(s.StartUtc)).ToArray();
            IEnumerable<SessionTrade> Project(HistoryLoad[] loads, IReadOnlyList<TradeCoverageRange> coverage,
                ulong from, ulong to)
            {
                foreach (var load in loads)
                foreach (var trade in load.Trades(from, to))
                {
                    ulong time = trade.Print.Position.EventNanoseconds;
                    int i = Array.BinarySearch(starts, time);
                    if (i < 0) i = ~i - 1;
                    if (i >= 0 && time < HistoryProjection.Nanos(leg.Sessions[i].EndUtc))
                        yield return new(leg.Sessions[i], load.Contract, trade with { Origin = load.Origin });
                }
            }
            return Stream(leg.Request, null, batchSize, Project, cancellation,
                contractYear: leg.Contract.ContractMonth!.Value.Year, reservation: leg.Reservation, sessions: leg.Sessions);
        }
    }

    private sealed class LegReader(IAsyncEnumerator<HistoryBatch<SessionTrade>> stream,
        Dictionary<string, (ulong Day, int Rank)> order)
    {
        public IAsyncEnumerator<HistoryBatch<SessionTrade>> Stream => stream;
        private int offset;
        public bool Exhausted => offset == stream.Current.Rows.Count;

        public async ValueTask<bool> MoveNextAsync()
        {
            if (!await stream.MoveNextAsync()) return false;
            offset = 0;
            foreach (var segment in stream.Current.Source.Segments)
                order.TryAdd(segment.Origin.Revision, (segment.DeclaredStart / HistoryProjection.Day, order.Count));
            return true;
        }

        public (ulong Day, int Rank, long Publication, long Print) Position
        {
            get
            {
                if (Exhausted) return default; // Empty batch carrying diagnostics.
                var trade = stream.Current.Rows[offset].Trade;
                var (day, rank) = order[trade.Origin!.Revision];
                return (day, rank, trade.VisibleAt.Record, trade.Print.Position.Record);
            }
        }

        public HistoryBatch<SessionTrade> Take(ulong until, LegReader? next)
        {
            var batch = stream.Current;
            int start = offset;
            while (!Exhausted && Position.Day < until && (next == null || Position.CompareTo(next.Position) < 0))
                offset++;
            if (start == 0 && Exhausted) return batch;
            return new(batch.Source, Array.AsReadOnly(batch.Rows.Skip(start).Take(offset - start).ToArray()));
        }
    }
}
