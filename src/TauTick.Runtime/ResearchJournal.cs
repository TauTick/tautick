using TauTick.Adapters.Databento;
using TauTick.MarketData;

namespace TauTick.Runtime;

public sealed class ResearchJournal(LocalMarketData library, ResearchReferenceStore store)
{
    public BookmarkListing Read() => store.ReadBookmarks();
    public IReadOnlyList<ResearchBookmark> Entries => Read().Entries;

    public Task<ResearchBookmark> Save(ResearchInput input, DateTimeOffset start, DateTimeOffset? end,
        string name, string note, decimal? price, int? year, CancellationToken stop) =>
        Save(input, start, end, name, note, price, year, null, stop);

    public Task<ResearchBookmark> SaveExact(ReplayPlan plan, ResearchFrame frame, string name, string note,
        decimal? price, int? year, CancellationToken stop)
    {
        if (frame.Cursor == null || plan.Input.Source == null)
            throw new ArgumentException("An exact capture requires a completed event.");
        plan = plan.InUtc();
        return Save(plan.Input, plan.Start, plan.End, name, note, price, year, frame, stop);
    }

    private async Task<ResearchBookmark> Save(ResearchInput input, DateTimeOffset start, DateTimeOffset? end,
        string name, string note, decimal? price, int? year, ResearchFrame? frame, CancellationToken stop)
    {
        ResearchDataset? dataset = null;
        ResearchReference? reference = null;
        if (input.Source != null)
        {
            // Count visible prints across the displayed candles, including the
            // whole first candle when the replay starts partway through it.
            // The completed event limits publication independently of this range.
            var from = frame?.Charts.Min(chart => chart.Candles[0].StartUtc) ?? start;
            var request = input.Request(from, end ?? start.AddTicks(1)) with { ExpectedTickSize = input.TickSize };
            if (frame?.Cursor is { } exact)
            {
                reference = await library.CaptureResearchAsync(request, exact.Segment, exact.Position.Record, note, stop,
                    year, input.VerifiedDataset);
                if (reference.Event.Position != exact.Position)
                    throw new InvalidDataException("Event clocks do not match the displayed position.");
                dataset = reference.Dataset;
            }
            else dataset = await library.CaptureDatasetAsync(request, year, stop, input.VerifiedDataset);
        }
        var mark = new ResearchBookmark(name, note, price, start, end, input.Instrument.Symbol,
            input.Identity.InstrumentId!, input.CsvRevision, dataset, reference?.Event, reference?.Observation)
        {
            ThroughRecord = input.Source is { IsCursorLimited: true } source ? source.Cursor.Record : null,
            SuppliedTickNanos = input.SuppliedTickNanos,
            Notice = frame?.Notice,
            ReplayClock = frame?.Clock
        };
        store.SaveBookmark(mark, stop);
        return mark;
    }

    public async Task<ResearchInput> Reopen(ResearchBookmark mark, ResearchInput? csv, CancellationToken stop)
    {
        mark.Validate();
        if (mark.Dataset is not { } dataset)
        {
            if (csv?.CsvRevision != mark.CsvRevision || csv?.Identity.InstrumentId != mark.InstrumentId ||
                csv?.Instrument.Symbol != mark.Symbol) throw new InvalidDataException("Missing or changed CSV. Open the matching CSV and contract first.");
            return csv;
        }
        var days = dataset.Segments.Select(s => s.DeclaredStart).ToHashSet();
        var paths = library.Discover(mark.Symbol, stop).Where(f => days.Contains(f.DeclaredStart))
            .Select(f => f.Path).Distinct().ToArray();
        if (mark.ExactReference() is { } exact)
            await library.ReopenResearchAsync(exact, paths, stop);
        var source = await library.ReopenDatasetAsync(dataset, paths, mark.ThroughRecord, stop);
        return ResearchInput.From(source).WithTickSize(mark.SuppliedTickNanos / 1e9m) with { VerifiedDataset = dataset };
    }
}
