using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Notifications;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Notifications;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Rules;

namespace MailDesk.Infrastructure.Tests.Notifications;

/// <summary>
/// 新郵件通知的資料來源：新到達的郵件由交易參與者回報（與規則同一個來源），事實在讀取的那一刻查出，
/// 郵件的變動引發重新判斷。
/// </summary>
public sealed class StorageNewMailWatchTests : IDisposable
{
    private readonly ForwardingParticipant _participant = new();
    private readonly RuleFixture _rules;
    private readonly StorageNewMailWatch _watch;
    private readonly List<IReadOnlyList<MessageId>> _arrivals = [];
    private int _changes;

    public StorageNewMailWatchTests()
    {
        _rules = new RuleFixture(null, _participant);
        _watch = new StorageNewMailWatch(_rules.Storage, () => _rules.Storage);
        _participant.Target = _watch;
        _watch.Arrived += (_, e) => _arrivals.Add(e.Messages);
        _watch.Changed += (_, _) => _changes++;
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _watch.Dispose();
        _rules.Dispose();
    }

    [Fact]
    public async Task A_new_message_in_the_inbox_is_reported_with_everything_a_notification_needs()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();

        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Hello"));

        Assert.Equal([stored.Id], Assert.Single(_arrivals));

        NewMailFacts facts = Assert.Single(await ReadAsync(stored.Id));
        Assert.Equal(stored.Id, facts.Message);
        Assert.Equal(stored.Thread, facts.Thread);
        Assert.Equal(mailbox.Account, facts.Account);
        Assert.Equal("Me", facts.AccountName);
        Assert.Equal(mailbox.Inbox, facts.Inbox);
        Assert.False(facts.InboxIsLabel);
        Assert.Equal("Alice", facts.Sender.DisplayName);
        Assert.Equal("alice@example.com", facts.Sender.Address);
        Assert.Equal("Hello", facts.Subject);
        Assert.True(facts.IsUnread);
        Assert.True(facts.IsInInbox);
        Assert.False(facts.IsFromOwnIdentity);
        Assert.True(facts.SupportsArchive);
        Assert.False(facts.IsLocalArchive);
    }

    [Fact]
    public async Task Backfill_and_messages_in_other_folders_are_not_reported_as_new_arrivals()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();

        await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Old"), arrivals: false);

        Assert.Empty(_arrivals);

        // 其他資料夾的新郵件仍然是新到達，但它的事實說它不在收件匣
        StoredMessage filed = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Filed"), folder: mailbox.Projects);
        Assert.Equal([filed.Id], Assert.Single(_arrivals));
        Assert.False(Assert.Single(await ReadAsync(filed.Id)).IsInInbox);
    }

    [Fact]
    public async Task A_label_using_account_reports_its_inbox_label()
    {
        TestMailbox mailbox = await _rules.MailboxAsync(usesLabels: true);

        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Hello"));

        NewMailFacts facts = Assert.Single(await ReadAsync(stored.Id));
        Assert.Equal(mailbox.Inbox, facts.Inbox);
        Assert.True(facts.InboxIsLabel);
        Assert.True(facts.IsInInbox);
    }

    [Theory]
    [InlineData("me@example.com")]
    [InlineData("alias@example.org")]
    public async Task A_message_from_the_account_itself_or_one_of_its_identities_is_marked_as_such(string from)
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        await _rules.WriteAsync(t => t.Connection.Execute(
            "INSERT INTO identity (account_id, address, sort_order, created_at) VALUES (@account, 'alias@example.org', 1, 0)",
            new { account = mailbox.Account.Value },
            t.Transaction));

        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Hello", from: from));

        Assert.True(Assert.Single(await ReadAsync(stored.Id)).IsFromOwnIdentity);
    }

    [Fact]
    public async Task A_message_that_is_already_read_when_the_facts_are_wanted_says_so()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();

        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Hello"), flags: ImapFlagSet.Seen);

        Assert.False(Assert.Single(await ReadAsync(stored.Id)).IsUnread);
    }

    [Fact]
    public async Task An_account_without_anywhere_to_archive_to_offers_no_archive_action()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        await _rules.WriteAsync(t => t.Connection.Execute(
            "UPDATE folder SET role = 'general' WHERE id = @id",
            new { id = mailbox.Archive.Value },
            t.Transaction));

        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Hello"));

        Assert.False(Assert.Single(await ReadAsync(stored.Id)).SupportsArchive);
    }

    [Fact]
    public async Task Importing_into_the_local_archive_writes_new_arrivals_that_have_no_facts_to_notify_about()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Imported"));
        await _rules.WriteAsync(t => _rules.Store.EnsureLocalArchive(t, "Archive", "Imported"));

        // 本機封存沒有收件匣，所以它的郵件不會出現在通知的事實中
        await _rules.WriteAsync(t => t.Connection.Execute(
            "UPDATE message SET account_id = (SELECT id FROM account WHERE kind = 'local_archive') WHERE id = @id",
            new { id = stored.Id.Value },
            t.Transaction));

        Assert.Empty(await ReadAsync(stored.Id));
    }

    [Fact]
    public async Task A_message_that_no_longer_exists_is_left_out_and_the_others_keep_their_order()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        StoredMessage first = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("First"));
        StoredMessage second = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Second"));

        IReadOnlyList<NewMailFacts> facts = await _watch.ReadAsync(
            [second.Id, new MessageId(first.Id.Value + 100_000), first.Id],
            Token);

        Assert.Equal([second.Id, first.Id], facts.Select(one => one.Message));
    }

    [Fact]
    public async Task Reading_nothing_does_not_touch_the_database()
    {
        Assert.Empty(await _watch.ReadAsync([], Token));
    }

    [Fact]
    public async Task Every_commit_that_changes_a_message_asks_for_the_shown_notifications_to_be_checked_again()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();

        await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Hello"));

        Assert.True(_changes > 0);
    }

    [Fact]
    public async Task An_action_a_notification_asks_for_is_written_as_a_batch_the_user_can_undo()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Hello"));

        OperationOutcome outcome = await _rules.Operations.PerformAsync(
            new MailAction(MailActionKind.MarkRead),
            new MailboxView(MailboxViewKind.UnifiedInbox),
            [stored.Thread],
            OperationSource.Notification,
            Token);

        Assert.True(outcome.CanUndo);

        // 通知的動作就是使用者的命令，所以批次的來源欄位寫成使用者，活動明細因此把它當成使用者的操作
        Assert.Equal([("MarkRead", 1L, "user", (string?)null)], _rules.Batches());
    }

    private async Task<IReadOnlyList<NewMailFacts>> ReadAsync(MessageId message) =>
        await _watch.ReadAsync([message], Token);

    /// <summary>
    /// 把提交前的呼叫轉給之後才建立的參與者：被測的來源需要儲存，而儲存在建立時就要知道它的參與者。
    /// </summary>
    private sealed class ForwardingParticipant : ITransactionParticipant
    {
        public StorageNewMailWatch? Target { get; set; }

        public void BeforeCommit(IWriteTransaction transaction) => Target?.BeforeCommit(transaction);
    }
}
