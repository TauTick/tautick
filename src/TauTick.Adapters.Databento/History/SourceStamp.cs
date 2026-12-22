using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;

namespace TauTick.Adapters.Databento;

// Persist the identity of the open file with the catalog metadata. Older
// registrations without an identity require one verification on the next open.
internal sealed record SourceStamp(long Length, long ModifiedTicks, string? Identity)
{
    public static SourceStamp Read(string path) => FileSnapshot.Read(path).Stamp;
    public static SourceStamp Read(SafeFileHandle handle) => FileSnapshot.Read(handle).Stamp;
}

// Change time also advances on an unlink or rename. Use it when proving a
// live binding or publishing staging, never to reject a detached reader's bytes.
internal readonly record struct FileChangeTime(long Value, uint Fraction);

// Keep the flat stamp fields used by earlier header and definition inventories.
// A missing change time cannot match an online file. Only detached readers and
// publication across a rename deliberately compare the narrower SourceStamp.
internal readonly record struct FileSnapshot(long Length, long ModifiedTicks, string? Identity, FileChangeTime? ChangeTime)
{
    [JsonIgnore]
    public SourceStamp Stamp => new(Length, ModifiedTicks, Identity);

    // A symlink can change targets twice while one decoder keeps its
    // original handle. The path alone cannot identify the decoded bytes.
    public bool Matches(FileStream input, string path) =>
        Read(input.SafeFileHandle) == this && Read(path) == this;

    public static FileSnapshot Read(string path)
    {
        using var handle = File.OpenHandle(path, share: FileShare.Read | FileShare.Delete);
        return Read(handle);
    }

    public static FileSnapshot Read(SafeFileHandle handle)
    {
        if (OperatingSystem.IsLinux())
        {
            const int emptyPath = 0x1000;
            const uint modified = 0x40, change = 0x80, inode = 0x100, size = 0x200, birth = 0x800;
            const uint required = modified | change | inode | size;
            if (Statx(handle, "", emptyPath, required | birth, out var info) != 0)
                throw Failure();
            if ((info.Mask & required) != required)
                throw new IOException("Missing file identity, size or timestamps.");
            // Birth time, when available, distinguishes a reused inode.
            string identity = $"linux-{info.Major:X}-{info.Minor:X}-{info.Inode:X}";
            if ((info.Mask & birth) != 0) identity += $"-{info.Birth:X}-{info.BirthFraction:X}";
            long ticks = DateTimeOffset.FromUnixTimeSeconds(info.Modified).Ticks + info.ModifiedFraction / 100;
            return new(info.Length, ticks, identity, new(info.Change, info.ChangeFraction));
        }
        if (OperatingSystem.IsWindows())
        {
            const int fileIdInfo = 18, fileBasicInfo = 0;
            if (!GetId(handle, fileIdInfo, out var id, Marshal.SizeOf<WindowsId>()) ||
                !GetBasic(handle, fileBasicInfo, out var basic, Marshal.SizeOf<WindowsBasic>()))
                throw Failure();
            string identity = $"win-{id.Volume:X}-{id.High:X}-{id.Low:X}";
            return new(RandomAccess.GetLength(handle), DateTime.FromFileTimeUtc(basic.Modified).Ticks, identity,
                new(basic.Change, 0));
        }
        throw new PlatformNotSupportedException("History file identity requires Linux or Windows.");
    }

    private static IOException Failure() =>
        new("Cannot read history file identity.", new Win32Exception(Marshal.GetLastPInvokeError()));

    // Linux UAPI struct statx has the same layout on all architectures.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxStat
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public long Length;
        [FieldOffset(80)] public long Birth;
        [FieldOffset(88)] public uint BirthFraction;
        [FieldOffset(96)] public long Change;
        [FieldOffset(104)] public uint ChangeFraction;
        [FieldOffset(112)] public long Modified;
        [FieldOffset(120)] public uint ModifiedFraction;
        [FieldOffset(136)] public uint Major;
        [FieldOffset(140)] public uint Minor;
    }

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(SafeFileHandle handle, string path, int flags, uint mask, out LinuxStat info);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsId { public ulong Volume, Low, High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsBasic { public long Created, Accessed, Modified, Change; public uint Attributes; }

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static extern bool GetId(SafeFileHandle handle, int kind, out WindowsId info, int size);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static extern bool GetBasic(SafeFileHandle handle, int kind, out WindowsBasic info, int size);
}
