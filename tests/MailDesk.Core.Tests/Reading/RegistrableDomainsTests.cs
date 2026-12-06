using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;

namespace MailDesk.Core.Tests.Reading;

public sealed class RegistrableDomainsTests
{
    [Theory]
    [InlineData("example.com", "example.com")]
    [InlineData("mail.example.com", "example.com")]
    [InlineData("a.b.c.example.com", "example.com")]
    [InlineData("example.co.uk", "example.co.uk")]
    [InlineData("news.example.co.uk", "example.co.uk")]
    [InlineData("shop.example.com.tw", "example.com.tw")]
    [InlineData("mail.example.co.jp", "example.co.jp")]
    [InlineData("Mail.EXAMPLE.Com.", "example.com")]
    [InlineData("co.uk", "co.uk")]
    [InlineData("localhost", "localhost")]
    [InlineData("alice.github.io", "alice.github.io")]
    [InlineData("例え.jp", "xn--r8jz45g.jp")]
    [InlineData("mail.例え.jp", "xn--r8jz45g.jp")]
    [InlineData("商店.網路.tw", "xn--czrs0t.xn--zf0ao64a.tw")]
    [InlineData("", "")]
    [InlineData("  ", "")]
    public void The_registrable_domain_drops_subdomains_above_the_public_suffix(string domain, string expected) =>
        Assert.Equal(expected, RegistrableDomains.Of(domain));

    [Theory]
    [InlineData("example.com", "example.com", false)]
    [InlineData("example.com", "mail.example.com", false)]
    [InlineData("news.example.com", "mail.example.com", false)]
    [InlineData("EXAMPLE.COM", "example.com", false)]
    [InlineData("example.com", "example.org", true)]
    [InlineData("example.co.uk", "other.co.uk", true)]
    [InlineData("a.example.co.uk", "b.example.co.uk", false)]
    [InlineData("example.com.tw", "example.com", true)]
    [InlineData("example.com", "example.com.evil.example", true)]
    [InlineData("alice.github.io", "bob.github.io", true)]
    [InlineData("例え.jp", "xn--r8jz45g.jp", false)]
    [InlineData("mail.例え.jp", "XN--R8JZ45G.JP", false)]
    [InlineData("例え.jp", "example.jp", true)]
    [InlineData("example.com", "", false)]
    public void Two_domains_differ_only_when_their_registrable_domains_differ(string first, string second, bool expected) =>
        Assert.Equal(expected, RegistrableDomains.Differ(first, second));

    [Fact]
    public void Reply_to_addresses_outside_the_sender_organisation_are_listed_in_order()
    {
        EmailAddress from = new("Shop", "news@mail.shop.example.com");
        EmailAddress same = new(null, "support@shop.example.com");
        EmailAddress other = new(null, "claims@prize.example.org");
        EmailAddress another = new(null, "x@lottery.example.net");

        Assert.Equal([other, another], RegistrableDomains.ReplyToOutsideSender(from, [same, other, another]));
        Assert.Empty(RegistrableDomains.ReplyToOutsideSender(from, [same]));
        Assert.Empty(RegistrableDomains.ReplyToOutsideSender(from, []));
    }

    [Fact]
    public void A_sender_without_a_domain_cannot_be_compared()
    {
        Assert.Empty(RegistrableDomains.ReplyToOutsideSender(new EmailAddress(null, "undisclosed"), [new EmailAddress(null, "a@example.org")]));
        Assert.Empty(RegistrableDomains.ReplyToOutsideSender(new EmailAddress(null, "a@example.com"), [new EmailAddress(null, "no-domain")]));
    }
}
