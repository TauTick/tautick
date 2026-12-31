using TauTick.Adapters.Databento;
using TauTick.Charting;
using TauTick.MarketData;
using TauTick.Runtime;

namespace TauTick.Desktop.Research;

internal partial class ResearchWindow
{
    private IReadOnlyList<ResearchBookmark> entries = [];

    internal static string BookmarkTime(ResearchBookmark mark, DisplayTimeZone? zone = null)
    {
        string Stamp(DateTimeOffset t) => zone == null || zone == DisplayTimeZone.Utc ? $"{Format(t)}Z" : zone.Format(t);
        return Stamp(mark.Start) + (mark.End is { } end ? $" – {Stamp(end)}" : "") +
            (mark.ReplayClock is { } clock ? $" · paused at {Stamp(clock)}" : "") + NoticeLabel(mark.Notice);
    }

    internal static string NoticeLabel(EventAddress? notice) => notice is { } loss
        ? $" · loss notice in segment {loss.Segment + 1}, record {loss.Position.Record}" : "";

    private void DescribeBookmark()
    {
        if (Marks.SelectedIndex < 0) return;
        var mark = entries[Marks.SelectedIndex];
        Annotation.Text = $"{mark.Symbol} · {BookmarkTime(mark, Zone)}" +
            (mark.Event is { } e ? $"\nSegment {e.SegmentOrdinal + 1} · record {e.Position.Record} · {ReplayWindow.ExchangeTime(e.Position, Zone)}" : "") +
            (mark.Observation is { } observation ? $"\nObserved trades {observation.VisibleTradeCount} · volume {observation.VisibleTradeVolume}" : "") +
            (mark.Price is { } price ? FormattableString.Invariant($"\nPrice {price}") : "") + $"\n{mark.Note}";
    }

    private void WireJournal()
    {
        SavePoint.Click += (_, _) => Save(true);
        SaveInterval.Click += (_, _) => Save(false);
        Marks.SelectionChanged += (_, _) => DescribeBookmark();
        Replay.Click += (_, _) => Run("Opening group", _ =>
        {
            var (start, end) = Selection();
            OpenGroup(SelectedInput(), start, end, null);
            return Task.CompletedTask;
        });
        OpenMark.Click += (_, _) => Run("Verifying saved recordings", async stop =>
        {
            if (Marks.SelectedIndex < 0) throw new InvalidOperationException("Select an observation.");
            var mark = entries[Marks.SelectedIndex];
            var candles = csv.FirstOrDefault(c => c.Identity.InstrumentId == mark.InstrumentId && c.Instrument.Symbol == mark.Symbol);
            var input = await Task.Run(() => journal.Reopen(mark, candles, stop), stop);
            stop.ThrowIfCancellationRequested();
            OpenGroup(input, mark.Start, mark.End ?? mark.Start.AddMinutes(5), mark);
        });
    }

    private int? DeclaredYear() => string.IsNullOrWhiteSpace(Year.Text) ? null : Number(Year, 1, 9999);

    private void Save(bool point) => Run("Verifying selection and saving observation", async stop =>
    {
        var (start, end) = Selection();
        var input = SelectedInput();
        var name = MarkName.Text?.Trim() ?? "";
        var note = Note.Text ?? "";
        decimal? price = OptionalPrice(Price);
        int? year = DeclaredYear();
        await Task.Run(() => journal.Save(input, start, point ? null : end, name, note, price, year, stop), stop);
        stop.ThrowIfCancellationRequested();
        RefreshJournal();
        if (price.HasValue) active.Chart.SetPriceMarker((start, price.Value));
        Status.Text = $"Saved {name}.";
    });

    private void RefreshJournal()
    {
        if (closed) return;
        Marks.SelectedIndex = -1;
        Annotation.Text = "";
        try
        {
            var listing = journal.Read();
            entries = listing.Entries;
            JournalWarning.Text = listing.Unavailable.Count == 0 ? "" :
                "Damaged or unsupported observations\n" + string.Join("\n", listing.Unavailable);
        }
        catch (Exception ex)
        {
            // A journal failure must not prevent discovery in the independent history catalog.
            entries = [];
            JournalWarning.Text = $"Journal unavailable · {ex.Message}";
        }
        JournalWarning.IsVisible = !string.IsNullOrEmpty(JournalWarning.Text);
        OpenMark.IsEnabled = entries.Count > 0;
        Marks.ItemsSource = entries.Select(m => m.Name).ToArray();
        Marks.SelectedIndex = entries.Count == 0 ? -1 : 0;
    }

    private void OpenGroup(ResearchInput input, DateTimeOffset start, DateTimeOffset end, ResearchBookmark? mark)
    {
        var lead = TimeSpan.FromMinutes(Number(Lead, 0, 1440));
        TimeSpan[] widths = input.Minutes == null ? [TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(1)] :
            [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5)];
        long row = input.Source == null ? 0 : input.RowSize(Number(Grouping));
        var position = mark?.ReplayClock ?? start;
        var leadStart = position - lead;
        // Lead-in may extend an exact capture but must never truncate its inspected charts.
        if (leadStart > start) leadStart = start;
        if (leadStart < DateTimeOffset.UnixEpoch) leadStart = DateTimeOffset.UnixEpoch;
        var plan = new ReplayPlan(input, leadStart, end, widths, Number(Ahead, 0, ReplayGroup.MaximumRecords), row);
        int? year = mark == null ? DeclaredYear() : mark.Dataset?.DeclaredContractYear;
        // Direct selections open at their start. Ordinary observations replay the
        // approach, whereas exact captures must restore their saved publication.
        var initial = mark is { Event: null } ? leadStart : position;
        var window = new ReplayWindow(plan, initial, mark, journal, year, RefreshJournal, displayTime);
        window.Show(this);
    }
}
