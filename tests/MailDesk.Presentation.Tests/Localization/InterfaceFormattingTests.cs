using System.Globalization;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Mailbox;

namespace MailDesk.Presentation.Tests.Localization;

/// <summary>
/// 日期、時間與數字依介面文化格式化，而不是依 Windows 的地區格式：
/// 每個測試先把執行緒的格式文化設成與介面語言不同的地區（模擬地區格式與介面語言不一致的電腦），
/// 再以啟動時相同的方式改用介面文化，確認顯示的文字是介面語言的慣例。
/// </summary>
public sealed class InterfaceFormattingTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");

    // 2026-12-08（星期二）上午 10:00，台北時間
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 10, 0, 0, TimeSpan.FromHours(8));

    [Theory]
    [InlineData("zh-TW", "zh-TW")]
    [InlineData("en", "en")]
    [InlineData("qps-ploc", "en")]
    public void The_formatting_culture_is_the_interface_culture_and_english_for_the_pseudo_locale(string interfaceCulture, string expected) =>
        Assert.Equal(expected, InterfaceCulture.FormattingCulture(CultureInfo.GetCultureInfo(interfaceCulture)).Name);

    [Fact]
    public void An_english_interface_on_a_traditional_chinese_region_shows_english_weekdays_months_and_times()
    {
        (string weekday, string month, string older, string full, string group) = Format(InterfaceCulture.English, region: "zh-TW", () => (
            ThreadRowText.Time(Now.AddDays(-3), Now, Zone),
            ThreadRowText.Time(new DateTimeOffset(2026, 3, 5, 9, 0, 0, TimeSpan.FromHours(8)), Now, Zone),
            ThreadRowText.Time(new DateTimeOffset(2025, 3, 5, 9, 0, 0, TimeSpan.FromHours(8)), Now, Zone),
            ThreadRowText.FullTime(Now, Zone),
            new DateGroup(DateGroupKind.Month, 2026, 11).Title));

        Assert.Equal("Sat", weekday);
        Assert.Equal("March 5", month);
        Assert.Equal("3/5/2025", older);
        Assert.Equal("Tuesday, December 8, 2026 10:00 AM", full.Replace(' ', ' '));
        Assert.Equal("November 2026", group);
    }

    [Fact]
    public void A_traditional_chinese_interface_on_an_english_region_shows_taiwanese_weekdays_months_and_times()
    {
        (string weekday, string month, string older, string full, string group) = Format(InterfaceCulture.TraditionalChinese, region: "en-US", () => (
            ThreadRowText.Time(Now.AddDays(-3), Now, Zone),
            ThreadRowText.Time(new DateTimeOffset(2026, 3, 5, 9, 0, 0, TimeSpan.FromHours(8)), Now, Zone),
            ThreadRowText.Time(new DateTimeOffset(2025, 3, 5, 9, 0, 0, TimeSpan.FromHours(8)), Now, Zone),
            ThreadRowText.FullTime(Now, Zone),
            new DateGroup(DateGroupKind.Month, 2026, 11).Title));

        Assert.Equal("週六", weekday);
        Assert.Equal("3月5日", month);
        Assert.Equal("2025/3/5", older);
        Assert.Equal("2026年12月8日 星期二 上午10:00", full);
        Assert.Equal("2026年11月", group);
    }

    [Theory]
    [InlineData("en", "1.5 KB", "12,345")]
    [InlineData("zh-TW", "1.5 KB", "12,345")]
    public void Sizes_and_counts_use_the_interface_conventions_even_when_the_region_writes_numbers_differently(string interfaceCulture, string size, string count)
    {
        (string formattedSize, string formattedCount, string bytes) = Format(CultureInfo.GetCultureInfo(interfaceCulture), region: "de-DE", () => (
            ComposeAttachmentItem.FormatSize(1536),
            12345.ToString("N0", CultureInfo.CurrentCulture),
            ComposeAttachmentItem.FormatSize(512)));

        Assert.Equal(size, formattedSize);
        Assert.Equal(count, formattedCount);
        Assert.Equal(interfaceCulture == "en" ? "512 bytes" : "512 位元組", bytes);
    }

    [Fact]
    public void The_pseudo_locale_formats_like_english_inside_its_bracketed_text()
    {
        string size = Format(PseudoLocalization.Culture, region: "de-DE", () => ComposeAttachmentItem.FormatSize(1536));

        Assert.StartsWith("[1.5 KB", size, StringComparison.Ordinal);
    }

    /// <summary>
    /// 先以 <paramref name="region"/> 作為執行緒的格式文化（Windows 的地區格式），再設定介面文化並改用它的格式文化；
    /// 只改目前執行緒，結束時還原，不影響其他平行執行的測試。
    /// </summary>
    private static T Format<T>(CultureInfo interfaceCulture, string region, Func<T> action)
    {
        CultureInfo originalUi = CultureInfo.CurrentUICulture;
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(region);
            CultureInfo.CurrentUICulture = interfaceCulture;
            CultureInfo.CurrentCulture = InterfaceCulture.FormattingCulture(interfaceCulture);
            return action();
        }
        finally
        {
            CultureInfo.CurrentUICulture = originalUi;
            CultureInfo.CurrentCulture = original;
        }
    }
}
