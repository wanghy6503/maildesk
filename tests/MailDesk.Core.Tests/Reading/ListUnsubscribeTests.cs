using MailDesk.Core.Reading;

namespace MailDesk.Core.Tests.Reading;

public sealed class ListUnsubscribeTests
{
    private const string OneClick = "List-Unsubscribe=One-Click";

    /// <summary>各種標頭寫法解析出的 mailto 與網頁網址（以「|」相接；沒有時是空字串）。</summary>
    [Theory]
    [InlineData("<https://lists.example.com/u/1>", "", "https://lists.example.com/u/1")]
    [InlineData("<mailto:leave@example.com>", "mailto:leave@example.com", "")]
    [InlineData("<mailto:leave@example.com?subject=unsubscribe>, <https://lists.example.com/u/1>", "mailto:leave@example.com?subject=unsubscribe", "https://lists.example.com/u/1")]
    [InlineData("<https://a.example.com/u>,<http://b.example.org/u>", "", "https://a.example.com/u|http://b.example.org/u")]
    [InlineData("  <https://a.example.com/u>  ,\r\n\t<mailto:x@example.net>  ", "mailto:x@example.net", "https://a.example.com/u")]
    [InlineData("<https://lists.example.com/u/\r\n 1>", "", "https://lists.example.com/u/1")]
    [InlineData("< https://lists.example.com/u/1 >", "", "https://lists.example.com/u/1")]
    [InlineData("(Use this to leave) <mailto:leave@example.com>", "mailto:leave@example.com", "")]
    [InlineData("<mailto:leave@example.com> (comment (nested) \\) still) , <https://a.example.com/u>", "mailto:leave@example.com", "https://a.example.com/u")]
    [InlineData("<ftp://files.example.com/u>, <https://a.example.com/u>", "", "https://a.example.com/u")]
    [InlineData("<HTTPS://A.Example.COM/u>", "", "https://a.example.com/u")]
    [InlineData("<MAILTO:Leave@Example.com>", "MAILTO:Leave@Example.com", "")]
    public void Header_forms_are_parsed_in_order(string header, string mail, string web)
    {
        UnsubscribeOptions options = ListUnsubscribe.Parse(header, null);

        Assert.Equal(mail, string.Join('|', options.Mail));
        Assert.Equal(web, string.Join('|', options.Web.Select(uri => uri.AbsoluteUri)));
    }

    /// <summary>不是以角括號開始的項目、角括號之後的其他文字讓其餘的內容被忽略；無法使用的網址略過。</summary>
    [Theory]
    [InlineData("https://lists.example.com/u/1", "")]
    [InlineData("leave@example.com", "")]
    [InlineData("<https://a.example.com/u>, https://b.example.com/u, <https://c.example.com/u>", "https://a.example.com/u")]
    [InlineData("<https://a.example.com/u> trailing text, <https://b.example.com/u>", "https://a.example.com/u")]
    [InlineData("<https://a.example.com/u", "")]
    [InlineData("<javascript:alert(1)>, <https://a.example.com/u>", "https://a.example.com/u")]
    [InlineData("<https://user:secret@a.example.com/u>, <https://b.example.com/u>", "https://b.example.com/u")]
    [InlineData("<https://>, <https://b.example.com/u>", "https://b.example.com/u")]
    [InlineData("<relative/path>, <https://b.example.com/u>", "https://b.example.com/u")]
    [InlineData("<mailto:>, <https://b.example.com/u>", "https://b.example.com/u")]
    [InlineData("<>, <https://b.example.com/u>", "https://b.example.com/u")]
    public void Items_that_are_not_usable_are_ignored(string header, string web)
    {
        UnsubscribeOptions options = ListUnsubscribe.Parse(header, null);

        Assert.Equal(web, string.Join('|', options.Web.Select(uri => uri.AbsoluteUri)));
        Assert.Empty(options.Mail);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_missing_header_has_no_options(string? header)
    {
        UnsubscribeOptions options = ListUnsubscribe.Parse(header, OneClick);

        Assert.Empty(options.Mail);
        Assert.Empty(options.Web);
        Assert.Equal(UnsubscribeMethod.None, ListUnsubscribe.Choose(options, inJunk: false));
    }

    [Fact]
    public void A_very_long_url_is_skipped_and_the_next_one_is_used()
    {
        string header = $"<https://a.example.com/{new string('x', ListUnsubscribe.MaxUriLength)}>, <https://b.example.com/u>";

        Assert.Equal(["https://b.example.com/u"], ListUnsubscribe.Parse(header, null).Web.Select(uri => uri.AbsoluteUri));
    }

    [Fact]
    public void Content_beyond_the_header_limit_is_not_parsed()
    {
        string padding = string.Concat(Enumerable.Repeat("<ftp://files.example.com/u>, ", (ListUnsubscribe.MaxHeaderLength / 28) + 1));

        Assert.Empty(ListUnsubscribe.Parse(padding + "<https://late.example.com/u>", null).Web);
    }

    [Theory]
    [InlineData("List-Unsubscribe=One-Click", true)]
    [InlineData("  List-Unsubscribe=One-Click  ", true)]
    [InlineData("list-unsubscribe=one-click", true)]
    [InlineData("List-Unsubscribe = One-Click", true)]
    [InlineData("List-Unsubscribe=One-Click; other=1", false)]
    [InlineData("One-Click", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_the_exact_post_value_declares_one_click(string? post, bool expected) =>
        Assert.Equal(expected, ListUnsubscribe.Parse("<https://a.example.com/u>", post).OneClick);

    /// <summary>優先序：一鍵退訂（宣告而且有 https）、mailto、網頁；垃圾郵件只提供網頁。</summary>
    [Theory]
    [InlineData("<mailto:leave@example.com>, <https://a.example.com/u>", OneClick, false, UnsubscribeMethodKind.OneClick, "https://a.example.com/u")]
    [InlineData("<http://a.example.com/u>, <https://b.example.com/u>", OneClick, false, UnsubscribeMethodKind.OneClick, "https://b.example.com/u")]
    [InlineData("<mailto:leave@example.com>, <http://a.example.com/u>", OneClick, false, UnsubscribeMethodKind.Mail, "mailto:leave@example.com")]
    [InlineData("<http://a.example.com/u>", OneClick, false, UnsubscribeMethodKind.Web, "http://a.example.com/u")]
    [InlineData("<https://a.example.com/u>, <mailto:leave@example.com>", null, false, UnsubscribeMethodKind.Mail, "mailto:leave@example.com")]
    [InlineData("<https://a.example.com/u>", null, false, UnsubscribeMethodKind.Web, "https://a.example.com/u")]
    [InlineData("<mailto:leave@example.com>", null, false, UnsubscribeMethodKind.Mail, "mailto:leave@example.com")]
    [InlineData("<mailto:leave@example.com>, <https://a.example.com/u>", OneClick, true, UnsubscribeMethodKind.Web, "https://a.example.com/u")]
    [InlineData("<https://a.example.com/u>", OneClick, true, UnsubscribeMethodKind.Web, "https://a.example.com/u")]
    [InlineData("<mailto:leave@example.com>", OneClick, true, UnsubscribeMethodKind.None, "")]
    [InlineData("<ftp://files.example.com/u>", OneClick, false, UnsubscribeMethodKind.None, "")]
    public void The_method_follows_the_priority_and_junk_mail_only_gets_the_web_page(
        string header, string? post, bool inJunk, UnsubscribeMethodKind kind, string target)
    {
        UnsubscribeMethod method = ListUnsubscribe.Choose(header, post, inJunk);

        Assert.Equal(new UnsubscribeMethod(kind, target), method);
    }

    [Fact]
    public void Without_one_click_on_this_computer_the_next_method_is_chosen()
    {
        const string Header = "<https://a.example.com/u>, <mailto:leave@example.com>";

        Assert.Equal(UnsubscribeMethodKind.OneClick, ListUnsubscribe.Choose(Header, OneClick, inJunk: false).Kind);
        Assert.Equal(
            new UnsubscribeMethod(UnsubscribeMethodKind.Mail, "mailto:leave@example.com"),
            ListUnsubscribe.Choose(Header, OneClick, inJunk: false, oneClickAvailable: false));
    }
}
