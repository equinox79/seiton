using Seiton.Models;

namespace Seiton.Services;

internal static class FileSystemService
{
    /// <summary>フォルダーの中身を列挙する（フォルダー優先・自然順）。</summary>
    public static List<FileItem> EnumerateFolder(string path, CancellationToken token)
    {
        var dir = new DirectoryInfo(path);
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = 0, // 隠し・システムも列挙し、表示側で判断する
            RecurseSubdirectories = false,
        };

        var folders = new List<FileItem>();
        var files = new List<FileItem>();

        foreach (var info in dir.EnumerateFileSystemInfos("*", options))
        {
            token.ThrowIfCancellationRequested();

            var hidden = (info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;
            if (info is DirectoryInfo d)
            {
                folders.Add(new FileItem
                {
                    Name = d.Name,
                    FullPath = d.FullName,
                    Kind = FileItemKind.Folder,
                    Modified = d.LastWriteTime,
                    Created = d.CreationTime,
                    TypeName = "ファイル フォルダー",
                    IsHidden = hidden,
                });
            }
            else if (info is FileInfo f)
            {
                files.Add(new FileItem
                {
                    Name = f.Name,
                    FullPath = f.FullName,
                    Kind = FileItemKind.File,
                    Modified = f.LastWriteTime,
                    Created = f.CreationTime,
                    Size = f.Length,
                    TypeName = NativeMethods.GetTypeName(f.Extension),
                    IsHidden = hidden,
                });
            }
        }

        folders.Sort((a, b) => NativeMethods.LogicalComparer.Compare(a.Name, b.Name));
        files.Sort((a, b) => NativeMethods.LogicalComparer.Compare(a.Name, b.Name));
        folders.AddRange(files);
        return folders;
    }

    /// <summary>
    /// サブフォルダーまで含めて名前に term を含む項目を探す。見つかった順に返す（呼び出し側で少しずつ表示する）。
    /// </summary>
    public static IEnumerable<FileItem> Search(string root, string term, CancellationToken token)
    {
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint, // ジャンクションの循環を避ける
            MatchType = MatchType.Win32,
        };

        foreach (var info in new DirectoryInfo(root).EnumerateFileSystemInfos("*", options))
        {
            token.ThrowIfCancellationRequested();
            if (!info.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase)) continue;

            var parent = info is DirectoryInfo d ? d.Parent?.FullName : ((FileInfo)info).DirectoryName;
            var location = parent is null ? "" : Path.GetRelativePath(root, parent);
            yield return ToItem(info, location == "." ? "" : location);
        }
    }

    private static FileItem ToItem(FileSystemInfo info, string location)
    {
        var hidden = (info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;
        return info is FileInfo f
            ? new FileItem
            {
                Name = f.Name,
                FullPath = f.FullName,
                Kind = FileItemKind.File,
                Modified = f.LastWriteTime,
                Created = f.CreationTime,
                Size = f.Length,
                TypeName = NativeMethods.GetTypeName(f.Extension),
                IsHidden = hidden,
                Location = location,
            }
            : new FileItem
            {
                Name = info.Name,
                FullPath = info.FullName,
                Kind = FileItemKind.Folder,
                Modified = info.LastWriteTime,
                Created = info.CreationTime,
                TypeName = "ファイル フォルダー",
                IsHidden = hidden,
                Location = location,
            };
    }

    /// <summary>「PC」として表示するドライブ一覧。</summary>
    public static List<FileItem> EnumerateDrives()
    {
        var list = new List<FileItem>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            var letter = drive.Name.TrimEnd('\\');
            string label;
            string type;
            long? free = null;
            try
            {
                label = drive.IsReady && !string.IsNullOrEmpty(drive.VolumeLabel) ? drive.VolumeLabel : DefaultLabel(drive.DriveType);
                if (drive.IsReady)
                {
                    free = drive.AvailableFreeSpace;
                }
            }
            catch (IOException)
            {
                label = DefaultLabel(drive.DriveType);
            }
            type = DefaultLabel(drive.DriveType);

            list.Add(new FileItem
            {
                Name = $"{label} ({letter})",
                FullPath = drive.Name,
                Kind = FileItemKind.Drive,
                TypeName = type,
                Size = free,
            });
        }
        return list;
    }

    private static string DefaultLabel(DriveType type) => type switch
    {
        DriveType.Fixed => "ローカル ディスク",
        DriveType.Removable => "リムーバブル ディスク",
        DriveType.Network => "ネットワーク ドライブ",
        DriveType.CDRom => "DVD ドライブ",
        _ => "ドライブ",
    };

    /// <summary>ツリーのルートに並べるよく使うフォルダー。</summary>
    public static List<(string Name, string Path)> GetQuickAccessFolders()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var entries = new List<(string Name, string Path)>
        {
            ("ホーム", profile),
            ("デスクトップ", Environment.GetFolderPath(Environment.SpecialFolder.Desktop)),
            ("ダウンロード", Path.Combine(profile, "Downloads")),
            ("ドキュメント", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            ("ピクチャ", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
            ("ミュージック", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)),
            ("ビデオ", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)),
        };
        return entries.Where(e => e.Path.Length > 0 && Directory.Exists(e.Path)).ToList();
    }

    public sealed record SubfolderInfo(string Name, string Path, bool HasSubfolders);

    private static readonly EnumerationOptions TreeOptions = new()
    {
        IgnoreInaccessible = true,
        // エクスプローラーと同じく、隠し・システムフォルダー（$RECYCLE.BIN 等）はツリーに出さない
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        RecurseSubdirectories = false,
    };

    /// <summary>ツリー用にサブフォルダーを列挙し、それぞれがさらにサブフォルダーを持つかも調べる。</summary>
    /// <param name="alsoInclude">表示中のフォルダー。そこへ向かう途中にある隠しフォルダーは、ツリーに出さないと選択が現在地とずれるため、例外的に加える（エクスプローラーと同じ）。</param>
    public static List<SubfolderInfo> EnumerateSubfolders(string path, CancellationToken token, string? alsoInclude = null)
    {
        var list = new List<SubfolderInfo>();
        foreach (var dir in new DirectoryInfo(path).EnumerateDirectories("*", TreeOptions))
        {
            token.ThrowIfCancellationRequested();
            list.Add(new SubfolderInfo(dir.Name, dir.FullName, HasSubfolders(dir.FullName)));
        }

        var prefix = Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar;
        if (alsoInclude is not null && alsoInclude.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            var segment = alsoInclude[prefix.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (segment is not null && !list.Any(s => string.Equals(s.Name, segment, StringComparison.OrdinalIgnoreCase)))
            {
                var hidden = new DirectoryInfo(Path.Combine(path, segment));
                if (hidden.Exists) list.Add(new SubfolderInfo(hidden.Name, hidden.FullName, HasSubfolders(hidden.FullName)));
            }
        }

        list.Sort((a, b) => NativeMethods.LogicalComparer.Compare(a.Name, b.Name));
        return list;
    }

    public static bool HasSubfolders(string path)
    {
        try
        {
            return Directory.EnumerateDirectories(path, "*", TreeOptions).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }
}
