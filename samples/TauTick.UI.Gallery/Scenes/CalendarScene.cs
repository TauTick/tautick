namespace TauTick.UI.Gallery.Scenes;

internal static class CalendarScene
{
    internal static HistoryPicker Create(string scene, Action folders)
    {
        var picker = new HistoryPicker { Height = 580, MaxWidth = 760 };
        DateOnly start = new(2026, 10, 30);
        bool conflict = scene == "conflict";
        DayLabel? Describe(DateOnly day)
        {
            if (day < start.AddDays(-17) || day > start.AddDays(27) || day.DayOfWeek == DayOfWeek.Saturday) return null;
            if (day == start && conflict) return new(DayMark.Unchecked, "Competing synthetic recordings · choose A or B");
            if (day >= start.AddDays(21)) return new(DayMark.Unchecked, "Synthetic header only · unknown end");
            if (day.Day is 4 or 16 or 21) return new(DayMark.Partial, "Synthetic interruption 12:00–12:05 UTC");
            return new(DayMark.Available, "Synthetic recording · checked quiet interval 12:00–12:05 UTC");
        }
        PickerContract Item(string symbol, string expiry)
        {
            PickerPreview Preview(PickerDates dates)
            {
                bool contains = dates.First <= start && dates.Last >= start;
                bool pending = contains && conflict && !dates.Choices.ContainsKey(start);
                bool any = Enumerable.Range(-17, 45).Select(start.AddDays).Any(day =>
                    day >= dates.First && day <= dates.Last && Describe(day) != null && dates.Choices.GetValueOrDefault(day) != "");
                return new(pending ? "Choose one recording." : !any ? "No usable recordings in these dates." : "",
                    any && !pending, contains && conflict
                        ? [new(start, [new("A", "A · synthetic primary"), new("B", "B · synthetic backup"), new("", "Omit day")])] : [], expiry);
            }
            return new(symbol, "E-mini S&P 500", $"{symbol} · E-mini S&P 500 · {expiry}", start, Describe, Preview);
        }
        PickerContract Mapping(string label) => new("NQZ6", "E-mini Nasdaq-100", $"NQZ6 · Dec 2026 · {label}",
            start, day => day == start ? new(DayMark.Available, label) : null,
            dates => new("", dates.First <= start && start <= dates.Last, [], "Dec 2026"), SourceLabel: label);
        List<PickerContract> contracts = [Item("ESZ6", "Dec 2026"), Item("ESH7", "Mar 2027")];
        if (conflict)
        {
            contracts.Add(new("MNQZ6", "Micro E-mini Nasdaq-100", "MNQZ6 · Micro E-mini Nasdaq-100 · Dec 2026",
                start, Describe, dates => new("", dates.First <= start && start <= dates.Last, [], "Dec 2026")));
            contracts.AddRange([Mapping("Synthetic primary · ID 7"), Mapping("Synthetic backup · ID 8")]);
        }
        picker.ShowContracts(scene == "empty" ? [] : contracts,
            ["M1", "M5", "M15", "M30", "H1", "H4"], "M5");
        picker.FoldersRequested += folders;
        picker.Canceled += () => picker.FocusFilter();
        picker.OpenRequested += (_, _) => picker.FocusFilter();
        return picker;
    }
}
