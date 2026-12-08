using MailDesk.Desktop.Updates;

namespace MailDesk.WebView.Tests.Integration;

/// <summary>
/// 發行物中寫入的更新來源只接受 https 網址與絕對路徑的目錄；其他值視同沒有設定，更新功能關閉。
/// 放在這個測試專案是因為它參考桌面程式的組件。
/// </summary>
public sealed class UpdateFeedSourceTests
{
    [Theory]
    [InlineData("https://example.com/maildesk/releases")]
    [InlineData("  https://example.com/maildesk/releases  ")]
    [InlineData(@"C:\MailDesk\releases")]
    [InlineData(@"\\fileserver.example.com\releases\maildesk")]
    public void An_https_url_or_a_fully_qualified_directory_is_accepted(string value) =>
        Assert.Equal(value.Trim(), UpdateFeed.Accept(value));

    [Theory]
    [InlineData("http://example.com/maildesk/releases")]
    [InlineData("file:///C:/MailDesk/releases")]
    [InlineData("ftp://example.com/releases")]
    [InlineData(@"releases\maildesk")]
    [InlineData(@"C:releases")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Any_other_value_turns_updates_off(string? value) =>
        Assert.Null(UpdateFeed.Accept(value));
}
