using MailDesk.Presentation.Reading.Links;

namespace MailDesk.Presentation.Tests.Reading.Links;

public sealed class LinkTargetTests
{
    [Theory]
    [InlineData("https://example.com/path?q=1", "example.com")]
    [InlineData("http://www.example.org/", "www.example.org")]
    [InlineData("HTTPS://Mail.Example.NET./inbox", "mail.example.net")]
    public void Http_and_https_addresses_are_web_links_with_their_domain(string address, string domain)
    {
        Assert.True(LinkTarget.TryCreate(address, out LinkTarget? target));

        Assert.Equal(LinkKind.Web, target.Kind);
        Assert.Equal(domain, target.Domain);
        Assert.Equal(domain, target.AsciiDomain);
        Assert.False(target.IsInternationalized);
        Assert.Equal(new Uri(address).AbsoluteUri, target.WebAddress!.AbsoluteUri);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("ftp://example.com/file")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("maildesk://command/delete-all")]
    [InlineData("ms-settings:privacy")]
    [InlineData("vbscript:msgbox")]
    [InlineData("about:blank")]
    [InlineData("/relative/path")]
    [InlineData("example.com")]
    [InlineData("")]
    [InlineData("   ")]
    public void Every_other_protocol_is_not_a_link_that_can_be_opened(string address) =>
        Assert.False(LinkTarget.TryCreate(address, out _));

    [Fact]
    public void An_internationalized_domain_is_shown_both_as_unicode_and_as_punycode()
    {
        Assert.True(LinkTarget.TryCreate("https://xn--fiqz9s.example/login", out LinkTarget? target));

        Assert.True(target.IsInternationalized);
        Assert.Equal("中國.example", target.Domain);
        Assert.Equal("xn--fiqz9s.example", target.AsciiDomain);
        Assert.Equal("https://xn--fiqz9s.example/login", target.Address);
    }

    [Fact]
    public void A_unicode_domain_written_in_the_address_gets_its_punycode_name()
    {
        Assert.True(LinkTarget.TryCreate("https://中國.example/", out LinkTarget? target));

        Assert.Equal("中國.example", target.Domain);
        Assert.Equal("xn--fiqz9s.example", target.AsciiDomain);
    }

    [Fact]
    public void The_shown_address_escapes_spaces_and_bidirectional_characters_in_the_path()
    {
        Assert.True(LinkTarget.TryCreate("https://example.com/invoice\u202Efdp.exe", out LinkTarget? target));

        Assert.DoesNotContain('\u202E', target.Address);
        Assert.Contains("%E2%80%AE", target.Address, StringComparison.Ordinal);
    }

    [Fact]
    public void Credentials_in_front_of_the_host_do_not_hide_the_real_domain()
    {
        Assert.True(LinkTarget.TryCreate("https://bank.example.com@evil.example.net/login", out LinkTarget? target));

        Assert.Equal("evil.example.net", target.Domain);
    }

    [Theory]
    [InlineData("mailto:alice@example.com", "alice@example.com")]
    [InlineData("MAILTO:alice@example.com?subject=Hello&body=Hi", "alice@example.com")]
    [InlineData("mailto:alice%40example.com", "alice@example.com")]
    [InlineData("mailto:a@example.com,b@example.org", "a@example.com,b@example.org")]
    [InlineData("mailto:%E2%80%AEmoc.elpmaxe@ecila", "moc.elpmaxe@ecila")]
    public void A_mailto_link_carries_its_decoded_address_without_control_or_bidirectional_characters(string address, string expected)
    {
        Assert.True(LinkTarget.TryCreate(address, out LinkTarget? target));

        Assert.Equal(LinkKind.Mail, target.Kind);
        Assert.Equal(expected, target.MailAddress);
        Assert.Null(target.WebAddress);
    }

    [Fact]
    public void A_mailto_link_without_an_address_is_not_a_link()
    {
        Assert.False(LinkTarget.TryCreate("mailto:", out _));
        Assert.False(LinkTarget.TryCreate("mailto:?subject=x", out _));
    }
}
