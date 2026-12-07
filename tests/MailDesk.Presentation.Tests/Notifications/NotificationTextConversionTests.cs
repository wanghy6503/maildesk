using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Notifications;
using MailDesk.Presentation.Tests.Reading;

namespace MailDesk.Presentation.Tests.Notifications;

/// <summary>
/// 通知的文字轉換：與清單使用同一個顯示轉換服務，所以通知與清單看到的是同樣的文字。
/// </summary>
public sealed class NotificationTextConversionTests
{
    private static readonly AccountId Account = new(7);

    private readonly FakeDisplayConversion _display = new();
    private readonly DisplayNotificationTextConversion _conversion;

    public NotificationTextConversionTests() => _conversion = new DisplayNotificationTextConversion(_display);

    [Fact]
    public void Nothing_is_converted_while_the_display_conversion_is_off()
    {
        Assert.Equal("请看说明", _conversion.Convert(Account, "请看说明"));
        Assert.Empty(_display.Converted);
    }

    [Fact]
    public void The_global_mode_applies_to_the_notification_text()
    {
        _display.GlobalMode = ChineseConversionMode.TaiwanPhrases;

        Assert.Equal("請看說明", _conversion.Convert(Account, "请看说明"));
        Assert.Equal(["请看说明"], _display.Converted);
    }

    [Fact]
    public void An_account_that_overrides_the_global_mode_is_converted_with_its_own()
    {
        _display.GlobalMode = ChineseConversionMode.TaiwanPhrases;
        _display.AccountModes[Account] = ChineseConversionMode.Off;

        Assert.Equal("请看说明", _conversion.Convert(Account, "请看说明"));
        Assert.Empty(_display.Converted);
    }
}
