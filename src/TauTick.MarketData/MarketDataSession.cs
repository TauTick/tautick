namespace TauTick.MarketData;

/// <summary>Sequential replay for one contract. The session takes ownership of the source.
/// Advance, observe, and close it on a single calling thread.</summary>
public sealed class MarketDataSession(IOrderBookSource source) : IDisposable
{
    private readonly RestingOrderBook book = new(source.InstrumentId);
    private SessionState state;

    public string Symbol { get; } = source.Symbol;
    public uint InstrumentId => book.InstrumentId;
    public long RecordsRead { get; private set; }
    public long AppliedUpdates { get; private set; }
    public ReplayPosition? LastComplete => book.LastComplete;
    public DepthStatus Status => book.Status;
    public BookLevel? BestBid => book.BestBid;
    public BookLevel? BestAsk => book.BestAsk;
    public long? QuantityAt(OrderSide side, long priceNanos) => book.QuantityAt(side, priceNanos);

    /// <summary>Observers run synchronously at the closing record, before another update can
    /// be read. Copy any values needed after replay advances. An observer failure ends replay.</summary>
    public event Action<ReplayPosition>? EventCompleted;

    /// <returns>True after publishing one complete event. False at EOF, where Status
    /// also accounts for any unfinished event or trailing gap.</returns>
    public bool Step()
    {
        EnsureNotAdvancing();
        ObjectDisposedException.ThrowIf(state == SessionState.Closed, this);
        if (state == SessionState.Ended)
            return false;

        state = SessionState.Advancing;
        try
        {
            while (source.TryRead(out var update))
            {
                bool complete = book.Apply(update);
                AppliedUpdates++;
                if (complete)
                {
                    RecordsRead = source.RecordsRead;
                    EventCompleted?.Invoke(update.Position);
                    state = SessionState.Ready;
                    return true;
                }
            }
            RecordsRead = source.RecordsRead;
        }
        catch
        {
            state = SessionState.Closed;
            source.Dispose();
            throw;
        }

        state = SessionState.Ended;
        source.Dispose();
        return false;
    }

    /// <summary>Publish every remaining completed event and leave the terminal state readable.</summary>
    public void RunToEnd()
    {
        while (Step()) { }
    }

    public void Dispose()
    {
        EnsureNotAdvancing();
        bool ownsSource = state == SessionState.Ready;
        state = SessionState.Closed;
        if (ownsSource)
            source.Dispose();
    }

    private void EnsureNotAdvancing()
    {
        if (state == SessionState.Advancing)
            throw new InvalidOperationException("Cannot advance or close the session during a replay step.");
    }

    private enum SessionState { Ready, Advancing, Ended, Closed }
}
