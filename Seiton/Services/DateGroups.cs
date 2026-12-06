using System.Globalization;

namespace Seiton.Services;

/// <summary>更新日時のまとまり（エクスプローラーと同じ: 今日・昨日・今週・先週・今月・先月・今年に入って・かなり前）。キーは新しい順に並ぶ。</summary>
internal static class DateGroups
{
    public static (string Key, string Title) Of(DateTime? modified, DateTime now) =>
        Of(modified, now, CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek);

    public static (string Key, string Title) Of(DateTime? modified, DateTime now, DayOfWeek firstDayOfWeek)
    {
        if (modified is not DateTime m) return ("7", "かなり前");
        var today = now.Date;
        var weekStart = today.AddDays(-(((int)today.DayOfWeek - (int)firstDayOfWeek + 7) % 7));
        var monthStart = new DateTime(today.Year, today.Month, 1);
        var d = m.Date;
        if (d >= today) return ("0", "今日");
        if (d >= today.AddDays(-1)) return ("1", "昨日");
        if (d >= weekStart) return ("2", "今週");
        if (d >= weekStart.AddDays(-7)) return ("3", "先週");
        if (d >= monthStart) return ("4", "今月");
        if (d >= monthStart.AddMonths(-1)) return ("5", "先月");
        if (d.Year == today.Year) return ("6", "今年に入って（今月は含めず）");
        return ("7", "かなり前");
    }
}
