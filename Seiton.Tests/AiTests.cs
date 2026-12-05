using System.IO.Compression;
using System.Text;
using Seiton.Services;

namespace Seiton.Tests;

public class ContentReaderTests
{
    [Fact]
    public void UTF8_BOMあり_なし_どちらも正しく読む()
    {
        using var t = new TempDir();
        var bom = t.Combine("bom.txt");
        File.WriteAllText(bom, "請求書 サンプル商事\r\n", new UTF8Encoding(true));
        var noBom = t.Combine("nobom.txt");
        File.WriteAllText(noBom, "請求書 サンプル商事\r\n", new UTF8Encoding(false));

        Assert.Equal("請求書 サンプル商事", ContentReader.Read(bom, 1500));
        Assert.Equal("請求書 サンプル商事", ContentReader.Read(noBom, 1500));
    }

    [Fact]
    public void ShiftJIS_を判定して読む()
    {
        using var t = new TempDir();
        var p = t.Combine("sjis.txt");
        File.WriteAllBytes(p, Encoding.GetEncoding(932).GetBytes("買い物リスト 牛乳 卵"));

        Assert.Equal("買い物リスト 牛乳 卵", ContentReader.Read(p, 1500));
    }

    [Fact]
    public void UTF16_を読む()
    {
        using var t = new TempDir();
        var p = t.Combine("u16.txt");
        File.WriteAllText(p, "議事録 2026年11月27日", Encoding.Unicode); // BOM つき

        Assert.Equal("議事録 2026年11月27日", ContentReader.Read(p, 1500));
    }

    [Fact]
    public void 上限で切っても_日本語の途中で文字化けしない()
    {
        // 以前の不具合: 上限で切った末尾が文字の途中だと、UTF-8 と判定できず Shift_JIS として読んで化けた
        using var t = new TempDir();
        var p = t.Combine("long.txt");
        File.WriteAllText(p, new string('あ', 5000), new UTF8Encoding(false));

        var text = ContentReader.Read(p, 100)!;

        Assert.Equal(100, text.Length);
        Assert.All(text, c => Assert.Equal('あ', c));
    }

    [Fact]
    public void 末尾が改行でも_UTF8として読める()
    {
        // 以前の不具合: 末尾を 3 バイト落とす処理で、短いファイルでも文字の途中で切れて失敗した
        using var t = new TempDir();
        var p = t.Combine("short.txt");
        File.WriteAllText(p, "定例ミーティング議事録 参加者 田中\r\n", new UTF8Encoding(true));

        Assert.Equal("定例ミーティング議事録 参加者 田中", ContentReader.Read(p, 1500));
    }

    [Fact]
    public void docx_pptx_xlsx_から文字を取り出す()
    {
        using var t = new TempDir();
        var docx = MakeZip(t.Combine("a.docx"), ("word/document.xml", "<w:document><w:p><w:r><w:t>出張報告書 大阪</w:t></w:r></w:p></w:document>"));
        var pptx = MakeZip(t.Combine("a.pptx"), ("ppt/slides/slide1.xml", "<p:sld><a:p><a:t>新製品の発表</a:t></a:p></p:sld>"));
        var xlsx = MakeZip(t.Combine("a.xlsx"), ("xl/sharedStrings.xml", "<sst><si><t>売上</t></si><si><t>合計</t></si></sst>"));

        Assert.Equal("出張報告書 大阪", ContentReader.Read(docx, 1500));
        Assert.Equal("新製品の発表", ContentReader.Read(pptx, 1500));
        Assert.Equal("売上 合計", ContentReader.Read(xlsx, 1500));
    }

    [Fact]
    public void 読めない形式_空_壊れた_zip_は_null()
    {
        using var t = new TempDir();
        var jpg = t.File("a.jpg", "binary?");
        var empty = t.File("empty.txt", "   \r\n  ");
        var broken = t.File("broken.docx", "this is not a zip");

        Assert.Null(ContentReader.Read(jpg, 1500));
        Assert.Null(ContentReader.Read(empty, 1500));
        Assert.Null(ContentReader.Read(broken, 1500));
    }

    private static string MakeZip(string path, params (string Name, string Content)[] entries)
    {
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            w.Write(content);
        }
        return path;
    }
}

public class AiNamerTests
{
    [Theory]
    [InlineData("2026-11-30_サンプル商事_請求書", "2026-11-30_サンプル商事_請求書")]
    [InlineData("「議事録」", "議事録")]
    [InlineData("\"定例会議\"", "定例会議")]
    [InlineData("ファイル名: 見積書", "見積書")]
    [InlineData("請求書.pdf", "請求書")]
    [InlineData("請求書\n説明: これは請求書です", "請求書")]
    [InlineData("A___B", "A_B")]
    public void Clean_答えをファイル名に整える(string answer, string expected) =>
        Assert.Equal(expected, AiNamer.Clean(answer));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a/b")]               // 使えない文字
    [InlineData("<日付>_買い物リスト")]   // 書式の置き場所
    [InlineData("yyyy-MM-dd_メモ")]
    [InlineData("日付_相手先_請求書")]
    public void Clean_使えない答えは捨てる(string answer) => Assert.Null(AiNamer.Clean(answer));

    [Fact]
    public void Clean_長い名前は60文字までに切る()
    {
        var name = AiNamer.Clean(new string('あ', 200));
        Assert.Equal(60, name!.Length);
    }

    [Theory]
    [InlineData("2026年11月30日 請求書", "2026-11-30_請求書", "2026-11-30_請求書")]
    [InlineData("2026年1月5日 メモ", "2026-01-05_メモ", "2026-01-05_メモ")]
    [InlineData("発行 2026-11-30", "2026-11-30_請求書", "2026-11-30_請求書")]
    [InlineData("発行 2026/11/30", "2026-11-30_請求書", "2026-11-30_請求書")]
    [InlineData("買い物リスト 牛乳 卵", "2023-10-01_買い物リスト", "買い物リスト")]  // 書かれていない日付は外す
    [InlineData("2026年11月30日", "2026-11-29_請求書", "請求書")]                    // 別の日付は外す
    public void 先頭の日付は中身に書かれているときだけ残す(string content, string name, string expected) =>
        Assert.Equal(expected, AiNamer.DropUnsupportedDate(name, content));

    [Fact]
    public void 日付だけの名前で裏が取れなければ_null()
    {
        Assert.Null(AiNamer.DropUnsupportedDate("2023-10-01", "何も書かれていない"));
        Assert.Null(AiNamer.DropUnsupportedDate(null, "x"));
        Assert.Equal("請求書", AiNamer.DropUnsupportedDate("請求書", "x")); // 日付が無い名前はそのまま
    }

    /// <summary>実際に Ollama（qwen2.5:3b）を呼ぶ。動いていなければ何もせず通す。遅いので -Fast では省く。</summary>
    [Fact]
    [Trait("Category", "Ollama")]
    public async Task Ollama_請求書の中身から名前を考える()
    {
        if (await OllamaClient.CheckAsync(CancellationToken.None) is not null) return; // Ollama が無い環境では省略

        using var t = new TempDir();
        var p = t.File("scan0001.txt", "請求書 株式会社サンプル商事 御中 発行日 2026年11月30日 請求番号 INV-2026-0042 11月分 システム保守料 金額 110,000円");

        var name = await AiNamer.SuggestAsync(p, CancellationToken.None);

        Assert.NotNull(name);
        Assert.StartsWith("2026-11-30", name);
        Assert.Contains("請求書", name);
    }
}
