using System.Globalization;
using Avalonia.Input;
using TauTick.MarketData;
using TauTick.UI;

namespace TauTick.Desktop.Workspace;

internal sealed partial class ChartView
{
    private ReplayPriceControl _prices => _toolbar.Inspection;
    private ReplayPriceHistory? _shownHistory;
    private Guid? _priceGeneration;
    private long? _historyPrice;
    private IReadOnlyList<ReplayPriceChoice> _priceChoices = [];
    private readonly Dictionary<long, ReplayPriceChoice> _choicesByRecord = [];
    private bool _pickingPrice;

    private void WirePrices()
    {
        _prices.PinRequested += text =>
        {
            _pickingPrice = false;
            _prices.ShowError(_document.EnterPrice(text));
            RefreshPrices();
            RefreshFeedback();
        };
        _prices.ClearRequested += () => { _pickingPrice = false; _document.PinPrice(null); };
        _prices.PickRequested += () =>
        {
            if (!_document.CanPinPrice) return;
            _document.FinishRangePick();
            _pickingPrice = !_pickingPrice;
            _prices.ShowError(null);
            RefreshPrices();
            RefreshFeedback();
            if (_pickingPrice) Chart.Focus();
        };
        Chart.PricePicked += price =>
        {
            if (!_pickingPrice) return;
            _pickingPrice = false;
            if (_document.Source?.Instrument.TickSize is { } tick)
                price = decimal.Round(price / tick, 0, MidpointRounding.AwayFromZero) * tick;
            if (ChartDocument.TryPriceNanos(price, out var nanos)) _document.PinPrice(nanos);
            RefreshPrices();
            RefreshFeedback();
        };
        Chart.KeyDown += (_, e) =>
        {
            if (!_pickingPrice || e.Key != Key.Escape) return;
            _pickingPrice = false;
            RefreshPrices();
            RefreshFeedback();
            e.Handled = true;
        };
    }

    private void RefreshPrices()
    {
        var pin = _document.PinnedPriceNanos;
        var price = pin is { } nanos ? (nanos / 1_000_000_000m).ToString("G29", CultureInfo.InvariantCulture) : null;
        var frame = _document.Frame;
        var history = _document.PriceHistory;
        bool canPin = _document.CanPinPrice;
        _pickingPrice &= canPin && _document.Picking == RangePick.None;
        Chart.PickingPrice = _pickingPrice;
        Chart.WatchedPrice = canPin ? pin / 1_000_000_000m : null;
        if (!ReferenceEquals(history, _shownHistory) || _priceGeneration != frame?.Generation || _historyPrice != pin)
        {
            if (_priceGeneration != frame?.Generation || _historyPrice != pin || history is null || history.Rows.IsEmpty)
                _choicesByRecord.Clear();
            _shownHistory = history;
            _priceGeneration = frame?.Generation;
            _historyPrice = pin;
            _priceChoices = [];
            if (history is { Rows.IsEmpty: false } && pin is { } selectedPrice && frame?.Generation is { } generation &&
                _document.Replay is { } owner)
            {
                foreach (var old in _choicesByRecord.Keys.Where(record => record < history.Rows[0].Cursor.Record).ToArray())
                    _choicesByRecord.Remove(old);
                _priceChoices = history.Rows.Select(row =>
                {
                    if (!_choicesByRecord.TryGetValue(row.Cursor.Record, out var choice))
                        _choicesByRecord[row.Cursor.Record] = choice = new(Describe(row),
                            () => owner.SeekPriceRow(_document, selectedPrice, generation, row));
                    return choice;
                }).ToArray();
            }
        }
        var count = history?.Rows.Count ?? 0;
        var label = history is null ? "Price history" : count == 0 ? "No qualifying events since the range opened" :
            $"Inspect price history · {count} {(count == 1 ? "event" : "events")}" +
            (history.Omitted > 0 ? $" · {history.Omitted} older omitted" : "");
        var readout = PriceReadout(price, frame, history);
        var sizes = history is null ? null : $"B {history.Current.Bid?.ToString() ?? "—"}  O {history.Current.Offer?.ToString() ?? "—"}";
        _toolbar.ShowPrice(price, sizes, readout, _pickingPrice);
        _prices.Show(canPin, _pickingPrice, price, readout, label, _priceChoices);
    }

    private string PriceReadout(string? price, ReplayFrame? frame, ReplayPriceHistory? history)
    {
        if (_pickingPrice) return "Click a price on the plot.";
        if (_document.Source?.IsMultiDay == true) return HistoryHint;
        if (_document.Source?.Day is null) return "Resting liquidity requires a verified MBO recording.";
        if (_document.Selection is null) return "Select a replay range to inspect resting liquidity.";
        if (price is null) return "Resting liquidity";
        if (history is not null) return $"{price}  ·  Bid {Size(history.Current.Bid)}  ·  Offer {Size(history.Current.Offer)}";
        if (frame is null) return $"Pinned {price}  ·  Play or step to see resting liquidity.";
        return frame.State == PlaybackState.Failed ? "Price history unavailable for this recording." :
            frame.PriceError ?? $"Preparing price history at {price}…";
    }

    private static string Size(long? size) => size?.ToString(CultureInfo.InvariantCulture) ?? "unavailable";
    internal static string Describe(PriceHistoryRow row)
    {
        var ns = row.Cursor.EventNanoseconds;
        var stamp = ns == ulong.MaxValue ? "UTC unavailable" : FormattableString.Invariant(
            $"{DateTimeOffset.FromUnixTimeSeconds((long)(ns / 1_000_000_000)):yyyy-MM-dd HH:mm:ss}.{ns % 1_000_000_000:D9} UTC");
        return $"{stamp}  ·  #{row.Cursor.Record}  ·  Bid {Change(row.Before.Bid, row.After.Bid)}  ·  " +
            $"Offer {Change(row.Before.Offer, row.After.Offer)}  ·  Reported volume {row.Executed}";
    }
    private static string Change(long? before, long? after) => $"{Size(before)} → {Size(after)}" +
        (after - before is { } delta ? $" ({delta:+0;-0;0})" : "");
}
