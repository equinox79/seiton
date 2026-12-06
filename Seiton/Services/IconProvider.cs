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

    // シェルが白紙の汎用アイコンを返したキー（拡張子単位）と、比べる元のピクセル（登録の無い拡張子のファイルのアイコン）
    private static readonly HashSet<string> GenericKeys = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Task<byte[]?>> References = new();
    private static string? _probePath;

    /// <summary>どの種類にも登録されていない拡張子の空ファイル（汎用アイコンの見本を取るため）。</summary>
    private static string ProbePath()
    {
        if (_probePath is not null) return _probePath;
        var directory = Path.Combine(Path.GetTempPath(), "seiton-probe");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "probe.seitonprobe");
        if (!File.Exists(path)) File.WriteAllBytes(path, [0]);
        return _probePath = path;
    }

    private static Task<byte[]?> ReferenceAsync(int pixelSize, bool thumbnail)
    {
        var key = $"{(thumbnail ? "t" : "i")}{pixelSize}";
        if (!References.TryGetValue(key, out var task))
        {
            task = LoadReferenceAsync(pixelSize, thumbnail);
            References[key] = task;
        }
        return task;
    }

    private static async Task<byte[]?> LoadReferenceAsync(int pixelSize, bool thumbnail)
    {
        try
        {
            var pixels = thumbnail
                ? await ShellIconWorker.Instance.GetThumbnailAsync(ProbePath(), pixelSize, CancellationToken.None)
                : await ShellIconWorker.Instance.GetAsync(ProbePath(), pixelSize);
            return pixels?.Pixels;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task<bool> IsGenericAsync(IconPixels pixels, int pixelSize, bool thumbnail)
    {
        var reference = await ReferenceAsync(pixelSize, thumbnail);
        return reference is not null && pixels.Pixels.AsSpan().SequenceEqual(reference);
    }

    /// <summary>このアイコン（拡張子単位のキャッシュ）が、白紙の汎用アイコンだったか。取得後に呼ぶ。</summary>
    public static bool IsGenericIcon(FileItem item, int pixelSize) => GenericKeys.Contains($"{KeyFor(item)}@{pixelSize}");

    public static Task<ImageSource?> GetAsync(FileItem item, int pixelSize)
    {
        var key = $"{KeyFor(item)}@{pixelSize}";
        if (!Cache.TryGetValue(key, out var task))
        {
            task = LoadAsync(item.FullPath, pixelSize, key);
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
    public static async Task<ImageSource?> GetThumbnailAsync(string path, int pixelSize, CancellationToken token) =>
        (await GetThumbnailWithGenericAsync(path, pixelSize, token)).Image;

    /// <summary>サムネイルと、それがシェルの白紙の汎用アイコンそのものだったか。</summary>
    public static async Task<(ImageSource? Image, bool Generic)> GetThumbnailWithGenericAsync(string path, int pixelSize, CancellationToken token)
    {
        var pixels = await ShellIconWorker.Instance.GetThumbnailAsync(path, pixelSize, token);
        if (pixels is null) return (null, false);
        var generic = await IsGenericAsync(pixels, pixelSize, thumbnail: true);
        return (await ToBitmapAsync(pixels), generic);
    }

    private static async Task<ImageSource?> LoadAsync(string path, int pixelSize, string key)
    {
        var pixels = await ShellIconWorker.Instance.GetAsync(path, pixelSize);
        if (pixels is null) return null;
        if (await IsGenericAsync(pixels, pixelSize, thumbnail: false)) GenericKeys.Add(key);
        return await ToBitmapAsync(pixels);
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
