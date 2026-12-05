namespace Seiton.Services;

/// <summary>
/// 詳細表示の列（どの列を出すか、幅）。全タブで共有し、AppSettings に保存する。
/// 名前の列は常に出す。どの列も幅を変えられ、最後の列より右は空き（エクスプローラーと同じ）。
/// </summary>
internal static class ColumnLayout
{
    /// <summary>「変更案」の列のキー。利用者が出し入れする列ではなく、名前の一括変更の画面のときだけ出す。</summary>
    public const string ProposalKey = "Proposal";

    /// <summary>「中身の種類」の列のキー。</summary>
    public const string DetectedKey = "Detected";

    public sealed record Info(string Key, string Title, double DefaultWidth, double MinWidth, bool DefaultVisible);

    /// <summary>左から並ぶ順。添え字がそのまま Grid の列番号になる。</summary>
    public static readonly IReadOnlyList<Info> All =
    [
        new("Name", "名前", 320, 120, true),
        new(ProposalKey, "変更案", 260, 120, false), // 名前の一括変更の画面だけに出す（FolderView が出し分ける）
        new("Modified", "更新日時", 152, 84, true),
        new("Created", "作成日時", 152, 84, false),
        new("Type", "種類", 182, 84, true),
        new("Size", "サイズ", 122, 72, true),
        new("Extension", "拡張子", 96, 72, false),
        new(DetectedKey, "中身の種類", 190, 84, false), // 中身を読んで判定する（表示されている行だけ）
    ];

    private static readonly Dictionary<string, double> s_widths = new(AppSettings.Current.ColumnWidths);
    private static readonly HashSet<string> s_visible = AppSettings.Current.VisibleColumns is { } saved
        ? new(saved)
        : new(All.Where(c => c.DefaultVisible).Select(c => c.Key));

    /// <summary>幅や表示が変わった。</summary>
    public static event Action? Changed;

    public static bool IsVisible(Info column) => column.Key == "Name" || s_visible.Contains(column.Key);

    /// <summary>列の幅（最小幅以上に丸める）。</summary>
    public static double WidthOf(Info column) =>
        Math.Max(column.MinWidth, s_widths.TryGetValue(column.Key, out var width) ? width : column.DefaultWidth);

    /// <summary>ドラッグ中に呼ぶ。保存は <see cref="Save"/> で行う。</summary>
    public static void SetWidth(Info column, double width)
    {
        s_widths[column.Key] = Math.Max(column.MinWidth, Math.Round(width));
        Changed?.Invoke();
    }

    public static void SetVisible(Info column, bool visible)
    {
        if (visible) s_visible.Add(column.Key); else s_visible.Remove(column.Key);
        Save();
        Changed?.Invoke();
    }

    public static void Save()
    {
        AppSettings.Current.ColumnWidths = new Dictionary<string, double>(s_widths);
        AppSettings.Current.VisibleColumns = s_visible.ToList();
        AppSettings.Current.Save();
    }
}
