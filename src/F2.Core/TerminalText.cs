using System.Text;
using System.Text.RegularExpressions;

namespace F2.Core;

public enum TerminalShellKind { GitBash, PowerShell }

/// <summary>Where the piped terminal looks for each shell, in preference order.</summary>
public static class TerminalShells
{
    public static string Label(TerminalShellKind kind) => kind == TerminalShellKind.GitBash ? "Git Bash" : "PowerShell";

    public static IReadOnlyList<string> Candidates(TerminalShellKind kind,
        string programFiles, string programFilesX86, string localApplicationData, string systemDirectory)
    {
        if (kind == TerminalShellKind.PowerShell)
        {
            // The built-in Windows PowerShell is always present on Windows 11.
            return [Path.Combine(systemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")];
        }

        // bash.exe is the shell itself; git-bash.exe is only a GUI launcher.
        List<string> candidates = [];
        foreach (string root in new[]
        {
            Path.Combine(programFiles, "Git"),
            Path.Combine(programFilesX86, "Git"),
            Path.Combine(localApplicationData, "Programs", "Git"),
        })
        {
            candidates.Add(Path.Combine(root, "usr", "bin", "bash.exe"));
            candidates.Add(Path.Combine(root, "bin", "bash.exe"));
        }
        return candidates;
    }
}

/// <summary>Plain-text cleanup for piped shell output.</summary>
public static partial class TerminalText
{
    [GeneratedRegex(@"https?://(?:localhost|127\.0\.0\.1)(?::\d{1,5})?(?:/[^\s'""<>]*)?", RegexOptions.IgnoreCase)]
    private static partial Regex LocalhostUrlPattern();

    /// <summary>The last localhost URL in a chunk of output, if any.</summary>
    public static string? FindLocalhostUrl(string text)
    {
        Match? last = null;
        foreach (Match match in LocalhostUrlPattern().Matches(text))
        {
            last = match;
        }
        return last?.Value.TrimEnd('.', ',', ';', ')', ']', '}');
    }

    /// <summary>Removes ANSI/VT escape sequences (colors, cursor moves, titles).</summary>
    public static string StripAnsi(string text) => StripAnsi(text, out _);

    internal static string StripAnsi(string text, out string pending)
    {
        var result = new StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            char character = text[i];
            if (character != '\u001b')
            {
                result.Append(character);
                i++;
                continue;
            }
            if (i + 1 >= text.Length)
            {
                pending = text[i..];
                return result.ToString();
            }

            char next = text[i + 1];
            if (next == '[')
            {
                // CSI: parameters/intermediates until a final byte in @..~.
                int end = i + 2;
                while (end < text.Length && text[end] is >= '\u0020' and <= '\u003f')
                {
                    end++;
                }
                if (end >= text.Length)
                {
                    pending = text[i..];
                    return result.ToString();
                }
                i = end + 1;
            }
            else if (next is ']' or 'P' or 'X' or '^' or '_')
            {
                // OSC/DCS/SOS/PM/APC strings end at BEL or ST (ESC \).
                int end = i + 2;
                bool terminated = false;
                while (end < text.Length)
                {
                    if (text[end] == '\a')
                    {
                        end++;
                        terminated = true;
                        break;
                    }
                    if (text[end] == '\u001b' && end + 1 < text.Length && text[end + 1] == '\\')
                    {
                        end += 2;
                        terminated = true;
                        break;
                    }
                    end++;
                }
                if (!terminated)
                {
                    pending = text[i..];
                    return result.ToString();
                }
                i = end;
            }
            else if (next is '(' or ')' or '*' or '+' or '#' or '%')
            {
                // Character-set / designation escapes take one more byte.
                if (i + 2 >= text.Length)
                {
                    pending = text[i..];
                    return result.ToString();
                }
                i += 3;
            }
            else
            {
                i += 2;
            }
        }

        pending = "";
        return result.ToString();
    }

    /// <summary>Warnings interactive bash prints when its stdin is a pipe, not a terminal.</summary>
    internal static bool IsShellNoise(string line) =>
        line.Contains("cannot set terminal process group", StringComparison.Ordinal) ||
        line.Contains("no job control in this shell", StringComparison.Ordinal);
}

/// <summary>
/// Scrollback for one piped terminal session. Handles ANSI escapes (including
/// sequences split across chunks), carriage-return progress lines, backspaces,
/// a character cap trimmed from the top, and the shell's prompt sentinel:
/// a line containing <c>marker + working directory + marker</c>, which is
/// removed from the log and reported so the app knows the shell is idle.
/// </summary>
public sealed class TerminalLog
{
    public const int MaximumCharacters = 200_000;

    private readonly string marker;
    private readonly StringBuilder completed = new();
    private readonly StringBuilder currentLine = new();
    private string pendingEscape = "";
    private bool pendingCarriageReturn;
    private bool lastLineWasBlank;

    public TerminalLog(string marker) => this.marker = marker;

    public string Text => completed.ToString() + currentLine;

    public int Length => completed.Length + currentLine.Length;

    /// <summary>Drops everything after <paramref name="length"/> characters.</summary>
    public void TruncateTo(int length)
    {
        if (Length <= length) return;
        if (length <= completed.Length)
        {
            completed.Length = length;
            currentLine.Clear();
        }
        else
        {
            currentLine.Length = length - completed.Length;
        }
        // Re-derive blank-run state from what remains: a trailing blank
        // line means the next blank collapses into it.
        lastLineWasBlank = currentLine.Length == 0 && completed.Length >= 2 &&
            completed[^1] == '\n' && completed[^2] == '\n';
    }

    public void Clear()
    {
        completed.Clear();
        currentLine.Clear();
        pendingEscape = "";
        pendingCarriageReturn = false;
        lastLineWasBlank = false;
    }

    /// <summary>Appends output; returns the working directory of each prompt sentinel seen.</summary>
    public IReadOnlyList<string> Append(string chunk)
    {
        List<string> prompts = [];
        string text = TerminalText.StripAnsi(pendingEscape + chunk, out pendingEscape);
        foreach (char character in text)
        {
            if (pendingCarriageReturn)
            {
                pendingCarriageReturn = false;
                if (character == '\n')
                {
                    CompleteLine(prompts);
                    continue;
                }
                // A bare CR rewrites the current line (progress output).
                currentLine.Clear();
            }

            switch (character)
            {
                case '\r':
                    pendingCarriageReturn = true;
                    break;
                case '\n':
                    CompleteLine(prompts);
                    break;
                case '\b':
                    if (currentLine.Length > 0)
                    {
                        currentLine.Length--;
                    }
                    break;
                default:
                    // \u001f is part of the prompt sentinel marker.
                    if (!char.IsControl(character) || character is '\t' or '\u001f')
                    {
                        currentLine.Append(character);
                    }
                    break;
            }
        }

        Trim();
        return prompts;
    }

    private void CompleteLine(List<string> prompts)
    {
        string line = currentLine.ToString();
        currentLine.Clear();

        int first = line.IndexOf(marker, StringComparison.Ordinal);
        if (first >= 0)
        {
            int second = line.IndexOf(marker, first + marker.Length, StringComparison.Ordinal);
            if (second >= 0)
            {
                prompts.Add(line[(first + marker.Length)..second]);
                // Keep any real output that shared the sentinel's line.
                line = line[..first] + line[(second + marker.Length)..];
                if (line.Length == 0)
                {
                    return;
                }
            }
        }

        if (TerminalText.IsShellNoise(line))
        {
            return;
        }

        // Piped shells leave a couple of blank lines after every command
        // (echo, prompt, sentinel). Keep one intentional blank line and
        // collapse any run beyond that. Sentinel-only lines return above
        // without touching this state, so blanks around a sentinel still
        // collapse into one.
        bool blank = string.IsNullOrWhiteSpace(line);
        if (blank && lastLineWasBlank)
        {
            return;
        }
        lastLineWasBlank = blank;

        completed.Append(line).Append('\n');
    }

    private void Trim()
    {
        int excess = completed.Length + currentLine.Length - MaximumCharacters;
        if (excess <= 0)
        {
            return;
        }

        if (excess < completed.Length)
        {
            // Prefer cutting at a line boundary, but only nearby: a single
            // huge line must keep its tail, not drop the whole scrollback.
            int cut = excess;
            while (cut < completed.Length && completed[cut - 1] != '\n' &&
                   cut - excess < 4096)
            {
                cut++;
            }
            if (cut < completed.Length && completed[cut - 1] != '\n')
            {
                cut = excess;
            }
            completed.Remove(0, cut);
            excess = completed.Length + currentLine.Length - MaximumCharacters;
        }
        else
        {
            completed.Clear();
            excess = currentLine.Length - MaximumCharacters;
        }

        if (excess > 0)
        {
            currentLine.Remove(0, excess);
        }
    }
}
