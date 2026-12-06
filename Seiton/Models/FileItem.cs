using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Seiton.Models;

public enum FileItemKind
{
    Folder,
    File,
    Drive,
}

/// <summary>一覧に表示する 1 行分（フォルダー・ファイル・ドライブ）。</summary>
public sealed class FileItem : INotifyPropertyChanged
{
    private ImageSource? _icon;
    private bool _iconFailed;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>シェルから取得したアイコン。取得前は null。</summary>
    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            _icon = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
        }
    }

    private ImageSource? _thumbnail;

    /// <summary>大アイコン表示用のサムネイル（画像・動画などはプレビュー、それ以外は大きいアイコン）。</summary>
    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            _thumbnail = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
        }
    }

    /// <summary>サムネイルを要求済みか（重複要求を防ぐ）。</summary>
    public bool ThumbnailRequested { get; set; }

    /// <summary>アイコンを取得できなかったときは代わりのフォントアイコンを出す。</summary>
    public bool IconFailed
    {
        get => _iconFailed;
        set
        {
            _iconFailed = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GlyphVisibility)));
        }
    }

    // 汎用アイコンの代わりに出す「種類の札」（拡張子の文字と、分類の色）
    private string _badgeText = "";
    private SolidColorBrush? _badgeBrush;

    public bool BadgeRequested { get; set; }

    public string BadgeText => _badgeText;

    public SolidColorBrush? BadgeBrush => _badgeBrush;

    public Visibility BadgeVisibility => _badgeBrush is null ? Visibility.Collapsed : Visibility.Visible;

    public void SetBadge(string text, string colorHex)
    {
        _badgeText = text;
        var r = Convert.ToByte(colorHex.Substring(1, 2), 16);
        var g = Convert.ToByte(colorHex.Substring(3, 2), 16);
        var b = Convert.ToByte(colorHex.Substring(5, 2), 16);
        _badgeBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, r, g, b));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BadgeText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BadgeBrush)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BadgeVisibility)));
    }

    public Visibility GlyphVisibility => _iconFailed ? Visibility.Visible : Visibility.Collapsed;

    private bool _isRenaming;

    /// <summary>名前の変更中（一覧の中でテキストボックスを出す）。</summary>
    public bool IsRenaming
    {
        get => _isRenaming;
        set
        {
            _isRenaming = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NameVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RenameVisibility)));
        }
    }

    public Visibility NameVisibility => _isRenaming ? Visibility.Collapsed : Visibility.Visible;
    public Visibility RenameVisibility => _isRenaming ? Visibility.Visible : Visibility.Collapsed;

    public required string Name { get; init; }

    /// <summary>拡張子を隠すか（全タブ共通）。変えたら <see cref="NotifyDisplayNameChanged"/> で表示を更新する。</summary>
    public static bool HideExtensions { get; set; }

    /// <summary>ファイルの拡張子（"." を含む）の長さ。フォルダー・ドライブ・先頭だけが "." の名前（.gitignore など）は 0。</summary>
    public int ExtensionLength => Kind == FileItemKind.File && Name.LastIndexOf('.') is > 0 and var dot ? Name.Length - dot : 0;

    /// <summary>一覧に出す名前。拡張子を隠す設定のときは、ファイルの拡張子を除く。</summary>
    public string DisplayName => HideExtensions ? Name[..^ExtensionLength] : Name;

    public void NotifyDisplayNameChanged() =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
    public required string FullPath { get; init; }
    public required FileItemKind Kind { get; init; }
    public DateTime? Modified { get; init; }
    public DateTime? Created { get; init; }
    public long? Size { get; init; }
    public string TypeName { get; init; } = "";
    public bool IsHidden { get; init; }

    /// <summary>検索結果で、検索したフォルダーから見た場所（例: "写真\2024"）。通常は空。</summary>
    public string Location { get; init; } = "";

    /// <summary>「変更案」の列（名前の一括変更の画面だけ）。変わる行の新しい名前。</summary>
    public string Proposal { get; init; } = "";

    private string _contentTypeText = "";

    /// <summary>「中身の種類」の列。中身から判定した種類（例: 画像 (jpeg)）。判定前は空。</summary>
    public string ContentTypeText
    {
        get => _contentTypeText;
        set
        {
            _contentTypeText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ContentTypeText)));
        }
    }

    /// <summary>中身の判定を要求済みか（重複要求を防ぐ）。</summary>
    public bool ContentTypeRequested { get; set; }

    public Visibility LocationVisibility => Location.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public string ToolTipText => Location.Length > 0 ? FullPath : Name;

    public bool IsContainer => Kind != FileItemKind.File;

    public string Glyph => Kind switch
    {
        FileItemKind.Folder => "",
        FileItemKind.Drive => "",
        _ => "",
    };

    public double IconOpacity => IsHidden ? 0.5 : 1.0;

    public string ModifiedText => Modified?.ToString("yyyy/MM/dd HH:mm") ?? "";

    public string CreatedText => Created?.ToString("yyyy/MM/dd HH:mm") ?? "";

    /// <summary>拡張子（"." なし）。ファイル以外は空。「拡張子」の列と並べ替えに使う。</summary>
    public string ExtensionText => ExtensionLength > 0 ? Name[(Name.Length - ExtensionLength + 1)..] : "";

    /// <summary>エクスプローラーと同じく KB 単位（切り上げ）で表示する。</summary>
    public string SizeText => Size is not long s ? ""
        : Kind == FileItemKind.Drive ? $"空き {s / (1024.0 * 1024 * 1024):N1} GB"
        : $"{(s + 1023) / 1024:N0} KB";
}

/// <summary>パンくずリストの項目。</summary>
public sealed record Crumb(string Name, string Path)
{
    public override string ToString() => Name;
}
