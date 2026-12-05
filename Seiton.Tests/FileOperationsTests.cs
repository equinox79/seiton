using Seiton.Services;

namespace Seiton.Tests;

/// <summary>
/// 実際のシェル（IFileOperation）でファイルを動かし、Ctrl+Z の記録（アプリ内のスタック）で戻せることを確かめる。
/// 元に戻す履歴は static で共有されるので、このクラスのテストは 1 つずつ順に走らせる（コレクションで直列化）。
/// </summary>
[Collection("FileOperations")]
public class FileOperationsTests
{
    private static async Task DrainUndoAsync()
    {
        // 前のテストの記録が残っていても影響しないよう、空にしてから始める
        while (await FileOperations.UndoAsync(IntPtr.Zero) is not null) { }
    }

    [Fact]
    public async Task 日付の振り分け_行き先を作って移し_Undoで全部戻って作ったフォルダーも消える()
    {
        await DrainUndoAsync();
        using var t = new TempDir();
        var a = t.File("a.txt");
        var b = t.File("b.txt");
        var c = t.File("c.txt");
        t.Dir("existing");

        var moved = await FileOperations.MoveToFoldersAsync(IntPtr.Zero, new (string, string)[]
        {
            (a, t.Combine("2024-03")),
            (b, t.Combine("2024-03")),
            (c, t.Combine("existing")),
        }, "テスト振り分け");

        Assert.Equal(3, moved);
        Assert.Equal(new[] { "2024-03", "2024-03/a.txt", "2024-03/b.txt", "existing", "existing/c.txt" }, t.Tree());

        Assert.Equal("テスト振り分け", await FileOperations.UndoAsync(IntPtr.Zero)); // 1 回で全部
        Assert.Equal(new[] { "a.txt", "b.txt", "c.txt", "existing" }, t.Tree());      // 作った 2024-03 は消え、元からある existing は残る
    }

    [Fact]
    public async Task 移動_同じフォルダーへの移動は何もしない()
    {
        await DrainUndoAsync();
        using var t = new TempDir();
        var a = t.File("a.txt");

        var moved = await FileOperations.MoveToFoldersAsync(IntPtr.Zero, new (string, string)[] { (a, t.Path) }, "何もしない");

        Assert.Equal(0, moved);
        Assert.Null(await FileOperations.UndoAsync(IntPtr.Zero)); // 記録も残らない
    }

    [Fact]
    public async Task 一括改名_まとめて変わり_Undoで全部元の名前に戻る()
    {
        await DrainUndoAsync();
        using var t = new TempDir();
        var a = t.File("memo (2).txt");
        var b = t.File("photo - コピー.txt");

        var done = await FileOperations.RenameManyAsync(IntPtr.Zero, new[] { (a, "memo.txt"), (b, "photo.txt") }, "テスト改名");

        Assert.Equal(2, done);
        Assert.Equal(new[] { "memo.txt", "photo.txt" }, t.Tree());

        Assert.Equal("テスト改名", await FileOperations.UndoAsync(IntPtr.Zero));
        Assert.Equal(new[] { "memo (2).txt", "photo - コピー.txt" }, t.Tree());
    }

    [Fact]
    public async Task 一括改名_大文字小文字だけの変更もできて戻せる()
    {
        await DrainUndoAsync();
        using var t = new TempDir();
        var a = t.File("Report.txt");

        await FileOperations.RenameManyAsync(IntPtr.Zero, new[] { (a, "report.txt") }, "大小");
        Assert.Equal(new[] { "report.txt" }, t.Tree());

        await FileOperations.UndoAsync(IntPtr.Zero);
        Assert.Equal(new[] { "Report.txt" }, t.Tree());
    }

    [Fact]
    public async Task 削除_ごみ箱へ送り_Undoで元の場所と名前に戻る()
    {
        await DrainUndoAsync();
        using var t = new TempDir();
        var a = t.File("gone.txt", "bye");

        await FileOperations.DeleteAsync(IntPtr.Zero, new[] { a });
        Assert.Empty(t.Tree());

        await FileOperations.UndoAsync(IntPtr.Zero);
        Assert.Equal(new[] { "gone.txt" }, t.Tree());
        Assert.Equal("bye", File.ReadAllText(a));
    }
}
