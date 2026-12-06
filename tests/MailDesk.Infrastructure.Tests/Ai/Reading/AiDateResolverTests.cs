using MailDesk.Infrastructure.Ai.PostProcessing;

namespace MailDesk.Infrastructure.Tests.Ai.Reading;

public sealed class AiDateResolverTests
{
    /// <summary>2026-12-15 是星期二。</summary>
    private static readonly DateOnly Tuesday = new(2026, 12, 15);

    public static TheoryData<string, string?> FromTuesday => new()
    {
        // 明確的日期
        { "2026-12-20", "2026-12-20" },
        { "2026/12/20", "2026-12-20" },
        { "2027.01.05", "2027-01-05" },
        { "12月20日", "2026-12-20" },
        { "12月20號", "2026-12-20" },
        { "12 月 20 日下午 3 點", "2026-12-20" },
        { "十二月二十日", "2026-12-20" },
        { "二〇二七年一月五日", "2027-01-05" },
        { "2027年1月5日", "2027-01-05" },
        { "12/20", "2026-12-20" },
        { "12/20/2026", "2026-12-20" },
        { "25/12", "2026-12-25" },
        { "Dec 20", "2026-12-20" },
        { "December 20th, 2026", "2026-12-20" },
        { "by Dec. 20 at 5pm", "2026-12-20" },
        { "20 December", "2026-12-20" },
        { "the 20th of Dec", "2026-12-20" },
        { "下個月10號", "2027-01-10" },
        { "下个月10日", "2027-01-10" },
        { "本月20日", "2026-12-20" },
        { "12月10日（週四）", "2026-12-10" },

        // 跨年：沒有年份時取最接近的那一年
        { "1月5日", "2027-01-05" },
        { "1/5", "2027-01-05" },
        { "Jan 5", "2027-01-05" },

        // 相對的日子
        { "today", "2026-12-15" },
        { "今天下班前", "2026-12-15" },
        { "tomorrow", "2026-12-16" },
        { "明天", "2026-12-16" },
        { "明日中午", "2026-12-16" },
        { "後天", "2026-12-17" },
        { "后天", "2026-12-17" },
        { "the day after tomorrow", "2026-12-17" },
        { "大後天", "2026-12-18" },
        { "三天後", "2026-12-18" },
        { "3天內", "2026-12-18" },
        { "兩天後", "2026-12-17" },
        { "in 3 days", "2026-12-18" },
        { "within 10 days", "2026-12-25" },

        // 星期（一週從星期一開始）
        { "下週三", "2026-12-23" },
        { "下周三", "2026-12-23" },
        { "下星期三", "2026-12-23" },
        { "下個禮拜三", "2026-12-23" },
        { "下下週一", "2026-12-28" },
        { "這週五", "2026-12-18" },
        { "本週五", "2026-12-18" },
        { "週五", "2026-12-18" },
        { "星期天", "2026-12-20" },
        { "上週五", "2026-12-11" },
        { "next Friday", "2026-12-25" },
        { "this Friday", "2026-12-18" },
        { "Friday", "2026-12-18" },
        { "by Fri 5pm", "2026-12-18" },
        { "Tuesday", "2026-12-15" },
        { "Monday next week", "2026-12-21" },
        { "last Monday", "2026-12-07" },
        { "EOD Friday", "2026-12-18" },
        { "EOD", "2026-12-15" },
        { "end of day", "2026-12-15" },

        // 無法確定到日
        { "next week", null },
        { "下週", null },
        { "12月", null },
        { "December", null },
        { "ASAP", null },
        { "盡快", null },
        { "月底前", null },
        { "Q1", null },
        { "", null },
        { "2月30日", null },
        { "13/13", null },
        { "12/10 or 12/11", null },
        { "Dec 10 - Dec 12", null },
    };

    [Theory]
    [MemberData(nameof(FromTuesday))]
    public void Deadlines_resolve_to_a_day_relative_to_the_mail_date_or_to_nothing(string text, string? expected) =>
        Assert.Equal(expected is null ? null : DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), AiDateResolver.Resolve(text, Tuesday));

    [Theory]
    [InlineData("2026-12-30", "下週一", "2027-01-04")]
    [InlineData("2026-12-30", "next Monday", "2027-01-04")]
    [InlineData("2026-12-31", "明天", "2027-01-01")]
    [InlineData("2026-12-28", "1月3日", "2027-01-03")]
    [InlineData("2027-01-03", "12月28日", "2026-12-28")]
    [InlineData("2027-01-03", "12/28", "2026-12-28")]
    [InlineData("2026-12-20", "Jan 2nd", "2027-01-02")]
    [InlineData("2028-02-27", "2月29日", "2028-02-29")]
    [InlineData("2026-12-27", "週一", "2026-12-28")]
    [InlineData("2026-12-27", "下週一", "2026-12-28")]
    public void Dates_across_the_year_boundary_use_the_nearest_year(string baseDate, string text, string expected) =>
        Assert.Equal(
            DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            AiDateResolver.Resolve(text, DateOnly.Parse(baseDate, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void A_missing_text_has_no_date() => Assert.Null(AiDateResolver.Resolve(null, Tuesday));
}
