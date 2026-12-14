using System.ComponentModel;
using System.Runtime.InteropServices;

namespace EazyStorage.Service.Storage;

public readonly record struct StorageVolumeCapacity(string Volume, long TotalBytes, long AvailableBytes);

public interface IStorageVolumeReader
{
    StorageVolumeCapacity Read();
}

public sealed class StorageVolumeReader(IWebHostEnvironment environment) : IStorageVolumeReader
{
    public StorageVolumeCapacity Read()
    {
        var root = Path.GetFullPath(Path.Combine(environment.ContentRootPath, "data"));
        Directory.CreateDirectory(root);
        // Resolve the actual directory when data is a symbolic link to another volume.
        root = ResolveLinks(new DirectoryInfo(root)).FullName;
        if (OperatingSystem.IsWindows())
        {
            if (!GetDiskFreeSpaceEx(root, out var available, out var total, out _))
                throw new IOException("The storage volume capacity could not be read.", new Win32Exception(Marshal.GetLastWin32Error()));
            return new StorageVolumeCapacity(root, checked((long)total), checked((long)available));
        }
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var drive = DriveInfo.GetDrives()
            .Where(x => root.Equals(Path.TrimEndingDirectorySeparator(x.Name), comparison)
                || (root + Path.DirectorySeparatorChar).StartsWith(x.Name.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, comparison))
            .OrderByDescending(x => x.Name.Length).FirstOrDefault()
            ?? throw new IOException("The storage volume could not be identified.");
        if (!drive.IsReady) throw new IOException("The storage volume is not ready.");
        return new StorageVolumeCapacity(drive.Name, drive.TotalSize, drive.AvailableFreeSpace);
    }

    private static DirectoryInfo ResolveLinks(DirectoryInfo directory)
    {
        if (directory.LinkTarget is not null)
            return ResolveLinks((DirectoryInfo)(directory.ResolveLinkTarget(true) ?? throw new IOException("The storage link is unavailable.")));
        if (directory.Parent is null) return directory;
        return new DirectoryInfo(Path.Combine(ResolveLinks(directory.Parent).FullName, directory.Name));
    }

    [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(string directory, out ulong availableBytes, out ulong totalBytes, out ulong totalFreeBytes);
}
