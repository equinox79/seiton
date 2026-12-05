using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Seiton.Services;
using Seiton.Views;
using Windows.Graphics;

namespace Seiton;

public sealed partial class MainWindow : Window
{
    public MainWindow(IReadOnlyList<string> startPaths, int selectedIndex)
    {
        InitializeComponent();

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Seiton.ico");
        if (File.Exists(iconPath)) AppWindow.SetIcon(iconPath);
        // BitmapImage は .ico を読めないため、ボタン用に PNG を使う
        var pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Seiton-256.png");
        if (File.Exists(pngPath)) AppIcon.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(pngPath));
        AppMenuButton.Flyout = BuildAppMenu();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);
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
    }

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

        settings.Tabs = Tabs.TabItems.OfType<TabViewItem>()
            .Select(t => (t.Content as FolderView)?.CurrentPath)
            .OfType<string>()
            .ToList();
        settings.SelectedTab = Math.Max(0, Tabs.SelectedIndex);
        settings.Save();

        foreach (var tab in Tabs.TabItems.OfType<TabViewItem>())
        {
            (tab.Content as FolderView)?.Close();
        }
    }

    // ---- タブ ----

    /// <summary>閉じたタブの場所（新しいものが先頭）。Ctrl+Shift+T で開き直す。</summary>
    private readonly Stack<string> _closedTabs = new();

    private void AddTab(string path, int index = -1)
    {
        var view = new FolderView();
        var tab = new TabViewItem
        {
            Header = "…",
            IconSource = new FontIconSource { Glyph = "" },
            Content = view,
        };
        view.TitleChanged += (_, title) => tab.Header = title;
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

        var startup = new MenuFlyoutItem { Text = "起動時に開く場所…" };
        startup.Click += async (_, _) => await ShowStartupSettingsAsync();

        var shortcuts = new MenuFlyoutItem { Text = "ショートカット一覧", KeyboardAcceleratorTextOverride = "?" };
        shortcuts.Click += async (_, _) => await ShowShortcutsAsync();

        var about = new MenuFlyoutItem { Text = "Seiton について" };
        about.Click += async (_, _) =>
        {
            var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "";
            await new ContentDialog
            {
                Title = "Seiton",
                Content = $"バージョン {version}\nWinUI 3 製のファイル管理アプリ",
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
