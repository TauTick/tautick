using System.Collections.Immutable;
using TauTick.Adapters.Databento;
using TauTick.MarketData;

namespace TauTick.Desktop.Workspace;

internal sealed partial class ReplayOwner
{
    private CancellationTokenSource? stoppedPriceRequest;

    // Stop releases the playback reader and keeps its opening frames. A new pin can
    // rebuild just the opening quantities without taking ownership of transport.
    private void ConfigureStoppedPrices(ImmutableHashSet<long> requested)
    {
        CancelStoppedPrices();
        var current = stoppedFrames!.Values.First().Prices;
        var kept = current.RemoveRange(current.Keys.Except(requested));
        SetStoppedPrices(kept);
        var missing = requested.Except(kept.Keys).ToArray();
        if (missing.Length == 0) return;
        var request = stoppedPriceRequest = new CancellationTokenSource();
        var paths = members.Select(c => c.Session.InputReference!.Path).Distinct().ToArray();
        _ = ReadStoppedPrices(Selection!, paths, missing, request);
    }

    private void SetStoppedPrices(ImmutableDictionary<long, ReplayPriceHistory> prices, string? error = null) =>
        stoppedFrames = stoppedFrames!.ToDictionary(p => p.Key, p => p.Value with { Prices = prices, PriceError = error });

    private async Task ReadStoppedPrices(RecordedInterval range, string[] paths, long[] missing, CancellationTokenSource request)
    {
        var token = request.Token;
        try
        {
            var seeds = await Task.Run(async () =>
            {
                await using var snapshot = CsvInputSnapshot.CreateTemporaryFile();
                await CsvInputSnapshot.CopyVerifiedRecordingAsync(paths, range.Revision, snapshot, token).ConfigureAwait(false);
                using var session = MarketDataSession.ForCursorInspection(new DatabentoMboReader(snapshot,
                    Source.Instrument.Symbol, cancellation: token, instrumentId: range.InstrumentId));
                _ = new IntervalReplay(session, range, token);
                return missing.ToImmutableDictionary(price => price, price => ReplayPriceHistory.Seed(session, price));
            }, token);
            if (stoppedPriceRequest != request) return;
            SetStoppedPrices(stoppedFrames!.Values.First().Prices.SetItems(seeds));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception ex)
        {
            if (stoppedPriceRequest != request) return;
            SetStoppedPrices(stoppedFrames!.Values.First().Prices, ex is InvalidDataException ? ex.Message :
                "The recording is unavailable for preparing opening quantities.");
        }
        finally
        {
            if (stoppedPriceRequest == request) stoppedPriceRequest = null;
            request.Dispose();
        }
        Refresh();
    }

    private void CancelStoppedPrices()
    {
        stoppedPriceRequest?.Cancel();
        stoppedPriceRequest = null;
    }
}
