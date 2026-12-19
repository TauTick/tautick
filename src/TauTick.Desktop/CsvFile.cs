namespace TauTick.Desktop;

/// <summary>A selected file handle. The session owns it and the stream it opens until reading finishes.</summary>
public sealed class CsvFile(string name, Func<Task<Stream>> openReadAsync, Action? release = null, string? localPath = null) : IDisposable
{
    private Action? _release = release;

    internal string[]? RecordingPaths { get; private init; }

    internal static CsvFile Recordings(string[] paths) =>
        new($"{paths.Length} MBO recordings", () => throw new InvalidOperationException("Open each recording separately."))
        { RecordingPaths = paths };

    internal static CsvFile Local(string path) => new(Path.GetFileName(path),
        () => Task.FromResult<Stream>(File.OpenRead(path)), localPath: path);

    public string Name { get; } = name;
    public string? LocalPath { get; } = localPath;
    public Task<Stream> OpenReadAsync() => openReadAsync();
    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
}

public interface ICsvFilePicker
{
    /// <summary>Called on the UI thread. Null means cancellation. The caller owns a returned file.</summary>
    Task<CsvFile?> PickAsync();
}
