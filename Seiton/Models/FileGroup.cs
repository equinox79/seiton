using System.Collections.ObjectModel;
using System.ComponentModel;

namespace Seiton.Models;

/// <summary>
/// アイコン表示のグループ（見出し「MP4 ファイル - 6 項目」と、その下の項目）。
/// 畳んでいるときは項目を空にし、数だけを <see cref="Total"/> に持つ。
/// </summary>
public sealed class FileGroup : ObservableCollection<FileItem>
{
    public FileGroup(string key, string title)
    {
        Key = key;
        Title = title;
    }

    public string Key { get; }

    public string Title { get; set; }

    /// <summary>グループに属する項目の数（畳んでいても全部の数）。</summary>
    public int Total { get; private set; }

    public bool Collapsed { get; private set; }

    public string CountText => Total.ToString("N0");

    public string Header => $"{Title}  -  {Total} 項目";

    /// <summary>見出しの山形（開いている＝下向き、畳んでいる＝右向き）。</summary>
    public string Chevron => Collapsed ? "" : "";

    public void Update(string title, int total, bool collapsed)
    {
        if (Title == title && Total == total && Collapsed == collapsed) return;
        Title = title;
        Total = total;
        Collapsed = collapsed;
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Header)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Title)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(CountText)));
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Chevron)));
    }
}
