using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Seiton.Services;

/// <summary>中身がまったく同じファイルの 1 組。Files[0] が残す側、それ以外が不要なコピーの候補。</summary>
internal sealed record DuplicateGroup(long Size, List<FileInfo> Files)
{
    /// <summary>不要なコピーを消したときに空く容量。</summary>
    public long WastedBytes => Size * (Files.Count - 1);
}

internal sealed record DuplicateScanResult(List<DuplicateGroup> Groups, int FilesScanned, int SkippedFolders);

/// <summary>
/// フォルダーの中から、同じ中身のファイルを探す（サイズ → 先頭 64KB のハッシュ → 全体のハッシュの順に絞る）。
/// 消す前提ではなく「候補を出す」ところまで。隠し・システムのファイル、リパース ポイント、
/// プロジェクトやアプリのまとまったフォルダー（.git・package.json・*.sln など）の中には手を付けない。
/// </summary>
internal static class DuplicateFinder
{
    private const int PartialBytes = 64 * 1024;

    // 中のファイル同士が同じでも消してはいけない、まとまったフォルダーの目印
    private static readonly string[] BundleDirectories = [".git", ".svn", ".hg", "node_modules"];
    private static readonly string[] BundleFiles = ["package.json", "Cargo.toml", "pyproject.toml", "setup.py", "go.mod", "pom.xml", "build.gradle", "CMakeLists.txt"];
    private static readonly string[] BundlePatterns = ["*.sln", "*.csproj", "*.vcxproj"];

    // 「名前 (1)」「名前 - コピー」「name - Copy」など、コピーで増えた名前
    private static readonly Regex CopyName = new(@"(\s*\(\d+\)|\s*-\s*(コピー|Copy)(\s*\(\d+\))?)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static DuplicateScanResult Find(string root, IProgress<string>? progress, CancellationToken token)
    {
        var bySize = new Dictionary<long, List<FileInfo>>();
        var scanned = 0;
        var skipped = 0;

        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var dir = new DirectoryInfo(pending.Pop());
            try
            {
                foreach (var info in dir.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;

                    if (info is DirectoryInfo sub)
                    {
                        if (IsBundle(sub)) { skipped++; continue; }
                        pending.Push(sub.FullName);
                    }
                    else if (info is FileInfo file && file.Length > 0) // 0 バイトはどれも同じ中身なので対象外
                    {
                        if (!bySize.TryGetValue(file.Length, out var list)) bySize[file.Length] = list = new();
                        list.Add(file);
                        if (++scanned % 500 == 0) progress?.Report($"探しています…  {scanned:N0} 個のファイルを調べました");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 読めないフォルダーは飛ばす
            }
        }

        var candidates = bySize.Where(p => p.Value.Count > 1).ToList();
        var done = 0;
        var groups = new List<DuplicateGroup>();
        foreach (var (size, files) in candidates)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report($"内容を比べています…  {++done:N0} / {candidates.Count:N0}");

            IEnumerable<List<FileInfo>> sets = [files];
            if (size > PartialBytes) sets = sets.SelectMany(s => Split(s, f => Hash(f, PartialBytes, token))).ToList();
            foreach (var same in sets.SelectMany(s => Split(s, f => Hash(f, long.MaxValue, token))).ToList())
            {
                if (same.Count > 1) groups.Add(new DuplicateGroup(size, same.OrderBy(KeepOrder).ThenBy(f => f.FullName, StringComparer.OrdinalIgnoreCase).ToList()));
            }
        }

        groups.Sort((a, b) => b.WastedBytes.CompareTo(a.WastedBytes)); // 無駄が大きい順
        return new DuplicateScanResult(groups, scanned, skipped);
    }

    /// <summary>残す側の優先順位：コピーっぽい名前でない → 浅い場所 → 短いパス → 古い。</summary>
    private static (bool, int, int, DateTime) KeepOrder(FileInfo f) => (
        CopyName.IsMatch(Path.GetFileNameWithoutExtension(f.Name)),
        f.FullName.Count(c => c == Path.DirectorySeparatorChar),
        f.FullName.Length,
        f.CreationTimeUtc < f.LastWriteTimeUtc ? f.CreationTimeUtc : f.LastWriteTimeUtc);

    internal static bool IsBundle(DirectoryInfo dir)
    {
        try
        {
            if (BundleDirectories.Contains(dir.Name, StringComparer.OrdinalIgnoreCase)) return true;
            foreach (var name in BundleDirectories)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, name))) return true;
            }
            foreach (var name in BundleFiles)
            {
                if (File.Exists(Path.Combine(dir.FullName, name))) return true;
            }
            return BundlePatterns.Any(p => dir.EnumerateFiles(p).Any());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>ハッシュが同じファイルごとに分ける。読めないファイルは外す。</summary>
    private static IEnumerable<List<FileInfo>> Split(List<FileInfo> files, Func<FileInfo, string?> hash)
    {
        var map = new Dictionary<string, List<FileInfo>>();
        foreach (var file in files)
        {
            if (hash(file) is not string h) continue;
            if (!map.TryGetValue(h, out var list)) map[h] = list = new();
            list.Add(file);
        }
        return map.Values.Where(l => l.Count > 1);
    }

    /// <summary>先頭 limit バイトの SHA-256。読めなければ null。</summary>
    private static string? Hash(FileInfo file, long limit, CancellationToken token)
    {
        try
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
            using var sha = SHA256.Create();
            var buffer = new byte[1 << 20];
            var remaining = limit;
            while (remaining > 0)
            {
                token.ThrowIfCancellationRequested();
                var read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                if (read <= 0) break;
                sha.TransformBlock(buffer, 0, read, null, 0);
                remaining -= read;
            }
            sha.TransformFinalBlock([], 0, 0);
            return Convert.ToHexString(sha.Hash!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
