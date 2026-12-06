namespace Seiton.Services;

/// <summary>拡張子と中身が食い違うファイル 1 件。<see cref="Problem"/> があるものは直せない（名前がぶつかる）。</summary>
internal sealed record ExtensionMismatch(FileInfo File, ContentType Type, string NewName, string? Problem)
{
    public string NewExtension => Path.GetExtension(NewName).TrimStart('.');
}

/// <summary>
/// 拡張子と中身の種類が食い違うか（例: 中身は png なのに .pdf）を調べ、直す名前を提案する。プレビュー ペインが使う。
/// 誤検出を避けるため、中身を確実に判定できた（スコアが高い）バイナリ形式だけを対象にし、
/// 拡張子のほうも「よく知られた拡張子」か「何でも入る汎用の拡張子（.bin・.dat など）」のときだけ食い違いとみなす。
/// テキスト系は判定が曖昧なので対象外。提案するだけで、直すかどうかは利用者が決める。
/// </summary>
internal static class ExtensionMismatchFinder
{
    internal const double MinScore = 0.9;

    /// <summary>同じ形式の別名（片方が中身の判定、もう片方が拡張子でも食い違いとはみなさない）。</summary>
    private static readonly string[][] Families =
    [
        ["jpg", "jpeg", "jpe", "jfif", "jif"],
        ["tif", "tiff", "cr2", "cr3", "nef", "arw", "dng", "orf", "rw2", "raf"],
        ["mp4", "m4v", "m4a", "mov", "3gp", "3g2", "f4v", "heic", "heif", "avif"],
        ["mkv", "webm", "mka"],
        ["ogg", "oga", "ogv", "opus", "ogx"],
        ["mpg", "mpeg", "vob", "ts", "m2ts", "mts", "mp2"],
        ["mp3", "mpga"],
        ["wmv", "wma", "asf"],
        ["htm", "html", "xhtml"],
        ["exe", "dll", "sys", "ocx", "scr", "cpl", "efi", "drv", "mui"],
        ["doc", "dot", "xls", "xlt", "ppt", "pot", "pps", "msg", "msi", "mpp", "vsd", "pub", "ole"],
        ["pdf", "ai"],
        ["psd", "psb"],
        ["ttf", "otf", "ttc"],
        ["bmp", "dib"],
        ["ico", "cur"],
        ["gz", "tgz"],
        ["bz2", "tbz2"],
        ["xz", "txz"],
        ["iso", "img"],
        // zip を土台にした形式
        ["zip", "docx", "xlsx", "pptx", "docm", "xlsm", "pptm", "dotx", "xltx", "potx", "odt", "ods", "odp", "jar", "war", "apk", "aab", "epub", "xpi", "vsix", "nupkg", "whl", "kmz", "ipa", "xps", "3mf", "maff", "msix", "appx"],
    ];

    /// <summary>この拡張子ならこの形式のはず、と利用者が期待する拡張子（Families の拡張子は全部含む）。</summary>
    private static readonly HashSet<string> WellKnown = new(Families.SelectMany(f => f)
        .Concat(["png", "gif", "webp", "avi", "flv", "wav", "flac", "aac", "rar", "7z", "tar", "ogg", "jxl", "swf", "mid", "midi", "ps", "rtf", "wasm", "class", "sqlite", "db3"]), StringComparer.OrdinalIgnoreCase);

    /// <summary>何の形式でも入りうる汎用の拡張子。中身が別の形式だと分かれば直す案を出す。</summary>
    private static readonly HashSet<string> Generic = new(["bin", "dat", "tmp", "data", "file"], StringComparer.OrdinalIgnoreCase);

    private static bool IsCandidateExtension(string extension)
    {
        var ext = extension.TrimStart('.');
        return ext.Length > 0 && (WellKnown.Contains(ext) || Generic.Contains(ext));
    }

    /// <summary>食い違っていれば、直す案つきで返す。食い違っていない・判断できないときは null。</summary>
    internal static ExtensionMismatch? Check(FileInfo file, ContentType type)
    {
        var ext = file.Extension.TrimStart('.').ToLowerInvariant();
        if (!IsCandidateExtension(ext)) return null;
        if (type.IsUnknown || type.IsText || type.Score < MinScore || type.Extensions.Length == 0) return null;
        if (IsCompatible(ext, type)) return null;

        var newName = Path.GetFileNameWithoutExtension(file.Name) + "." + type.Extensions[0];
        var problem = File.Exists(Path.Combine(file.DirectoryName ?? "", newName)) ? "同じ名前のファイルがあります" : null;
        return new ExtensionMismatch(file, type, newName, problem);
    }

    internal static bool IsCompatible(string extension, ContentType type)
    {
        var ext = extension.ToLowerInvariant();
        if (type.Extensions.Contains(ext, StringComparer.OrdinalIgnoreCase)) return true;
        foreach (var family in Families)
        {
            if (family.Contains(ext) && type.Extensions.Any(e => family.Contains(e, StringComparer.OrdinalIgnoreCase))) return true;
        }
        return false;
    }
}

