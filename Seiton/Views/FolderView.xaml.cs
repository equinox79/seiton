using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Seiton.Models;
using Seiton.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.DragDrop;
using Windows.Foundation;
using Windows.Storage;
using Windows.System;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace Seiton.Views;

/// <summary>1 タブ分のフォルダー表示（ツールバー・ナビゲーションペイン・一覧）。</summary>
public sealed partial class FolderView : UserControl
{
    /// <summary>「PC」（ドライブ一覧）を表す特別なパス。</summary>
    public const string ComputerPath = "";

    /// <summary>「履歴」（最近開いたフォルダーの一覧）。実在のフォルダーではなく、ここだけの仮の場所。</summary>
    public const string HistoryPath = "seiton:history";

    /// <summary>「重複ファイル」（フォルダーの中の同じ中身のファイルの一覧）。探すフォルダーは <see cref="_scanRoot"/>。</summary>
    public const string DuplicatesPath = "seiton:duplicates";

    /// <summary>「空フォルダー」（中にファイルが無いフォルダーの一覧）。探すフォルダーは <see cref="_scanRoot"/>。</summary>
    public const string EmptyFoldersPath = "seiton:empty";

    /// <summary>「日付で振り分け」の案（フォルダー直下のファイルと、行き先のフォルダー）。対象のフォルダーは <see cref="_scanRoot"/>。</summary>
    public const string DateSortPath = "seiton:bydate";

    /// <summary>「名前の一括変更」の案（古い名前 → 新しい名前）。対象のフォルダーは <see cref="_scanRoot"/>。</summary>
    public const string RenamePath = "seiton:rename";

    /// <summary>フォルダーではない場所（PC・履歴・整頓の結果）。新規作成・貼り付け・監視などはできない。</summary>
    private static bool IsVirtual(string path) => path == ComputerPath || path is HistoryPath || IsTidyResult(path);

    /// <summary>整頓の結果の一覧（重複・空フォルダー・日付の振り分け案・名前の変更案）。探したフォルダーへ「上へ」で戻れる。</summary>
    private static bool IsTidyResult(string path) => path is DuplicatesPath or EmptyFoldersPath or DateSortPath or RenamePath;

    private readonly Stack<string> _back = new();
    private readonly Stack<string> _forward = new();
    private CancellationTokenSource? _loadCts;
    private ObservableCollection<FileItem> _items = new();
    private bool _hasNavigated;
    private FileSystemWatcher? _watcher;
    private readonly DispatcherQueueTimer _refreshTimer;
    private CancellationTokenSource _thumbnailCts = new();

    // ---- 表示モード ----

    private enum ViewMode
    {
        Details,
        Large,
        Medium,
        Small,
        List,
    }

    private ViewMode _viewMode;

    /// <summary>いま表示している一覧（詳細＝ListView、大アイコン＝GridView）。</summary>
    private ListViewBase ActiveList => _viewMode == ViewMode.Details ? FileList : FileGrid;

    private void SetViewMode(ViewMode mode)
    {
        if (mode == _viewMode) return;

        // 選択を引き継ぐ
        var selected = ActiveList.SelectedItems.OfType<FileItem>().ToList();
        var hadFocus = FocusManager.GetFocusedElement(XamlRoot) is DependencyObject focused && IsInside(focused, ActiveList);

        _viewMode = mode;
        AppSettings.Current.ViewMode = mode.ToString(); // 新しいタブ・次回起動に引き継ぐ
        AppSettings.Current.Save();
        ApplyViewMode();
        BindGrid();

        ActiveList.SelectedItems.Clear();
        foreach (var item in selected) ActiveList.SelectedItems.Add(item);
        if (selected.Count > 0) ActiveList.ScrollIntoView(selected[0]);
        if (hadFocus) ActiveList.Focus(FocusState.Programmatic);
    }

    private void ApplyViewMode()
    {
        var details = _viewMode == ViewMode.Details;
        FileList.Visibility = details ? Visibility.Visible : Visibility.Collapsed;
        ColumnHeader.Visibility = details ? Visibility.Visible : Visibility.Collapsed;
        FileGrid.Visibility = details ? Visibility.Collapsed : Visibility.Visible;
        ViewButtonIcon.Glyph = details ? "" : "";
        ViewDetailsItem.IsChecked = details;
        ViewLargeItem.IsChecked = _viewMode == ViewMode.Large;
        ViewMediumItem.IsChecked = _viewMode == ViewMode.Medium;
        ViewSmallItem.IsChecked = _viewMode == ViewMode.Small;
        ViewListItem.IsChecked = _viewMode == ViewMode.List;
        if (details) return;

        // 一覧以外は同じ GridView を、項目テンプレートと並べ方だけ替えて使う
        FileGrid.ItemTemplate = (DataTemplate)Resources[_viewMode switch
        {
            ViewMode.Medium => "MediumItemTemplate",
            ViewMode.Small or ViewMode.List => "SmallItemTemplate",
            _ => "LargeItemTemplate",
        }];

        // 一覧は上から下へ並べて右へ続ける（横スクロール）。それ以外は左から右へ並べて下へ続ける（縦スクロール）
        var columns = _viewMode == ViewMode.List;
        _gridGrouped = GroupingActive;
        FileGrid.ItemsPanel = !columns ? GroupPanelFor(_viewMode) : (ItemsPanelTemplate)Resources["WrapColumnsPanel"]; // 大・中・小は項目の大きさを固定（先頭の項目の高さに全体が引きずられて、長い名前が切れるのを防ぐ）
        ScrollViewer.SetHorizontalScrollMode(FileGrid, columns ? ScrollMode.Enabled : ScrollMode.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(FileGrid, columns ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollMode(FileGrid, columns ? ScrollMode.Disabled : ScrollMode.Enabled);
        ScrollViewer.SetVerticalScrollBarVisibility(FileGrid, columns ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
    }

    private static bool IsInside(DependencyObject element, DependencyObject ancestor)
    {
        for (var e = element; e is not null; e = VisualTreeHelper.GetParent(e))
        {
            if (e == ancestor) return true;
        }
        return false;
    }

    private void ViewMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<ViewMode>(tag, out var mode)) SetViewMode(mode);
    }

    private void ViewLarge_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs a) { SetViewMode(ViewMode.Large); a.Handled = true; }
    private void ViewDetails_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs a) { SetViewMode(ViewMode.Details); a.Handled = true; }
    private void ViewMedium_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs a) { SetViewMode(ViewMode.Medium); a.Handled = true; }
    private void ViewSmall_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs a) { SetViewMode(ViewMode.Small); a.Handled = true; }
    private void ViewList_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs a) { SetViewMode(ViewMode.List); a.Handled = true; }

    // ---- 並べ替え ----

    private enum SortColumn
    {
        Name,
        Modified,
        Created,
        Type,
        Size,
        Extension,
    }

    private SortColumn _sortColumn = SortColumn.Name;
    private bool _sortDescending;

    /// <summary>フォルダー（ドライブ）を常に先に並べ、それぞれを指定の列で並べる。同じ値なら名前の自然順。</summary>
    private List<FileItem> Sort(IEnumerable<FileItem> items)
    {
        var list = items.ToList();
        // 履歴は、列見出しで並べ替えるまで「開いた日時」の新しい順（読み込んだ順）のまま
        if ((CurrentPath == HistoryPath || IsTidyResult(CurrentPath)) && !_historySorted) return list;
        list.Sort(CompareItems);
        return list;
    }

    private bool _historySorted; // 履歴・重複を列見出しで並べ替えた（その場所へ移動するたびに戻す）

    private int CompareItems(FileItem a, FileItem b)
    {
        if (a.IsContainer != b.IsContainer) return a.IsContainer ? -1 : 1;

        var result = _sortColumn switch
        {
            SortColumn.Modified => Nullable.Compare(a.Modified, b.Modified),
            SortColumn.Created => Nullable.Compare(a.Created, b.Created),
            SortColumn.Extension => string.Compare(a.ExtensionText, b.ExtensionText, StringComparison.CurrentCultureIgnoreCase),
            SortColumn.Type => string.Compare(a.TypeName, b.TypeName, StringComparison.CurrentCultureIgnoreCase),
            SortColumn.Size => Nullable.Compare(a.Size, b.Size),
            _ => 0,
        };
        if (result == 0) result = NativeMethods.LogicalComparer.Compare(a.Name, b.Name);
        return _sortDescending ? -result : result;
    }

    private void SortHeader_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag } || !Enum.TryParse<SortColumn>(tag, out var column)) return;

        // 同じ列を押したら昇降を反転、別の列なら日時・サイズは「新しい順／大きい順」から始める
        var descending = column == _sortColumn ? !_sortDescending : column is SortColumn.Modified or SortColumn.Created or SortColumn.Size;
        ApplySort(column, descending);
    }

    private void ApplySort(SortColumn column, bool descending)
    {
        _sortColumn = column;
        _sortDescending = descending;
        _historySorted = true;

        UpdateSortIcons();
        ApplyDiff(_items, Sort(_items));
        AppSettings.Current.SortColumn = _sortColumn.ToString();
        AppSettings.Current.SortDescending = _sortDescending;
        AppSettings.Current.Save(); // 並び替えのみ（選択とスクロール位置を保つ）
    }

    // ---- 詳細表示の列（幅の変更・表示する列の選択） ----

    private ColumnLayout.Info? _gripColumn; // ドラッグ中の列
    private double _gripStartX, _gripStartWidth, _gripMaxWidth;

    private void InitColumnHeader()
    {
        // 各見出しの右端に、幅を変えるつまみを付ける（右へドラッグで広がる。最後の列より右は空き）
        foreach (var cell in ColumnHeader.Children.OfType<Grid>().ToList())
        {
            var index = Grid.GetColumn(cell);

            var grip = new ColumnGrip { Width = 10, HorizontalAlignment = HorizontalAlignment.Right, Tag = ColumnLayout.All[index] };
            grip.PointerPressed += Grip_PointerPressed;
            grip.PointerMoved += Grip_PointerMoved;
            grip.PointerReleased += Grip_PointerReleased;
            grip.DoubleTapped += Grip_DoubleTapped;
            grip.PointerCaptureLost += (_, _) => _gripColumn = null;
            cell.Children.Add(grip);
        }

        // 見出しの右クリックで、出す列を選ぶ
        var menu = new MenuFlyout();
        foreach (var column in ColumnLayout.All.Skip(1).Where(c => c.Key != ColumnLayout.ProposalKey))
        {
            var item = new ToggleMenuFlyoutItem { Text = column.Title, Tag = column };
            item.Click += (_, _) => ColumnLayout.SetVisible(column, item.IsChecked);
            menu.Items.Add(item);
        }
        menu.Opening += (_, _) =>
        {
            foreach (var item in menu.Items.OfType<ToggleMenuFlyoutItem>()) item.IsChecked = ColumnLayout.IsVisible((ColumnLayout.Info)item.Tag);
        };
        ColumnHeader.ContextFlyout = menu;
    }

    private void Grip_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not ColumnGrip { Tag: ColumnLayout.Info column } grip) return;
        grip.CapturePointer(e.Pointer);
        _gripColumn = column;
        _gripStartX = e.GetCurrentPoint(ColumnHeader).Position.X;
        _gripStartWidth = ColumnLayout.WidthOf(column);
        _gripMaxWidth = MaxWidthOf(column);
    }

    /// <summary>列を広げられる上限の幅。</summary>
    private static double MaxWidthOf(ColumnLayout.Info column) => 1200;

    /// <summary>境目のダブルクリック：見出しと表示中の項目がちょうど収まる幅にする（エクスプローラーと同じ）。</summary>
    private void Grip_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (sender is not ColumnGrip { Tag: ColumnLayout.Info column }) return;
        _gripColumn = null;
        ColumnLayout.SetWidth(column, Math.Min(FittingWidth(column), MaxWidthOf(column)));
        ColumnLayout.Save();
        e.Handled = true;
    }

    private double FittingWidth(ColumnLayout.Info column)
    {
        static double TextWidth(string text, double fontSize)
        {
            var block = new TextBlock { Text = text, FontSize = fontSize };
            block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return block.DesiredSize.Width;
        }

        // 数千件でも軽いよう、文字数の多い値から一部だけ測る
        var longest = _items
            .Select(i => column.Key switch
            {
                "Name" => i.DisplayName,
                "Modified" => i.ModifiedText,
                "Created" => i.CreatedText,
                "Type" => i.TypeName,
                ColumnLayout.ProposalKey => i.Proposal,
                "Size" => i.SizeText,
                "Extension" => i.ExtensionText,
                ColumnLayout.DetectedKey => i.ContentTypeText,
                _ => "",
            })
            .Where(t => t.Length > 0)
            .Distinct()
            .OrderByDescending(t => t.Length)
            .Take(60);

        var content = longest.Select(t => TextWidth(t, 14)).DefaultIfEmpty(0).Max() + 12 + 12 + (column.Key == "Name" ? 40 : 0); // 左の余白 + 右の余白（名前はアイコンの分も）
        var header = TextWidth(column.Title, 12) + 4 + 8 + 8 + 22; // 見出しボタンの余白 + 並べ替えの矢印
        return Math.Ceiling(Math.Max(content, header));
    }

    private void Grip_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_gripColumn is not { } column) return;
        var delta = e.GetCurrentPoint(ColumnHeader).Position.X - _gripStartX; // 右へ動かすと広がる
        ColumnLayout.SetWidth(column, Math.Clamp(_gripStartWidth + delta, column.MinWidth, Math.Max(column.MinWidth, _gripMaxWidth)));
    }

    private void Grip_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (sender is ColumnGrip grip) grip.ReleasePointerCapture(e.Pointer);
        if (_gripColumn is not null) ColumnLayout.Save();
        _gripColumn = null;
    }

    /// <summary>この列を出すか。「変更案」は名前の一括変更の画面だけ、ほかは共有の設定どおり。</summary>
    private bool IsColumnVisible(ColumnLayout.Info column) =>
        column.Key == ColumnLayout.ProposalKey ? CurrentPath == RenamePath : ColumnLayout.IsVisible(column);

    private void ApplyColumns(ColumnDefinitionCollection definitions)
    {
        for (var i = 0; i < ColumnLayout.All.Count; i++)
        {
            var column = ColumnLayout.All[i];
            definitions[i].Width = new GridLength(IsColumnVisible(column) ? ColumnLayout.WidthOf(column) : 0);
        }
    }

    /// <summary>見出しと、いま描画されている行の列幅・表示を合わせる。</summary>
    private void ApplyColumnLayout()
    {
        RequestVisibleContentTypes();
        ApplyColumns(ColumnHeader.ColumnDefinitions);
        foreach (var cell in ColumnHeader.Children.OfType<Grid>())
        {
            cell.Visibility = IsColumnVisible(ColumnLayout.All[Grid.GetColumn(cell)]) ? Visibility.Visible : Visibility.Collapsed;
        }

        if (FileList.ItemsPanelRoot is Panel panel)
        {
            foreach (var container in panel.Children.OfType<ListViewItem>())
            {
                if (container.ContentTemplateRoot is Grid row) ApplyRowColumns(row);
            }
        }
    }

    private void ApplyRowColumns(Grid row)
    {
        ApplyColumns(row.ColumnDefinitions);
        foreach (var cell in row.Children.OfType<FrameworkElement>())
        {
            var index = Grid.GetColumn(cell);
            if (index > 0) cell.Visibility = IsColumnVisible(ColumnLayout.All[index]) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void ItemRow_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is Grid row) ApplyRowColumns(row);
    }

    private void SortMenu_Opening(object? sender, object e)
    {
        SortNameItem.IsChecked = _sortColumn == SortColumn.Name;
        SortModifiedItem.IsChecked = _sortColumn == SortColumn.Modified;
        SortCreatedItem.IsChecked = _sortColumn == SortColumn.Created;
        SortExtensionItem.IsChecked = _sortColumn == SortColumn.Extension;
        SortTypeItem.IsChecked = _sortColumn == SortColumn.Type;
        SortSizeItem.IsChecked = _sortColumn == SortColumn.Size;
        SortAscendingItem.IsChecked = !_sortDescending;
        SortDescendingItem.IsChecked = _sortDescending;
    }

    private void SortColumn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<SortColumn>(tag, out var column))
        {
            ApplySort(column, _sortDescending); // 昇降は今の設定のまま
        }
    }

    private void SortOrder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag }) ApplySort(_sortColumn, tag == "Descending");
    }

    // ---- 拡張子の表示（全タブ共通） ----

    private static event Action? ExtensionsVisibilityChanged;

    private void ShowExtensions_Click(object sender, RoutedEventArgs e)
    {
        FileItem.HideExtensions = !ShowExtensionsItem.IsChecked;
        AppSettings.Current.HideExtensions = FileItem.HideExtensions;
        AppSettings.Current.Save();
        ExtensionsVisibilityChanged?.Invoke(); // 他のタブも更新する
    }

    private void OnExtensionsVisibilityChanged()
    {
        ShowExtensionsItem.IsChecked = !FileItem.HideExtensions;
        foreach (var item in _allItems.Concat(_items).Distinct()) item.NotifyDisplayNameChanged();
    }

    // ---- 設定画面からの反映（全タブ） ----

    private static event Action? SettingsApplied;

    /// <summary>設定画面で保存した表示の設定（隠しファイル・拡張子・プレビュー）を、開いているすべてのタブへ反映する。</summary>
    public static void ApplySettingsToAllTabs() => SettingsApplied?.Invoke();

    private void OnSettingsApplied()
    {
        var settings = AppSettings.Current;
        FileItem.HideExtensions = settings.HideExtensions;
        ShowExtensionsItem.IsChecked = !settings.HideExtensions;
        foreach (var item in _allItems.Concat(_items).Distinct()) item.NotifyDisplayNameChanged();

        _showHidden = settings.ShowHidden;
        ShowHiddenItem.IsChecked = _showHidden;
        _showDotFiles = settings.ShowDotFiles;
        ShowDotFilesItem.IsChecked = _showDotFiles;
        if (!_searchMode)
        {
            ApplyDiff(_items, Sort(Filter(_allItems)));
            UpdateEmptyText();
            UpdateStatus();
        }

        if (_previewVisible != settings.PreviewPane)
        {
            _previewVisible = settings.PreviewPane;
            ApplyPreviewVisibility();
            _ = UpdatePreviewAsync();
        }
    }

    // ---- 隠しファイルの表示 ----

    private bool _showHidden = true;
    private bool _showDotFiles = true; // 名前が「.」で始まるファイル・フォルダー（Windows の隠し属性とは別）

    private void ShowHidden_Click(object sender, RoutedEventArgs e)
    {
        _showHidden = ShowHiddenItem.IsChecked;
        AppSettings.Current.ShowHidden = _showHidden;
        AppSettings.Current.Save();
        if (_searchMode) return; // 検索結果の表示中は、次に一覧を読み込んだときに反映する
        ApplyDiff(_items, Sort(Filter(_allItems)));
        UpdateEmptyText();
        UpdateStatus();
    }

    private void ShowDotFiles_Click(object sender, RoutedEventArgs e)
    {
        _showDotFiles = ShowDotFilesItem.IsChecked;
        AppSettings.Current.ShowDotFiles = _showDotFiles;
        AppSettings.Current.Save();
        if (_searchMode) return;
        ApplyDiff(_items, Sort(Filter(_allItems)));
        UpdateEmptyText();
        UpdateStatus();
    }

    private void UpdateSortIcons()
    {
        var icons = new Dictionary<SortColumn, FontIcon>
        {
            [SortColumn.Name] = SortIconName,
            [SortColumn.Modified] = SortIconModified,
            [SortColumn.Created] = SortIconCreated,
            [SortColumn.Extension] = SortIconExtension,
            [SortColumn.Type] = SortIconType,
            [SortColumn.Size] = SortIconSize,
        };
        foreach (var (column, icon) in icons)
        {
            icon.Visibility = column == _sortColumn ? Visibility.Visible : Visibility.Collapsed;
            icon.Glyph = _sortDescending ? "" : "";
        }
    }

    public string CurrentPath { get; private set; } = ComputerPath;

    public event EventHandler<string>? TitleChanged;

    public FolderView()
    {
        InitializeComponent();
        Loaded += FolderView_Loaded;

        // 変更通知はまとめて来るので、少し待ってから 1 回だけ再列挙する
        _refreshTimer = DispatcherQueue.CreateTimer();
        _refreshTimer.Interval = TimeSpan.FromMilliseconds(250);
        _refreshTimer.IsRepeating = false;
        _refreshTimer.Tick += (_, _) => _ = RefreshInPlaceAsync();

        // 表示・並べ替えは前回の設定を引き継ぐ
        var settings = AppSettings.Current;
        _viewMode = Enum.TryParse<ViewMode>(settings.ViewMode, out var mode) ? mode : ViewMode.Details;
        _sortColumn = Enum.TryParse<SortColumn>(settings.SortColumn, out var column) ? column : SortColumn.Name;
        _sortDescending = settings.SortDescending;
        _previewVisible = settings.PreviewPane;
        _groupMode = settings.GroupBy is "Type" or "Modified" ? settings.GroupBy : "None";
        SyncGroupMenu();
        _showHidden = settings.ShowHidden;
        ShowHiddenItem.IsChecked = _showHidden;
        _showDotFiles = settings.ShowDotFiles;
        ShowDotFilesItem.IsChecked = _showDotFiles;
        FileItem.HideExtensions = settings.HideExtensions;
        ShowExtensionsItem.IsChecked = !FileItem.HideExtensions;
        ExtensionsVisibilityChanged += OnExtensionsVisibilityChanged;
        SettingsApplied += OnSettingsApplied;
        ApplyPreviewVisibility();
        ApplyViewMode();
        UpdateSortIcons();
        InitColumnHeader();
        ApplyColumnLayout();
        ColumnLayout.Changed += ApplyColumnLayout;

        // マウスの戻る／進むボタン。一覧などが先にクリックを処理するので、処理済みのイベントも受け取る
        AddHandler(PointerPressedEvent, new PointerEventHandler(FolderView_PointerPressed), handledEventsToo: true);
    }

    private void FolderView_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        switch (e.GetCurrentPoint(this).Properties.PointerUpdateKind)
        {
            case PointerUpdateKind.XButton1Pressed:
                GoBack();
                e.Handled = true;
                break;
            case PointerUpdateKind.XButton2Pressed:
                GoForward();
                e.Handled = true;
                break;
        }
    }

    /// <summary>タブを閉じるときに呼ぶ。</summary>
    public void Close()
    {
        ExtensionsVisibilityChanged -= OnExtensionsVisibilityChanged;
        SettingsApplied -= OnSettingsApplied;
        ColumnLayout.Changed -= ApplyColumnLayout;
        Favorites.Changed -= OnFavoritesChanged;
        _loadCts?.Cancel();
        _thumbnailCts.Cancel();
        _refreshTimer.Stop();
        StopWatching();
    }

    // ---- フォルダーの変更監視 ----

    private void StartWatching(string path)
    {
        StopWatching();
        if (IsVirtual(path) || ShellNamespace.IsShellPath(path)) return;

        try
        {
            var watcher = new FileSystemWatcher(path)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false,
                InternalBufferSize = 64 * 1024,
            };
            FileSystemEventHandler changed = (_, _) => ScheduleRefresh();
            watcher.Created += changed;
            watcher.Deleted += changed;
            watcher.Changed += changed;
            watcher.Renamed += (_, _) => ScheduleRefresh();
            watcher.Error += (_, _) => ScheduleRefresh();
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // 監視できない場所（一部のネットワークドライブ等）は手動更新のみ
        }
    }

    private void StopWatching()
    {
        _watcher?.Dispose();
        _watcher = null;
    }

    private void ScheduleRefresh() => DispatcherQueue.TryEnqueue(() =>
    {
        _refreshTimer.Stop();
        _refreshTimer.Start();
    });

    /// <summary>スクロール位置や選択を保ったまま、差分だけ一覧に反映する。</summary>
    private async Task RefreshInPlaceAsync()
    {
        var path = CurrentPath;
        if (IsVirtual(path) || ShellNamespace.IsShellPath(path)) return;

        List<FileItem> fresh;
        try
        {
            fresh = await Task.Run(() => FileSystemService.EnumerateFolder(path, CancellationToken.None));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 表示中のフォルダー自体が消された
            if (!Directory.Exists(path)) GoUp();
            return;
        }
        if (path != CurrentPath) return;

        RefreshTreeNodes(path);
        if (_searchMode) return; // 検索結果の表示中はフォルダーの内容で上書きしない

        _allItems = fresh;
        ApplyDiff(_items, Sort(Filter(fresh)));
        if (_pendingSelect is string select &&
            _items.FirstOrDefault(i => string.Equals(i.FullPath, select, StringComparison.OrdinalIgnoreCase)) is FileItem match)
        {
            _pendingSelect = null;
            SelectOnly(match);
        }
        UpdateEmptyText();
        UpdateStatus();
    }

    private void UpdateEmptyText()
    {
        EmptyText.Text = _filter.Length > 0 ? "検索条件に一致する項目はありません。"
            : CurrentPath == DuplicatesPath ? "重複しているファイルは見つかりませんでした。"
            : CurrentPath == EmptyFoldersPath ? "空のフォルダーは見つかりませんでした。"
            : CurrentPath == DateSortPath ? "振り分けるファイルがありません（サブフォルダー・隠しファイルは対象外です）。"
            : CurrentPath == RenamePath ? "名前を変える項目がありません。"
            : CurrentPath == HistoryPath ? "履歴はまだありません。開いたフォルダーが新しい順に並びます（200 件まで）。"
            : "このフォルダーは空です。";
        EmptyText.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void ApplyDiff(ObservableCollection<FileItem> current, List<FileItem> fresh)
    {
        var freshPaths = new HashSet<string>(fresh.Select(f => f.FullPath), StringComparer.OrdinalIgnoreCase);
        for (var i = current.Count - 1; i >= 0; i--)
        {
            if (!freshPaths.Contains(current[i].FullPath)) current.RemoveAt(i);
        }

        for (var i = 0; i < fresh.Count; i++)
        {
            var item = fresh[i];
            if (i < current.Count && string.Equals(current[i].FullPath, item.FullPath, StringComparison.OrdinalIgnoreCase))
            {
                var old = current[i];
                if (old.Modified != item.Modified || old.Size != item.Size || old.Name != item.Name || old.IsHidden != item.IsHidden)
                {
                    current[i] = item;
                }
                continue;
            }

            var existing = -1;
            for (var j = i + 1; j < current.Count; j++)
            {
                if (string.Equals(current[j].FullPath, item.FullPath, StringComparison.OrdinalIgnoreCase))
                {
                    existing = j;
                    break;
                }
            }
            if (existing >= 0)
            {
                current.Move(existing, i);
            }
            else
            {
                current.Insert(i, item);
            }
        }
    }

    // ---- ナビゲーション ----

    public void Navigate(string path) => NavigateCore(path, addHistory: true);

    private void NavigateCore(string path, bool addHistory)
    {
        path = NormalizePath(path);
        if (addHistory && _hasNavigated && !string.Equals(path, CurrentPath, StringComparison.OrdinalIgnoreCase))
        {
            _back.Push(CurrentPath);
            _forward.Clear();
        }
        _hasNavigated = true;
        CurrentPath = path;
        _historySorted = false;
        ResetSearch();
        _ = LoadAsync();
    }

    private void GoBack()
    {
        if (_back.Count == 0) return;
        _forward.Push(CurrentPath);
        NavigateCore(_back.Pop(), addHistory: false);
    }

    private void GoForward()
    {
        if (_forward.Count == 0) return;
        _back.Push(CurrentPath);
        NavigateCore(_forward.Pop(), addHistory: false);
    }

    private void GoUp()
    {
        if (IsTidyResult(CurrentPath))
        {
            Navigate(_scanRoot); // 整頓の結果の一覧から、探したフォルダーへ戻る
            return;
        }
        if (IsVirtual(CurrentPath)) return;
        if (ShellNamespace.IsShellPath(CurrentPath))
        {
            Navigate(_shellParent ?? ComputerPath);
            return;
        }
        Navigate(IsRoot(CurrentPath) ? ComputerPath : Path.GetDirectoryName(CurrentPath) ?? ComputerPath);
    }

    private static bool IsRoot(string path) =>
        !ShellNamespace.IsShellPath(path) && string.Equals(Path.GetPathRoot(path)?.TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return ComputerPath;
        if (ShellNamespace.IsShellPath(path) || path == HistoryPath || IsTidyResult(path)) return path; // スマホ等の解析名・履歴・整頓の結果はそのまま
        var full = Path.GetFullPath(path);
        return IsRoot(full) ? Path.GetPathRoot(full)! : full.TrimEnd('\\');
    }

    // ---- 読み込み ----

    private async Task LoadAsync()
    {
        _loadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var path = CurrentPath;

        // 前のフォルダーのサムネイル取得待ちは捨てる
        _thumbnailCts.Cancel();
        _thumbnailCts = new CancellationTokenSource();

        UpdateChrome();
        _ = SyncTreeAsync(path);
        LoadingRing.IsActive = true;
        EmptyText.Visibility = Visibility.Collapsed;
        StatusText.Text = "読み込み中…";

        try
        {
            List<FileItem> items;
            if (path == ComputerPath)
            {
                items = await LoadComputerItemsAsync(cts.Token);
            }
            else if (path == HistoryPath)
            {
                items = await Task.Run(BuildHistoryItems, cts.Token);
            }
            else if (path == DuplicatesPath)
            {
                items = await ScanDuplicatesAsync(cts.Token);
            }
            else if (path == EmptyFoldersPath)
            {
                items = await ScanEmptyFoldersAsync(cts.Token);
            }
            else if (path == DateSortPath)
            {
                items = await PlanDateSortAsync(cts.Token);
            }
            else if (path == RenamePath)
            {
                items = await PlanRenameAsync(cts.Token);
            }
            else if (ShellNamespace.IsShellPath(path))
            {
                items = await LoadShellItemsAsync(path, cts.Token);
            }
            else
            {
                items = await Task.Run(() => FileSystemService.EnumerateFolder(path, cts.Token), cts.Token);
            }

            if (cts.IsCancellationRequested) return;
            _allItems = items;
            SetItems(Sort(Filter(items)));
            StartWatching(path);
            if (!IsVirtual(path) && !ShellNamespace.IsShellPath(path)) FolderHistory.Record(path); // 履歴に残す
            if (IsTidyResult(path)) SelectTidyCandidates();
            UpdateEmptyText();
            UpdateStatus();
            if (_pendingRename is string rename)
            {
                _pendingRename = null;
                if (_items.FirstOrDefault(i => string.Equals(i.FullPath, rename, StringComparison.OrdinalIgnoreCase)) is FileItem renameItem)
                {
                    SelectOnly(renameItem);
                    BeginRename(renameItem);
                }
            }
            _ = UpdatePreviewAsync(); // 未選択時はフォルダーの情報を出す
        }
        catch (OperationCanceledException)
        {
            // 別のフォルダーへ移動した
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Runtime.InteropServices.COMException)
        {
            if (cts.IsCancellationRequested) return;
            _allItems = new();
            SetItems(new List<FileItem>());
            StopWatching();
            StatusText.Text = $"開けません: {ex.Message}";
        }
        finally
        {
            if (!cts.IsCancellationRequested) LoadingRing.IsActive = false;
        }
    }

    private string _shellTitle = "";
    private string? _shellParent;

    /// <summary>スマホ等の場所のパンくずと「上へ」の行き先を、シェルが教える親子関係から作る。</summary>
    private async Task LoadShellCrumbsAsync(string path)
    {
        List<(string Name, string Path)> chain;
        try
        {
            chain = await ShellNamespace.GetAncestryAsync(path);
        }
        catch (Exception ex) when (ex is IOException or System.Runtime.InteropServices.COMException)
        {
            return;
        }
        if (path != CurrentPath) return;

        var crumbs = new List<Crumb> { new("PC", ComputerPath) };
        crumbs.AddRange(chain.Select(c => new Crumb(c.Name, c.Path)));
        SetCrumbs(crumbs);
        _shellTitle = chain.Count > 0 ? chain[^1].Name : "PC";
        _shellParent = chain.Count > 1 ? chain[^2].Path : ComputerPath;
        SearchBox.PlaceholderText = $"{_shellTitle} の検索";
        TitleChanged?.Invoke(this, _shellTitle);
    }

    private static FileItem ToShellItem(ShellNamespace.Entry e, FileItemKind? forceKind = null) => new()
    {
        Name = e.Name,
        FullPath = e.Path,
        Kind = forceKind ?? (e.IsFolder ? FileItemKind.Folder : FileItemKind.File),
        Modified = e.Modified,
        Size = e.Size,
        TypeName = e.TypeName.Length > 0 ? e.TypeName : e.IsFolder ? "ファイル フォルダー" : "ファイル",
    };

    private static async Task<List<FileItem>> LoadShellItemsAsync(string path, CancellationToken token) =>
        (await ShellNamespace.EnumerateAsync(path, foldersOnly: false, token)).Select(e => ToShellItem(e)).ToList();

    // ---- 重複ファイル ----

    private string _scanRoot = "";                      // 探したフォルダー
    private List<DuplicateGroup> _dupGroups = new();   // 見つかった組（Files[0] が残す側）

    private void FindDuplicates_Click(object sender, RoutedEventArgs e) => StartTidyScan(DuplicatesPath);

    private void FindEmptyFolders_Click(object sender, RoutedEventArgs e) => StartTidyScan(EmptyFoldersPath);

    /// <summary>表示中のフォルダー（結果の一覧なら探したフォルダー）を調べる。読み込み（LoadAsync）が探す。F5 でもう一度探す。</summary>
    private void StartTidyScan(string resultPath)
    {
        var root = IsTidyResult(CurrentPath) ? _scanRoot : CurrentPath;
        if (root.Length == 0 || IsVirtual(root) || ShellNamespace.IsShellPath(root) || !Directory.Exists(root)) return;
        _scanRoot = root;
        Navigate(resultPath);
    }

    // ---- 日付で振り分け ----

    private DateSortMode _sortMode;
    private ISet<string>? _sortOnly;                    // 選択したファイルだけを対象にするとき
    private List<DateMove> _sortPlan = new();

    private void SortByYear_Click(object sender, RoutedEventArgs e) => StartDateSort(DateSortMode.Year);

    private void SortByMonth_Click(object sender, RoutedEventArgs e) => StartDateSort(DateSortMode.Month);

    /// <summary>フォルダー直下のファイル（ファイルを選んでいればその選択だけ）を、更新日時の年（年月）のフォルダーへ振り分ける案を出す。</summary>
    private void StartDateSort(DateSortMode mode)
    {
        if (CurrentPath != DateSortPath)
        {
            var selected = SelectedFileItems().Where(i => i.Kind == FileItemKind.File).Select(i => i.FullPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            _sortOnly = selected.Count > 0 ? selected : null;
        }
        _sortMode = mode;
        if (CurrentPath == DateSortPath) _ = LoadAsync(); // 案の中で単位を切り替える
        else StartTidyScan(DateSortPath);
    }

    private async Task<List<FileItem>> PlanDateSortAsync(CancellationToken token)
    {
        var root = _scanRoot;
        var mode = _sortMode;
        var only = _sortOnly;
        _sortPlan = await Task.Run(() => DateSorter.Plan(root, mode, only), token);
        return BuildDateSortItems();
    }

    /// <summary>「整理案」の列に、行き先のフォルダー名を出す。</summary>
    private List<FileItem> BuildDateSortItems() => _sortPlan.Select(m => new FileItem
    {
        Name = m.File.Name,
        FullPath = m.File.FullName,
        Kind = FileItemKind.File,
        Modified = m.File.LastWriteTime,
        Created = m.File.CreationTime,
        Size = m.File.Length,
        TypeName = "→ " + m.FolderName,
    }).ToList();

    private async void ApplyPlan_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentPath == RenamePath)
        {
            await ApplyRenameAsync();
            return;
        }
        if (CurrentPath != DateSortPath) return;
        var root = _scanRoot;
        var plan = _sortPlan.Where(m => File.Exists(m.File.FullName))
            .Select(m => (m.File.FullName, m.Destination(root))).ToList();
        if (plan.Count == 0) return;

        ApplyPlanButton.IsEnabled = false;
        try
        {
            await FileOperations.MoveToFoldersAsync(Hwnd, plan, $"{plan.Count:N0} 個のファイルの振り分け");
        }
        catch (Exception ex)
        {
            StatusText.Text = $"振り分けできません: {ex.Message}";
        }
        ApplyPlanButton.IsEnabled = true;
        Navigate(root); // 振り分けたあとのフォルダーを見せる（Ctrl+Z でまとめて戻せる）
    }

    // ---- 空フォルダー ----

    private List<DirectoryInfo> _emptyFolders = new();

    private async Task<List<FileItem>> ScanEmptyFoldersAsync(CancellationToken token)
    {
        var root = _scanRoot;
        var progress = new Progress<string>(text => { if (!token.IsCancellationRequested) StatusText.Text = text; });
        var result = await Task.Run(() => EmptyFolderFinder.Find(root, progress, token), token);
        _emptyFolders = result.Folders;
        _dupSkipped = result.SkippedFolders;
        return BuildEmptyItems();
    }

    private List<FileItem> BuildEmptyItems() => _emptyFolders.Select(dir =>
    {
        var location = Path.GetRelativePath(_scanRoot, dir.Parent?.FullName ?? "");
        return new FileItem
        {
            Name = dir.Name,
            FullPath = dir.FullName,
            Kind = FileItemKind.Folder,
            Modified = dir.LastWriteTime,
            Created = dir.CreationTime,
            TypeName = TrashLabel,
            Location = location == "." ? "" : location,
        };
    }).ToList();

    private async Task<List<FileItem>> ScanDuplicatesAsync(CancellationToken token)
    {
        var root = _scanRoot;
        var progress = new Progress<string>(text => { if (!token.IsCancellationRequested) StatusText.Text = text; });
        var result = await Task.Run(() => DuplicateFinder.Find(root, progress, token), token);
        _dupGroups = result.Groups;
        _dupSkipped = result.SkippedFolders;
        return BuildDuplicateItems();
    }

    private int _dupSkipped; // 対象外にしたまとまったフォルダー（プロジェクトなど）の数

    /// <summary>組ごとに並べた一覧。「種類」の列を「整理案」にして、残す側／ごみ箱へ、を出す。</summary>
    private List<FileItem> BuildDuplicateItems()
    {
        var items = new List<FileItem>();
        foreach (var group in _dupGroups)
        {
            for (var i = 0; i < group.Files.Count; i++)
            {
                var file = group.Files[i];
                var dir = file.DirectoryName ?? "";
                var location = Path.GetRelativePath(_scanRoot, dir);
                items.Add(new FileItem
                {
                    Name = file.Name,
                    FullPath = file.FullName,
                    Kind = FileItemKind.File,
                    Modified = file.LastWriteTime,
                    Created = file.CreationTime,
                    Size = group.Size,
                    TypeName = i == 0 ? KeepLabel : TrashLabel,
                    Location = location == "." ? "" : location,
                });
            }
        }
        return items;
    }

    private const string KeepLabel = "残す";
    private const string TrashLabel = "ごみ箱へ";

    /// <summary>不要なコピー（ごみ箱へ）を選んでおく。Delete で送れて、Ctrl+Z で戻せる。残す側は選ばない。</summary>
    private void SelectTidyCandidates()
    {
        ActiveList.SelectedItems.Clear();
        foreach (var item in _items.Where(i => i.TypeName is TrashLabel or RenameLabel)) ActiveList.SelectedItems.Add(item);
        UpdateStatus();
    }

    /// <summary>削除のあと、無くなったファイルを一覧から外す。1 つだけ残った組は重複ではないので外し、残す側が消えていたら先頭を残す側にする。</summary>
    private void PruneTidyResult()
    {
        if (CurrentPath == EmptyFoldersPath)
        {
            _emptyFolders = _emptyFolders.Where(d => Directory.Exists(d.FullName)).ToList();
            _allItems = BuildEmptyItems();
        }
        else if (CurrentPath == DateSortPath)
        {
            _sortPlan = _sortPlan.Where(m => File.Exists(m.File.FullName)).ToList();
            _allItems = BuildDateSortItems();
        }
        else if (CurrentPath == RenamePath)
        {
            _renameTargets = _renameTargets.Where(t => Path.Exists(t.Path)).ToList();
            _renameProposals = BatchRenamer.Plan(_renameTargets, CurrentRenameOptions());
            _allItems = BuildRenameItems();
        }
        else
        {
            _dupGroups = _dupGroups
                .Select(g => g with { Files = g.Files.Where(f => File.Exists(f.FullName)).ToList() })
                .Where(g => g.Files.Count > 1)
                .ToList();
            _allItems = BuildDuplicateItems();
        }
        SetItems(Sort(Filter(_allItems)));
        SelectTidyCandidates();
        UpdateEmptyText();
        UpdateStatus();
    }

    /// <summary>
    /// 履歴の一覧。開いた日時を「更新日時」の列に、親のフォルダーを名前の横に出す。
    /// 今は無いフォルダーは出さない（記録は残す）。
    /// </summary>
    private static List<FileItem> BuildHistoryItems()
    {
        var items = new List<FileItem>();
        foreach (var entry in FolderHistory.Entries.ToList())
        {
            if (!Directory.Exists(entry.Path)) continue;
            var name = Path.GetFileName(entry.Path.TrimEnd('\\'));
            var parent = Path.GetDirectoryName(entry.Path.TrimEnd('\\')) ?? "";
            items.Add(new FileItem
            {
                Name = name.Length > 0 ? name : entry.Path.TrimEnd('\\'),
                FullPath = entry.Path,
                Kind = FileItemKind.Folder,
                Modified = entry.Visited,
                TypeName = "ファイル フォルダー",
                Location = parent.Length > 0 ? Path.GetFileName(parent) is { Length: > 0 } p ? p : parent : "",
            });
        }
        return items; // 新しい順に並んでいる
    }

    /// <summary>「PC」の中身：ドライブに加えて、スマホやネットワークの場所など。</summary>
    private static async Task<List<FileItem>> LoadComputerItemsAsync(CancellationToken token)
    {
        var items = await Task.Run(FileSystemService.EnumerateDrives, token);
        try
        {
            var others = await ShellNamespace.EnumerateAsync(ShellNamespace.ComputerFolder, foldersOnly: false, token);
            // ドライブと同じ扱い（名前の変更・ドラッグ不可）にする
            items.AddRange(others.Where(e => !e.IsDriveRoot).Select(e => ToShellItem(e, FileItemKind.Drive)));
        }
        catch (Exception ex) when (ex is IOException or System.Runtime.InteropServices.COMException)
        {
            // デバイスを列挙できなくてもドライブは出す
        }
        return items;
    }

    private void SetItems(List<FileItem> items)
    {
        _items.CollectionChanged -= Items_CollectionChanged;
        _items = new ObservableCollection<FileItem>(items);
        _items.CollectionChanged += Items_CollectionChanged;
        FileList.ItemsSource = _items;
        BindGrid();
        QueueItemSizeUpdate();
    }

    private bool _itemSizeQueued;

    private void QueueItemSizeUpdate()
    {
        if (_itemSizeQueued) return;
        _itemSizeQueued = true;
        DispatcherQueue.TryEnqueue(() => { _itemSizeQueued = false; UpdateItemSize(); });
    }

    /// <summary>大・中アイコンの 1 つ分の高さを、いまのフォルダーで一番長い名前の行数（最大 4・3 行）に合わせる。固定のままだと、短い名前ばかりでも行の下が大きく空く。</summary>
    private void UpdateItemSize()
    {
        if (_viewMode is not (ViewMode.Large or ViewMode.Medium)) return;
        if (FileGrid.ItemsPanelRoot is not ItemsWrapGrid grid) return;
        var large = _viewMode == ViewMode.Large;
        var capacity = large ? 14 : 12;      // 1 行に入る幅（半角 1・全角 2 として）。少なめに見積もって切れないようにする
        var maxLines = large ? 4 : 3;
        var lines = 1;
        foreach (var item in _items)
        {
            var units = item.DisplayName.Sum(ch => ch < 0x100 ? 1 : 2);
            lines = Math.Max(lines, (units + capacity - 1) / capacity);
            if (lines >= maxLines) { lines = maxLines; break; }
        }
        var height = large ? 8 + 96 + 6 + lines * 20 + 10 : 6 + 64 + 4 + lines * 17 + 8;
        if (Math.Abs(grid.ItemHeight - height) > 0.5) grid.ItemHeight = height;
    }

    // ---- アイコン表示のグループ化 ----

    private bool _gridGrouped;                                   // いまの ItemsPanel がグループ化用か
    private string _groupMode = "None";                         // グループ化の基準（None / Type / Modified）
    private bool _groupByType => _groupMode != "None";
    private readonly ObservableCollection<FileGroup> _groups = new();
    private readonly HashSet<string> _collapsedGroups = new();   // 畳んでいるグループ（キー）
    private bool _groupSyncQueued;
    /// <summary>グループ化して見せるか。アイコン表示（大・中・小）の通常のフォルダーだけ。詳細・一覧・仮の場所（PC・履歴・整頓の結果）は対象外。</summary>
    private bool GroupingActive => _groupByType && _viewMode is ViewMode.Large or ViewMode.Medium or ViewMode.Small && !IsVirtual(CurrentPath);

    /// <summary>アイコン表示の一覧の元を、グループ化の有無に合わせてつなぎ直す。</summary>
    /// <summary>グループの中の並べ方。1 つ分の大きさを決めて固定する（名前が 1 行か 2 行か、サムネイルが届いたかで高さが変わって、スクロール位置がずれないように）。</summary>
    private static ItemsPanelTemplate GroupPanelFor(ViewMode mode)
    {
        var (width, height) = mode switch
        {
            ViewMode.Medium => (100, 110),
            ViewMode.Small => (244, 32),
            _ => (124, 150),
        };
        return (ItemsPanelTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
            "<ItemsPanelTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
            $"<ItemsWrapGrid Orientation='Horizontal' GroupHeaderPlacement='Top' ItemWidth='{width}' ItemHeight='{height}' />" +
            "</ItemsPanelTemplate>");
    }

    private void BindGrid()
    {
        if (_gridGrouped != GroupingActive) ApplyViewMode(); // グループ化の有無で並べ方（パネル）が変わる
        if (!GroupingActive)
        {
            FileGrid.ItemsSource = _items;
            return;
        }
        _groups.Clear();
        SyncGroups();

        FileGrid.ItemsSource = new Microsoft.UI.Xaml.Data.CollectionViewSource { IsSourceGrouped = true, Source = _groups }.View;



    }

    private void Items_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (!GroupingActive || _groupSyncQueued) return;
        _groupSyncQueued = true; // 差分更新は 1 件ずつ通知が来るので、まとめて 1 回だけ組み直す
        DispatcherQueue.TryEnqueue(() =>
        {
            _groupSyncQueued = false;
            if (GroupingActive) SyncGroups();
        });
    }

    private void SyncGroupMenu()
    {
        GroupNoneItem.IsChecked = _groupMode == "None";
        GroupTypeItem.IsChecked = _groupMode == "Type";
        GroupModifiedItem.IsChecked = _groupMode == "Modified";
    }

    private (string Key, string Title) GroupOf(FileItem item) =>
        _groupMode == "Modified" ? DateGroups.Of(item.Modified, DateTime.Now) : item.Kind == FileItemKind.Folder ? (FileCategories.FolderKey, "フォルダー") : FileCategories.Of(Path.GetExtension(item.Name));

    /// <summary>`_items`（並べ替え済み）から、グループの中身を差分で作り直す（選択とスクロール位置を保つ）。</summary>
    private void SyncGroups()
    {
        var desired = _items
            .GroupBy(i => GroupOf(i))
            .OrderBy(g => g.Key.Key, StringComparer.CurrentCultureIgnoreCase) // フォルダーが先頭、あとは種類名の順
            .ToList();

        var keep = new HashSet<string>(desired.Select(g => g.Key.Key));
        for (var i = _groups.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(_groups[i].Key)) _groups.RemoveAt(i);
        }

        for (var i = 0; i < desired.Count; i++)
        {
            var (key, title) = desired[i].Key;
            var group = _groups.FirstOrDefault(g => g.Key == key);
            if (group is null)
            {
                group = new FileGroup(key, title);
                _groups.Insert(i, group);
            }
            else if (_groups.IndexOf(group) != i)
            {
                _groups.Move(_groups.IndexOf(group), i);
            }

            var collapsed = _collapsedGroups.Contains(key);
            group.Update(title, desired[i].Count(), collapsed);
            ApplyDiff(group, collapsed ? new List<FileItem>() : desired[i].ToList());
        }
    }

    private void GroupHeader_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FileGroup group }) return;
        if (!_collapsedGroups.Remove(group.Key)) _collapsedGroups.Add(group.Key);
        SyncGroups();
    }

    private void GroupBy_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag }) return;
        _groupMode = tag is "Type" or "Modified" ? tag : "None";
        AppSettings.Current.GroupBy = tag;
        AppSettings.Current.Save();
        SyncGroupMenu();
        ApplyViewMode();
        BindGrid();
    }

    // ---- 検索 ----
    // 入力中は表示中のフォルダーを絞り込み、Enter でサブフォルダーまで検索する

    private List<FileItem> _allItems = new(); // 絞り込み前のフォルダーの内容
    private string _filter = "";
    private bool _searchMode;                  // サブフォルダー検索の結果を表示中
    private CancellationTokenSource? _searchCts;

    private IEnumerable<FileItem> Filter(IEnumerable<FileItem> items)
    {
        if (!_showHidden) items = items.Where(i => !i.IsHidden);
        if (!_showDotFiles) items = items.Where(i => !i.Name.StartsWith('.'));
        return _filter.Length == 0 ? items : items.Where(i => i.Name.Contains(_filter, StringComparison.CurrentCultureIgnoreCase));
    }

    private void ResetSearch()
    {
        _searchCts?.Cancel();
        _searchMode = false;
        _filter = "";
        SearchBox.Text = "";
        SearchBox.PlaceholderText = CurrentPath == ComputerPath ? "PC の検索" : $"{FolderTitle} の検索";
    }

    private string FolderTitle => CurrentPath == ComputerPath
        ? "PC"
        : CurrentPath == HistoryPath ? "履歴"
        : CurrentPath == DuplicatesPath ? "重複ファイル"
        : CurrentPath == EmptyFoldersPath ? "空フォルダー"
        : CurrentPath == DateSortPath ? "日付で振り分け"
        : CurrentPath == RenamePath ? "名前の一括変更"
        : ShellNamespace.IsShellPath(CurrentPath) ? _shellTitle
        : IsRoot(CurrentPath) ? CurrentPath.TrimEnd('\\') : Path.GetFileName(CurrentPath);

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;

        _filter = sender.Text.Trim();
        if (_searchMode)
        {
            // サブフォルダー検索の後に文字を変えたら、フォルダー内の絞り込みに戻す
            _searchCts?.Cancel();
            _searchMode = false;
            SetItems(Sort(Filter(_allItems)));
        }
        else
        {
            ApplyDiff(_items, Sort(Filter(_allItems)));
        }
        UpdateEmptyText();
        UpdateStatus();
    }

    private void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var term = args.QueryText.Trim();
        if (term.Length == 0 || IsVirtual(CurrentPath) || ShellNamespace.IsShellPath(CurrentPath)) return;
        _ = SearchSubfoldersAsync(term);
    }

    private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        e.Handled = true;
        var hadSearch = _filter.Length > 0 || _searchMode;
        ResetSearch();
        if (hadSearch)
        {
            SetItems(Sort(Filter(_allItems)));
            UpdateEmptyText();
            UpdateStatus();
        }
        ActiveList.Focus(FocusState.Programmatic);
    }

    private async Task SearchSubfoldersAsync(string term)
    {
        _searchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        _searchMode = true;
        _filter = term;

        var root = CurrentPath;
        var results = new List<FileItem>();
        SetItems(new List<FileItem>());
        EmptyText.Visibility = Visibility.Collapsed;
        LoadingRing.IsActive = true;
        StatusText.Text = "検索中…";

        // 見つかったものを少しずつ一覧に追加する（数万件でも UI を止めない）
        var pending = new List<FileItem>();
        var gate = new object();
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(200);
        timer.Tick += (_, _) =>
        {
            List<FileItem> batch;
            lock (gate)
            {
                batch = new List<FileItem>(pending);
                pending.Clear();
            }
            if (cts.IsCancellationRequested) return;
            foreach (var item in batch) _items.Add(item);
            StatusText.Text = $"検索中… {_items.Count:N0} 件";
        };
        timer.Start();

        try
        {
            await Task.Run(() =>
            {
                foreach (var item in FileSystemService.Search(root, term, cts.Token))
                {
                    lock (gate) pending.Add(item);
                    results.Add(item);
                }
            }, cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!cts.IsCancellationRequested) StatusText.Text = $"検索できません: {ex.Message}";
        }
        finally
        {
            timer.Stop();
        }

        if (cts.IsCancellationRequested) return;
        LoadingRing.IsActive = false;
        SetItems(Sort(results)); // 最後にまとめて並べ替える
        UpdateEmptyText();
        StatusText.Text = $"「{term}」の検索結果: {_items.Count:N0} 件";
    }

    private void FocusSearch_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs a)
    {
        SearchBox.Focus(FocusState.Programmatic);
        a.Handled = true;
    }

    private void UpdateChrome()
    {
        BackButton.IsEnabled = _back.Count > 0;
        ForwardButton.IsEnabled = _forward.Count > 0;
        UpButton.IsEnabled = !IsVirtual(CurrentPath) || IsTidyResult(CurrentPath);
        NewFolderButton.IsEnabled = !IsVirtual(CurrentPath);
        TidyButton.IsEnabled = CurrentPath is not (ComputerPath or HistoryPath) && !ShellNamespace.IsShellPath(CurrentPath);
        ModifiedHeaderText.Text = CurrentPath == HistoryPath ? "開いた日時" : "更新日時";
        TypeHeaderText.Text = IsTidyResult(CurrentPath) ? "整理案" : "種類";
        ApplyPlanButton.Visibility = CurrentPath is DateSortPath or RenamePath ? Visibility.Visible : Visibility.Collapsed;
        ApplyPlanButton.IsEnabled = CurrentPath is DateSortPath or RenamePath;
        ApplyPlanText.Text = CurrentPath == RenamePath ? RenameLabel : "この案で実行";
        UpdateRenameBar();
        if (CurrentPath != RenamePath) StopAi(); // 名前の一括変更の画面を離れたら、AI の処理も止める
        ApplyColumnLayout(); // 「変更案」の列は、名前の一括変更の画面だけ出す

        if (IsTidyResult(CurrentPath))
        {
            // 探したフォルダー › 重複ファイル／空フォルダー
            var rootName = IsRoot(_scanRoot) ? _scanRoot.TrimEnd('\\') : Path.GetFileName(_scanRoot);
            var title = CurrentPath == DuplicatesPath ? "重複ファイル" : CurrentPath == DateSortPath ? "日付で振り分け" : CurrentPath == RenamePath ? "名前の一括変更" : "空フォルダー";
            SetCrumbs(new List<Crumb> { new(rootName, _scanRoot), new(title, CurrentPath) });
            TitleChanged?.Invoke(this, title);
            return;
        }

        if (CurrentPath == HistoryPath)
        {
            SetCrumbs(new List<Crumb> { new("履歴", HistoryPath) });
            TitleChanged?.Invoke(this, "履歴");
            return;
        }

        if (ShellNamespace.IsShellPath(CurrentPath))
        {
            _shellParent = null;
            SetCrumbs(new List<Crumb> { new("PC", ComputerPath) });
            _ = LoadShellCrumbsAsync(CurrentPath);
            return;
        }

        SetCrumbs(BuildCrumbs(CurrentPath));
        TitleChanged?.Invoke(this, CurrentPath == ComputerPath
            ? "PC"
            : IsRoot(CurrentPath) ? CurrentPath.TrimEnd('\\') : Path.GetFileName(CurrentPath));
    }

    private static List<Crumb> BuildCrumbs(string path)
    {
        var list = new List<Crumb> { new("PC", ComputerPath) };
        if (path == ComputerPath) return list;

        var root = Path.GetPathRoot(path)!;
        list.Add(new Crumb(root.TrimEnd('\\'), root));
        var current = root;
        foreach (var segment in path[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            list.Add(new Crumb(segment, current));
        }
        return list;
    }

    private void UpdateStatus()
    {
        var selected = ActiveList.SelectedItems.Count;
        var text = $"{_items.Count:N0} 個の項目";
        if (selected > 0)
        {
            text += $"    {selected:N0} 個の項目を選択";
            var size = ActiveList.SelectedItems.OfType<FileItem>().Where(i => i.Kind == FileItemKind.File).Sum(i => i.Size ?? 0);
            if (size > 0) text += $"  {FormatBytes(size)}";
        }
        if (CurrentPath == EmptyFoldersPath)
        {
            text = _items.Count == 0
                ? "空のフォルダーはありません"
                : $"空のフォルダー {_items.Count:N0} 個" + (selected > 0 ? $"    {selected:N0} 個を選択中" : "") + "    Delete でごみ箱へ（Ctrl+Z で戻せます）";
            if (_dupSkipped > 0) text += $"    プロジェクト等のフォルダー {_dupSkipped:N0} 個は対象外";
        }
        else if (CurrentPath == RenamePath)
        {
            var chosen = SelectedRenameProposals().Count;
            var changes = _renameProposals.Count(p => p.Changes);
            var problems = _renameProposals.Count(p => p.Problem is not null);
            ApplyPlanText.Text = chosen > 0 ? $"{chosen:N0} 件を改名" : RenameLabel;
            ApplyPlanButton.IsEnabled = chosen > 0;
            text = $"{_renameProposals.Count:N0} 個中 {changes:N0} 個に変更案" + (problems > 0 ? $"（{problems:N0} 個は名前がぶつかるなどで実行しません）" : "") +
                   $"    {chosen:N0} 個を選択中    「改名」で実行（Ctrl+Z でまとめて戻せます）";
            if (_aiStatus.Length > 0) text = _aiStatus + "    " + text;
        }
        else if (CurrentPath == DateSortPath)
        {
            var folders = _sortPlan.Select(m => m.FolderName).Distinct().Count();
            text = _sortPlan.Count == 0
                ? "振り分けるファイルはありません"
                : $"{_sortPlan.Count:N0} 個のファイルを {folders:N0} 個のフォルダーへ振り分ける案" +
                  (_sortOnly is null ? "" : "（選択したファイルだけ）") + "    「この案で実行」で移動（Ctrl+Z でまとめて戻せます）";
        }
        else if (CurrentPath == DuplicatesPath)
        {
            var groups = _dupGroups.Count;
            var extras = _items.Count(i => i.TypeName == TrashLabel);
            var wasted = _dupGroups.Sum(g => g.WastedBytes);
            text = groups == 0
                ? "重複しているファイルはありません"
                : $"{groups:N0} 組の重複  不要なコピー {extras:N0} 個（{FormatBytes(wasted)}）" +
                  (selected > 0 ? $"    {selected:N0} 個を選択中" : "") + "    Delete でごみ箱へ（Ctrl+Z で戻せます）";
            if (_dupSkipped > 0) text += $"    プロジェクト等のフォルダー {_dupSkipped:N0} 個は対象外";
        }
        StatusText.Text = text;
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["バイト", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes:N0} バイト" : $"{value:N1} {units[unit]}";
    }

    // ---- 開く ----

    private void OpenItem(FileItem item)
    {
        if (item.IsContainer)
        {
            Navigate(item.FullPath);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(item.FullPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText.Text = $"開けません: {ex.Message}";
        }
    }

    // ---- アドレスバー ----

    private void BeginEditAddress()
    {
        AddressBox.Text = CurrentPath == ComputerPath ? "PC" : CurrentPath == HistoryPath ? "履歴" : CurrentPath;
        BreadcrumbHost.Visibility = Visibility.Collapsed;
        AddressBox.Visibility = Visibility.Visible;
        AddressBox.Focus(FocusState.Programmatic);
        AddressBox.SelectAll();
    }

    private void EndEditAddress()
    {
        AddressBox.Visibility = Visibility.Collapsed;
        BreadcrumbHost.Visibility = Visibility.Visible;
    }

    private void SubmitAddress()
    {
        var input = Environment.ExpandEnvironmentVariables(AddressBox.Text.Trim().Trim('"'));
        EndEditAddress();

        if (input.Length == 0 || input.Equals("PC", StringComparison.OrdinalIgnoreCase))
        {
            Navigate(ComputerPath);
        }
        else if (input == "履歴")
        {
            Navigate(HistoryPath);
        }
        else if (ShellNamespace.IsShellPath(input) || Directory.Exists(input))
        {
            Navigate(input);
        }
        else if (File.Exists(input))
        {
            OpenItem(new FileItem { Name = Path.GetFileName(input), FullPath = input, Kind = FileItemKind.File });
        }
        else
        {
            StatusText.Text = $"'{input}' が見つかりません。";
        }
    }

    private void BreadcrumbHost_Tapped(object sender, TappedRoutedEventArgs e)
    {
        // パンくずの項目自体のクリックはそちらで処理する
        for (var element = e.OriginalSource as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is Button) return;
        }
        BeginEditAddress();
    }

    /// <summary>パンくずを作り直す。各項目の右に「>」を置き、押すとそこのサブフォルダーを一覧で出して移動できる。</summary>
    private void SetCrumbs(List<Crumb> crumbs)
    {
        BreadcrumbPanel.Children.Clear();
        for (var i = 0; i < crumbs.Count; i++)
        {
            var crumb = crumbs[i];
            var next = i + 1 < crumbs.Count ? crumbs[i + 1].Path : null;

            var name = new Button
            {
                Content = crumb.Name,
                Padding = new Thickness(6, 2, 6, 2),
                MinHeight = 0,
                MinWidth = 0,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
            };
            name.Click += (_, _) => Navigate(crumb.Path);
            BreadcrumbPanel.Children.Add(name);

            // シェルの場所（スマホなど）は子を列挙できないので、「PC」だけに「>」を付ける
            if (ShellNamespace.IsShellPath(crumb.Path) || crumb.Path == HistoryPath || IsTidyResult(crumb.Path)) continue;
            var chevron = new Button
            {
                Content = new FontIcon { Glyph = "", FontSize = 10 },
                Padding = new Thickness(4, 2, 4, 2),
                MinHeight = 0,
                MinWidth = 0,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
            };
            chevron.Click += async (_, _) => await ShowCrumbMenuAsync(chevron, crumb.Path, next);
            BreadcrumbPanel.Children.Add(chevron);
        }

        // 長いパスは右端（現在地）が見えるようにする。大きさが決まってから動かす
        BreadcrumbPanel.SizeChanged -= BreadcrumbPanel_SizeChanged;
        BreadcrumbPanel.SizeChanged += BreadcrumbPanel_SizeChanged;
    }

    private void BreadcrumbPanel_SizeChanged(object sender, SizeChangedEventArgs e) =>
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            BreadcrumbScroll.ChangeView(BreadcrumbScroll.ScrollableWidth, null, null, true));

    private async Task ShowCrumbMenuAsync(FrameworkElement anchor, string path, string? current)
    {
        const int Max = 300;
        var entries = await Task.Run(() =>
        {
            try
            {
                return path == ComputerPath
                    ? FileSystemService.EnumerateDrives().Select(d => (d.Name, Path: d.FullPath)).ToList()
                    : FileSystemService.EnumerateSubfolders(path, CancellationToken.None).Select(s => (s.Name, s.Path)).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        });

        var flyout = new MenuFlyout();
        if (entries.Count == 0)
        {
            flyout.Items.Add(new MenuFlyoutItem { Text = "（サブフォルダーなし）", IsEnabled = false });
        }
        foreach (var (name, target) in entries.Take(Max))
        {
            var item = new MenuFlyoutItem { Text = name };
            if (current is not null && string.Equals(target.TrimEnd('\\'), current.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                item.FontWeight = Microsoft.UI.Text.FontWeights.Bold; // いま通っている枝
            }
            item.Click += (_, _) => Navigate(target);
            flyout.Items.Add(item);
        }
        if (entries.Count > Max)
        {
            flyout.Items.Add(new MenuFlyoutItem { Text = $"ほか {entries.Count - Max:N0} 件", IsEnabled = false });
        }
        flyout.ShowAt(anchor);
    }

    private void AddressBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            SubmitAddress();
            ActiveList.Focus(FocusState.Programmatic);
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape)
        {
            EndEditAddress();
            ActiveList.Focus(FocusState.Programmatic);
            e.Handled = true;
        }
    }

    private void AddressBox_LostFocus(object sender, RoutedEventArgs e) => EndEditAddress();

    // ---- イベント ----



    private void FileList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (FindItem(e.OriginalSource as DependencyObject) is { IsRenaming: false } item) OpenItem(item);
    }

    /// <summary>
    /// ListView 自身が処理するキー（Enter・F2・文字キー等）より先に受け取るため PreviewKeyDown を使う。
    /// </summary>
    private void FileList_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is TextBox) return; // 名前の変更中の入力はテキストボックスに任せる

        var ctrl = IsKeyDown(VirtualKey.Control);
        var shift = IsKeyDown(VirtualKey.Shift);
        var alt = IsKeyDown(VirtualKey.Menu);

        switch (e.Key)
        {
            case VirtualKey.Enter when alt:
                InvokeOnSelection("properties", allowDrives: true);
                break;
            case VirtualKey.Enter when ActiveList.SelectedItem is FileItem item:
                OpenItem(item);
                break;
            case VirtualKey.Back:
                GoUp();
                break;
            case VirtualKey.F2:
                BeginRename(ActiveList.SelectedItem as FileItem);
                break;
            case VirtualKey.Delete:
                DeleteSelection();
                break;
            case VirtualKey.C when ctrl:
                CopySelection();
                break;
            case VirtualKey.X when ctrl:
                CutSelection();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private static bool IsKeyDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;

    private IntPtr Hwnd => Win32Interop.GetWindowFromWindowId(XamlRoot!.ContentIslandEnvironment.AppWindowId);

    private List<FileItem> SelectedFileItems(bool allowDrives = false) =>
        ActiveList.SelectedItems.OfType<FileItem>().Where(i => allowDrives || i.Kind != FileItemKind.Drive).ToList();

    // ---- ファイル操作 ----

    private string? _pendingSelect; // 次の再列挙で選択する項目

    private void CopySelection()
    {
        if (InvokeOnSelection("copy")) StatusText.Text = $"{ActiveList.SelectedItems.Count:N0} 個の項目をコピーしました";
    }

    private void CutSelection()
    {
        if (InvokeOnSelection("cut")) StatusText.Text = $"{ActiveList.SelectedItems.Count:N0} 個の項目を切り取りました";
    }

    /// <summary>ごみ箱へ（元に戻せる）。Shift 併用の完全削除とシェルの場所はシェルに任せる。</summary>
    private void DeleteSelection()
    {
        if (!TryDelete(SelectedFileItems().Select(i => i.FullPath).ToList())) InvokeOnSelection("delete");
    }

    // ---- ツールバーのボタン ----

    private void Cut_Click(object sender, RoutedEventArgs e) => CutSelection();
    private void Copy_Click(object sender, RoutedEventArgs e) => CopySelection();
    private void Paste_Click(object sender, RoutedEventArgs e) => _ = PasteAsync();
    private void Rename_Click(object sender, RoutedEventArgs e) => BeginRename(ActiveList.SelectedItem as FileItem);
    private void Delete_Click(object sender, RoutedEventArgs e) => DeleteSelection();

    /// <summary>選択に応じて、切り取り・コピー・名前の変更・削除ボタンの有効／無効を切り替える。</summary>
    private void UpdateToolbarState()
    {
        var count = SelectedFileItems().Count;
        CutButton.IsEnabled = CopyButton.IsEnabled = DeleteButton.IsEnabled = count > 0;
        RenameButton.IsEnabled = count == 1;
    }

    /// <summary>ごみ箱へ送る（元に戻せる）。Shift 併用・シェルの場所・空の指定はシェルに任せるので false を返す。</summary>
    internal bool TryDelete(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || IsKeyDown(VirtualKey.Shift)) return false;
        if (paths.Any(ShellNamespace.IsShellPath)) return false;
        _ = DeleteAsync(paths);
        return true;
    }

    private async Task DeleteAsync(IReadOnlyList<string> paths)
    {
        try
        {
            await FileOperations.DeleteAsync(Hwnd, paths);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"削除できません: {ex.Message}";
        }
        await RefreshInPlaceAsync();
        if (IsTidyResult(CurrentPath)) PruneTidyResult(); // 整頓の結果の一覧は、消えたものを外す
    }

    private bool InvokeOnSelection(string verb, bool allowDrives = false)
    {
        var items = SelectedFileItems(allowDrives);
        if (items.Count == 0) return false;
        return ShellContextMenu.InvokeVerb(Hwnd, items.Select(i => i.FullPath).ToList(), verb);
    }

    private async Task PasteAsync()
    {
        if (IsVirtual(CurrentPath)) return;
        var clip = FileOperations.ReadClipboardFiles(Hwnd);
        if (clip is null) return;

        var (paths, isCut) = clip.Value;
        var destination = CurrentPath;
        try
        {
            if (isCut)
            {
                await FileOperations.MoveAsync(Hwnd, paths, destination);
                FileOperations.ClearClipboard(Hwnd); // 切り取り→貼り付けは 1 回きり（エクスプローラーと同じ）
            }
            else
            {
                await FileOperations.CopyAsync(Hwnd, paths, destination);
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"貼り付けできません: {ex.Message}";
        }
    }

    private Task NewFolderAsync() => NewItemAsync("folder");

    private void NewItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string kind }) _ = NewItemAsync(kind);
    }

    /// <summary>新規作成（folder / txt / md）。作ったらそのまま名前の変更に入る。</summary>
    private async Task NewItemAsync(string kind)
    {
        if (IsVirtual(CurrentPath) || ShellNamespace.IsShellPath(CurrentPath)) return;

        var (baseName, extension, what) = kind switch
        {
            "txt" => ("新しいテキスト ドキュメント", ".txt", "テキスト ドキュメント"),
            "md" => ("新しい Markdown ドキュメント", ".md", "Markdown ドキュメント"),
            _ => ("新しいフォルダー", "", "フォルダー"),
        };

        var name = baseName + extension;
        for (var n = 2; Path.Exists(Path.Combine(CurrentPath, name)); n++)
        {
            name = $"{baseName} ({n}){extension}";
        }

        var path = Path.Combine(CurrentPath, name);
        try
        {
            if (kind == "folder")
            {
                Directory.CreateDirectory(path);
            }
            else
            {
                using (new FileStream(path, FileMode.CreateNew, FileAccess.Write)) { }
            }
            FileOperations.RecordCreated(path, $"{what}の作成");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"{what}を作成できません: {ex.Message}";
            return;
        }

        await RefreshInPlaceAsync();
        var item = _items.FirstOrDefault(i => string.Equals(i.FullPath, path, StringComparison.OrdinalIgnoreCase));
        if (item is not null)
        {
            SelectOnly(item);
            BeginRename(item);
        }
    }

    private void SelectOnly(FileItem item)
    {
        ActiveList.SelectedItems.Clear();
        ActiveList.SelectedItem = item;
        ActiveList.ScrollIntoView(item);
    }

    // ---- 名前の変更（一覧の中で直接編集） ----

    private void BeginRename(FileItem? item)
    {
        if (item is null || item.Kind == FileItemKind.Drive || item.IsRenaming) return;

        ActiveList.ScrollIntoView(item);
        item.IsRenaming = true;

        // テンプレートのテキストボックスが表示されてからフォーカスする
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (ActiveList.ContainerFromItem(item) is not DependencyObject container) return;
            var box = FindDescendant<TextBox>(container);
            if (box is null) return;

            // 拡張子を隠しているときは基本名だけを編集する（確定時に拡張子を付け直す）
            box.Text = item.DisplayName;
            box.Focus(FocusState.Programmatic);
            // ファイルは拡張子を除いた部分だけを選択する（エクスプローラーと同じ）
            box.Select(0, box.Text.Length - (FileItem.HideExtensions ? 0 : item.ExtensionLength));
        });
    }

    private void RenameBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not TextBox { DataContext: FileItem item } box) return;

        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            _ = CommitRenameAsync(box, item);
            ActiveList.Focus(FocusState.Programmatic);
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            item.IsRenaming = false;
            ActiveList.Focus(FocusState.Programmatic);
        }
    }

    private void RenameBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: FileItem item } box) _ = CommitRenameAsync(box, item);
    }

    private async Task CommitRenameAsync(TextBox box, FileItem item)
    {
        if (!item.IsRenaming) return; // Enter の後の LostFocus などで二重に呼ばれる
        item.IsRenaming = false;

        var typed = box.Text.Trim();
        if (typed.Length == 0) return;
        var name = FileItem.HideExtensions ? typed + item.Name[^item.ExtensionLength..] : typed; // 隠している拡張子は保つ
        if (name == item.Name) return;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            StatusText.Text = "ファイル名に次の文字は使えません: \\ / : * ? \" < > |";
            return;
        }

        _pendingSelect = Path.Combine(Path.GetDirectoryName(item.FullPath)!, name);
        try
        {
            await FileOperations.RenameAsync(Hwnd, item.FullPath, name);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"名前を変更できません: {ex.Message}";
        }
        await RefreshInPlaceAsync();
    }

    private static T? FindDescendant<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            if (FindDescendant<T>(child) is T found) return found;
        }
        return null;
    }

    // ---- ドラッグ＆ドロップ ----

    private List<string>? _draggingPaths;           // このタブから持ち出し中の項目
    private Task<List<string>>? _externalDragPaths; // 外部（エクスプローラー等）から持ち込まれた項目

    private void FileList_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        var all = e.Items.OfType<FileItem>().ToList();
        var items = all.Where(i => i.Kind != FileItemKind.Drive).ToList();
        if (items.Count == 0 && all.Count > 0 && all.All(i => i.Kind == FileItemKind.Drive))
        {
            // ドライブだけのドラッグは、お気に入りへの登録専用（移動・コピーはさせない）
            _draggingPaths = all.Select(i => i.FullPath).ToList();
            _draggingDrives = true;
            e.Data.RequestedOperation = DataPackageOperation.Link;
            e.Data.SetText(string.Join("\r\n", _draggingPaths));
            return;
        }
        if (items.Count == 0 || items.Any(i => i.IsRenaming))
        {
            e.Cancel = true;
            return;
        }

        var paths = items.Select(i => i.FullPath).ToList();
        _draggingPaths = paths;
        e.Data.RequestedOperation = DataPackageOperation.Copy | DataPackageOperation.Move | DataPackageOperation.Link;
        // エクスプローラーやデスクトップ、他のアプリへドロップできるようストレージ項目として渡す
        e.Data.SetDataProvider(StandardDataFormats.StorageItems, async request =>
        {
            var deferral = request.GetDeferral();
            try
            {
                var storageItems = new List<IStorageItem>();
                foreach (var path in paths)
                {
                    try
                    {
                        storageItems.Add(Directory.Exists(path)
                            ? await StorageFolder.GetFolderFromPathAsync(path)
                            : await StorageFile.GetFileFromPathAsync(path));
                    }
                    catch (Exception)
                    {
                        // 持ち出し中に消えた、スマホ内の項目などストレージ項目にできないもの
                    }
                }
                request.SetData(storageItems);
            }
            finally
            {
                deferral.Complete();
            }
        });
    }

    private bool _draggingDrives; // ドライブだけを持ち出し中（お気に入りの見出しにだけ落とせる）

    private void FileList_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        _draggingPaths = null;
        _draggingDrives = false;
    }

    private void FileList_DragLeave(object sender, DragEventArgs e) => _externalDragPaths = null;


    private async void FileList_DragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = DataPackageOperation.None;
        if (_draggingDrives)
        {
            // ドライブはお気に入りの見出しにだけ落とせる
            if (ReferenceEquals(sender, NavTree)) await TryFavoriteDragOverAsync(e);
            return;
        }
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        if (ReferenceEquals(sender, NavTree) && await TryFavoriteDragOverAsync(e)) return; // お気に入りの見出しへ
        if (GetDropTarget(sender, e) is not (string targetPath, string targetName)) return;

        var deferral = e.GetDeferral();
        try
        {
            var sources = await GetDragSourcesAsync(e.DataView);
            var operation = ChooseOperation(e.Modifiers, e.DataView.RequestedOperation, sources, targetPath);
            e.AcceptedOperation = operation;
            if (operation != DataPackageOperation.None)
            {
                e.DragUIOverride.Caption = $"{(operation == DataPackageOperation.Move ? "移動" : "コピー")}先: {targetName}";
                e.DragUIOverride.IsCaptionVisible = true;
            }
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async void FileList_Drop(object sender, DragEventArgs e)
    {
        if (ReferenceEquals(sender, NavTree) && await TryFavoriteDropAsync(e)) return; // お気に入りの見出しへ
        if (_draggingDrives) return; // ドライブは移動・コピーさせない
        if (GetDropTarget(sender, e) is not (string targetPath, _)) return;

        List<string> sources;
        DataPackageOperation operation;
        var deferral = e.GetDeferral();
        try
        {
            sources = await GetDragSourcesAsync(e.DataView);
            operation = ChooseOperation(e.Modifiers, e.DataView.RequestedOperation, sources, targetPath);
            e.AcceptedOperation = operation;
        }
        finally
        {
            deferral.Complete();
            _externalDragPaths = null;
        }

        // ドラッグ元を待たせないよう、ドロップを完了させてから実行する
        try
        {
            if (operation == DataPackageOperation.Move)
            {
                await FileOperations.MoveAsync(Hwnd, sources, targetPath);
            }
            else if (operation == DataPackageOperation.Copy)
            {
                await FileOperations.CopyAsync(Hwnd, sources, targetPath);
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"{(operation == DataPackageOperation.Move ? "移動" : "コピー")}できません: {ex.Message}";
        }
    }

    private Task<List<string>> GetDragSourcesAsync(DataPackageView view)
    {
        if (_draggingPaths is not null) return Task.FromResult(_draggingPaths);
        return _externalDragPaths ??= ReadAsync();

        async Task<List<string>> ReadAsync()
        {
            try
            {
                var items = await view.GetStorageItemsAsync();
                return items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
            }
            catch
            {
                return new List<string>();
            }
        }
    }

    /// <summary>ドロップ先：フォルダー（ドライブ）の行の上ならそこ、それ以外は表示中のフォルダー。</summary>
    private (string Path, string Name)? GetDropTarget(object sender, DragEventArgs e)
    {
        if (ReferenceEquals(sender, NavTree)) return GetTreeDropTarget(e);

        // ドラッグ中の OriginalSource は一覧そのものになるので、ポインター位置から行を探す
        FileItem? item = null;
        if (XamlRoot?.Content is UIElement root)
        {
            var point = e.GetPosition(root);
            item = VisualTreeHelper.FindElementsInHostCoordinates(point, ActiveList)
                .OfType<SelectorItem>()
                .Select(c => c.Content as FileItem)
                .FirstOrDefault(i => i is not null);
        }
        if (item is { IsContainer: true } && (_draggingPaths is null || !_draggingPaths.Contains(item.FullPath, StringComparer.OrdinalIgnoreCase)))
        {
            return (item.FullPath, item.Name);
        }
        if (IsVirtual(CurrentPath)) return null;
        return (CurrentPath, IsRoot(CurrentPath) ? CurrentPath.TrimEnd('\\') : Path.GetFileName(CurrentPath));
    }

    /// <summary>エクスプローラーと同じ規則：Ctrl=コピー、Shift=移動、無指定なら同じドライブ内は移動・別ドライブはコピー。</summary>
    private static DataPackageOperation ChooseOperation(DragDropModifiers modifiers, DataPackageOperation allowed,
        IReadOnlyList<string> sources, string target)
    {
        if (sources.Count == 0) return DataPackageOperation.None;

        // エクスプローラーなど外部のアプリからのドラッグは、許可する操作が None で届く。
        // その場合は制限なしとして扱う（実際に使える操作は OLE がドラッグ元の許可と突き合わせる）
        if (allowed == DataPackageOperation.None) allowed = DataPackageOperation.Copy | DataPackageOperation.Move;

        var targetWithSep = Path.TrimEndingDirectorySeparator(target) + Path.DirectorySeparatorChar;
        foreach (var source in sources)
        {
            // 自分自身や自分の中へは入れられない
            var sourceWithSep = Path.TrimEndingDirectorySeparator(source) + Path.DirectorySeparatorChar;
            if (targetWithSep.StartsWith(sourceWithSep, StringComparison.OrdinalIgnoreCase)) return DataPackageOperation.None;
        }

        DataPackageOperation operation;
        if ((modifiers & DragDropModifiers.Control) != 0)
        {
            operation = DataPackageOperation.Copy;
        }
        else if ((modifiers & DragDropModifiers.Shift) != 0)
        {
            operation = DataPackageOperation.Move;
        }
        else
        {
            var sameDrive = sources.All(s => string.Equals(Path.GetPathRoot(s), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase));
            operation = sameDrive ? DataPackageOperation.Move : DataPackageOperation.Copy;
        }

        if (operation == DataPackageOperation.Move &&
            sources.All(s => string.Equals(Path.GetDirectoryName(s), Path.TrimEndingDirectorySeparator(target), StringComparison.OrdinalIgnoreCase)))
        {
            return DataPackageOperation.None; // 同じ場所への移動は何もしない
        }

        if ((allowed & operation) == 0)
        {
            var fallback = operation == DataPackageOperation.Move ? DataPackageOperation.Copy : DataPackageOperation.Move;
            return (allowed & fallback) != 0 ? fallback : DataPackageOperation.None;
        }
        return operation;
    }

    // ---- アイコン（画面に出た行だけ遅延取得） ----

    private const double IconSize = 20;

    private void FileList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not FileItem item) return;

        // 再利用された行にも、いまの列幅・表示を当てる
        if (sender == FileList && args.ItemContainer.ContentTemplateRoot is Grid row) ApplyRowColumns(row);
        if (sender == FileList) RequestContentType(item);

        RequestItemVisual(sender, item);
    }

    /// <summary>大・中アイコンはサムネイル、小アイコン・一覧・詳細は 16〜20px のアイコンを、まだなら取りに行く。</summary>
    private void RequestItemVisual(ListViewBase sender, FileItem item)
    {
        if (sender == FileGrid && _viewMode is ViewMode.Large or ViewMode.Medium)
        {
            if (item.ThumbnailRequested) return;
            item.ThumbnailRequested = true;
            _ = LoadThumbnailAsync(item);
            return;
        }

        if (item.Icon is not null || item.IconFailed) return;
        _ = LoadIconAsync(item);
    }

    /// <summary>「中身の種類」の列が出ているとき、表示された行のファイルの中身を判定する（結果は覚えるので 2 回目からは速い）。</summary>
    private void RequestContentType(FileItem item)
    {
        if (item.ContentTypeRequested || item.Kind != FileItemKind.File || ShellNamespace.IsShellPath(item.FullPath)) return;
        if (!ColumnLayout.IsVisible(ColumnLayout.All[^1])) return;

        item.ContentTypeRequested = true;
        _ = DetectContentTypeAsync(item);
    }

    private async Task DetectContentTypeAsync(FileItem item)
    {
        var type = await ContentTypes.DetectAsync(item.FullPath);
        if (type is null)
        {
            item.ContentTypeRequested = false; // 読めなかった。次に表示されたときにまた試す
            return;
        }

        item.ContentTypeText = type.DisplayText;
        ContentTypes.ScheduleSave();
    }

    /// <summary>列を出したとき、すでに描画されている行の判定を始める。</summary>
    private void RequestVisibleContentTypes()
    {
        if (FileList.ItemsPanelRoot is not Panel panel) return;
        foreach (var container in panel.Children.OfType<ListViewItem>())
        {
            if (container.Content is FileItem item) RequestContentType(item);
        }
    }

    /// <summary>シェルが白紙の汎用アイコンを返した種類は、拡張子の文字と分類の色の札に置き換える。拡張子で分類できないときは、中身の判定で色を決める。</summary>
    private void ApplyBadge(FileItem item)
    {
        if (item.BadgeRequested || item.Kind != FileItemKind.File || ShellNamespace.IsShellPath(item.FullPath)) return;
        item.BadgeRequested = true;

        var extension = Path.GetExtension(item.Name);
        var text = extension.Length > 1 ? extension[1..].ToUpperInvariant() : "?";
        if (text.Length > 5) text = text[..4] + "…";
        var (key, label) = FileCategories.Of(extension);
        item.SetBadge(text, FileCategories.ColorOf(key));
        if (label == "その他") _ = RefineBadgeAsync(item, text);
    }
    private static async Task RefineBadgeAsync(FileItem item, string text)
    {
        var type = await ContentTypes.DetectAsync(item.FullPath);
        if (type is null || type.IsUnknown || type.Score < ExtensionMismatchFinder.MinScore) return;
        var (key, _) = FileCategories.OfGroup(type.Group);
        item.SetBadge(text, FileCategories.ColorOf(key));
        item.ContentTypeText = type.DisplayText;
        ContentTypes.ScheduleSave();
    }

    private const double ThumbnailSize = 96;

    private async Task LoadThumbnailAsync(FileItem item)
    {
        var scale = XamlRoot?.RasterizationScale ?? 1.0;
        var pixelSize = (int)Math.Round(ThumbnailSize * scale);
        try
        {
            var (thumbnail, generic) = await IconProvider.GetThumbnailWithGenericAsync(item.FullPath, pixelSize, _thumbnailCts.Token);
            if (thumbnail is null)
            {
                item.IconFailed = true;
            }
            else
            {
                item.Thumbnail = thumbnail;
                if (generic) ApplyBadge(item);
            }
        }
        catch (OperationCanceledException)
        {
            item.ThumbnailRequested = false; // 別フォルダーへ移動した。戻ってきたら取り直す
        }
    }

    private async Task LoadIconAsync(FileItem item)
    {
        var scale = XamlRoot?.RasterizationScale ?? 1.0;
        var pixelSize = (int)Math.Round(IconSize * scale);
        var icon = await IconProvider.GetAsync(item, pixelSize);
        if (icon is null)
        {
            item.IconFailed = true;
        }
        else
        {
            item.Icon = icon;
            if (IconProvider.IsGenericIcon(item, pixelSize)) ApplyBadge(item);
        }
    }

    // ---- 右クリックメニュー ----

    /// <summary>履歴の右クリック：開く・お気に入りに追加・履歴から外す・すべて消す（項目が無ければ「すべて消す」だけ）。</summary>
    private void ShowHistoryMenu(List<FileItem>? selection, UIElement root, Point position)
    {
        var menu = new MenuFlyout();
        if (selection is { Count: > 0 })
        {
            if (selection.Count == 1)
            {
                var item = selection[0];
                var open = new MenuFlyoutItem { Text = "開く" };
                open.Click += (_, _) => Navigate(item.FullPath);
                var favorite = new MenuFlyoutItem
                {
                    Text = Favorites.Contains(item.FullPath) ? "お気に入りから外す" : "お気に入りに追加",
                };
                favorite.Click += (_, _) =>
                {
                    if (Favorites.Contains(item.FullPath)) Favorites.Remove(item.FullPath);
                    else Favorites.Add(item.FullPath);
                };
                menu.Items.Add(open);
                menu.Items.Add(favorite);
                menu.Items.Add(new MenuFlyoutSeparator());
            }
            var remove = new MenuFlyoutItem { Text = "履歴から外す" };
            remove.Click += (_, _) =>
            {
                foreach (var i in selection) FolderHistory.Remove(i.FullPath);
                _ = LoadAsync();
            };
            menu.Items.Add(remove);
        }
        var clear = new MenuFlyoutItem { Text = "履歴をすべて消す", IsEnabled = FolderHistory.Entries.Count > 0 };
        clear.Click += (_, _) =>
        {
            FolderHistory.Clear();
            _ = LoadAsync();
        };
        menu.Items.Add(clear);
        menu.ShowAt((FrameworkElement)root, new FlyoutShowOptions { Position = position });
    }

    // ---- お気に入り ----

    /// <summary>お気に入りにできるのは実在の通常フォルダーだけ（PC・履歴・スマホなどは不可）。</summary>
    private bool CanFavorite => !IsVirtual(CurrentPath) && !ShellNamespace.IsShellPath(CurrentPath);

    private void ToggleFavorite()
    {
        if (!CanFavorite) return;
        if (Favorites.Contains(CurrentPath)) Favorites.Remove(CurrentPath);
        else Favorites.Add(CurrentPath);
        // Changed で全タブのツリーとボタンが更新される
    }

    private void Favorite_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs a)
    {
        ToggleFavorite();
        a.Handled = true;
    }

    private void FileList_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        args.Handled = true;

        var clicked = FindItem(args.OriginalSource as DependencyObject);
        var root = XamlRoot?.Content;
        if (root is null) return;

        // 表示位置（DIP、ウィンドウ内容の左上基準）
        Point position;
        if (args.TryGetPosition(root, out var p))
        {
            position = p; // マウス
        }
        else
        {
            // キーボード（アプリケーションキー / Shift+F10）：フォーカス項目の下に出す
            var focused = clicked ?? ActiveList.SelectedItem as FileItem;
            var container = focused is null ? null : ActiveList.ContainerFromItem(focused) as UIElement;
            var anchor = container ?? ActiveList;
            position = anchor.TransformToVisual(root).TransformPoint(new Point(32, container is null ? 8 : container.ActualSize.Y));
            clicked = focused;
        }

        var hwnd = Win32Interop.GetWindowFromWindowId(XamlRoot!.ContentIslandEnvironment.AppWindowId);
        var screen = ToScreen(hwnd, position, XamlRoot.RasterizationScale);
        var extended = (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;

        if (clicked is null)
        {
            // 空白部分：選択を外して背景メニュー
            ActiveList.SelectedItems.Clear();
            if (CurrentPath == HistoryPath)
            {
                ShowHistoryMenu(null, root, position);
                return;
            }
            if (IsTidyResult(CurrentPath)) return; // 整頓の結果の一覧に背景メニューは無い
            ShellContextMenu.ShowForBackground(hwnd,
                CurrentPath == ComputerPath ? ShellContextMenu.ComputerFolder : CurrentPath,
                screen.X, screen.Y, extended);
            return;
        }

        // エクスプローラーと同じく、未選択の項目を右クリックしたらその項目だけを選択する
        if (!ActiveList.SelectedItems.Contains(clicked))
        {
            ActiveList.SelectedItems.Clear();
            ActiveList.SelectedItem = clicked;
        }

        var selection = ActiveList.SelectedItems.OfType<FileItem>().ToList();
        if (CurrentPath == HistoryPath)
        {
            ShowHistoryMenu(selection, root, position);
            return;
        }
        ShellContextMenu.ShowForItems(hwnd, selection.Select(i => i.FullPath).ToList(), screen.X, screen.Y, extended,
            verb =>
            {
                if (verb.Equals("rename", StringComparison.OrdinalIgnoreCase))
                {
                    BeginRename(clicked);
                    return true;
                }
                if (verb.Equals("delete", StringComparison.OrdinalIgnoreCase) && selection.All(i => i.Kind != FileItemKind.Drive) &&
                    TryDelete(selection.Select(i => i.FullPath).ToList()))
                {
                    return true;
                }
                // フォルダーを「開く」はエクスプローラーではなくこのタブで開く
                if (selection.Count == 1 && selection[0].IsContainer &&
                    (verb.Equals("open", StringComparison.OrdinalIgnoreCase) || verb.Equals("explore", StringComparison.OrdinalIgnoreCase)))
                {
                    Navigate(selection[0].FullPath);
                    return true;
                }
                return false;
            });
    }

    private static FileItem? FindItem(DependencyObject? element)
    {
        for (; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is SelectorItem { Content: FileItem item }) return item;
            if (element is ListViewBase) return null;
        }
        return null;
    }

    private static (int X, int Y) ToScreen(IntPtr hwnd, Point dip, double scale)
    {
        var pt = new NativePoint { X = (int)Math.Round(dip.X * scale), Y = (int)Math.Round(dip.Y * scale) };
        ClientToScreen(hwnd, ref pt);
        return (pt.X, pt.Y);
    }

    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref NativePoint lpPoint);

    private void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateToolbarState();
        UpdateStatus();
        _ = UpdatePreviewAsync();
    }

    // ---- プレビュー ウィンドウ ----

    private bool _previewVisible;
    private CancellationTokenSource? _previewCts;

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico", ".jfif",
    };

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".log", ".csv", ".tsv", ".json", ".xml", ".yaml", ".yml", ".ini", ".cfg", ".conf", ".config",
        ".cs", ".xaml", ".csproj", ".sln", ".props", ".targets", ".js", ".ts", ".tsx", ".jsx", ".mjs", ".py", ".rb",
        ".go", ".rs", ".java", ".kt", ".c", ".h", ".cpp", ".hpp", ".html", ".htm", ".css", ".scss", ".ps1", ".psm1",
        ".bat", ".cmd", ".sh", ".sql", ".toml", ".gitignore", ".editorconfig", ".manifest", ".reg", ".vue", ".svelte",
    };

    private const int PreviewTextLimit = 64 * 1024;
    private const long PreviewImageLimit = 30L * 1024 * 1024;      // これより大きい画像はデコードしない
    private const long PreviewShellLimit = 1024L * 1024 * 1024;    // これより大きいファイルはシェルのサムネイルに渡さない

    private void PreviewToggle_Click(object sender, RoutedEventArgs e) => SetPreviewVisible(PreviewToggle.IsChecked == true);

    private void PreviewToggle_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs a)
    {
        SetPreviewVisible(!_previewVisible);
        a.Handled = true;
    }

    private void SetPreviewVisible(bool visible)
    {
        _previewVisible = visible;
        ApplyPreviewVisibility();
        AppSettings.Current.PreviewPane = visible;
        AppSettings.Current.Save();
        _ = UpdatePreviewAsync();
    }

    private void ApplyPreviewVisibility()
    {
        PreviewColumn.Width = new GridLength(_previewVisible ? 360 : 0);
        PreviewPane.Visibility = _previewVisible ? Visibility.Visible : Visibility.Collapsed;
        PreviewToggle.IsChecked = _previewVisible;
    }

    /// <summary>プレビューの画像を入れ替える。無いときは場所を空けない。</summary>
    private void SetPreviewInfo(string text)
    {
        PreviewInfo.Text = text;
        PreviewInfo.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetPreviewImage(Microsoft.UI.Xaml.Media.ImageSource? source)
    {
        PreviewImage.Source = source;
        PreviewImage.Visibility = source is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task UpdatePreviewAsync()
    {
        _previewCts?.Cancel();
        if (!_previewVisible) return;

        var cts = new CancellationTokenSource();
        _previewCts = cts;
        try
        {
            await Task.Delay(120, cts.Token); // 矢印キーで連続して選択を動かしたときに無駄に読まない
        }
        catch (OperationCanceledException)
        {
            return;
        }

        SetPreviewImage(null);
        PreviewText.Text = "";
        PreviewTextCard.Visibility = Visibility.Collapsed;
        PreviewMismatchBar.Visibility = PreviewContentType.Visibility = Visibility.Collapsed;
        PreviewFileName.Visibility = Visibility.Collapsed;
        PreviewFacts.Children.Clear();
        PreviewRenameHost.Children.Clear();
        SetPreviewInfo("");
        _previewMismatch = null;

        var selected = ActiveList.SelectedItems.OfType<FileItem>().ToList();
        if (selected.Count == 0)
        {
            PreviewName.Text = FolderTitle;
            SetPreviewInfo($"{_items.Count:N0} 個の項目");
            return;
        }
        if (selected.Count > 1)
        {
            var total = selected.Where(i => i.Kind == FileItemKind.File).Sum(i => i.Size ?? 0);
            PreviewName.Text = $"{selected.Count:N0} 個の項目を選択";
            SetPreviewInfo(total > 0 ? $"合計 {FormatBytes(total)}" : "");
            return;
        }

        var item = selected[0];
        // 主役は「何のファイルか」。判定が届くまでは、登録上の種類を出す（フォルダー・ドライブは名前）
        var isFile = item.Kind == FileItemKind.File;
        PreviewName.Text = isFile && item.TypeName.Length > 0 ? item.TypeName : item.Name;
        if (isFile)
        {
            PreviewFileName.Text = item.Name;
            PreviewFileName.Visibility = Visibility.Visible;
        }
        if (isFile && item.Size is long size) AddFact("サイズ", size < 1024 ? $"{size:N0} バイト" : $"{FormatBytes(size)}（{size:N0} バイト）");
        if (item.Kind == FileItemKind.Drive && item.Size is long free) AddFact("空き領域", FormatBytes(free));
        if (item.Modified is DateTime modified) AddFact("更新日時", $"{modified:yyyy/MM/dd HH:mm:ss}");
        if (item.Location.Length > 0) AddFact("場所", Path.GetDirectoryName(item.FullPath) ?? "");
        var extension = Path.GetExtension(item.FullPath);
        try
        {
            var isShell = ShellNamespace.IsShellPath(item.FullPath);
            var isPlainFileEarly = !isShell && item.Kind == FileItemKind.File && MediaMetadata.Extensions.Contains(extension);
            if (!isShell && item.Kind == FileItemKind.File) _ = ShowContentTypeAsync(item, cts.Token);
            _ = ShowRenameSuggestionAsync(item, cts.Token);
            if (isPlainFileEarly) _ = ShowMediaMetadataAsync(item, cts.Token);
            // 安全のため、ネットから取得した印のあるファイルと巨大なファイルは、読み解く部品（サードパーティ製のシェル拡張を含む）に渡さない
            var isPlainFile = !isShell && item.Kind == FileItemKind.File;
            var untrusted = isPlainFile && await Task.Run(() => ZoneInfo.IsUntrusted(item.FullPath), cts.Token);
            if (isPlainFile && ImageExtensions.Contains(extension) && item.Size > PreviewImageLimit)
            {
                SetPreviewInfo($"画像が大きいため（{FormatBytes(PreviewImageLimit)} 超）、プレビューを出していません。");
                return;
            }
            if (!isShell && item.Kind == FileItemKind.File && ImageExtensions.Contains(extension) && await LoadPreviewImageAsync(item.FullPath, cts.Token))
            {
                return;
            }
            if (!isShell && item.Kind == FileItemKind.File && (TextExtensions.Contains(extension) || item.Size is 0))
            {
                var text = await Task.Run(() => ReadPreviewText(item.FullPath), cts.Token);
                if (cts.IsCancellationRequested) return;
                PreviewText.Text = text;
                PreviewTextCard.Visibility = Visibility.Visible;
                return;
            }

            if (!isShell && item.Kind == FileItemKind.File && ArchiveLister.IsArchive(extension))
            {
                var listing = await Task.Run(() => ArchiveLister.List(item.FullPath, ArchivePreviewLimit), cts.Token);
                if (cts.IsCancellationRequested) return;
                PreviewText.Text = listing is null ? "中身を読めません（壊れている、またはパスワード付きの可能性があります）" : FormatArchiveListing(listing);
                PreviewTextCard.Visibility = Visibility.Visible;
                return;
            }

            if (untrusted)
            {
                SetPreviewInfo("ネットから取得したファイルのため、プレビューを出していません（プロパティの「許可する」で解除できます）。");
                return;
            }
            if (isPlainFile && item.Size > PreviewShellLimit)
            {
                SetPreviewInfo($"ファイルが大きいため（{FormatBytes(PreviewShellLimit)} 超）、プレビューを出していません。");
                return;
            }
            // それ以外はシェルの大きいサムネイル（動画・PDF などはシェル拡張があれば中身が出る）
            var scale = XamlRoot?.RasterizationScale ?? 1.0;
            var thumbnail = await IconProvider.GetThumbnailAsync(item.FullPath, (int)Math.Round(256 * scale), cts.Token);
            if (!cts.IsCancellationRequested) SetPreviewImage(thumbnail);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!cts.IsCancellationRequested) PreviewText.Text = $"プレビューできません: {ex.Message}";
        }
    }

    private const int ArchivePreviewLimit = 300;

    /// <summary>zip の中身: 「N 個のファイル（展開後 X）」と、パス・サイズの一覧。</summary>
    private static string FormatArchiveListing(ArchiveListing listing)
    {
        if (listing.Entries.Count == 0) return "空の zip です";
        var lines = new List<string> { $"含まれるファイル: {listing.TotalFiles:N0} 個（展開後 {FormatBytes(listing.TotalSize)}）", "" };
        foreach (var e in listing.Entries)
        {
            lines.Add(e.IsFolder ? e.Path + "\\" : $"{e.Path}  ({FormatBytes(e.Size)})");
        }
        if (listing.Truncated) lines.Add($"… 先頭の {listing.Entries.Count:N0} 項目だけ表示しています");
        return string.Join("\n", lines);
    }

    /// <summary>写真・動画の撮影日時・カメラ・露出・位置情報などを、読めたものだけ足す（純粋な .NET のライブラリで読む。シェル拡張は通さない）。</summary>
    private async Task ShowMediaMetadataAsync(FileItem item, CancellationToken token)
    {
        var info = await Task.Run(() => MediaMetadata.Read(item.FullPath), token);
        if (info is null || token.IsCancellationRequested) return;
        foreach (var (label, value) in info.Facts) AddFact(label, value);
        if (info.Gps is var (lat, lon))
        {
            // 市区町村名は同梱のデータで引く（通信しない）。引けない場所（海上・国外）は座標だけ
            if (GeoPlaces.Describe(lat, lon) is { } place) AddFact("撮影地", place);
            AddFact("位置情報", $"{lat:0.0000}, {lon:0.0000}");
        }
        if (info.Generation is { } gen) AddFact("画像のテキスト情報", gen.Length > 400 ? gen[..400] + "…" : gen);
    }

    /// <summary>ラベル（小さく灰色）と値（大きく太く）の組をプレビューに足す。</summary>
    private void AddFact(string label, string value)
    {
        var secondary = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        var pair = new StackPanel { Spacing = 1 };
        pair.Children.Add(new TextBlock { Text = label, FontSize = 13, Foreground = secondary });
        pair.Children.Add(new TextBlock { Text = value, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        PreviewFacts.Children.Add(pair);
    }

    /// <summary>長い名前は、先頭と末尾（拡張子つき）を残して中間を「…」にする。</summary>
    private static string MiddleEllipsis(string name, int max)
    {
        if (name.Length <= max) return name;
        var tail = Math.Min(Path.GetExtension(name).Length + 8, (max - 1) / 2);
        return name[..(max - 1 - tail)] + "…" + name[^tail..];
    }

    private ExtensionMismatch? _previewMismatch;

    /// <summary>プレビューに「何のファイルか」（中身から判定した種類）を出し、拡張子と食い違うときは直す提案を出す。</summary>
    private async Task ShowContentTypeAsync(FileItem item, CancellationToken token)
    {
        var type = await ContentTypes.DetectAsync(item.FullPath);
        if (type is null || token.IsCancellationRequested) return;

        // 見出しを、中身から判定した種類にする。説明と MIME は 1 つにまとめてポイントすると出す
        if (!type.IsUnknown && type.Score >= ExtensionMismatchFinder.MinScore) // 自信がないときは、見出しを断定しない（登録上の種類のまま）
        {
            PreviewName.Text = type.DisplayText;
            var detail = string.Join(" · ", new[] { type.Description, type.MimeType }.Where(s => s.Length > 0));
            ToolTipService.SetToolTip(PreviewName, detail.Length > 0 ? detail : null);
        }
        item.ContentTypeText = type.DisplayText;

        var mismatch = ExtensionMismatchFinder.Check(new FileInfo(item.FullPath), type);
        _previewMismatch = mismatch;
        PreviewMismatchBar.Visibility = PreviewContentType.Visibility = mismatch is null ? Visibility.Collapsed : Visibility.Visible;
        if (mismatch is not null)
        {
            var ext = Path.GetExtension(item.Name);
            PreviewMismatchBar.Title = "拡張子と中身が違います";
            PreviewMismatchBar.Message = $"拡張子は {ext} ですが、中身は {type.DisplayText} のようです。" +
                (mismatch.Problem is null ? $" 「{mismatch.NewName}」に直せます。" : $" ただし直した名前は使えません（{mismatch.Problem}）。");
            PreviewFixButton.Content = $".{mismatch.NewExtension} に直す";
            PreviewFixButton.IsEnabled = mismatch.Problem is null;
        }
        ContentTypes.ScheduleSave();
    }

    private async void PreviewFix_Click(object sender, RoutedEventArgs e)
    {
        if (_previewMismatch is not { Problem: null } m) return;
        PreviewFixButton.IsEnabled = false;
        try
        {
            await FileOperations.RenameManyAsync(Hwnd, [(m.File.FullName, m.NewName)], "拡張子の修正");
        }
        catch (Exception ex)
        {
            StatusText.Text = $"拡張子を直せません: {ex.Message}";
        }
        _previewMismatch = null;
        _ = UpdatePreviewAsync();
    }

    private async Task<bool> LoadPreviewImageAsync(string path, CancellationToken token)
    {
        var scale = XamlRoot?.RasterizationScale ?? 1.0;
        var bitmap = new BitmapImage { DecodePixelWidth = (int)Math.Round(640 * scale) }; // 大きな写真も縮小して読む
        try
        {
            using var stream = File.OpenRead(path);
            await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false; // 対応していない形式はサムネイルに任せる
        }
        if (token.IsCancellationRequested) return true;
        SetPreviewImage(bitmap);
        return true;
    }

    /// <summary>先頭 64KB を読む。UTF-8 として不正なら Shift_JIS とみなす。</summary>
    private static string ReadPreviewText(string path)
    {
        byte[] bytes;
        using (var stream = File.OpenRead(path))
        {
            bytes = new byte[Math.Min(stream.Length, PreviewTextLimit)];
            stream.ReadExactly(bytes);
        }
        var truncated = new FileInfo(path).Length > PreviewTextLimit;

        string text;
        if (bytes.Length >= 2 && (bytes[0] == 0xFF && bytes[1] == 0xFE || bytes[0] == 0xFE && bytes[1] == 0xFF))
        {
            text = new StreamReader(new MemoryStream(bytes), detectEncodingFromByteOrderMarks: true).ReadToEnd();
        }
        else
        {
            text = TryDecodeUtf8(bytes, truncated) ?? Encoding.GetEncoding(932).GetString(bytes);
        }
        if (text.Contains('\0')) return "（バイナリ ファイルのためプレビューできません）";
        return truncated ? text + "\n\n…（先頭 64 KB のみ表示）" : text;
    }

    private static string? TryDecodeUtf8(byte[] bytes, bool truncated)
    {
        var utf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
        // 途中で切った場合は末尾の文字が欠けている可能性があるので最大 3 バイト削って試す
        for (var cut = 0; cut <= (truncated ? 3 : 0) && cut < bytes.Length; cut++)
        {
            try
            {
                var text = utf8.GetString(bytes, 0, bytes.Length - cut);
                return text.Length > 0 && text[0] == '﻿' ? text[1..] : text;
            }
            catch (DecoderFallbackException)
            {
            }
        }
        return null;
    }

    private void Back_Click(object sender, RoutedEventArgs e) => GoBack();
    private void Forward_Click(object sender, RoutedEventArgs e) => GoForward();
    private void Up_Click(object sender, RoutedEventArgs e) => GoUp();
    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = LoadAsync();
    private void NewFolder_Click(SplitButton sender, SplitButtonClickEventArgs e) => _ = NewFolderAsync();

    private void Back_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs a) { GoBack(); a.Handled = true; }
    private void Forward_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs a) { GoForward(); a.Handled = true; }
    private void Up_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs a) { GoUp(); a.Handled = true; }
    private void Refresh_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs a) { _ = LoadAsync(); a.Handled = true; }
    private void Paste_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs a)
    {
        // アドレスバーや名前の変更中は文字の貼り付けとして扱う
        if (FocusManager.GetFocusedElement(XamlRoot) is TextBox) return;
        _ = PasteAsync();
        a.Handled = true;
    }

    private void Undo_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs a)
    {
        // テキスト入力中は文字の取り消しとして扱う
        if (FocusManager.GetFocusedElement(XamlRoot) is TextBox) return;
        _ = UndoAsync();
        a.Handled = true;
    }

    /// <summary>このアプリで行ったコピー・移動・名前変更・フォルダー作成を 1 件元に戻す（削除は対象外）。</summary>
    private async Task UndoAsync()
    {
        try
        {
            var label = await FileOperations.UndoAsync(Hwnd);
            StatusText.Text = label is null ? "元に戻せる操作がありません" : $"元に戻しました: {label}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"元に戻せません: {ex.Message}";
        }
        await RefreshInPlaceAsync();
    }

    private void NewFolder_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs a) { _ = NewFolderAsync(); a.Handled = true; }
    /// <summary>選択の切り替え（Ctrl+Shift+I）。選択している項目を外し、していない項目を選ぶ。</summary>
    private void InvertSelection_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs a)
    {
        a.Handled = true;
        if (AddressBox.Visibility == Visibility.Visible || SearchBox.FocusState != FocusState.Unfocused) return;
        var list = ActiveList;
        var selected = list.SelectedItems.ToHashSet();
        var items = list.Items.ToList();
        list.SelectedItems.Clear();
        foreach (var item in items)
        {
            if (!selected.Contains(item)) list.SelectedItems.Add(item);
        }
    }

    private void FocusAddress_Invoked(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs a) { BeginEditAddress(); a.Handled = true; }
}
