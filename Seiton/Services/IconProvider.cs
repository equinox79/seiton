using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Seiton.Models;

namespace Seiton.Services;

/// <summary>UI スレッド側のアイコンキャッシュ。必ず UI スレッドから呼ぶ。</summary>
internal static class IconProvider
{
    /// <summary>ファイルごとに固有のアイコンを持つ拡張子（それ以外は拡張子単位で共有）。</summary>
    private static readonly HashSet<string> PerFileExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".lnk", ".ico", ".url", ".cur", ".ani", ".msc", ".appref-ms", ".scr", ".cpl",
    };

    private static readonly Dictionary<string, Task<ImageSource?>> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static Task<ImageSource?> GetAsync(FileItem item, int pixelSize)
    {
        var key = $"{KeyFor(item)}@{pixelSize}";
        if (!Cache.TryGetValue(key, out var task))
        {
            task = LoadAsync(item.FullPath, pixelSize);
            Cache[key] = task;
        }
        return task;
    }

    private static string KeyFor(FileItem item)
    {
        // フォルダー・ドライブは desktop.ini 等で個別のアイコンを持ち得るのでパス単位
        if (item.Kind != FileItemKind.File) return item.FullPath;

        var ext = Path.GetExtension(item.FullPath);
        return ext.Length == 0 || PerFileExtensions.Contains(ext) ? item.FullPath : "*" + ext;
    }

    /// <summary>
    /// サムネイルを取得する。画像ごとに違うのでキャッシュはせず、項目（FileItem）側に持たせる。
    /// </summary>
    public static async Task<ImageSource?> GetThumbnailAsync(string path, int pixelSize, CancellationToken token)
    {
        var pixels = await ShellIconWorker.Instance.GetThumbnailAsync(path, pixelSize, token);
        return pixels is null ? null : await ToBitmapAsync(pixels);
    }

    private static async Task<ImageSource?> LoadAsync(string path, int pixelSize)
    {
        var pixels = await ShellIconWorker.Instance.GetAsync(path, pixelSize);
        return pixels is null ? null : await ToBitmapAsync(pixels);
    }

    private static async Task<ImageSource> ToBitmapAsync(IconPixels pixels)
    {
        // ここは UI スレッド（DispatcherQueueSynchronizationContext）に戻ってきている
        var bitmap = new WriteableBitmap(pixels.Width, pixels.Height);
        using (var stream = bitmap.PixelBuffer.AsStream())
        {
            await stream.WriteAsync(pixels.Pixels);
        }
        bitmap.Invalidate();
        return bitmap;
    }
}
