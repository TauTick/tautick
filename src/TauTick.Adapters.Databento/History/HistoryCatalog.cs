using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento;

public sealed record RecordingHeader(string Path, RecordedContract[] Contracts, ulong DeclaredStart, ulong? DeclaredEnd);
internal sealed record SourceStamp(long Length, long ModifiedTicks)
{
    public static SourceStamp Read(string path)
    {
        // Inspect the recording behind a symbolic link. Both values must refer to
        // the same open file, without reading any of its contents.
        using var handle = File.OpenHandle(path);
        return new(RandomAccess.GetLength(handle), File.GetLastWriteTimeUtc(handle).Ticks);
    }
}
internal sealed record Verification(SourceStamp? Stamp, string Revision, DateTimeOffset VerifiedUtc);
internal sealed record Recording(RecordingHeader Header, Verification? Verification);
internal sealed record Entry(byte[] Digest, TradeCoverageRange[] Coverage, bool Damaged = false);

internal sealed class HistoryCatalog : IDisposable
{
    private readonly SqliteConnection connection;

    public HistoryCatalog(string root)
    {
        Directory.CreateDirectory(root);
        connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(root, "history.sqlite"),
            Pooling = false
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS recordings (
                    path TEXT PRIMARY KEY, day INTEGER NOT NULL, header TEXT NOT NULL,
                    registered_stamp TEXT NOT NULL, verification TEXT);
                CREATE INDEX IF NOT EXISTS by_day ON recordings(day);
                CREATE TABLE IF NOT EXISTS entries (
                    name TEXT PRIMARY KEY, revision TEXT NOT NULL, symbol TEXT NOT NULL,
                    instrument INTEGER NOT NULL, series TEXT NOT NULL, digest BLOB NOT NULL,
                    coverage TEXT NOT NULL, coverage_hash BLOB NOT NULL, damaged INTEGER NOT NULL DEFAULT 0);
                """;
            command.ExecuteNonQuery();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Register(RecordingHeader header, Verification? verification = null)
    {
        // A rescan must never bless a new length/timestamp with an old digest.
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO recordings VALUES ($path, $day, $header, $stamp, $verification)
            ON CONFLICT(path) DO UPDATE SET day=excluded.day, header=excluded.header,
                registered_stamp=excluded.registered_stamp,
                verification=CASE WHEN excluded.verification IS NULL AND recordings.header=excluded.header
                    THEN recordings.verification ELSE excluded.verification END
            """;
        command.Parameters.AddWithValue("$path", header.Path);
        command.Parameters.AddWithValue("$day", (long)(header.DeclaredStart / HistoryProjection.Day));
        command.Parameters.AddWithValue("$header", JsonSerializer.Serialize(header));
        command.Parameters.AddWithValue("$stamp", JsonSerializer.Serialize(verification?.Stamp ?? SourceStamp.Read(header.Path)));
        command.Parameters.AddWithValue("$verification", verification == null ? DBNull.Value : JsonSerializer.Serialize(verification));
        command.ExecuteNonQuery();
    }

    public void RequireReverification(string path, string revision)
    {
        // Keep the last verified revision for offline reads. Only a successful hash and
        // header check can restore the metadata shortcut, even across a process restart.
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE recordings SET verification=json_set(verification, '$.Stamp', NULL)
            WHERE path=$path AND json_extract(verification, '$.Revision')=$revision
            """;
        command.Parameters.AddWithValue("$path", path);
        command.Parameters.AddWithValue("$revision", revision);
        command.ExecuteNonQuery();
    }

    public Recording Select(HistoryRequest request)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT header,verification FROM recordings WHERE day=$day";
        command.Parameters.AddWithValue("$day", (long)(HistoryProjection.Nanos(request.StartUtc) / HistoryProjection.Day));
        using var rows = command.ExecuteReader();
        Recording? selected = null;
        while (rows.Read())
        {
            var header = JsonSerializer.Deserialize<RecordingHeader>(rows.GetString(0))!;
            if (!header.Contracts.Any(c => c.Symbol == request.Symbol)
                || request.SourcePath != null && Path.GetFullPath(request.SourcePath) != header.Path)
                continue;
            if (selected != null)
                throw new InvalidDataException("Multiple recordings for this symbol and UTC day. Select a source path.");
            selected = new(header, rows.IsDBNull(1) ? null : JsonSerializer.Deserialize<Verification>(rows.GetString(1)));
        }
        return selected ?? throw new FileNotFoundException($"No registered recording for {request.Symbol} on {request.StartUtc:yyyy-MM-dd}.");
    }

    public Entry? Find(FileKey key)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT digest,coverage,coverage_hash,damaged FROM entries WHERE name=$name";
        command.Parameters.AddWithValue("$name", key.Name);
        using var row = command.ExecuteReader();
        if (!row.Read())
            return null;
        string coverage = row.GetString(1);
        if (row.GetBoolean(3) || !SHA256.HashData(Encoding.UTF8.GetBytes(coverage)).SequenceEqual((byte[])row[2]))
            return new((byte[])row[0], [], Damaged: true);
        return new((byte[])row[0], JsonSerializer.Deserialize<TradeCoverageRange[]>(coverage)!);
    }

    public void Quarantine(FileKey key)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE entries SET damaged=1 WHERE name=$name";
        command.Parameters.AddWithValue("$name", key.Name);
        command.ExecuteNonQuery();
    }

    public void Publish(string root, List<(HistoryWriter Writer, byte[] Digest)> files,
        IReadOnlyList<TradeCoverageRange> coverage, CancellationToken cancellation)
    {
        string ranges = JsonSerializer.Serialize(coverage);
        using var transaction = connection.BeginTransaction();
        foreach (var (writer, digest) in files)
        {
            cancellation.ThrowIfCancellationRequested();
            var key = writer.Key;
            File.Move(writer.TemporaryPath, Path.Combine(root, key.Name), overwrite: true);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT OR REPLACE INTO entries VALUES ($name,$rev,$symbol,$id,$series,$digest,$coverage,$hash,0)";
            command.Parameters.AddWithValue("$name", key.Name);
            command.Parameters.AddWithValue("$rev", key.Revision);
            command.Parameters.AddWithValue("$symbol", key.Symbol);
            command.Parameters.AddWithValue("$id", key.Instrument);
            command.Parameters.AddWithValue("$series", key.Series);
            command.Parameters.AddWithValue("$digest", digest);
            command.Parameters.AddWithValue("$coverage", ranges);
            command.Parameters.AddWithValue("$hash", SHA256.HashData(Encoding.UTF8.GetBytes(ranges)));
            command.ExecuteNonQuery();
        }
        cancellation.ThrowIfCancellationRequested();
        transaction.Commit();
    }

    public void Dispose() => connection.Dispose();
}
