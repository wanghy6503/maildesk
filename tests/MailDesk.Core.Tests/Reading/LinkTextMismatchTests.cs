using MailDesk.Core.Reading;

namespace MailDesk.Core.Tests.Reading;

public sealed class LinkTextMismatchTests
{
    [Theory]
    [InlineData("paypal.com", "paypal.com.evil.example", "paypal.com")]
    [InlineData("www.bank.example", "evil.example", "www.bank.example")]
    [InlineData("https://example.com/login", "example.org", "example.com")]
    [InlineData("HTTP://Example.COM", "login.example.net", "example.com")]
    [InlineData("accounts.example.com", "example.com", "accounts.example.com")]
    [InlineData("example.com:8443/path", "example.net", "example.com")]
    [InlineData("(example.com)", "example.net", "example.com")]
    [InlineData("中國.example", "xn--fiqs8s.example", "xn--fiqz9s.example")]
    [InlineData("bank.example.com", "secure.evil.example", "bank.example.com")]
    // 結尾像副檔名的網域寫成完整網址時仍然比對
    [InlineData("https://example.md/README", "example.com", "example.md")]
    [InlineData("www.example.zip", "example.com", "www.example.zip")]
    public void Text_that_looks_like_another_host_reports_the_host_it_shows(string text, string actualHost, string expected) =>
        Assert.Equal(expected, LinkTextMismatch.MismatchedAsciiHost(text, actualHost));

    [Theory]
    [InlineData("example.com", "example.com")]
    [InlineData("www.example.com", "example.com")]
    [InlineData("https://www.example.com/a?b=c", "www.example.com")]
    [InlineData("example.com", "www.example.com")]
    [InlineData("example.com", "mail.example.com")]
    [InlineData("https://example.com/", "deep.mail.example.com")]
    [InlineData("中國.example", "xn--fiqz9s.example")]
    [InlineData("EXAMPLE.COM.", "example.com")]
    public void The_same_host_without_www_or_a_subdomain_of_it_is_not_a_mismatch(string text, string actualHost) =>
        Assert.Null(LinkTextMismatch.MismatchedAsciiHost(text, actualHost));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Click here")]
    [InlineData("Read the report")]
    [InlineData("readme")]
    [InlineData("v1.2")]
    [InlineData("3.14")]
    [InlineData("alice@example.com")]
    [InlineData("example .com")]
    [InlineData("example .com")]
    // 沒有協定與 www. 的檔名：程式碼託管服務的通知以檔名連到變更，它們不是主機
    [InlineData("README.md")]
    [InlineData("pom.xml")]
    [InlineData("CITATION.cff")]
    [InlineData("codemeta.json")]
    [InlineData("Tools-v1.6.19.zip")]
    public void Text_that_does_not_look_like_a_host_is_never_a_mismatch(string? text) =>
        Assert.Null(LinkTextMismatch.MismatchedAsciiHost(text, "evil.example"));

    [Fact]
    public void Text_longer_than_the_limit_is_not_compared() =>
        Assert.Null(LinkTextMismatch.MismatchedAsciiHost("https://bank.example/" + new string('a', 3000), "evil.example"));

    [Fact]
    public void A_mismatch_is_reported_as_a_boolean_by_the_same_rule()
    {
        Assert.True(LinkTextMismatch.IsMismatched("bank.example", "evil.example"));
        Assert.False(LinkTextMismatch.IsMismatched("bank.example", "www.bank.example"));
    }
}
