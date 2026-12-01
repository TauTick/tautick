using System.Globalization;
using TauTick.MarketData;

namespace TauTick.Desktop.Workspace;

public sealed partial class ChartDocument
{
    internal long? PinnedPriceNanos { get; private set; }
    internal bool CanPinPrice => !IsClosed && !IsRestoring && Source?.Day is not null && Selection is not null &&
        !AwaitingReplayRestore && Replay?.RestoreError is null;
    internal ReplayPriceHistory? PriceHistory => PinnedPriceNanos is { } price &&
        Frame is { State: not (PlaybackState.Failed or PlaybackState.Preparing) } frame
            ? frame.Prices.GetValueOrDefault(price) : null;

    internal string? EnterPrice(string text)
    {
        var input = text.Trim();
        var dot = input.IndexOf('.');
        if (dot >= 0) input = input.TrimEnd('0');
        if (dot >= 0 && input.Length - dot - 1 > 9 ||
            !decimal.TryParse(input, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var price) || !TryPriceNanos(price, out var nanos))
            return "Enter an exact price with up to nine decimal places.";
        if (Source?.Instrument.TickSize is { } tick && price % tick != 0)
            return FormattableString.Invariant($"Enter a multiple of the instrument tick ({tick:G29}).");
        PinPrice(nanos);
        return null;
    }

    internal static bool TryPriceNanos(decimal price, out long nanos)
    {
        const decimal scale = 1_000_000_000m;
        nanos = 0;
        if (price < long.MinValue / scale || price >= long.MaxValue / scale) return false;
        var value = price * scale;
        if (value != decimal.Truncate(value)) return false;
        nanos = (long)value;
        return true;
    }

    internal void PinPrice(long? nanos)
    {
        if (IsClosed || nanos.HasValue && !CanPinPrice || PinnedPriceNanos == nanos) return;
        PinnedPriceNanos = nanos;
        if (Replay is { } owner)
        {
            owner.ConfigurePrices();
            owner.Refresh(readinessChanged: true);
        }
        else Changed?.Invoke();
    }
}
