using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Rules;

/// <summary>
/// 模擬執行（不寫入、不送出命令，傳回符合的討論串數與前 50 個）與對資料夾重跑（每批 50 個討論串、進度、取消、
/// 動作經操作日誌、一封郵件在一個規則版本下的動作最多執行一次）。
/// </summary>
public sealed class RuleRunnerTests : IDisposable
{
    private readonly RuleFixture _rules = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _rules.Dispose();

    [Fact]
    public async Task Simulation_counts_the_matching_threads_in_list_order_and_writes_nothing()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        List<StoredMessage> alice = [];
        for (int index = 0; index < 3; index++)
        {
            alice.Add(await _rules.ArriveAsync(mailbox, RuleFixture.Mail("From Alice " + index), arrivals: false));
            await _rules.ArriveAsync(mailbox, RuleFixture.Mail("From Bob " + index, from: "bob@example.net", fromName: "Bob"), arrivals: false);
        }

        await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Alice in another folder"), arrivals: false, folder: mailbox.Projects);
        await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Alice draft"), arrivals: false, flags: ImapFlagSet.Draft);
        await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Mine", from: "me@example.com", to: "alice@example.com"), arrivals: false);
        int published = _rules.Storage.Published.Count;

        RuleSimulation simulation = await _rules.Engine.SimulateAsync(mailbox.Inbox, Definition(From("alice")), Token);

        Assert.Equal(3, simulation.ThreadCount);
        Assert.Equal(alice.Select(m => m.Thread).OrderByDescending(t => t.Value), simulation.FirstThreads);
        Assert.Equal(0, simulation.MessagesWithoutBody);
        Assert.False(simulation.RegexTimedOut);
        Assert.Equal(published, _rules.Storage.Published.Count);
        Assert.Equal(0, _rules.Scalar<long>("SELECT count(*) FROM operation_batch"));
        Assert.Equal(0, _rules.Scalar<long>("SELECT count(*) FROM rule_evaluation"));
    }

    [Fact]
    public async Task Simulation_lists_at_most_fifty_threads_across_pages_and_counts_bodies_not_downloaded()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        for (int index = 0; index < 205; index++)
        {
            StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Order " + index), arrivals: false);
            if (index % 2 == 0)
            {
                await _rules.WriteBodyAsync(stored.Id, "Your order shipped");
            }
        }

        RuleSimulation simulation = await _rules.Engine.SimulateAsync(mailbox.Inbox, Definition(new RuleCondition(RuleField.Body, RuleComparison.Contains, "shipped")), Token);

        Assert.Equal(103, simulation.ThreadCount);
        Assert.Equal(50, simulation.FirstThreads.Count);
        Assert.Equal(102, simulation.MessagesWithoutBody);
    }

    [Fact]
    public async Task Simulation_rejects_invalid_conditions_and_unknown_folders_but_not_unsaved_actions()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();

        await Assert.ThrowsAsync<RuleValidationException>(() => _rules.Engine.SimulateAsync(
            mailbox.Inbox, Definition(new RuleCondition(RuleField.Subject, RuleComparison.MatchesRegex, "(")), Token));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => _rules.Engine.SimulateAsync(new FolderId(9_999), Definition(From("alice")), Token));
        Assert.Equal(0, (await _rules.Engine.SimulateAsync(mailbox.Inbox, Definition(From("alice")) with { Actions = [] }, Token)).ThreadCount);
    }

    [Fact]
    public async Task Rerun_processes_fifty_threads_per_batch_with_progress_and_writes_the_actions_through_the_operation_log()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        await _rules.RuleAsync(mailbox, "Alice", [From("alice")], [new RuleAction(RuleActionKind.Archive)]);
        List<StoredMessage> messages = [];
        for (int index = 0; index < 60; index++)
        {
            messages.Add(await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Old " + index), arrivals: false));
        }

        var progress = new RecordingProgress();
        RuleRerunResult result = await _rules.Engine.RerunAsync(mailbox.Inbox, progress, Token);

        Assert.Equal(new RuleRerunResult(60, 60, 60), result);
        Assert.Equal([new RuleRerunProgress(0, 60), new RuleRerunProgress(50, 60), new RuleRerunProgress(60, 60)], progress.Reports);
        Assert.Equal([("Archive", 50L, "automatic", (string?)"Alice"), ("Archive", 10L, "automatic", "Alice")], _rules.Batches());
        Assert.All(messages, m => Assert.True(_rules.InCollection(m.Thread, mailbox.Archive)));
        Assert.All(messages, m => Assert.Equal(("evaluated", 0L, (long?)1), (_rules.Evaluation(m.Id)!.Value.State, _rules.Evaluation(m.Id)!.Value.AwaitingBody, _rules.Evaluation(m.Id)!.Value.Version)));

        // 同一個規則版本不再執行：資料夾已經沒有它們，其他資料夾重跑也略過已評估的郵件
        Assert.Equal(new RuleRerunResult(0, 0, 0), await _rules.Engine.RerunAsync(mailbox.Inbox, null, Token));
        Assert.Equal(new RuleRerunResult(60, 0, 0), await _rules.Engine.RerunAsync(mailbox.Archive, null, Token));
        Assert.Equal(2, _rules.Batches().Count);
    }

    [Fact]
    public async Task Cancelling_a_rerun_between_batches_keeps_the_committed_batch_and_runs_nothing_more()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        await _rules.RuleAsync(mailbox, "Read", [From("alice")], [new RuleAction(RuleActionKind.MarkRead)]);
        for (int index = 0; index < 120; index++)
        {
            await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Old " + index), arrivals: false);
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var progress = new RecordingProgress(report =>
        {
            if (report.ProcessedThreads == 50)
            {
                cancellation.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _rules.Engine.RerunAsync(mailbox.Inbox, progress, cancellation.Token));

        Assert.Equal([("MarkRead", 50L, "automatic", (string?)"Read")], _rules.Batches());
        Assert.Equal(50, _rules.Scalar<long>("SELECT count(*) FROM rule_evaluation WHERE state = 'evaluated'"));
        Assert.Equal(70, _rules.Scalar<long>("SELECT count(*) FROM message WHERE is_unread = 1"));
    }

    [Fact]
    public async Task Rerun_includes_mail_evaluated_under_an_older_version_and_leaves_pending_self_sent_and_draft_mail_alone()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        MailRule rule = await _rules.RuleAsync(mailbox, "Star", [new RuleCondition(RuleField.Subject, RuleComparison.Contains, "nothing")], [new RuleAction(RuleActionKind.Star)]);
        StoredMessage evaluated = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Earlier"));
        await _rules.Engine.ProcessPendingAsync(Token);
        Assert.False(_rules.Flags(evaluated.Id).Starred);
        await _rules.Rules.UpdateAsync(rule.Id, rule.Definition with { Conditions = [From("alice")] }, Token);
        await _rules.RuleAsync(mailbox, "Waits", [new RuleCondition(RuleField.Body, RuleComparison.Contains, "x")], [new RuleAction(RuleActionKind.MarkRead)]);
        StoredMessage pending = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Pending"));
        await _rules.Engine.ProcessPendingAsync(Token);
        StoredMessage mine = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Mine", from: "me@example.com", to: "alice@example.com"), arrivals: false);
        StoredMessage draft = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Draft"), arrivals: false, flags: ImapFlagSet.Draft);

        RuleRerunResult result = await _rules.Engine.RerunAsync(mailbox.Inbox, null, Token);

        Assert.Equal(1, result.EvaluatedMessages);
        Assert.True(_rules.Flags(evaluated.Id).Starred);
        Assert.Equal(("pending", 1L), (_rules.Evaluation(pending.Id)!.Value.State, _rules.Evaluation(pending.Id)!.Value.AwaitingBody));
        Assert.Null(_rules.Evaluation(mine.Id));
        Assert.Null(_rules.Evaluation(draft.Id));
    }

    [Fact]
    public async Task Rerun_in_the_trash_never_deletes_permanently()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        await _rules.RuleAsync(mailbox, "Trash", [From("alice")], [new RuleAction(RuleActionKind.MoveToTrash), new RuleAction(RuleActionKind.MarkRead)]);
        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Deleted"), arrivals: false, folder: mailbox.Trash);

        await _rules.Engine.RerunAsync(mailbox.Trash, null, Token);

        Assert.Equal([("MarkRead", 1L, "automatic", (string?)"Trash")], _rules.Batches());
        Assert.Equal(0, _rules.Scalar<long>("SELECT count(*) FROM operation WHERE kind = 'expunge'"));
        Assert.True(_rules.InCollection(stored.Thread, mailbox.Trash));
    }

    [Fact]
    public async Task Rerun_on_a_folder_uses_that_folder_as_the_source_of_moves()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        await _rules.RuleAsync(mailbox, "File", [From("alice")], [new RuleAction(RuleActionKind.MoveToFolder, mailbox.Work)]);
        StoredMessage stored = await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Filed"), arrivals: false, folder: mailbox.Projects);

        await _rules.Engine.RerunAsync(mailbox.Projects, null, Token);

        Assert.False(_rules.InCollection(stored.Thread, mailbox.Projects));
        Assert.True(_rules.InCollection(stored.Thread, mailbox.Work));
    }

    private static RuleCondition From(string value) => new(RuleField.From, RuleComparison.Contains, value);

    private static RuleDefinition Definition(RuleCondition condition) => new()
    {
        Name = "Simulated",
        Conditions = [condition],
        Actions = [new RuleAction(RuleActionKind.MarkRead)],
    };

    /// <summary>同步記錄每一次回報的進度（<see cref="Progress{T}"/> 會轉到同步內容，順序與時間不確定）。</summary>
    private sealed class RecordingProgress(Action<RuleRerunProgress>? onReport = null) : IProgress<RuleRerunProgress>
    {
        public List<RuleRerunProgress> Reports { get; } = [];

        public void Report(RuleRerunProgress value)
        {
            Reports.Add(value);
            onReport?.Invoke(value);
        }
    }
}
