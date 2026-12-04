using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using F2.Core;

namespace F2.App;

internal static class WindowsFileClipboard
{
    private const uint FileDrop = 15;
    private const uint DropCopy = 1;
    private const uint DropMove = 2;
    private const int DropFilesHeaderSize = 20;
    private static readonly uint DropEffect = RegisterClipboardFormat("Preferred DropEffect");

    public static bool HasFiles => IsClipboardFormatAvailable(FileDrop);
    public static uint Sequence => GetClipboardSequenceNumber();

    public static (string[] Sources, FileTransferKind Kind, uint Sequence)? Read(nint owner)
    {
        if (!HasFiles)
        {
            return null;
        }

        Open(owner);
        try
        {
            nint drop = GetClipboardData(FileDrop);
            if (drop == 0)
            {
                return null;
            }

            uint count = DragQueryFile(drop, uint.MaxValue, null, 0);
            var sources = new string[count];
            for (uint i = 0; i < count; i++)
            {
                uint length = DragQueryFile(drop, i, null, 0);
                var path = new StringBuilder(checked((int)length + 1));
                if (length == 0 || DragQueryFile(drop, i, path, length + 1) != length)
                {
                    throw new IOException("Windows could not read a file path from the clipboard.");
                }
                sources[i] = path.ToString();
            }

            nint effect = GetClipboardData(DropEffect);
            uint preference = DropCopy;
            if (effect != 0 && GlobalSize(effect) >= sizeof(uint) && GlobalLock(effect) is var data && data != 0)
            {
                try { preference = unchecked((uint)Marshal.ReadInt32(data)); }
                finally { GlobalUnlock(effect); }
            }
            FileTransferKind kind = (preference & (DropCopy | DropMove)) == DropMove
                ? FileTransferKind.Move : FileTransferKind.Copy;
            return count > 0 ? (sources, kind, Sequence) : null;
        }
        finally
        {
            CloseClipboard();
        }
    }

    public static uint Write(nint owner, string[] sources, FileTransferKind kind, uint? expected = null)
    {
        Open(owner);
        try
        {
            if (expected is { } sequence && Sequence != sequence)
            {
                return 0;
            }

            byte[] names = Encoding.Unicode.GetBytes(string.Join('\0', sources) + "\0\0");
            byte[] files = new byte[DropFilesHeaderSize + names.Length];
            BitConverter.GetBytes(DropFilesHeaderSize).CopyTo(files, 0);
            BitConverter.GetBytes(1).CopyTo(files, 16); // DROPFILES.fWide
            names.CopyTo(files, DropFilesHeaderSize);

            if (!EmptyClipboard())
            {
                throw Error();
            }
            if (sources.Length > 0)
            {
                // Publish the preferred effect before publishing paths.
                SetData(DropEffect, BitConverter.GetBytes(kind == FileTransferKind.Move ? DropMove : DropCopy));
                SetData(FileDrop, files);
            }
        }
        finally
        {
            CloseClipboard();
        }
        return Sequence;
    }

    private static void SetData(uint format, byte[] bytes)
    {
        const uint movable = 2;
        nint memory = GlobalAlloc(movable, (nuint)bytes.Length);
        if (memory == 0)
        {
            throw Error();
        }
        try
        {
            nint data = GlobalLock(memory);
            if (data == 0)
            {
                throw Error();
            }
            try { Marshal.Copy(bytes, 0, data, bytes.Length); }
            finally { GlobalUnlock(memory); }

            if (SetClipboardData(format, memory) == 0)
            {
                throw Error();
            }
            memory = 0; // Windows now owns the memory.
        }
        finally
        {
            if (memory != 0)
            {
                GlobalFree(memory);
            }
        }
    }

    private static void Open(nint owner)
    {
        if (!OpenClipboard(owner))
        {
            throw Error();
        }
    }

    private static IOException Error() =>
        new("Windows could not access the file clipboard. Try again.", new Win32Exception(Marshal.GetLastPInvokeError()));

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")]
    private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();
    [DllImport("user32.dll")]
    private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")]
    private static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetClipboardData(uint format, nint memory);
    [DllImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string name);
    [DllImport("shell32.dll", EntryPoint = "DragQueryFileW", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFile(nint drop, uint index, StringBuilder? path, uint length);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")]
    private static extern nuint GlobalSize(nint memory);
    [DllImport("kernel32.dll")]
    private static extern nint GlobalFree(nint memory);
}
