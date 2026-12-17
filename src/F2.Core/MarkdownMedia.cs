namespace F2.Core;

public enum MediaKind { Image, Video, Audio }

public sealed record MarkdownMedia(string Location, MediaKind Kind, Uri? Remote, string Extension)
{
    public static readonly IReadOnlySet<string> ImageExtensions =
        new HashSet<string>([".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico", ".svg", ".heic", ".avif"], StringComparer.OrdinalIgnoreCase);
    public static readonly IReadOnlySet<string> VideoExtensions =
        new HashSet<string>([".mp4", ".m4v", ".mov", ".webm", ".mkv", ".avi", ".wmv"], StringComparer.OrdinalIgnoreCase);
    public static readonly IReadOnlySet<string> AudioExtensions =
        new HashSet<string>([".wav", ".mp3", ".flac", ".aac", ".m4a", ".ogg", ".opus", ".wma", ".aif", ".aiff"],
            StringComparer.OrdinalIgnoreCase);

    public static MarkdownMedia? Resolve(string document, string? target)
    {
        if (string.IsNullOrWhiteSpace(target) || target.Length > 4096) return null;
        try
        {
            if (Uri.TryCreate(target, UriKind.Absolute, out var uri))
            {
                if (uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0 || !uri.IsDefaultPort)
                    return null;
                const string prefix = "/user-attachments/assets/";
                bool attachment = uri.IdnHost == "github.com" &&
                    uri.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal) &&
                    Guid.TryParseExact(uri.AbsolutePath[prefix.Length..], "D", out _);
                return Create(uri.AbsoluteUri, uri, attachment ? ".mp4" : Path.GetExtension(uri.AbsolutePath));
            }

            string relative = Uri.UnescapeDataString(target.Split('?', '#')[0]).Replace('/', '\\');
            if (Path.IsPathRooted(relative) || relative.Contains(':') || relative.Contains('\0')) return null;
            string? folder = Path.GetDirectoryName(document);
            if (folder is null) return null;
            string path = Path.GetFullPath(relative, folder);
            if (LocalPaths.Chain(folder, path).Count < 2) return null;
            return Create(path, null, Path.GetExtension(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UriFormatException)
        {
            return null;
        }
    }

    private static MarkdownMedia? Create(string location, Uri? remote, string extension)
    {
        MediaKind? kind = ImageExtensions.Contains(extension) ? MediaKind.Image :
            VideoExtensions.Contains(extension) ? MediaKind.Video :
            AudioExtensions.Contains(extension) ? MediaKind.Audio : null;
        return kind is null ? null : new(location, kind.Value, remote, extension.ToLowerInvariant());
    }

    public static bool AcceptRedirect(Uri original, Uri next) =>
        next.Scheme == Uri.UriSchemeHttps && next.IsDefaultPort && next.UserInfo.Length == 0 &&
        (next.IdnHost == original.IdnHost ||
         original.IdnHost == "github.com" && (next.IdnHost.EndsWith(".githubusercontent.com", StringComparison.Ordinal) ||
            next.IdnHost == "github-production-user-asset-6210df.s3.amazonaws.com"));
}
