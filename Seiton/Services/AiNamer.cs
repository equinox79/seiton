using System.Text.RegularExpressions;

namespace Seiton.Services;

/// <summary>
/// ファイルの中身を読んで、内容が分かる名前（拡張子なし）をローカルの LLM に考えてもらう。
/// 案を出すだけで、変えるかどうかは利用者が一覧で決める。中身を読めない形式は null（案なし）。
/// </summary>
internal static partial class AiNamer
{
    private const int ContentChars = 1500; // 読ませる量。多いほど遅い（CPU だけの PC では特に）
    private const int MaxNameChars = 60;

    /// <summary>新しい名前（拡張子なし）。読めない形式・案が作れなかったときは null。</summary>
    public static async Task<string?> SuggestAsync(string path, CancellationToken token)
    {
        var content = await Task.Run(() => ContentReader.Read(path, ContentChars), token);
        if (content is null) return null;

        var prompt =
            "次のファイルの内容を読み、内容がひと目で分かる日本語のファイル名を 1 つだけ答えてください。\n" +
            "規則:\n" +
            "- 30 文字以内。拡張子は付けない。\n" +
            "- 文書に発行日・作成日が書かれていれば、先頭にその日付を yyyy-MM-dd_ の形で付ける。書かれていなければ日付は付けない。\n" +
            "- 書類の種類（請求書・見積書・契約書・議事録・報告書・メモ・リストなど）と、会社名や団体名が分かれば入れる（個人名の羅列は入れない）。内容に書かれていないことは入れない。\n" +
            "- 元のファイル名は内容を表していないので、そのまま答えない。内容から付け直す。\n" +
            "- 名前の形: 日付_相手先_書類の種類や概要（分からない部分は省く）\n" +
            "- 説明・記号・引用符・改行は付けず、名前だけを答える。\n\n" +
            $"元のファイル名: {Path.GetFileNameWithoutExtension(path)}\n" +
            $"内容:\n{content}";

        var answer = await OllamaClient.GenerateAsync(prompt, maxTokens: 80, token);
        // 使える案が作れなかったときは、元の名前のまま（= 変更なし）にする。null は「中身を読めない」の意味なので使わない
        return DropUnsupportedDate(Clean(answer), content) ?? Path.GetFileNameWithoutExtension(path);
    }

    /// <summary>
    /// 先頭の日付（yyyy-MM-dd_）が、中身に実際に書かれているものでなければ外す。
    /// 小さなモデルは、書かれていない日付をそれらしく作ってしまうため、コードで裏を取る。
    /// </summary>
    internal static string? DropUnsupportedDate(string? name, string content)
    {
        if (name is null || DatePrefix().Match(name) is not { Success: true } m) return name;
        var y = int.Parse(m.Groups[1].Value);
        var mo = int.Parse(m.Groups[2].Value);
        var d = int.Parse(m.Groups[3].Value);

        string[] forms =
        [
            $"{y}年{mo}月{d}日", $"{y}年{mo:00}月{d:00}日",
            $"{y}-{mo:00}-{d:00}", $"{y}/{mo}/{d}", $"{y}/{mo:00}/{d:00}", $"{y}.{mo:00}.{d:00}", $"{y}{mo:00}{d:00}",
        ];
        if (forms.Any(f => content.Contains(f, StringComparison.Ordinal))) return name;

        var rest = name[m.Length..].TrimStart('_', '-', ' ');
        return rest.Length == 0 ? null : rest;
    }

    [GeneratedRegex(@"^(\d{4})-(\d{2})-(\d{2})[_ -]?")]
    private static partial Regex DatePrefix();

    /// <summary>答えをファイル名として使える形に整える。空・元と同じになる場合は null。</summary>
    internal static string? Clean(string answer)
    {
        var line = answer.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        line = line.Trim().Trim('"', '\'', '`', '「', '」', '『', '』', '*');
        line = Prefix().Replace(line, "");                           // 「ファイル名:」などの前置き
        line = TrailingExtension().Replace(line, "");               // 付けてきた拡張子（.pdf など）を落とす
        // ファイル名に使えない文字や「日付」「yyyy」のような書式の置き場所が混じる答えは、直さず捨てる
        if (line.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Placeholder().IsMatch(line)) return null;
        line = Underscores().Replace(line, "_").Trim('_', ' ').TrimEnd('.');
        if (line.Length > MaxNameChars) line = line[..MaxNameChars].TrimEnd();
        return line.Length == 0 ? null : line;
    }

    [GeneratedRegex(@"yyyy|XXXX|\d{4}-(XX|MM|mm)|日付|相手先|〇〇|○○", RegexOptions.IgnoreCase)]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"_{2,}")]
    private static partial Regex Underscores();

    [GeneratedRegex(@"\.[A-Za-z0-9]{1,5}$")]
    private static partial Regex TrailingExtension();

    [GeneratedRegex(@"^(ファイル名|名前|案|回答)\s*[:：]\s*")]
    private static partial Regex Prefix();
}
