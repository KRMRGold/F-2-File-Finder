using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace F2.Core;

public enum GitApproval { New, Approved, Replaced, Invalid }

public sealed record RememberedGitRepository(string Root, LocalFileIdentity Marker);

public sealed class GitApprovalStore(string folder)
{
    public string RecordPath(string root) => Path.Combine(folder,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(LocalPaths.Normalize(root).ToUpperInvariant()))) + ".json");

    public GitApproval Check(string root)
    {
        root = LocalPaths.Normalize(root);
        RememberedGitRepository? saved;
        try
        {
            saved = JsonSerializer.Deserialize<RememberedGitRepository>(File.ReadAllText(RecordPath(root)));
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return GitApproval.New;
        }
        catch (JsonException) { return GitApproval.Invalid; }

        // Access and sharing errors must be reported, never treated as a missing approval.
        if (saved is null || !LocalPaths.Comparer.Equals(saved.Root, root)) return GitApproval.Invalid;
        return saved.Marker == LocalFileIdentity.Read(Path.Combine(root, ".git"))
            ? GitApproval.Approved : GitApproval.Replaced;
    }

    public void Remember(string root)
    {
        root = LocalPaths.Normalize(root);
        var saved = new RememberedGitRepository(root, LocalFileIdentity.Read(Path.Combine(root, ".git")));
        Directory.CreateDirectory(folder);
        string path = RecordPath(root);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(saved));
            File.Move(temp, path, overwrite: true);
            if (Check(root) != GitApproval.Approved)
                throw new IOException("The saved approval no longer matches this repository. Refresh and review it again.");
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
