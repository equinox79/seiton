using System.Runtime.InteropServices;

namespace Seiton.Services;

/// <summary>
/// エクスプローラーと同じシェルの右クリックメニュー（IContextMenu）を表示する。
/// シェル拡張（7-Zip、送る、プログラムから開く など）もそのまま出る。UI スレッド（STA）から呼ぶこと。
/// </summary>
internal static class ShellContextMenu
{
    /// <summary>「PC」フォルダーの解析名。</summary>
    public const string ComputerFolder = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";

    private const uint IdCmdFirst = 1;
    private const uint IdCmdLast = 0x7FFF;

    // 表示中のメニュー（サブメニューの描画メッセージを転送する先）
    private static IContextMenu2? s_menu2;
    private static IContextMenu3? s_menu3;
    private static readonly SubclassProc s_subclassProc = WindowSubclassProc; // GC されないよう保持

    /// <summary>選択項目のメニューを表示する。</summary>
    /// <param name="interceptVerb">動詞（"open" 等）を受け取り、アプリ側で処理したら true を返す。</param>
    public static void ShowForItems(IntPtr hwnd, IReadOnlyList<string> paths, int screenX, int screenY, bool extended,
        Func<string, bool> interceptVerb)
    {
        var pcm = CreateItemsMenu(paths);
        if (pcm == IntPtr.Zero) return;

        // CANRENAME：「名前の変更」を出す（実行はアプリ側の一覧内編集で受け持つ）
        var flags = CMF.EXPLORE | CMF.CANRENAME | (extended ? CMF.EXTENDEDVERBS : 0);
        ShowMenu(hwnd, pcm, flags, screenX, screenY, null, interceptVerb);
    }

    /// <summary>
    /// メニューを出さずに動詞を直接実行する（"copy" "cut" "delete" "properties" など）。
    /// エクスプローラーと同じ処理になる（クリップボード形式、ごみ箱、確認ダイアログ等）。
    /// </summary>
    public static bool InvokeVerb(IntPtr hwnd, IReadOnlyList<string> paths, string verb)
    {
        return InvokeVerbOn(hwnd, CreateItemsMenu(paths), verb);
    }

    private static bool InvokeVerbOn(IntPtr hwnd, IntPtr pcm, string verb)
    {
        if (pcm == IntPtr.Zero) return false;

        var menu = (IContextMenu)Marshal.GetObjectForIUnknown(pcm);
        Marshal.Release(pcm);
        var hMenu = CreatePopupMenu();
        var verbAnsi = Marshal.StringToHGlobalAnsi(verb);
        var verbUni = Marshal.StringToHGlobalUni(verb);
        try
        {
            // 一部のハンドラーは QueryContextMenu を呼ばないと動詞を受け付けない
            menu.QueryContextMenu(hMenu, 0, IdCmdFirst, IdCmdLast, CMF.NORMAL);

            var mask = CMIC_MASK_UNICODE;
            if ((GetKeyState(VK_SHIFT) & 0x8000) != 0) mask |= CMIC_MASK_SHIFT_DOWN; // Shift+Delete = 完全に削除
            var info = new CMINVOKECOMMANDINFOEX
            {
                cbSize = (uint)Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(),
                fMask = mask,
                hwnd = hwnd,
                lpVerb = verbAnsi,
                lpVerbW = verbUni,
                nShow = SW_SHOWNORMAL,
            };
            return menu.InvokeCommand(ref info) == 0;
        }
        finally
        {
            Marshal.FreeHGlobal(verbAnsi);
            Marshal.FreeHGlobal(verbUni);
            DestroyMenu(hMenu);
            Marshal.ReleaseComObject(menu);
        }
    }

    /// <summary>同じフォルダー内の項目群に対する IContextMenu（呼び出し側で Release する）。</summary>
    private static IntPtr CreateItemsMenu(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return IntPtr.Zero;

        var pidls = new IntPtr[paths.Count];
        try
        {
            for (var i = 0; i < paths.Count; i++)
            {
                if (SHParseDisplayName(paths[i], IntPtr.Zero, out pidls[i], 0, out _) != 0) return IntPtr.Zero;
            }
            if (SHCreateShellItemArrayFromIDLists((uint)pidls.Length, pidls, out var array) != 0) return IntPtr.Zero;

            try
            {
                var bhid = BHID_SFUIObject;
                var iid = typeof(IContextMenu).GUID;
                return array.BindToHandler(IntPtr.Zero, ref bhid, ref iid, out var pcm) == 0 ? pcm : IntPtr.Zero;
            }
            finally
            {
                Marshal.ReleaseComObject(array);
            }
        }
        finally
        {
            foreach (var pidl in pidls)
            {
                if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl);
            }
        }
    }

    /// <summary>フォルダーの空白部分のメニュー（新規作成・貼り付け・プロパティ等）を表示する。</summary>
    public static void ShowForBackground(IntPtr hwnd, string folder, int screenX, int screenY, bool extended)
    {
        var pcm = CreateBackgroundMenu(hwnd, folder);
        if (pcm == IntPtr.Zero) return;

        var flags = extended ? CMF.EXTENDEDVERBS : CMF.NORMAL;
        ShowMenu(hwnd, pcm, flags, screenX, screenY, folder.StartsWith("::", StringComparison.Ordinal) ? null : folder, _ => false);
    }

    /// <summary>フォルダーの空白部分の IContextMenu（呼び出し側で Release する）。失敗時は IntPtr.Zero。</summary>
    private static IntPtr CreateBackgroundMenu(IntPtr hwnd, string folder)
    {
        var iidItem = typeof(IShellItem).GUID;
        if (SHCreateItemFromParsingName(folder, IntPtr.Zero, ref iidItem, out var item) != 0 || item is null) return IntPtr.Zero;

        try
        {
            var bhid = BHID_SFObject;
            var iidFolder = typeof(IShellFolder).GUID;
            if (item.BindToHandler(IntPtr.Zero, ref bhid, ref iidFolder, out var pFolder) != 0) return IntPtr.Zero;

            var shellFolder = (IShellFolder)Marshal.GetObjectForIUnknown(pFolder);
            Marshal.Release(pFolder);
            try
            {
                var iidMenu = typeof(IContextMenu).GUID;
                return shellFolder.CreateViewObject(hwnd, ref iidMenu, out var pcm) == 0 ? pcm : IntPtr.Zero;
            }
            finally
            {
                Marshal.ReleaseComObject(shellFolder);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(item);
        }
    }

    private static void ShowMenu(IntPtr hwnd, IntPtr pcm, CMF flags, int x, int y, string? directory,
        Func<string, bool> interceptVerb)
    {
        var menu = (IContextMenu)Marshal.GetObjectForIUnknown(pcm);
        Marshal.Release(pcm);

        var hMenu = CreatePopupMenu();
        try
        {
            if (menu.QueryContextMenu(hMenu, 0, IdCmdFirst, IdCmdLast, flags) < 0) return;

            // 「送る」「プログラムから開く」などのサブメニューは、描画メッセージを転送しないと中身が出ない
            s_menu3 = menu as IContextMenu3;
            s_menu2 = s_menu3 is null ? menu as IContextMenu2 : null;
            SetWindowSubclass(hwnd, s_subclassProc, SubclassId, UIntPtr.Zero);

            uint command;
            try
            {
                command = TrackPopupMenuEx(hMenu, TPM_RETURNCMD | TPM_RIGHTBUTTON, x, y, hwnd, IntPtr.Zero);
            }
            finally
            {
                RemoveWindowSubclass(hwnd, s_subclassProc, SubclassId);
                s_menu2 = null;
                s_menu3 = null;
            }

            if (command < IdCmdFirst) return; // キャンセル

            var offset = command - IdCmdFirst;
            var verb = GetVerb(menu, offset);
            if (verb is not null && interceptVerb(verb)) return;

            Invoke(menu, hwnd, offset, x, y, directory);
        }
        finally
        {
            DestroyMenu(hMenu);
            Marshal.ReleaseComObject(menu);
        }
    }

    private static string? GetVerb(IContextMenu menu, uint offset)
    {
        const int cch = 260;
        var buffer = Marshal.AllocHGlobal(cch * 2);
        try
        {
            Marshal.WriteInt16(buffer, 0);
            if (menu.GetCommandString((UIntPtr)offset, GCS_VERBW, IntPtr.Zero, buffer, cch) != 0) return null;
            var verb = Marshal.PtrToStringUni(buffer);
            return string.IsNullOrEmpty(verb) ? null : verb;
        }
        catch
        {
            return null; // 動詞を返さない拡張もある
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void Invoke(IContextMenu menu, IntPtr hwnd, uint offset, int x, int y, string? directory)
    {
        var dirPtr = directory is null ? IntPtr.Zero : Marshal.StringToHGlobalUni(directory);
        var dirAnsi = directory is null ? IntPtr.Zero : Marshal.StringToHGlobalAnsi(directory);
        try
        {
            var mask = CMIC_MASK_UNICODE | CMIC_MASK_PTINVOKE;
            if ((GetKeyState(VK_SHIFT) & 0x8000) != 0) mask |= CMIC_MASK_SHIFT_DOWN;
            if ((GetKeyState(VK_CONTROL) & 0x8000) != 0) mask |= CMIC_MASK_CONTROL_DOWN;

            var info = new CMINVOKECOMMANDINFOEX
            {
                cbSize = (uint)Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(),
                fMask = mask,
                hwnd = hwnd,
                lpVerb = (IntPtr)offset,
                lpVerbW = (IntPtr)offset,
                lpDirectory = dirAnsi,
                lpDirectoryW = dirPtr,
                nShow = SW_SHOWNORMAL,
                ptInvoke = new POINT { X = x, Y = y },
            };
            menu.InvokeCommand(ref info);
        }
        catch (COMException)
        {
            // ユーザーが操作をキャンセルした等
        }
        finally
        {
            if (dirPtr != IntPtr.Zero) Marshal.FreeHGlobal(dirPtr);
            if (dirAnsi != IntPtr.Zero) Marshal.FreeHGlobal(dirAnsi);
        }
    }

    private static IntPtr WindowSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr refData)
    {
        switch (msg)
        {
            case WM_INITMENUPOPUP:
            case WM_DRAWITEM:
            case WM_MEASUREITEM:
            case WM_MENUCHAR:
                try
                {
                    if (s_menu3 is not null)
                    {
                        if (s_menu3.HandleMenuMsg2(msg, wParam, lParam, out var result) == 0)
                        {
                            return msg == WM_MENUCHAR ? result : (msg == WM_INITMENUPOPUP ? IntPtr.Zero : (IntPtr)1);
                        }
                    }
                    else if (s_menu2 is not null && msg != WM_MENUCHAR)
                    {
                        if (s_menu2.HandleMenuMsg(msg, wParam, lParam) == 0)
                        {
                            return msg == WM_INITMENUPOPUP ? IntPtr.Zero : (IntPtr)1;
                        }
                    }
                }
                catch
                {
                    // 行儀の悪いシェル拡張でアプリごと落ちないようにする
                }
                break;
        }
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    // ---- Interop ----

    private static readonly UIntPtr SubclassId = (UIntPtr)0x5E170;
    private static readonly Guid BHID_SFUIObject = new("3981e225-f559-11d3-8e3a-00c04f6837d5");
    private static readonly Guid BHID_SFObject = new("3981e224-f559-11d3-8e3a-00c04f6837d5");

    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint GCS_VERBW = 0x4;
    private const uint CMIC_MASK_UNICODE = 0x00004000;
    private const uint CMIC_MASK_PTINVOKE = 0x20000000;
    private const uint CMIC_MASK_SHIFT_DOWN = 0x10000000;
    private const uint CMIC_MASK_CONTROL_DOWN = 0x40000000;
    private const int SW_SHOWNORMAL = 1;
    private const int VK_SHIFT = 0x10;
    private const int VK_CONTROL = 0x11;
    private const uint WM_INITMENUPOPUP = 0x0117;
    private const uint WM_DRAWITEM = 0x002B;
    private const uint WM_MEASUREITEM = 0x002C;
    private const uint WM_MENUCHAR = 0x0120;

    [Flags]
    private enum CMF : uint
    {
        NORMAL = 0x0,
        EXPLORE = 0x4,
        CANRENAME = 0x10,
        EXTENDEDVERBS = 0x100,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CMINVOKECOMMANDINFOEX
    {
        public uint cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public IntPtr lpVerb;
        public IntPtr lpParameters;
        public IntPtr lpDirectory;
        public int nShow;
        public uint dwHotKey;
        public IntPtr hIcon;
        public IntPtr lpTitle;
        public IntPtr lpVerbW;
        public IntPtr lpParametersW;
        public IntPtr lpDirectoryW;
        public IntPtr lpTitleW;
        public POINT ptInvoke;
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig]
        int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
    }

    [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        [PreserveSig]
        int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
    }

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFolder
    {
        [PreserveSig] int ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr pchEaten, out IntPtr ppidl, IntPtr pdwAttributes);
        [PreserveSig] int EnumObjects(IntPtr hwnd, uint grfFlags, out IntPtr ppenumIDList);
        [PreserveSig] int BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
        [PreserveSig] int CreateViewObject(IntPtr hwndOwner, ref Guid riid, out IntPtr ppv);
    }

    [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, CMF uFlags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
    }

    [ComImport, Guid("000214f4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, CMF uFlags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
        [PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
    }

    [ComImport, Guid("bcfce0a0-ec17-11d0-8d10-00a0c90f2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, CMF uFlags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
        [PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
        [PreserveSig] int HandleMenuMsg2(uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr plResult);
    }

    private delegate IntPtr SubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, UIntPtr dwRefData);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string pszName, IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);

    [DllImport("shell32.dll")]
    private static extern int SHCreateShellItemArrayFromIDLists(uint cidl, IntPtr[] rgpidl, out IShellItemArray ppsiItemArray);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? ppv);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr hmenu, uint fuFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, UIntPtr uIdSubclass, UIntPtr dwRefData);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, UIntPtr uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);
}
