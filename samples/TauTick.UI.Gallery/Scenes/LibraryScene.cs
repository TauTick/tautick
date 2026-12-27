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
        panel.AddRequested += _ =>
        {
            FolderItem other = new("/synthetic/December", "Folder unavailable. Reconnect and rescan.",
                "Previous inventory · 1 recording", [new("Last seen", "day-01.dbn.zst", "SYN · End unknown")]);
            panel.ShowInventory([sample, other], other.Path);
            panel.ShowStatus("Synthetic folder added.", false);
        };
        panel.RescanRequested += () => panel.ShowStatus("Scanning synthetic recordings · 2 checked", true);
        panel.CancelRequested += () => panel.ShowStatus("Canceled. Previous inventory retained.", false);
        return panel;
    }
}
