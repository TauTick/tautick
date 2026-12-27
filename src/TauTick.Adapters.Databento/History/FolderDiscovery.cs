using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace TauTick.Adapters.Databento;

public enum FolderScanState { Pending, Complete, Unavailable, Canceled }
public enum FileChange { New, Unchanged, Changed, Missing, Unreadable }
public sealed record LibraryFile(string Path, FileChange Change, string? Problem, RecordingHeader? Header, bool Verified);
public sealed record LibraryFolder(string Path, FolderScanState State, DateTimeOffset? AttemptUtc,
    string? Problem, IReadOnlyList<LibraryFile> Files);

public sealed partial class LocalMarketData
{
    /// <summary>Read the last inventory without touching the original folders or preparing data.</summary>
    public IReadOnlyList<LibraryFolder> FolderInventory(CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        using var catalog = new HistoryCatalog(root);
        return catalog.Folders(folderDatabase).Select(path => catalog.FolderReport(path, cancellation)).ToArray();
    }

    /// <summary>Remember a directory before attempting discovery, so even an offline folder can be retried.</summary>
    public void AddFolder(string path, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        using var catalog = new HistoryCatalog(root);
        var folders = catalog.Folders(folderDatabase, folder);
        Scan(catalog, folders.First(f => PathComparer.Equals(folder, f)), cancellation);
    }

    public void RescanFolders(CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        using var catalog = new HistoryCatalog(root);
        foreach (var folder in catalog.Folders(folderDatabase))
        {
            cancellation.ThrowIfCancellationRequested();
            Scan(catalog, folder, cancellation);
        }
    }

    private void Scan(HistoryCatalog catalog, string folder, CancellationToken cancellation)
    {
        long version = catalog.BeginObservation();
        var pending = new Dictionary<string, ScannedFile>(PathComparer);
        var headers = new List<(RecordingHeader Header, FileSnapshot Stamp)>();
        try
        {
            progress?.Invoke(new("folder", folder, 0));
            var previous = catalog.PreviousFiles(folder, cancellation);
            foreach (var path in Directory.EnumerateFiles(folder, "*.dbn.zst"))
            {
                cancellation.ThrowIfCancellationRequested();
                if (FuturesContract.IsDefinition(path) || pending.ContainsKey(path)) continue;

                previous.Remove(path, out var prior);
                var registered = catalog.RegisteredStamp(path);
                long? bytes = null;
                try
                {
                    var stamp = FileSnapshot.Read(path);
                    if (registered != stamp)
                    {
                        var read = catalog.ScanHeader(path, version, cancellation);
                        stamp = read.Stamp;
                        headers.Add((read.Header, stamp));
                        bytes = read.Bytes;
                    }
                    var change = (prior ?? registered) is not { } before ? FileChange.New :
                        before == stamp ? FileChange.Unchanged : FileChange.Changed;
                    pending.Add(path, new(path, change, stamp, null));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                    or DatabentoDotNet.Dbn.DbnException or ZstdSharp.ZstdException or ArgumentException or OverflowException)
                {
                    pending.Add(path, new(path, FileChange.Unreadable, prior ?? registered, ex.Message));
                }
                if (bytes != null) progress?.Invoke(new("register", path, bytes.Value));
                progress?.Invoke(new("scan", path, pending.Count));
            }

            // An interrupted enumeration cannot establish absence. Recheck the
            // directory after the last header, before publishing any removals.
            cancellation.ThrowIfCancellationRequested();
            if (!File.GetAttributes(folder).HasFlag(FileAttributes.Directory))
                throw new IOException("The source path is no longer a directory.");
            foreach (var (path, stamp) in previous)
            {
                cancellation.ThrowIfCancellationRequested();
                pending.Add(path, new(path, FileChange.Missing, stamp, null));
            }
            progress?.Invoke(new("publish", folder, pending.Count));
            catalog.PublishFolder(folder, version, FolderScanState.Complete, null, pending.Values, headers, cancellation);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            catalog.PublishFolder(folder, version, FolderScanState.Canceled, null);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            catalog.PublishFolder(folder, version, FolderScanState.Unavailable, ex.Message);
        }
    }
}

internal sealed record ScannedFile(string Path, FileChange Change, FileSnapshot? Stamp, string? Problem);

internal sealed partial class HistoryCatalog
{
    // The desktop places just the folder preferences outside its replaceable history directory.
    public List<string> Folders(string? database, string? add = null)
    {
        using var command = connection.CreateCommand();
        if (database != null)
        {
            command.CommandText = "ATTACH DATABASE $file AS preferences";
            command.Parameters.AddWithValue("$file", database);
            command.ExecuteNonQuery();
        }
        string schema = database == null ? "main" : "preferences";
        command.CommandText = $"""
            CREATE TABLE IF NOT EXISTS {schema}.source_folders (key TEXT PRIMARY KEY, path TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS folder_scans (
                folder TEXT PRIMARY KEY, version INTEGER NOT NULL, state TEXT NOT NULL, attempted TEXT NOT NULL,
                problem TEXT, files TEXT NOT NULL);
            """;
        command.ExecuteNonQuery();
        if (add != null)
        {
            command.CommandText = $"INSERT OR IGNORE INTO {schema}.source_folders VALUES ($key,$path)";
            command.Parameters.AddWithValue("$key", LocalMarketData.PathKey(add));
            command.Parameters.AddWithValue("$path", add);
            command.ExecuteNonQuery();
        }
        command.CommandText = $"SELECT path FROM {schema}.source_folders ORDER BY rowid";
        using var rows = command.ExecuteReader();
        var folders = new List<string>();
        while (rows.Read()) folders.Add(rows.GetString(0));
        return folders;
    }

    public FileSnapshot? RegisteredStamp(string path)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT registered_stamp FROM recordings WHERE path=$path";
        command.Parameters.AddWithValue("$path", RecordingPath(path));
        return command.ExecuteScalar() is string json ? JsonSerializer.Deserialize<FileSnapshot?>(json) : null;
    }

    public Dictionary<string, FileSnapshot?> PreviousFiles(string folder, CancellationToken cancellation)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT value FROM folder_scans, json_each(files) WHERE folder=$folder
            """;
        command.Parameters.AddWithValue("$folder", folder);
        using var rows = command.ExecuteReader();
        var previous = new Dictionary<string, FileSnapshot?>(LocalMarketData.PathComparer);
        while (rows.Read())
        {
            cancellation.ThrowIfCancellationRequested();
            var file = JsonSerializer.Deserialize<ScannedFile>(rows.GetString(0))!;
            previous.Add(file.Path, file.Stamp);
        }
        return previous;
    }

    // One publication per fully enumerated folder. No locks during filesystem reads
    // or progress callbacks. A newer attempt wins even when it finishes first.
    public void PublishFolder(string folder, long version, FolderScanState state, string? problem,
        IEnumerable<ScannedFile>? files = null, List<(RecordingHeader Header, FileSnapshot Stamp)>? headers = null,
        CancellationToken cancellation = default)
    {
        string? json = files == null ? null : JsonSerializer.Serialize(files);
        cancellation.ThrowIfCancellationRequested();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO folder_scans VALUES ($folder,$version,$state,$time,$problem,coalesce($files,'[]'))
            ON CONFLICT(folder) DO UPDATE SET version=$version, state=$state, attempted=$time,
                problem=$problem, files=coalesce($files,folder_scans.files)
            WHERE folder_scans.version < $version
            """;
        command.Parameters.AddWithValue("$folder", folder);
        command.Parameters.AddWithValue("$version", version);
        command.Parameters.AddWithValue("$state", state.ToString());
        command.Parameters.AddWithValue("$time", DateTimeOffset.UtcNow);
        command.Parameters.AddWithValue("$problem", (object?)problem ?? DBNull.Value);
        command.Parameters.AddWithValue("$files", (object?)json ?? DBNull.Value);
        if (command.ExecuteNonQuery() == 0) return;
        if (headers != null)
            foreach (var (header, stamp) in headers)
            {
                cancellation.ThrowIfCancellationRequested();
                Register(transaction, header, version, stamp);
            }
        cancellation.ThrowIfCancellationRequested();
        transaction.Commit();
    }

    public LibraryFolder FolderReport(string folder, CancellationToken cancellation)
    {
        using var command = connection.CreateCommand();
        const string filePath = "json_extract(f.value,'$.Path')";
        string registered = OperatingSystem.IsWindows()
            ? $"(SELECT path FROM windows_recording_paths WHERE key=path_key({filePath}))" : filePath;
        command.CommandText = $"""
            SELECT state,attempted,problem,f.value,r.header,r.verification
            FROM folder_scans s LEFT JOIN json_each(s.files) f
            LEFT JOIN recordings r ON r.path={registered}
            WHERE folder=$folder
            """;
        command.Parameters.AddWithValue("$folder", folder);
        using var rows = command.ExecuteReader();
        if (!rows.Read()) return new(folder, FolderScanState.Pending, null, null, []);
        var state = Enum.Parse<FolderScanState>(rows.GetString(0));
        var time = rows.GetDateTimeOffset(1);
        string? problem = rows.IsDBNull(2) ? null : rows.GetString(2);
        var files = new List<LibraryFile>();
        do
        {
            cancellation.ThrowIfCancellationRequested();
            if (rows.IsDBNull(3)) break;
            var file = JsonSerializer.Deserialize<ScannedFile>(rows.GetString(3))!;
            var header = rows.IsDBNull(4) ? null : JsonSerializer.Deserialize<RecordingHeader>(rows.GetString(4));
            var verified = rows.IsDBNull(5) ? null : JsonSerializer.Deserialize<Verification>(rows.GetString(5));
            bool available = state == FolderScanState.Complete && file.Change is not (FileChange.Missing or FileChange.Unreadable);
            files.Add(new(file.Path, file.Change, file.Problem, header,
                available && file.Stamp is { } stamp && verified?.Matches(stamp) == true));
        } while (rows.Read());
        return new(folder, state, time, problem, files);
    }
}
