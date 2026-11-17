using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Connector.Core.Files;

public enum RecycleOutcome { Recycled, NoRecycleBin, TooBig, Failed }

/// <summary>Moves items to the Recycle Bin — never deletes permanently (SPEC › files). Tests use a fake.</summary>
public interface IRecycleBin
{
    RecycleOutcome Recycle(string path);
}

/// <summary>
/// Windows silently deletes permanently when an item can't be recycled (removable drive, bin disabled, item larger
/// than the bin). So each of those is checked first and refused; the shell call also asks for a "nuke" warning, which
/// shows on the laptop instead of deleting if a case slips through.
/// </summary>
public sealed class ShellRecycleBin : IRecycleBin
{
    private const int MaxEntries = 100_000;

    public RecycleOutcome Recycle(string path)
    {
        var drive = new DriveInfo(Path.GetPathRoot(path)!);
        if (drive.DriveType != DriveType.Fixed) return RecycleOutcome.NoRecycleBin;
        var (nuke, capacityBytes) = BinSettings(drive);
        if (nuke) return RecycleOutcome.NoRecycleBin;
        var size = SizeOf(path);
        if (size is null || size > capacityBytes) return RecycleOutcome.TooBig;

        var result = RecycleOutcome.Failed;
        var thread = new Thread(() => result = ShellDelete(path)) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(60))) return RecycleOutcome.Failed; // e.g. a warning is waiting on the laptop
        return result;
    }

    private static RecycleOutcome ShellDelete(string path)
    {
        var op = new ShFileOpStruct
        {
            Func = FoDelete,
            From = path + "\0\0",
            Flags = FofAllowUndo | FofNoConfirmation | FofSilent | FofNoErrorUi | FofWantNukeWarning,
        };
        var code = SHFileOperationW(ref op);
        if (code != 0 || op.AnyOperationsAborted) return RecycleOutcome.Failed;
        return File.Exists(path) || Directory.Exists(path) ? RecycleOutcome.Failed : RecycleOutcome.Recycled;
    }

    /// <summary>Per-volume Recycle Bin settings; default capacity is about 5% of the volume.</summary>
    private static (bool Nuke, long CapacityBytes) BinSettings(DriveInfo drive)
    {
        var fallback = drive.TotalSize / 20;
        var volume = new char[64];
        if (!GetVolumeNameForVolumeMountPointW(drive.RootDirectory.FullName, volume, (uint)volume.Length)) return (false, fallback);
        var name = new string(volume).TrimEnd('\0'); // \\?\Volume{guid}\
        var start = name.IndexOf('{');
        var end = name.IndexOf('}');
        if (start < 0 || end < start) return (false, fallback);
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + name[start..(end + 1)]);
        if (key is null) return (false, fallback);
        var nuke = key.GetValue("NukeOnDelete") is int n && n != 0;
        var capacity = key.GetValue("MaxCapacity") is int mb && mb > 0 ? mb * 1024L * 1024L : fallback;
        return (nuke, capacity);
    }

    private static long? SizeOf(string path)
    {
        if (File.Exists(path)) return new FileInfo(path).Length;
        long total = 0;
        var count = 0;
        foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0 }))
        {
            if (++count > MaxEntries) return null;
            total += file.Length;
        }
        return total;
    }

    private const uint FoDelete = 3;
    private const ushort FofSilent = 0x0004;
    private const ushort FofNoConfirmation = 0x0010;
    private const ushort FofAllowUndo = 0x0040;
    private const ushort FofNoErrorUi = 0x0400;
    private const ushort FofWantNukeWarning = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStruct
    {
        public IntPtr Hwnd;
        public uint Func;
        public string From;
        public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool AnyOperationsAborted;
        public IntPtr NameMappings;
        public string? ProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref ShFileOpStruct op);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, [Out] char[] volumeName, uint length);
}
