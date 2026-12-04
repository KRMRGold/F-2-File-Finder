using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Microsoft.Win32.SafeHandles;

namespace F2.Core;

public readonly record struct LocalFileIdentity(uint Volume, ulong FileId, long Created)
{
    public static LocalFileIdentity Read(string path)
    {
        LocalPaths.RequireOrdinaryPath(path);
        const uint readAttributes = 0x80;
        const uint openExisting = 3;
        const uint backupSemantics = 0x02000000;
        using SafeFileHandle file = CreateFile(path, readAttributes,
            FileShare.ReadWrite | FileShare.Delete, 0, openExisting, backupSemantics, 0);
        return Read(file);
    }

    internal static LocalFileIdentity Read(SafeFileHandle file)
    {
        if (file.IsInvalid || !GetFileInformationByHandle(file, out var info))
        {
            throw new IOException("Windows could not identify the item.", new Win32Exception());
        }
        ulong id = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
        long created = ((long)info.CreationTime.dwHighDateTime << 32) | (uint)info.CreationTime.dwLowDateTime;
        return new LocalFileIdentity(info.VolumeSerialNumber, id, created);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare shareMode,
        nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public FILETIME CreationTime;
        public FILETIME AccessTime;
        public FILETIME WriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint LinkCount;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }
}
