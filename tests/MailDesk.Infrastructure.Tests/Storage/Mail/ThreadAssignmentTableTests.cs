using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Mail;

/// <summary>
/// 歸入討論串的表格化測試，逐點對照規則：提供者討論串識別的歸入與參照的登記、參照取樣的組成、
/// 查詢順序、找不到時建立新的、不以主旨歸併、不合併既有的討論串、歸入後不改變。
/// 每個案例都經由郵件儲存寫入資料庫，以登記的參照與郵件所屬的討論串驗證。
/// </summary>
public sealed class ThreadAssignmentTableTests
{
    private static readonly string LongValue = new('x', 998);

    private static readonly string TooLongValue = new('y', 999);

    // ---- 提供者討論串識別（使用標籤的帳號）----

    [Fact]
    public async Task Gmail_thread_id_joins_the_thread_with_the_same_id_and_creates_one_when_missing()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId all) = await GmailAsync(fixture);

        StoredMessage first = await Deliver(fixture, account, all, Gmail("<a@x>", "1", "100"));
        StoredMessage second = await Deliver(fixture, account, all, Gmail("<b@x>", "2", "100"));
        StoredMessage third = await Deliver(fixture, account, all, Gmail("<c@x>", "3", "200"));

        Assert.Equal(first.Thread, second.Thread);
        Assert.NotEqual(first.Thread, third.Thread);
        Assert.Equal("100", ProviderThreadId(fixture, first.Thread));
        Assert.Equal("200", ProviderThreadId(fixture, third.Thread));
    }

    [Fact]
    public async Task Gmail_thread_id_ignores_matching_references_but_still_registers_the_unregistered_sample()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId all) = await GmailAsync(fixture);
        StoredMessage parent = await Deliver(fixture, account, all, Gmail("<parent@x>", "1", "100"));

        StoredMessage child = await Deliver(fixture, account, all, Gmail("<child@x>", "2", "200", inReplyTo: ["<parent@x>"], references: ["<root@x>", "<parent@x>"]));

        Assert.NotEqual(parent.Thread, child.Thread);
        Assert.Equal(["parent@x"], References(fixture, parent.Thread));
        Assert.Equal(["child@x", "root@x"], References(fixture, child.Thread));
    }

    [Fact]
    public async Task Gmail_message_without_reference_values_registers_nothing()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId all) = await GmailAsync(fixture);

        StoredMessage message = await Deliver(fixture, account, all, Gmail(null, "1", "100"));

        Assert.Empty(References(fixture, message.Thread));
        Assert.Equal("100", ProviderThreadId(fixture, message.Thread));
    }

    [Theory]
    [InlineData(" 100 ", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    public async Task Gmail_thread_id_is_trimmed_and_a_blank_one_falls_back_to_the_references(string threadId, bool joinsByThreadId)
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId all) = await GmailAsync(fixture);
        StoredMessage byId = await Deliver(fixture, account, all, Gmail("<a@x>", "1", "100"));
        StoredMessage byReference = await Deliver(fixture, account, all, Gmail("<b@x>", "2", "200"));

        StoredMessage message = await Deliver(fixture, account, all, Gmail("<c@x>", "3", threadId, inReplyTo: ["<b@x>"]));

        Assert.Equal(joinsByThreadId ? byId.Thread : byReference.Thread, message.Thread);
    }

    // ---- 參照取樣的組成：一個新帳號中找不到任何值，所以新的討論串登記的就是整份取樣 ----

    public static TheoryData<string, string?, string[], string[], string[]> Samples
    {
        get
        {
            string[] chain150 = [.. Enumerable.Range(0, 150).Select(i => $"<r{i}@x>")];
            string[] chain98 = [.. Enumerable.Range(0, 98).Select(i => $"<r{i}@x>")];
            string[] chain97 = [.. Enumerable.Range(0, 97).Select(i => $"<r{i}@x>")];
            string[] chain100WithEmptyTail = [.. Enumerable.Range(0, 100).Select(i => i == 99 ? "<>" : $"<r{i}@x>")];
            return new TheoryData<string, string?, string[], string[], string[]>
            {
                { "own Message-ID only", "<own@x>", [], [], ["own@x"] },
                { "no values at all", null, [], [], [] },
                { "angle brackets and inner spaces are removed", " < own@x > ", [], [], ["own@x"] },
                { "value without brackets is kept", "own@x", [], [], ["own@x"] },
                { "case is preserved", "<Own@X>", ["<own@x>"], [], ["Own@X", "own@x"] },
                { "only the last In-Reply-To value", "<own@x>", ["<p1@x>", "<p2@x>"], [], ["own@x", "p2@x"] },
                { "first reference and the last 97 of a long chain", "<own@x>", [], chain150, ["own@x", "r0@x", .. Range(53, 149)] },
                { "98 references: the first plus the last 97 are all of them", null, [], chain98, Range(0, 97) },
                { "97 references are all taken", null, [], chain97, Range(0, 96) },
                { "duplicates are removed", "<a@x>", ["<a@x>"], ["<a@x>", "<b@x>", "<a@x>"], ["a@x", "b@x"] },
                { "empty values are not listed", "<>", ["  "], ["", "<  >", "<c@x>"], ["c@x"] },
                { "a value of 998 characters is kept", $"<{LongValue}>", [], [], [LongValue] },
                { "a value over 998 characters is not listed", $"<{TooLongValue}>", [$"<{TooLongValue}>"], [$"<{TooLongValue}>", "<d@x>"], ["d@x"] },
                { "positions are chosen before dropping unusable values", null, [], chain100WithEmptyTail, ["r0@x", .. Range(3, 98)] },
                { "at most 100 values", "<own@x>", ["<irt@x>"], chain150, ["own@x", "irt@x", "r0@x", .. Range(53, 149)] },
            };
        }
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public async Task New_thread_registers_exactly_the_reference_sample(string rule, string? messageId, string[] inReplyTo, string[] references, string[] expected)
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await ImapAsync(fixture);

        StoredMessage message = await Deliver(fixture, account, inbox, TestMail.Message(messageId, inReplyTo: inReplyTo, references: references));

        string[] registered = References(fixture, message.Thread);
        Assert.True(
            registered.SequenceEqual(expected.Order(StringComparer.Ordinal)),
            $"{rule}: expected [{string.Join(", ", expected.Order(StringComparer.Ordinal))}] but registered [{string.Join(", ", registered)}]");
        Assert.True(registered.Length <= 100, rule);
    }

    // ---- 查詢順序：In-Reply-To、References 由後往前、自己的 Message-ID ----

    public static TheoryData<string, string[], string?, string[], string[], string> LookupOrder => new()
    {
        // 既有的討論串以它們登記的值（每個值自成一個討論串）表示；最後一欄是應該加入的那個值的討論串
        { "In-Reply-To wins over references and own id", ["irt@x", "ref@x", "own@x"], "<own@x>", ["<irt@x>"], ["<ref@x>"], "irt@x" },
        { "the last reference wins over earlier ones", ["r1@x", "r2@x", "r3@x"], "<new@x>", [], ["<r1@x>", "<r2@x>", "<r3@x>"], "r3@x" },
        { "references are tried from the back", ["r1@x", "r2@x"], "<new@x>", ["<unknown@x>"], ["<r1@x>", "<r2@x>", "<missing@x>"], "r2@x" },
        { "a reference wins over the own id", ["ref@x", "own@x"], "<own@x>", [], ["<ref@x>"], "ref@x" },
        { "own id is used when nothing else matches", ["own@x"], "<own@x>", ["<unknown@x>"], ["<missing@x>"], "own@x" },
        { "only the last In-Reply-To value is looked up", ["early@x"], "<new@x>", ["<early@x>", "<late@x>"], [], "" },
        { "an unregistered In-Reply-To falls through to the references", ["ref@x"], "<new@x>", ["<unknown@x>"], ["<ref@x>"], "ref@x" },
        { "nothing found creates a new thread", ["other@x"], "<new@x>", ["<a@x>"], ["<b@x>"], "" },
    };

    [Theory]
    [MemberData(nameof(LookupOrder))]
    public async Task Lookup_follows_in_reply_to_then_references_from_the_back_then_the_own_id(
        string rule, string[] existing, string? messageId, string[] inReplyTo, string[] references, string expectedOwner)
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await ImapAsync(fixture);
        var owners = new Dictionary<string, ThreadId>(StringComparer.Ordinal);
        foreach (string value in existing)
        {
            owners[value] = (await Deliver(fixture, account, inbox, TestMail.Message($"<{value}>"))).Thread;
        }

        // 主旨不同，所以與自己的 Message-ID 已經存在的那封不是同一封郵件
        long threadsBefore = fixture.Scalar<long>("SELECT count(*) FROM thread");
        StoredMessage message = await Deliver(fixture, account, inbox, TestMail.Message(messageId, subject: "Probe", inReplyTo: inReplyTo, references: references));
        Assert.True(message.Created, rule);

        if (expectedOwner.Length > 0)
        {
            Assert.True(owners[expectedOwner] == message.Thread, $"{rule}: joined thread {message.Thread.Value}, expected the thread of {expectedOwner}");
            Assert.Equal(threadsBefore, fixture.Scalar<long>("SELECT count(*) FROM thread"));
        }
        else
        {
            Assert.True(!owners.ContainsValue(message.Thread), $"{rule}: joined an existing thread");
            Assert.Equal(threadsBefore + 1, fixture.Scalar<long>("SELECT count(*) FROM thread"));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reference_outside_the_sample_is_not_looked_up_and_the_first_reference_is_tried_after_the_tail(bool tailRegistered)
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await ImapAsync(fixture);
        string[] chain = [.. Enumerable.Range(0, 150).Select(i => $"<r{i}@x>")];
        ThreadId outside = (await Deliver(fixture, account, inbox, TestMail.Message("<r10@x>"))).Thread;
        ThreadId first = (await Deliver(fixture, account, inbox, TestMail.Message("<r0@x>"))).Thread;
        ThreadId? tail = tailRegistered ? (await Deliver(fixture, account, inbox, TestMail.Message("<r60@x>"))).Thread : null;

        StoredMessage message = await Deliver(fixture, account, inbox, TestMail.Message("<a@x>", references: chain));

        Assert.Equal(tail ?? first, message.Thread);
        Assert.NotEqual(outside, message.Thread);
    }

    [Fact]
    public async Task Values_registered_from_a_sample_are_found_by_later_messages()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await ImapAsync(fixture);
        string[] chain = [.. Enumerable.Range(0, 150).Select(i => $"<r{i}@x>")];
        StoredMessage reply = await Deliver(fixture, account, inbox, TestMail.Message("<reply@x>", references: chain));

        // 晚到的舊郵件以自己的 Message-ID 找到回覆先前登記的值
        StoredMessage sampled = await Deliver(fixture, account, inbox, TestMail.Message("<r120@x>"));
        StoredMessage first = await Deliver(fixture, account, inbox, TestMail.Message("<r0@x>"));
        StoredMessage notSampled = await Deliver(fixture, account, inbox, TestMail.Message("<r20@x>"));

        Assert.Equal(reply.Thread, sampled.Thread);
        Assert.Equal(reply.Thread, first.Thread);
        Assert.NotEqual(reply.Thread, notSampled.Thread);
    }

    // ---- 不以主旨歸併、不合併既有的討論串、歸入後不改變 ----

    [Theory]
    [InlineData("Weekly report", "Weekly report")]
    [InlineData("Weekly report", "Re: Weekly report")]
    [InlineData("Re: Weekly report", "RE: Re: Weekly report")]
    public async Task Same_or_reply_subject_without_references_starts_a_new_thread(string firstSubject, string secondSubject)
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await ImapAsync(fixture);

        StoredMessage a = await Deliver(fixture, account, inbox, TestMail.Message("<a@x>", subject: firstSubject));
        StoredMessage b = await Deliver(fixture, account, inbox, TestMail.Message("<b@x>", subject: secondSubject));

        Assert.NotEqual(a.Thread, b.Thread);
    }

    [Fact]
    public async Task Message_linking_two_threads_joins_one_and_leaves_the_other_intact()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await ImapAsync(fixture);
        StoredMessage one = await Deliver(fixture, account, inbox, TestMail.Message("<one@x>"));
        StoredMessage two = await Deliver(fixture, account, inbox, TestMail.Message("<two@x>"));

        StoredMessage bridge = await Deliver(fixture, account, inbox, TestMail.Message("<bridge@x>", references: ["<one@x>", "<two@x>"]));

        Assert.Equal(two.Thread, bridge.Thread);
        Assert.Equal(["one@x"], References(fixture, one.Thread));
        Assert.Equal(["bridge@x", "two@x"], References(fixture, two.Thread));
        Assert.Equal(2, fixture.Scalar<long>("SELECT count(*) FROM thread"));
        Assert.Equal(one.Thread.Value, fixture.Scalar<long>("SELECT thread_id FROM message WHERE id = @id", new { id = one.Id.Value }));
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Assigned_thread_does_not_change_when_a_later_message_would_place_it_elsewhere()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId inbox) = await ImapAsync(fixture);

        // 回覆先到，建立討論串並登記 parent；之後 parent 以另一個討論串的值為參照到達，仍歸入回覆的討論串
        StoredMessage other = await Deliver(fixture, account, inbox, TestMail.Message("<other@x>"));
        StoredMessage reply = await Deliver(fixture, account, inbox, TestMail.Message("<reply@x>", inReplyTo: ["<parent@x>"]));
        StoredMessage parent = await Deliver(fixture, account, inbox, TestMail.Message("<parent@x>", references: ["<other@x>"]));

        Assert.Equal(other.Thread, parent.Thread);
        Assert.Equal(reply.Thread.Value, fixture.Scalar<long>("SELECT thread_id FROM message WHERE id = @id", new { id = reply.Id.Value }));
        Assert.Equal(reply.Thread.Value, fixture.Scalar<long>("SELECT thread_id FROM thread_reference WHERE header_message_id = 'parent@x'"));
    }

    [Fact]
    public async Task Gmail_message_written_again_with_another_thread_id_keeps_its_thread()
    {
        using var fixture = new MailFixture();
        (AccountId account, FolderId all) = await GmailAsync(fixture);
        StoredMessage first = await Deliver(fixture, account, all, Gmail("<a@x>", "1", "100"));

        StoredMessage again = await Deliver(fixture, account, all, Gmail("<a@x>", "1", "200"));

        Assert.False(again.Created);
        Assert.Equal(first.Thread, again.Thread);
        Assert.Equal(1, fixture.Scalar<long>("SELECT count(*) FROM thread"));
    }

    private static string[] Range(int first, int last) => [.. Enumerable.Range(first, last - first + 1).Select(i => $"r{i}@x")];

    private static IncomingMessage Gmail(string? messageId, string providerMessageId, string? providerThreadId, string[]? inReplyTo = null, string[]? references = null) =>
        TestMail.Message(messageId, inReplyTo: inReplyTo, references: references, providerMessageId: providerMessageId, providerThreadId: providerThreadId);

    private static string[] References(MailFixture fixture, ThreadId thread) =>
        [.. fixture.Query<string>("SELECT header_message_id FROM thread_reference WHERE thread_id = @id", new { id = thread.Value }).Order(StringComparer.Ordinal)];

    private static string? ProviderThreadId(MailFixture fixture, ThreadId thread) =>
        fixture.Scalar<string?>("SELECT provider_thread_id FROM thread WHERE id = @id", new { id = thread.Value });

    private static async Task<(AccountId Account, FolderId Inbox)> ImapAsync(MailFixture fixture)
    {
        AccountId account = await fixture.AddAccountAsync();
        return (account, await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox));
    }

    private static async Task<(AccountId Account, FolderId All)> GmailAsync(MailFixture fixture)
    {
        AccountId account = await fixture.AddAccountAsync(usesLabels: true);
        return (account, await fixture.CollectionAsync(account, "[Gmail]/All Mail", CollectionRole.All));
    }

    private static int _uid;

    private static Task<StoredMessage> Deliver(MailFixture fixture, AccountId account, FolderId folder, IncomingMessage message) =>
        fixture.DeliverAsync(account, folder, message, uid: Interlocked.Increment(ref _uid));
}
