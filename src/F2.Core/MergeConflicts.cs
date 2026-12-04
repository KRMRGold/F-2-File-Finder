namespace F2.Core;

public sealed record MergeConflictHunk(int Start, int Length, string Current, string Incoming);

public sealed record MergeConflicts(IReadOnlyList<MergeConflictHunk> Hunks, bool Incomplete)
{
    public bool HasMarkers => Incomplete || Hunks.Count > 0;

    public static MergeConflicts Parse(string text)
    {
        var hunks = new List<MergeConflictHunk>();
        int start = -1;
        int width = 0;
        int currentStart = 0;
        int currentEnd = -1;
        int incomingStart = -1;
        bool incomplete = false;
        bool ambiguous = false;

        for (int offset = 0; offset < text.Length;)
        {
            int widthToEnd = text.AsSpan(offset).IndexOfAny('\r', '\n');
            int end = widthToEnd < 0 ? text.Length : offset + widthToEnd;
            int next = end < text.Length ? end + 1 : end;
            if (next < text.Length && text[end] == '\r' && text[next] == '\n')
            {
                next++;
            }
            var line = text.AsSpan(offset, end - offset);
            var marker = ReadMarker(line);
            if (marker.Kind == '<')
            {
                ambiguous = start >= 0;
                incomplete |= ambiguous;
                start = offset;
                width = marker.Width;
                currentStart = next;
                currentEnd = incomingStart = -1;
            }
            else if (marker.Kind == '>' && start < 0)
            {
                incomplete = true;
            }
            else if (start >= 0 && marker.Width == width)
            {
                if (marker.Kind == '|' && currentEnd < 0 && incomingStart < 0)
                {
                    currentEnd = offset;
                }
                else if (marker.Kind == '=' && incomingStart < 0)
                {
                    if (currentEnd < 0)
                    {
                        currentEnd = offset;
                    }
                    incomingStart = next;
                }
                else if (marker.Kind == '>')
                {
                    if (!ambiguous && incomingStart >= 0)
                    {
                        hunks.Add(new MergeConflictHunk(start, next - start, text[currentStart..currentEnd],
                            text[incomingStart..offset]));
                    }
                    else
                    {
                        incomplete = true;
                    }
                    start = -1;
                }
                else
                {
                    ambiguous = true;
                }
            }
            offset = next;
        }

        return new MergeConflicts(hunks, incomplete || start >= 0);
    }

    private static (char Kind, int Width) ReadMarker(ReadOnlySpan<char> line)
    {
        if (line.Length < 7 || line[0] is not ('<' or '>' or '|' or '='))
        {
            return default;
        }

        char kind = line[0];
        int width = 1;
        while (width < line.Length && line[width] == kind)
        {
            width++;
        }

        bool valid = width == line.Length || (kind != '=' && line[width] is ' ' or '\t');
        return width >= 7 && valid ? (kind, width) : default;
    }
}
