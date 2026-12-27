using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace F2.App;

/// <summary>
/// Pop-out window sizes (viewer and terminal): each pop-out remembers
/// the size it was last left at, across dock-back and across restarts,
/// independent of the docked sizes. Size only, not position: restoring
/// a position risks landing off-screen when monitors change, so the
/// window opens wherever Windows puts it, at the remembered size.
/// Sizes are AppWindow physical pixels, clamped to a usable minimum
/// and to the display work area on restore.
/// </summary>
public sealed partial class BrowserPane
{
    private static readonly string ViewerPopOutSetting = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F-2", "viewer-popout.txt");
    private static readonly string TerminalPopOutSetting = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "F-2", "terminal-popout.txt");

    // Size a pop-out window to its remembered size (or the default on
    // first pop-out) and start remembering resizes. Call before
    // Activate, and before subscribing the dock-back Closed handler,
    // so the final save on close runs first.
    private void ApplyAndTrackPopOutSize(Window window, string setting,
        int defaultWidth, int defaultHeight, int minWidth, int minHeight)
    {
        int width = defaultWidth;
        int height = defaultHeight;
        try
        {
            // "900|640"; anything unparsable keeps the default.
            string[] parts = File.ReadAllText(setting).Trim().Split('|');
            if (parts.Length == 2 &&
                int.TryParse(parts[0], System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out int savedWidth) &&
                int.TryParse(parts[1], System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out int savedHeight))
            {
                width = savedWidth;
                height = savedHeight;
            }
        }
        catch (Exception error) when (IsFileError(error))
        {
            // Missing or unreadable setting: first pop-out, default size.
        }
        width = Math.Clamp(width, minWidth, 7680);
        height = Math.Clamp(height, minHeight, 4320);
        try
        {
            // Never restore larger than the work area of the display
            // the window is on (primary before it is shown), so a size
            // remembered on a bigger monitor still fits this one.
            var workArea = DisplayArea.GetFromWindowId(
                window.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            if (workArea.Width > 0)
            {
                width = Math.Min(width, Math.Max(minWidth, workArea.Width));
            }
            if (workArea.Height > 0)
            {
                height = Math.Min(height, Math.Max(minHeight, workArea.Height));
            }
        }
        catch (Exception)
        {
            // Display lookup is a clamp nicety; the absolute clamps
            // above already keep the size sane.
        }
        window.AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));

        // Remember resizes, debounced so a drag does not write the
        // file per pixel; the close handler below saves the final
        // size even if the debounce has not fired yet (dock-back,
        // pop-out x, and app shutdown all close the window).
        DispatcherQueueTimer saveTimer = DispatcherQueue.CreateTimer();
        saveTimer.Interval = TimeSpan.FromMilliseconds(500);
        saveTimer.IsRepeating = false;
        saveTimer.Tick += (_, _) =>
            SavePopOutSize(window, setting, minWidth, minHeight);
        window.AppWindow.Changed += (_, args) =>
        {
            if (args.DidSizeChange)
            {
                saveTimer.Stop();
                saveTimer.Start();
            }
        };
        window.Closed += (_, _) =>
        {
            saveTimer.Stop();
            SavePopOutSize(window, setting, minWidth, minHeight);
        };
    }

    private static void SavePopOutSize(Window window, string setting,
        int minWidth, int minHeight)
    {
        // A maximized or minimized pop-out has no meaningful size to
        // remember; keep the last restored size instead, so un-maximizing
        // (or the next pop-out) returns to it.
        if (window.AppWindow.Presenter is OverlappedPresenter presenter &&
            presenter.State != OverlappedPresenterState.Restored)
        {
            return;
        }
        var size = window.AppWindow.Size;
        if (size.Width <= 0 || size.Height <= 0)
        {
            return;
        }
        int width = Math.Clamp(size.Width, minWidth, 7680);
        int height = Math.Clamp(size.Height, minHeight, 4320);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(setting)!);
            File.WriteAllText(setting, string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{width}|{height}"));
        }
        catch (Exception error) when (IsFileError(error))
        {
            // Remembering the size is a convenience; failing to write
            // it (read-only profile, disk full) must not interrupt
            // docking back or closing, and a notice per resize would
            // spam, so this stays silent.
        }
    }
}
