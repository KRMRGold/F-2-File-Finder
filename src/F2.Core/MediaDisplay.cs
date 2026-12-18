namespace F2.Core;

public static class MediaDisplay
{
    public static string PlaybackTime(TimeSpan position, TimeSpan duration)
    {
        long total = Math.Max(0, duration.Ticks / TimeSpan.TicksPerSecond);
        long elapsed = Math.Max(0, position.Ticks / TimeSpan.TicksPerSecond);
        if (duration > TimeSpan.Zero)
        {
            total = Math.Max(1, total);
            elapsed = Math.Min(total, elapsed);
        }
        return $"{Clock(elapsed)} / {(total == 0 ? "--:--" : Clock(total))}";
    }

    private static string Clock(long seconds) => seconds >= 3600
        ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}"
        : $"{seconds / 60}:{seconds % 60:00}";

    public static string FileSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB", "EB"];
        double size = bytes;
        int unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return FormattableString.Invariant($"{size:0.##} {units[unit]}");
    }
}
