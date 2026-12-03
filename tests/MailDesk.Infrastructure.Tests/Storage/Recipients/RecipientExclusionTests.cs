using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Recipients;
using static MailDesk.Infrastructure.Tests.Storage.Recipients.RecipientFixture;

namespace MailDesk.Infrastructure.Tests.Storage.Recipients;

/// <summary>收件者歷史的排除規則：自動寄件者、長度、郵件群組代寄、回覆權杖、帳號本身與不是位址的值。</summary>
public sealed class RecipientExclusionTests
{
    private static readonly string[] ExpectedPrefixes =
    [
        "noreply", "no-reply", "no_reply", "donotreply", "do-not-reply", "do_not_reply", "mailer-daemon", "postmaster",
        "bounce", "notification", "notify", "autoreply", "auto-reply", "auto_reply",
    ];

    [Fact]
    public void Automated_sender_prefixes_are_exactly_the_fixed_list()
    {
        Assert.Equal(ExpectedPrefixes, RecipientRules.AutomatedSenderPrefixes);
    }

    public static TheoryData<string> AutomatedSenders => new(ExpectedPrefixes.Select(p => p + "@example.com"));

    [Theory]
    [MemberData(nameof(AutomatedSenders))]
    [InlineData("NoReply-Billing@example.com")]
    [InlineData("notifications@example.org")]
    [InlineData("bounces+abc@example.net")]
    [InlineData("MAILER-DAEMON@example.com")]
    [InlineData("postmaster.eu@example.com")]
    public async Task Automated_sender_is_not_recorded(string address) => await AssertRecordedAsync(address, null, recorded: false);

    [Theory]
    [InlineData("info@example.com")]
    [InlineData("support@example.com")]
    [InlineData("reply@example.com")]
    [InlineData("news@example.com")]
    [InlineData("alice.noreply@example.com")]
    [InlineData("notif@example.com")]
    public async Task Address_that_only_resembles_an_automated_sender_is_recorded(string address) =>
        await AssertRecordedAsync(address, null, recorded: true);

    [Theory]
    [InlineData(40, true)]
    [InlineData(41, false)]
    public async Task Address_longer_than_40_characters_is_not_recorded(int length, bool recorded)
    {
        const string domain = "@example.com";
        string address = new string('a', length - domain.Length) + domain;
        Assert.Equal(length, address.Length);

        await AssertRecordedAsync(address, null, recorded);
    }

    [Theory]
    [InlineData("Alice via Team", false)]
    [InlineData("'Alice' via Team List", false)]
    [InlineData("Alice VIA Team", false)]
    [InlineData("Via Rail", true)]
    [InlineData("Olivia Smith", true)]
    [InlineData("Alice (via Team)", true)]
    public async Task Display_name_containing_via_marks_a_group_relay(string name, bool recorded) =>
        await AssertRecordedAsync("alice@example.com", name, recorded);

    [Theory]
    [InlineData("alice+1234567@example.com", true)]
    [InlineData("alice+12345678@example.com", false)]
    [InlineData("alice+abcdefgh@example.com", true)]
    [InlineData("alice+abcdefg1@example.com", false)]
    [InlineData("alice+1bcdefg@example.com", true)]
    [InlineData("alice+abcdefghijkl@example.com", true)]
    [InlineData("alice+tag@example.com", true)]
    [InlineData("a1b2c3d4e5@example.com", true)]
    [InlineData("alice+x+1234567@example.com", false)]
    public async Task Reply_token_needs_8_or_more_characters_after_the_plus_and_a_digit(string address, bool recorded) =>
        await AssertRecordedAsync(address, null, recorded);

    [Theory]
    [InlineData("Team")]
    [InlineData("@example.com")]
    [InlineData("alice@")]
    [InlineData("")]
    public async Task Value_that_is_not_an_address_is_not_recorded(string address) => await AssertRecordedAsync(address, null, recorded: false);

    [Theory]
    [InlineData("alice+12345678@example.com", "Alice")]
    [InlineData("noreply@example.com", "Alice")]
    [InlineData("alice@example.com", "Alice via Team")]
    public async Task Exclusions_also_apply_to_sent_messages(string address, string name)
    {
        using var fixture = new RecipientFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();

        await fixture.DeliverAsync(account, inbox, fixture.Mail(A(Me), to: [A(address, name), A("bob@example.com")]));

        Assert.Equal(["bob@example.com"], fixture.Rows(account).Select(r => r.Address));
    }

    [Fact]
    public async Task Account_address_is_never_recorded_in_any_case()
    {
        using var fixture = new RecipientFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();

        await fixture.DeliverAsync(account, inbox, fixture.Mail(A("alice@example.com"), to: [A("ME@EXAMPLE.COM", "Me")], cc: [A("Me@Example.com")]));

        Assert.Equal(["alice@example.com"], fixture.Rows(account).Select(r => r.Address));
    }

    /// <summary>以一封收到的郵件（From 是受測的位址）檢查它是否被記錄；被記錄時位址轉為小寫。</summary>
    private static async Task AssertRecordedAsync(string address, string? name, bool recorded)
    {
        using var fixture = new RecipientFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();

        StoredMessage stored = await fixture.DeliverAsync(account, inbox, fixture.Mail(A(address, name)));

        Assert.True(stored.Created);
        string[] expected = recorded ? [address.ToLowerInvariant()] : [];
        Assert.Equal(expected, fixture.Rows(account).Select(r => r.Address));
    }
}
