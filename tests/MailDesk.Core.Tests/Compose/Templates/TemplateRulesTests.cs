using System.Globalization;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Templates;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Tests.Compose.Templates;

public sealed class TemplateRulesTests
{
    private static readonly Dictionary<string, BuiltInVariable> Names = new(StringComparer.Ordinal)
    {
        ["Recipient name"] = BuiltInVariable.RecipientName,
        ["My name"] = BuiltInVariable.MyName,
        ["Today"] = BuiltInVariable.Today,
    };

    private static readonly SendingIdentity Identity = new(new IdentityId(1), new AccountId(1), "me@example.com", "Me Example", null, null, true, 0, 1);

    [Theory]
    [InlineData(DraftKind.New, "", "Weekly report", TemplateSubjectAction.Replace)]
    [InlineData(DraftKind.New, "   ", "Weekly report", TemplateSubjectAction.Replace)]
    [InlineData(DraftKind.New, "Mine", "Weekly report", TemplateSubjectAction.Ask)]
    [InlineData(DraftKind.New, "Weekly report", "Weekly report", TemplateSubjectAction.Keep)]
    [InlineData(DraftKind.New, "", "", TemplateSubjectAction.Keep)]
    [InlineData(DraftKind.Reply, "", "Weekly report", TemplateSubjectAction.Keep)]
    [InlineData(DraftKind.ReplyAll, "Re: x", "Weekly report", TemplateSubjectAction.Keep)]
    [InlineData(DraftKind.Forward, "Fwd: x", "Weekly report", TemplateSubjectAction.Keep)]
    [InlineData(DraftKind.Resend, "x", "Weekly report", TemplateSubjectAction.Keep)]
    public void The_subject_is_taken_only_by_a_new_message_and_asked_when_it_already_has_one(DraftKind kind, string current, string template, TemplateSubjectAction expected)
    {
        Assert.Equal(expected, TemplateRules.Subject(kind, current, template));
    }

    [Theory]
    [InlineData(DraftKind.New, "Hello", "Hello")]
    [InlineData(DraftKind.Resend, " Hello ", "Hello")]
    [InlineData(DraftKind.Reply, "Re: Hello", "")]
    [InlineData(DraftKind.ReplyAll, "Re: Hello", "")]
    [InlineData(DraftKind.Forward, "Fwd: Hello", "")]
    [InlineData(DraftKind.ForwardAsAttachment, "Fwd: Hello", "")]
    public void A_template_from_a_reply_or_forward_does_not_keep_the_subject(DraftKind kind, string subject, string expected)
    {
        Assert.Equal(expected, TemplateRules.SubjectFromDraft(kind, subject));
    }

    [Fact]
    public void Confirmation_is_needed_only_when_a_modified_draft_has_content_to_replace()
    {
        const string withText = """{"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"Hi"}]}]}""";
        const string empty = """{"type":"doc","content":[{"type":"paragraph"}]}""";

        Assert.True(TemplateRules.NeedsConfirmation(isPristine: false, withText));
        Assert.False(TemplateRules.NeedsConfirmation(isPristine: true, withText));
        Assert.False(TemplateRules.NeedsConfirmation(isPristine: false, empty));
    }

    [Fact]
    public void Built_in_values_come_from_the_first_recipient_the_identity_and_today()
    {
        var addresses = new DraftAddresses([new EmailAddress("Alice Chen", "alice@example.com"), new EmailAddress("Bob", "bob@example.com")], [], []);

        IReadOnlyDictionary<string, string?> values = TemplateRules.BuiltInValues(Names, addresses, Identity, new DateOnly(2026, 12, 6), CultureInfo.GetCultureInfo("en-US"));

        Assert.Equal("Alice Chen", values["Recipient name"]);
        Assert.Equal("Me Example", values["My name"]);
        Assert.Equal("Sunday, December 6, 2026", values["Today"]);
    }

    [Fact]
    public void The_recipient_name_falls_back_to_the_local_part_of_the_address()
    {
        var addresses = new DraftAddresses([new EmailAddress(null, "carol.lin@example.org")], [], []);

        IReadOnlyDictionary<string, string?> values = TemplateRules.BuiltInValues(Names, addresses, Identity, new DateOnly(2026, 12, 6), CultureInfo.InvariantCulture);

        Assert.Equal("carol.lin", values["Recipient name"]);
    }

    [Fact]
    public void Missing_values_stay_null_so_the_variables_remain_blank()
    {
        IReadOnlyDictionary<string, string?> values = TemplateRules.BuiltInValues(
            Names,
            new DraftAddresses([], [new EmailAddress("Cc", "cc@example.com")], []),
            Identity with { DisplayName = " " },
            new DateOnly(2026, 12, 6),
            CultureInfo.InvariantCulture);

        Assert.Null(values["Recipient name"]);
        Assert.Null(values["My name"]);
        Assert.NotNull(values["Today"]);
    }

    [Fact]
    public void Today_follows_the_long_date_format_of_the_interface_language()
    {
        IReadOnlyDictionary<string, string?> values = TemplateRules.BuiltInValues(
            Names,
            DraftAddresses.Empty,
            null,
            new DateOnly(2026, 12, 6),
            CultureInfo.GetCultureInfo("zh-TW"));

        Assert.Equal(new DateOnly(2026, 12, 6).ToString(CultureInfo.GetCultureInfo("zh-TW").DateTimeFormat.LongDatePattern, CultureInfo.GetCultureInfo("zh-TW")), values["Today"]);
        Assert.Null(values["My name"]);
    }
}
