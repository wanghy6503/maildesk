using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using static MailDesk.Core.Tests.Compose.ComposeFixtures;

namespace MailDesk.Core.Tests.Compose;

public sealed class DraftDerivationTests
{
    private static readonly EmailAddress Alice = A("alice@example.net", "Alice");
    private static readonly EmailAddress Bob = A("bob@example.net", "Bob");
    private static readonly EmailAddress Carol = A("carol@example.net");

    private static readonly QuoteSource Content = new("<p>Hi <img src=\"cid:logo@example.net\"></p>", "Hi");

    private static SourceMessage RichSource() =>
        Source(
            from: Alice,
            to: [A("sales@example.com", "Sales Team"), Bob],
            cc: [Carol],
            subject: "Re: Plan",
            messageId: "<m2@example.net>",
            references: ["<m1@example.net>"]) with
        {
            Attachments = [new SourcePart("2", "plan.pdf", "application/pdf", 1200, null)],
            InlineParts =
            [
                new SourcePart("1.2", "logo.png", "image/png", 300, "<logo@example.net>"),
                new SourcePart("1.3", "unused.png", "image/png", 400, "<unused@example.net>"),
            ],
        };

    private static DraftRequest Request(DraftKind kind, SourceMessage? source = null, QuoteSource? content = null) =>
        new(kind, DraftFormat.Html, AllIdentities, English) { Source = source, Content = content };

    [Fact]
    public void New_message_is_empty_in_a_new_thread_and_focuses_the_recipients()
    {
        DraftSeed seed = DraftDerivation.Create(Request(DraftKind.New) with { ViewAccount = Home });

        Assert.Equal(DraftKind.New, seed.Kind);
        Assert.Equal(Home, seed.Account);
        Assert.Equal(HomeAccount, seed.Identity);
        Assert.Same(DraftAddresses.Empty, seed.Addresses);
        Assert.Equal(string.Empty, seed.Subject);
        Assert.True(seed.ShowSubject);
        Assert.Null(seed.References.InReplyTo);
        Assert.Empty(seed.References.References);
        Assert.Null(seed.Source);
        Assert.Null(seed.Thread);
        Assert.Null(seed.Quote);
        Assert.Null(seed.ForwardHeader);
        Assert.Empty(seed.PartsToCopy);
        Assert.Equal(ComposeFocus.Recipients, seed.InitialFocus);
    }

    [Fact]
    public void New_message_without_a_usable_identity_has_no_account()
    {
        DraftSeed seed = DraftDerivation.Create(Request(DraftKind.New));

        Assert.Null(seed.Identity);
        Assert.Null(seed.Account);
    }

    [Fact]
    public void New_message_from_mailto_takes_its_fields_and_focuses_the_body()
    {
        Assert.True(Mailto.TryParse("mailto:bob@example.net?subject=Hello&cc=carol@example.net&body=Line%201%0ALine%202", out MailtoMessage? mailto));

        DraftSeed seed = DraftDerivation.Create(Request(DraftKind.New) with { Mailto = mailto, DefaultIdentity = WorkAlias.Id });

        Assert.Equal(["bob@example.net"], Addresses(seed.Addresses.To));
        Assert.Equal(["carol@example.net"], Addresses(seed.Addresses.Cc));
        Assert.Equal("Hello", seed.Subject);
        Assert.Equal(["Line 1", "Line 2"], seed.BodyLines);
        Assert.Equal(WorkAlias, seed.Identity);
        Assert.Equal(ComposeFocus.Body, seed.InitialFocus);
    }

    [Fact]
    public void New_message_from_mailto_without_subject_focuses_the_subject()
    {
        Assert.True(Mailto.TryParse("mailto:bob@example.net", out MailtoMessage? mailto));

        Assert.Equal(ComposeFocus.Subject, DraftDerivation.Create(Request(DraftKind.New) with { Mailto = mailto }).InitialFocus);
    }

    [Fact]
    public void Reply_goes_to_the_sender_in_the_source_thread_with_a_collapsed_quote()
    {
        DraftSeed seed = DraftDerivation.Create(Request(DraftKind.Reply, RichSource(), Content));

        Assert.Equal(Work, seed.Account);
        Assert.Equal(WorkAlias, seed.Identity);
        Assert.Equal([Alice], seed.Addresses.To);
        Assert.Empty(seed.Addresses.Cc);
        Assert.Empty(seed.Addresses.Bcc);
        Assert.Equal("Re: Plan", seed.Subject);
        Assert.False(seed.ShowSubject);
        Assert.Equal("<m2@example.net>", seed.References.InReplyTo);
        Assert.Equal(["<m1@example.net>", "<m2@example.net>"], seed.References.References);
        Assert.Equal(new MessageId(500), seed.Source);
        Assert.Equal(new ThreadId(70), seed.Thread);
        Assert.Null(seed.ForwardHeader);
        Assert.Equal(new DraftQuote("<m2@example.net>", QuoteKind.Reply, "On 2026-03-04 09:30, Alice <alice@example.net> wrote:", Content.Html, "Hi", true), seed.Quote);
        Assert.Equal([new SourcePartCopy(SourcePartKind.InlineResource, "1.2", "logo@example.net", "logo.png", "image/png", 300)], seed.PartsToCopy);
        Assert.Equal(ComposeFocus.Body, seed.InitialFocus);
    }

    [Fact]
    public void Reply_all_copies_the_other_recipients()
    {
        DraftSeed seed = DraftDerivation.Create(Request(DraftKind.ReplyAll, RichSource(), Content));

        Assert.Equal([Alice], seed.Addresses.To);
        Assert.Equal([Bob, Carol], seed.Addresses.Cc);
        Assert.Equal("Re: Plan", seed.Subject);
        Assert.False(seed.ShowSubject);
        Assert.Equal("<m2@example.net>", seed.References.InReplyTo);
        Assert.Equal(new ThreadId(70), seed.Thread);
        Assert.Equal(QuoteKind.Reply, seed.Quote!.Kind);
    }

    [Fact]
    public void Reply_before_the_body_is_available_has_only_the_attribution()
    {
        DraftSeed seed = DraftDerivation.Create(Request(DraftKind.Reply, RichSource(), content: null));

        Assert.False(seed.Quote!.IsContentAvailable);
        Assert.Equal(string.Empty, seed.Quote.Html);
        Assert.StartsWith("On ", seed.Quote.Attribution, StringComparison.Ordinal);
        Assert.Empty(seed.PartsToCopy);
    }

    [Fact]
    public void Attribution_uses_only_the_address_when_the_sender_has_no_name()
    {
        DraftSeed seed = DraftDerivation.Create(Request(DraftKind.Reply, Source(from: A("alice@example.net")), Content));

        Assert.Equal("On 2026-03-04 09:30, alice@example.net wrote:", seed.Quote!.Attribution);
    }

    [Fact]
    public void Forward_has_no_recipients_a_header_an_expanded_quote_and_the_source_attachments()
    {
        DraftSeed seed = DraftDerivation.Create(Request(DraftKind.Forward, RichSource(), Content));

        Assert.Equal(WorkAlias, seed.Identity);
        Assert.Same(DraftAddresses.Empty, seed.Addresses);
        Assert.Equal("Fwd: Plan", seed.Subject);
        Assert.True(seed.ShowSubject);
        Assert.Null(seed.References.InReplyTo);
        Assert.Equal(["<m1@example.net>", "<m2@example.net>"], seed.References.References);
        Assert.Equal(new ThreadId(70), seed.Thread);
        Assert.Equal(new DraftQuote("<m2@example.net>", QuoteKind.Forward, string.Empty, Content.Html, "Hi", false), seed.Quote);
        Assert.Equal("---------- Forwarded message ----------", seed.ForwardHeader!.Title);
        Assert.Equal(
            [
                new ForwardHeaderRow("From", "Alice <alice@example.net>"),
                new ForwardHeaderRow("Date", "2026-03-04 09:30"),
                new ForwardHeaderRow("Subject", "Re: Plan"),
                new ForwardHeaderRow("To", "Sales Team <sales@example.com>, Bob <bob@example.net>"),
                new ForwardHeaderRow("Cc", "carol@example.net"),
            ],
            seed.ForwardHeader.Rows);
        Assert.Equal(
            [
                new SourcePartCopy(SourcePartKind.Attachment, "2", null, "plan.pdf", "application/pdf", 1200),
                new SourcePartCopy(SourcePartKind.InlineResource, "1.2", "logo@example.net", "logo.png", "image/png", 300),
            ],
            seed.PartsToCopy);
        Assert.Equal(ComposeFocus.Recipients, seed.InitialFocus);
    }

    [Fact]
    public void Forward_header_omits_empty_recipient_rows()
    {
        DraftSeed seed = DraftDerivation.Create(Request(DraftKind.Forward, Source(to: [], cc: []), Content));

        Assert.Equal(["From", "Date", "Subject"], seed.ForwardHeader!.Rows.Select(row => row.Label));
    }

    [Fact]
    public void Forward_as_attachment_copies_the_whole_original_message()
    {
        DraftSeed seed = DraftDerivation.Create(Request(DraftKind.ForwardAsAttachment, RichSource(), Content));

        Assert.Equal(WorkAlias, seed.Identity);
        Assert.Same(DraftAddresses.Empty, seed.Addresses);
        Assert.Equal("Fwd: Plan", seed.Subject);
        Assert.True(seed.ShowSubject);
        Assert.Null(seed.References.InReplyTo);
        Assert.Equal(["<m1@example.net>", "<m2@example.net>"], seed.References.References);
        Assert.Equal(new ThreadId(70), seed.Thread);
        Assert.Null(seed.Quote);
        Assert.Null(seed.ForwardHeader);
        Assert.Equal([new SourcePartCopy(SourcePartKind.OriginalMessage, string.Empty, null, "Re_ Plan.eml", "message/rfc822", null)], seed.PartsToCopy);
    }

    [Theory]
    [InlineData("", "message.eml")]
    [InlineData("a/b\\c?", "a_b_c_.eml")]
    [InlineData("報告...", "報告.eml")]
    public void Forwarded_message_file_name_is_the_subject_made_safe(string subject, string expected)
    {
        DraftSeed seed = DraftDerivation.Create(Request(DraftKind.ForwardAsAttachment, Source(subject: subject)));

        Assert.Equal(expected, seed.PartsToCopy.Single().FileName);
    }

    [Fact]
    public void Resend_copies_recipients_subject_body_and_attachments_into_a_new_thread()
    {
        SourceMessage source = RichSource() with { From = A("sales@example.com", "Sales Team") };

        DraftSeed seed = DraftDerivation.Create(Request(DraftKind.Resend, source, Content));

        Assert.Equal(Work, seed.Account);
        Assert.Equal(WorkAlias, seed.Identity);
        Assert.Equal(source.To, seed.Addresses.To);
        Assert.Equal(source.Cc, seed.Addresses.Cc);
        Assert.Empty(seed.Addresses.Bcc);
        Assert.Equal("Re: Plan", seed.Subject);
        Assert.True(seed.ShowSubject);
        Assert.Same(DraftReferences.None, seed.References);
        Assert.Null(seed.Thread);
        Assert.Null(seed.Quote);
        Assert.Equal(Content.Html, seed.ImportHtml);
        Assert.Equal(
            [
                new SourcePartCopy(SourcePartKind.Attachment, "2", null, "plan.pdf", "application/pdf", 1200),
                new SourcePartCopy(SourcePartKind.InlineResource, "1.2", "logo@example.net", "logo.png", "image/png", 300),
            ],
            seed.PartsToCopy);
        Assert.Equal(ComposeFocus.Body, seed.InitialFocus);
    }

    [Fact]
    public void Resend_of_a_plain_text_message_imports_escaped_paragraphs()
    {
        DraftSeed seed = DraftDerivation.Create(Request(DraftKind.Resend, Source(from: A("me@example.com")), new QuoteSource(string.Empty, "a < b\r\n\r\nend")));

        Assert.Equal(WorkAccount, seed.Identity);
        Assert.Equal("<p>a &lt; b</p><p><br></p><p>end</p>", seed.ImportHtml);
    }

    [Fact]
    public void Kinds_other_than_new_require_a_source()
    {
        Assert.Throws<ArgumentException>(() => DraftDerivation.Create(Request(DraftKind.Reply)));
    }

    [Fact]
    public void Referenced_content_ids_are_decoded_and_case_insensitive()
    {
        IReadOnlySet<string> ids = DraftDerivation.ReferencedContentIds("<img src=\"CID:a%40b\"><img src='cid:c@d'><div style=\"background:url(cid:e@f)\">");

        Assert.True(ids.SetEquals(["a@b", "c@d", "e@f"]));
        Assert.Contains("A@B", ids);
    }

    [Fact]
    public void Reply_target_is_the_last_visible_message_that_is_not_a_draft()
    {
        DateTimeOffset t = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        ReplyCandidate[] messages =
        [
            new(new MessageId(1), t, false, true),
            new(new MessageId(2), t.AddMinutes(3), false, true),
            new(new MessageId(3), t.AddMinutes(5), true, true),
            new(new MessageId(4), t.AddMinutes(9), false, false),
            new(new MessageId(5), t.AddMinutes(1), false, true),
        ];

        Assert.Equal(new MessageId(2), DraftDerivation.SelectReplyTarget(messages));
        Assert.Null(DraftDerivation.SelectReplyTarget([messages[2], messages[3]]));
    }
}
