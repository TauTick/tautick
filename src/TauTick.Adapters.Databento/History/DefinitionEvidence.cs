using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using DatabentoDotNet.Dbn;
using NodaTime;
using NodaTime.Text;
using static TauTick.Adapters.Databento.FuturesContract;

namespace TauTick.Adapters.Databento;

internal sealed partial class HistoryCatalog
{
    // Keep the actual time-stamped evidence, including conflicting updates. A later
    // request can select different days and must apply each day's own receipt cutoff.
    private sealed record DefinitionFile(string Path, FileSnapshot Stamp);
    private sealed record DefinitionEvidence(DefinitionFile[] Files, List<Definition> Matches);
    private static readonly JsonSerializerOptions EvidenceJson = new() { Converters = { new InstantConverter() } };

    private sealed class InstantConverter : JsonConverter<Instant>
    {
        public override Instant Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            InstantPattern.ExtendedIso.Parse(reader.GetString()!).Value;
        public override void Write(Utf8JsonWriter writer, Instant value, JsonSerializerOptions options) =>
            writer.WriteStringValue(InstantPattern.ExtendedIso.Format(value));
    }

    // Browsing can consult an already observed set of definitions. A new
    // sibling is only discoverable on open, where the full set is rechecked.
    internal IReadOnlyList<Definition> CalendarDefinitions(string directory, RecordedContract contract)
    {
        using var command = EvidenceQuery(directory, contract);
        if (ReadEvidence(command) is not { } saved) return [];
        try
        {
            return saved.Files.All(f => FileSnapshot.Read(f.Path) == f.Stamp) ? saved.Matches : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private Microsoft.Data.Sqlite.SqliteCommand EvidenceQuery(string directory, RecordedContract contract)
    {
        var command = connection.CreateCommand();
        command.CommandText = """
            SELECT evidence,digest FROM definition_evidence
            WHERE directory=$dir AND symbol=$symbol AND instrument=$id
            """;
        command.Parameters.AddWithValue("$dir", directory);
        command.Parameters.AddWithValue("$symbol", contract.Symbol);
        command.Parameters.AddWithValue("$id", contract.Id);
        return command;
    }

    private static DefinitionEvidence? ReadEvidence(Microsoft.Data.Sqlite.SqliteCommand command)
    {
        using var row = command.ExecuteReader();
        return row.Read() && row[0] is byte[] data && row[1] is byte[] digest && SHA256.HashData(data).SequenceEqual(digest)
            ? JsonSerializer.Deserialize<DefinitionEvidence>(data, EvidenceJson) : null;
    }

    public IReadOnlyList<Definition> Definitions(string directory, RecordedContract contract, bool offline,
        bool check, Action<string> warn, CancellationToken cancellation)
    {
        using var command = EvidenceQuery(directory, contract);
        var cached = ReadEvidence(command);
        try
        {
            cancellation.ThrowIfCancellationRequested();
            // An empty mount point and a folder that never contained definitions
            // look identical. Only a verified online inventory distinguishes them.
            if (offline && cached == null)
                throw new InvalidDataException($"No valid saved contract evidence for {directory}. Restore the folder to recheck.");
            string[] paths;
            bool listed = true;
            try
            {
                paths = Directory.EnumerateFiles(directory).Where(IsDefinition).Order(StringComparer.Ordinal).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && !check && cached != null)
            {
                // Known paths can still be readable without directory listing permission.
                // Check their stamps but never publish a partial inventory.
                warn($"Definition folder unavailable. Using saved evidence for {directory}.");
                paths = cached.Files.Select(f => f.Path).ToArray();
                listed = false;
            }

            var files = new List<DefinitionFile>();
            foreach (var path in paths)
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    files.Add(new(path, FileSnapshot.Read(path)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A dangling link is listed even when its target volume is gone.
                    // Reconcile it as missing below, without replacing the saved inventory.
                    if (check || cached == null || !cached.Files.Any(f => f.Path == path))
                        throw new InvalidDataException($"Instrument definition unavailable: {path}.", ex);
                    offline = true;
                    warn($"Instrument definition unavailable. Using saved evidence for {path}.");
                }
            }
            if (cached != null && !check)
            {
                if (files.SequenceEqual(cached.Files))
                    return cached.Matches;
                // A disconnected source can leave an empty mount point or only
                // some of the previous definition files. Do not lose evidence.
                if (!listed || offline && cached.Files.ExceptBy(files.Select(f => f.Path), f => f.Path).Any())
                {
                    if (!files.Except(cached.Files).Any())
                        return cached.Matches;
                    throw new InvalidDataException($"Incomplete inventory and changed definitions in {directory}. Restore the folder to recheck.");
                }
            }

            TryResolve(contract.Symbol, null, out var product);
            var matches = new List<Definition>();
            foreach (var file in files)
            {
                cancellation.ThrowIfCancellationRequested();
                using var input = File.OpenRead(file.Path);
                ReadDefinitions(input, contract, product.ContractMonth, null, matches, cancellation);
                if (!file.Stamp.Matches(input, file.Path))
                    throw new InvalidDataException($"Instrument definitions changed during read: {file.Path}");
            }

            var bytes = JsonSerializer.SerializeToUtf8Bytes(new DefinitionEvidence([.. files], matches), EvidenceJson);
            command.CommandText = "INSERT OR REPLACE INTO definition_evidence VALUES ($dir,$symbol,$id,$data,$digest)";
            command.Parameters.AddWithValue("$data", bytes);
            command.Parameters.AddWithValue("$digest", SHA256.HashData(bytes));
            command.ExecuteNonQuery();
            return matches;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbnException or ZstdSharp.ZstdException)
        {
            throw new InvalidDataException($"Cannot check instrument definitions in {directory}.", ex);
        }
    }
}
