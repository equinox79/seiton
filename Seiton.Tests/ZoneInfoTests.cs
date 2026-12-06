using Seiton.Services;
using Xunit;

namespace Seiton.Tests;

public class ZoneInfoTests
{
    [Theory]
    [InlineData(3, true)]   // インターネット
    [InlineData(4, true)]   // 制限付き
    [InlineData(2, false)]  // 信頼済み
    [InlineData(1, false)]  // イントラネット
    public void ダウンロード元の印を見分ける(int zoneId, bool untrusted)
    {
        using var t = new TempDir();
        var path = Path.Combine(t.Path, "a.txt");
        File.WriteAllText(path, "x");
        File.WriteAllText(path + ":Zone.Identifier", $"[ZoneTransfer]\r\nZoneId={zoneId}\r\n");
        Assert.Equal(untrusted, ZoneInfo.IsUntrusted(path));
    }

    [Fact]
    public void 印が無いファイルは信頼できるものとして扱う()
    {
        using var t = new TempDir();
        var path = Path.Combine(t.Path, "b.txt");
        File.WriteAllText(path, "x");
        Assert.False(ZoneInfo.IsUntrusted(path));
        Assert.False(ZoneInfo.IsUntrusted(Path.Combine(t.Path, "none.txt")));
    }
}
