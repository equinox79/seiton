namespace Seiton.Services;

/// <summary>振り分けの単位。</summary>
internal enum DateSortMode
{
    Year,   // 2026
    Month,  // 2026-12
}

/// <summary>1 つのファイルの行き先の案。</summary>
internal sealed record DateMove(FileInfo File, string FolderName)
{
    public string Destination(string root) => Path.Combine(root, FolderName);
}

/// <summary>
/// フォルダー直下のファイルを、更新日時の年（または年月）のフォルダーへ振り分ける案を作る。
/// 案を出すだけで、動かすのは利用者が確認してから。サブフォルダー、隠し・システム、リパース ポイント、
/// desktop.ini・Thumbs.db・.DS_Store には手を付けない。
/// </summary>
internal static class DateSorter
{
    private static readonly string[] Ignorable = ["desktop.ini", "Thumbs.db", ".DS_Store"];

    /// <param name="only">指定があれば、そのパスのファイルだけを対象にする（選択範囲）。</param>
    public static List<DateMove> Plan(string root, DateSortMode mode, ISet<string>? only = null)
    {
        var plan = new List<DateMove>();
        try
        {
            foreach (var file in new DirectoryInfo(root).EnumerateFiles())
            {
                if ((file.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;
                if (Ignorable.Contains(file.Name, StringComparer.OrdinalIgnoreCase)) continue;
                if (only is not null && !only.Contains(file.FullName)) continue;
                plan.Add(new DateMove(file, FolderName(file.LastWriteTime, mode)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 読めないフォルダーは案なし
        }
        plan.Sort((a, b) =>
        {
            var c = string.Compare(a.FolderName, b.FolderName, StringComparison.Ordinal);
            return c != 0 ? c : NativeMethods.LogicalComparer.Compare(a.File.Name, b.File.Name);
        });
        return plan;
    }

    public static string FolderName(DateTime date, DateSortMode mode) =>
        mode == DateSortMode.Year ? $"{date.Year:0000}" : $"{date.Year:0000}-{date.Month:00}";
}
