namespace Seiton.Services;

/// <summary>起動時にどこを開くか。</summary>
internal enum StartupMode
{
    /// <summary>前回の続き（前回のタブを復元する）。</summary>
    Last,

    /// <summary>初期値（ユーザー フォルダーを 1 つ開く）。</summary>
    Default,

    /// <summary>指定したフォルダーを開く。</summary>
    Custom,
}

internal static class StartupPlan
{
    public static StartupMode Parse(string? text) =>
        Enum.TryParse<StartupMode>(text, out var mode) && Enum.IsDefined(mode) ? mode : StartupMode.Last;

    /// <summary>開くタブの場所と、選ぶタブの番号。存在しない場所は開かず、開くものが無ければユーザー フォルダーにする。</summary>
    /// <param name="computerPath">「PC」を表す場所（存在確認なしで開ける）。</param>
    public static (List<string> Paths, int Selected) Resolve(
        StartupMode mode, string? customFolder, IReadOnlyList<string> lastTabs, int lastSelected,
        string home, string computerPath, Func<string, bool> exists)
    {
        if (mode == StartupMode.Custom && !string.IsNullOrWhiteSpace(customFolder) && exists(customFolder))
        {
            return ([customFolder], 0);
        }

        if (mode == StartupMode.Last)
        {
            // 存在しなくなった場所は外す。選んでいたタブの番号は、外した分だけずらす
            var kept = new List<string>();
            var selected = 0;
            for (var i = 0; i < lastTabs.Count; i++)
            {
                if (lastTabs[i] != computerPath && !exists(lastTabs[i])) continue;
                if (i == lastSelected) selected = kept.Count;
                kept.Add(lastTabs[i]);
            }
            if (kept.Count > 0) return (kept, selected);
        }

        return ([home], 0);
    }
}
