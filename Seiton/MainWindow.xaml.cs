using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Seiton.Models;
using Seiton.Services;
using Seiton.Views;
using Windows.Graphics;

namespace Seiton;

public sealed partial class MainWindow : Window
{
    public MainWindow(IReadOnlyList<string> startPaths, int selectedIndex)
    {
        InitializeComponent();
        if (AppSettings.Current.AiModel.Length > 0) OllamaClient.Model = AppSettings.Current.AiModel;

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Seiton.ico");
        if (File.Exists(iconPath)) AppWindow.SetIcon(iconPath);
        // BitmapImage は .ico を読めないため、ボタン用に PNG を使う
        var pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Seiton-button.png");
        if (File.Exists(pngPath)) AppIcon.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(pngPath));
        AppMenuButton.Flyout = BuildAppMenu();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);
        ApplyCaptionButtonColors();
        if (Content is FrameworkElement themed) themed.ActualThemeChanged += (_, _) => ApplyCaptionButtonColors();
        RestoreBounds();

        foreach (var path in startPaths)
        {
            AddTab(path);
        }
        if (selectedIndex >= 0 && selectedIndex < Tabs.TabItems.Count)
        {
            Tabs.SelectedIndex = selectedIndex;
        }

        HookHelpKey();
        Closed += MainWindow_Closed;

        // 閉じたときだけでなく、タブの増減・並べ替え・選択の変更のたびに覚える（強制終了しても残る）
        _tabsReady = true;
        Tabs.TabItemsChanged += (_, _) => SaveTabs();
        Tabs.SelectionChanged += (_, _) => SaveTabs();
        SaveTabs();
    }

    /// <summary>最小化・最大化・閉じるのボタンは、既定だと Mica の上で薄い灰色（ウィンドウが非アクティブだと特に）で見えにくいので、色を決める。</summary>
    private void ApplyCaptionButtonColors()
    {
        var dark = (Content as FrameworkElement)?.ActualTheme == ElementTheme.Dark;
        var titleBar = AppWindow.TitleBar;
        var ink = dark ? Windows.UI.Color.FromArgb(255, 235, 237, 240) : Windows.UI.Color.FromArgb(255, 32, 36, 42);
        var inactive = dark ? Windows.UI.Color.FromArgb(255, 170, 175, 183) : Windows.UI.Color.FromArgb(255, 88, 94, 104);
        var hover = dark ? Windows.UI.Color.FromArgb(40, 255, 255, 255) : Windows.UI.Color.FromArgb(40, 0, 0, 0);
        titleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        titleBar.ButtonForegroundColor = ink;
        titleBar.ButtonInactiveForegroundColor = inactive;
        titleBar.ButtonHoverForegroundColor = ink;
        titleBar.ButtonHoverBackgroundColor = hover;
        titleBar.ButtonPressedForegroundColor = ink;
        titleBar.ButtonPressedBackgroundColor = hover;
    }

    private bool _tabsReady; // 起動時のタブを並べ終えるまでは保存しない（途中の状態で上書きしないため）

    /// <summary>いまのタブ（場所と選択）を設定へ保存する。</summary>
    private void SaveTabs()
    {
        if (!_tabsReady || _closing) return;
        var settings = AppSettings.Current;
        settings.Tabs = Tabs.TabItems.OfType<TabViewItem>()
            .Select(t => (t.Content as FolderView)?.CurrentPath)
            .OfType<string>()
            .ToList();
        settings.SelectedTab = Math.Max(0, Tabs.SelectedIndex);
        settings.Save();
    }

    private bool _closing;

    // ---- ウィンドウ位置とタブの保存・復元 ----

    private void RestoreBounds()
    {
        var settings = AppSettings.Current;
        if (settings is { WindowX: int x, WindowY: int y, WindowWidth: int w, WindowHeight: int h } && w > 200 && h > 150 &&
            DisplayArea.GetFromRect(new RectInt32(x, y, w, h), DisplayAreaFallback.None) is not null) // 外したモニター上には出さない
        {
            AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
        }
        else
        {
            AppWindow.Resize(new SizeInt32(1280, 800));
        }

        if (settings.Maximized && AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.Maximize();
        }
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        ContentTypes.Save();
        var settings = AppSettings.Current;
        var maximized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
        settings.Maximized = maximized;
        if (!maximized)
        {
            // 最大化中は元の大きさを残しておく
            settings.WindowX = AppWindow.Position.X;
            settings.WindowY = AppWindow.Position.Y;
            settings.WindowWidth = AppWindow.Size.Width;
            settings.WindowHeight = AppWindow.Size.Height;
        }

        SaveTabs(); // 閉じる最中は TabView が空になるので、先に保存してから止める
        _closing = true;
        settings.Save();

        foreach (var tab in Tabs.TabItems.OfType<TabViewItem>())
        {
            (tab.Content as FolderView)?.Close();
        }
    }

    // ---- タブ ----

    /// <summary>閉じたタブの場所（新しいものが先頭）。Ctrl+Shift+T で開き直す。</summary>
    private readonly Stack<string> _closedTabs = new();

    /// <summary>タブの左のアイコンを、開いているフォルダーのアイコン（ピクチャなら ピクチャのアイコン）にする。取れない場所は既定のアイコン。</summary>
    private async Task UpdateTabIconAsync(TabViewItem tab, FolderView view, IconSource defaultIcon)
    {
        var path = view.CurrentPath;
        // 履歴・整頓の結果などの仮の場所（seiton:）とシェルの場所（::）は、固有のアイコンを持たない
        var isReal = path.Length > 0 && !path.StartsWith("seiton:", StringComparison.Ordinal) && !path.StartsWith("::", StringComparison.Ordinal) && Directory.Exists(path);
        var isComputer = path == FolderView.ComputerPath;
        if (!isReal && !isComputer)
        {
            tab.IconSource = defaultIcon;
            return;
        }

        var scale = Content.XamlRoot?.RasterizationScale ?? 1.0;
        var pixelSize = (int)Math.Round(16 * scale);
        var iconPath = isComputer ? ShellContextMenu.ComputerFolder : path;
        var kind = isComputer || Path.GetPathRoot(path)?.TrimEnd('\\').Length == path.TrimEnd('\\').Length ? FileItemKind.Drive : FileItemKind.Folder;
        var icon = await IconProvider.GetAsync(new FileItem { Name = view.CurrentPath, FullPath = iconPath, Kind = kind }, pixelSize);
        if (view.CurrentPath != path) return; // 取得中に別の場所へ移った
        tab.IconSource = icon is null ? defaultIcon : new ImageIconSource { ImageSource = icon };
    }

    private void AddTab(string path, int index = -1)
    {
        var view = new FolderView();
        var defaultIcon = new FontIconSource { Glyph = "" }; // フォルダー（場所のアイコンが取れるまで・取れない場所用）
        var tab = new TabViewItem
        {
            Header = "…",
            IconSource = defaultIcon,
            MinWidth = 130, // 短い名前でもタブが細くなりすぎないように
            Content = view,
        };
        view.TitleChanged += (_, title) =>
        {
            tab.Header = title;
            _ = UpdateTabIconAsync(tab, view, defaultIcon);
            SaveTabs(); // フォルダーを移動したとき
        };
        tab.ContextFlyout = BuildTabMenu(tab);

        if (index >= 0 && index <= Tabs.TabItems.Count)
        {
            Tabs.TabItems.Insert(index, tab);
        }
        else
        {
            Tabs.TabItems.Add(tab);
        }
        Tabs.SelectedItem = tab;
        view.Navigate(path);
    }

    private void CloseTab(TabViewItem tab)
    {
        if (tab.Content is FolderView view)
        {
            _closedTabs.Push(view.CurrentPath);
            view.Close();
        }
        Tabs.TabItems.Remove(tab);
        if (Tabs.TabItems.Count == 0)
        {
            Close();
        }
    }

    private void ReopenClosedTab()
    {
        if (_closedTabs.Count > 0) AddTab(_closedTabs.Pop());
    }

    private MenuFlyout BuildTabMenu(TabViewItem tab)
    {
        var menu = new MenuFlyout();

        var duplicate = new MenuFlyoutItem { Text = "タブを複製" };
        duplicate.Click += (_, _) =>
        {
            if (tab.Content is FolderView view) AddTab(view.CurrentPath, Tabs.TabItems.IndexOf(tab) + 1);
        };

        var closeOthers = new MenuFlyoutItem { Text = "ほかのタブを閉じる" };
        closeOthers.Click += (_, _) =>
        {
            foreach (var other in Tabs.TabItems.OfType<TabViewItem>().Where(t => t != tab).ToList()) CloseTab(other);
        };

        var closeRight = new MenuFlyoutItem { Text = "右側のタブを閉じる" };
        closeRight.Click += (_, _) =>
        {
            var index = Tabs.TabItems.IndexOf(tab);
            foreach (var other in Tabs.TabItems.OfType<TabViewItem>().Skip(index + 1).ToList()) CloseTab(other);
        };

        var reopen = new MenuFlyoutItem { Text = "閉じたタブを開く", KeyboardAcceleratorTextOverride = "Ctrl+Shift+T" };
        reopen.Click += (_, _) => ReopenClosedTab();

        menu.Opening += (_, _) =>
        {
            var index = Tabs.TabItems.IndexOf(tab);
            closeOthers.IsEnabled = Tabs.TabItems.Count > 1;
            closeRight.IsEnabled = index >= 0 && index < Tabs.TabItems.Count - 1;
            reopen.IsEnabled = _closedTabs.Count > 0;
        };

        menu.Items.Add(duplicate);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(closeOthers);
        menu.Items.Add(closeRight);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(reopen);
        return menu;
    }

    /// <summary>左上のアイコンを押したときのメニュー。</summary>
    private MenuFlyout BuildAppMenu()
    {
        // アイコンの真下に、左端をそろえて出す
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft };

        var newTab = new MenuFlyoutItem { Text = "新しいタブ", KeyboardAcceleratorTextOverride = "Ctrl+T" };
        newTab.Click += (_, _) => AddTab(FolderView.ComputerPath);

        var reopen = new MenuFlyoutItem { Text = "閉じたタブを開く", KeyboardAcceleratorTextOverride = "Ctrl+Shift+T" };
        reopen.Click += (_, _) => ReopenClosedTab();

        var newWindow = new MenuFlyoutItem { Text = "新しいウィンドウ" };
        newWindow.Click += (_, _) =>
        {
            // 別のウィンドウとして起動する（今のフォルダーを開く）
            if (Environment.ProcessPath is not { } exe) return;
            var path = (Tabs.SelectedItem as TabViewItem)?.Content is FolderView { CurrentPath.Length: > 0 } view ? view.CurrentPath : null;
            var info = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false };
            if (path is not null) info.ArgumentList.Add(path);
            System.Diagnostics.Process.Start(info);
        };

        var startup = new MenuFlyoutItem { Text = "設定…", KeyboardAcceleratorTextOverride = "Ctrl+," };
        startup.Click += async (_, _) => await ShowSettingsAsync();

        var shortcuts = new MenuFlyoutItem { Text = "ショートカット一覧", KeyboardAcceleratorTextOverride = "?" };
        shortcuts.Click += async (_, _) => await ShowShortcutsAsync();

        var about = new MenuFlyoutItem { Text = "Seiton について" };
        about.Click += async (_, _) =>
        {
            var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "";
            await new ContentDialog
            {
                Title = "Seiton",
                Content = $"バージョン {version}\nWinUI 3 製のファイル管理アプリ"
                    + (GeoPlaces.Attribution is { } geoCredit ? $"\n\n{geoCredit}" : ""),
                CloseButtonText = "閉じる",
                XamlRoot = Content.XamlRoot,
            }.ShowAsync();
        };

        var exit = new MenuFlyoutItem { Text = "終了", KeyboardAcceleratorTextOverride = "Alt+F4" };
        exit.Click += (_, _) => Close();

        menu.Opening += (_, _) => reopen.IsEnabled = _closedTabs.Count > 0;

        menu.Items.Add(newTab);
        menu.Items.Add(reopen);
        menu.Items.Add(newWindow);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(startup);
        menu.Items.Add(shortcuts);
        menu.Items.Add(about);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(exit);
        return menu;
    }

    private void ReopenTab_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        ReopenClosedTab();
        args.Handled = true;
    }

    private void Tabs_AddTabButtonClick(TabView sender, object args) => AddTab(FolderView.ComputerPath);

    private void Tabs_TabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args) => CloseTab(args.Tab);

    private void NewTab_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        AddTab(FolderView.ComputerPath);
        args.Handled = true;
    }

    private void CloseTab_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Tabs.SelectedItem is TabViewItem tab)
        {
            CloseTab(tab);
        }
        args.Handled = true;
    }
}
