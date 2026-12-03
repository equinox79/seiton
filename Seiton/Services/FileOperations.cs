using System.Runtime.InteropServices;

namespace Seiton.Services;

/// <summary>
/// コピー・移動・名前の変更を Windows のシェル（IFileOperation）で行う。
/// 標準の進捗ダイアログ・競合時の確認・エクスプローラーの「元に戻す」がそのまま使える。
/// UI を止めないよう、操作ごとに専用の STA スレッドで実行する。
/// </summary>
internal static class FileOperations
{
    public static Task CopyAsync(IntPtr owner, IReadOnlyList<string> sources, string destination)
    {
        // 同じフォルダーへのコピーは「- コピー」を付けた名前で複製する（エクスプローラーと同じ）
        var sameFolder = sources.All(s => SameFolder(Path.GetDirectoryName(s), destination));
        return RunAsync(owner, sameFolder ? FOF_RENAMEONCOLLISION : 0, op =>
        {
            using var dest = ShellItem.Create(destination);
            foreach (var source in sources)
            {
                using var item = ShellItem.Create(source);
                op.CopyItem(item.Value, dest.Value, null, IntPtr.Zero);
            }
        });
    }

    public static Task MoveAsync(IntPtr owner, IReadOnlyList<string> sources, string destination)
    {
        var targets = sources.Where(s => !SameFolder(Path.GetDirectoryName(s), destination)).ToList();
        if (targets.Count == 0) return Task.CompletedTask;

        return RunAsync(owner, 0, op =>
        {
            using var dest = ShellItem.Create(destination);
            foreach (var source in targets)
            {
                using var item = ShellItem.Create(source);
                op.MoveItem(item.Value, dest.Value, null, IntPtr.Zero);
            }
        });
    }

    public static Task RenameAsync(IntPtr owner, string path, string newName) =>
        RunAsync(owner, 0, op =>
        {
            using var item = ShellItem.Create(path);
            op.RenameItem(item.Value, newName, IntPtr.Zero);
        });

    private static bool SameFolder(string? a, string? b) =>
        a is not null && b is not null &&
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    private static Task RunAsync(IntPtr owner, uint extraFlags, Action<IFileOperation> configure)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            IFileOperation? op = null;
            try
            {
                op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_FileOperation)!)!;
                op.SetOwnerWindow(owner);
                op.SetOperationFlags(FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR | FOFX_ADDUNDORECORD | extraFlags);
                configure(op);
                op.PerformOperations(); // キャンセル時はエラーが返るが、ユーザー操作なので無視する
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
            finally
            {
                if (op is not null) Marshal.ReleaseComObject(op);
            }
        })
        {
            IsBackground = true,
            Name = "FileOperation",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    // ---- クリップボード（エクスプローラー互換：CF_HDROP + Preferred DropEffect） ----

    /// <summary>クリップボードのファイル一覧と、切り取りかどうかを返す。ファイルが無ければ null。</summary>
    public static (List<string> Paths, bool IsCut)? ReadClipboardFiles(IntPtr owner)
    {
        if (!OpenClipboard(owner)) return null;
        try
        {
            var hDrop = GetClipboardData(CF_HDROP);
            if (hDrop == IntPtr.Zero) return null;

            var count = DragQueryFileW(hDrop, 0xFFFFFFFF, null, 0);
            var paths = new List<string>((int)count);
            for (uint i = 0; i < count; i++)
            {
                var length = DragQueryFileW(hDrop, i, null, 0);
                var buffer = new char[length + 1];
                DragQueryFileW(hDrop, i, buffer, (uint)buffer.Length);
                paths.Add(new string(buffer, 0, (int)length));
            }

            var isCut = false;
            var effectFormat = RegisterClipboardFormatW("Preferred DropEffect");
            var hEffect = GetClipboardData(effectFormat);
            if (hEffect != IntPtr.Zero)
            {
                var ptr = GlobalLock(hEffect);
                if (ptr != IntPtr.Zero)
                {
                    isCut = (Marshal.ReadInt32(ptr) & DROPEFFECT_MOVE) != 0;
                    GlobalUnlock(hEffect);
                }
            }
            return (paths, isCut);
        }
        finally
        {
            CloseClipboard();
        }
    }

    public static void ClearClipboard(IntPtr owner)
    {
        if (!OpenClipboard(owner)) return;
        EmptyClipboard();
        CloseClipboard();
    }

    // ---- Interop ----

    private static readonly Guid CLSID_FileOperation = new("3ad05575-8857-4850-9277-11b85bdb8e09");
    private const uint FOF_RENAMEONCOLLISION = 0x0008;
    private const uint FOF_ALLOWUNDO = 0x0040;
    private const uint FOF_NOCONFIRMMKDIR = 0x0200;
    private const uint FOFX_ADDUNDORECORD = 0x20000000;
    private const uint CF_HDROP = 15;
    private const int DROPEFFECT_MOVE = 2;

    private sealed class ShellItem : IDisposable
    {
        public IShellItem Value { get; }

        private ShellItem(IShellItem value) => Value = value;

        public static ShellItem Create(string path)
        {
            var iid = typeof(IShellItem).GUID;
            var hr = SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var item);
            if (hr != 0 || item is null) Marshal.ThrowExceptionForHR(hr);
            return new ShellItem(item!);
        }

        public void Dispose() => Marshal.ReleaseComObject(Value);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
    }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        [PreserveSig] int Advise(IntPtr pfops, out uint pdwCookie);
        [PreserveSig] int Unadvise(uint dwCookie);
        [PreserveSig] int SetOperationFlags(uint dwOperationFlags);
        [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string pszMessage);
        [PreserveSig] int SetProgressDialog(IntPtr popd);
        [PreserveSig] int SetProperties(IntPtr pproparray);
        [PreserveSig] int SetOwnerWindow(IntPtr hwndOwner);
        [PreserveSig] int ApplyPropertiesToItem(IShellItem psiItem);
        [PreserveSig] int ApplyPropertiesToItems(IntPtr punkItems);
        [PreserveSig] int RenameItem(IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IntPtr pfopsItem);
        [PreserveSig] int RenameItems(IntPtr pUnkItems, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        [PreserveSig] int MoveItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, IntPtr pfopsItem);
        [PreserveSig] int MoveItems(IntPtr punkItems, IShellItem psiDestinationFolder);
        [PreserveSig] int CopyItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszCopyName, IntPtr pfopsItem);
        [PreserveSig] int CopyItems(IntPtr punkItems, IShellItem psiDestinationFolder);
        [PreserveSig] int DeleteItem(IShellItem psiItem, IntPtr pfopsItem);
        [PreserveSig] int DeleteItems(IntPtr punkItems);
        [PreserveSig] int NewItem(IShellItem psiDestinationFolder, uint dwFileAttributes, [MarshalAs(UnmanagedType.LPWStr)] string pszName, [MarshalAs(UnmanagedType.LPWStr)] string? pszTemplateName, IntPtr pfopsItem);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool pfAnyOperationsAborted);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? ppv);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFileW(IntPtr hDrop, uint iFile, char[]? lpszFile, uint cch);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll")]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormatW(string lpszFormat);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(IntPtr hMem);
}
