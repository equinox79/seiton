using Seiton.Services;

namespace Seiton.Tests;

public class StartupPlanTests
{
    private const string Home = @"C:\Users\me";
    private const string Pc = "";

    private static (List<string> Paths, int Selected) Resolve(StartupMode mode, string? custom, string[] last, int selected, params string[] existing) =>
        StartupPlan.Resolve(mode, custom, last, selected, Home, Pc, p => existing.Contains(p));

    [Fact]
    public void 前回の続きは前回のタブを復元し_選んでいたタブも戻す()
    {
        var (paths, selected) = Resolve(StartupMode.Last, null, [@"D:\a", @"D:\b"], 1, @"D:\a", @"D:\b");
        Assert.Equal([@"D:\a", @"D:\b"], paths);
        Assert.Equal(1, selected);
    }

    [Fact]
    public void 前回の続きで消えたフォルダーは外し_選択の番号もずらす()
    {
        var (paths, selected) = Resolve(StartupMode.Last, null, [@"D:\gone", @"D:\a", @"D:\b"], 2, @"D:\a", @"D:\b");
        Assert.Equal([@"D:\a", @"D:\b"], paths);
        Assert.Equal(1, selected);
    }

    [Fact]
    public void 前回の続きはPCのタブも戻し_全部消えていたらユーザー_フォルダー()
    {
        Assert.Equal([Pc], Resolve(StartupMode.Last, null, [Pc], 0).Paths);
        Assert.Equal([Home], Resolve(StartupMode.Last, null, [@"D:\gone"], 0).Paths);
        Assert.Equal([Home], Resolve(StartupMode.Last, null, [], 0).Paths);
    }

    [Fact]
    public void 初期値は前回のタブに関係なくユーザー_フォルダー()
    {
        var (paths, selected) = Resolve(StartupMode.Default, @"D:\x", [@"D:\a"], 0, @"D:\a", @"D:\x");
        Assert.Equal([Home], paths);
        Assert.Equal(0, selected);
    }

    [Fact]
    public void 指定したフォルダーを開き_無ければユーザー_フォルダー()
    {
        Assert.Equal([@"D:\x"], Resolve(StartupMode.Custom, @"D:\x", [@"D:\a"], 0, @"D:\x").Paths);
        Assert.Equal([Home], Resolve(StartupMode.Custom, @"D:\missing", [@"D:\a"], 0, @"D:\a").Paths);
        Assert.Equal([Home], Resolve(StartupMode.Custom, "  ", [], 0).Paths);
    }

    [Theory]
    [InlineData("Last", "Last")]
    [InlineData("Default", "Default")]
    [InlineData("Custom", "Custom")]
    [InlineData("", "Last")]
    [InlineData(null, "Last")]
    [InlineData("99", "Last")]
    [InlineData("でたらめ", "Last")]
    public void 設定の文字を読み_分からなければ前回の続き(string? text, string expected) =>
        Assert.Equal(expected, StartupPlan.Parse(text).ToString());
}
