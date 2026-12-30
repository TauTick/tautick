using TauTick.Adapters.Databento;
using TauTick.MarketData;

namespace TauTick.Desktop.Workspace;

/// <summary>One accepted day. Each consumer gets a fresh cursor over the same events.</summary>
internal sealed class ReplayInput : IDisposable
{
    private readonly RecordingTimeline day;
    private readonly SyntheticRecipe? recipe;
    private readonly FileStream? snapshot;

    private ReplayInput(RecordingTimeline day, SyntheticRecipe? recipe, FileStream? snapshot) =>
        (this.day, this.recipe, this.snapshot) = (day, recipe, snapshot);

    internal static async Task<ReplayInput> OpenAsync(WorkspaceSource source, IReadOnlyList<string> paths,
        string revision, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var day = source.Day!;
        if (source.Recipe is { } recipe)
        {
            if (day.Revision != revision || recipe.DayRevision(DateOnly.FromDateTime(day.StartUtc.UtcDateTime)) != revision)
                throw new InvalidDataException("The synthetic day does not match the selected recipe.");
            return new(day, recipe, null);
        }

        var file = CsvInputSnapshot.CreateTemporaryFile();
        try
        {
            await CsvInputSnapshot.CopyVerifiedRecordingAsync(paths, revision, file, token).ConfigureAwait(false);
            await file.FlushAsync(token).ConfigureAwait(false);
            return new(day, null, file);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    internal IOrderBookSource Reader(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return recipe?.OpenDay(DateOnly.FromDateTime(day.StartUtc.UtcDateTime)) ??
            new DatabentoMboReader(new ReplaySnapshotReader(snapshot!.SafeFileHandle), day.Symbol,
                cancellation: token, instrumentId: day.InstrumentId);
    }

    public void Dispose() => snapshot?.Dispose();
}
