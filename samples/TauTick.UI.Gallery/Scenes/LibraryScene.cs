namespace TauTick.UI.Gallery.Scenes;

internal static class LibraryScene
{
    public static DataLibraryPanel Create()
    {
        var panel = new DataLibraryPanel { Height = 560 };
        FolderItem sample = new("/synthetic/November", "1 new · 1 unchanged · 1 changed · 0 missing · 1 unreadable",
            "4 recordings · Provisional header times (UTC)",
            [
                new("New", "day-04.dbn.zst", "SYN · 2023-11-04 00:00 to unknown · Verify on load"),
                new("Changed", "day-03.dbn.zst", "SYN · 2023-11-03 00:00 to unknown · Verify on load"),
                new("Unreadable", "bad.dbn.zst", "Invalid header. Replace the file and rescan."),
                new("Unchanged", "day-01.dbn.zst", "SYN · 2023-11-01 00:00 to unknown · Verified revision")
            ]);
        panel.ShowInventory([sample]);
        panel.ShowStatus("Synthetic inventory · Rescan simulates a scan until you cancel.", false);
        panel.ImportRequested += () => panel.ShowStatus("Synthetic file picker requested.", false);
        panel.AddRequested += _ =>
        {
            FolderItem other = new("/synthetic/December", "Folder unavailable. Reconnect and rescan.",
                "Previous inventory · 1 recording", [new("Last seen", "day-01.dbn.zst", "SYN · End unknown")]);
            panel.ShowInventory([sample, other], other.Path);
            panel.ShowStatus("Synthetic folder added.", false);
        };
        panel.RescanRequested += () => panel.ShowStatus("Scanning synthetic recordings · 2 checked", true);
        bool cleared = false;
        panel.PreviewRequested += scope =>
        {
            bool include(string name) => scope.Folder == null || scope.Folder == sample.Path &&
                (scope.Files == null || scope.Files.Contains(name));
            var lines = sample.Files.Where(f => include(f.Name))
                .Select(f => new CacheLine(f.Name, f.Name switch
                {
                    "day-01.dbn.zst" => "SYN · M1 candles · 84 KiB · Pinned",
                    "day-03.dbn.zst" => cleared ? "SYN · M1 candles · Cleared" : "SYN · M1 candles · 32 KiB · Eligible",
                    _ => f.Detail
                })).ToList();
            if (scope.Folder != null && scope.Folder != sample.Path) lines.Add(new(scope.Folder, "Unavailable"));
            bool rebuild = include("day-03.dbn.zst");
            bool clear = rebuild && !cleared;
            panel.ShowCache($"Synthetic preview · {(clear ? 32 : 0)} KiB reclaimable", lines,
                "Rebuild simulates work until you cancel.", true, clear, rebuild);
        };
        panel.CheckRequested += () => panel.ShowCache("Synthetic check", [new("Damaged M1", "Rebuild from the verified original.")],
            "Preview again to rebuild.", results: true);
        panel.RebuildRequested += () => panel.ShowCacheProgress("Rebuilding synthetic candles…");
        panel.ClearRequested += () =>
        {
            cleared = true;
            panel.ShowCache("Synthetic clear", [new("Cleared", "day-03.dbn.zst · M1")], "Preview again to rebuild.", results: true);
        };
        panel.CancelRequested += () =>
        {
            if (panel.Managing) panel.ShowCache("Canceled", [], "Previous data retained.", results: true);
            else panel.ShowStatus("Canceled. Previous inventory retained.", false);
        };
        return panel;
    }
}
