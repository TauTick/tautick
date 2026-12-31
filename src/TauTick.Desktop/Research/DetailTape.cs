using System.Collections;
using TauTick.Charting;
using TauTick.MarketData;
using TauTick.Runtime;

namespace TauTick.Desktop.Research;

// Avalonia can index an IList directly. Keep one block per footprint candle,
// depth slice or merged tape. Only realized list items need display strings.
internal sealed class DetailTape : IList
{
    private sealed record Row(DetailTape Tape, int Index)
    {
        public override string ToString() => Tape.FormatRow(Index);
    }

    private readonly List<(int Start, Func<int, string> Format)> blocks = [];
    public DisplayTimeZone Zone { get; set; } = DisplayTimeZone.Utc;
    public int Count { get; private set; }

    private void Append(int count, Func<int, string> format)
    {
        if (count == 0) return;
        blocks.Add((Count, format));
        Count = checked(Count + count);
    }

    public static DetailTape Prepare(HistorySource source, IReadOnlyList<DetailSlice> detail, CancellationToken stop)
    {
        var tape = new DetailTape();
        foreach (var slice in detail.OrderBy(s => s.Start))
        {
            stop.ThrowIfCancellationRequested();
            if (slice.Levels is { } footprint)
                foreach (var (time, prices) in footprint.OrderBy(k => k.Key))
                {
                    stop.ThrowIfCancellationRequested();
                    tape.Append(prices.Rows.Count, i =>
                    {
                        var level = prices.Rows[i];
                        return $"{tape.Zone.Format(time)}   {level.PriceNanos / 1e9m}   Bid {level.SellVolume} × Ask {level.BuyVolume}   ? {level.UnknownVolume}";
                    });
                }
            if (slice.Depth is { } depth)
                tape.Append(depth.Count, i => ResearchWindow.DepthLine(depth[i], tape.Zone));
        }

        var trades = DetailSlice.Executions(source, detail, stop);
        tape.Append(trades.Count, i =>
        {
            var t = trades[i];
            return $"{tape.Zone.FormatNanoseconds(t.Print.Position.EventNanoseconds)}   {t.Print.Quantity} @ {t.Print.PriceNanos / 1e9m}   {t.Print.AggressorSide}   {Path.GetFileName(t.Origin?.Path ?? source.Path)}   record {t.Print.Position.Record} → {t.VisibleAt.Record}";
        });
        return tape;
    }

    private string FormatRow(int index)
    {
        int lo = 0, hi = blocks.Count;
        while (lo + 1 < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (blocks[mid].Start <= index) lo = mid;
            else hi = mid;
        }
        var (start, format) = blocks[lo];
        return format(index - start);
    }

    public object? this[int index]
    {
        get => (uint)index < Count ? new Row(this, index) : throw new ArgumentOutOfRangeException(nameof(index));
        set => throw new NotSupportedException();
    }

    public int IndexOf(object? value) => value is Row row && row.Tape == this ? row.Index : -1;
    public bool Contains(object? value) => IndexOf(value) >= 0;
    public IEnumerator GetEnumerator()
    {
        for (int i = 0; i < Count; i++) yield return this[i];
    }
    public void CopyTo(Array array, int index)
    {
        for (int i = 0; i < Count; i++) array.SetValue(this[i], index + i);
    }
    public bool IsReadOnly => true;
    public bool IsFixedSize => true;
    public bool IsSynchronized => false;
    public object SyncRoot => this;
    public int Add(object? value) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public void Insert(int index, object? value) => throw new NotSupportedException();
    public void Remove(object? value) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
}
