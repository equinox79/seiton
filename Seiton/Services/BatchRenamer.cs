using System.Text.RegularExpressions;

namespace Seiton.Services;

internal enum RenameMode
{
    Replace,     // 文字を置き換える
    RemoveCopy,  // 「(1)」「- コピー」を取り除く
    DatePrefix,  // 先頭に更新日時を付ける
    Numbering,   // 名前を決めて連番にする
    Ai,          // 中身を読んで、ローカルの LLM が名前を考える（結果は AiNames に入る）
}

/// <param name="AiNames">Ai のとき、パス → LLM が考えた名前（拡張子なし）。値が null は「中身を読めない」、キーが無いのは「まだ考え中」。</param>
internal sealed record RenameOptions(RenameMode Mode, string Find = "", string Replacement = "", string BaseName = "",
    IReadOnlyDictionary<string, string?>? AiNames = null);

/// <summary>名前を変える対象 1 つ。</summary>
internal sealed record RenameTarget(string Path, bool IsFolder, DateTime Modified)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

/// <summary>1 つの名前変更の案。Problem があれば実行しない（理由を見せる）。</summary>
internal sealed record RenameProposal(RenameTarget Target, string NewName, string? Problem)
{
    public bool Changes => Problem is null && !string.Equals(NewName, Target.Name, StringComparison.Ordinal);
}

/// <summary>
/// 選んだファイル・フォルダーの新しい名前の案を作る。案を出すだけで、変えるのは利用者が確認してから。
/// 拡張子（ファイルのみ）は変えない。同じフォルダーの別の項目や、案どうしの名前がぶつかるもの、
/// 使えない文字を含むもの、空になるものは Problem を付けて実行の対象から外す。
/// </summary>
internal static class BatchRenamer
{
    // 「名前 (1)」「名前 - コピー」「name - Copy (2)」など、コピーで増えた名前
    private static readonly Regex CopySuffix = new(@"(\s*\(\d+\)|\s*-\s*(コピー|Copy)(\s*\(\d+\))?)+$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    // すでに先頭に日付（2026-12-04 や 20261204）がある
    private static readonly Regex LeadingDate = new(@"^\d{4}[-_.]?\d{2}[-_.]?\d{2}", RegexOptions.Compiled);

    public static List<RenameProposal> Plan(IReadOnlyList<RenameTarget> targets, RenameOptions options)
    {
        var digits = Math.Max(2, targets.Count.ToString().Length);
        var proposals = new List<(RenameTarget Target, string NewName, bool StemEmpty)>();
        for (var i = 0; i < targets.Count; i++)
        {
            var t = targets[i];
            var ext = t.IsFolder ? "" : Path.GetExtension(t.Name);
            var stem = t.IsFolder ? t.Name : Path.GetFileNameWithoutExtension(t.Name);
            var newStem = options.Mode switch
            {
                RenameMode.Replace => options.Find.Length == 0 ? stem : stem.Replace(options.Find, options.Replacement, StringComparison.OrdinalIgnoreCase),
                RenameMode.RemoveCopy => CopySuffix.Replace(stem, "").TrimEnd(),
                RenameMode.DatePrefix => LeadingDate.IsMatch(stem) ? stem : $"{t.Modified:yyyy-MM-dd}_{stem}",
                RenameMode.Numbering => options.BaseName.Length == 0 ? stem : $"{options.BaseName}_{(i + 1).ToString().PadLeft(digits, '0')}",
                RenameMode.Ai => options.AiNames is not null && options.AiNames.TryGetValue(t.Path, out var ai) && ai is not null ? ai : stem,
                _ => stem,
            };
            proposals.Add((t, newStem + ext, newStem.Trim().Length == 0));
        }

        // 同じ名前が複数の案に出ていないか、フォルダーにすでに無いかを調べる
        var result = new List<RenameProposal>();
        // 変わらない項目は数えない（それとぶつかる場合は「すでにある名前」として扱う）
        var newNames = proposals.Where(p => !string.Equals(p.NewName, p.Target.Name, StringComparison.Ordinal)).GroupBy(p => (Dir: Path.GetDirectoryName(p.Target.Path) ?? "", Name: p.NewName),
            new DirNameComparer()).ToDictionary(g => g.Key, g => g.Count(), new DirNameComparer());
        var existing = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var (target, newName, stemEmpty) in proposals)
        {
            var dir = Path.GetDirectoryName(target.Path) ?? "";
            string? problem = null;
            if (options.Mode == RenameMode.Ai && options.AiNames is not null && options.AiNames.TryGetValue(target.Path, out var aiName) && aiName is null) problem = "中身を読めません";
            else if (string.Equals(newName, target.Name, StringComparison.Ordinal)) problem = null; // 変わらない
            else if (stemEmpty || newName.All(c => c == '.' || char.IsWhiteSpace(c))) problem = "名前が空になります"; // 拡張子だけ（.txt）も空とみなす
            else if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) problem = "使えない文字が含まれます";
            else if (newNames[(dir, newName)] > 1) problem = "ほかの案と同じ名前になります";
            else
            {
                if (!existing.TryGetValue(dir, out var names))
                {
                    names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    try { foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos()) names.Add(e.Name); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    existing[dir] = names;
                }
                var caseOnly = string.Equals(newName, target.Name, StringComparison.OrdinalIgnoreCase);
                if (!caseOnly && names.Contains(newName)) problem = "同じ名前がすでにあります";
            }
            result.Add(new RenameProposal(target, newName, problem));
        }
        return result;
    }

    private sealed class DirNameComparer : IEqualityComparer<(string Dir, string Name)>
    {
        public bool Equals((string Dir, string Name) a, (string Dir, string Name) b) =>
            string.Equals(a.Dir, b.Dir, StringComparison.OrdinalIgnoreCase) && string.Equals(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Dir, string Name) k) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(k.Dir), StringComparer.OrdinalIgnoreCase.GetHashCode(k.Name));
    }
}
