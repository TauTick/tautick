namespace TauTick.UI.Gallery.Scenes;

internal static class CalendarScene
{
    internal static HistoryPicker Create(string scene, Action folders)
    {
        var picker = new HistoryPicker { Height = 620 };
        DateOnly start = new(2023, 10, 30);
        bool conflict = scene == "conflict";
        DayLabel? Describe(DateOnly day) => (day.DayNumber - start.DayNumber) switch
        {
            0 when conflict => new("Choice", "Competing synthetic recordings · choose A or B"),
            0 => new("Header", "Provisional header · unknown end · no cached candles"),
            2 => new("Quiet", "Checked coverage · known quiet interval · cached candles"),
            3 => new("Gaps", "Checked coverage · 2 gaps · cached candles"),
            4 => new("Missing", "Missing original · cached candles"),
            5 => new("Changed", "Changed since scan · rescan"),
            _ => null
        };
        PickerPreview Preview(PickerDates dates)
        {
            bool contains = dates.First <= start && dates.Last >= start;
            bool pending = contains && conflict && !dates.Choices.ContainsKey(start);
            int files = (contains && !pending && dates.Choices.GetValueOrDefault(start) != "" ? 1 : 0) +
                new[] { start.AddDays(2), start.AddDays(3) }.Count(d => d >= dates.First && d <= dates.Last);
            int missing = dates.Last.DayNumber - dates.First.DayNumber + 1 - files - (pending ? 1 : 0);
            string message = $"SYNZ2023 · {dates.First:yyyy-MM-dd} – {dates.Last:yyyy-MM-dd} UTC · {dates.Timeframe}\n" +
                $"{files} recording{(files == 1 ? "" : "s")} · {missing} missing day{(missing == 1 ? "" : "s")}";
            if (pending) message += " · choose a source";
            return new(message, files > 0 && !pending, contains && conflict
                ? [new(start, [new("A", "A · synthetic primary"), new("B", "B · synthetic backup"), new("", "Omit day")])] : []);
        }
        picker.ShowContracts(scene == "empty" ? [] :
            [new("SYNZ2023", "SYNZ2023 · ID 7 · 2023-12 · synthetic", false, start, Describe, Preview)],
            ["M1", "M5", "M15", "M30", "H1", "H4"], "M15");
        picker.FoldersRequested += folders;
        picker.Canceled += () => picker.FocusFilter();
        picker.OpenRequested += (_, _) => picker.FocusFilter();
        return picker;
    }
}
