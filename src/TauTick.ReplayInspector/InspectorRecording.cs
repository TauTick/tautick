using TauTick.MarketData;

namespace TauTick.ReplayInspector;

internal sealed record InspectorFrame(InspectorSource Source, string Symbol, uint Instrument, ReplayPosition? Cursor,
    DepthStatus Depth, BookLevel? Bid, BookLevel? Ask, long Price, long? BidQuantity, long? AskQuantity,
    PublishedTrade? Trade, TimeBarInterval? Candle, bool Ended, PublishedTrade? Signal = null);

internal sealed class InspectorRecording : IDisposable
{
    private readonly InspectorSource source;
    private readonly Stream? stream;
    private readonly MarketDataSession session;
    private readonly IntervalReplay? replay;
    public bool Ended { get; private set; }

    public InspectorRecording(InspectorSource source, CancellationToken stop, int batchSize, TimeSpan pace, RecordedInterval? interval = null)
    {
        this.source = source;
        var opened = source.OpenReplay(interval?.Revision, stop);
        stream = opened.BackingStream;
        var input = opened.Reader;
        try
        {
            if (source.Live) input = new SimulatedLiveSource(input, batchSize, pace, stop);
            session = MarketDataSession.ForCursorInspection(input);
            if (interval is not null)
            {
                replay = new IntervalReplay(session, interval, stop);
                Ended = replay.Ended;
            }
        }
        catch
        {
            try
            {
                if (session is null) input.Dispose();
                else session.Dispose();
            }
            finally { stream?.Dispose(); }
            throw;
        }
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
        finally { stream?.Dispose(); }
    }
}
