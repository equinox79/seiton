using Seiton.Services;
using Xunit;

namespace Seiton.Tests;

public class DateGroupsTests
{
    private static readonly DateTime Now = new(2026, 12, 16, 15, 0, 0); // 水曜

    [Theory]
    [InlineData("2026-12-16 00:01", "今日")]
    [InlineData("2026-12-15 23:59", "昨日")]
    [InlineData("2026-12-14 10:00", "今週")]   // 月曜始まり
    [InlineData("2026-12-13 10:00", "先週")]
    [InlineData("2026-12-07 10:00", "先週")]
    [InlineData("2026-12-03 10:00", "今月")]
    [InlineData("2026-11-20 10:00", "先月")]
    [InlineData("2026-03-01 10:00", "今年に入って（今月は含めず）")]
    [InlineData("2025-12-31 10:00", "かなり前")]
    public void エクスプローラーと同じ分け方(string modified, string expected)
    {
        Assert.Equal(expected, DateGroups.Of(DateTime.Parse(modified), Now, DayOfWeek.Monday).Title);
    }

    [Fact]
    public void 新しいほどキーが小さい()
    {
        Assert.True(string.CompareOrdinal(DateGroups.Of(Now, Now, DayOfWeek.Monday).Key, DateGroups.Of(new DateTime(2020, 1, 1), Now, DayOfWeek.Monday).Key) < 0);
    }
}
