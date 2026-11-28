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
    PublishedTrade? Trade, TimeBarInterval? Candle, bool Ended);

internal sealed class InspectorRecording : IDisposable
{
    private readonly InspectorSource source;
    private readonly Stream stream;
    private readonly MarketDataSession session;
    public bool Ended { get; private set; }

    public InspectorRecording(InspectorSource source, CancellationToken stop, int batchSize, TimeSpan pace)
    {
        this.source = source;
        stream = source.OpenStream();
        try
        {
            IOrderBookSource input = new DatabentoMboReader(stream, source.Symbol, cancellation: stop);
            if (source.Live) input = new SimulatedLiveSource(input, batchSize, pace, stop);
            session = MarketDataSession.ForCursorInspection(input);
        }
        catch { stream.Dispose(); throw; }
    }

    public void Step() => Ended = !session.Step();

    public InspectorFrame Capture(long price)
    {
        return new(source, session.Symbol, session.InstrumentId, session.LastComplete, session.Status, session.BestBid,
            session.BestAsk, price, session.QuantityAt(OrderSide.Bid, price), session.QuantityAt(OrderSide.Ask, price),
            session.LatestTrade, session.CursorCandle, Ended);
    }

    public void Dispose()
    {
        try { session.Dispose(); }
        finally { stream.Dispose(); }
    }
}
