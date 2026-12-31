using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal sealed record Owner(int Version, string Directory, string Worktree, string Host, string Retention,
    string? Task, string? Pr, int Helper, int? Child, int? ExitCode);

internal sealed class RunStore
{
    private readonly string host = $"{Environment.MachineName}-{RuntimeInformation.OSArchitecture}-{Environment.OSVersion.Platform}";
    private readonly string worktree = Environment.CurrentDirectory;
    private readonly string root;

    public RunStore()
    {
        string data = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.Create);
        if (!Path.IsPathFullyQualified(data))
            throw new IOException("Missing local application data directory.");
        root = Path.Combine(data, "TauTick.Build", Key(host), Key(worktree));
        EnsureDirectory(root);
    }

    private static string Key(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];

    public BuildRun Start(string retention, string? task, string? pr)
    {
        string path = Path.Combine(root, Guid.NewGuid().ToString("N"));
        CreateExclusive(path);
        var owner = new Owner(2, path, worktree, host, retention, task, pr, Environment.ProcessId, 0, null);
        return new BuildRun(this, owner, OpenRecord(path, FileMode.CreateNew));
    }

    public string CreateReports(string path)
    {
        string reports = Path.Combine(root, "reports");
        EnsureDirectory(reports);
        string directory = Path.Combine(reports, Path.GetFileName(path));
        CreateExclusive(directory);
        Console.WriteLine($"Reports: {directory}");
        return directory;
    }

    public int Recover(bool clean)
    {
        int result = 0;
        foreach (string path in Directory.EnumerateDirectories(root))
        {
            if (!Guid.TryParseExact(Path.GetFileName(path), "N", out _))
                continue;
            try
            {
                Inspect(path, clean);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"Cleanup failed at {path}: {error.Message}");
                result = 1;
            }
        }
        return result;
    }

    public void Inspect(string path, bool clean, Owner? expected = null)
    {
        FileStream record;
        Owner? owner;
        try
        {
            CheckPath(path);
            record = OpenRecord(path, FileMode.Open);
        }
        catch (Exception error) when (expected is null)
        {
            Console.WriteLine($"Skipped (busy or uncertain): {path} ({error.Message})");
            return;
        }
        using (record)
        {
            try
            {
                owner = JsonSerializer.Deserialize<Owner>(record);
            }
            catch (JsonException)
            {
                owner = null;
            }
            if (owner is not { Version: 2 } || owner.Directory != path || owner.Worktree != worktree || owner.Host != host
                || owner.Helper <= 0 || owner.Child is null or < 0 || owner.Retention is not ("discard" or "on-failure" or "keep")
                || (expected != null && owner != expected))
            {
                if (expected != null)
                    throw new IOException("Ownership could not be verified.");
                Console.WriteLine($"Skipped (uncertain): {path}");
                return;
            }
            if ((expected is null && Live(owner.Helper)) || (owner.Child > 0 && Live(owner.Child.Value)))
            {
                Console.WriteLine($"Skipped (live): {path}");
                return;
            }
            if (expected is null)
                Console.WriteLine($"Run: {path} (task {owner.Task ?? "-"}, PR {owner.Pr ?? "-"})");
            if (owner.Retention == "keep" || (owner.Retention == "on-failure" && owner.ExitCode != 0))
            {
                Console.WriteLine($"Retained: {path}");
                return;
            }
            string lease = Path.Combine(path, WorkerLease.FileName);
            if (!File.Exists(lease))
            {
                Console.WriteLine($"Skipped (missing worker lock): {path}");
                return;
            }
            RejectLink(lease);
            // Background build tools can outlive a short successful launch.
            // Return failures promptly and never wait during list or clean.
            TimeSpan timeout = expected == null ? TimeSpan.Zero :
                TimeSpan.FromSeconds(expected.ExitCode == 0 ? 60 : 1);
            using var workers = WorkerLease.TryClaim(lease, timeout);
            if (workers is null)
            {
                Console.WriteLine($"Skipped (workers active or uncertain): {path} (retry with clean)");
                return;
            }
            if (!clean)
            {
                Console.WriteLine($"Abandoned: {path} (use clean to remove)");
                return;
            }

            // Only descend into our SDK output. Keep the record until deletion succeeds
            // so a locked file can be retried by a subsequent clean.
            string? artifacts = null;
            foreach (string entry in Directory.EnumerateFileSystemEntries(path))
            {
                if (Path.GetFileName(entry) == "artifacts")
                    artifacts = entry;
                else if (Path.GetFileName(entry) is not ("owner.json" or WorkerLease.FileName))
                    throw new IOException($"Unrecognized entry: {entry}");
            }
            if (artifacts != null)
            {
                CheckTree(artifacts);
                Directory.Delete(artifacts, recursive: true);
            }
        }
        File.Delete(Path.Combine(path, WorkerLease.FileName));
        File.Delete(Path.Combine(path, "owner.json"));
        Directory.Delete(path);
        Console.WriteLine($"Removed: {path}");
    }

    private static bool Live(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (Exception)
        {
            return true; // An inaccessible PID might still be using the files.
        }
    }

    private static FileStream OpenRecord(string path, FileMode mode)
    {
        string file = Path.Combine(path, "owner.json");
        if (mode == FileMode.Open)
            RejectLink(file);
        return new FileStream(file, mode, FileAccess.ReadWrite, FileShare.None);
    }

    private static void EnsureDirectory(string path)
    {
        if (Path.GetDirectoryName(path) is { } parent)
            EnsureDirectory(parent);
        Directory.CreateDirectory(path);
        RejectLink(path);
    }

    private static void CheckPath(string path)
    {
        for (string? part = path; part != null; part = Path.GetDirectoryName(part))
            RejectLink(part);
    }

    private static void CheckTree(string path)
    {
        RejectLink(path);
        foreach (string entry in Directory.EnumerateFileSystemEntries(path))
        {
            if (Directory.Exists(entry))
                CheckTree(entry);
            else
                RejectLink(entry);
        }
    }

    private static void RejectLink(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException($"Unexpected link: {path}");
    }

    // Directory.CreateDirectory also succeeds for pre-existing directories.
    private static void CreateExclusive(string path)
    {
        const int userOnly = (int)(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        bool created = OperatingSystem.IsWindows() ? CreateDirectoryW(path, IntPtr.Zero) : mkdir(path, userOnly) == 0;
        if (!created)
            throw new IOException($"Cannot allocate {path} (OS error {Marshal.GetLastPInvokeError()}).");
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateDirectoryW(string path, IntPtr attributes);

    [DllImport("libc", SetLastError = true)]
    private static extern int mkdir(string path, int mode);
}
