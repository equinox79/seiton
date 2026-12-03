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

    private void AddTab(string path)
    {
        var view = new FolderView();
        var tab = new TabViewItem
        {
            Header = "…",
            IconSource = new FontIconSource { Glyph = "" },
            Content = view,
        };
        view.TitleChanged += (_, title) => tab.Header = title;

        Tabs.TabItems.Add(tab);
        Tabs.SelectedItem = tab;
        view.Navigate(path);
    }

    private void CloseTab(TabViewItem tab)
    {
        (tab.Content as FolderView)?.Close();
        Tabs.TabItems.Remove(tab);
        if (Tabs.TabItems.Count == 0)
        {
            Close();
        }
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
