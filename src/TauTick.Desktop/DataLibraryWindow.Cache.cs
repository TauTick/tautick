using System.Diagnostics;
using Avalonia.Threading;
using TauTick.Adapters.Databento;
using TauTick.UI;

namespace TauTick.Desktop;

internal sealed partial class DataLibraryWindow
{
    private CachePreview? preview;
    private bool refreshInventory;

    private async Task RunCache(CacheScope? scope = null, CacheAction? action = null)
    {
        if (closed || active != null || action != null && preview == null) return;
        using var operation = new CancellationTokenSource();
        active = operation;
        Synthetic.IsEnabled = false;
        var stop = operation.Token;
        var plan = preview;
        preview = null;
        var results = new List<CacheResult>();
        string title = action switch
        {
            CacheAction.CheckIntegrity => "Checking integrity",
            CacheAction.Clear => "Clearing cache",
            CacheAction.Rebuild => "Rebuilding",
            _ => "Reading preview"
        };
        try
        {
            Panel.ShowCacheProgress($"{title}…", loadingPreview: scope != null);
            var timer = Stopwatch.StartNew();
            int? total = action == null ? null : plan!.WorkCount(action.Value);
            void Progress(HistoryProgress update)
            {
                if (timer.ElapsedMilliseconds < 100) return;
                timer.Restart();
                string detail = update.Stage switch
                {
                    "verify" => $"Verifying {Size(update.Count)}",
                    "decode" => $"Decoding {Size(update.Count)}",
                    "publish" => "Publishing",
                    _ when update.Stage.StartsWith("check-") || update.Stage.StartsWith("validate-")
                        => $"Checking block {update.Count:N0}",
                    _ => update.Message ?? "Preparing"
                };
                string count = total == null ? $"{results.Count} complete" : $"{results.Count} of {total} complete";
                string text = $"{title} · {count} · {detail} · {SourceName(update.Path)}";
                Dispatcher.UIThread.Post(() =>
                {
                    if (!closed && active == operation && !stop.IsCancellationRequested)
                        Panel.ShowCacheProgress(text);
                });
            }

            var library = DesktopStorage.History(root, Progress);
            if (scope != null)
            {
                var (snapshot, lines) = await Task.Run(() =>
                {
                    var paths = scope.Files?.Select(name => Path.Combine(scope.Folder!, name)).ToArray();
                    var snapshot = library.PreviewCache(scope.Folder, paths, stop);
                    return (snapshot, PreviewLines(snapshot));
                }, stop);
                if (closed) return;
                stop.ThrowIfCancellationRequested();
                preview = snapshot;
                string count = snapshot.Recordings.Count == 1 ? "1 recording" : $"{snapshot.Recordings.Count} recordings";
                string totals = $"{count} · {snapshot.Items.Count} series · " +
                    $"{Size(snapshot.ReclaimableBytes)} reclaimable · {snapshot.Items.Count(i => i.Protection != null)} protected";
                bool hasFiles = snapshot.Items.Count != 0 || snapshot.Recordings.Count != 0;
                string message = !hasFiles ? "No registrations here. Add a folder or rescan." :
                    snapshot.Items.Any(i => i.InvalidIdentity) ? "Damaged catalog entries are protected. Check integrity for details." :
                    snapshot.Recordings.Any(r => r.AmbiguousHistory) ? "Open the intended recording to resolve its history, then preview again." :
                    snapshot.Recordings.Any(r => r.Revision == null) ? "Check integrity to find and check any shared series for unverified recordings." :
                    snapshot.Items.Count == 0 ? "No prepared series. Open a chart to prepare candles." :
                    "Preview only. Back to folders cancels without changes.";
                Panel.ShowCache(totals, lines, message, hasFiles, snapshot.Items.Any(i => i.CanClear),
                    snapshot.Items.Any(i => i.CanRebuild));
                return;
            }

            refreshInventory = true;
            await Task.Run(() => library.ManageCache(plan!, action!.Value, stop, results.Add), stop);
            if (!closed) ShowResults(results, "Complete");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            if (!closed) ShowResults(results, "Canceled");
        }
        catch (Exception ex)
        {
            if (!closed) ShowResults(results, "Stopped", ex.Message);
        }
        finally { active = null; Synthetic.IsEnabled = true; }
    }

    private void ShowResults(List<CacheResult> results, string state, string? error = null)
    {
        var lines = results.OrderByDescending(r => r.Outcome is not (CacheOutcome.Verified or CacheOutcome.Rebuilt or CacheOutcome.Cleared))
            .Select(r => new CacheLine($"{r.Outcome} · {(r.Item == null ? "Original" : Series(r.Item))} · {SourceName(r.Path)}",
                r.Path.Length == 0 ? r.Detail : $"{r.Detail}\nOriginal · {r.Path}")).ToList();
        if (error != null) lines.Insert(0, new("Check access and retry", error));
        string counts = string.Join(" · ", results.GroupBy(r => r.Outcome).Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}"));
        Panel.ShowCache(counts == "" ? state : $"{state} · {counts}", lines,
            state == "Complete" ? "Preview again to review protection and choose another action." :
            "Completed entries are retained. Preview again to check what remains.", results: true);
    }

    private static CacheLine[] PreviewLines(CachePreview snapshot)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var known = snapshot.Recordings.Select(s => s.Path).ToHashSet(comparer);
        var byPath = snapshot.Items.ToLookup(i => i.Paths.FirstOrDefault(known.Contains) ?? "", comparer);
        var lines = new List<CacheLine>();
        foreach (var source in snapshot.Recordings)
        {
            string verified = source.AmbiguousHistory ? "Multiple prior revisions · Last verified revision unknown" :
                source.Revision == null ? "Not yet verified" :
                source.VerifiedUtc == null ? $"Prior verified revision · {source.Revision[..12]} · Verification time unknown" :
                $"Last verified {source.VerifiedUtc:yyyy-MM-dd HH:mm} UTC · {source.Revision[..12]}";
            lines.Add(new(source.Path, verified));
            AddSeries(source.Path);
        }
        if (byPath.Contains(""))
        {
            lines.Add(new("No recording path", "These series appear only in Whole library."));
            AddSeries("");
        }
        return lines.ToArray();

        void AddSeries(string path)
        {
            foreach (var item in byPath[path])
            {
                string dates = item.ExchangeDays.Count == 0 ? "" : " · Trades on " +
                    string.Join(", ", item.ExchangeDays.Select(d => d.ToString("yyyy-MM-dd"))) + " UTC";
                string status = item.InvalidIdentity ? $"Protected · {Size(item.Bytes)}" :
                    item.Interrupted ? "Interrupted rebuild" : item.Cleared ? "Cleared" :
                    item.Damaged ? $"Damaged or missing · {Size(item.Bytes)}" : Size(item.Bytes);
                string shared = item.Paths.Count < 2 ? "" : $" · Shared by {item.Paths.Count} selected recordings";
                string eligibility = item.Protection ?? (item.Paths.Count == 0 && !item.Legacy ? "Verify an exact copy to rebuild" :
                    item.Interrupted ? "Choose Rebuild to retry" :
                    item.Cleared ? "Rebuild available" : "Eligible");
                if (item.Legacy) eligibility += " · Legacy format supports clearing only";
                lines.Add(new($"{Series(item)} · {status}", $"{eligibility}{shared}{dates}"));
            }
        }
    }

    private static string SourceName(string path) => path.Length == 0 ? "No recording path" : Path.GetFileName(path);

    private static string Series(CacheItem item)
    {
        static string Label(string series) => series switch
        {
            "clock" => "Event clock",
            "m1" => "M1 candles and longer widths",
            _ => "Trades and 15-second candles"
        };
        // Avoid displaying an untrusted instrument, symbol or revision as fact.
        if (item.InvalidIdentity)
            return item.FileName is { } file ? $"{Label(item.Series)} · File {file[..12]}" : "Invalid cache filename";
        return $"{item.Symbol} ({item.Instrument}) · {Label(item.Series)} · {item.Revision[..12]}";
    }

    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):N2} GiB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):N2} MiB",
        >= 1L << 10 => $"{bytes / 1024d:N1} KiB",
        _ => $"{bytes:N0} B"
    };
}
