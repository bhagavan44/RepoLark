using System.Runtime.InteropServices;

namespace RepoLark.Infrastructure;

// Tells a directory from another that took its place later, by when it was made.
public static class DirectoryAge
{
    private const int CurrentDirectory = -100, Inode = 0x100, Birth = 0x800;

    // The same number for as long as the directory exists, also after it was moved on its disk. 0 when there is none.
    public static long Of(string path)
    {
        if (new DirectoryInfo(path) is not { Exists: true } info) return 0;
        return OperatingSystem.IsLinux() && OnLinux(info.FullName) is { } age ? age : info.CreationTimeUtc.Ticks;
    }

    // On Linux .NET does not read when it was made. It gives the last change instead, which every write in there moves.
    private static long? OnLinux(string path)
    {
        try
        {
            var found = new byte[256];
            if (StatX(CurrentDirectory, path, 0, Inode | Birth, found) != 0) return null;
            // Not every file system keeps the time. The number of the directory on its disk stays the same too.
            return (BitConverter.ToUInt32(found, 0) & Birth) != 0
                ? DateTime.UnixEpoch.Ticks + BitConverter.ToInt64(found, 80) * TimeSpan.TicksPerSecond + BitConverter.ToUInt32(found, 88) / 100
                : BitConverter.ToInt64(found, 32);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    [DllImport("libc", EntryPoint = "statx")]
    private static extern int StatX(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, [Out] byte[] found);
}
