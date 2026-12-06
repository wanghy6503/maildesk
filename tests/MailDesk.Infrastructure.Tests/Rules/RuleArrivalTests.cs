using Dapper;
using MailDesk.Core.Rules;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Rules;

/// <summary>
/// 哪些郵件記為待評估：只有同步的新郵件步驟在初次同步已完成的資料夾寫入、在收件匣、不是草稿、寄件者不是帳號本身，
/// 而且帳號有啟用的規則的新郵件；回補（含初次的大量歷史同步）、其他資料夾、草稿、自己寄出的與已存在的郵件都不記。
/// </summary>
public sealed class RuleArrivalTests : IDisposable
{
    private readonly RuleFixture _rules = new();

    public void Dispose() => _rules.Dispose();

    [Fact]
    public async Task A_new_message_in_the_inbox_is_recorded_once_as_pending_with_its_arrival_time()
    {
        TestMailbox mailbox = await MailboxWithRuleAsync();

        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Hello"));

        Assert.Equal(("pending", 0L, (long?)null, (string?)null), _rules.Evaluation(stored.Id));
        Assert.Equal(RuleFixture.Start.ToUnixTimeMilliseconds(), _rules.Scalar<long>("SELECT arrived_at FROM rule_evaluation"));
    }

    [Fact]
    public async Task Backfill_and_the_initial_history_sync_are_not_recorded()
    {
        TestMailbox mailbox = await MailboxWithRuleAsync();

        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Old mail"), arrivals: false);

        Assert.Null(_rules.Evaluation(stored.Id));
    }

    [Fact]
    public async Task A_new_message_in_another_folder_is_not_recorded()
    {
        TestMailbox mailbox = await MailboxWithRuleAsync();

        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Filed by the server"), folder: mailbox.Projects);

        Assert.Null(_rules.Evaluation(stored.Id));
    }

    [Fact]
    public async Task A_draft_is_not_recorded()
    {
        TestMailbox mailbox = await MailboxWithRuleAsync();

        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Draft"), flags: ImapFlagSet.Draft);

        Assert.Null(_rules.Evaluation(stored.Id));
    }

    [Theory]
    [InlineData("me@example.com")]
    [InlineData("ME@Example.COM")]
    [InlineData("alias@example.org")]
    public async Task Mail_sent_by_the_account_itself_or_one_of_its_identities_is_not_recorded(string from)
    {
        TestMailbox mailbox = await MailboxWithRuleAsync();
        await _rules.WriteAsync(t => t.Connection.Execute(
            "INSERT INTO identity (account_id, address, sort_order, created_at) VALUES (@account, 'alias@example.org', 1, 0)",
            new { account = mailbox.Account.Value },
            t.Transaction));

        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Note to self", from: from, to: "someone@example.net"));

        Assert.Null(_rules.Evaluation(stored.Id));
    }

    [Fact]
    public async Task An_account_without_enabled_rules_records_nothing()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        await _rules.Rules.CreateAsync(
            mailbox.Account,
            new RuleDefinition { Name = "Off", Enabled = false, Conditions = [Contains("x")], Actions = [new RuleAction(RuleActionKind.MarkRead)] },
            TestContext.Current.CancellationToken);

        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Hello"));

        Assert.Null(_rules.Evaluation(stored.Id));
    }

    [Fact]
    public async Task The_same_message_written_again_by_the_new_messages_step_is_not_recorded_again()
    {
        TestMailbox mailbox = await MailboxWithRuleAsync();
        var mime = RuleFixture.Mail("Hello");
        StoredMessage first = await _rules.ArriveAsync(mailbox, mime, arrivals: false);

        // 例如其他用戶端把封存的郵件搬回收件匣，或繫結自己的搬移：識別鍵相同的郵件已存在，不是新到達的
        StoredMessage again = await _rules.ArriveAgainAsync(mailbox, mime, uid: 900);

        Assert.Equal(first.Id, again.Id);
        Assert.False(again.Created);
        Assert.Null(_rules.Evaluation(first.Id));
    }

    [Fact]
    public async Task A_label_account_records_new_mail_that_carries_the_inbox_label_only()
    {
        TestMailbox mailbox = await MailboxWithRuleAsync(usesLabels: true);

        StoredMessage inInbox = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("In the inbox"));
        StoredMessage archived = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Skipped the inbox"), labels: ["Projects"]);

        Assert.Equal("pending", _rules.Evaluation(inInbox.Id)?.State);
        Assert.Null(_rules.Evaluation(archived.Id));
    }

    private static RuleCondition Contains(string value) => new(RuleField.Subject, RuleComparison.Contains, value);

    private async Task<TestMailbox> MailboxWithRuleAsync(bool usesLabels = false)
    {
        TestMailbox mailbox = await _rules.MailboxAsync(usesLabels);
        await _rules.RuleAsync(mailbox, "Any", [Contains("zzz")], [new RuleAction(RuleActionKind.MarkRead)]);
        return mailbox;
    }
}
