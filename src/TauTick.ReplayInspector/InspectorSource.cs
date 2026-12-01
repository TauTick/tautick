using System.Globalization;
using TauTick.Adapters.Databento;
using TauTick.MarketData;

namespace TauTick.ReplayInspector;

internal sealed record OpenedDay(RecordedDay Day, BarDataset? Data, string Notice);

internal abstract record InspectorSource(string Label, bool Live)
{
    public static readonly DbnInspectorSource Fixture = new("Synthetic replay");
    public static readonly DbnInspectorSource Trades = new("Synthetic trades only", TradesOnly: true);
    public static readonly DbnInspectorSource Feed = new("Simulated live", Live: true);

    // The day-load worker owns all import, projection and file I/O.
    public abstract Task<OpenedDay> ReadDayAsync(RecordedDayCache cache, CancellationToken stop);

    // The session owns the reader. A DBN reader also needs its caller-owned stream until replay ends.
    public abstract (IOrderBookSource Reader, Stream? BackingStream) OpenReplay(string? revision, CancellationToken stop);
}

internal sealed record DbnInspectorSource(string Label, string? Path = null, string? Symbol = "SYN",
    bool TradesOnly = false, bool Live = false) : InspectorSource(Label, Live)
{
    public Stream OpenStream() => Path is not null ? File.OpenRead(Path)
        : typeof(InspectorSource).Assembly.GetManifestResourceStream(
            $"TauTick.ReplayInspector.Fixtures.{(TradesOnly ? "trades" : "depth")}.dbn.zst")
            ?? throw new FileNotFoundException("The built-in recording is missing.");

    public override async Task<OpenedDay> ReadDayAsync(RecordedDayCache cache, CancellationToken stop)
    {
        using var stream = OpenStream();
        var (_, start, end) = DatabentoMboReader.ReadHeader(stream);
        var (recording, hit) = await cache.OpenRecordingAsync(stream, Symbol, stop).ConfigureAwait(false);
        var day = recording.Day;
        var instrument = Path is null ? new InstrumentIdentity(day.Symbol, "Synthetic", InstrumentKind.GenericSymbol)
            : FuturesContract.Resolve(new(day.Symbol, day.InstrumentId), Path, null, stop,
                FuturesContract.RecordingWindow(start, end, recording));
        var data = day.Project(instrument, new(Path is null ? "Synthetic" : "Databento",
            Path is null ? "Synthetic" : "GLBX.MDP3", "MBO", Label, day.InstrumentId.ToString(CultureInfo.InvariantCulture)));
        return new(day, data, hit ? "Day opened from cache." : "Day imported and cached.");
    }

    public override (IOrderBookSource Reader, Stream? BackingStream) OpenReplay(string? revision, CancellationToken stop)
    {
        var stream = OpenStream();
        try
        {
            if (revision is not null && RecordedDayCache.IdentifyAsync(stream, stop).GetAwaiter().GetResult() != revision)
                throw new InvalidDataException("The recording changed. Reopen the day before replaying.");
            return (new DatabentoMboReader(stream, Symbol, cancellation: stop), stream);
        }
        catch { stream.Dispose(); throw; }
    }
}

internal sealed record GeneratedInspectorDay(SyntheticRecipe Recipe, DateOnly Date) : InspectorSource("Generated synthetic data", false)
{
    public string Revision => Recipe.DayRevision(Date);

    public override Task<OpenedDay> ReadDayAsync(RecordedDayCache cache, CancellationToken stop)
    {
        var day = RecordedDay.Import(Recipe.OpenDay(Date), Date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), Revision, stop);
        var instrument = new InstrumentIdentity(day.Symbol, "Synthetic", InstrumentKind.GenericSymbol,
            tickSize: SyntheticRecipe.TickNanos / 1_000_000_000m);
        var data = day.Project(instrument, new("Synthetic", Recipe.Instrument, "MBO", Revision,
            day.InstrumentId.ToString(CultureInfo.InvariantCulture)));
        return Task.FromResult(new OpenedDay(day, data, "Generated day ready."));
    }

    public override (IOrderBookSource Reader, Stream? BackingStream) OpenReplay(string? revision, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        if (revision is not null && revision != Revision)
            throw new InvalidDataException("The synthetic day or recipe changed. Select the interval again.");
        return (Recipe.OpenDay(Date), null);
    }
}
