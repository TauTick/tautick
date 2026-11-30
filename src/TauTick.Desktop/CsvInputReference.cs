using System.Security.Cryptography;
using TauTick.MarketData;

namespace TauTick.Desktop;

/// <summary>Reference to the exact bytes accepted by an import, never embedded market data.</summary>
public sealed record CsvInputReference(string Path, string Sha256, long Length, string? Symbol = null, uint? InstrumentId = null);

internal static class CsvInputSnapshot
{
    public static async Task<(T Result, CsvInputReference? Input)> ReadAsync<T>(
        CsvFile file, Func<Stream, Task<T>> read, CsvInputReference? expected, CancellationToken token)
    {
        await using var input = await file.OpenReadAsync().ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (file.LocalPath is null)
            return (await read(input).ConfigureAwait(false), null);

        await using var snapshot = CreateTemporaryFile();
        var digest = await CopyAndHashAsync(input, snapshot, token).ConfigureAwait(false);
        var reference = new CsvInputReference(System.IO.Path.GetFullPath(file.LocalPath), digest, snapshot.Length);
        if (expected is not null && (expected.Length != reference.Length
            || !string.Equals(expected.Sha256, reference.Sha256, StringComparison.OrdinalIgnoreCase)))
            throw new ChangedCsvInputException();
        return (await read(snapshot).ConfigureAwait(false), reference);
    }

    internal static async Task CopyVerifiedRecordingAsync(string path, string revision, FileStream snapshot, CancellationToken token)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (await CopyAndHashAsync(file, snapshot, token).ConfigureAwait(false) != revision)
            throw new InvalidDataException("The recording changed. Open the file again.");
    }

    internal static FileStream CreateTemporaryFile()
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None,
            Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose | FileOptions.SequentialScan
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            $"tautick-import-{Guid.NewGuid():N}.tmp"), options);
    }

    // Hash the bytes copied for the decoder, then rewind that private stream for import or replay.
    internal static async Task<string> CopyAndHashAsync(Stream input, FileStream snapshot, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        int count;
        while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            hash.AppendData(buffer, 0, count);
            await snapshot.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
        }
        snapshot.Position = 0;
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}

internal sealed class ChangedCsvInputException : IOException;
