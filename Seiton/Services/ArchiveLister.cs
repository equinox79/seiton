using System.IO.Compression;
using System.Text;

namespace Seiton.Services;

/// <summary>zip の中の 1 項目。フォルダーは <see cref="IsFolder"/>。</summary>
internal sealed record ArchiveEntry(string Path, long Size, bool IsFolder);

/// <summary>zip の中身の一覧。<see cref="TotalFiles"/> は全部の数で、<see cref="Entries"/> は上限までしか持たない。</summary>
internal sealed record ArchiveListing(List<ArchiveEntry> Entries, int TotalFiles, long TotalSize, bool Truncated);

/// <summary>zip（と、zip と同じ作りの cbz）を展開せずに、中のファイルの一覧を読む。プレビューで使う。</summary>
internal static class ArchiveLister
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".zip", ".cbz" };

    public static bool IsArchive(string extension) => Extensions.Contains(extension);

    /// <summary>
    /// 中身の一覧。読めない（壊れている・パスワード付きなど）ときは null。
    /// 名前の文字コードは zip によって違う（UTF-8 の印がある／印なしの UTF-8［Mac・Linux］／Shift_JIS［Windows の古い機能］）ので、印の無い名前は Latin1 で生のバイトを取り出し、UTF-8 として読めなければ Shift_JIS として読む。
    /// </summary>
    public static ArchiveListing? List(string path, int maxEntries)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false, Encoding.Latin1);

            var entries = new List<ArchiveEntry>();
            var files = 0;
            long total = 0;
            foreach (var entry in zip.Entries)
            {
                var folder = entry.FullName.EndsWith('/');
                if (!folder)
                {
                    files++;
                    total += entry.Length;
                }
                if (entries.Count < maxEntries) entries.Add(new ArchiveEntry(DecodeName(entry.FullName).TrimEnd('/'), entry.Length, folder));
            }
            return new ArchiveListing(entries, files, total, zip.Entries.Count > entries.Count);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>印の無い名前（生のバイトが Latin1 で入っている）を、UTF-8 → Shift_JIS の順に読み直す。印のある名前（Latin1 に収まらない文字を含む）はそのまま。</summary>
    internal static string DecodeName(string raw)
    {
        if (raw.All(c => c < 0x80) || raw.Any(c => c > 0xFF)) return raw;
        var bytes = Encoding.Latin1.GetBytes(raw);
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { }
        try { return Encoding.GetEncoding(932).GetString(bytes); }
        catch (ArgumentException) { return raw; } // CodePages を登録していない環境
    }
}
