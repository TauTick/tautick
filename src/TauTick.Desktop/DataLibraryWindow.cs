using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TauTick.Adapters.Databento;
using TauTick.UI;

namespace TauTick.Desktop;

internal sealed partial class DataLibraryWindow : Window
{
    private readonly DataLibraryPanel panel = new();
    private readonly string root;
    private CancellationTokenSource? active;
    private bool closed;
    internal bool ImportRequested { get; private set; }

    public DataLibraryWindow(string root)
    {
        this.root = root;
        Title = "TauTick — Data Library";
        Width = 760; Height = 680; MinWidth = 440; MinHeight = 480;
        Content = panel;
        panel.ImportRequested += () => { ImportRequested = true; Close(); };
        panel.AddRequested += async path => await Run(add: true, path: path);
        panel.RescanRequested += async () => await Run();
        panel.CancelRequested += Cancel;
        panel.PreviewRequested += async scope => await RunCache(scope);
        panel.CheckRequested += async () => await RunCache(action: CacheAction.CheckIntegrity);
        panel.ClearRequested += async () => await RunCache(action: CacheAction.Clear);
        panel.RebuildRequested += async () => await RunCache(action: CacheAction.Rebuild);
        panel.CacheClosed += async () =>
        {
            preview = null;
            if (refreshInventory) await Run(readOnly: true);
            refreshInventory = false;
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (active != null) Cancel();
            else if (panel.Managing) panel.CloseCache();
            else Close();
        };
        Opened += async (_, _) =>
        {
            // A pointer-opened X11 dialog can leave keyboard focus on its disabled owner.
            // Request activation only at open, never when the inventory finishes loading.
            if (IsDialog && !IsActive && Owner is Window { IsActive: true }) Activate();
            await Run(readOnly: true);
        };
        Closed += (_, _) => { closed = true; active?.Cancel(); };
    }

    private void Cancel()
    {
        active?.Cancel();
        if (panel.Managing) panel.ShowCacheProgress("Canceling…");
        else panel.ShowStatus("Canceling…", true);
    }

    private async Task Run(bool readOnly = false, bool add = false, string? path = null)
    {
        if (closed || active != null) return;
        using var operation = new CancellationTokenSource();
        active = operation;
        var stop = operation.Token;
        string status = "Ready";
        try
        {
            if (add)
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    path = (await StorageProvider.OpenFolderPickerAsync(new() { Title = "Add MBO folder" }))
                        .FirstOrDefault()?.TryGetLocalPath();
                    if (path == null || closed) return;
                }
                if (!Path.IsPathFullyQualified(path))
                    throw new ArgumentException("Enter an absolute folder path or clear the field to browse.");
                path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            }

            panel.ShowStatus(readOnly ? "Reading saved inventory…" : "Scanning folders…", true);
            var timer = Stopwatch.StartNew();
            void Progress(HistoryProgress update)
            {
                if (update.Stage == "register" || update.Stage == "scan" && timer.ElapsedMilliseconds < 100) return;
                timer.Restart();
                Dispatcher.UIThread.Post(() =>
                {
                    if (active == operation && !stop.IsCancellationRequested)
                        panel.ShowStatus(update.Stage == "publish"
                            ? $"Saving inventory · {update.Count} entries · {update.Path}"
                            : $"Scanning · {update.Count} checked in this folder · {update.Path}", true);
                });
            }

            var result = await Task.Run(() =>
            {
                var history = DesktopStorage.History(root, Progress);
                bool canceled = false;
                try
                {
                    if (add) history.AddFolder(path!, stop);
                    else if (!readOnly) history.RescanFolders(stop);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { canceled = true; }
                var folders = history.FolderInventory(readOnly ? stop : default);
                return (Items: folders.Select(Describe).ToArray(), Canceled: canceled,
                    Problems: folders.Any(f => f.State != FolderScanState.Complete ||
                        f.Files.Any(file => file.Change is FileChange.Missing or FileChange.Unreadable)));
            });
            if (closed) return;
            if (add) panel.ClearPath();
            var select = result.Items.FirstOrDefault(f => string.Equals(f.Path, path,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
            panel.ShowInventory(result.Items, select?.Path);
            status = result.Canceled ? "Scan canceled. Completed folders are saved. Rescan to finish." :
                result.Problems ? "Some files or folders need attention. Check the paths below and rescan." :
                result.Items.Length == 0 ? "Folders are scanned only when you ask." :
                readOnly ? "Saved inventory · Rescan to check for changes." :
                add ? "Folder scanned. Select a folder to inspect its recordings." : "Scan complete.";
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            status = "Reading canceled. Reopen the Data Library to see saved folders.";
        }
        catch (Exception ex)
        {
            status = $"Could not update the Data Library. {ex.Message}";
        }
        finally
        {
            active = null;
            if (!closed) panel.ShowStatus(status, false);
        }
    }

    private static FolderItem Describe(LibraryFolder folder)
    {
        bool previous = folder.State != FolderScanState.Complete;
        string counts = string.Join(" · ", Enum.GetValues<FileChange>().Select(change =>
            $"{folder.Files.Count(f => f.Change == change)} {change.ToString().ToLowerInvariant()}"));
        string result = folder.State switch
        {
            FolderScanState.Unavailable => $"Unavailable. Check the connection and rescan. {folder.Problem}",
            FolderScanState.Canceled => "Canceled. Rescan to finish.",
            FolderScanState.Pending => "No saved scan. Choose Rescan.",
            _ => counts
        };
        if (folder.AttemptUtc is { } time) result = $"{time:yyyy-MM-dd HH:mm:ss} UTC · {result}";
        string count = folder.Files.Count == 1 ? "1 file" : $"{folder.Files.Count} files";
        string caption = previous ? "Previous inventory · Availability unknown" :
            folder.Files.Count == 0 ? "No daily MBO files found directly in this folder." :
            $"{count} · Provisional receive times (UTC) · Coverage unconfirmed";
        var files = folder.Files.OrderBy(f => f.Change == FileChange.Unchanged).ThenBy(f => f.Path, StringComparer.Ordinal)
            .Select(f => new InventoryItem(previous ? "Last scan" : f.Change.ToString(), Path.GetFileName(f.Path),
                Detail(f, previous))).ToArray();
        return new(folder.Path, result, caption, files);
    }

    private static string Detail(LibraryFile file, bool previous)
    {
        string action = previous ? "Rescan to check availability." : file.Change switch
        {
            FileChange.Unreadable => $"Check permissions or replace the recording and rescan. {file.Problem}",
            FileChange.Missing => "Restore the recording and rescan.",
            _ => file.Verified ? "Verified revision" : "Verify on load"
        };
        if (file.Header is not { } header) return action;
        string symbols = string.Join(", ", header.Contracts.Take(3).Select(c => $"{c.Symbol} ({c.Id})"));
        if (header.Contracts.Length == 0) symbols = "No contract mappings";
        if (header.Contracts.Length > 3) symbols += $" +{header.Contracts.Length - 3} more";
        string end = header.DeclaredEnd is { } value ? Timestamp(value) : "unknown end";
        return $"{symbols} · {Timestamp(header.DeclaredStart)} to {end} · {action}";
    }

    internal static string Timestamp(ulong nanoseconds)
    {
        var time = DateTimeOffset.FromUnixTimeSeconds((long)(nanoseconds / 1_000_000_000));
        ulong fraction = nanoseconds % 1_000_000_000;
        return $"{time:yyyy-MM-dd HH:mm:ss}" + (fraction == 0 ? "" : $".{fraction:000000000}");
    }
}
