using System.Security.Cryptography;
using System.Text.Json;
using TauTick.MarketData;

namespace TauTick.Adapters.Databento;

/// <summary>Portable point or interval, optionally pinned to a publication and/or a price.
/// A CSV observation binds the raw contract and exact file bytes.</summary>
public sealed record ResearchBookmark(string Name, string Note, decimal? Price, DateTimeOffset Start,
    DateTimeOffset? End, string Symbol, string InstrumentId, string? CsvRevision, ResearchDataset? Dataset,
    ResearchEvent? Event, ResearchObservation? Observation)
{
    public long? ThroughRecord { get; init; }
    public long? SuppliedTickNanos { get; init; }
    public EventAddress? Notice { get; init; }
    // Older exact bookmarks stored the clock in Start and had no separate replay interval.
    public DateTimeOffset? ReplayClock { get; init; }

    public ResearchReference? ExactReference() => Event == null ? null : new(1, Dataset!, Event, Observation!);

    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Name);
        if (End <= Start || Start.Offset != TimeSpan.Zero || End is { Offset.Ticks: not 0 } ||
            (Dataset == null) == (CsvRevision == null) || (Event == null) != (Observation == null) ||
            ThroughRecord < 0 || SuppliedTickNanos <= 0 || (ThroughRecord != null || SuppliedTickNanos != null) && Dataset == null)
            throw new InvalidDataException("Invalid bookmark.");
        if (ReplayClock is { } clock && (Event == null || clock.Offset != TimeSpan.Zero ||
            clock < Start || End == null || clock > End))
            throw new InvalidDataException("The saved replay clock must be inside the inspected interval or at its end.");
        if (Dataset != null)
        {
            Dataset.Validate();
            if (Dataset.Symbol != Symbol || Dataset.InstrumentId.ToString() != InstrumentId ||
                Start < Dataset.StartUtc || Start >= Dataset.EndUtc || End > Dataset.EndUtc)
                throw new InvalidDataException("Bookmark does not match the saved selection.");
        }
        else if (Event != null || CsvRevision?.Length != 64) throw new InvalidDataException("Invalid CSV reference.");
        if (Notice is { } notice && (Event == null || notice.Segment < Event.SegmentOrdinal ||
            notice.Segment >= Dataset!.Segments.Count || notice.Position.Record <= 0 ||
            notice.Segment == Event.SegmentOrdinal && notice.Position.Record <= Event.Position.Record))
            throw new InvalidDataException("A saved channel notice must follow the captured event.");
        ExactReference()?.Validate();
    }
}

public sealed record BookmarkListing(IReadOnlyList<ResearchBookmark> Entries, IReadOnlyList<string> Unavailable);

public sealed partial class ResearchReferenceStore
{
    public void SaveBookmark(ResearchBookmark bookmark, CancellationToken stop)
    {
        bookmark.Validate();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(bookmark, Json);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var connection = Open(false);
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO research_bookmarks VALUES ($name,1,$data,$digest)";
        command.Parameters.AddWithValue("$name", bookmark.Name);
        command.Parameters.AddWithValue("$data", bytes);
        command.Parameters.AddWithValue("$digest", SHA256.HashData(bytes));
        command.ExecuteNonQuery();
        stop.ThrowIfCancellationRequested();
        transaction.Commit();
    }

    public BookmarkListing ReadBookmarks()
    {
        if (!File.Exists(path)) return new([], []);
        using var connection = Open(true);
        using var command = connection.CreateCommand();
        // A store created by the CLI can predate the desktop journal.
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='research_bookmarks'";
        if (command.ExecuteScalar() == null) return new([], []);
        command.CommandText = "SELECT name,version,payload,digest FROM research_bookmarks ORDER BY rowid DESC";
        using var rows = command.ExecuteReader();
        var result = new List<ResearchBookmark>();
        var unavailable = new List<string>();
        while (rows.Read())
        {
            string name = rows[0] as string ?? "(unnamed)";
            if (rows[1] is not 1L || rows[2] is not byte[] bytes || rows[3] is not byte[] digest ||
                !SHA256.HashData(bytes).SequenceEqual(digest))
            {
                unavailable.Add(name);
                continue;
            }
            try
            {
                var value = JsonSerializer.Deserialize<ResearchBookmark>(bytes, Json);
                if (value == null || value.Name != name) throw new InvalidDataException("Bookmark name mismatch.");
                value.Validate();
                result.Add(value);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or NotSupportedException
                or ArgumentException or FormatException or OverflowException)
            {
                unavailable.Add(name);
            }
        }
        return new(result, unavailable);
    }
}
