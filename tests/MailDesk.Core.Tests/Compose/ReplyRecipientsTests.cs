using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using static MailDesk.Core.Tests.Compose.ComposeFixtures;

namespace MailDesk.Core.Tests.Compose;

public sealed class ReplyRecipientsTests
{
    private static readonly EmailAddress Alice = A("alice@example.net", "Alice");
    private static readonly EmailAddress Bob = A("bob@example.net", "Bob");
    private static readonly EmailAddress Carol = A("carol@example.net", "Carol");
    private static readonly EmailAddress List = A("list@example.org", "List");

    [Fact]
    public void Reply_goes_to_reply_to_when_its_first_address_is_not_me()
    {
        SourceMessage source = Source(from: Alice, to: [A("me@example.com")], replyTo: [List, A("list@example.org", "Dup")]);

        Assert.Equal([List], ReplyRecipients.ForReply(source, Me));
    }

    [Fact]
    public void Reply_ignores_reply_to_that_is_me_and_goes_to_the_sender()
    {
        SourceMessage source = Source(from: Alice, to: [A("me@example.com")], replyTo: [A("Me+lists@example.com"), List]);

        Assert.Equal([Alice], ReplyRecipients.ForReply(source, Me));
    }

    [Fact]
    public void Reply_to_my_own_message_goes_to_its_recipients()
    {
        SourceMessage source = Source(from: A("ME@example.com", "Me"), to: [Bob, A("bob+x@example.net"), Carol], cc: [Alice]);

        Assert.Equal([Bob, Carol], ReplyRecipients.ForReply(source, Me));
    }

    [Fact]
    public void Reply_from_an_alias_with_a_plus_tag_counts_as_my_own_message()
    {
        SourceMessage source = Source(from: A("sales+promo@example.com"), to: [Bob]);

        Assert.Equal([Bob], ReplyRecipients.ForReply(source, Me));
    }

    [Fact]
    public void Reply_goes_to_the_sender_otherwise()
    {
        SourceMessage source = Source(from: Alice, to: [A("me@example.com"), Bob], cc: [Carol]);

        Assert.Equal([Alice], ReplyRecipients.ForReply(source, Me));
    }

    [Fact]
    public void Reply_all_copies_the_other_recipients_without_me_or_the_sender()
    {
        SourceMessage source = Source(
            from: Alice,
            to: [A("Me@Example.com"), Bob, A("alice+x@example.net")],
            cc: [A("BOB@example.net", "Bobby"), Carol, A("sales@example.com")]);

        DraftAddresses result = ReplyRecipients.ForReplyAll(source, Me);

        Assert.Equal([Alice], result.To);
        Assert.Equal([Bob, Carol], result.Cc);
        Assert.Empty(result.Bcc);
    }

    [Fact]
    public void Reply_all_through_reply_to_removes_addresses_already_in_the_recipients()
    {
        SourceMessage source = Source(from: Alice, to: [List, Bob], cc: [A("LIST@example.org")], replyTo: [List]);

        DraftAddresses result = ReplyRecipients.ForReplyAll(source, Me);

        Assert.Equal([List], result.To);
        Assert.Equal([Bob], result.Cc);
    }

    [Fact]
    public void Reply_all_to_my_own_message_copies_only_its_cc()
    {
        SourceMessage source = Source(from: A("me@example.com"), to: [Bob, Carol], cc: [Alice, A("carol@example.net"), A("me@example.org")]);

        DraftAddresses result = ReplyRecipients.ForReplyAll(source, Me);

        Assert.Equal([Bob, Carol], result.To);
        Assert.Equal([Alice], result.Cc);
    }

    [Fact]
    public void Reply_all_is_available_only_when_there_is_someone_else()
    {
        Assert.False(ReplyRecipients.CanReplyAll(Source(from: Alice, to: [A("me@example.com")]), Me));
        Assert.False(ReplyRecipients.CanReplyAll(Source(from: Alice, to: [A("me+x@example.com")], cc: [A("alice@example.net")]), Me));
        Assert.True(ReplyRecipients.CanReplyAll(Source(from: Alice, to: [A("me@example.com"), Bob]), Me));
        Assert.True(ReplyRecipients.CanReplyAll(Source(from: A("me@example.com"), to: [Bob, Carol]), Me));
        Assert.False(ReplyRecipients.CanReplyAll(Source(from: A("me@example.com"), to: [Bob]), Me));
    }

    [Fact]
    public void Converting_a_reply_to_reply_all_only_adds_the_missing_addresses()
    {
        SourceMessage source = Source(from: Alice, to: [A("me@example.com"), Bob], cc: [Carol]);
        // 使用者已經刪掉了 Alice、手動把 Carol 移到密件副本並加入了 List
        DraftAddresses current = new([List], [], [A("CAROL@example.net")]);

        DraftAddresses result = ReplyRecipients.Convert(current, ["list@example.org"], DraftKind.Reply, DraftKind.ReplyAll, source, Me);

        Assert.Equal([List], result.To);
        Assert.Equal([Bob], result.Cc);
        Assert.Equal(Addresses(current.Bcc), Addresses(result.Bcc));
    }

    [Fact]
    public void Converting_reply_all_to_reply_keeps_manually_added_addresses()
    {
        SourceMessage source = Source(from: Alice, to: [A("me@example.com"), Bob], cc: [Carol]);
        DraftAddresses current = new([Alice, List], [Bob, Carol], []);

        DraftAddresses result = ReplyRecipients.Convert(current, ["carol@example.net", "list@example.org"], DraftKind.ReplyAll, DraftKind.Reply, source, Me);

        Assert.Equal([Alice, List], result.To);
        Assert.Equal([Carol], result.Cc);
    }

    [Fact]
    public void Converting_reply_all_to_reply_and_back_restores_the_reply_all_recipients()
    {
        SourceMessage source = Source(from: Alice, to: [A("me@example.com"), Bob], cc: [Carol]);
        DraftAddresses replyAll = ReplyRecipients.ForReplyAll(source, Me);

        DraftAddresses reply = ReplyRecipients.Convert(replyAll, [], DraftKind.ReplyAll, DraftKind.Reply, source, Me);
        DraftAddresses back = ReplyRecipients.Convert(reply, [], DraftKind.Reply, DraftKind.ReplyAll, source, Me);

        Assert.Equal([Alice], reply.To);
        Assert.Empty(reply.Cc);
        Assert.Equal(replyAll.To, back.To);
        Assert.Equal(replyAll.Cc, back.Cc);
    }

    [Fact]
    public void Converting_to_the_same_kind_changes_nothing()
    {
        SourceMessage source = Source(from: Alice, to: [A("me@example.com"), Bob]);
        DraftAddresses current = new([Alice], [], []);

        Assert.Same(current, ReplyRecipients.Convert(current, [], DraftKind.Reply, DraftKind.Reply, source, Me));
    }
}
