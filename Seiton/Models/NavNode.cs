using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Seiton.Models;

public enum NavNodeKind
{
    QuickAccess, // ホーム・デスクトップなど（ルートに並べるショートカット）
    Computer,    // PC
    Drive,
    Folder,
    Favorite,    // お気に入り（ルートに並べる）
    History,     // 履歴（最近開いたフォルダーの一覧。FolderView.HistoryPath）
    FavoriteHeader, // 「お気に入り」の見出し（押しても移動しない。ここへフォルダーをドロップして登録できる）
    FavoriteHint,   // お気に入りが 0 件のときの案内（同上）
    FavoriteEnd,    // お気に入りの区切り線（ほかの場所との区別。同上）
}

/// <summary>ナビゲーションペインのツリーの 1 ノード。子は展開したときに初めて読み込む。</summary>
public sealed class NavNode : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public required string Name { get; init; }

    /// <summary>フォルダーのパス。PC は空文字列（FolderView.ComputerPath）。</summary>
    public required string Path { get; init; }

    public required NavNodeKind Kind { get; init; }

    public NavNode? Parent { get; set; }

    public ObservableCollection<NavNode> Children { get; } = new();

    /// <summary>子を一度でも読み込んだか。</summary>
    public bool ChildrenLoaded { get; set; }

    private bool _hasUnrealizedChildren = true;

    /// <summary>まだ読み込んでいない子があるか（展開ボタン ▶ を出すかどうか）。</summary>
    public bool HasUnrealizedChildren
    {
        get => _hasUnrealizedChildren;
        set
        {
            if (_hasUnrealizedChildren == value) return;
            _hasUnrealizedChildren = value;
            Raise(nameof(HasUnrealizedChildren));
        }
    }

    private bool _isExpanded;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            Raise(nameof(IsExpanded));
        }
    }

    private ImageSource? _icon;

    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            _icon = value;
            Raise(nameof(Icon));
            Raise(nameof(GlyphVisibility));
        }
    }

    public bool IconRequested { get; set; }

    /// <summary>アイコンを取るパス（ネットワークの場所など、Path と別の項目から取りたいとき）。</summary>
    public string? IconPath { get; init; }

    public bool IsHidden { get; init; }

    /// <summary>お気に入りの見出しだけ使う。畳んでいるか。</summary>
    public bool Collapsed { get; init; }

    public double IconOpacity => IsHidden ? 0.5 : 1.0;

    /// <summary>お気に入りのフォルダーは少し字下げし、星の印を付けて、ほかの場所と区別する。</summary>
    public Thickness Indent => Kind is NavNodeKind.Favorite or NavNodeKind.FavoriteHint ? new Thickness(12, 0, 0, 0) : new Thickness(0);

    public Visibility StarVisibility => Kind == NavNodeKind.Favorite ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>区切り線の行は、アイコンと名前の代わりに線だけを出す。</summary>
    public Visibility LineVisibility => Kind == NavNodeKind.FavoriteEnd ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ContentVisibility => Kind == NavNodeKind.FavoriteEnd ? Visibility.Collapsed : Visibility.Visible;

    public string Glyph => Kind switch
    {
        NavNodeKind.FavoriteHeader => Collapsed ? "\uE76C" : "\uE70D", // 右向き／下向きの山形（押すと畳む・開く）
        NavNodeKind.FavoriteHint => "",   // ＋
        NavNodeKind.History => "",
        NavNodeKind.Computer => "",
        NavNodeKind.Drive => "",
        _ => "",
    };

    /// <summary>アイコン取得前（または失敗時）は代わりのフォントアイコンを出す。</summary>
    public Visibility GlyphVisibility => _icon is null ? Visibility.Visible : Visibility.Collapsed;

    public override string ToString() => Name;
}
