using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Mail;

/// <summary>郵件歸入討論串：提供者的討論串識別、In-Reply-To、References 由後往前、亂序到達與參照取樣。</summary>
public sealed class ThreadingTests
{
    [Fact]
    public async Task Gmail_thread_id_decides_the_thread_even_against_the_references()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync(usesLabels: true);
        FolderId all = await fixture.CollectionAsync(account, "[Gmail]/All Mail", CollectionRole.All);

        StoredMessage first = await fixture.DeliverAsync(account, all, TestMail.Message("<a@x>", providerMessageId: "1", providerThreadId: "100"), uid: 1);
        StoredMessage sameThread = await fixture.DeliverAsync(account, all, TestMail.Message("<b@x>", providerMessageId: "2", providerThreadId: "100"), uid: 2);
        StoredMessage otherThread = await fixture.DeliverAsync(account, all, TestMail.Message("<c@x>", providerMessageId: "3", providerThreadId: "200", inReplyTo: ["<a@x>"]), uid: 3);

        Assert.Equal(first.Thread, sameThread.Thread);
        Assert.NotEqual(first.Thread, otherThread.Thread);
        Assert.Equal(["100", "200"], fixture.Query<string>("SELECT provider_thread_id FROM thread ORDER BY id"));
    }

    [Fact]
    public async Task Gmail_message_without_a_thread_id_falls_back_to_the_references()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync(usesLabels: true);
        FolderId all = await fixture.CollectionAsync(account, "[Gmail]/All Mail", CollectionRole.All);
        StoredMessage first = await fixture.DeliverAsync(account, all, TestMail.Message("<a@x>", providerMessageId: "1", providerThreadId: "100"), uid: 1);

        StoredMessage reply = await fixture.DeliverAsync(account, all, TestMail.Message("<b@x>", providerMessageId: "2", inReplyTo: ["<a@x>"]), uid: 2);

        Assert.Equal(first.Thread, reply.Thread);
    }

    [Fact]
    public async Task Thread_id_of_an_account_without_labels_is_ignored()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync();
        FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);

        StoredMessage a = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", providerThreadId: "100"), uid: 1);
        StoredMessage b = await fixture.DeliverAsync(account, inbox, TestMail.Message("<b@x>", providerThreadId: "100"), uid: 2);

        Assert.NotEqual(a.Thread, b.Thread);
        Assert.Null(fixture.Scalar<string?>("SELECT provider_thread_id FROM thread WHERE id = @id", new { id = a.Thread.Value }));
    }

    [Fact]
    public async Task Reply_joins_the_thread_of_its_in_reply_to()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await SetupAsync(fixture);
        StoredMessage root = await Deliver(fixture, account, inbox, TestMail.Message("<root@x>"));

        StoredMessage reply = await Deliver(fixture, account, inbox, TestMail.Message("<reply@x>", inReplyTo: ["<root@x>"]));

        Assert.Equal(root.Thread, reply.Thread);
    }

    [Fact]
    public async Task In_reply_to_wins_over_the_references_and_the_last_reference_wins_over_earlier_ones()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await SetupAsync(fixture);
        StoredMessage one = await Deliver(fixture, account, inbox, TestMail.Message("<one@x>"));
        StoredMessage two = await Deliver(fixture, account, inbox, TestMail.Message("<two@x>"));
        StoredMessage three = await Deliver(fixture, account, inbox, TestMail.Message("<three@x>"));

        StoredMessage byReply = await Deliver(fixture, account, inbox, TestMail.Message("<a@x>", inReplyTo: ["<one@x>"], references: ["<two@x>", "<three@x>"]));
        StoredMessage byLastReference = await Deliver(fixture, account, inbox, TestMail.Message("<b@x>", references: ["<one@x>", "<two@x>", "<three@x>"]));
        StoredMessage byEarlierReference = await Deliver(fixture, account, inbox, TestMail.Message("<c@x>", inReplyTo: ["<unknown@x>"], references: ["<one@x>", "<two@x>", "<missing@x>"]));

        Assert.Equal(one.Thread, byReply.Thread);
        Assert.Equal(three.Thread, byLastReference.Thread);
        Assert.Equal(two.Thread, byEarlierReference.Thread);
    }

    [Fact]
    public async Task Last_in_reply_to_value_is_the_one_used()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await SetupAsync(fixture);
        StoredMessage one = await Deliver(fixture, account, inbox, TestMail.Message("<one@x>"));
        StoredMessage two = await Deliver(fixture, account, inbox, TestMail.Message("<two@x>"));

        StoredMessage reply = await Deliver(fixture, account, inbox, TestMail.Message("<r@x>", inReplyTo: ["<one@x>", "<two@x>"]));

        Assert.Equal(two.Thread, reply.Thread);
        Assert.NotEqual(one.Thread, reply.Thread);
        Assert.Equal("two@x", fixture.Scalar<string>("SELECT in_reply_to FROM message WHERE id = @id", new { id = reply.Id.Value }));
    }

    [Fact]
    public async Task Reply_arriving_before_its_parent_still_ends_up_in_one_thread()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await SetupAsync(fixture);

        StoredMessage reply = await Deliver(fixture, account, inbox, TestMail.Message("<reply@x>", inReplyTo: ["<root@x>"], references: ["<root@x>"]));
        StoredMessage root = await Deliver(fixture, account, inbox, TestMail.Message("<root@x>"));
        StoredMessage sibling = await Deliver(fixture, account, inbox, TestMail.Message("<sibling@x>", references: ["<root@x>"]));

        Assert.Equal(reply.Thread, root.Thread);
        Assert.Equal(reply.Thread, sibling.Thread);
        Assert.Equal(1, fixture.Scalar<long>("SELECT count(*) FROM thread"));
    }

    [Fact]
    public async Task Only_the_sampled_references_of_a_long_chain_are_looked_up_and_registered()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await SetupAsync(fixture);
        StoredMessage middle = await Deliver(fixture, account, inbox, TestMail.Message("<r10@x>"));
        StoredMessage first = await Deliver(fixture, account, inbox, TestMail.Message("<r0@x>"));
        string[] chain = [.. Enumerable.Range(0, 150).Select(i => $"<r{i}@x>")];

        // r10 不在取樣中（取樣是第一個與最後 97 個），只有第一個 r0 被找到
        StoredMessage reply = await Deliver(fixture, account, inbox, TestMail.Message("<new@x>", references: chain));

        Assert.Equal(first.Thread, reply.Thread);
        Assert.NotEqual(middle.Thread, reply.Thread);
        Assert.Equal(1 + 1 + 97, fixture.Scalar<long>("SELECT count(*) FROM thread_reference WHERE thread_id = @id", new { id = reply.Thread.Value }));
        Assert.Equal(0, fixture.Scalar<long>("SELECT count(*) FROM thread_reference WHERE header_message_id = 'r52@x'"));
        Assert.Equal(150, fixture.Scalar<long>("SELECT json_array_length(reference_ids) FROM message WHERE id = @id", new { id = reply.Id.Value }));
    }

    [Fact]
    public async Task Same_subject_without_references_does_not_merge_threads()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await SetupAsync(fixture);

        StoredMessage a = await Deliver(fixture, account, inbox, TestMail.Message("<a@x>", subject: "Weekly report"));
        StoredMessage b = await Deliver(fixture, account, inbox, TestMail.Message("<b@x>", subject: "Weekly report"));
        StoredMessage c = await Deliver(fixture, account, inbox, TestMail.Message("<c@x>", subject: "Re: Weekly report"));

        Assert.Equal(3, new[] { a.Thread, b.Thread, c.Thread }.Distinct().Count());
    }

    [Fact]
    public async Task References_already_pointing_to_another_thread_are_not_rewritten_and_threads_are_not_merged()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await SetupAsync(fixture);
        StoredMessage one = await Deliver(fixture, account, inbox, TestMail.Message("<one@x>"));
        StoredMessage two = await Deliver(fixture, account, inbox, TestMail.Message("<two@x>"));

        StoredMessage bridge = await Deliver(fixture, account, inbox, TestMail.Message("<bridge@x>", inReplyTo: ["<one@x>"], references: ["<two@x>", "<new@x>"]));

        Assert.Equal(one.Thread, bridge.Thread);
        Assert.Equal(two.Thread.Value, fixture.Scalar<long>("SELECT thread_id FROM thread_reference WHERE header_message_id = 'two@x'"));
        Assert.Equal(one.Thread.Value, fixture.Scalar<long>("SELECT thread_id FROM thread_reference WHERE header_message_id = 'new@x'"));
        Assert.Equal(one.Thread.Value, fixture.Scalar<long>("SELECT thread_id FROM thread_reference WHERE header_message_id = 'bridge@x'"));
        Assert.Equal(two.Thread.Value, fixture.Scalar<long>("SELECT thread_id FROM message WHERE id = @id", new { id = two.Id.Value }));
    }

    [Fact]
    public async Task Message_keeps_its_thread_and_identity_when_written_again()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await SetupAsync(fixture);
        StoredMessage reply = await Deliver(fixture, account, inbox, TestMail.Message("<reply@x>", inReplyTo: ["<root@x>"]));
        await Deliver(fixture, account, inbox, TestMail.Message("<other@x>"));

        StoredMessage again = await fixture.DeliverAsync(account, inbox, TestMail.Message("<reply@x>", inReplyTo: ["<root@x>"], received: MailFixture.Start.AddDays(3)), uid: 99);

        Assert.Equal(reply, again with { Created = true });
        Assert.Equal(MailFixture.Start.ToUnixTimeMilliseconds(), fixture.Scalar<long>("SELECT received_at FROM message WHERE id = @id", new { id = reply.Id.Value }));
    }

    [Fact]
    public async Task References_are_kept_per_account()
    {
        using var fixture = new MailFixture();
        AccountId a = await fixture.AddAccountAsync("a@example.com");
        AccountId b = await fixture.AddAccountAsync("b@example.com");
        FolderId inboxA = await fixture.CollectionAsync(a, "INBOX", CollectionRole.Inbox);
        FolderId inboxB = await fixture.CollectionAsync(b, "INBOX", CollectionRole.Inbox);
        StoredMessage root = await fixture.DeliverAsync(a, inboxA, TestMail.Message("<root@x>"), uid: 1);

        StoredMessage reply = await fixture.DeliverAsync(b, inboxB, TestMail.Message("<reply@x>", inReplyTo: ["<root@x>"]), uid: 1);

        Assert.NotEqual(root.Thread, reply.Thread);
        Assert.Equal(b.Value, fixture.Scalar<long>("SELECT account_id FROM thread WHERE id = @id", new { id = reply.Thread.Value }));
        fixture.AssertConsistent();
    }

    private static async Task<(AccountId Account, FolderId Inbox)> SetupAsync(MailFixture fixture)
    {
        AccountId account = await fixture.AddAccountAsync();
        return (account, await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox));
    }

    private static int _uid;

    private static Task<StoredMessage> Deliver(MailFixture fixture, AccountId account, FolderId inbox, IncomingMessage message) =>
        fixture.DeliverAsync(account, inbox, message, uid: Interlocked.Increment(ref _uid));
}
