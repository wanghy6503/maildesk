using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;

namespace MailDesk.Core.Tests.Reading;

public sealed class SuspiciousMessageTests
{
    [Theory]
    [InlineData("bank.example", "evil.example", true)]
    [InlineData("bank.example", "bank.example", false)]
    [InlineData("bank.example", "mail.bank.example", false)]
    [InlineData("mail.bank.example", "bank.example", false)]
    [InlineData("bank.example", "BANK.EXAMPLE", false)]
    [InlineData("bank.example", "bank.example.evil.example", true)]
    public void A_reply_to_in_another_domain_is_suspicious(string sender, string replyTo, bool expected)
    {
        IReadOnlyList<SuspiciousReason> reasons = Check(
            new EmailAddress(null, "a@" + sender),
            replyTo: [new EmailAddress(null, "b@" + replyTo)]);

        Assert.Equal(expected, reasons.Contains(SuspiciousReason.ReplyToDomain));
    }

    [Fact]
    public void A_message_without_reply_to_is_not_suspicious_for_that_reason() =>
        Assert.DoesNotContain(SuspiciousReason.ReplyToDomain, Check(new EmailAddress(null, "a@bank.example")));

    [Theory]
    [InlineData("service@bank.example", "service@bank.example", false)]
    [InlineData("service@bank.example", "sender@evil.example", true)]
    [InlineData("Service <service@bank.example>", "service@bank.example", false)]
    [InlineData("服務 service@bank.example", "noreply@evil.example", true)]
    [InlineData("Bank of Example", "service@bank.example", false)]
    [InlineData("50% off", "ads@shop.example", false)]
    [InlineData("SERVICE@BANK.EXAMPLE", "service@bank.example", false)]
    public void A_display_name_that_shows_another_address_is_suspicious(string displayName, string address, bool expected)
    {
        IReadOnlyList<SuspiciousReason> reasons = Check(new EmailAddress(displayName, address));

        Assert.Equal(expected, reasons.Contains(SuspiciousReason.DisplayNameAddress));
    }

    [Theory]
    [InlineData("a@xn--80ak6aa92e.example", true)]
    [InlineData("a@pаypal.example", true)]
    [InlineData("a@exοample.net", true)]
    [InlineData("a@example.com", false)]
    [InlineData("a@банк.example", false)]
    [InlineData("a@xn--fiqs8s.example", true)]
    public void A_sender_domain_with_punycode_or_mixed_scripts_is_suspicious(string address, bool expected)
    {
        IReadOnlyList<SuspiciousReason> reasons = Check(new EmailAddress(null, address));

        Assert.Equal(expected, reasons.Contains(SuspiciousReason.SenderDomainScript));
    }

    [Fact]
    public void Links_whose_text_shows_another_host_make_the_message_suspicious()
    {
        Assert.Contains(SuspiciousReason.DeceptiveLinks, Check(new EmailAddress(null, "a@example.com"), deceptiveLinks: 1));
        Assert.DoesNotContain(SuspiciousReason.DeceptiveLinks, Check(new EmailAddress(null, "a@example.com")));
    }

    [Fact]
    public void A_copy_in_junk_makes_the_message_suspicious()
    {
        Assert.Contains(SuspiciousReason.JunkPlacement, Check(new EmailAddress(null, "a@example.com"), junk: true));
        Assert.DoesNotContain(SuspiciousReason.JunkPlacement, Check(new EmailAddress(null, "a@example.com")));
    }

    [Fact]
    public void Every_reason_that_holds_is_reported_in_a_fixed_order()
    {
        IReadOnlyList<SuspiciousReason> reasons = Check(
            new EmailAddress("security@bank.example", "a@xn--80ak6aa92e.example"),
            replyTo: [new EmailAddress(null, "b@evil.example")],
            junk: true,
            deceptiveLinks: 3);

        Assert.Equal(
            [
                SuspiciousReason.ReplyToDomain,
                SuspiciousReason.DisplayNameAddress,
                SuspiciousReason.SenderDomainScript,
                SuspiciousReason.DeceptiveLinks,
                SuspiciousReason.JunkPlacement,
            ],
            reasons);
    }

    [Fact]
    public void A_message_with_nothing_unusual_has_no_reasons() =>
        Assert.Empty(Check(new EmailAddress("Example Support", "support@example.com")));

    private static IReadOnlyList<SuspiciousReason> Check(
        EmailAddress from,
        IReadOnlyList<EmailAddress>? replyTo = null,
        bool junk = false,
        int deceptiveLinks = 0) =>
        SuspiciousMessages.Check(new SuspiciousMessageFacts(from, replyTo ?? [], junk, deceptiveLinks));
}
