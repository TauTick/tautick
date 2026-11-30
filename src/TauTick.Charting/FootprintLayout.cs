using System.Globalization;
using Avalonia;
using Avalonia.Media;
using TauTick.MarketData;

namespace TauTick.Charting;

internal sealed record FootprintRow(DateTimeOffset Start, FootprintLevel Level, double Y,
    Rect BidCell, Rect AskCell, FormattedText Bid, FormattedText Ask, FormattedText? Unknown);

/// <summary>Semantic zoom in logical pixels; only the intersecting part of the sorted price grid is shaped.</summary>
internal sealed class FootprintLayout
{
    private static readonly IBrush BidFill = Brush.Parse("#49353E").ToImmutable();
    private static readonly IBrush AskFill = Brush.Parse("#23443F").ToImmutable();
    private static readonly double RowHeight = Math.Ceiling(ChartPalette.Text("0").Height) + 2;
    private static readonly double DigitWidth = Enumerable.Range(0, 10)
        .Max(i => ChartPalette.Text(i.ToString(CultureInfo.InvariantCulture)).Width);
    internal bool CloseZoom { get; private init; }
    internal bool Crowded { get; private init; }
    internal bool Showing { get; private init; }
    internal List<FootprintRow> Rows { get; } = [];
    internal static FootprintLayout Compact { get; } = new();

    internal static FootprintLayout Create(ChartLayout layout, BarDataset? data, TimeSpan interval, FootprintSeries? details,
        IReadOnlyList<TimeBarInterval>? observations, bool wasClose, bool wasShowing)
    {
        double width = layout.Coordinates.IntervalWidth(interval);
        if (width < (wasClose ? 76 : 96)) return Compact;
        decimal? spacing = data?.Instrument.TickSize;
        long maxSide = 0, maxUnknown = 0;
        if (details is not null && data is not null)
        {
            for (int i = layout.Visible.Start; i < layout.Visible.End; i++)
            {
                var levels = details.At(data.Bars[i].StartUtc);
                if (levels.MinimumSpacing is { } step) spacing = Math.Min(spacing ?? step, step);
                maxSide = Math.Max(maxSide, levels.MaximumSideVolume);
                maxUnknown = Math.Max(maxUnknown, levels.MaximumUnknown);
            }
        }
        var view = layout.Coordinates.Viewport;
        double rowSpacing = spacing.HasValue && view.PriceSpan > 0
            ? (double)spacing.Value / view.PriceSpan * layout.Plot.Height * ChartCoordinates.PriceHeightFraction
            : double.PositiveInfinity;
        if (rowSpacing < RowHeight + (wasShowing ? 0 : 4))
            return new() { CloseZoom = true, Crowded = true };

        double sideWidth = Math.Max(20, Digits(maxSide) * DigitWidth + 8);
        double unknownWidth = maxUnknown == 0 ? 0 : (Digits(maxUnknown) + 1) * DigitWidth + 8;
        double askWidth = sideWidth + (observations is null ? 0 : DigitWidth);
        double required = 16 + sideWidth + askWidth + unknownWidth;
        if (width < required + (wasShowing ? 0 : 6) || data is null || details is null)
            return new() { CloseZoom = true };
        var result = new FootprintLayout { CloseZoom = true, Showing = true };
        for (int i = layout.Visible.Start; i < layout.Visible.End; i++)
        {
            var bar = data.Bars[i];
            var levels = details.At(bar.StartUtc).Rows;
            // MBO observations include every slot on this grid, including quiet and uncovered bars.
            int slot = observations is { Count: > 0 } ? (int)((bar.StartUtc - observations[0].StartUtc) / interval) : -1;
            var mark = slot >= 0 && slot < observations!.Count ? observations[slot].Coverage switch
            {
                TradeCoverageStatus.Partial => "*",
                TradeCoverageStatus.Missing => "†",
                _ => ""
            } : "";
            int candleIndex = i - layout.Visible.Start;
            var candle = layout.Candles[candleIndex];
            double left = candle.X - required / 2;
            double wickX = left + 5;
            layout.Candles[candleIndex] = candle with { X = wickX, Body = new(wickX - 2, candle.Body.Y, 4, candle.Body.Height) };
            int lo = 0, hi = levels.Count;
            double Y(FootprintLevel level) => layout.Coordinates.Y(level.PriceNanos / 1_000_000_000m);
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (Y(levels[mid]) - RowHeight / 2 > layout.Plot.Bottom) lo = mid + 1;
                else hi = mid;
            }
            for (int j = lo; j < levels.Count; j++)
            {
                var level = levels[j];
                var y = Y(level);
                if (y + RowHeight / 2 < layout.Plot.Top) break;
                var bid = new Rect(left + 12, y - RowHeight / 2, sideWidth, RowHeight);
                var ask = new Rect(bid.Right + 1, bid.Y, askWidth, RowHeight);
                result.Rows.Add(new(bar.StartUtc, level, y, bid, ask, Number(level.SellVolume), ChartPalette.Text(level.BuyVolume.ToString(CultureInfo.InvariantCulture) + mark),
                    level.UnknownVolume > 0 ? ChartPalette.Text("?" + level.UnknownVolume.ToString(CultureInfo.InvariantCulture)) : null));
            }
        }
        return result;
    }

    private static int Digits(long v) => v.ToString(CultureInfo.InvariantCulture).Length;
    private static FormattedText Number(long v) => ChartPalette.Text(v.ToString(CultureInfo.InvariantCulture));

    internal FootprintRow? Hit(DateTimeOffset start, double y) =>
        Rows.FirstOrDefault(row => row.Start == start && Math.Abs(row.Y - y) <= RowHeight / 2);

    internal void Draw(DrawingContext dc)
    {
        foreach (var row in Rows)
        {
            dc.DrawRectangle(BidFill, null, row.BidCell);
            dc.DrawRectangle(AskFill, null, row.AskCell);
            dc.DrawText(row.Bid, new(row.BidCell.Right - row.Bid.Width - 4, row.Y - row.Bid.Height / 2));
            dc.DrawText(row.Ask, new(row.AskCell.Right - row.Ask.Width - 4, row.Y - row.Ask.Height / 2));
            if (row.Unknown is { } unknown) dc.DrawText(unknown, new(row.AskCell.Right + 4, row.Y - unknown.Height / 2));
        }
    }
}
