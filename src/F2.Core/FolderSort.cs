using System.Globalization;

namespace F2.Core;

public enum FolderSort { Newest, Oldest, NameAscending, NameDescending, Largest, Smallest, Type }

public static class FolderSorting
{
    private static readonly StringComparer Names = StringComparer.Create(CultureInfo.CurrentCulture,
        CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    public static BrowserEntry[] Order(IEnumerable<BrowserEntry> entries, FolderSort sort)
    {
        var foldersFirst = entries.OrderByDescending(entry => entry.IsFolder);
        var ordered = sort switch
        {
            FolderSort.Newest => foldersFirst.ThenByDescending(entry => entry.ModifiedUtc),
            FolderSort.Oldest => foldersFirst.ThenBy(entry => entry.ModifiedUtc),
            FolderSort.NameDescending => foldersFirst.ThenByDescending(entry => entry.Name, Names),
            FolderSort.Largest => foldersFirst.ThenByDescending(entry => entry.Size),
            FolderSort.Smallest => foldersFirst.ThenBy(entry => entry.Size),
            FolderSort.Type => foldersFirst.ThenBy(entry => entry.IsFolder ? "" : Path.GetExtension(entry.Name), Names),
            _ => foldersFirst,
        };
        return ordered.ThenBy(entry => entry.Name, Names)
            .ThenBy(entry => entry.Name, StringComparer.Ordinal).ToArray();
    }
}
