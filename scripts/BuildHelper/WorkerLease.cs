using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

// The SDK and its descendants inherit this handle. The OS releases the lock
// only on the last close, even if a process higher in the tree was killed.
internal static class WorkerLease
{
    public const string FileName = "workers.lock";

    public static SafeFileHandle Start(string directory)
    {
        string path = Path.Combine(directory, FileName);
        if (OperatingSystem.IsWindows())
            return File.OpenHandle(path, FileMode.CreateNew, FileAccess.Write, FileShare.Inheritable);

        File.OpenHandle(path, FileMode.CreateNew, FileAccess.Write).Dispose();
        return LockLinux(path);
    }

    public static SafeFileHandle? TryClaim(string path, TimeSpan timeout)
    {
        var timer = Stopwatch.StartNew();
        bool reported = false;
        while (true)
        {
            try
            {
                return OperatingSystem.IsWindows()
                    ? File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.None)
                    : LockLinux(path);
            }
            catch (IOException)
            {
                if (timer.Elapsed >= timeout)
                    return null;
                if (!reported && timer.Elapsed.TotalSeconds >= 1)
                {
                    Console.WriteLine("Waiting for build workers to exit before cleanup...");
                    reported = true;
                }
                Thread.Sleep(reported ? 250 : 50);
            }
        }
    }

    private static SafeFileHandle LockLinux(string path)
    {
        // Use a raw descriptor on Linux. Disposing a managed file stream
        // explicitly unlocks the shared open file description before close.
        const int readOnly = 0, exclusive = 2, nonBlocking = 4;
        var handle = new SafeFileHandle(open(path, readOnly), ownsHandle: true);
        if (handle.IsInvalid || flock(handle, exclusive | nonBlocking) != 0)
        {
            handle.Dispose();
            throw new IOException("Could not establish the build worker lock.");
        }
        return handle;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int open(string path, int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int flock(SafeFileHandle file, int operation);
}
