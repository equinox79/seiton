using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Seiton.Models;
using Seiton.Services;
using Windows.Foundation;
using Windows.System;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;

namespace Seiton.Views;

/// <summary>ナビゲーションペインのフォルダーツリー。</summary>
public sealed partial class FolderView
{
    private const double TreeIconSize = 16;

    private readonly ObservableCollection<NavNode> _navRoots = new();
    private NavNode? _computerNode;
    private bool _navTreeBuilt;
    private int _treeSyncVersion;
    private readonly Dictionary<NavNode, Task> _nodeLoads = new();

    private static bool SamePath(string a, string b) => string.Equals(
        Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    // ---- 左ペインの幅の変更 ----

    private const double NavMinWidth = 140, NavMaxWidth = 600;
    private bool _navDragging;
    private double _navStartX, _navStartWidth;

    private void NavSplitter_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        NavSplitter.CapturePointer(e.Pointer);
        _navDragging = true;
        _navStartX = e.GetCurrentPoint((UIElement)NavSplitter.Parent).Position.X;
        _navStartWidth = NavColumn.ActualWidth;
        e.Handled = true;
    }

    private void NavSplitter_PointerMoved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_navDragging) return;
        var x = e.GetCurrentPoint((UIElement)NavSplitter.Parent).Position.X;
        NavColumn.Width = new GridLength(Math.Clamp(_navStartWidth + x - _navStartX, NavMinWidth, NavMaxWidth));
    }

    private void NavSplitter_PointerReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        NavSplitter.ReleasePointerCapture(e.Pointer);
        if (!_navDragging) return;
        _navDragging = false;
        AppSettings.Current.NavPaneWidth = Math.Round(NavColumn.Width.Value);
        AppSettings.Current.Save();
    }

    private void NavSplitter_PointerCaptureLost(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) => _navDragging = false;

    private void FolderView_Loaded(object sender, RoutedEventArgs e)
    {
        // タブの切り替えでも Loaded が来るので 1 回だけ作る（アイコンの拡大率が分かってから）
        if (_navTreeBuilt) return;
        _navTreeBuilt = true;
        NavColumn.Width = new GridLength(Math.Clamp(AppSettings.Current.NavPaneWidth, NavMinWidth, NavMaxWidth));

        // 履歴（最近開いたフォルダーの一覧）、デスクトップ以降の順。「ホーム」は出さない（お気に入りを一番上に置く）
        _navRoots.Add(new NavNode { Name = "履歴", Path = HistoryPath, Kind = NavNodeKind.History, HasUnrealizedChildren = false });
        foreach (var (name, path) in FileSystemService.GetQuickAccessFolders().Skip(1))
        {
            var node = new NavNode { Name = name, Path = path, Kind = NavNodeKind.QuickAccess };
            _navRoots.Add(node);
            _ = CheckHasChildrenAsync(node);
        }
        _computerNode = new NavNode { Name = "PC", Path = ComputerPath, Kind = NavNodeKind.Computer };
        _navRoots.Add(_computerNode);
        RebuildFavoriteNodes();
        NavTree.ItemsSource = _navRoots;

        Favorites.Changed += OnFavoritesChanged;
        foreach (var node in _navRoots) LoadNodeIcon(node);
        _ = SyncTreeAsync(CurrentPath);
    }

    private void OnFavoritesChanged()
    {
        RebuildFavoriteNodes();
    }

    /// <summary>お気に入りの見出し・案内の仮のパス（実在しない。移動やドロップの先にはしない）。</summary>
    private const string FavoritesHeaderPath = "seiton:favorites";

    private static bool FavoritesCollapsed => Favorites.Collapsed;

    private static bool IsFavoriteSection(NavNode node) => node.Kind is NavNodeKind.FavoriteHeader or NavNodeKind.FavoriteHint or NavNodeKind.FavoriteEnd;

    /// <summary>
    /// お気に入りを、ツリーの一番上にまとめて並べ直す。見出し「お気に入り」は常に出し、
    /// 0 件のときは登録のしかたを案内する（フォルダーを見出しへドラッグ、星ボタン、Ctrl+D）。
    /// </summary>
    private void RebuildFavoriteNodes()
    {
        foreach (var old in _navRoots.Where(n => n.Kind == NavNodeKind.Favorite || IsFavoriteSection(n)).ToList()) _navRoots.Remove(old);

        var at = 0; // 一番上

        _navRoots.Insert(at++, new NavNode { Name = "お気に入り", Path = FavoritesHeaderPath, Kind = NavNodeKind.FavoriteHeader, HasUnrealizedChildren = false, Collapsed = FavoritesCollapsed });
        if (FavoritesCollapsed)
        {
            // 畳んでいる間は見出しだけ
        }
        else if (Favorites.Paths.Count == 0)
        {
            _navRoots.Insert(at++, new NavNode
            {
                Name = "フォルダーをドラッグ / Ctrl+D で登録", Path = FavoritesHeaderPath, Kind = NavNodeKind.FavoriteHint,
                HasUnrealizedChildren = false, IsHidden = true,
            });
        }
        foreach (var path in FavoritesCollapsed ? Enumerable.Empty<string>() : Favorites.Paths)
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            if (name.Length == 0) name = DriveDisplayName(path); // ドライブ（F:\）は「DevDrive (F:)」の形で出す
            var node = new NavNode { Name = name.Length > 0 ? name : path, Path = path, Kind = NavNodeKind.Favorite, HasUnrealizedChildren = false }; // お気に入りの下にはツリーを作らない（移動すると、下のふつうのツリーが該当箇所まで開く）
            _navRoots.Insert(at++, node);
            LoadNodeIcon(node);
        }
        // お気に入りと、その下の通常の場所（デスクトップ以降）の区切り線
        _navRoots.Insert(at, new NavNode { Name = "", Path = FavoritesHeaderPath, Kind = NavNodeKind.FavoriteEnd, HasUnrealizedChildren = false });
        // 表示中のフォルダーがお気に入りなら、ツリーの選択をそちらへ寄せる
        _ = SyncTreeAsync(CurrentPath);
    }

    private static string DriveDisplayName(string path)
    {
        try
        {
            var letter = Path.GetPathRoot(path)?.TrimEnd('\\') ?? "";
            if (letter.Length == 0) return "";
            var label = new DriveInfo(letter).VolumeLabel; // ネットワーク ドライブでは遅いことがある
            return label.Length > 0 ? $"{label} ({letter})" : letter;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private async Task CheckHasChildrenAsync(NavNode node)
    {
        var has = await Task.Run(() => FileSystemService.HasSubfolders(node.Path));
        if (!node.ChildrenLoaded) node.HasUnrealizedChildren = has;
    }

    // ---- 子の読み込み ----

    /// <summary>まだ読み込んでいなければ子を読み込む（読み込み中なら完了を待つ）。</summary>
    private Task EnsureChildrenAsync(NavNode node)
    {
        if (_nodeLoads.TryGetValue(node, out var running)) return running;
        return node.ChildrenLoaded ? Task.CompletedTask : LoadChildrenAsync(node);
    }

    private Task LoadChildrenAsync(NavNode node)
    {
        if (_nodeLoads.TryGetValue(node, out var running)) return running;
        var task = LoadChildrenCoreAsync(node);
        if (!task.IsCompleted) _nodeLoads[node] = task;
        return task;
    }

    private async Task LoadChildrenCoreAsync(NavNode node)
    {
        try
        {
            List<NavNode> fresh;
            if (node.Kind == NavNodeKind.Computer)
            {
                var drives = await Task.Run(FileSystemService.EnumerateDrives);
                fresh = drives.Select(d => new NavNode
                {
                    Name = d.Name,
                    Path = d.FullPath,
                    Kind = NavNodeKind.Drive,
                    // 切断されたネットワークドライブ等で待たされないよう、ドライブの中は展開するまで調べない
                }).ToList();

                // ドライブの後ろに、スマホ（ポータブル デバイス）やネットワークの場所など PC 直下のその他の項目を並べる
                fresh.AddRange(await LoadShellChildrenAsync(ShellNamespace.ComputerFolder, node, skipDrives: true));
            }
            else if (ShellNamespace.IsShellPath(node.Path))
            {
                fresh = await LoadShellChildrenAsync(node.Path, node, skipDrives: false);
            }
            else
            {
                List<FileSystemService.SubfolderInfo> subfolders;
                try
                {
                    var here = CurrentPath;
                    subfolders = await Task.Run(() => FileSystemService.EnumerateSubfolders(node.Path, CancellationToken.None, here));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    subfolders = new();
                }
                fresh = subfolders.Select(s => new NavNode
                {
                    Name = s.Name,
                    Path = s.Path,
                    Kind = NavNodeKind.Folder,
                    HasUnrealizedChildren = s.HasSubfolders,
                }).ToList();
            }

            ApplyNodeDiff(node, fresh);
            node.ChildrenLoaded = true;
            node.HasUnrealizedChildren = false; // 子はすべて揃った（0 件なら ▶ が消える）
        }
        finally
        {
            _nodeLoads.Remove(node);
        }
    }

    /// <summary>シェルの名前空間のフォルダーの子（フォルダーのみ）をノードにする。読めない場所は空にする。</summary>
    private static async Task<List<NavNode>> LoadShellChildrenAsync(string parsingName, NavNode parent, bool skipDrives)
    {
        try
        {
            var entries = await ShellNamespace.EnumerateAsync(parsingName, foldersOnly: true, CancellationToken.None);
            return entries
                .Where(e => !(skipDrives && e.IsDriveRoot))
                .Select(e => new NavNode
                {
                    Name = e.Name,
                    Path = e.Path,
                    Kind = NavNodeKind.Folder,
                    HasUnrealizedChildren = true, // スマホなどは中を調べるのが遅いので、展開するまで調べない
                    // PC 直下の項目（ネットワークの場所など）は専用のアイコンを持つので、解析名から取る
                    IconPath = parent.Kind == NavNodeKind.Computer ? e.ParsingName : null,
                })
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or COMException or UnauthorizedAccessException)
        {
            return new List<NavNode>();
        }
    }

    /// <summary>展開状態や読み込み済みの孫を保ったまま、子の増減だけを反映する。</summary>
    private void ApplyNodeDiff(NavNode parent, List<NavNode> fresh)
    {
        var current = parent.Children;
        var freshPaths = new HashSet<string>(fresh.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
        for (var i = current.Count - 1; i >= 0; i--)
        {
            if (!freshPaths.Contains(current[i].Path)) current.RemoveAt(i);
        }

        for (var i = 0; i < fresh.Count; i++)
        {
            var item = fresh[i];
            var existing = -1;
            for (var j = i; j < current.Count; j++)
            {
                if (SamePath(current[j].Path, item.Path))
                {
                    existing = j;
                    break;
                }
            }

            if (existing >= 0)
            {
                // 既存ノードを使い続ける（サブフォルダーの有無だけ更新）
                var old = current[existing];
                if (!old.ChildrenLoaded) old.HasUnrealizedChildren = item.HasUnrealizedChildren;
                if (existing != i) current.Move(existing, i);
                continue;
            }

            item.Parent = parent;
            current.Insert(i, item);
            LoadNodeIcon(item);
        }
    }

    private async void LoadNodeIcon(NavNode node)
    {
        if (node.IconRequested || node.Kind == NavNodeKind.History || IsFavoriteSection(node)) return; // 履歴は専用のフォントアイコン
        node.IconRequested = true;

        var scale = XamlRoot?.RasterizationScale ?? 1.0;
        var pixelSize = (int)Math.Round(TreeIconSize * scale);
        var path = node.Kind == NavNodeKind.Computer ? ShellContextMenu.ComputerFolder : node.IconPath ?? node.Path;
        var kind = node.Kind == NavNodeKind.Drive || node.Kind == NavNodeKind.Computer ? FileItemKind.Drive : FileItemKind.Folder;
        var icon = await IconProvider.GetAsync(new FileItem { Name = node.Name, FullPath = path, Kind = kind }, pixelSize);
        if (icon is not null) node.Icon = icon;
    }

    private void NavTree_Expanding(TreeView sender, TreeViewExpandingEventArgs args)
    {
        if (args.Item is not NavNode node) return;
        // 毎回読み直してフォルダーの増減を拾う（読み込み済みならその間も今の子を表示したまま）
        _ = LoadChildrenAsync(node);
    }

    /// <summary>フォルダーの行をダブルクリックすると、サブフォルダーを開閉する（▶ を押すのと同じ）。</summary>
    private void NavTree_DoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
    {
        var element = e.OriginalSource as DependencyObject;
        while (element is not null and not TreeViewItem) element = VisualTreeHelper.GetParent(element);
        if (element is not TreeViewItem { DataContext: NavNode node } item || IsFavoriteSection(node)) return;
        if (!item.HasUnrealizedChildren && item.IsExpanded == false && node.Children.Count == 0) return; // 子が無い
        item.IsExpanded = !item.IsExpanded;
        e.Handled = true;
    }

    private void NavTree_ItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is NavNode { Kind: NavNodeKind.FavoriteHeader })
        {
            // 見出しを押すと、お気に入りを畳む・開く（全タブへ反映）
            Favorites.Collapsed = !Favorites.Collapsed; // 保存して Changed で全タブのツリーを作り直す
            return;
        }
        if (args.InvokedItem is NavNode node && !IsFavoriteSection(node) && !SamePath(node.Path, CurrentPath)) Navigate(node.Path);
    }

    // ---- 表示中のフォルダーとの同期 ----

    /// <summary>パスを含む、上のほうの場所（デスクトップなど）のうち、いちばん深いもの。無ければ null。</summary>
    private NavNode? FindQuickAccessRoot(string path) => _navRoots
        .Where(n => n.Kind == NavNodeKind.QuickAccess && n.Path.Length > 0 &&
            path.StartsWith(Path.TrimEndingDirectorySeparator(n.Path) + "\\", StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(n => n.Path.Length)
        .FirstOrDefault();

    /// <summary>表示中のフォルダーまでツリーを展開して選択する（エクスプローラーと同じ）。</summary>
    private async Task SyncTreeAsync(string path)
    {
        if (!_navTreeBuilt || _computerNode is null) return;
        var version = ++_treeSyncVersion;

        NavNode? target = _navRoots.FirstOrDefault(n => n.Kind is NavNodeKind.QuickAccess or NavNodeKind.History && SamePath(n.Path, path));
        if (target is null && path == ComputerPath) target = _computerNode;

        // ユーザー フォルダーの下（デスクトップ・ダウンロード・ドキュメントなど、ツリーの上のほうに出している場所の中）は、
        // PC › C: › Users › … ではなく、その場所のツリーを開く
        if (target is null && !ShellNamespace.IsShellPath(path) && FindQuickAccessRoot(path) is { } quick)
        {
            var qnode = quick;
            var qcurrent = quick.Path;
            foreach (var segment in path[Math.Min(Path.TrimEndingDirectorySeparator(qcurrent).Length, path.Length)..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                qcurrent = Path.Combine(qcurrent, segment);
                await EnsureChildrenAsync(qnode);
                if (version != _treeSyncVersion) return;

                var child = qnode.Children.FirstOrDefault(c => SamePath(c.Path, qcurrent));
                if (child is null) break; // 隠しフォルダー等ツリーに出ないもの：一番近い親を選ぶ
                qnode.IsExpanded = true;
                qnode = child;
            }
            target = qnode;
        }

        if (target is null)
        {
            // PC → ドライブ → 各階層 と順に開く
            var node = _computerNode;
            await EnsureChildrenAsync(node);
            if (version != _treeSyncVersion) return;

            if (ShellNamespace.IsShellPath(path))
            {
                // スマホなどファイルパスを持たない場所：シェルが教える親子の経路を順に辿る
                List<(string Name, string Path)> ancestry;
                try
                {
                    ancestry = await ShellNamespace.GetAncestryAsync(path);
                }
                catch (Exception ex) when (ex is IOException or COMException)
                {
                    ancestry = new();
                }
                node.IsExpanded = true;
                foreach (var (_, ancestorPath) in ancestry)
                {
                    await EnsureChildrenAsync(node);
                    if (version != _treeSyncVersion) return;
                    var child = node.Children.FirstOrDefault(c => SamePath(c.Path, ancestorPath));
                    if (child is null) break;
                    node.IsExpanded = true;
                    node = child;
                }
                if (node != _computerNode) target = node;
            }
            else
            {
                var root = Path.GetPathRoot(path) ?? "";
                var start = node.Children.FirstOrDefault(c => c.Kind == NavNodeKind.Drive && SamePath(c.Path, root));
                var current = root;
                // ドライブ文字を持たない場所（ネットワークの場所など）は、PC 直下のその項目から辿る
                start ??= node.Children.FirstOrDefault(c => c.Kind != NavNodeKind.Drive && !ShellNamespace.IsShellPath(c.Path) &&
                    (SamePath(c.Path, path) || path.StartsWith(Path.TrimEndingDirectorySeparator(c.Path) + "\\", StringComparison.OrdinalIgnoreCase)));
                if (start is not null && start.Kind != NavNodeKind.Drive) current = start.Path;

                if (start is not null)
                {
                    node.IsExpanded = true;
                    node = start;
                    foreach (var segment in path[Math.Min(current.Length, path.Length)..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
                    {
                        current = Path.Combine(current, segment);
                        await EnsureChildrenAsync(node);
                        if (version != _treeSyncVersion) return;

                        var child = node.Children.FirstOrDefault(c => SamePath(c.Path, current));
                        if (child is null) break; // 隠しフォルダー等ツリーに出ないもの：一番近い親を選ぶ
                        node.IsExpanded = true;
                        node = child;
                    }
                    target = node;
                }
            }
        }

        if (target is null) return;

        // 展開した子がツリー内部の一覧に並ぶまで少し待つ（画面外の行はまだ作られていないこともある）
        var list = FindDescendant<ListView>(NavTree);
        for (var attempt = 0; attempt < 20; attempt++)
        {
            if (version != _treeSyncVersion) return;
            // 内部の一覧の項目はデータ（NavNode）そのものか、それを包む TreeViewNode
            var listItem = list?.Items.FirstOrDefault(i => ReferenceEquals(i, target) || i is TreeViewNode n && ReferenceEquals(n.Content, target));
            if (listItem is not null)
            {
                NavTree.SelectedItem = target;
                // 子を追加した直後はスクロール範囲がまだ広がっていないので、レイアウト後にもう一度寄せる
                list!.ScrollIntoView(listItem);
                await Task.Delay(150);
                if (version != _treeSyncVersion) return;
                list.ScrollIntoView(listItem);
                if (NavTree.ContainerFromItem(target) is UIElement container)
                {
                    container.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                }
                return;
            }
            await Task.Delay(50);
        }
    }

    /// <summary>フォルダーの中身が変わったとき、ツリーで展開済みの同じフォルダーにも反映する。</summary>
    private void RefreshTreeNodes(string path)
    {
        if (!_navTreeBuilt || path == ComputerPath) return;
        foreach (var node in LoadedNodes(_navRoots).Where(n => SamePath(n.Path, path)).ToList())
        {
            _ = LoadChildrenAsync(node);
        }
    }

    private static IEnumerable<NavNode> LoadedNodes(IEnumerable<NavNode> nodes)
    {
        foreach (var node in nodes)
        {
            if (!node.ChildrenLoaded) continue;
            yield return node;
            foreach (var child in LoadedNodes(node.Children)) yield return child;
        }
    }

    // ---- 右クリックメニュー ----

    private void NavTree_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        args.Handled = true;
        var root = XamlRoot?.Content;
        if (root is null) return;

        var container = FindAncestor<TreeViewItem>(args.OriginalSource as DependencyObject);
        Point position;
        if (args.TryGetPosition(root, out var p))
        {
            position = p;
        }
        else
        {
            // キーボード（アプリケーションキー / Shift+F10）：選択中の行の下に出す
            container ??= NavTree.SelectedItem is null ? null : NavTree.ContainerFromItem(NavTree.SelectedItem) as TreeViewItem;
            if (container is null) return;
            position = container.TransformToVisual(root).TransformPoint(new Point(32, container.ActualSize.Y));
        }
        if (container?.DataContext is not NavNode node || IsFavoriteSection(node)) return;

        // 履歴とお気に入りはアプリ自前のメニュー（シェルのメニューにはお気に入りの項目が無いため）
        if (node.Kind is NavNodeKind.History or NavNodeKind.Favorite)
        {
            ShowHomeNodeMenu(node, root, position);
            return;
        }

        var screen = ToScreen(Hwnd, position, XamlRoot!.RasterizationScale);
        var extended = IsKeyDown(VirtualKey.Shift);
        var path = node.Kind == NavNodeKind.Computer ? ShellContextMenu.ComputerFolder : node.Path;
        ShellContextMenu.ShowForItems(Hwnd, [path], screen.X, screen.Y, extended, verb =>
        {
            // 「開く」はこのタブで開く。名前の変更はツリーでは未対応なので一覧側で行う
            if (verb.Equals("open", StringComparison.OrdinalIgnoreCase) || verb.Equals("explore", StringComparison.OrdinalIgnoreCase))
            {
                Navigate(node.Path);
                return true;
            }
            if (verb.Equals("rename", StringComparison.OrdinalIgnoreCase))
            {
                RenameFromTree(node);
                return true;
            }
            if (verb.Equals("delete", StringComparison.OrdinalIgnoreCase) &&
                node.Kind is not (NavNodeKind.Computer or NavNodeKind.Drive) && node.Parent?.Kind != NavNodeKind.Computer &&
                TryDelete([node.Path]))
            {
                return true;
            }
            return false;
        });
    }

    private void ShowHomeNodeMenu(NavNode node, UIElement root, Point position)
    {
        var menu = new MenuFlyout();
        if (node.Kind == NavNodeKind.History)
        {
            var clear = new MenuFlyoutItem { Text = "履歴をすべて消す", IsEnabled = FolderHistory.Entries.Count > 0 };
            clear.Click += (_, _) =>
            {
                FolderHistory.Clear();
                if (CurrentPath == HistoryPath) _ = LoadAsync(); // 履歴を表示中なら一覧も空にする
            };
            menu.Items.Add(clear);
        }
        else
        {
            var open = new MenuFlyoutItem { Text = "開く" };
            open.Click += (_, _) => Navigate(node.Path);
            var remove = new MenuFlyoutItem { Text = "お気に入りから外す" };
            remove.Click += (_, _) => Favorites.Remove(node.Path);
            var index = _navRoots.Where(n => n.Kind == NavNodeKind.Favorite).ToList().IndexOf(node);
            var up = new MenuFlyoutItem { Text = "上へ", IsEnabled = index > 0 };
            up.Click += (_, _) => Favorites.Move(node.Path, -1);
            var down = new MenuFlyoutItem { Text = "下へ", IsEnabled = index >= 0 && index < Favorites.Paths.Count - 1 };
            down.Click += (_, _) => Favorites.Move(node.Path, +1);
            menu.Items.Add(open);
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(up);
            menu.Items.Add(down);
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(remove);
        }
        menu.ShowAt((FrameworkElement)root, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = position });
    }

    /// <summary>ツリーから名前の変更：親フォルダーを開いて一覧の中で編集する。</summary>
    private void RenameFromTree(NavNode node)
    {
        if (node.Kind is NavNodeKind.Computer or NavNodeKind.Drive || ShellNamespace.IsShellPath(node.Path) || node.Parent?.Kind == NavNodeKind.Computer) return;
        var parent = Path.GetDirectoryName(node.Path);
        if (parent is null) return;

        if (!SamePath(parent, CurrentPath))
        {
            _pendingRename = node.Path;
            Navigate(parent);
            return;
        }
        if (_items.FirstOrDefault(i => SamePath(i.FullPath, node.Path)) is FileItem item)
        {
            SelectOnly(item);
            BeginRename(item);
        }
    }

    private string? _pendingRename; // 親フォルダーを読み込んだ後に名前の変更を始める項目

    private static T? FindAncestor<T>(DependencyObject? element) where T : DependencyObject
    {
        for (; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is T match) return match;
        }
        return null;
    }

    /// <summary>ツリー上のドロップ先（ポインター位置の行）。</summary>
    private (string Path, string Name)? GetTreeDropTarget(DragEventArgs e)
    {
        var node = GetTreeNodeAt(e);
        if (node is null || node.Kind is NavNodeKind.Computer or NavNodeKind.History || IsFavoriteSection(node)) return null;
        return (node.Path, node.Name);
    }

    /// <summary>ポインター位置のツリーの行。</summary>
    private NavNode? GetTreeNodeAt(DragEventArgs e)
    {
        if (XamlRoot?.Content is not UIElement root) return null;
        return VisualTreeHelper.FindElementsInHostCoordinates(e.GetPosition(root), NavTree)
            .OfType<TreeViewItem>()
            .Select(c => c.DataContext as NavNode)
            .FirstOrDefault(n => n is not null);
    }

    /// <summary>ドラッグ中の項目から、お気に入りに登録できるフォルダー（実在し、まだ登録していないもの）。</summary>
    private static List<string> FavoriteCandidates(IEnumerable<string> sources) =>
        sources.Where(p => Directory.Exists(p) && !Favorites.Contains(p)).ToList();

    /// <summary>お気に入りの見出し・案内の上のドラッグ。フォルダーなら「お気に入りに追加」として受ける。処理したら true。</summary>
    private async Task<bool> TryFavoriteDragOverAsync(DragEventArgs e)
    {
        if (GetTreeNodeAt(e) is not { } node || !IsFavoriteSection(node)) return false;

        var deferral = e.GetDeferral();
        try
        {
            var candidates = FavoriteCandidates(await GetDragSourcesAsync(e.DataView));
            if (candidates.Count > 0)
            {
                e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Link;
                e.DragUIOverride.Caption = "お気に入りに追加";
                e.DragUIOverride.IsCaptionVisible = true;
            }
        }
        finally
        {
            deferral.Complete();
        }
        return true;
    }

    private async Task<bool> TryFavoriteDropAsync(DragEventArgs e)
    {
        if (GetTreeNodeAt(e) is not { } node || !IsFavoriteSection(node)) return false;

        List<string> candidates;
        var deferral = e.GetDeferral();
        try
        {
            candidates = FavoriteCandidates(await GetDragSourcesAsync(e.DataView));
            e.AcceptedOperation = candidates.Count > 0 ? Windows.ApplicationModel.DataTransfer.DataPackageOperation.Link : Windows.ApplicationModel.DataTransfer.DataPackageOperation.None;
        }
        finally
        {
            deferral.Complete();
            _externalDragPaths = null;
        }
        foreach (var path in candidates) Favorites.Add(path);
        return true;
    }
}
