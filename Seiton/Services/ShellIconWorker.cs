using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Seiton.Services;

/// <summary>BGRA（乗算済みアルファ）のピクセルデータ。</summary>
internal sealed record IconPixels(int Width, int Height, byte[] Pixels);

/// <summary>
/// シェル（IShellItemImageFactory）からアイコンを取り出す専用 STA スレッド。
/// シェル拡張のアイコンハンドラーには STA を前提とするものがあるため、スレッドプールでは呼ばない。
/// </summary>
internal sealed class ShellIconWorker
{
    public static ShellIconWorker Instance { get; } = new();

    private readonly BlockingCollection<Request> _queue = new();

    private sealed record Request(string Path, int Size, bool Thumbnail, CancellationToken Token, TaskCompletionSource<IconPixels?> Tcs);

    private ShellIconWorker()
    {
        var thread = new Thread(Run) { IsBackground = true, Name = "ShellIconWorker" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>アイコンを取得する。</summary>
    public Task<IconPixels?> GetAsync(string path, int size) => Enqueue(path, size, thumbnail: false, CancellationToken.None);

    /// <summary>サムネイル（無い種類は大きいアイコン）を取得する。別のフォルダーへ移動したら token でキャンセルする。</summary>
    public Task<IconPixels?> GetThumbnailAsync(string path, int size, CancellationToken token) =>
        Enqueue(path, size, thumbnail: true, token);

    private Task<IconPixels?> Enqueue(string path, int size, bool thumbnail, CancellationToken token)
    {
        var tcs = new TaskCompletionSource<IconPixels?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Add(new Request(path, size, thumbnail, token, tcs));
        return tcs.Task;
    }

    private void Run()
    {
        foreach (var request in _queue.GetConsumingEnumerable())
        {
            if (request.Token.IsCancellationRequested)
            {
                request.Tcs.TrySetCanceled(request.Token);
                continue;
            }
            try
            {
                request.Tcs.SetResult(Extract(request.Path, request.Size,
                    request.Thumbnail ? SIIGBF.RESIZETOFIT : SIIGBF.ICONONLY));
            }
            catch
            {
                request.Tcs.SetResult(null);
            }
        }
    }

    private static IconPixels? Extract(string path, int size, SIIGBF flags)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var factory) != 0 || factory is null)
        {
            return null;
        }

        try
        {
            if (factory.GetImage(new SIZE(size, size), flags, out var hBitmap) != 0 || hBitmap == IntPtr.Zero)
            {
                return null;
            }
            try
            {
                return ReadBitmap(hBitmap);
            }
            finally
            {
                DeleteObject(hBitmap);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(factory);
        }
    }

    private static IconPixels? ReadBitmap(IntPtr hBitmap)
    {
        if (GetObject(hBitmap, Marshal.SizeOf<BITMAP>(), out var bm) == 0) return null;

        var width = bm.bmWidth;
        var height = Math.Abs(bm.bmHeight);
        var info = new BITMAPINFO
        {
            biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height, // トップダウンで受け取る
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0, // BI_RGB
        };

        var pixels = new byte[width * height * 4];
        var hdc = GetDC(IntPtr.Zero);
        try
        {
            if (GetDIBits(hdc, hBitmap, 0, (uint)height, pixels, ref info, 0) == 0) return null;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, hdc);
        }

        // アルファを持たない古い形式のアイコンは全ピクセルの A が 0 になるので不透明にする
        var hasAlpha = false;
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 0)
            {
                hasAlpha = true;
                break;
            }
        }
        if (!hasAlpha)
        {
            for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        }
        else
        {
            // シェルが返す画素は乗算されていない（ストレート）アルファ。WriteableBitmap は乗算済みを求めるので、そのままだと半透明の縁が明るく浮いて淡く見える
            for (var i = 0; i < pixels.Length; i += 4)
            {
                var a = pixels[i + 3];
                if (a == 255) continue;
                pixels[i] = (byte)(pixels[i] * a / 255);
                pixels[i + 1] = (byte)(pixels[i + 1] * a / 255);
                pixels[i + 2] = (byte)(pixels[i + 2] * a / 255);
            }
        }

        return new IconPixels(width, height, pixels);
    }

    // ---- Interop ----

    [Flags]
    private enum SIIGBF
    {
        RESIZETOFIT = 0x0,
        BIGGERSIZEOK = 0x1,
        MEMORYONLY = 0x2,
        ICONONLY = 0x4,
        THUMBNAILONLY = 0x8,
        INCACHEONLY = 0x10,
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct SIZE(int cx, int cy)
    {
        public readonly int cx = cx;
        public readonly int cy = cy;
    }

    [ComImport]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(SIZE size, SIIGBF flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    /// <summary>BITMAPINFOHEADER の後ろにカラーテーブル分の余白を持たせたもの。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public int biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
        public uint color0;
        public uint color1;
        public uint color2;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath, IntPtr pbc, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? ppv);

    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")]
    private static extern int GetObject(IntPtr h, int c, out BITMAP pv);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint cLines, byte[] lpvBits, ref BITMAPINFO lpbmi, uint usage);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
}
