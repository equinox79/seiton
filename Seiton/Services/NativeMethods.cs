using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Seiton.Services;

internal static class NativeMethods
{
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string x, string y);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFOW
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    private const uint SHGFI_TYPENAME = 0x000000400;
    private const uint SHGFI_USEFILEATTRIBUTES = 0x000000010;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x80;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfoW(string pszPath, uint dwFileAttributes, ref SHFILEINFOW psfi, uint cbFileInfo, uint uFlags);

    /// <summary>"file2.txt" &lt; "file10.txt" となる、エクスプローラーと同じ自然順比較。</summary>
    public static readonly IComparer<string> LogicalComparer =
        Comparer<string>.Create((a, b) => StrCmpLogicalW(a, b));

    private static readonly ConcurrentDictionary<string, string> TypeNameCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>拡張子からシェルの種類名（例: "テキスト ドキュメント"）を取得する。</summary>
    public static string GetTypeName(string extension)
    {
        return TypeNameCache.GetOrAdd(extension, ext =>
        {
            var info = new SHFILEINFOW();
            var name = string.IsNullOrEmpty(ext) ? "file" : "file" + ext;
            SHGetFileInfoW(name, FILE_ATTRIBUTE_NORMAL, ref info, (uint)Marshal.SizeOf<SHFILEINFOW>(),
                SHGFI_TYPENAME | SHGFI_USEFILEATTRIBUTES);
            if (!string.IsNullOrEmpty(info.szTypeName))
            {
                return info.szTypeName;
            }
            return string.IsNullOrEmpty(ext) ? "ファイル" : $"{ext.TrimStart('.').ToUpperInvariant()} ファイル";
        });
    }
}
