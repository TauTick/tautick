using TauTick.Adapters.Databento;
using TauTick.MarketData;

namespace TauTick.ReplayInspector;

internal sealed record InspectorSource(string Label, string? Path = null, string? Symbol = "SYN",
    bool TradesOnly = false, bool Live = false)
{
    public static readonly InspectorSource Fixture = new("Synthetic replay");
    public static readonly InspectorSource Trades = new("Synthetic trades only", TradesOnly: true);
    public static readonly InspectorSource Feed = new("Simulated live", Live: true);

    public Stream OpenStream() => Path is not null ? File.OpenRead(Path)
        : typeof(InspectorSource).Assembly.GetManifestResourceStream(
            $"TauTick.ReplayInspector.Fixtures.{(TradesOnly ? "trades" : "depth")}.dbn.zst")
            ?? throw new FileNotFoundException("The built-in recording is missing.");
}

internal sealed record InspectorFrame(InspectorSource Source, string Symbol, uint Instrument, ReplayPosition? Cursor,
    DepthStatus Depth, BookLevel? Bid, BookLevel? Ask, long Price, long? BidQuantity, long? AskQuantity,
    PublishedTrade? Trade, TimeBarInterval? Candle, bool Ended, PublishedTrade? Signal = null);

internal sealed class InspectorRecording : IDisposable
{
    private readonly InspectorSource source;
    private readonly Stream stream;
    private readonly MarketDataSession session;
    private readonly IntervalReplay? replay;
    public bool Ended { get; private set; }

    public InspectorRecording(InspectorSource source, CancellationToken stop, int batchSize, TimeSpan pace, RecordedInterval? interval = null)
    {
        this.source = source;
        stream = source.OpenStream();
        try
        {
            if (interval is not null && RecordedDayCache.IdentifyAsync(stream, stop).GetAwaiter().GetResult() != interval.Revision)
                throw new InvalidDataException("The recording changed. Reopen the day before replaying.");
            IOrderBookSource input = new DatabentoMboReader(stream, source.Symbol, cancellation: stop);
            if (source.Live) input = new SimulatedLiveSource(input, batchSize, pace, stop);
            session = MarketDataSession.ForCursorInspection(input);
            if (interval is not null)
            {
                try
                {
                    replay = new IntervalReplay(session, interval, stop);
                    Ended = replay.Ended;
                }
                catch { session.Dispose(); throw; }
            }
        }
        catch { stream.Dispose(); throw; }
    }

    public void Step()
    {
        if (replay is null) Ended = !session.Step();
        else
        {
            replay.Step();
            Ended = replay.Ended;
        }
    }

    public InspectorFrame Capture(long price)
    {
        return new(source, session.Symbol, session.InstrumentId, session.LastComplete, session.Status, session.BestBid,
            session.BestAsk, price, session.QuantityAt(OrderSide.Bid, price), session.QuantityAt(OrderSide.Ask, price),
            session.LatestTrade, replay is null ? session.CursorCandle : replay.Candle, Ended, replay?.Signal);
    }

    public void Dispose()
    {
        try { session.Dispose(); }
        finally { stream.Dispose(); }
    }
}
