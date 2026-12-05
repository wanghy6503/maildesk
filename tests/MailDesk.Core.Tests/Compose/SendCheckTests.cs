using MailDesk.Core.Compose;
using static MailDesk.Core.Tests.Compose.ComposeFixtures;

namespace MailDesk.Core.Tests.Compose;

public sealed class SendCheckTests
{
    private static readonly SendCheckFacts Good = new(
        SendIdentityStatus.Available,
        new DraftAddresses([A("bob@example.net")], [], []),
        "Hello",
        [],
        "See you tomorrow.",
        0);

    [Fact]
    public void A_complete_draft_has_no_blockers_or_warnings()
    {
        SendCheckResult result = SendCheck.Evaluate(Good);

        Assert.True(result.CanSend);
        Assert.Empty(result.Blockers);
        Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData(SendIdentityStatus.NotSelected, SendBlockerKind.NoIdentity)]
    [InlineData(SendIdentityStatus.Unavailable, SendBlockerKind.IdentityUnavailable)]
    public void Missing_or_unavailable_identity_blocks(SendIdentityStatus status, SendBlockerKind kind)
    {
        SendCheckResult result = SendCheck.Evaluate(Good with { Identity = status });

        Assert.False(result.CanSend);
        Assert.Equal([new SendBlocker(kind)], result.Blockers);
    }

    [Fact]
    public void No_recipients_blocks()
    {
        Assert.Equal([new SendBlocker(SendBlockerKind.NoRecipients)], SendCheck.Evaluate(Good with { Addresses = DraftAddresses.Empty }).Blockers);
    }

    [Fact]
    public void Bcc_alone_is_enough_recipients()
    {
        Assert.True(SendCheck.Evaluate(Good with { Addresses = new DraftAddresses([], [], [A("bob@example.net")]) }).CanSend);
    }

    [Fact]
    public void Every_invalid_and_non_ascii_address_is_listed_with_the_address()
    {
        SendCheckFacts facts = Good with
        {
            Addresses = new DraftAddresses([A("bob@example.net"), A("使用者@example.com")], [A("broken")], [A("also broken@example.org")]),
        };

        Assert.Equal(
            [
                new SendBlocker(SendBlockerKind.InvalidAddress, "broken"),
                new SendBlocker(SendBlockerKind.InvalidAddress, "also broken@example.org"),
                new SendBlocker(SendBlockerKind.NonAsciiAddress, "使用者@example.com"),
            ],
            SendCheck.Evaluate(facts).Blockers);
    }

    [Fact]
    public void Failed_attachments_block_and_name_the_attachment()
    {
        SendCheckAttachment failed = new(7, "report.pdf", DraftAttachmentState.Failed, 0, false);
        SendCheckAttachment ready = new(8, "notes.txt", DraftAttachmentState.Ready, 10, false);

        Assert.Equal([new SendBlocker(SendBlockerKind.FailedAttachment, Attachment: failed)], SendCheck.Evaluate(Good with { Attachments = [ready, failed] }).Blockers);
    }

    [Fact]
    public void Total_size_above_the_limit_blocks_including_inline_images()
    {
        SendCheckAttachment file = new(1, "big.bin", DraftAttachmentState.Ready, 24_000_000, false);
        SendCheckAttachment image = new(2, "logo.png", DraftAttachmentState.Ready, 1_000_000, true);
        SendCheckAttachment extra = new(3, "x.png", DraftAttachmentState.Ready, 1, true);

        Assert.True(SendCheck.Evaluate(Good with { Attachments = [file, image] }).CanSend);
        Assert.Equal([new SendBlocker(SendBlockerKind.AttachmentsTooLarge)], SendCheck.Evaluate(Good with { Attachments = [file, image, extra] }).Blockers);
    }

    [Fact]
    public void Blockers_are_listed_in_check_order()
    {
        SendCheckFacts facts = new(
            SendIdentityStatus.NotSelected,
            DraftAddresses.Empty,
            string.Empty,
            [new SendCheckAttachment(1, "a", DraftAttachmentState.Failed, 30_000_000, false)],
            string.Empty,
            0);

        Assert.Equal(
            [SendBlockerKind.NoIdentity, SendBlockerKind.NoRecipients, SendBlockerKind.FailedAttachment, SendBlockerKind.AttachmentsTooLarge],
            SendCheck.Evaluate(facts).Blockers.Select(blocker => blocker.Kind));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_subject_warns(string subject)
    {
        Assert.Equal([new SendWarning(SendWarningKind.EmptySubject)], SendCheck.Evaluate(Good with { Subject = subject }).Warnings);
    }

    [Theory]
    [InlineData("請參考附件")]
    [InlineData("附檔是報價單")]
    [InlineData("附上會議紀錄")]
    [InlineData("檔案如附，請查收")]
    [InlineData("Please see the ATTACHED file")]
    [InlineData("I will Attach it")]
    [InlineData("the attachment")]
    [InlineData("Enclosed is the report")]
    public void Mentioning_an_attachment_without_one_warns(string userText)
    {
        Assert.Equal([new SendWarning(SendWarningKind.MissingAttachment)], SendCheck.Evaluate(Good with { UserText = userText }).Warnings);
    }

    [Fact]
    public void Mentioning_an_attachment_with_only_inline_images_still_warns()
    {
        SendCheckFacts facts = Good with
        {
            UserText = "see attachment",
            Attachments = [new SendCheckAttachment(1, "logo.png", DraftAttachmentState.Ready, 10, true)],
        };

        Assert.Equal([new SendWarning(SendWarningKind.MissingAttachment)], SendCheck.Evaluate(facts).Warnings);
    }

    [Fact]
    public void Mentioning_an_attachment_with_a_real_attachment_does_not_warn()
    {
        SendCheckFacts facts = Good with
        {
            UserText = "see attachment",
            Attachments = [new SendCheckAttachment(1, "a.pdf", DraftAttachmentState.Adding, 0, false)],
        };

        Assert.Empty(SendCheck.Evaluate(facts).Warnings);
    }

    [Fact]
    public void Only_the_user_text_is_searched_for_attachment_keywords()
    {
        // 主旨、引文與簽名不在 userText 中：即使它們提到附件也不警告
        SendCheckFacts facts = Good with { Subject = "Attachment for you", UserText = "Thanks!" };

        Assert.Empty(SendCheck.Evaluate(facts).Warnings);
    }

    [Fact]
    public void Unfilled_template_variables_warn_with_their_count()
    {
        Assert.Equal([new SendWarning(SendWarningKind.UnfilledVariables, 3)], SendCheck.Evaluate(Good with { UnfilledVariables = 3 }).Warnings);
    }

    [Fact]
    public void All_warnings_are_listed_together()
    {
        SendCheckFacts facts = Good with { Subject = string.Empty, UserText = "attached", UnfilledVariables = 1 };

        Assert.Equal(
            [SendWarningKind.EmptySubject, SendWarningKind.MissingAttachment, SendWarningKind.UnfilledVariables],
            SendCheck.Evaluate(facts).Warnings.Select(warning => warning.Kind));
    }
}
