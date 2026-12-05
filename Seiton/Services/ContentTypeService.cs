using System.Collections.Concurrent;
using System.Text.Json;

namespace Seiton.Services;

/// <summary>中身から判定したファイルの種類。</summary>
/// <param name="Label">種類の名前（jpeg・pdf・txt など。判定できなければ "unknown"）。</param>
/// <param name="Group">大分類（image・document・archive・code・text・video・audio…）。</param>
/// <param name="Extensions">この種類で普通に使われる拡張子（"." なし）。</param>
internal sealed record ContentType(string Label, string Group, string Description, string MimeType, string[] Extensions, double Score, bool IsText)
{
    public static readonly ContentType Unknown = new("unknown", "unknown", "", "", [], 0, false);

    public bool IsUnknown => Label is "unknown" or "undefined" or "empty";

    /// <summary>一覧に出す短い表記。例: 「画像 (jpeg)」。</summary>
    public string DisplayText => Label == "empty" ? "空" : IsUnknown ? "不明" : $"{GroupName(Group)} ({Label})";

    private static string GroupName(string group) => group switch
    {
        "image" => "画像",
        "document" => "文書",
        "archive" => "圧縮",
        "code" => "コード",
        "text" => "テキスト",
        "video" => "動画",
        "audio" => "音声",
        "executable" => "実行ファイル",
        "font" => "フォント",
        "executable_script" => "スクリプト",
        _ => group,
    };
}

/// <summary>ファイルの先頭・末尾のバイト列から種類を判定する部品（Magika など）。</summary>
internal interface IContentTypeDetector
{
    ContentType Detect(byte[] sample);
}

/// <summary>
/// ファイルの中身の種類を判定する。判定には先頭と末尾の各 2KB だけを読む（全体を読むと遅く、先頭だけだと揺れる）。
/// 結果はパス・サイズ・更新日時を鍵にして覚え、変わっていないファイルは判定し直さない。
/// パスをそのまま判定器に渡さず、バイト列で渡すのは、日本語の名前のファイルを Magika が開けないため。
/// </summary>
internal sealed class ContentTypeService
{
    public const int SampleBytes = 2048;
    private const int MaxCacheEntries = 100_000;

    private readonly IContentTypeDetector _detector;
    private readonly string? _cachePath;
    private readonly ConcurrentDictionary<string, ContentType> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _detectLock = new();
    private int _dirty;
    private bool _loaded;

    /// <param name="cachePath">覚えた結果の保存先。null なら保存しない。</param>
    public ContentTypeService(IContentTypeDetector detector, string? cachePath = null)
    {
        _detector = detector;
        _cachePath = cachePath;
    }

    /// <summary>ファイルの種類。読めない・消えた場合は null。</summary>
    public ContentType? Detect(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;

            EnsureLoaded();
            var key = $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
            if (_cache.TryGetValue(key, out var cached)) return cached;

            var type = info.Length == 0 ? ContentType.Unknown with { Label = "empty" } : DetectCore(path, info.Length);
            if (_cache.Count >= MaxCacheEntries) _cache.Clear(); // 肥大化したら捨てる（また調べればよい）
            _cache[key] = type;
            Interlocked.Exchange(ref _dirty, 1);
            return type;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private ContentType DetectCore(string path, long length)
    {
        var sample = ReadSample(path, length);
        lock (_detectLock) // ネイティブの判定器は 1 つずつ使う
        {
            return _detector.Detect(sample);
        }
    }

    /// <summary>小さいファイルは全部、大きいファイルは先頭と末尾の <see cref="SampleBytes"/> ずつ。</summary>
    internal static byte[] ReadSample(string path, long length)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (length <= 2L * SampleBytes)
        {
            var all = new byte[(int)length];
            stream.ReadExactly(all);
            return all;
        }

        var sample = new byte[2 * SampleBytes];
        stream.ReadExactly(sample, 0, SampleBytes);
        stream.Seek(-SampleBytes, SeekOrigin.End);
        stream.ReadExactly(sample, SampleBytes, SampleBytes);
        return sample;
    }

    // ---- 保存と読み込み ----

    private void EnsureLoaded()
    {
        if (_loaded) return;
        lock (_detectLock)
        {
            if (_loaded) return;
            _loaded = true;
            if (_cachePath is null || !File.Exists(_cachePath)) return;
            try
            {
                var entries = JsonSerializer.Deserialize<Dictionary<string, ContentType>>(File.ReadAllText(_cachePath));
                if (entries is null) return;
                foreach (var (key, value) in entries) _cache[key] = value;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // 壊れていたら、ないものとして作り直す
            }
        }
    }

    /// <summary>新しく覚えた結果があれば保存する（一時ファイル経由で原子的に）。</summary>
    public void Save()
    {
        if (_cachePath is null || Interlocked.Exchange(ref _dirty, 0) == 0) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
            var temp = _cachePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_cache.ToDictionary(p => p.Key, p => p.Value)));
            File.Move(temp, _cachePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Interlocked.Exchange(ref _dirty, 1); // 次の機会にまた試す
        }
    }

    public int CachedCount => _cache.Count;
}
