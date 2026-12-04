using System.Runtime.InteropServices;

namespace Seiton.Services;

/// <summary>
/// コピー・移動・名前の変更を Windows のシェル（IFileOperation）で行う。
/// 標準の進捗ダイアログ・競合時の確認・エクスプローラーの「元に戻す」がそのまま使える。
/// UI を止めないよう、操作ごとに専用の STA スレッドで実行する。
/// </summary>
internal static class FileOperations
{
    public static async Task CopyAsync(IntPtr owner, IReadOnlyList<string> sources, string destination)
    {
        // 同じフォルダーへのコピーは「- コピー」を付けた名前で複製する（エクスプローラーと同じ）
        var sameFolder = sources.All(s => SameFolder(Path.GetDirectoryName(s), destination));
        var log = new OperationLog();
        try
        {
            await RunAsync(owner, sameFolder ? FOF_RENAMEONCOLLISION : 0, op =>
            {
                using var dest = ShellItem.Create(destination);
                foreach (var source in sources)
                {
                    using var item = ShellItem.Create(source);
                    op.CopyItem(item.Value, dest.Value, null, IntPtr.Zero);
                }
            }, log);
        }
        finally
        {
            // 途中でキャンセルされても、できた分は元に戻せるようにする
            var created = log.Copied.Select(c => c.New).ToList();
            if (created.Count > 0)
            {
                Push($"{created.Count:N0} 個の項目のコピー", o => DeleteToRecycleBinAsync(o, created));
            }
        }
    }

    public static async Task MoveAsync(IntPtr owner, IReadOnlyList<string> sources, string destination)
    {
        var targets = sources.Where(s => !SameFolder(Path.GetDirectoryName(s), destination)).ToList();
        if (targets.Count == 0) return;

        var log = new OperationLog();
        try
        {
            await RunAsync(owner, 0, op =>
            {
                using var dest = ShellItem.Create(destination);
                foreach (var source in targets)
                {
                    using var item = ShellItem.Create(source);
                    op.MoveItem(item.Value, dest.Value, null, IntPtr.Zero);
                }
            }, log);
        }
        finally
        {
            var moved = log.Moved.ToList();
            if (moved.Count > 0)
            {
                Push($"{moved.Count:N0} 個の項目の移動", o => MoveBackAsync(o, moved));
            }
        }
    }

    /// <summary>
    /// 項目ごとに別のフォルダーへ移す（日付の振り分けなど）。行き先のフォルダーは無ければ作る。
    /// 1 回の操作として記録し、Ctrl+Z で全部まとめて元に戻す（この操作で作ったフォルダーも、空なら消す）。戻り値は移せた数。
    /// </summary>
    public static async Task<int> MoveToFoldersAsync(IntPtr owner, IReadOnlyList<(string Source, string Folder)> plan, string label)
    {
        var targets = plan.Where(p => !SameFolder(Path.GetDirectoryName(p.Source), p.Folder)).ToList();
        if (targets.Count == 0) return 0;

        var createdFolders = new List<string>();
        foreach (var folder in targets.Select(t => t.Folder).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // 親から順に、無かったフォルダーだけを「作った」と記録する
            var missing = new Stack<string>();
            for (var dir = folder; !string.IsNullOrEmpty(dir) && !Directory.Exists(dir); dir = Path.GetDirectoryName(dir)) missing.Push(dir);
            if (missing.Count == 0) continue;
            Directory.CreateDirectory(folder);
            createdFolders.AddRange(missing);
        }

        var log = new OperationLog();
        try
        {
            await RunAsync(owner, 0, op =>
            {
                foreach (var (source, folder) in targets)
                {
                    using var item = ShellItem.Create(source);
                    using var dest = ShellItem.Create(folder);
                    op.MoveItem(item.Value, dest.Value, null, IntPtr.Zero);
                }
            }, log);
        }
        finally
        {
            var moved = log.Moved.ToList();
            if (moved.Count > 0)
            {
                Push(label, async o =>
                {
                    await MoveBackAsync(o, moved);
                    // 深い方から、空になったものだけ消す
                    foreach (var dir in createdFolders.OrderByDescending(d => d.Length))
                    {
                        try
                        {
                            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            // 使われていれば残す
                        }
                    }
                });
            }
            else
            {
                // 何も移せなかったなら、作ったフォルダーを片付ける
                foreach (var dir in createdFolders.OrderByDescending(d => d.Length))
                {
                    try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        return log.Moved.Count;
    }

    /// <summary>
    /// 複数の項目の名前をまとめて変える（同じフォルダーの中で）。1 回の操作として記録し、Ctrl+Z で全部戻す。
    /// 戻り値は変えられた数。途中で失敗・中止しても、変えられた分は戻せる。
    /// </summary>
    public static async Task<int> RenameManyAsync(IntPtr owner, IReadOnlyList<(string Path, string NewName)> plan, string label)
    {
        try
        {
            await RunAsync(owner, 0, op =>
            {
                foreach (var (path, newName) in plan)
                {
                    using var item = ShellItem.Create(path);
                    op.RenameItem(item.Value, newName, IntPtr.Zero);
                }
            }, null);
        }
        finally
        {
            // 実際に変わったものだけを、元に戻す対象にする
            var done = plan
                .Select(p => (Old: p.Path, New: Path.Combine(Path.GetDirectoryName(p.Path)!, p.NewName)))
                .Where(p => !string.Equals(p.Old, p.New, StringComparison.Ordinal) && Path.Exists(p.New) &&
                            (!Path.Exists(p.Old) || string.Equals(p.Old, p.New, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (done.Count > 0)
            {
                Push(label, o => RunAsync(o, 0, op =>
                {
                    foreach (var (oldPath, newPath) in done)
                    {
                        if (!Path.Exists(newPath)) continue;
                        using var item = ShellItem.Create(newPath);
                        op.RenameItem(item.Value, Path.GetFileName(oldPath), IntPtr.Zero);
                    }
                }, null));
            }
            s_lastRenameCount = done.Count;
        }
        return s_lastRenameCount;
    }

    private static int s_lastRenameCount;

    public static async Task RenameAsync(IntPtr owner, string path, string newName)
    {
        await RunAsync(owner, 0, op =>
        {
            using var item = ShellItem.Create(path);
            op.RenameItem(item.Value, newName, IntPtr.Zero);
        }, null);

        var renamed = Path.Combine(Path.GetDirectoryName(path)!, newName);
        var oldName = Path.GetFileName(path);
        Push("名前の変更", o => RunAsync(o, 0, op =>
        {
            using var item = ShellItem.Create(renamed);
            op.RenameItem(item.Value, oldName, IntPtr.Zero);
        }, null));
    }

    /// <summary>ごみ箱へ送る。ごみ箱に入った項目を記録し、元に戻せるようにする（確認ダイアログはシェルの設定に従う）。</summary>
    public static async Task DeleteAsync(IntPtr owner, IReadOnlyList<string> paths)
    {
        var log = new OperationLog();
        try
        {
            await RunAsync(owner, 0, op =>
            {
                foreach (var path in paths)
                {
                    using var item = ShellItem.Create(path);
                    op.DeleteItem(item.Value, IntPtr.Zero);
                }
            }, log);
        }
        finally
        {
            var deleted = log.Deleted.ToList();
            if (deleted.Count > 0)
            {
                Push($"{deleted.Count:N0} 個の項目の削除", o => MoveBackAsync(o, deleted)); // ごみ箱の項目を元の場所と名前へ戻す
            }
        }
    }

    /// <summary>アプリ側で作ったフォルダー・ファイルを、元に戻せる（ごみ箱へ送る）ように記録する。</summary>
    public static void RecordCreated(string path, string label) =>
        Push(label, o => DeleteToRecycleBinAsync(o, new[] { path }));

    // ---- 元に戻す（このアプリで行ったコピー・移動・名前変更・フォルダー作成） ----
    // シェル（エクスプローラー）の取り消し記録は外から呼べないため、自前の履歴を持つ。

    private sealed record UndoEntry(string Label, Func<IntPtr, Task> Undo);

    private static readonly Stack<UndoEntry> s_undo = new();

    private static void Push(string label, Func<IntPtr, Task> undo) => s_undo.Push(new UndoEntry(label, undo));

    /// <summary>直前の操作を 1 件元に戻す。戻せる操作が無ければ null、あれば操作の名前を返す。UI スレッドから呼ぶこと。</summary>
    public static async Task<string?> UndoAsync(IntPtr owner)
    {
        if (s_undo.Count == 0) return null;
        var entry = s_undo.Pop();
        await entry.Undo(owner);
        return entry.Label;
    }

    private static Task DeleteToRecycleBinAsync(IntPtr owner, IReadOnlyList<string> paths) =>
        RunAsync(owner, 0, op =>
        {
            foreach (var path in paths)
            {
                if (!Path.Exists(path)) continue; // すでに無いものは飛ばす
                using var item = ShellItem.Create(path);
                op.DeleteItem(item.Value, IntPtr.Zero);
            }
        }, null);

    private static Task MoveBackAsync(IntPtr owner, IReadOnlyList<(string Old, string New)> moved) =>
        RunAsync(owner, 0, op =>
        {
            foreach (var (oldPath, newPath) in moved)
            {
                using var item = ShellItem.Create(newPath);
                using var dest = ShellItem.Create(Path.GetDirectoryName(oldPath)!);
                op.MoveItem(item.Value, dest.Value, Path.GetFileName(oldPath), IntPtr.Zero);
            }
        }, null);

    private static bool SameFolder(string? a, string? b) =>
        a is not null && b is not null &&
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>実際にできたパス（名前の衝突で変わった名前も含む）を IFileOperation の通知から集める。</summary>
    private sealed class OperationLog
    {
        public List<(string Old, string New)> Copied { get; } = new();
        public List<(string Old, string New)> Moved { get; } = new();
        /// <summary>削除：Old は元のパス、New はごみ箱の中のパス（完全に消えた場合は記録しない）。</summary>
        public List<(string Old, string New)> Deleted { get; } = new();
    }

    private static string? PathOf(IShellItem? item)
    {
        if (item is null) return null;
        if (item.GetDisplayName(SIGDN_FILESYSPATH, out var p) != 0 || p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUni(p); }
        finally { Marshal.FreeCoTaskMem(p); }
    }

    [ComVisible(true)]
    private sealed class ProgressSink(OperationLog log) : IFileOperationProgressSink
    {
        public int StartOperations() => 0;
        public int FinishOperations(int hrResult) => 0;
        public int PreRenameItem(uint dwFlags, IShellItem psiItem, string? pszNewName) => 0;
        public int PostRenameItem(uint dwFlags, IShellItem psiItem, string pszNewName, int hrRename, IShellItem? psiNewlyCreated) => 0;
        public int PreMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName) => 0;
        public int PostMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName, int hrMove, IShellItem? psiNewlyCreated)
        {
            if (hrMove >= 0 && PathOf(psiItem) is { } old && PathOf(psiNewlyCreated) is { } created) log.Moved.Add((old, created));
            return 0;
        }
        public int PreCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName) => 0;
        public int PostCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, string? pszNewName, int hrCopy, IShellItem? psiNewlyCreated)
        {
            if (hrCopy >= 0 && PathOf(psiItem) is { } old && PathOf(psiNewlyCreated) is { } created) log.Copied.Add((old, created));
            return 0;
        }
        public int PreDeleteItem(uint dwFlags, IShellItem psiItem) => 0;
        public int PostDeleteItem(uint dwFlags, IShellItem psiItem, int hrDelete, IShellItem? psiNewlyCreated)
        {
            if (hrDelete >= 0 && PathOf(psiItem) is { } old && PathOf(psiNewlyCreated) is { } recycled) log.Deleted.Add((old, recycled));
            return 0;
        }
        public int PreNewItem(uint dwFlags, IShellItem psiDestinationFolder, string? pszNewName) => 0;
        public int PostNewItem(uint dwFlags, IShellItem psiDestinationFolder, string? pszNewName, string? pszTemplateName, uint dwFileAttributes, int hrNew, IShellItem? psiNewItem) => 0;
        public int UpdateProgress(uint iWorkTotal, uint iWorkSoFar) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }

    private static Task RunAsync(IntPtr owner, uint extraFlags, Action<IFileOperation> configure, OperationLog? log)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            IFileOperation? op = null;
            try
            {
                op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_FileOperation)!)!;
                op.SetOwnerWindow(owner);
                if (log is not null) op.Advise(new ProgressSink(log), out _);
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
    private const uint SIGDN_FILESYSPATH = 0x80058000;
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
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent(out IShellItem ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int hrResult);
        [PreserveSig] int PreRenameItem(uint dwFlags, IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName);
        [PreserveSig] int PostRenameItem(uint dwFlags, IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, int hrRename, IShellItem? psiNewlyCreated);
        [PreserveSig] int PreMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName);
        [PreserveSig] int PostMoveItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, int hrMove, IShellItem? psiNewlyCreated);
        [PreserveSig] int PreCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName);
        [PreserveSig] int PostCopyItem(uint dwFlags, IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, int hrCopy, IShellItem? psiNewlyCreated);
        [PreserveSig] int PreDeleteItem(uint dwFlags, IShellItem psiItem);
        [PreserveSig] int PostDeleteItem(uint dwFlags, IShellItem psiItem, int hrDelete, IShellItem? psiNewlyCreated);
        [PreserveSig] int PreNewItem(uint dwFlags, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName);
        [PreserveSig] int PostNewItem(uint dwFlags, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string? pszNewName, [MarshalAs(UnmanagedType.LPWStr)] string? pszTemplateName, uint dwFileAttributes, int hrNew, IShellItem? psiNewItem);
        [PreserveSig] int UpdateProgress(uint iWorkTotal, uint iWorkSoFar);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        [PreserveSig] int Advise([MarshalAs(UnmanagedType.Interface)] IFileOperationProgressSink pfops, out uint pdwCookie);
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
