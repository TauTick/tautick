using NodaTime;
using TauTick.Charting;
using TauTick.Desktop.Studies;
using TauTick.MarketData;

namespace TauTick.Desktop.Workspace;

internal sealed record SyntheticSelection(string Path, SyntheticRecipe Recipe, DateOnly Date)
{
    internal static WorkspaceSource Load(Stream input, DateOnly date, SyntheticRecipe? selected,
        SyntheticDayReference? saved, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        var recipe = SyntheticRecipeStore.Read(input);
        if (selected != null && selected != recipe || date < recipe.FirstDay || date > recipe.LastDay ||
            saved != null && saved.Revision != recipe.DayRevision(date))
            throw new InvalidDataException("The synthetic recipe or day changed. Select it again in Data Library.");

        var midnight = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        var day = RecordedDay.Import(recipe.OpenDay(date), midnight, recipe.DayRevision(date), stop);
        var instrument = new InstrumentIdentity(day.Symbol, "Synthetic", InstrumentKind.GenericSymbol,
            tickSize: SyntheticRecipe.TickNanos / 1_000_000_000m);
        var source = new DataSourceIdentity("Synthetic", recipe.Instrument, "MBO", day.Revision,
            day.InstrumentId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var extent = new ChartTimeRange(midnight.Ticks, midnight.AddDays(1).Ticks);
        var views = new Dictionary<ChartTimeframe, WorkspaceSource.Projection>();
        foreach (var timeframe in ChartTimeframes.Choices)
        {
            stop.ThrowIfCancellationRequested();
            var intervals = timeframe.Project(day);
            var dataset = new BarDataset(instrument, source, intervals.Select(i => i.Values).OfType<Bar>());
            views.Add(timeframe, new(intervals, dataset, extent, null, ChartStudies.Fingerprint(dataset, stop)));
        }

        var initial = views[ChartTimeframe.M5];
        var start = Instant.FromDateTimeOffset(midnight);
        return new(instrument, source, extent, start, start + Duration.FromDays(1), null,
            initial.Intervals, initial.Overview, day.Timeline) { History = views, Recipe = recipe };
    }
}
