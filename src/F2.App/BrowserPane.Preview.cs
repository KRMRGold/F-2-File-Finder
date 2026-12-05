using System.Runtime.InteropServices;
using F2.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace F2.App;

public sealed partial class BrowserPane
{
    private static readonly HashSet<string> imageExtensions =
        new([".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico"], StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? previewWork;
    private string? previewPath;
    private int previewWheelDelta;

    private static bool IsPreviewable(BrowserEntry entry) => !entry.IsFolder && !entry.IsLink &&
        imageExtensions.Contains(Path.GetExtension(entry.Name));

    private void UpdateImagePreview(ColumnNavigation? active)
    {
        string? path = null;
        if (active is not null && navigation.FocusedItem is { } selected && navigation.Selected.Contains(selected) &&
            panes[active].Rows.Any(row => LocalPaths.Comparer.Equals(row.Entry.Path, selected) && IsPreviewable(row.Entry)))
        {
            path = selected;
        }

        if (!StringComparer.Ordinal.Equals(previewPath, path))
        {
            previewPath = path;
            LoadImagePreview(path);
        }
    }

    private async void OpenPreviewImage(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (stopped || PreviewImage.Source is null || previewPath is not { } path)
        {
            return;
        }

        args.Handled = true;
        await OpenDefaultAsync(path);
    }

    private void BrowseImagesWithWheel(object sender, PointerRoutedEventArgs args)
    {
        var wheel = args.GetCurrentPoint(PreviewCard).Properties;
        if (wheel.IsHorizontalMouseWheel || wheel.MouseWheelDelta == 0 || IsTransferring ||
            previewPath is not { } path || navigation.Active is not { } active || HasRequest(active) ||
            !LocalPaths.Comparer.Equals(navigation.FocusedItem, path) || !navigation.Selected.Contains(path))
        {
            return;
        }

        args.Handled = true;
        const int wheelNotch = 120;
        previewWheelDelta += wheel.MouseWheelDelta;
        int steps = Math.Abs(previewWheelDelta / wheelNotch);
        int direction = -Math.Sign(previewWheelDelta);
        previewWheelDelta %= wheelNotch;
        if (steps == 0)
        {
            return;
        }

        FolderColumn column = panes[active];
        int current = 0;
        while (current < column.Rows.Count && !LocalPaths.Comparer.Equals(column.Rows[current].Entry.Path, path))
        {
            current++;
        }
        if (current == column.Rows.Count)
        {
            return;
        }

        string? parent = Path.GetDirectoryName(path);
        BrowserRow? target = null;
        for (int i = current + direction; i >= 0 && i < column.Rows.Count; i += direction)
        {
            BrowserRow row = column.Rows[i];
            if (IsPreviewable(row.Entry) && LocalPaths.Comparer.Equals(Path.GetDirectoryName(row.Entry.Path), parent))
            {
                target = row;
                if (--steps == 0)
                {
                    break;
                }
            }
        }
        if (target is not null)
        {
            SelectOnly(column, target);
            navigation.Focus(target.Entry.Path);
            UpdateImagePreview(active);
            column.List.ScrollIntoView(target);
            ScheduleRender();
        }
    }

    private void ResetPreviewWheel(object sender, PointerRoutedEventArgs args) => previewWheelDelta = 0;

    private void HideImagePreview(object sender, RoutedEventArgs args)
    {
        LoadImagePreview(null);
    }

    private async void LoadImagePreview(string? path)
    {
        previewWork?.Cancel();
        previewWork = null;
        PreviewImage.Source = null;
        PreviewSize.Text = "";
        if (path is null)
        {
            previewWheelDelta = 0;
            PreviewCard.Visibility = Visibility.Collapsed;
            return;
        }

        string name = Path.GetFileName(path);
        PreviewName.Text = name;
        ToolTipService.SetToolTip(PreviewName, name);
        AutomationProperties.SetName(PreviewImage, $"Image preview for {name}");
        PreviewState.Text = "Loading preview…";
        PreviewCard.Visibility = Visibility.Visible;
        using var work = new CancellationTokenSource();
        previewWork = work;
        try
        {
            await Task.Run(() => LocalPaths.RequireOrdinaryPath(path), work.Token);
            StorageFile file = await StorageFile.GetFileFromPathAsync(path).AsTask(work.Token);
            using var stream = await file.OpenAsync(FileAccessMode.Read).AsTask(work.Token);
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream).AsTask(work.Token);
            const double maximumDimension = 1000;
            double scale = Math.Min(1.0, maximumDimension / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
            var transform = new BitmapTransform
            {
                ScaledWidth = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * scale)),
                ScaledHeight = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * scale)),
            };
            using SoftwareBitmap bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied, transform, ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.ColorManageToSRgb).AsTask(work.Token);
            var source = new SoftwareBitmapSource();
            await source.SetBitmapAsync(bitmap).AsTask(work.Token);
            if (!work.IsCancellationRequested)
            {
                PreviewImage.Source = source;
                PreviewSize.Text = $"{decoder.OrientedPixelWidth:N0} × {decoder.OrientedPixelHeight:N0}";
                PreviewState.Text = "";
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
        }
        catch (Exception error) when (IsFileError(error) || error is COMException or InvalidOperationException)
        {
            if (!work.IsCancellationRequested)
            {
                PreviewState.Text = "Preview unavailable";
            }
        }
        finally
        {
            if (previewWork == work)
            {
                previewWork = null;
            }
        }
    }
}
