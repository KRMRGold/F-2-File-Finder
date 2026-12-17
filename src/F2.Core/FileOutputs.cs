using System.IO.Compression;
using System.Runtime.Versioning;

namespace F2.Core;

public static class FileOutputs
{
    public static string Compress(IEnumerable<string> paths)
    {
        string[] sources = FileEdits.RecycleSources(paths);
        if (sources.Length == 0) throw new IOException("Select something to compress.");
        string stem = sources.Length > 1 ? "Archive" : Directory.Exists(sources[0])
            ? Path.GetFileName(sources[0]) : Path.GetFileNameWithoutExtension(sources[0]);
        var names = new HashSet<string>(LocalPaths.Comparer);
        return Publish(sources[0], stem, ".zip", target =>
        {
            using var zip = ZipFile.Open(target, ZipArchiveMode.Create);
            var pending = new Stack<(string Path, string Name)>();
            foreach (string source in sources.Reverse())
            {
                string name = Path.GetFileName(source);
                if (!names.Add(name)) throw new IOException("Select items with different names.");
                pending.Push((source, name));
            }
            while (pending.TryPop(out var item))
            {
                LocalPaths.RequireOrdinaryPath(item.Path);
                if (!Directory.Exists(item.Path))
                {
                    zip.CreateEntryFromFile(item.Path, item.Name);
                    continue;
                }
                zip.CreateEntry(item.Name + "/");
                foreach (string child in Directory.EnumerateFileSystemEntries(item.Path))
                    pending.Push((child, item.Name + "/" + Path.GetFileName(child)));
            }
        });
    }

    public static string Extract(string path)
    {
        string source = LocalPaths.Normalize(path);
        LocalPaths.RequireOrdinaryPath(source);
        return Publish(source, Path.GetFileNameWithoutExtension(source), "", target =>
        {
            using var zip = ZipFile.OpenRead(source);
            if (zip.Entries.Count > 100_000) throw new IOException("ZIP exceeds 100,000 entries.");
            byte[]? zone = null;
            if (File.Exists(source + ":Zone.Identifier"))
            {
                using var stream = File.OpenRead(source + ":Zone.Identifier");
                if (stream.Length > 65536) throw new IOException("Oversized Windows zone information.");
                zone = new byte[stream.Length];
                stream.ReadExactly(zone);
            }
            long remaining = 16L << 30;
            Directory.CreateDirectory(target);
            byte[] buffer = new byte[81920];
            foreach (var entry in zip.Entries)
            {
                string name = entry.FullName.Replace('\\', '/');
                bool folder = name.EndsWith('/');
                string[] parts = (folder ? name[..^1] : name).Split('/');
                if (parts.Length > 128 || entry.Length > remaining || (folder && entry.Length != 0))
                    throw new IOException("Invalid ZIP entry or extraction limit exceeded.");
                foreach (string part in parts) FileEdits.ValidateName(part);
                string destination = Path.Combine(target, Path.Combine(parts));
                string parent = folder ? destination : Path.GetDirectoryName(destination)!;
                Directory.CreateDirectory(parent);
                LocalPaths.RequireOrdinaryPath(parent);
                if (folder) continue;

                using (var input = entry.Open())
                using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write))
                {
                    long left = entry.Length;
                    int count;
                    while ((count = input.Read(buffer)) > 0)
                    {
                        if (count > left) throw new InvalidDataException("Invalid ZIP file size.");
                        output.Write(buffer, 0, count);
                        left -= count;
                    }
                    if (left != 0) throw new InvalidDataException("Incomplete ZIP file.");
                }
                remaining -= entry.Length;
                File.SetLastWriteTimeUtc(destination, entry.LastWriteTime.UtcDateTime);
                // Keep Windows download provenance when expanding a downloaded archive.
                if (zone != null) File.WriteAllBytes(destination + ":Zone.Identifier", zone);
            }
        });
    }

    [SupportedOSPlatform("windows")]
    public static string Shortcut(string path)
    {
        string source = LocalPaths.Normalize(path);
        LocalPaths.RequireOrdinaryPath(source);
        return Publish(source, Path.GetFileName(source) + " - Shortcut", ".lnk", target =>
        {
            var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new IOException("Windows shortcuts unavailable.");
            dynamic shell = Activator.CreateInstance(type)!;
            dynamic link = shell.CreateShortcut(target);
            link.TargetPath = source;
            link.WorkingDirectory = Directory.Exists(source) ? source : Path.GetDirectoryName(source);
            link.Save();
        });
    }

    private static string Publish(string source, string stem, string extension, Action<string> write)
    {
        string parent = Path.GetDirectoryName(source) ?? throw new IOException("Select an item inside a drive.");
        if (string.IsNullOrWhiteSpace(stem)) stem = "Archive";
        stem = stem.TrimEnd(' ', '.');
        if (stem.Length == 0) stem = "Archive";
        FileEdits.ValidateName(stem + extension);
        string staging = FileEdits.CreateFolder(parent, $".f2-output-{Guid.NewGuid():N}");
        try
        {
            string item = Path.Combine(staging, "item" + extension);
            write(item);
            string destination = Path.Combine(parent, stem + extension);
            for (int i = 2; Path.Exists(destination); i++)
                destination = Path.Combine(parent, $"{stem} ({i}){extension}");
            FileTransfers.MoveWithoutReplacing(item, destination);
            return destination;
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // An interrupted operation may leave a staging directory.
            }
        }
    }
}
