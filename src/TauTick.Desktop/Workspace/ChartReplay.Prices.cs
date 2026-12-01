using System.Collections.Immutable;
using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using TauTick.Adapters.Databento;
using TauTick.MarketData;

namespace TauTick.Desktop.Workspace;

internal sealed record ReplayWork((long Records, long Applications) Published, (long Records, long Applications) Decoded,
    (long Records, long Applications, TimeSpan Elapsed) PricePreparation);

internal sealed partial class ChartReplay
{
    private ImmutableHashSet<long> requestedPrices;
    private FileStream? priceSource;
    private CancellationTokenSource? pricePreparation;
    internal Task PriceConfiguration { get; private set; } = Task.CompletedTask;
    private (long Records, long Applications) publishedWork, decodedWork;
    private (long Records, long Applications, TimeSpan Elapsed) pricePreparationWork;
    internal ReplayWork Work { get { lock (gate) return new(publishedWork, decodedWork, pricePreparationWork); } }

    private DateTimeOffset PriceClock(DateTimeOffset due) => due < range.StartUtc ? range.StartUtc : due;
    private static ImmutableDictionary<long, ReplayPriceHistory> SeedPrices(IEnumerable<long> prices, MarketDataSession session) =>
        prices.ToImmutableDictionary(price => price, price => ReplayPriceHistory.Seed(session, price));

    internal void ConfigurePrices(ImmutableHashSet<long> prices)
    {
        lock (gate)
        {
            if (disposed || requestedPrices.SetEquals(prices)) return;
            requestedPrices = prices;
            if (!initialized) return;
            pricePreparation?.Cancel();
            pricePreparation = null;
            state = state with { Prices = state.Prices.RemoveRange(state.Prices.Keys.Except(prices)), PriceError = null };
            if (opening is not null)
                opening = opening.ToDictionary(p => p.Key, p => p.Value with
                    { Prices = p.Value.Prices.RemoveRange(p.Value.Prices.Keys.Except(prices)) });
            var missing = prices.Except(state.Prices.Keys).ToArray();
            if (missing.Length == 0) return;
            var request = pricePreparation = new CancellationTokenSource();
            // Retire canceled readers in order. Disposal can await this tail and the foreground
            // worker before closing the shared private file, including after EOF.
            PriceConfiguration = PriceConfiguration.ContinueWith(_ => PreparePrices(missing, request), TaskScheduler.Default);
        }
    }

    private void PreparePrices(long[] prices, CancellationTokenSource request)
    {
        var token = request.Token;
        var timer = Stopwatch.StartNew();
        try
        {
            token.ThrowIfCancellationRequested();
            using var snapshot = new ReplaySnapshotReader(priceSource!.SafeFileHandle);
            using var session = MarketDataSession.ForCursorInspection(new DatabentoMboReader(snapshot,
                source.Instrument.Symbol, cancellation: token, instrumentId: range.InstrumentId));
            var replay = new IntervalReplay(session, range, token);
            var seeds = SeedPrices(prices, session);
            var histories = seeds;
            var executions = new EventExecutions();
            session.TradePublished += executions.Add;
            while (true)
            {
                long target;
                lock (gate)
                {
                    if (pricePreparation != request || disposed) return;
                    target = state.Cursor?.Record ?? 0;
                    if ((session.LastComplete?.Record ?? 0) == target)
                    {
                        state = state with { Prices = state.Prices.SetItems(histories) };
                        opening = opening!.ToDictionary(p => p.Key, p => p.Value with { Prices = p.Value.Prices.SetItems(seeds) });
                        pricePreparationWork = (session.RecordsRead, session.AppliedUpdates, timer.Elapsed);
                        break;
                    }
                }
                // The foreground may advance during this pass. Catch up incrementally.
                while ((session.LastComplete?.Record ?? 0) < target)
                {
                    token.ThrowIfCancellationRequested();
                    executions.Clear();
                    replay.Step();
                    histories = executions.Observe(histories, session, PriceClock(EligibleAt(session, range)));
                }
            }
            FrameAvailable?.Invoke(this);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            lock (gate)
            {
                if (pricePreparation != request || disposed) return;
                state = state with { PriceError = ex is InvalidDataException ? ex.Message :
                    "Could not prepare price history from the verified recording." };
            }
            FrameAvailable?.Invoke(this);
        }
        finally
        {
            lock (gate) { if (pricePreparation == request) pricePreparation = null; }
            request.Dispose();
        }
    }
}

// Each decoder has its own sequential offset into the same verified file handle. Opening a new
// view never reopens a user path, copies the recording, or moves another decoder's position.
internal sealed class ReplaySnapshotReader(SafeFileHandle file) : Stream
{
    private long offset;
    public override int Read(byte[] buffer, int start, int count) => Read(buffer.AsSpan(start, count));
    public override int Read(Span<byte> buffer)
    {
        int read = RandomAccess.Read(file, buffer, offset);
        offset += read;
        return read;
    }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => offset; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
