using System.Runtime.InteropServices;

namespace F2.Core;

public static class FileEdits
{
    public static string Rename(string path, string name)
    {
        string source = LocalPaths.Normalize(path);
        string parent = Path.GetDirectoryName(source) ?? throw new IOException("A drive root cannot be renamed.");
        ValidateName(name);
        LocalPaths.RequireOrdinaryPath(source);
        string target = Path.Combine(parent, name);
        if (!StringComparer.Ordinal.Equals(source, target))
        {
            if (!LocalPaths.Comparer.Equals(source, target) && Path.Exists(target))
            {
                throw new IOException($"An item named “{name}” already exists in this folder.");
            }
            FileTransfers.MoveWithoutReplacing(source, target);
        }
        return target;
    }

    public static string CreateFile(string folder, string name)
    {
        string path = NewItemPath(folder, name);
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        return path;
    }

    public static string CreateFolder(string folder, string name)
    {
        string path = NewItemPath(folder, name);
        if (!CreateDirectory(path, IntPtr.Zero))
        {
            int code = Marshal.GetLastPInvokeError();
            throw new IOException(code is 80 or 183 ? $"An item named “{name}” already exists in this folder."
                : new System.ComponentModel.Win32Exception(code).Message);
        }
        return path;
    }

    private static string NewItemPath(string folder, string name)
    {
        string parent = LocalPaths.Normalize(folder);
        LocalPaths.RequireOrdinaryPath(parent);
        ValidateName(name);
        return Path.Combine(parent, name);
    }

    public static void UndoMove(string path, string original, LocalFileIdentity identity)
    {
        RequireIdentity(path, identity);
        LocalPaths.RequireOrdinaryPath(Path.GetDirectoryName(original)!);
        if (!LocalPaths.Comparer.Equals(path, original) && Path.Exists(original))
        {
            throw new IOException($"An item named “{Path.GetFileName(original)}” already exists in the original folder.");
        }
        FileTransfers.MoveWithoutReplacing(path, original);
    }

    public static void UndoNewFolder(string path, LocalFileIdentity identity)
    {
        RequireIdentity(path, identity);
        Directory.Delete(path, recursive: false);
    }

    private static void RequireIdentity(string path, LocalFileIdentity identity)
    {
        if (LocalFileIdentity.Read(path) != identity)
        {
            throw new IOException("The item at that path has changed since the operation.");
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectory(string path, nint securityAttributes);

    internal static void ValidateName(string name)
    {
        string deviceName = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        bool reserved = deviceName is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (deviceName.Length == 4 && (deviceName.StartsWith("COM", StringComparison.Ordinal) ||
                deviceName.StartsWith("LPT", StringComparison.Ordinal)) && "123456789¹²³".Contains(deviceName[3]));
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.EndsWith('.') || name.EndsWith(' ') || reserved)
        {
            throw new IOException("Enter a valid Windows file or folder name.");
        }
    }

    internal static string[] RecycleSources(IEnumerable<string> selections)
    {
        var selected = selections.Select(LocalPaths.Normalize).ToHashSet(LocalPaths.Comparer);
        foreach (string source in selected)
        {
            if (Path.GetDirectoryName(source) is null || source.IndexOfAny(['*', '?', '\0']) >= 0)
            {
                throw new IOException("Select a file or folder inside the drive.");
            }
            LocalPaths.RequireOrdinaryPath(source);
        }
        return selected.Where(source =>
            !LocalPaths.Chain(Path.GetPathRoot(source)!, Path.GetDirectoryName(source)!).Any(selected.Contains)).ToArray();
    }
}
