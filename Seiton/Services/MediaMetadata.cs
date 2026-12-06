using System.Globalization;
using System.Text.RegularExpressions;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Png;

namespace Seiton.Services;

/// <summary>写真・動画から読み出した情報（撮影日時・カメラ・露出・位置情報など）。</summary>
internal sealed record MediaInfo(IReadOnlyList<(string Label, string Value)> Facts, (double Latitude, double Longitude)? Gps, string? Generation);

/// <summary>
/// 画像・動画の EXIF・XMP・PNG のテキスト・MP4 の情報を、純粋な .NET ライブラリ（MetadataExtractor）で読む。
/// Windows のシェル拡張を通さないので、ダウンロード元の印があるファイルにも使える。読めない・情報が無いときは null。
/// </summary>
internal static partial class MediaMetadata
{
    public static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".heic", ".heif", ".avif",
        ".mp4", ".mov", ".m4v", ".3gp",
    };

    private const int MaxTextChars = 2000;

    public static MediaInfo? Read(string path)
    {
        IReadOnlyList<MetadataExtractor.Directory> directories;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            directories = ImageMetadataReader.ReadMetadata(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ImageProcessingException or NotSupportedException)
        {
            return null;
        }
        return Build(directories);
    }

    private static MediaInfo? Build(IReadOnlyList<MetadataExtractor.Directory> directories)
    {
        var facts = new List<(string, string)>();
        var ifd0 = directories.OfType<ExifIfd0Directory>().FirstOrDefault();
        var sub = directories.OfType<ExifSubIfdDirectory>().FirstOrDefault();
        var movie = directories.FirstOrDefault(d => d.Name == "QuickTime Movie Header");

        // 寸法（JPEG・PNG・GIF・BMP・WebP などは「Image Width / Image Height」）
        var width = IntTag(directories, "Image Width");
        var height = IntTag(directories, "Image Height");
        if (width is > 0 && height is > 0) facts.Add(("寸法", $"{width:N0} × {height:N0} ピクセル"));

        // 撮影日時
        if (sub is not null && sub.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out var taken))
        {
            facts.Add(("撮影日時", taken.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture)));
        }
        else if (movie?.Tags.FirstOrDefault(t => t.Name == "Created") is { } created && movie.GetObject(created.Type) is DateTime movieDate && movieDate.Year > 1970)
        {
            facts.Add(("撮影日時", movieDate.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture)));
        }

        // カメラ・レンズ
        var make = Clean(ifd0?.GetDescription(ExifDirectoryBase.TagMake)) ?? Text(directories, "QuickTime Metadata Header", "Android Manufacturer");
        var model = Clean(ifd0?.GetDescription(ExifDirectoryBase.TagModel)) ?? Text(directories, "QuickTime Metadata Header", "Android Model");
        if (model is not null || make is not null)
        {
            var camera = model is not null && make is not null && !model.StartsWith(make, StringComparison.OrdinalIgnoreCase) ? $"{make} {model}" : model ?? make!;
            facts.Add(("カメラ", camera));
        }
        if (Clean(sub?.GetDescription(ExifDirectoryBase.TagLensModel)) is { } lens) facts.Add(("レンズ", lens));

        // 露出
        var exposure = new[]
        {
            Clean(sub?.GetDescription(ExifDirectoryBase.TagFNumber)),
            Clean(sub?.GetDescription(ExifDirectoryBase.TagExposureTime))?.Replace(" sec", " 秒"),
            Clean(sub?.GetDescription(ExifDirectoryBase.TagIsoEquivalent)) is { } iso ? "ISO " + iso : null,
            Clean(sub?.GetDescription(ExifDirectoryBase.TagFocalLength)),
        }.Where(s => s is not null).ToList();
        if (exposure.Count > 0) facts.Add(("露出", string.Join("   ", exposure)));

        // 動画の長さ
        if (movie?.Tags.FirstOrDefault(t => t.Name == "Duration")?.Description is { } duration && TimeSpan.TryParse(duration, CultureInfo.InvariantCulture, out var span) && span > TimeSpan.Zero)
        {
            facts.Add(("長さ", span.TotalHours >= 1 ? span.ToString(@"h\:mm\:ss") : span.ToString(@"m\:ss")));
        }

        if (Clean(ifd0?.GetDescription(ExifDirectoryBase.TagSoftware)) is { } software) facts.Add(("ソフトウェア", software));

        // PNG のテキスト（画像生成 AI のプロンプトなど）
        string? generation = null;
        foreach (var png in directories.OfType<PngDirectory>())
        {
            if (png.GetObject(PngDirectory.TagTextualData) is not System.Collections.IEnumerable pairs) continue;
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in pairs)
            {
                if (pair is MetadataExtractor.KeyValuePair kv) map[kv.Key] = kv.Value.ToString();
            }
            generation ??= new[] { "parameters", "prompt", "Description", "Comment" }.Select(k => map.GetValueOrDefault(k)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
            if (map.GetValueOrDefault("Software") is { Length: > 0 } sw && !facts.Any(f => f.Item1 == "ソフトウェア")) facts.Add(("ソフトウェア", sw));
        }
        if (generation is { Length: > MaxTextChars }) generation = generation[..MaxTextChars] + "…";

        var gps = ReadGps(directories);
        return facts.Count == 0 && gps is null && generation is null ? null : new MediaInfo(facts, gps, generation);
    }

    private static (double, double)? ReadGps(IReadOnlyList<MetadataExtractor.Directory> directories)
    {
        if (directories.OfType<GpsDirectory>().FirstOrDefault()?.GetGeoLocation() is { } geo && !geo.IsZero) return (geo.Latitude, geo.Longitude);

        // 動画: 「+37.3645+138.5290/」の形（ISO 6709）
        if (Text(directories, "QuickTime Metadata Header", "GPS Location") is { } iso
            && Iso6709().Match(iso) is { Success: true } m
            && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
            && double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var lon)
            && (lat != 0 || lon != 0))
        {
            return (lat, lon);
        }
        return null;
    }

    [GeneratedRegex(@"^([+-]\d+(?:\.\d+)?)([+-]\d+(?:\.\d+)?)")]
    private static partial Regex Iso6709();

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Text(IReadOnlyList<MetadataExtractor.Directory> directories, string directoryName, string tagName) =>
        Clean(directories.FirstOrDefault(d => d.Name == directoryName)?.Tags.FirstOrDefault(t => t.Name == tagName)?.Description);

    private static int? IntTag(IReadOnlyList<MetadataExtractor.Directory> directories, string tagName)
    {
        foreach (var directory in directories)
        {
            if (directory.Tags.FirstOrDefault(t => t.Name == tagName) is { } tag && directory.TryGetInt32(tag.Type, out var value)) return value;
        }
        return null;
    }
}
