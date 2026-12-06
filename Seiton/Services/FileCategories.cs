namespace Seiton.Services;

/// <summary>一覧のグループ化に使う、短い統一ラベルの分類（画像・音声・書類…）。拡張子で決める（中身の判定は遅いので使わない）。</summary>
internal static class FileCategories
{
    /// <summary>フォルダーの分類（いつも先頭）。</summary>
    public const string FolderKey = "00";

    private static readonly (string Key, string Label, string[] Extensions)[] Table =
    [
        ("10", "画像", [".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico", ".heic", ".heif", ".avif", ".svg", ".raw", ".cr2", ".nef", ".arw", ".dng", ".psd", ".ai"]),
        ("20", "動画", [".mp4", ".mov", ".avi", ".mkv", ".wmv", ".flv", ".webm", ".m4v", ".mpg", ".mpeg", ".3gp", ".ts", ".mts", ".m2ts"]),
        ("30", "音声", [".mp3", ".wav", ".flac", ".aac", ".m4a", ".ogg", ".opus", ".wma", ".aiff", ".mid", ".midi"]),
        ("40", "PDF", [".pdf"]),
        ("41", "文書", [".doc", ".docx", ".rtf", ".odt", ".pages", ".txt", ".md", ".epub"]),
        ("42", "表計算", [".xls", ".xlsx", ".xlsm", ".csv", ".tsv", ".ods", ".numbers"]),
        ("43", "プレゼン", [".ppt", ".pptx", ".odp", ".key"]),
        ("50", "圧縮", [".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".cab", ".iso", ".cbz"]),
        ("60", "スクリプト", [".ps1", ".psm1", ".bat", ".cmd", ".sh", ".vbs", ".py", ".rb", ".pl", ".lua"]),
        ("61", "コード", [".cs", ".xaml", ".csproj", ".sln", ".js", ".mjs", ".jsx", ".tsx", ".java", ".kt", ".go", ".rs", ".c", ".h", ".cpp", ".hpp", ".html", ".htm", ".css", ".scss", ".vue", ".svelte", ".sql", ".json", ".xml", ".yaml", ".yml", ".toml", ".ini", ".cfg", ".conf", ".config"]),
        ("70", "アプリ", [".exe", ".msi", ".msix", ".appx", ".dll", ".apk", ".lnk"]),
        ("80", "フォント", [".ttf", ".otf", ".woff", ".woff2", ".ttc"]),
    ];

    private static readonly Dictionary<string, (string Key, string Label)> ByExtension = BuildIndex();

    private static Dictionary<string, (string Key, string Label)> BuildIndex()
    {
        var map = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, label, extensions) in Table)
        {
            foreach (var extension in extensions) map.TryAdd(extension, (key, label));
        }
        return map;
    }

    /// <summary>拡張子（「.png」の形）から、並び順のキーと短いラベルを返す。分からなければ「その他」。</summary>
    public static (string Key, string Label) Of(string extension) =>
        ByExtension.TryGetValue(extension, out var found) ? found : ("99", "その他");
}
