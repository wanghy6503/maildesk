using System.Globalization;
using System.Text;
using MailDesk.Infrastructure.Mime;
using MimeKit;

namespace MailDesk.Infrastructure.Tests.Mime;

/// <summary>
/// 啟動設定放寬 MimeKit 的單一標頭長度上限。抓取摘要時的完整驗證（經由 IMAP 伺服器）在整合測試；
/// 這裡驗證設定本身，以及以預設解析選項解析超過 16 KB 的 References 不再失敗。
/// </summary>
public sealed class MimeStartupTests
{
    [Fact]
    public void Configure_raises_the_default_header_limit_so_a_references_header_over_16_kb_parses()
    {
        var references = new StringBuilder("References:");
        foreach (int i in Enumerable.Range(0, 600))
        {
            references.Append(CultureInfo.InvariantCulture, $" <thread-message-{i:D4}@example.com>\r\n");
        }

        byte[] raw = Encoding.ASCII.GetBytes(
            "From: alice@example.com\r\nSubject: Long thread\r\nMessage-ID: <long@example.com>\r\n"
            + references + "Content-Type: text/plain\r\n\r\nBody\r\n");
        Assert.True(raw.Length > 16 * 1024 + 1024);
        int before = ParserOptions.Default.MaxHeaderLength;
        try
        {
            MimeStartup.Configure();
            MimeStartup.Configure();

            Assert.Equal(1024 * 1024, ParserOptions.Default.MaxHeaderLength);
            MimeMessage message = MimeMessage.Load(new MemoryStream(raw), TestContext.Current.CancellationToken);
            Assert.Equal(600, message.References.Count);
            Assert.Equal("long@example.com", message.MessageId);
            Assert.NotNull(CodePagesEncodingProvider.Instance.GetEncoding("big5"));
            Assert.Equal("big5", Encoding.GetEncoding("big5").WebName);
        }
        finally
        {
            ParserOptions.Default.MaxHeaderLength = before;
        }
    }
}
