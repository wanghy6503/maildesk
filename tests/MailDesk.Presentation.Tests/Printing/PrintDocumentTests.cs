using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Presentation.Printing;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Printing;

/// <summary>列印文件的內容：標頭欄位、跳脫、分頁、文件自己的政策與每封郵件的影子根。</summary>
public sealed class PrintDocumentTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();

    public void Dispose() => _culture.Dispose();

    [Fact]
    public void Each_message_prints_the_subject_sender_recipients_copies_and_date_above_its_content()
    {
        PrintableThread thread = new("季度報告", [Message(1, "<p>內容一</p>", cc: [new EmailAddress("王小明", "ming@example.net")])]);

        string html = PrintDocument.Build(thread, TimeZoneInfo.Utc, CultureInfo.GetCultureInfo("zh-TW"));

        Assert.Contains("<title>季度報告</title>", html, StringComparison.Ordinal);
        Assert.Contains("<h1 class=\"md-print-subject\">季度報告</h1>", html, StringComparison.Ordinal);
        Assert.Contains("<th scope=\"row\">寄件者</th><td>張郁庭 &lt;yuting@example.com&gt;</td>", html, StringComparison.Ordinal);
        Assert.Contains("<th scope=\"row\">收件者</th><td>me@example.com</td>", html, StringComparison.Ordinal);
        Assert.Contains("<th scope=\"row\">副本</th><td>王小明 &lt;ming@example.net&gt;</td>", html, StringComparison.Ordinal);
        string date = new DateTime(2026, 3, 2, 8, 1, 0).ToString("f", CultureInfo.CurrentCulture);
        Assert.Contains($"<th scope=\"row\">日期</th><td>{System.Net.WebUtility.HtmlEncode(date)}</td>", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"md-print-body\"><p>內容一</p></div>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Copies_are_left_out_when_there_are_none_and_the_labels_follow_the_interface_language()
    {
        using var english = CultureScope.English();
        PrintableThread thread = new(string.Empty, [Message(1, "<p>x</p>")]);

        string html = PrintDocument.Build(thread, TimeZoneInfo.Utc, CultureInfo.GetCultureInfo("en"));

        Assert.Contains("<html lang=\"en\">", html, StringComparison.Ordinal);
        Assert.Contains("<title>(no subject)</title>", html, StringComparison.Ordinal);
        Assert.Contains("<th scope=\"row\">From</th>", html, StringComparison.Ordinal);
        Assert.DoesNotContain(">Cc<", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Header_text_from_the_mail_is_escaped_so_a_subject_or_name_cannot_add_markup()
    {
        var hostile = new EmailAddress("<img src=x onerror=alert(1)>", "attacker@example.com");
        PrintableThread thread = new("</title><script>alert(1)</script>", [Message(1, "<p>x</p>", from: hostile)]);

        string html = PrintDocument.Build(thread, TimeZoneInfo.Utc, CultureInfo.GetCultureInfo("zh-TW"));

        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<img", html, StringComparison.Ordinal);
        Assert.Contains("&lt;/title&gt;&lt;script&gt;alert(1)&lt;/script&gt;", html, StringComparison.Ordinal);
        Assert.Contains("&lt;img src=x onerror=alert(1)&gt; &lt;attacker@example.com&gt;", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_message_after_the_first_starts_a_new_page_and_has_its_own_shadow_root()
    {
        PrintableThread thread = new("主旨", [Message(1, "<p>一</p>"), Message(2, "<p>二</p>"), Message(3, "<p>三</p>")]);

        string html = PrintDocument.Build(thread, TimeZoneInfo.Utc, CultureInfo.GetCultureInfo("zh-TW"));

        Assert.Equal(3, Count(html, $"<section class=\"{PrintDocument.MessageClass}\">"));
        Assert.Equal(3, Count(html, "<template shadowrootmode=\"open\">"));
        Assert.Contains("." + PrintDocument.MessageClass + "{break-before:page}", html, StringComparison.Ordinal);
        Assert.Contains("." + PrintDocument.MessageClass + ":first-of-type{break-before:auto}", html, StringComparison.Ordinal);
        Assert.True(html.IndexOf("<p>一</p>", StringComparison.Ordinal) < html.IndexOf("<p>二</p>", StringComparison.Ordinal));
    }

    [Fact]
    public void The_document_declares_its_policy_first_and_has_no_script_form_or_frame()
    {
        PrintableThread thread = new("主旨", [Message(1, "<p>內容</p>")]);

        string html = PrintDocument.Build(thread, TimeZoneInfo.Utc, CultureInfo.GetCultureInfo("zh-TW"));

        int policy = html.IndexOf("Content-Security-Policy", StringComparison.Ordinal);
        Assert.True(policy > 0 && policy < html.IndexOf("<title>", StringComparison.Ordinal));
        Assert.Contains(System.Net.WebUtility.HtmlEncode(PrintDocument.ContentSecurityPolicy), html, StringComparison.Ordinal);
        Assert.Equal("default-src 'none'; img-src data:; style-src 'unsafe-inline'; form-action 'none'; base-uri 'none'", PrintDocument.ContentSecurityPolicy);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<form", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<iframe", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_quote_folded_by_default_is_hidden_only_in_its_own_message()
    {
        PrintableThread thread = new(
            "主旨",
            [
                Message(1, "<p>a</p>") with { Rendered = Rendered(1, "<p>a</p>") with { HasQuote = true, QuoteFoldedByDefault = true } },
                Message(2, "<p>b</p>") with { Rendered = Rendered(2, "<p>b</p>") with { HasQuote = true, QuoteFoldedByDefault = false } },
            ]);

        string html = PrintDocument.Build(thread, TimeZoneInfo.Utc, CultureInfo.GetCultureInfo("zh-TW"));

        Assert.Equal(1, Count(html, ".md-quote{display:none!important}"));
        Assert.True(html.IndexOf(".md-quote{display:none!important}", StringComparison.Ordinal) < html.IndexOf("<p>a</p>", StringComparison.Ordinal));
    }

    [Fact]
    public void A_quote_follows_what_the_reading_area_shows_now_rather_than_the_default()
    {
        PrintableThread thread = new(
            "主旨",
            [
                // 預設摺疊、使用者在閱讀頁上展開：印出
                Message(1, "<p>a</p>") with { Rendered = Rendered(1, "<p>a</p>") with { HasQuote = true, QuoteFoldedByDefault = true }, QuoteCollapsed = false },

                // 預設展開、使用者在閱讀頁上摺疊：不印出
                Message(2, "<p>b</p>") with { Rendered = Rendered(2, "<p>b</p>") with { HasQuote = true, QuoteFoldedByDefault = false }, QuoteCollapsed = true },
            ]);

        string html = PrintDocument.Build(thread, TimeZoneInfo.Utc, CultureInfo.GetCultureInfo("zh-TW"));

        Assert.Equal(1, Count(html, ".md-quote{display:none!important}"));
        int hidden = html.IndexOf(".md-quote{display:none!important}", StringComparison.Ordinal);
        Assert.True(hidden > html.IndexOf("<p>a</p>", StringComparison.Ordinal) && hidden < html.IndexOf("<p>b</p>", StringComparison.Ordinal));
    }

    [Fact]
    public void A_document_without_messages_is_refused()
    {
        Assert.Throws<ArgumentException>(() => PrintDocument.Build(new PrintableThread("主旨", []), TimeZoneInfo.Utc, CultureInfo.InvariantCulture));
    }

    private static int Count(string text, string value)
    {
        int count = 0;
        for (int index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static RenderedMessage Rendered(long id, string content) =>
        new(new MessageId(id)) { FrameContent = content, FrameCsp = "default-src 'none'" };

    private static PrintableMessage Message(long id, string content, EmailAddress? from = null, IReadOnlyList<EmailAddress>? cc = null) => new(
        new ThreadMessage(
            new MessageId(id),
            from ?? new EmailAddress("張郁庭", "yuting@example.com"),
            [new EmailAddress(null, "me@example.com")],
            cc ?? [],
            new DateTimeOffset(2026, 3, 2, 8, (int)id, 0, TimeSpan.Zero),
            IsUnread: false,
            IsDraft: false,
            [],
            BodyAvailability.Available),
        Rendered(id, content));
}
