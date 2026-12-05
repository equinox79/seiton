namespace Seiton.Services;

/// <summary>履歴の 1 件（最近開いたフォルダー）。</summary>
public sealed class HistoryEntry
{
    public string Path { get; set; } = "";
    public DateTime Visited { get; set; }
}

/// <summary>
/// お気に入りのフォルダー。全タブで共有し、設定に保存する。ツリーの「お気に入り」に並ぶ。
/// </summary>
internal static class Favorites
{
    public static event Action? Changed;

    public static IReadOnlyList<string> Paths => AppSettings.Current.Favorites;

    private static bool Same(string a, string b) => string.Equals(
        System.IO.Path.TrimEndingDirectorySeparator(a), System.IO.Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    public static bool Contains(string path) => Paths.Any(p => Same(p, path));

    /// <summary>ツリーの「お気に入り」を畳んでいるか（全タブ共通。設定に保存する）。</summary>
    public static bool Collapsed
    {
        get => AppSettings.Current.FavoritesCollapsed;
        set
        {
            if (AppSettings.Current.FavoritesCollapsed == value) return;
            AppSettings.Current.FavoritesCollapsed = value;
            Commit();
        }
    }

    public static void Add(string path)
    {
        if (Contains(path)) return;
        AppSettings.Current.Favorites.Add(path);
        Commit();
    }

    public static void Remove(string path)
    {
        if (AppSettings.Current.Favorites.RemoveAll(p => Same(p, path)) > 0) Commit();
    }

    /// <summary>並べ替え。delta が -1 なら 1 つ上、+1 なら 1 つ下。</summary>
    public static void Move(string path, int delta)
    {
        var list = AppSettings.Current.Favorites;
        var index = list.FindIndex(p => Same(p, path));
        var to = index + delta;
        if (index < 0 || to < 0 || to >= list.Count) return;
        (list[index], list[to]) = (list[to], list[index]);
        Commit();
    }

    private static void Commit()
    {
        AppSettings.Current.Save();
        Changed?.Invoke();
    }
}

/// <summary>最近開いたフォルダー（新しい順、200 件まで）。全タブで共有し、設定に保存する。</summary>
internal static class FolderHistory
{
    public const int MaxCount = 200;

    public static event Action? Changed;

    public static IReadOnlyList<HistoryEntry> Entries => AppSettings.Current.History;

    /// <summary>フォルダーを開いたことを記録する。同じフォルダーは先頭へ移す。</summary>
    public static void Record(string path)
    {
        var list = AppSettings.Current.History;
        list.RemoveAll(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));
        list.Insert(0, new HistoryEntry { Path = path, Visited = DateTime.Now });
        if (list.Count > MaxCount) list.RemoveRange(MaxCount, list.Count - MaxCount);
        AppSettings.Current.Save();
        Changed?.Invoke();
    }

    public static void Remove(string path)
    {
        if (AppSettings.Current.History.RemoveAll(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase)) == 0) return;
        AppSettings.Current.Save();
        Changed?.Invoke();
    }

    public static void Clear()
    {
        AppSettings.Current.History.Clear();
        AppSettings.Current.Save();
        Changed?.Invoke();
    }
}
