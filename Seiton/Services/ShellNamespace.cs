using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text.RegularExpressions;

namespace Seiton.Services;

/// <summary>
/// シェルの名前空間（スマホなどのポータブル デバイス、ネットワークの場所、「PC」直下の項目）を列挙する。
/// 通常のファイルパスを持たない場所は "::{GUID}\..." 形式の解析名で扱う。
/// 列挙は遅いことがあるので、呼び出しごとに専用の STA スレッドで実行する。
/// </summary>
internal static partial class ShellNamespace
{
    public const string ComputerFolder = ShellContextMenu.ComputerFolder;

    /// <summary>通常のファイルパスではなく、シェルの解析名でしか辿れない場所か。</summary>
    public static bool IsShellPath(string path) => path.StartsWith("::", StringComparison.Ordinal);

    [GeneratedRegex(@"^[A-Za-z]:\\?$")]
    private static partial Regex DriveRootPattern();

    public sealed record Entry(
        string Name,
        string ParsingName,
        string? FileSystemPath,
        bool IsFolder,
        DateTime? Modified,
        long? Size,
        string TypeName)
    {
        /// <summary>ファイルパスで辿れるならそれを、できなければ解析名を使う。</summary>
        public string Path => FileSystemPath ?? ParsingName;

        public bool IsDriveRoot => DriveRootPattern().IsMatch(ParsingName);
    }

    /// <summary>フォルダーの中身を列挙する。foldersOnly なら（ツリー用に）フォルダーだけ。</summary>
    public static Task<List<Entry>> EnumerateAsync(string parsingName, bool foldersOnly, CancellationToken token) =>
        RunSta(() => Enumerate(parsingName, foldersOnly, token));

    /// <summary>PC から parsingName までの経路（表示名と解析名）。PC 自身は含まない。</summary>
    public static Task<List<(string Name, string Path)>> GetAncestryAsync(string parsingName) =>
        RunSta(() => GetAncestry(parsingName));

    private static Task<T> RunSta<T>(Func<T> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                tcs.SetResult(work());
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        })
        { IsBackground = true, Name = "ShellNamespace" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    private static List<Entry> Enumerate(string parsingName, bool foldersOnly, CancellationToken token)
    {
        var result = new List<Entry>();
        var iid = typeof(IShellItem).GUID;
        if (SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out var folder) != 0 || folder is null)
        {
            throw new IOException("場所を開けません。");
        }

        try
        {
            var bhid = BHID_EnumItems;
            var iidEnum = typeof(IEnumShellItems).GUID;
            if (folder.BindToHandler(IntPtr.Zero, ref bhid, ref iidEnum, out var pEnum) != 0 || pEnum == IntPtr.Zero)
            {
                throw new IOException("この場所の中身を表示できません。");
            }

            var enumerator = (IEnumShellItems)Marshal.GetObjectForIUnknown(pEnum);
            Marshal.Release(pEnum);
            try
            {
                while (enumerator.Next(1, out var child, out var fetched) == 0 && fetched == 1 && child is not null)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var entry = ToEntry(child);
                        if (entry is not null && (!foldersOnly || entry.IsFolder)) result.Add(entry);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(child);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(folder);
        }
        return result;
    }

    private static Entry? ToEntry(IShellItem item)
    {
        var name = GetName(item, SIGDN_NORMALDISPLAY);
        var parsing = GetName(item, SIGDN_DESKTOPABSOLUTEPARSING);
        if (name is null || parsing is null) return null;

        item.GetAttributes(SFGAO_FOLDER | SFGAO_STREAM, out var attributes);
        // zip のように「フォルダーだがファイルでもある」ものは、ファイルとして扱う
        var isFolder = (attributes & SFGAO_FOLDER) != 0 && (attributes & SFGAO_STREAM) == 0;

        DateTime? modified = null;
        long? size = null;
        var type = "";
        if (item is IShellItem2 item2)
        {
            var dateKey = PKEY_DateModified;
            if (item2.GetFileTime(ref dateKey, out var ft) == 0)
            {
                var ticks = ((long)(uint)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;
                if (ticks > 0) modified = DateTime.FromFileTime(ticks);
            }
            if (!isFolder)
            {
                var sizeKey = PKEY_Size;
                if (item2.GetUInt64(ref sizeKey, out var bytes) == 0) size = (long)bytes;
            }
            var typeKey = PKEY_ItemTypeText;
            if (item2.GetString(ref typeKey, out var pType) == 0 && pType != IntPtr.Zero)
            {
                type = Marshal.PtrToStringUni(pType) ?? "";
                Marshal.FreeCoTaskMem(pType);
            }
        }

        var fileSystemPath = GetName(item, SIGDN_FILESYSPATH);
        if (isFolder && fileSystemPath is not null) fileSystemPath = ResolveNetworkShortcut(fileSystemPath);
        return new Entry(name, parsing, fileSystemPath, isFolder, modified, size, type);
    }

    /// <summary>
    /// 「ネットワークの場所」は実体が Network Shortcuts 内の小さなフォルダー（target.lnk と desktop.ini）で、
    /// エクスプローラーはその接続先を開く。同じ動きにするため target.lnk の接続先（\\サーバー\共有）に置き換える。
    /// </summary>
    private static string ResolveNetworkShortcut(string folderPath)
    {
        if (!folderPath.Contains(@"\Network Shortcuts\", StringComparison.OrdinalIgnoreCase)) return folderPath;
        try
        {
            var lnk = Path.Combine(folderPath, "target.lnk");
            if (!File.Exists(lnk)) return folderPath;

            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type is null) return folderPath;
            dynamic shell = Activator.CreateInstance(type)!;
            try
            {
                dynamic shortcut = shell.CreateShortcut(lnk);
                string target = shortcut.TargetPath;
                return string.IsNullOrWhiteSpace(target) ? folderPath : target;
            }
            finally
            {
                Marshal.ReleaseComObject(shell);
            }
        }
        catch (Exception ex) when (ex is IOException or COMException or UnauthorizedAccessException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return folderPath;
        }
    }

    private static string? GetName(IShellItem item, uint sigdn)
    {
        if (item.GetDisplayName(sigdn, out var p) != 0 || p == IntPtr.Zero) return null;
        try
        {
            return Marshal.PtrToStringUni(p);
        }
        finally
        {
            Marshal.FreeCoTaskMem(p);
        }
    }

    private static List<(string Name, string Path)> GetAncestry(string parsingName)
    {
        var chain = new List<(string, string)>();
        var iid = typeof(IShellItem).GUID;
        if (SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out var item) != 0 || item is null) return chain;

        while (item is not null)
        {
            var name = GetName(item, SIGDN_NORMALDISPLAY);
            var parsing = GetName(item, SIGDN_DESKTOPABSOLUTEPARSING);
            if (parsing is null || parsing.Equals(ComputerFolder, StringComparison.OrdinalIgnoreCase))
            {
                Marshal.ReleaseComObject(item);
                break;
            }
            chain.Add((name ?? parsing, parsing));

            IShellItem? parent = null;
            if (item.GetParent(out parent) != 0) parent = null;
            Marshal.ReleaseComObject(item);
            item = parent;
        }
        chain.Reverse();
        return chain;
    }

    // ---- Interop ----

    private const uint SIGDN_NORMALDISPLAY = 0x00000000;
    private const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;
    private const uint SIGDN_FILESYSPATH = 0x80058000;
    private const uint SFGAO_FOLDER = 0x20000000;
    private const uint SFGAO_STREAM = 0x00400000;

    private static readonly Guid BHID_EnumItems = new("94f60519-2850-4924-aa5a-d15e84868039");

    private static readonly PROPERTYKEY PKEY_DateModified = new(new Guid("B725F130-47EF-101A-A5F1-02608C9EEBAC"), 14);
    private static readonly PROPERTYKEY PKEY_Size = new(new Guid("B725F130-47EF-101A-A5F1-02608C9EEBAC"), 12);
    private static readonly PROPERTYKEY PKEY_ItemTypeText = new(new Guid("B725F130-47EF-101A-A5F1-02608C9EEBAC"), 4);

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY(Guid fmtid, uint pid)
    {
        public Guid fmtid = fmtid;
        public uint pid = pid;
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent([MarshalAs(UnmanagedType.Interface)] out IShellItem? ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare([MarshalAs(UnmanagedType.Interface)] IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem2
    {
        // IShellItem
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent([MarshalAs(UnmanagedType.Interface)] out IShellItem? ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare([MarshalAs(UnmanagedType.Interface)] IShellItem psi, uint hint, out int piOrder);

        // IShellItem2
        [PreserveSig] int GetPropertyStore(int flags, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetPropertyStoreWithCreateObject(int flags, IntPtr punkCreateObject, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetPropertyStoreForKeys(IntPtr rgKeys, uint cKeys, int flags, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetPropertyDescriptionList(ref PROPERTYKEY keyType, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int Update(IntPtr pbc);
        [PreserveSig] int GetProperty(ref PROPERTYKEY key, IntPtr ppropvar);
        [PreserveSig] int GetCLSID(ref PROPERTYKEY key, out Guid pclsid);
        [PreserveSig] int GetFileTime(ref PROPERTYKEY key, out FILETIME pft);
        [PreserveSig] int GetInt32(ref PROPERTYKEY key, out int pi);
        [PreserveSig] int GetString(ref PROPERTYKEY key, out IntPtr ppsz);
        [PreserveSig] int GetUInt32(ref PROPERTYKEY key, out uint pui);
        [PreserveSig] int GetUInt64(ref PROPERTYKEY key, out ulong pull);
        [PreserveSig] int GetBool(ref PROPERTYKEY key, out int pf);
    }

    [ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig] int Next(uint celt, [MarshalAs(UnmanagedType.Interface)] out IShellItem? rgelt, out uint pceltFetched);
        [PreserveSig] int Skip(uint celt);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone(out IntPtr ppenum);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? ppv);
}
