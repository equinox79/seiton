namespace Seiton.Services;

/// <summary>ダウンロード元の印（NTFS の代替データ ストリーム Zone.Identifier）を読む。ネットから落としたファイルを見分けるのに使う。</summary>
internal static class ZoneInfo
{
    /// <summary>インターネット（ZoneId=3）または制限付き（ZoneId=4）の印があるか。読めない・印が無いときは false。</summary>
    public static bool IsUntrusted(string path)
    {
        try
        {
            foreach (var line in File.ReadLines(path + ":Zone.Identifier"))
            {
                if (line.StartsWith("ZoneId=", StringComparison.OrdinalIgnoreCase) && int.TryParse(line.AsSpan(7), out var zone))
                {
                    return zone >= 3;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // 印が無い（ストリームが存在しない）、または代替ストリームを持たないファイル システム
        }
        return false;
    }
}
