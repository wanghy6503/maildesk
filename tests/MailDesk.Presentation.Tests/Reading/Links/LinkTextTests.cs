using MailDesk.Presentation.Reading.Links;

namespace MailDesk.Presentation.Tests.Reading.Links;

public sealed class LinkTextTests
{
    [Theory]
    [InlineData("paypal.com", "paypal.com.evil.example", "paypal.com")]
    [InlineData("www.bank.example", "evil.example", "www.bank.example")]
    [InlineData("https://example.com/login", "example.org", "example.com")]
    [InlineData("HTTP://Example.COM", "login.example.net", "example.com")]
    [InlineData("accounts.example.com", "example.com", "accounts.example.com")]
    [InlineData("example.com:8443/path", "example.net", "example.com")]
    [InlineData("(example.com)", "example.net", "example.com")]
    [InlineData("中國.example", "xn--fiqs8s.example", "中國.example")]
    public void Text_that_looks_like_another_address_is_reported_with_its_domain(string text, string actualHost, string expected) =>
        Assert.Equal(expected, LinkText.MismatchedHost(text, actualHost));

    [Theory]
    [InlineData("example.com", "example.com")]
    [InlineData("www.example.com", "example.com")]
    [InlineData("https://www.example.com/a?b=c", "www.example.com")]
    [InlineData("example.com", "www.example.com")]
    [InlineData("example.com", "mail.example.com")]
    [InlineData("https://example.com/", "deep.mail.example.com")]
    [InlineData("中國.example", "xn--fiqz9s.example")]
    [InlineData("EXAMPLE.COM.", "example.com")]
    public void The_same_domain_without_www_or_a_subdomain_of_it_is_not_a_mismatch(string text, string actualHost) =>
        Assert.Null(LinkText.MismatchedHost(text, actualHost));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Click here")]
    [InlineData("Read the report")]
    [InlineData("readme")]
    [InlineData("v1.2")]
    [InlineData("alice@example.com")]
    [InlineData("example .com")]
    [InlineData("3.14")]
    public void Text_that_does_not_look_like_an_address_is_never_a_mismatch(string? text) =>
        Assert.Null(LinkText.MismatchedHost(text, "evil.example"));
}
