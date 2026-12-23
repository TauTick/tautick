using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento;

/// <summary>Append-only observations, separate from the disposable history catalog.
/// Save returns only after SQLite's synchronous transaction commit completes.</summary>
public sealed partial class ResearchReferenceStore
{
    private readonly string path;
    internal static readonly JsonSerializerOptions Json = new()
    {
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public ResearchReferenceStore(string path) => this.path = Path.GetFullPath(path);

    internal static ResearchReference Copy(ResearchReference reference)
    {
        reference.Validate();
        var result = JsonSerializer.Deserialize<ResearchReference>(JsonSerializer.SerializeToUtf8Bytes(reference, Json), Json)!;
        result.Validate();
        return result;
    }

    public void Save(string name, ResearchReference reference, CancellationToken cancellation = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        reference = Copy(reference);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(reference, Json);
        cancellation.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var connection = Open(false);
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO research_references(name,version,payload,digest) VALUES ($name,1,$data,$digest)";
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$data", bytes);
        command.Parameters.AddWithValue("$digest", SHA256.HashData(bytes));
        command.ExecuteNonQuery();
        cancellation.ThrowIfCancellationRequested();
        transaction.Commit();
    }

    public ResearchReference Read(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        using var connection = Open(true);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT version,payload,digest FROM research_references WHERE name=$name";
        command.Parameters.AddWithValue("$name", name);
        using var row = command.ExecuteReader();
        if (!row.Read()) throw new KeyNotFoundException($"Research reference '{name}' does not exist.");
        if (row.GetInt32(0) != 1) throw new NotSupportedException($"Unsupported research reference version {row.GetInt32(0)}.");
        var bytes = (byte[])row[1];
        if (!SHA256.HashData(bytes).SequenceEqual((byte[])row[2]))
            throw new InvalidDataException($"Research reference '{name}' failed its integrity check.");
        var reference = JsonSerializer.Deserialize<ResearchReference>(bytes, Json)
            ?? throw new InvalidDataException("Empty research reference.");
        reference.Validate();
        return reference;
    }

    private SqliteConnection Open(bool readOnly)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = path, Mode = readOnly ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString());
        try
        {
            connection.Open();
            if (!readOnly)
            {
                using var command = connection.CreateCommand();
                command.CommandText = """
                    PRAGMA journal_mode=DELETE;
                    PRAGMA synchronous=EXTRA;
                    CREATE TABLE IF NOT EXISTS research_bookmarks (
                        name TEXT PRIMARY KEY, version INTEGER NOT NULL, payload BLOB NOT NULL, digest BLOB NOT NULL);
                    CREATE TABLE IF NOT EXISTS research_references (
                        name TEXT PRIMARY KEY, version INTEGER NOT NULL, payload BLOB NOT NULL, digest BLOB NOT NULL);
                    """;
                command.ExecuteNonQuery();
            }
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }
}
