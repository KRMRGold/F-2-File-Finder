using System.Text;

namespace F2.Core;

public enum PreviewKind { Image, Video, Audio, Text, Pdf }

/// <summary>
/// Which files the browser preview card can show. Media, text and PDF share one
/// wheel sequence in folder list order; anything else is skipped.
/// </summary>
public static class PreviewFiles
{
    // Broad text/code set: the preview page is the inline editor for these.
    // Classification is name-only; whether a given file can actually be
    // edited (UTF-8, size, line endings) is decided when it is opened, and
    // files that cannot be edited fall back to a read-only preview.
    public static readonly IReadOnlySet<string> TextExtensions = new HashSet<string>(
    [
        ".md", ".markdown", ".mdx", ".txt", ".text", ".rst", ".tex", ".log", ".csv", ".tsv",
        ".cs", ".csx", ".fs", ".fsx", ".vb", ".csproj", ".fsproj", ".vbproj", ".props", ".targets",
        ".sln", ".xaml", ".axaml", ".razor", ".cshtml",
        ".js", ".mjs", ".cjs", ".ts", ".tsx", ".jsx", ".vue", ".svelte", ".astro",
        ".json", ".jsonc", ".html", ".htm", ".css", ".scss", ".sass", ".less",
        ".xml", ".plist", ".yml", ".yaml", ".toml", ".ini", ".cfg", ".conf", ".properties",
        ".sh", ".bash", ".zsh", ".ps1", ".psm1", ".psd1", ".bat", ".cmd",
        ".py", ".rb", ".php", ".pl", ".lua", ".rs", ".go", ".java", ".kt", ".kts", ".scala",
        ".c", ".h", ".cpp", ".hpp", ".cc", ".hh", ".swift", ".dart", ".groovy", ".gradle",
        ".sql", ".tf", ".hcl", ".diff", ".patch", ".reg", ".inf", ".desktop", ".service",
        ".gitignore", ".gitattributes", ".gitmodules", ".dockerignore", ".editorconfig",
        ".license", ".example",
    ], StringComparer.OrdinalIgnoreCase);

    // Extensionless (or any-extension) names that are text by convention.
    private static readonly IReadOnlySet<string> TextNames = new HashSet<string>(
    [
        "README", "LICENSE", "LICENCE", "COPYING", "NOTICE", "AUTHORS", "CHANGELOG",
        "Makefile", "Dockerfile", "Containerfile", "CMakeLists.txt", "Justfile", "Rakefile",
        ".gitignore", ".gitattributes", ".gitmodules", ".dockerignore", ".editorconfig",
    ], StringComparer.OrdinalIgnoreCase);

    public static PreviewKind? Classify(string name)
    {
        string extension = Path.GetExtension(name);
        if (MarkdownMedia.ImageExtensions.Contains(extension)) return PreviewKind.Image;
        if (MarkdownMedia.VideoExtensions.Contains(extension)) return PreviewKind.Video;
        if (MarkdownMedia.AudioExtensions.Contains(extension)) return PreviewKind.Audio;
        if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) return PreviewKind.Pdf;
        if (TextExtensions.Contains(extension) || IsTextName(name))
        {
            return PreviewKind.Text;
        }
        return null;
    }

    private static bool IsTextName(string name) =>
        TextNames.Contains(name) ||
        TextNames.Contains(Path.GetFileNameWithoutExtension(name)) ||
        name.StartsWith("LICENSE-", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("LICENCE-", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("COPYING-", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("README-", StringComparison.OrdinalIgnoreCase);

    public static bool IsPreviewable(string name) => Classify(name) is not null;

    /// <summary>
    /// Index reached by stepping <paramref name="steps"/> previewable entries
    /// from <paramref name="current"/> in <paramref name="direction"/> (+1/-1),
    /// skipping non-previewable names and stopping at the last previewable
    /// entry before the end of the list. Returns -1 when there is nowhere to go.
    /// Callers blank out names that must be skipped for other reasons (folders,
    /// links, files from another folder); empty names never classify.
    /// </summary>
    public static int Step(IReadOnlyList<string> names, int current, int direction, int steps)
    {
        if (direction == 0 || steps <= 0 || current < 0 || current >= names.Count)
        {
            return -1;
        }

        int target = -1;
        for (int i = current + direction; i >= 0 && i < names.Count; i += direction)
        {
            if (IsPreviewable(names[i]))
            {
                target = i;
                if (--steps == 0)
                {
                    break;
                }
            }
        }
        return target;
    }
}

/// <summary>Decoding for the read-only text preview in the media viewer.</summary>
public static class TextPreview
{
    /// <summary>Bytes read for a preview; larger files show their first part.</summary>
    public const int MaximumBytes = 256 * 1024;

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    /// <summary>
    /// Decodes UTF-8 (with or without BOM) for display, normalizing line
    /// endings to CRLF for the WinUI text box. When <paramref name="truncated"/>
    /// is set the byte cap may have split a multi-byte character at the end;
    /// that partial character is dropped instead of failing the preview.
    /// Throws <see cref="InvalidDataException"/> for binary or non-UTF-8 content.
    /// </summary>
    public static string Decode(ReadOnlySpan<byte> bytes, bool truncated)
    {
        if (bytes.StartsWith(Bom))
        {
            bytes = bytes[Bom.Length..];
        }

        string text;
        int trimmed = 0;
        while (true)
        {
            try
            {
                text = Utf8.GetString(bytes);
                break;
            }
            catch (DecoderFallbackException error)
            {
                // Only a character split by the preview cap may be trimmed,
                // and a UTF-8 character is at most four bytes long.
                if (!truncated || trimmed >= 3 || bytes.Length == 0)
                {
                    throw new InvalidDataException("Only UTF-8 text files can be previewed.", error);
                }
                bytes = bytes[..^1];
                trimmed++;
            }
        }

        if (text.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t')))
        {
            throw new InvalidDataException("The content contains binary or unsupported control characters.");
        }

        return text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Replace("\n", "\r\n", StringComparison.Ordinal);
    }
}
