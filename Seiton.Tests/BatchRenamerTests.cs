using Seiton.Services;

namespace Seiton.Tests;

public class BatchRenamerTests
{
    private static List<RenameTarget> Targets(params string[] files) =>
        files.Select(f => new RenameTarget(f, false, new DateTime(2026, 3, 5))).ToList();

    private static Dictionary<string, string> Names(List<RenameProposal> plan) =>
        plan.ToDictionary(p => p.Target.Name, p => p.NewName);

    [Fact]
    public void RemoveCopy_取り除くのは末尾のコピー表記だけで拡張子は残る()
    {
        using var t = new TempDir();
        var files = new[] { "memo (2).txt", "photo - コピー.txt", "doc - Copy (3).pdf", "report.txt", "a (1) (2).txt" }
            .Select(n => t.File(n)).ToArray();

        var plan = BatchRenamer.Plan(Targets(files), new RenameOptions(RenameMode.RemoveCopy));
        var names = Names(plan);

        Assert.Equal("memo.txt", names["memo (2).txt"]);
        Assert.Equal("photo.txt", names["photo - コピー.txt"]);
        Assert.Equal("doc.pdf", names["doc - Copy (3).pdf"]);
        Assert.Equal("report.txt", names["report.txt"]);
        Assert.Equal("a.txt", names["a (1) (2).txt"]);
        Assert.False(plan.Single(p => p.Target.Name == "report.txt").Changes);
    }

    [Fact]
    public void Replace_大文字小文字を区別せず置き換え_拡張子は対象外()
    {
        using var t = new TempDir();
        var files = new[] { "IMG_001.jpg", "img_002.jpg", "txt_memo.txt" }.Select(n => t.File(n)).ToArray();

        var plan = BatchRenamer.Plan(Targets(files), new RenameOptions(RenameMode.Replace, Find: "img_", Replacement: "旅行_"));
        var names = Names(plan);

        Assert.Equal("旅行_001.jpg", names["IMG_001.jpg"]);
        Assert.Equal("旅行_002.jpg", names["img_002.jpg"]);
        Assert.Equal("txt_memo.txt", names["txt_memo.txt"]);

        // 拡張子の文字を探しても、拡張子は変わらない
        var ext = BatchRenamer.Plan(Targets(files[2]), new RenameOptions(RenameMode.Replace, Find: "txt", Replacement: "x"));
        Assert.Equal("x_memo.txt", ext.Single().NewName);
    }

    [Fact]
    public void Replace_探す文字が空なら何も変えない()
    {
        using var t = new TempDir();
        var plan = BatchRenamer.Plan(Targets(t.File("a.txt")), new RenameOptions(RenameMode.Replace, Find: "", Replacement: "z"));
        Assert.False(plan.Single().Changes);
    }

    [Fact]
    public void DatePrefix_更新日時を付け_すでに日付があれば付けない()
    {
        using var t = new TempDir();
        var plain = t.File("report.txt");
        var dated = t.File("2026-01-02_report.txt");
        var compact = t.File("20260102 memo.txt");

        var plan = BatchRenamer.Plan(Targets(plain, dated, compact), new RenameOptions(RenameMode.DatePrefix));
        var names = Names(plan);

        Assert.Equal("2026-03-05_report.txt", names["report.txt"]);
        Assert.Equal("2026-01-02_report.txt", names["2026-01-02_report.txt"]);
        Assert.Equal("20260102 memo.txt", names["20260102 memo.txt"]);
    }

    [Fact]
    public void Numbering_連番は2桁以上で件数に合わせて桁が増える()
    {
        using var t = new TempDir();
        var few = Enumerable.Range(0, 3).Select(i => t.File($"x{i}.jpg")).ToArray();
        var plan = BatchRenamer.Plan(Targets(few), new RenameOptions(RenameMode.Numbering, BaseName: "旅行"));
        Assert.Equal(new[] { "旅行_01.jpg", "旅行_02.jpg", "旅行_03.jpg" }, plan.Select(p => p.NewName));

        using var big = new TempDir();
        var many = Enumerable.Range(0, 100).Select(i => big.File($"f{i:000}.txt")).ToArray();
        var plan100 = BatchRenamer.Plan(Targets(many), new RenameOptions(RenameMode.Numbering, BaseName: "n"));
        Assert.Equal("n_001.txt", plan100[0].NewName);
        Assert.Equal("n_100.txt", plan100[99].NewName);
    }

    [Fact]
    public void Numbering_名前が空なら何も変えない()
    {
        using var t = new TempDir();
        var plan = BatchRenamer.Plan(Targets(t.File("a.txt")), new RenameOptions(RenameMode.Numbering, BaseName: ""));
        Assert.False(plan.Single().Changes);
    }

    [Fact]
    public void 衝突_すでにある名前は理由つきで実行から外れる()
    {
        using var t = new TempDir();
        var copy = t.File("report (1).txt");
        t.File("report.txt");

        var p = BatchRenamer.Plan(Targets(copy), new RenameOptions(RenameMode.RemoveCopy)).Single();

        Assert.Equal("同じ名前がすでにあります", p.Problem);
        Assert.False(p.Changes);
    }

    [Fact]
    public void 衝突_案どうしが同じ名前になれば両方外れる()
    {
        using var t = new TempDir();
        var a = t.File("report (1).txt");
        var b = t.File("report (2).txt");

        var plan = BatchRenamer.Plan(Targets(a, b), new RenameOptions(RenameMode.RemoveCopy));

        Assert.All(plan, p => Assert.Equal("ほかの案と同じ名前になります", p.Problem));
        Assert.DoesNotContain(plan, p => p.Changes);
    }

    [Fact]
    public void 衝突_大文字小文字だけの変更は自分自身との衝突にしない()
    {
        using var t = new TempDir();
        var f = t.File("Report.txt");
        var p = BatchRenamer.Plan(Targets(f), new RenameOptions(RenameMode.Replace, Find: "Report", Replacement: "report")).Single();
        Assert.Null(p.Problem);
        Assert.True(p.Changes);
    }

    [Fact]
    public void 使えない文字と空の名前は実行から外れる()
    {
        using var t = new TempDir();
        var f = t.File("a.txt");

        var invalid = BatchRenamer.Plan(Targets(f), new RenameOptions(RenameMode.Replace, Find: "a", Replacement: "a?b")).Single();
        Assert.Equal("使えない文字が含まれます", invalid.Problem);

        var empty = BatchRenamer.Plan(Targets(f), new RenameOptions(RenameMode.Replace, Find: "a", Replacement: "")).Single();
        Assert.Equal("名前が空になります", empty.Problem);
    }

    [Fact]
    public void フォルダーは拡張子を持たず名前全体が対象()
    {
        using var t = new TempDir();
        var dir = t.Dir("写真 (1)");
        var plan = BatchRenamer.Plan(new[] { new RenameTarget(dir, true, DateTime.Now) }, new RenameOptions(RenameMode.RemoveCopy));
        Assert.Equal("写真", plan.Single().NewName);
    }

    [Fact]
    public void Ai_考えた名前を使い_読めないものは理由を出し_まだのものは変えない()
    {
        using var t = new TempDir();
        var done = t.File("scan0001.txt");
        var unreadable = t.File("IMG_1.jpg");
        var pending = t.File("Untitled.txt");
        var ai = new Dictionary<string, string?> { [done] = "2026-11-30_請求書", [unreadable] = null };

        var plan = BatchRenamer.Plan(Targets(done, unreadable, pending), new RenameOptions(RenameMode.Ai, AiNames: ai));
        var byName = plan.ToDictionary(p => p.Target.Name);

        Assert.Equal("2026-11-30_請求書.txt", byName["scan0001.txt"].NewName);
        Assert.True(byName["scan0001.txt"].Changes);
        Assert.Equal("中身を読めません", byName["IMG_1.jpg"].Problem);
        Assert.False(byName["Untitled.txt"].Changes);
        Assert.Null(byName["Untitled.txt"].Problem);
    }
}
