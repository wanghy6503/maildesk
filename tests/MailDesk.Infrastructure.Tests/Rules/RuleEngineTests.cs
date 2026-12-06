using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Rules;
using MailDesk.Infrastructure.Rules;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;

namespace MailDesk.Infrastructure.Tests.Rules;

/// <summary>
/// 新到達郵件的評估：動作經操作日誌寫入（來源是規則、帶有規則的名稱）、評估紀錄與動作在同一個交易中、
/// 只執行一次、等待內文與 24 小時的期限、規則的順序與「不再處理後續」，以及失敗的規則被停用而其他規則照常。
/// </summary>
public sealed class RuleEngineTests : IDisposable
{
    private readonly FailingParticipant _failing = new();
    private readonly RuleFixture _rules;

    public RuleEngineTests() => _rules = new RuleFixture(participants: _failing);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _rules.Dispose();

    [Fact]
    public async Task A_matching_new_message_is_archived_through_the_operation_log_as_a_rule_batch_in_the_same_transaction_as_its_evaluation()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        MailRule rule = await _rules.RuleAsync(mailbox, "Newsletters", [From("news@")], [new RuleAction(RuleActionKind.Archive)]);
        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Weekly", from: "news@example.org"));
        int published = _rules.Storage.Published.Count;

        Assert.Equal(1, await _rules.Engine.ProcessPendingAsync(Token));

        Assert.Equal(("evaluated", 0L, (long?)_rules.Version(mailbox.Account), $"[{rule.Id.Value}]"), _rules.Evaluation(stored.Id));
        Assert.Equal([("Archive", 1L, "automatic", (string?)"Newsletters")], _rules.Batches());
        Assert.False(_rules.InCollection(stored.Thread, mailbox.Inbox));
        Assert.True(_rules.InCollection(stored.Thread, mailbox.Archive));

        // 一個提交：評估紀錄、操作與投影一起發布，來源是本機操作（同步執行者因此立即送出）
        Assert.Equal(published + 1, _rules.Storage.Published.Count);
        Assert.Equal(ChangeOrigin.LocalAction, _rules.Storage.Published[^1].Origin);
        LoggedBatch batch = Assert.Single(await new StorageOperationReader(_rules.Storage).GetOpenBatchesAsync(mailbox.Account, Token));
        Assert.Equal(OperationSource.Rule, batch.Source);
        Assert.Equal("Newsletters", batch.RuleName);
    }

    [Fact]
    public async Task A_message_that_matches_no_rule_is_evaluated_without_any_operation()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        await _rules.RuleAsync(mailbox, "Newsletters", [From("news@")], [new RuleAction(RuleActionKind.Archive)]);
        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Hi"));

        await _rules.Engine.ProcessPendingAsync(Token);

        Assert.Equal(("evaluated", 0L, (long?)1, "[]"), _rules.Evaluation(stored.Id));
        Assert.Empty(_rules.Batches());
        Assert.True(_rules.InCollection(stored.Thread, mailbox.Inbox));
    }

    [Fact]
    public async Task Evaluating_again_after_a_restart_or_a_repeated_delivery_does_not_repeat_the_actions()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        await _rules.RuleAsync(mailbox, "Star", [From("alice")], [new RuleAction(RuleActionKind.Star), new RuleAction(RuleActionKind.MoveToFolder, mailbox.Projects)]);
        var mime = RuleFixture.Mail("Hello");
        StoredMessage stored = await _rules.ArriveAsync(mailbox, mime);
        await _rules.Engine.ProcessPendingAsync(Token);

        // 同步重送同一封郵件、執行者再處理一次、重新啟動後的另一個執行者
        await _rules.ArriveAgainAsync(mailbox, mime, uid: 777);
        Assert.Equal(0, await _rules.Engine.ProcessPendingAsync(Token));
        using (RuleEngine restarted = _rules.NewEngine())
        {
            Assert.Equal(0, await restarted.ProcessPendingAsync(Token));
        }

        Assert.Equal(2, _rules.Batches().Count);
        Assert.Equal("evaluated", _rules.Evaluation(stored.Id)?.State);
    }

    [Fact]
    public async Task When_the_evaluation_transaction_fails_neither_the_evaluation_nor_the_actions_are_written_and_a_retry_runs_them_once()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        await _rules.RuleAsync(mailbox, "Read", [From("alice")], [new RuleAction(RuleActionKind.MarkRead)]);
        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Hello"));
        _failing.FailNext = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => _rules.Engine.ProcessPendingAsync(Token));

        Assert.Equal("pending", _rules.Evaluation(stored.Id)?.State);
        Assert.Empty(_rules.Batches());
        Assert.Equal(0, _rules.Scalar<long>("SELECT count(*) FROM operation"));
        Assert.True(_rules.Flags(stored.Id).Unread);

        Assert.Equal(1, await _rules.Engine.ProcessPendingAsync(Token));
        Assert.Equal(0, await _rules.Engine.ProcessPendingAsync(Token));
        Assert.Single(_rules.Batches());
        Assert.False(_rules.Flags(stored.Id).Unread);
    }

    [Fact]
    public async Task A_rule_on_the_body_waits_for_the_body_and_evaluates_when_it_arrives()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        await _rules.RuleAsync(mailbox, "Invoices", [Body("invoice")], [new RuleAction(RuleActionKind.Star)]);
        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Your bill"));

        Assert.Equal(0, await _rules.Engine.ProcessPendingAsync(Token));
        Assert.Equal(("pending", 1L, (long?)null, (string?)null), _rules.Evaluation(stored.Id));
        Assert.Equal(0, await _rules.Engine.ProcessPendingAsync(Token));

        await _rules.WriteBodyAsync(stored.Id, "Please find the invoice attached.");
        Assert.Equal(1, await _rules.Engine.ProcessPendingAsync(Token));

        Assert.Equal("evaluated", _rules.Evaluation(stored.Id)?.State);
        Assert.True(_rules.Flags(stored.Id).Starred);
    }

    [Fact]
    public async Task Without_a_body_within_24_hours_body_conditions_are_evaluated_as_not_matching()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        await _rules.RuleAsync(mailbox, "Invoices", [Body("invoice")], [new RuleAction(RuleActionKind.Star)]);
        await _rules.RuleAsync(mailbox, "No invoice", [new RuleCondition(RuleField.Body, RuleComparison.DoesNotContain, "invoice")], [new RuleAction(RuleActionKind.Archive)]);
        await _rules.RuleAsync(mailbox, "From Alice", [From("alice")], [new RuleAction(RuleActionKind.MarkRead)]);
        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Your bill"));
        await _rules.Engine.ProcessPendingAsync(Token);

        _rules.Time.Advance(TimeSpan.FromHours(24) - TimeSpan.FromMinutes(1));
        Assert.Equal(0, await _rules.Engine.ProcessPendingAsync(Token));

        _rules.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await _rules.Engine.ProcessPendingAsync(Token));

        Assert.Equal("evaluated", _rules.Evaluation(stored.Id)?.State);
        Assert.Equal([("MarkRead", 1L, "automatic", (string?)"From Alice")], _rules.Batches());
        Assert.False(_rules.Flags(stored.Id).Starred);
    }

    [Fact]
    public async Task Body_conditions_compare_the_plain_text_of_an_html_body_not_its_markup()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        await _rules.RuleAsync(mailbox, "Markup", [Body("<b>")], [new RuleAction(RuleActionKind.MoveToTrash)]);
        await _rules.RuleAsync(mailbox, "Text", [Body("hello world")], [new RuleAction(RuleActionKind.Star)]);
        await _rules.RuleAsync(mailbox, "Style", [Body("color")], [new RuleAction(RuleActionKind.MoveToTrash)]);
        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Html", html: "<html><head><style>p { color: red }</style></head><body><p>Hello <b>World</b></p></body></html>"));
        await _rules.WriteBodyAsync(stored.Id, "<html><head><style>p { color: red }</style></head><body><p>Hello <b>World</b></p></body></html>");

        await _rules.Engine.ProcessPendingAsync(Token);

        Assert.Equal([("Star", 1L, "automatic", (string?)"Text")], _rules.Batches());
    }

    [Fact]
    public async Task Rules_run_in_order_later_rules_see_the_effect_of_earlier_ones_and_stop_processing_ends_the_evaluation()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        MailRule archive = await _rules.RuleAsync(mailbox, "Archive", [From("alice")], [new RuleAction(RuleActionKind.Archive)]);
        MailRule move = await _rules.RuleAsync(mailbox, "Move", [From("alice")], [new RuleAction(RuleActionKind.MoveToFolder, mailbox.Projects)]);
        MailRule read = await _rules.RuleAsync(mailbox, "Read", [From("alice")], [new RuleAction(RuleActionKind.MarkRead)], stop: true);
        await _rules.RuleAsync(mailbox, "Star", [From("alice")], [new RuleAction(RuleActionKind.Star)]);
        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Hello"));

        await _rules.Engine.ProcessPendingAsync(Token);

        // 封存之後郵件已不在收件匣，「搬移」的來源範圍是收件匣，所以沒有需要變更；「不再處理後續」擋下了星號
        Assert.Equal(
            [("Archive", 1L, "automatic", (string?)"Archive"), ("MarkRead", 1L, "automatic", "Read")],
            _rules.Batches());
        Assert.True(_rules.InCollection(stored.Thread, mailbox.Archive));
        Assert.False(_rules.InCollection(stored.Thread, mailbox.Projects));
        Assert.False(_rules.Flags(stored.Id).Starred);
        Assert.Equal($"[{archive.Id.Value},{move.Id.Value},{read.Id.Value}]", _rules.Evaluation(stored.Id)?.Matched);
    }

    [Fact]
    public async Task A_regex_that_times_out_disables_its_rule_with_the_reason_and_other_rules_still_run()
    {
        using var rules = new RuleFixture(TimeSpan.FromTicks(1));
        TestMailbox mailbox = await rules.MailboxAsync();
        MailRule slow = await rules.RuleAsync(mailbox, "Slow", [new RuleCondition(RuleField.Body, RuleComparison.MatchesRegex, "(a|aa)+b")], [new RuleAction(RuleActionKind.MoveToTrash)]);
        await rules.RuleAsync(mailbox, "Read", [From("alice")], [new RuleAction(RuleActionKind.MarkRead)]);
        var disabled = new List<RuleDisabledEventArgs>();
        var changed = new List<AccountId>();
        rules.Rules.RuleDisabled += (_, e) => disabled.Add(e);
        rules.Rules.Changed += (_, e) => changed.Add(e.Account);
        StoredMessage stored = await rules.ArriveAsync(mailbox, RuleFixture.Mail("Long"));
        await rules.WriteBodyAsync(stored.Id, new string('a', 2_000_000));
        long version = rules.Version(mailbox.Account);

        await rules.Engine.ProcessPendingAsync(Token);

        MailRule after = (await rules.Rules.GetRulesAsync(mailbox.Account, Token)).Rules[0];
        Assert.False(after.Enabled);
        Assert.Equal(RuleDisabledReason.RegexTimeout, after.DisabledReason);
        Assert.Equal(version + 1, rules.Version(mailbox.Account));
        RuleDisabledEventArgs args = Assert.Single(disabled);
        Assert.Equal((mailbox.Account, slow.Id, "Slow", RuleDisabledReason.RegexTimeout), (args.Account, args.Rule, args.Name, args.Reason));
        Assert.Equal([mailbox.Account], changed);
        Assert.Equal([("MarkRead", 1L, "automatic", (string?)"Read")], rules.Batches());
    }

    [Fact]
    public async Task A_missing_destination_disables_its_rule_and_does_not_stop_the_rules_after_it()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        MailRule move = await _rules.RuleAsync(mailbox, "Move", [From("alice")], [new RuleAction(RuleActionKind.MarkRead), new RuleAction(RuleActionKind.MoveToFolder, mailbox.Work)], stop: true);
        await _rules.RuleAsync(mailbox, "Star", [From("alice")], [new RuleAction(RuleActionKind.Star)]);
        await _rules.WriteAsync(t =>
        {
            _rules.Store.DeleteCollection(t, mailbox.Work);
            return true;
        });
        var disabled = new List<RuleDisabledEventArgs>();
        _rules.Rules.RuleDisabled += (_, e) => disabled.Add(e);
        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Hello"));

        await _rules.Engine.ProcessPendingAsync(Token);

        Assert.Equal(RuleDisabledReason.DestinationMissing, (await _rules.Rules.GetRulesAsync(mailbox.Account, Token)).Rules[0].DisabledReason);
        Assert.Equal(move.Id, Assert.Single(disabled).Rule);

        // 停用的規則一個動作也不執行（不只執行到目的地之前），「不再處理後續」也不擋下後面的規則
        Assert.Equal([("Star", 1L, "automatic", (string?)"Star")], _rules.Batches());
        Assert.True(_rules.Flags(stored.Id).Unread);
    }

    [Fact]
    public async Task A_label_account_archives_by_removing_the_inbox_label_and_adds_labels()
    {
        TestMailbox mailbox = await _rules.MailboxAsync(usesLabels: true);
        await _rules.RuleAsync(mailbox, "Projects", [From("alice")], [new RuleAction(RuleActionKind.AddLabel, mailbox.Projects), new RuleAction(RuleActionKind.Archive)]);
        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Hello"));

        await _rules.Engine.ProcessPendingAsync(Token);

        Assert.Equal(["AddLabel", "Archive"], _rules.Batches().Select(b => b.Action));
        Assert.True(_rules.InCollection(stored.Thread, mailbox.Projects));
        Assert.False(_rules.InCollection(stored.Thread, mailbox.Inbox));
    }

    [Fact]
    public async Task Rule_batches_are_not_undoable_and_name_their_rule_in_the_activity_details()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        await _rules.RuleAsync(mailbox, "Trash", [From("alice")], [new RuleAction(RuleActionKind.MoveToTrash)]);
        await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Hello"));
        await _rules.Engine.ProcessPendingAsync(Token);
        var activity = new OperationActivity(
            _rules.Storage,
            new StorageOperationReader(_rules.Storage),
            _rules.Log,
            _rules.Storage,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<OperationActivity>.Instance);

        ActivityBatch row = Assert.Single(await activity.GetBatchesAsync(Token));

        Assert.Equal(("Delete", 1, "Trash"), (row.Action, row.ThreadCount, row.RuleName));
        activity.Dispose();
    }

    [Fact]
    public async Task Messages_of_several_threads_are_evaluated_in_one_batch_per_rule_action()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        await _rules.RuleAsync(mailbox, "Read", [From("alice")], [new RuleAction(RuleActionKind.MarkRead)]);
        for (int index = 0; index < 3; index++)
        {
            await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Hello " + index));
        }

        Assert.Equal(3, await _rules.Engine.ProcessPendingAsync(Token));

        Assert.Equal([("MarkRead", 3L, "automatic", (string?)"Read")], _rules.Batches());
    }

    [Fact]
    public async Task Exactly_the_batches_written_by_a_rule_name_their_rule_and_read_back_as_rule_batches()
    {
        await _rules.MailboxAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => _rules.WriteAsync(t => _rules.Log.CreateBatch(t, "Archive", 1, OperationSource.Rule)));
        await Assert.ThrowsAsync<ArgumentException>(() => _rules.WriteAsync(t => _rules.Log.CreateBatch(t, "Archive", 1, OperationSource.User, "Rule")));
        long batch = await _rules.WriteAsync(t => _rules.Log.CreateBatch(t, "Archive", 1, OperationSource.Rule, "Newsletters"));
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => _rules.WriteAsync(t => t.Connection.Execute(
            "INSERT INTO operation_batch (action, thread_count, source, created_at, rule_name) VALUES ('Archive', 1, 'user', 0, 'Rule')",
            transaction: t.Transaction)));

        LoggedBatch? read = await new StorageOperationReader(_rules.Storage).GetBatchAsync(batch, Token);
        Assert.Equal((OperationSource.Rule, "Newsletters"), (read!.Source, read.RuleName));
    }

    private static RuleCondition From(string value) => new(RuleField.From, RuleComparison.Contains, value);

    private static RuleCondition Body(string value) => new(RuleField.Body, RuleComparison.Contains, value);
}
