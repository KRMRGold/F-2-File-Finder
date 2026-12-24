using System.Text;

namespace F2.Core;

public enum PreviewKind { Image, Video, Audio, Text }

/// <summary>
/// Which files the browser preview card can show. Media and text share one
/// wheel sequence in folder list order; anything else is skipped.
/// </summary>
public static class PreviewFiles
{
    public static readonly IReadOnlySet<string> TextExtensions =
        new HashSet<string>([".md", ".markdown", ".txt"], StringComparer.OrdinalIgnoreCase);

    public static PreviewKind? Classify(string name)
    {
        string extension = Path.GetExtension(name);
        if (MarkdownMedia.ImageExtensions.Contains(extension)) return PreviewKind.Image;
        if (MarkdownMedia.VideoExtensions.Contains(extension)) return PreviewKind.Video;
        if (MarkdownMedia.AudioExtensions.Contains(extension)) return PreviewKind.Audio;
        if (TextExtensions.Contains(extension)) return PreviewKind.Text;
        return null;
    }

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
