using System.Threading.Channels;

namespace TauTick.MarketData;

/// <summary>A paced publisher pushes normalized records across a bounded batch queue.
/// Takes ownership of the supplied recording. A session may block waiting for
/// the next batch inside an unfinished event.</summary>
public sealed class SimulatedLiveSource : IOrderBookSource
{
    private readonly Channel<OrderBookUpdate[]> batches = Channel.CreateBounded<OrderBookUpdate[]>(
        new BoundedChannelOptions(2) { SingleReader = true, SingleWriter = true });
    private readonly CancellationTokenSource stop;
    private readonly Task publisher;
    private OrderBookUpdate[] current = [];
    private int index;
    private long endPosition;
    private bool disposed;

    public string Symbol { get; }
    public uint InstrumentId { get; }
    public long RecordsRead { get; private set; }

    public SimulatedLiveSource(IOrderBookSource recording, int batchSize, TimeSpan pace, CancellationToken cancellation)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        ArgumentNullException.ThrowIfNull(recording);
        ArgumentOutOfRangeException.ThrowIfLessThan(pace, TimeSpan.Zero);
        Symbol = recording.Symbol;
        InstrumentId = recording.InstrumentId;
        stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        publisher = Task.Run(async () =>
        {
            try
            {
                using (recording)
                {
                    while (true)
                    {
                        var batch = new List<OrderBookUpdate>(batchSize);
                        try
                        {
                            while (batch.Count < batchSize)
                            {
                                stop.Token.ThrowIfCancellationRequested();
                                if (!recording.TryRead(out var update)) break;
                                batch.Add(update);
                            }
                        }
                        finally
                        {
                            // Deliver earlier valid records even if decoding the next one failed.
                            if (batch.Count > 0)
                                await batches.Writer.WriteAsync(batch.ToArray(), stop.Token);
                        }
                        if (batch.Count < batchSize) break;
                        await Task.Delay(pace, stop.Token);
                    }
                    endPosition = recording.RecordsRead;
                }
                batches.Writer.Complete();
            }
            catch (Exception error) { batches.Writer.Complete(error); }
        });
    }

    public bool TryRead(out OrderBookUpdate update)
    {
        if (index == current.Length)
        {
            if (!batches.Reader.WaitToReadAsync(stop.Token).AsTask().GetAwaiter().GetResult())
            {
                RecordsRead = endPosition;
                update = default;
                return false;
            }
            current = batches.Reader.ReadAsync(stop.Token).AsTask().GetAwaiter().GetResult();
            index = 0;
        }
        update = current[index++];
        RecordsRead = update.Position.Record;
        return true;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        stop.Cancel();
        publisher.GetAwaiter().GetResult();
        stop.Dispose();
    }
}
