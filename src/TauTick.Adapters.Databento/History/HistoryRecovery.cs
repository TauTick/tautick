using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace TauTick.Adapters.Databento;

internal sealed partial class HistoryCatalog
{
    // The intent survives until the same commit that changes entries. A retired
    // file with a live intent is still the catalog's generation, not garbage.
    private sealed record Replacement(Guid Id, byte[] Digest, SourceStamp Previous, SourceStamp Incoming)
    {
        public bool Matches(FileInfo backup, SourceStamp saved, string target, SourceStamp? current)
        {
            string identity = Path.GetFileName(target)[..64];
            return saved == Previous && new HistoryFileEvidence(identity, Digest).Matches(backup) &&
                (current == null || current == Previous ||
                    current == Incoming && new HistoryFileEvidence(identity).Matches(new(target)));
        }
    }

    private Dictionary<string, Replacement> Replacements(SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT e.name,e.revision,e.symbol,e.instrument,e.series,r.id,e.digest,r.previous,r.incoming
            FROM replacing r JOIN retired_evidence b USING(id)
            JOIN (SELECT * FROM entries WHERE {ValidEntryFields}) e ON e.name=b.name AND e.digest=b.digest
            """;
        var result = new Dictionary<string, Replacement>();
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            // Keep the intent and backup protected while this entry is damaged.
            if (!ReadKey(rows, out var name, out var key) || key.Name != name) continue;
            result.Add(name, new(Guid.ParseExact(rows.GetString(5), "D"), (byte[])rows[6],
                JsonSerializer.Deserialize<SourceStamp>(rows.GetString(7))!,
                JsonSerializer.Deserialize<SourceStamp>(rows.GetString(8))!));
        }
        return result;
    }

    // Only the writer moves files. A first offline read after process exit
    // must recover before acquiring leases or attempting ordinary repair.
    public void RecoverBeforeRead(CancellationToken token)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM replacing LIMIT 1";
        if (command.ExecuteScalar() == null) return;
        using var writer = Writer(token, recover: false);
    }

    private const string AwaitingRestore = "SELECT 1 FROM replacing JOIN retired_evidence USING(id) WHERE name=$name";

    private void RequireRestored(string name, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = AwaitingRestore;
        command.Parameters.AddWithValue("$name", name);
        if (command.ExecuteScalar() != null)
            throw new CacheProtectionException("Previous cache file is awaiting recovery. Check access and close active readers before retrying.");
    }

    private void RestoreReplacements()
    {
        foreach (var (name, pending) in Replacements())
        {
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT 1 FROM entries WHERE name=$name AND digest=$digest";
            command.Parameters.AddWithValue("$name", name);
            command.Parameters.AddWithValue("$digest", pending.Digest);
            if (command.ExecuteScalar() == null || !IdentityIntact(name, transaction)) continue;
            var target = new FileInfo(Path.Combine(directory, name));
            var backup = new FileInfo(RetiredPath(pending.Id));
            try
            {
                if (IsOriginal(target.FullName, transaction) || target.LinkTarget != null) continue;
                var stamp = target.Exists ? SourceStamp.Read(target.FullName) : null;
                // File.Replace can stop after creating the backup but before
                // moving the staged file. Never overwrite an unknown occupant.
                if (stamp != pending.Previous)
                {
                    if (IsOriginal(backup.FullName, transaction) || backup.LinkTarget != null ||
                        !pending.Matches(backup, SourceStamp.Read(backup.FullName), target.FullName, stamp)) continue;
                    using var lease = File.OpenHandle(target.FullName + ".use", FileMode.OpenOrCreate,
                        FileAccess.ReadWrite, FileShare.None);
                    File.Move(backup.FullName, target.FullName, overwrite: stamp != null);
                }
            }
            // A lease or inaccessible path delays this one restoration. Its
            // intent protects both names while unrelated work can continue.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            // If interrupted again after the move, no backup remains and
            // repeating this step leaves the restored target alone.
            command.CommandText = "DELETE FROM replacing WHERE id=$id";
            command.Parameters.AddWithValue("$id", pending.Id.ToString("D"));
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }
}
