using System.IO.Compression;
using System.Text;
using Seiton.Services;

namespace Seiton.Tests;

public class ArchiveListerTests
{
    public ArchiveListerTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private static string MakeZip(TempDir t, string name, Encoding? entryEncoding, params (string Path, string Content)[] files)
    {
        var path = t.Combine(name);
        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, false, entryEncoding);
        foreach (var (p, content) in files)
        {
            var entry = zip.CreateEntry(p);
            using var w = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            w.Write(content);
        }
        return path;
    }

    [Fact]
    public void zipの中のファイルとサイズを展開せずに読める()
    {
        using var t = new TempDir();
        var zip = MakeZip(t, "a.zip", null, ("doc/a.txt", "12345"), ("b.txt", "123"), ("empty/", ""));

        var listing = ArchiveLister.List(zip, 100)!;

        Assert.Equal(2, listing.TotalFiles);
        Assert.Equal(8, listing.TotalSize);
        Assert.Contains(listing.Entries, e => e.Path == "doc/a.txt" && e.Size == 5 && !e.IsFolder);
        Assert.Contains(listing.Entries, e => e.Path == "empty" && e.IsFolder);
        Assert.False(listing.Truncated);
    }

    [Fact]
    public void 日本語の名前はUTF8でもShiftJISでも読める()
    {
        using var t = new TempDir();
        var utf8 = MakeZip(t, "u.zip", Encoding.UTF8, ("請求書/見積書.txt", "x"));
        var sjis = MakeZip(t, "s.zip", Encoding.GetEncoding(932), ("請求書/見積書.txt", "x"));

        Assert.Equal("請求書/見積書.txt", ArchiveLister.List(utf8, 10)!.Entries.Single().Path);
        Assert.Equal("請求書/見積書.txt", ArchiveLister.List(sjis, 10)!.Entries.Single().Path);
    }

    [Fact]
    public void 多すぎるときは上限までで_全体の数は数える()
    {
        using var t = new TempDir();
        var zip = MakeZip(t, "many.zip", null, Enumerable.Range(0, 50).Select(i => ($"f{i}.txt", "x")).ToArray());

        var listing = ArchiveLister.List(zip, 10)!;

        Assert.Equal(10, listing.Entries.Count);
        Assert.Equal(50, listing.TotalFiles);
        Assert.True(listing.Truncated);
    }

    [Fact]
    public void 壊れたファイルはnull()
    {
        using var t = new TempDir();
        Assert.Null(ArchiveLister.List(t.File("broken.zip", "これは zip ではない"), 10));
        Assert.Null(ArchiveLister.List(t.Combine("missing.zip"), 10));
    }

    [Theory]
    [InlineData(".zip", true)]
    [InlineData(".ZIP", true)]
    [InlineData(".docx", false)]
    [InlineData("", false)]
    public void zipの拡張子を見分ける(string ext, bool expected) => Assert.Equal(expected, ArchiveLister.IsArchive(ext));
}
