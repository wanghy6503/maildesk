using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Tests.Compose.Drafts;

/// <summary>撰寫檢視從草稿的狀態推得的部分：主旨欄是否預設顯示、開啟時的焦點，以及附件是不是內嵌圖片。</summary>
public sealed class DraftEditStateTests
{
    [Theory]
    [InlineData(DraftKind.New, true)]
    [InlineData(DraftKind.Reply, false)]
    [InlineData(DraftKind.ReplyAll, false)]
    [InlineData(DraftKind.Forward, true)]
    [InlineData(DraftKind.ForwardAsAttachment, true)]
    [InlineData(DraftKind.Resend, true)]
    public void Replies_hide_the_subject_field_by_default(DraftKind kind, bool shown)
    {
        Assert.Equal(shown, State(kind, DraftAddresses.Empty, "Subject").ShowSubject);
    }

    [Theory]
    [InlineData(false, "Subject", ComposeFocus.Recipients)]
    [InlineData(false, "", ComposeFocus.Recipients)]
    [InlineData(true, "", ComposeFocus.Subject)]
    [InlineData(true, "   ", ComposeFocus.Subject)]
    [InlineData(true, "Subject", ComposeFocus.Body)]
    public void The_initial_focus_is_the_first_empty_field_of_recipients_and_subject(bool hasRecipient, string subject, ComposeFocus expected)
    {
        DraftAddresses addresses = hasRecipient ? new DraftAddresses([new EmailAddress(null, "a@example.com")], [], []) : DraftAddresses.Empty;

        Assert.Equal(expected, State(DraftKind.New, addresses, subject).InitialFocus);
    }

    [Fact]
    public void Only_a_recipient_in_to_counts_for_the_initial_focus()
    {
        var addresses = new DraftAddresses([], [new EmailAddress(null, "cc@example.com")], [new EmailAddress(null, "bcc@example.com")]);

        Assert.Equal(ComposeFocus.Recipients, State(DraftKind.New, addresses, "Subject").InitialFocus);
    }

    [Fact]
    public void An_attachment_with_a_content_id_is_an_inline_image()
    {
        var attachment = new DraftAttachment(1, "a.png", "image/png", 10, DraftAttachmentState.Ready);

        Assert.False(attachment.IsInline);
        Assert.True((attachment with { ContentId = "x@example.com" }).IsInline);
    }

    private static DraftEditState State(DraftKind kind, DraftAddresses addresses, string subject) =>
        new(new DraftId(1), new AccountId(1), kind, DraftState.Editing, null, addresses, subject, DraftFormat.Html, 1, true, DateTimeOffset.UnixEpoch, new DraftServerStatus(DraftServerState.Pending));
}
