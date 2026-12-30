using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TauTick.Adapters.Databento;
using TauTick.Charting;
using TauTick.MarketData;
using TauTick.Runtime;

namespace TauTick.Desktop.Research;

internal partial class ReplayWindow : Window
{
    private readonly ReplayPlan plan;
    private readonly DateTimeOffset initial;
    private readonly ResearchBookmark? mark;
    private readonly ResearchJournal journal;
    private readonly int? year;
    private readonly Action saved;
    private readonly DisplayTimePreference displayTime;
    private DisplayTimeZone Zone => displayTime.Current;
    private ReplayGroup? group;
    private ResearchFrame? frame;
    private CancellationTokenSource? busy;
    private bool moving;
    private bool playing;
    private bool previewing;
    private bool closed;
    private static readonly int[] Rates = [1, 2, 5, 10];
    private double CommittedFraction => frame == null ? 0 : (frame.Clock - plan.Start) / (plan.End - plan.Start);
    private DateTimeOffset Target => frame != null && Playhead.Value == CommittedFraction ? frame.Clock :
        plan.Start.AddTicks((long)Math.Round((plan.End - plan.Start).Ticks * Playhead.Value));

    internal ReplayWindow(ReplayPlan plan, DateTimeOffset initial, ResearchBookmark? mark, ResearchJournal journal,
        int? year, Action saved, DisplayTimePreference? displayTime = null)
    {
        (this.plan, this.initial, this.mark, this.journal, this.year, this.saved) = (plan, initial, mark, journal, year, saved);
        this.displayTime = displayTime ?? new();
        InitializeComponent();
        SeriesTitle.Text = $"{plan.Input.Instrument.Symbol}   ·   {plan.Widths[0]:g} / {plan.Widths[1]:g}";
        ToolTip.SetTip(SeriesTitle, SeriesTitle.Text);
        BookmarkDetails.IsVisible = mark != null;
        this.displayTime.Changed += Relabel;
        Relabel();
        Speed.ItemsSource = Rates.Select(r => $"{r}×").ToArray();
        Speed.SelectedIndex = 0;
        Play.Click += (_, _) => Move(play: true);
        Pause.Click += (_, _) => PausePlayback();
        CancelSeek.Click += (_, _) => Cancel();
        Step.Click += (_, _) => Move(ReplayMove.Event);
        Trade.Click += (_, _) => Move(ReplayMove.Trade);
        Candle.Click += (_, _) => Move(ReplayMove.Candle);
        Seek.Click += (_, _) =>
        {
            if (!UtcEntry.TryParse(Destination.Text, out var time)) Feedback.Text = UtcEntry.Hint;
            else if (time >= plan.Start && time <= plan.End) Move(seek: time);
            else Feedback.Text = "Choose a UTC time inside this group’s range.";
        };
        Playhead.AddHandler(PointerPressedEvent, (_, _) =>
        {
            previewing = true;
            PausePlayback();
        }, RoutingStrategies.Tunnel, true);
        Playhead.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty) ShowPreview();
        };
        Confirm.Click += (_, _) =>
        {
            var target = Target;
            if (frame?.Clock != target) { Move(seek: target); return; }
            // Seeking by UTC alone would also consume later records tied with this one.
            PausePlayback();
            previewing = false;
            Playhead.Value = CommittedFraction;
            Destination.Text = ResearchWindow.Format(target);
        };
        Capture.Click += (_, _) => Save();
        CaptureFields.IsVisible = Step.IsVisible = Trade.IsVisible = plan.Input.Source != null;
        Opened += (_, _) => Move(seek: initial, exact: mark?.Event is { } e ? new(e.SegmentOrdinal, e.Position) : null);
        Closed += (_, _) =>
        {
            this.displayTime.Changed -= Relabel;
            closed = true;
            Cancel();
            group?.Dispose();
            group = null;
        };
        Ready();
    }

    private void Relabel()
    {
        Fast.DisplayZone = Slow.DisplayZone = Zone;
        TitleText.Text = $"{Zone.Format(plan.Start)} – {Zone.Format(plan.End)}";
        if (mark != null)
            BookmarkText.Text = $"{mark.Name} · {ResearchWindow.BookmarkTime(mark, Zone)}" +
                (mark.Price is { } price ? FormattableString.Invariant($" · price {price}") : "") + $"   {mark.Note}";
        if (frame != null) ShowClock(frame);
        ShowPreview();
    }

    private void ShowPreview() => Preview.Text = $"Preview {Zone.Format(Target, "yyyy-MM-dd HH:mm:ss.fffffff")}";

    private void Ready()
    {
        bool idle = busy == null;
        Play.IsEnabled = Step.IsEnabled = Trade.IsEnabled = Candle.IsEnabled = idle && frame is { Finished: false };
        Pause.IsEnabled = playing;
        Playhead.IsEnabled = Confirm.IsEnabled = frame != null;
        Speed.IsEnabled = idle;
        Capture.IsEnabled = idle && frame?.Cursor != null;
        CancelSeek.IsEnabled = !idle;
    }

    private void PausePlayback()
    {
        if (!moving || frame == null) return;
        Cancel();
        Destination.Text = ResearchWindow.Format(frame.Clock);
        Feedback.Text = "Paused on the last displayed frame.";
    }

    private void Cancel()
    {
        moving = playing = false;
        busy?.Cancel();
        busy = null;
        Feedback.Text = "Canceled · paused on the last displayed frame.";
        Ready();
    }

    // Only the operation that holds the generation may publish a frame or return its reader.
    // A canceled forward move discards the mutable reader. Resume from the displayed cursor.
    private async void Move(ReplayMove move = ReplayMove.Clock, DateTimeOffset? seek = null,
        EventAddress? exact = null, bool play = false)
    {
        Cancel();
        using var owner = busy = new();
        var stop = owner.Token;
        moving = true;
        playing = play;
        previewing = false;
        Ready();
        int speed = Rates[Speed.SelectedIndex];
        ReplayGroup? worker = null;
        try
        {
            Feedback.Text = "Preparing synchronized charts · verifying recordings and rebuilding market state…";
            if (seek == null && (!play || plan.ReadAhead > 0 || group?.Speed == speed)) { worker = group; group = null; }
            if (worker == null)
            {
                worker = new(plan with { Speed = speed });
                var position = seek ?? frame?.Clock ?? initial;
                var address = seek != null ? exact : frame?.Cursor;
                var notice = seek == null ? frame?.Notice : exact == null ? null : mark?.Notice;
                var first = await Task.Run(() => worker.Advance(position, exact: address, notice: notice, stop: stop), stop);
                stop.ThrowIfCancellationRequested();
                if (seek != null) Present(first);
            }
            if (seek == null && !play)
            {
                var next = await Task.Run(() => worker.Advance(frame!.Clock, move, stop: stop), stop);
                stop.ThrowIfCancellationRequested();
                Present(next);
            }
            if (play)
            {
                var origin = frame!.Clock;
                var timer = Stopwatch.StartNew();
                Feedback.Text = $"Playing at {speed}× · {worker.Capacity:N0} buffered records maximum";
                while (playing && !frame.Finished)
                {
                    var target = origin + timer.Elapsed * speed;
                    if (target > plan.End) target = plan.End;
                    var next = await Task.Run(() => worker.Advance(target, stop: stop), stop);
                    stop.ThrowIfCancellationRequested();
                    Present(next);
                    await Task.Delay(32, stop);
                }
            }
            stop.ThrowIfCancellationRequested();
            group?.Dispose();
            group = worker;
            worker = null;
            Destination.Text = ResearchWindow.Format(frame!.Clock);
            Feedback.Text = $"Paused · read-ahead limit {group.Capacity:N0} records · drag to preview, then choose Seek preview.";
        }
        catch (Exception ex) { if (owner == busy) Feedback.Text = ex.Message; }
        finally
        {
            worker?.Dispose();
            if (owner == busy) { busy = null; moving = playing = false; Ready(); }
        }
    }

    private void Present(ResearchFrame next)
    {
        // A newly sized reader can publish many frames before playback pauses.
        // Never allow cancellation to resurrect the previous reader behind them.
        group?.Dispose();
        group = null;
        for (int i = 0; i < next.Charts.Count; i++)
        {
            var chart = i == 0 ? Fast : Slow;
            var series = next.Charts[i];
            var view = new HistoryView(plan.Input, series.Candles);
            ResearchPane.Present(chart, view, frame != null);
            if (series.Levels.Length != 0) ResearchPane.Footprint(chart, view, series.Levels, next.Cursor?.Position);
            if (mark?.Price is { } price) chart.SetPriceMarker((mark.ReplayClock ?? mark.Start, price));
        }
        frame = next;
        ShowClock(next);
        static string Best(IReadOnlyList<BookLevel> side) => side.Count == 0 ? "empty" : $"{side[0].Quantity} @ {side[0].PriceNanos / 1e9m}";
        Book.Text = next.Depth is { } depth ?
            (depth.Status == DepthStatus.Available ? $"Bid {Best(depth.Bids)}   ·   Ask {Best(depth.Asks)}" : $"Depth unavailable · {depth.Status}") +
            (next.Latest is { } trade ? $"   ·   Last execution {trade.Print.Quantity} @ {trade.Print.PriceNanos / 1e9m}" : "") :
            "Candle-only replay · published minutes only. Intrabar order, executions and MBO depth are unavailable.";
        if (!previewing) Playhead.Value = CommittedFraction;
        ShowPreview();
        if (!playing) Destination.Text = ResearchWindow.Format(next.Clock);
    }

    private void ShowClock(ResearchFrame next)
    {
        Clock.Text = Zone.Format(next.Clock, "yyyy-MM-dd HH:mm:ss.fffffff") +
            (next.Cursor is { } cursor ? $"   ·   segment {cursor.Segment + 1}   ·   record {cursor.Position.Record}   ·   {ExchangeTime(cursor.Position, Zone)}" : "") +
            ResearchWindow.NoticeLabel(next.Notice) +
            (next.InGap ? "   ·   recording gap" : "");
    }

    internal static string ExchangeTime(ReplayPosition position, DisplayTimeZone? zone = null) =>
        (zone ?? DisplayTimeZone.Utc).FormatNanoseconds(position.EventNanoseconds);

    private async void Save()
    {
        if (frame?.Cursor == null || busy != null) return;
        using var owner = busy = new();
        Ready();
        try
        {
            var captured = frame;
            var name = NameEntry.Text?.Trim() ?? "";
            var note = NoteEntry.Text ?? "";
            decimal? price = ResearchWindow.OptionalPrice(PriceEntry);
            Feedback.Text = "Verifying exact event…";
            await Task.Run(() => journal.SaveExact(plan, captured, name, note, price, year, owner.Token), owner.Token);
            if (!closed) saved();
            if (busy == owner) Feedback.Text = "Exact event saved.";
        }
        catch (Exception ex) { if (busy == owner) Feedback.Text = ex.Message; }
        finally { if (busy == owner) { busy = null; Ready(); } }
    }
}
