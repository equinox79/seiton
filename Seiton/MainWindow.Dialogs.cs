using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Seiton.Services;
using Windows.System;

namespace Seiton;

/// <summary>ダイアログ（起動時の設定・ショートカット一覧）。</summary>
public sealed partial class MainWindow
{
    private bool _dialogOpen;

    /// <summary>ダイアログを 1 つずつ出す（開いている間にもう一度押されても重ねない）。</summary>
    private async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        if (_dialogOpen) return ContentDialogResult.None;
        _dialogOpen = true;
        try
        {
            dialog.XamlRoot = Content.XamlRoot;
            return await dialog.ShowAsync();
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    // ---- ? でショートカット一覧 ----

    private void HookHelpKey()
    {
        // 一覧やボタンにフォーカスがあるときの「?」（Shift + /）と F1。文字を入力する欄では、そのまま入力させる
        Tabs.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            var isQuestion = e.Key == (VirtualKey)191 && IsShiftDown();
            if (!isQuestion && e.Key != VirtualKey.F1) return;
            if (Content.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is TextBox or AutoSuggestBox or RichEditBox or PasswordBox) return;
            e.Handled = true;
            _ = ShowShortcutsAsync();
        }), handledEventsToo: false);
    }

    private static bool IsShiftDown() =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;

    private static readonly (string Group, (string Keys, string What)[] Items)[] Shortcuts =
    [
        ("タブ",
        [
            ("Ctrl+T", "新しいタブ"),
            ("Ctrl+W", "タブを閉じる"),
            ("Ctrl+Shift+T", "閉じたタブを開く"),
            ("Ctrl+Tab / Ctrl+Shift+Tab", "次のタブ / 前のタブ"),
            ("Ctrl+1〜9", "番号のタブへ移動"),
        ]),
        ("移動",
        [
            ("Alt+← / Alt+→", "戻る / 進む（マウスの戻る・進むボタンも）"),
            ("Alt+↑ / Backspace", "上のフォルダーへ"),
            ("F4 / Ctrl+L / Alt+D", "アドレス欄を編集"),
            ("Ctrl+F / Ctrl+E", "検索"),
            ("F5", "更新（整頓の結果は探し直し）"),
            ("Enter", "開く"),
        ]),
        ("ファイル操作",
        [
            ("F2", "名前の変更"),
            ("Ctrl+C / Ctrl+X / Ctrl+V", "コピー / 切り取り / 貼り付け"),
            ("Delete", "ごみ箱へ"),
            ("Shift+Delete", "完全に削除（確認あり）"),
            ("Ctrl+Z", "元に戻す（コピー・移動・名前変更・削除・整頓）"),
            ("Ctrl+Shift+N", "新しいフォルダー"),
            ("Alt+Enter", "プロパティ"),
        ]),
        ("選択・表示",
        [
            ("Ctrl+A", "すべて選択"),
            ("Ctrl+Shift+I", "選択の切り替え"),
            ("Ctrl+Shift+2〜6", "表示形式（大・中・小アイコン、一覧、詳細）"),
            ("Alt+P", "プレビュー ウィンドウ"),
            ("Ctrl+D", "お気に入りに追加・解除"),
            ("? / F1", "このショートカット一覧"),
        ]),
    ];

    private async Task ShowShortcutsAsync()
    {
        var panel = new StackPanel { Spacing = 14 };
        foreach (var (group, items) in Shortcuts)
        {
            panel.Children.Add(new TextBlock { Text = group, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
            var grid = new Grid { ColumnSpacing = 16, RowSpacing = 4 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var i = 0; i < items.Length; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var keys = new TextBlock { Text = items[i].Keys, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas, MS Gothic"), FontSize = 13, TextWrapping = TextWrapping.Wrap };
                var what = new TextBlock { Text = items[i].What, TextWrapping = TextWrapping.Wrap };
                Grid.SetRow(keys, i);
                Grid.SetRow(what, i);
                Grid.SetColumn(what, 1);
                grid.Children.Add(keys);
                grid.Children.Add(what);
            }
            panel.Children.Add(grid);
        }

        await ShowDialogAsync(new ContentDialog
        {
            Title = "ショートカット一覧",
            Content = new ScrollViewer { Content = panel, MaxHeight = 520, Padding = new Thickness(0, 0, 16, 0) },
            CloseButtonText = "閉じる",
            DefaultButton = ContentDialogButton.Close,
        });
    }

    // ---- 起動時の設定 ----

    private async Task ShowStartupSettingsAsync()
    {
        var settings = AppSettings.Current;
        var mode = StartupPlan.Parse(settings.StartupMode);

        var last = new RadioButton { Content = "前回の続き（前回開いていたタブを復元）", IsChecked = mode == StartupMode.Last };
        var home = new RadioButton { Content = "初期値（ユーザー フォルダーを開く）", IsChecked = mode == StartupMode.Default };
        var custom = new RadioButton { Content = "その他（指定したフォルダーを開く）", IsChecked = mode == StartupMode.Custom };
        var folder = new TextBox { Text = settings.StartupFolder, PlaceholderText = "フォルダーのパス", IsEnabled = mode == StartupMode.Custom, MinWidth = 340 };
        var browse = new Button { Content = "参照…", IsEnabled = mode == StartupMode.Custom };
        custom.Checked += (_, _) => { folder.IsEnabled = true; browse.IsEnabled = true; };
        custom.Unchecked += (_, _) => { folder.IsEnabled = false; browse.IsEnabled = false; };

        browse.Click += async (_, _) =>
        {
            var picker = new Windows.Storage.Pickers.FolderPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder };
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            if (await picker.PickSingleFolderAsync() is { } picked) folder.Text = picked.Path;
        };

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(28, 0, 0, 0) };
        row.Children.Add(folder);
        row.Children.Add(browse);
        var message = new TextBlock { Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"], Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(last);
        panel.Children.Add(home);
        panel.Children.Add(custom);
        panel.Children.Add(row);
        panel.Children.Add(message);

        var dialog = new ContentDialog
        {
            Title = "起動時に開く場所",
            Content = panel,
            PrimaryButtonText = "保存",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PrimaryButtonClick += (_, e) =>
        {
            if (custom.IsChecked == true && !Directory.Exists(folder.Text.Trim()))
            {
                message.Text = "指定したフォルダーが見つかりません。";
                message.Visibility = Visibility.Visible;
                e.Cancel = true;
            }
        };

        if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;

        settings.StartupMode = (custom.IsChecked == true ? StartupMode.Custom : home.IsChecked == true ? StartupMode.Default : StartupMode.Last).ToString();
        if (custom.IsChecked == true) settings.StartupFolder = folder.Text.Trim();
        settings.Save();
    }
}

