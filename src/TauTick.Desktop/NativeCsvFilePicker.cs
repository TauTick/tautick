using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace TauTick.Desktop;

public sealed class NativeCsvFilePicker(Window owner) : ICsvFilePicker
{
    public async Task<CsvFile?> PickAsync()
    {
        if (!owner.StorageProvider.CanOpen)
            throw new NotSupportedException("File selection is unavailable on this desktop.");
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open daily MBO recordings or one minute CSV", AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Databento recording or minute CSV") { Patterns = ["*.dbn.zst", "*.csv"] }]
        });
        if (files.Count == 0) return null;
        if (files.Count > 1)
        {
            try
            {
                return CsvFile.Recordings(files.Select(f => f.TryGetLocalPath()
                    ?? throw new InvalidDataException($"Select a local copy of {f.Name}.")).ToArray());
            }
            finally { foreach (var selected in files) selected.Dispose(); }
        }
        var file = files[0];
        return new CsvFile(file.Name, file.OpenReadAsync, file.Dispose, file.TryGetLocalPath());
    }
}
