namespace Seiton.Services;

internal sealed record EmptyFolderScanResult(List<DirectoryInfo> Folders, int SkippedFolders);

/// <summary>
/// 中にファイルが 1 つも無いフォルダー（空のフォルダーだけが入ったフォルダーも含む）を探す。
/// 入れ子の空フォルダーは一番上の 1 つだけを返す（それを消せば中も消えるため）。
/// 次のものは「空ではない」として手を付けない: 隠し・システムのフォルダー、リパース ポイント、
/// プロジェクト等のまとまったフォルダー、読めないフォルダー。探したフォルダー自身は返さない。
/// </summary>
internal static class EmptyFolderFinder
{
    // 置いてあっても中身とは見なさないファイル（フォルダーの見た目やキャッシュ）
    private static readonly string[] IgnorableFiles = ["desktop.ini", "Thumbs.db", ".DS_Store"];

    public static EmptyFolderScanResult Find(string root, IProgress<string>? progress, CancellationToken token)
    {
        var results = new List<DirectoryInfo>();
        var skipped = 0;
        var visited = 0;
        Scan(new DirectoryInfo(root), isRoot: true);
        results.Sort((a, b) => NativeMethods.LogicalComparer.Compare(a.FullName, b.FullName));
        return new EmptyFolderScanResult(results, skipped);

        // 戻り値: このフォルダーが「空」か。空でなければ、その直下の空フォルダーを結果に入れる。
        bool Scan(DirectoryInfo dir, bool isRoot)
        {
            token.ThrowIfCancellationRequested();
            if (++visited % 200 == 0) progress?.Report($"探しています…  {visited:N0} 個のフォルダーを調べました");

            var hasContent = false;
            var emptyChildren = new List<DirectoryInfo>();
            try
            {
                foreach (var info in dir.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    if (info is DirectoryInfo sub)
                    {
                        if ((sub.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0)
                        {
                            hasContent = true;
                        }
                        else if (DuplicateFinder.IsBundle(sub))
                        {
                            skipped++;
                            hasContent = true;
                        }
                        else if (Scan(sub, isRoot: false))
                        {
                            emptyChildren.Add(sub);
                        }
                        else
                        {
                            hasContent = true;
                        }
                    }
                    else if (!IgnorableFiles.Contains(info.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        hasContent = true;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                hasContent = true; // 読めないフォルダーは、空かどうか分からないので触らない
            }

            if (hasContent || isRoot)
            {
                results.AddRange(emptyChildren); // 一番上の空フォルダーだけを入れる
                return false;
            }
            return true;
        }
    }
}
