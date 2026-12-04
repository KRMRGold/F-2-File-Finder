namespace F2.Core;

public static class LocalPaths
{
    public static StringComparer Comparer { get; } = StringComparer.OrdinalIgnoreCase;

    public static string Normalize(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Length < 3 || !char.IsAsciiLetter(path[0]) ||
            path[1] != ':' || path.IndexOf(':', 2) >= 0)
        {
            throw new ArgumentException("Enter a full local drive path, such as C:\\Projects.");
        }

        string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (new DriveInfo(fullPath[..3]).DriveType == DriveType.Network)
        {
            throw new IOException("Network drives are outside the prototype.");
        }

        return fullPath;
    }

    public static IReadOnlyList<string> Chain(string root, string folder)
    {
        List<string> chain = [];
        for (string? current = folder; current is not null; current = Path.GetDirectoryName(current))
        {
            chain.Add(current);
            if (Comparer.Equals(root, current))
            {
                chain.Reverse();
                return chain;
            }
        }

        return [];
    }

    public static string RebaseMovedPath(string path, string source, string destination)
    {
        if (Comparer.Equals(path, source))
        {
            return destination;
        }

        return Chain(source, path).Count > 0 ? Path.Combine(destination, Path.GetRelativePath(source, path)) : path;
    }

    public static void RequireOrdinaryPath(string path)
    {
        string root = Path.GetPathRoot(path)!;
        foreach (string ancestor in Chain(root, path))
        {
            if (File.GetAttributes(ancestor).HasFlag(FileAttributes.ReparsePoint))
            {
                throw new IOException("This path crosses a link. Open its resolved target explicitly.");
            }
        }
    }
}
