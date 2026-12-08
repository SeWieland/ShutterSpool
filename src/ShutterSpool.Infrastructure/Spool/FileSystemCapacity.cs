using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace ShutterSpool.Infrastructure.Spool;

internal readonly partial record struct FileSystemCapacity(long TotalSize, long AvailableFreeSpace)
{
    private static readonly ConcurrentDictionary<string, string> DeviceIds = new();

    internal static string DeviceForPath(string path) => DeviceIds.GetOrAdd(Path.GetFullPath(path), static root =>
    {
        if (OperatingSystem.IsLinux()) return GetLinuxDevice(root);
        if (OperatingSystem.IsWindows()) return GetWindowsVolume(root);
        // Other hosts conservatively share one pool of outstanding filesystem commitments.
        return "shared";
    });

    private static string GetLinuxDevice(string root)
    {
        string? device = null;
        int longest = -1;
        foreach (string line in File.ReadLines("/proc/self/mountinfo"))
        {
            string[] fields = line.Split(' ', 6);
            string mount = fields[4].Replace(@"\040", " ").Replace(@"\011", "\t").Replace(@"\012", "\n").Replace(@"\134", "\\");
            if (mount.Length < longest || root != mount && !root.StartsWith(Path.EndsInDirectorySeparator(mount) ? mount : mount + "/", StringComparison.Ordinal)) continue;
            longest = mount.Length;
            device = fields[2]; // Linux major:minor identifies the backing device across bind mounts.
        }
        return device ?? throw new IOException("The workspace capacity device could not be identified.");
    }

    private static string GetWindowsVolume(string root)
    {
        var volumePath = new StringBuilder(32_768);
        var volumeName = new StringBuilder(128);
        if (!GetVolumePathName(root, volumePath, volumePath.Capacity)
            || !GetVolumeNameForVolumeMountPoint(volumePath.ToString(), volumeName, volumeName.Capacity))
            throw new IOException("The workspace capacity volume could not be identified.");
        return volumeName.ToString();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumePathName(string path, StringBuilder volumePath, int length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string path, StringBuilder volumeName, int length);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDiskFreeSpaceEx(string path, out ulong available, out ulong total, out ulong totalFree);

    public static FileSystemCapacity GetDriveForPath(string path)
    {
        DirectoryInfo directory = new(Path.GetFullPath(path));
        while (!directory.Exists)
            directory = directory.Parent ?? throw new IOException("The configured storage path has no existing parent.");
        if (OperatingSystem.IsWindows())
        {
            // Drive letters can contain separately mounted volumes.
            if (!GetDiskFreeSpaceEx(directory.FullName, out ulong available, out ulong total, out _))
                throw new IOException("The workspace volume capacity could not be read.");
            return new(checked((long)total), checked((long)available));
        }
        var drive = new DriveInfo(directory.FullName);
        return new(drive.TotalSize, drive.AvailableFreeSpace);
    }
}
