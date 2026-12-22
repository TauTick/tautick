namespace TauTick.Adapters.Databento.Tests;

internal static class HistoryTestFiles
{
    public static void CreateSymbolicLink(string path, string target)
    {
        const int privilegeNotHeld = unchecked((int)0x80070522);
        try
        {
            File.CreateSymbolicLink(path, target);
        }
        catch (Exception error) when (OperatingSystem.IsWindows() &&
            error is UnauthorizedAccessException or IOException { HResult: privilegeNotHeld })
        {
            Assert.Skip("Windows has not granted symbolic link creation.");
        }
    }

    public static void ReplaceWhileReaderPaused(string replacement, string path)
    {
        // Windows allows renaming a delete-shared open handle but blocks overwriting
        // its name. The reader stays paused until the replacement is in place.
        if (OperatingSystem.IsWindows())
        {
            File.Move(path, path + ".detached");
            File.Move(replacement, path);
        }
        else
        {
            File.Move(replacement, path, overwrite: true);
        }
    }
}
