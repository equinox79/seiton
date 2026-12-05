using Seiton.Services;

namespace Seiton.Tests;

public class DateSorterTests
{
    [Fact]
    public void 年ごと_年月ごと_の行き先を作る()
    {
        using var t = new TempDir();
        t.File("a.txt", modified: new DateTime(2024, 3, 5));
        t.File("b.txt", modified: new DateTime(2024, 11, 2));
        t.File("c.txt", modified: new DateTime(2026, 12, 1));

        var year = DateSorter.Plan(t.Path, DateSortMode.Year).ToDictionary(m => m.File.Name, m => m.FolderName);
        Assert.Equal("2024", year["a.txt"]);
        Assert.Equal("2024", year["b.txt"]);
        Assert.Equal("2026", year["c.txt"]);

        var month = DateSorter.Plan(t.Path, DateSortMode.Month).ToDictionary(m => m.File.Name, m => m.FolderName);
        Assert.Equal("2024-03", month["a.txt"]);
        Assert.Equal("2024-11", month["b.txt"]);
        Assert.Equal("2026-12", month["c.txt"]);
    }

    [Fact]
    public void サブフォルダー_隠し_desktop_ini_は対象外()
    {
        using var t = new TempDir();
        t.File("keep.txt");
        t.File("sub/inner.txt");
        t.File("desktop.ini");
        t.File("Thumbs.db");
        var hidden = t.File("hidden.txt");
        File.SetAttributes(hidden, FileAttributes.Hidden);

        var plan = DateSorter.Plan(t.Path, DateSortMode.Month);

        Assert.Equal(new[] { "keep.txt" }, plan.Select(m => m.File.Name));
    }

    [Fact]
    public void 選択を渡すと_その選択だけが対象()
    {
        using var t = new TempDir();
        var a = t.File("a.txt");
        t.File("b.txt");

        var plan = DateSorter.Plan(t.Path, DateSortMode.Year, new HashSet<string> { a });

        Assert.Equal(new[] { "a.txt" }, plan.Select(m => m.File.Name));
    }
}

public class EmptyFolderFinderTests
{
    [Fact]
    public void 空フォルダーを探し_入れ子は一番上だけ_対象外は触らない()
    {
        using var t = new TempDir();
        t.Dir("empty1");
        t.Dir("nest/a/b");
        t.File("withfile/file.txt");
        t.Dir("withfile/emptysub");
        t.File("onlyjunk/desktop.ini");
        var hidden = t.Dir("hidden");
        File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.Directory);
        t.File("proj/package.json");
        t.Dir("proj/emptydir");
        t.File("keep/k.txt");

        var result = EmptyFolderFinder.Find(t.Path, null, CancellationToken.None);
        var found = result.Folders.Select(d => Path.GetRelativePath(t.Path, d.FullName).Replace('\\', '/')).OrderBy(x => x).ToList();

        Assert.Equal(new[] { "empty1", "nest", "onlyjunk", "withfile/emptysub" }, found);
        Assert.Equal(1, result.SkippedFolders); // proj
    }

    [Fact]
    public void 探したフォルダー自身は返さない()
    {
        using var t = new TempDir();
        var result = EmptyFolderFinder.Find(t.Path, null, CancellationToken.None);
        Assert.Empty(result.Folders);
    }

    [Fact]
    public void 中断を要求すると例外で止まる()
    {
        using var t = new TempDir();
        t.Dir("a");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => EmptyFolderFinder.Find(t.Path, null, cts.Token));
    }
}

public class DuplicateFinderTests
{
    [Fact]
    public void 同じ中身だけが組になり_違う中身_0バイトは入らない()
    {
        using var t = new TempDir();
        t.File("a/photo.jpg", "same-content");
        t.File("b/photo.jpg", "same-content");
        t.File("c/other.jpg", "same-conteNt"); // 同じ長さで中身が違う
        t.File("d/empty1.txt", "");
        t.File("d/empty2.txt", "");

        var result = DuplicateFinder.Find(t.Path, null, CancellationToken.None);

        var group = Assert.Single(result.Groups);
        Assert.Equal(2, group.Files.Count);
        Assert.All(group.Files, f => Assert.Equal("photo.jpg", f.Name));
    }

    [Fact]
    public void 残す側は_コピーっぽくない名前_浅い場所_を優先する()
    {
        using var t = new TempDir();
        var deep = t.File("x/y/report.txt", "dup");
        var copy = t.File("report (1).txt", "dup");
        var keep = t.File("report.txt", "dup");

        var group = Assert.Single(DuplicateFinder.Find(t.Path, null, CancellationToken.None).Groups);

        Assert.Equal(keep, group.Files[0].FullName);
        Assert.Contains(group.Files.Skip(1), f => f.FullName == copy);
        Assert.Contains(group.Files.Skip(1), f => f.FullName == deep);
        Assert.Equal(2 * "dup".Length, group.WastedBytes);
    }

    [Fact]
    public void プロジェクトのまとまったフォルダーの中は調べない()
    {
        using var t = new TempDir();
        t.File("proj/package.json", "{}");
        t.File("proj/a.txt", "dup");
        t.File("proj/b.txt", "dup");
        t.File("outside/c.txt", "dup");

        var result = DuplicateFinder.Find(t.Path, null, CancellationToken.None);

        Assert.Empty(result.Groups);
        Assert.Equal(1, result.SkippedFolders);
    }

    [Fact]
    public void 大きいファイルも先頭が同じで末尾が違えば別物()
    {
        using var t = new TempDir();
        var head = new string('a', 100_000);
        t.File("a.bin", head + "1");
        t.File("b.bin", head + "2");

        Assert.Empty(DuplicateFinder.Find(t.Path, null, CancellationToken.None).Groups);
    }
}
