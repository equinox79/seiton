using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Seiton.Services;

/// <summary>
/// ファイルの中身の冒頭（名前を考える材料）を文字で取り出す。読める形式は、
/// テキスト系（txt・md・csv・json など）と Office（docx・pptx・xlsx）。PDF・画像などは今のところ読めない（null）。
/// </summary>
internal static partial class ContentReader
{
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".csv", ".tsv", ".json", ".xml", ".html", ".htm", ".log", ".yaml", ".yml", ".ini", ".srt",
    };

    /// <summary>冒頭から最大 <paramref name="maxChars"/> 文字。読めない形式・空・失敗は null。</summary>
    public static string? Read(string path, int maxChars)
    {
        try
        {
            var ext = Path.GetExtension(path);
            string? text = null;
            if (TextExtensions.Contains(ext)) text = ReadText(path, maxChars * 4);
            else if (ext.Equals(".docx", StringComparison.OrdinalIgnoreCase)) text = ReadOffice(path, maxChars, "word/document.xml");
            else if (ext.Equals(".pptx", StringComparison.OrdinalIgnoreCase)) text = ReadOffice(path, maxChars, "ppt/slides/slide");
            else if (ext.Equals(".xlsx", StringComparison.OrdinalIgnoreCase)) text = ReadOffice(path, maxChars, "xl/sharedStrings.xml");
            if (text is null) return null;

            text = Whitespace().Replace(text, " ").Trim();
            if (text.Length == 0) return null;
            return text.Length > maxChars ? text[..maxChars] : text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>UTF-8（BOM があれば UTF-16 等）として読み、だめなら Shift_JIS として読む。</summary>
    private static string ReadText(string path, int maxBytes)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[maxBytes];
        var read = stream.Read(buffer, 0, buffer.Length);
        var bytes = buffer.AsSpan(0, read);

        if (bytes.StartsWith(new byte[] { 0xFF, 0xFE })) return Encoding.Unicode.GetString(bytes[2..]);
        if (bytes.StartsWith(new byte[] { 0xFE, 0xFF })) return Encoding.BigEndianUnicode.GetString(bytes[2..]);

        // 全部読めたなら、そのまま調べる。上限で切ったときだけ、文字の途中で切れた末尾（最大 3 バイト）を落として調べる
        var utf8 = new UTF8Encoding(false, true);
        var truncated = read == buffer.Length;
        for (var cut = 0; cut <= (truncated ? 3 : 0); cut++)
        {
            try { return utf8.GetString(bytes[..(read - cut)]).TrimStart('﻿'); }
            catch (DecoderFallbackException) { }
        }
        return Encoding.GetEncoding(932).GetString(bytes); // UTF-8 ではない：Shift_JIS（App で CodePages を登録済み）
    }

    /// <summary>zip（Office 文書）の中の XML から、タグを除いた文字を集める。<paramref name="entryPrefix"/> で始まる項目が対象。</summary>
    private static string? ReadOffice(string path, int maxChars, string entryPrefix)
    {
        using var zip = ZipFile.OpenRead(path);
        var text = new StringBuilder();
        foreach (var entry in zip.Entries
                     .Where(e => e.FullName.StartsWith(entryPrefix, StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase))
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            var xml = reader.ReadToEnd();
            // 段落・行の区切りは空白にして、タグを取り除く
            xml = Regex.Replace(xml, @"</(w:p|a:p|row|si)>", " ");
            text.Append(System.Net.WebUtility.HtmlDecode(Tags().Replace(xml, ""))).Append(' ');
            if (text.Length >= maxChars * 2) break;
        }
        return text.Length == 0 ? null : text.ToString();
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tags();
}
