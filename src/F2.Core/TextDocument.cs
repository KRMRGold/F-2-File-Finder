using System.Security.Cryptography;
using System.Text;

namespace F2.Core;

public sealed class DocumentConflictException() : IOException(
    "The file changed on disk. Your edits are still in the buffer. Copy them before closing or reloading.");

public sealed class TextDocument
{
    public const int MaximumBytes = 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];
    private bool hasBom;
    private bool usesCrLf;
    private FileVersion version;
    private string savedText;

    public string Path { get; private set; }

    /// <summary>Follow a rename/move of the file on disk; buffer text is unchanged.</summary>
    public void MoveTo(string path) => Path = path;
    public string Name => System.IO.Path.GetFileName(Path);
    public string Text { get; private set; }
    public bool IsDirty => Text != savedText;

    private TextDocument(string path, string text, bool hasBom, bool usesCrLf, FileVersion version)
    {
        Path = path;
        this.hasBom = hasBom;
        this.usesCrLf = usesCrLf;
        this.version = version;
        savedText = Text = text;
    }

    public static async Task<TextDocument> OpenAsync(string path)
    {
        using FileStream file = OpenExisting(path);
        byte[] bytes = await ReadAsync(file).ConfigureAwait(false);
        bool hasBom = bytes.AsSpan().StartsWith(Bom);
        string text;
        try
        {
            text = Utf8.GetString(bytes.AsSpan(hasBom ? Bom.Length : 0));
        }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException("Only UTF-8 text files are supported.", error);
        }

        ValidateText(text);
        bool hasCrLf = text.Contains("\r\n", StringComparison.Ordinal);
        string other = text.Replace("\r\n", "", StringComparison.Ordinal);
        if (other.Contains('\r') || (hasCrLf && other.Contains('\n')))
        {
            throw new InvalidDataException("Mixed or CR-only line endings are not supported. The file was left intact.");
        }

        return new TextDocument(path, NormalizeNewlines(text), hasBom, hasCrLf, FileVersion.Read(file, bytes));
    }

    internal void ReloadFrom(TextDocument latest)
    {
        hasBom = latest.hasBom;
        usesCrLf = latest.usesCrLf;
        version = latest.version;
        savedText = Text = latest.Text;
    }

    public void Edit(string text) => Text = NormalizeNewlines(text);

    public async Task SaveAsync()
    {
        if (!IsDirty)
        {
            return;
        }

        string pending = Text;
        ValidateText(pending);
        string serialized = usesCrLf ? pending.Replace("\n", "\r\n", StringComparison.Ordinal) : pending;
        int byteCount;
        try
        {
            byteCount = Utf8.GetByteCount(serialized);
        }
        catch (EncoderFallbackException error)
        {
            throw new InvalidDataException("The buffer contains an invalid Unicode character.", error);
        }

        int offset = hasBom ? Bom.Length : 0;
        if (byteCount > MaximumBytes - offset)
        {
            throw SizeError();
        }

        byte[] bytes = new byte[byteCount + offset];
        if (hasBom)
        {
            Bom.CopyTo(bytes, 0);
        }

        Utf8.GetBytes(serialized.AsSpan(), bytes.AsSpan(offset));
        string temp = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!, $".f2-{Guid.NewGuid():N}.tmp");
        bool ownsTemp = false;
        try
        {
            using FileStream original = OpenExisting(Path, conflictIfMissing: true);
            if (FileVersion.Read(original, await ReadAsync(original).ConfigureAwait(false)) != version)
            {
                throw new DocumentConflictException();
            }

            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       bufferSize: 4096, FileOptions.Asynchronous))
            {
                ownsTemp = true;
                await output.WriteAsync(bytes).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }

            // Keep the original open against in-place writes and check the name again before replacing it.
            using (FileStream current = OpenExisting(Path, conflictIfMissing: true))
            {
                if (FileVersion.Read(current, await ReadAsync(current).ConfigureAwait(false)) != version)
                {
                    throw new DocumentConflictException();
                }
            }

            File.Replace(temp, Path, destinationBackupFileName: null);
            ownsTemp = false;

            using FileStream replaced = OpenExisting(Path, conflictIfMissing: true);
            byte[] written = await ReadAsync(replaced).ConfigureAwait(false);
            if (!written.AsSpan().SequenceEqual(bytes))
            {
                throw new DocumentConflictException();
            }

            version = FileVersion.Read(replaced, written);
            savedText = pending;
        }
        finally
        {
            if (ownsTemp)
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static FileStream OpenExisting(string path, bool conflictIfMissing = false)
    {
        try
        {
            LocalPaths.RequireOrdinaryPath(path);
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (IOException error) when (conflictIfMissing && error is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new DocumentConflictException();
        }
    }

    private static async Task<byte[]> ReadAsync(FileStream file)
    {
        long length = file.Length;
        if (length > MaximumBytes)
        {
            throw SizeError();
        }

        byte[] bytes = new byte[(int)length];
        await file.ReadExactlyAsync(bytes).ConfigureAwait(false);
        return bytes;
    }

    private static InvalidDataException SizeError() =>
        new("Files and buffers larger than 1 MiB are outside the text editor’s prototype limit.");

    private static void ValidateText(string text)
    {
        if (text.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t')))
        {
            throw new InvalidDataException("The content contains binary or unsupported control characters.");
        }
    }

    private static string NormalizeNewlines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private sealed record FileVersion(LocalFileIdentity Identity, string Hash)
    {
        public static FileVersion Read(FileStream file, byte[] bytes) =>
            new(LocalFileIdentity.Read(file.SafeFileHandle), Convert.ToHexString(SHA256.HashData(bytes)));
    }
}
