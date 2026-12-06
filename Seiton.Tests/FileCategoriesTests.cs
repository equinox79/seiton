using Seiton.Services;
using Xunit;

namespace Seiton.Tests;

public class FileCategoriesTests
{
    [Theory]
    [InlineData(".png", "画像")]
    [InlineData(".PNG", "画像")]
    [InlineData(".webp", "画像")]
    [InlineData(".wav", "音声")]
    [InlineData(".mp4", "動画")]
    [InlineData(".ps1", "スクリプト")]
    [InlineData(".pdf", "PDF")]
    [InlineData(".zip", "アーカイブファイル")]
    [InlineData(".lcthumb", "その他")]
    [InlineData("", "その他")]
    public void 拡張子から短いラベルに分類する(string extension, string label)
    {
        Assert.Equal(label, FileCategories.Of(extension).Label);
    }

    [Fact]
    public void フォルダーはどの分類より先に並ぶ()
    {
        Assert.True(string.CompareOrdinal(FileCategories.FolderKey, FileCategories.Of(".png").Key) < 0);
    }

    [Theory]
    [InlineData("image", "画像")]
    [InlineData("archive", "アーカイブファイル")]
    [InlineData("executable", "アプリ")]
    [InlineData("code", "コード")]
    [InlineData("???", "その他")]
    public void 中身の判定のグループから分類する(string group, string label)
    {
        Assert.Equal(label, FileCategories.OfGroup(group).Label);
    }

    [Fact]
    public void すべての分類に色がある()
    {
        foreach (var extension in new[] { ".png", ".mp4", ".wav", ".pdf", ".docx", ".xlsx", ".pptx", ".zip", ".ps1", ".cs", ".exe", ".ttf", ".zzz" })
        {
            var color = FileCategories.ColorOf(FileCategories.Of(extension).Key);
            Assert.Matches("^#[0-9A-F]{6}$", color);
        }
    }
}