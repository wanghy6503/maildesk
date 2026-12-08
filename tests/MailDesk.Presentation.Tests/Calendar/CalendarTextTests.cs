using System.Globalization;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Calendar;

public sealed class CalendarTextTests
{
    [Theory]
    [InlineData("會議室 https://meet.example.com/abc。", "會議室 |[https://meet.example.com/abc]|。")]
    [InlineData("See www.example.org/path, then", "See |[www.example.org/path -> https://www.example.org/path]|, then")]
    [InlineData("寫信到 host@example.net 詢問", "寫信到 |[host@example.net -> mailto:host@example.net]| 詢問")]
    [InlineData("(https://example.com/a_(b))", "(|[https://example.com/a_(b)]|)")]
    [InlineData("<a href=\"https://evil.example\">click</a>", "<a href=\"|[https://evil.example]|\">click</a>")]
    [InlineData("javascript:alert(1) ftp://example.com file:///c:/x", "javascript:alert(1) ftp://example.com file:///c:/x")]
    [InlineData("線上（https://example.com/會議）結束", "線上（|[https://example.com/會議]|）結束")]
    public void Only_web_addresses_and_mail_addresses_in_plain_text_become_links(string text, string expected)
    {
        IReadOnlyList<CalendarTextSegment> segments = CalendarTextLinks.Split(text);

        Assert.Equal(text, string.Concat(segments.Select(segment => segment.Text)));
        Assert.Equal(expected, string.Join('|', segments.Select(Describe)));
    }

    [Fact]
    public void A_line_longer_than_the_limit_is_left_as_text_but_other_lines_are_linked()
    {
        string text = "https://example.com/" + new string('a', CalendarTextLinks.MaxLineLength) + "\nhttps://example.org";

        IReadOnlyList<CalendarTextSegment> segments = CalendarTextLinks.Split(text);

        Assert.Equal(text, string.Concat(segments.Select(segment => segment.Text)));
        Assert.Equal(["https://example.org"], segments.Where(segment => segment.IsLink).Select(segment => segment.Address));
    }

    [Fact]
    public void Empty_text_has_no_segments()
    {
        Assert.Empty(CalendarTextLinks.Split(string.Empty));
    }

    public static TheoryData<string?, string> Rules => new()
    {
        { "FREQ=DAILY", "每天" },
        { "FREQ=DAILY;INTERVAL=3", "每 3 天" },
        { "FREQ=WEEKLY", "每週的星期四" },
        { "FREQ=WEEKLY;BYDAY=MO,WE,FR", "每週的星期一、星期三、星期五" },
        { "FREQ=WEEKLY;INTERVAL=2;BYDAY=TU;WKST=MO", "每 2 週的星期二" },
        { "FREQ=MONTHLY", "每月 24 日" },
        { "FREQ=MONTHLY;BYMONTHDAY=5", "每月 5 日" },
        { "FREQ=MONTHLY;BYDAY=2TU", "每月的第二個星期二" },
        { "FREQ=MONTHLY;INTERVAL=3;BYDAY=-1FR", "每 3 個月的最後一個星期五" },
        { "FREQ=YEARLY", "每年的12月24日" },
        { "FREQ=YEARLY;BYMONTH=2;BYMONTHDAY=29", "每年的2月29日" },
        { "FREQ=DAILY;COUNT=10", "每天，共 10 次" },
        { "FREQ=WEEKLY;BYDAY=MO;UNTIL=20270131T155959Z", "每週的星期一，到 2027/1/31 為止" },
        { "FREQ=MONTHLY;BYDAY=MO,TU;BYSETPOS=-1", "依自訂的規則重複" },
        { "FREQ=MONTHLY;BYDAY=MO,TU", "依自訂的規則重複" },
        { "FREQ=HOURLY;INTERVAL=2", "依自訂的規則重複" },
        { "FREQ=DAILY;FREQ=WEEKLY", "依自訂的規則重複" },
        { "FREQ=DAILY;INTERVAL=0", "依自訂的規則重複" },
        { "INTERVAL=2", "依自訂的規則重複" },
        { null, "依自訂的規則重複" },
    };

    [Theory]
    [MemberData(nameof(Rules))]
    public void A_recurrence_rule_is_summarised_or_called_custom_when_the_summary_would_guess(string? rule, string expected)
    {
        using CultureScope culture = CultureScope.Chinese();

        Assert.Equal(expected, CalendarRecurrenceText.Describe(rule, new DateOnly(2026, 12, 24), CultureInfo.CurrentCulture));
    }

    [Fact]
    public void A_recurrence_rule_is_summarised_in_English()
    {
        using CultureScope culture = CultureScope.English();

        Assert.Equal("Every 2 weeks on Monday, Wednesday, 5 times", CalendarRecurrenceText.Describe("FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,WE;COUNT=5", new DateOnly(2026, 12, 24), CultureInfo.CurrentCulture));
        Assert.Equal("Monthly on the last Friday", CalendarRecurrenceText.Describe("FREQ=MONTHLY;BYDAY=-1FR", new DateOnly(2026, 12, 24), CultureInfo.CurrentCulture));
    }

    private static string Describe(CalendarTextSegment segment) =>
        segment.Address is null ? segment.Text
        : segment.Address == segment.Text ? $"[{segment.Text}]"
        : $"[{segment.Text} -> {segment.Address}]";
}
