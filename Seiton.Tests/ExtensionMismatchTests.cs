using Seiton.Services;

namespace Seiton.Tests;

public class ExtensionMismatchTests
{
    private static ContentType Type(string label, string group, double score = 0.99, bool text = false, params string[] extensions) =>
        new(label, group, label, "", extensions.Length > 0 ? extensions : [label], score, text);

    private static readonly ContentType Png = Type("png", "image");
    private static readonly ContentType Jpeg = Type("jpeg", "image", 0.99, false, "jpg", "jpeg");

    private static FileInfo File(TempDir t, string name, string content = "x") => new(t.File(name, content));

    [Fact]
    public void 中身がpngなのに拡張子がpdfなら食い違いとして直す名前を出す()
    {
        using var t = new TempDir();
        var m = ExtensionMismatchFinder.Check(File(t, "請求書.pdf"), Png);

        Assert.NotNull(m);
        Assert.Equal("請求書.png", m!.NewName);
        Assert.Null(m.Problem);
    }

    [Theory]
    [InlineData("a.jpg")]
    [InlineData("a.JPEG")]
    [InlineData("a.jfif")]
    public void 同じ形式の別名は食い違いとしない(string name)
    {
        using var t = new TempDir();
        Assert.Null(ExtensionMismatchFinder.Check(File(t, name), Jpeg));
    }

    [Fact]
    public void zipを土台にしたOffice文書は食い違いとしない()
    {
        using var t = new TempDir();
        Assert.Null(ExtensionMismatchFinder.Check(File(t, "a.docx"), Type("zip", "archive")));
        Assert.Null(ExtensionMismatchFinder.Check(File(t, "a.xlsx"), Type("zip", "archive")));
    }

    [Fact]
    public void 判定が曖昧なもの_テキスト_知らない拡張子は対象にしない()
    {
        using var t = new TempDir();
        Assert.Null(ExtensionMismatchFinder.Check(File(t, "a.png"), Type("txt", "text", 0.99, true)));      // テキスト
        Assert.Null(ExtensionMismatchFinder.Check(File(t, "a.png"), Type("pdf", "document", 0.6)));        // スコアが低い
        Assert.Null(ExtensionMismatchFinder.Check(File(t, "a.png"), ContentType.Unknown));                  // 判定できない
        Assert.Null(ExtensionMismatchFinder.Check(File(t, "a.lcthumb"), Jpeg));                              // 知らない拡張子
        Assert.Null(ExtensionMismatchFinder.Check(File(t, "noext"), Png));                                   // 拡張子なし
    }

    [Fact]
    public void 汎用の拡張子は中身に合わせた拡張子を提案する()
    {
        using var t = new TempDir();
        Assert.Equal("a.png", ExtensionMismatchFinder.Check(File(t, "a.dat"), Png)?.NewName);
        Assert.Equal("b.png", ExtensionMismatchFinder.Check(File(t, "b.bin"), Png)?.NewName);
    }

    [Fact]
    public void 直した名前が既にあるときは実行できない印を付ける()
    {
        using var t = new TempDir();
        File(t, "a.png");
        var m = ExtensionMismatchFinder.Check(File(t, "a.pdf"), Png);

        Assert.NotNull(m?.Problem);
    }

    [Fact]
    public void 実際のMagikaで日本語の名前のpdf偽装を見つける()
    {
        using var t = new TempDir();
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        var fake = t.Combine("見積書（確認用）.pdf");
        var real = t.Combine("本物.png");
        System.IO.File.WriteAllBytes(fake, png);
        System.IO.File.WriteAllBytes(real, png);
        var service = new ContentTypeService(new MagikaDetector());

        var m = ExtensionMismatchFinder.Check(new FileInfo(fake), service.Detect(fake)!);
        Assert.Equal("見積書（確認用）.png", m?.NewName);
        Assert.Null(ExtensionMismatchFinder.Check(new FileInfo(real), service.Detect(real)!));
    }
}

