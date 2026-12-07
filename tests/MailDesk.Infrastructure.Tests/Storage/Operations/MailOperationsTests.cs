using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using AccountFacts = MailDesk.Core.Operations.AccountFacts;

namespace MailDesk.Infrastructure.Tests.Storage.Operations;

/// <summary>
/// 郵件操作的入口：以假的策略檢查事實的讀取（待定副本、有效標籤、帳號的事實）、計畫的寫入、
/// 結果中可以復原的條件，以及開始之前取消時什麼都不寫。
/// </summary>
public sealed class MailOperationsTests : IDisposable
{
    private static readonly MailAction Archive = new(MailActionKind.Archive);
    private static readonly MailboxView Inbox = new(MailboxViewKind.UnifiedInbox);

    private readonly MailFixture _fixture = new();
    private readonly FakePlanner _planner = new();
    private readonly MailOperations _operations;

    public MailOperationsTests() => _operations = new MailOperations(_fixture.Storage, _fixture.Operations, _planner);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task The_planner_sees_the_pending_copies_the_effective_labels_and_the_account_facts()
    {
        (AccountId account, FolderId all, FolderId trash, FolderId work) = await GmailAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, all, Gmail("<a@test>"), uid: 5, flags: PlacementFlagSet.Seen);
        await _fixture.WriteAsync(t => _fixture.Store.SetLabels(t, message.Id, [work]));
        long move = await _fixture.AppendAsync(OperationTesting.Move(account, all, trash, message.Id, 1, 5, previousLabels: [work]));

        await _operations.PerformAsync(Archive, Inbox, [message.Thread], OperationSource.User, Token);

        ThreadFacts thread = Assert.Single(_planner.Threads);
        Assert.Equal(account, thread.Account);
        MessageFacts facts = Assert.Single(thread.Messages);
        Assert.False(facts.IsDraft);
        CopyFacts copy = Assert.Single(facts.Copies);
        Assert.Equal(new PendingCopy(move), copy.Copy);
        Assert.Equal(trash, copy.Folder);
        Assert.True(copy.Seen);
        Assert.False(copy.Flagged);
        Assert.Equal([work], facts.Labels);

        AccountFacts stated = _planner.Accounts[account];
        Assert.True(stated.UsesLabels);
        Assert.True(stated.CanOperate);
        Assert.Equal(FolderRole.Archive, stated.Find(all)!.Role);
        Assert.False(stated.Find(all)!.IsLabel);
        Assert.True(stated.Find(work)!.IsLabel);
        Assert.Null(stated.Find(_fixture.Views(account).Starred));
    }

    [Fact]
    public async Task A_disabled_account_cannot_operate()
    {
        (AccountId account, FolderId inbox) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        await _fixture.WriteAsync(t => t.Connection.Execute("UPDATE account SET enabled = 0 WHERE id = @id", new { id = account.Value }, t.Transaction));

        await _operations.PerformAsync(Archive, Inbox, [message.Thread], OperationSource.User, Token);

        Assert.False(_planner.Accounts[account].CanOperate);
    }

    [Fact]
    public async Task A_plan_with_a_planned_copy_is_written_as_a_dependency_on_the_operation_it_names()
    {
        (AccountId account, FolderId all, FolderId trash, FolderId work) = await GmailAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, trash, Gmail("<a@test>"), uid: 5);
        _planner.Result = threads =>
        {
            ThreadId thread = threads[0].Id;
            return new OperationPlan(
                [
                    OperationTesting.Move(account, trash, all, message.Id, 1, 5),
                    new PlannedOperation(
                        account,
                        all,
                        new SetLabelIntent(work, true),
                        [new OperationTarget(message.Id, new PlannedCopy(0)) { Previous = false }]),
                ],
                [thread],
                [],
                []);
        };

        OperationOutcome outcome = await _operations.PerformAsync(Archive, Inbox, [message.Thread], OperationSource.User, Token);

        Assert.NotNull(outcome.Batch);
        Assert.True(outcome.CanUndo);
        List<(long Id, long? DependsOn, long? Epoch)> written = _fixture.Query<(long, long?, long?)>(
            "SELECT id, depends_on, uid_validity FROM operation ORDER BY id");
        Assert.Equal(2, written.Count);
        Assert.Null(written[0].DependsOn);
        Assert.Equal(written[0].Id, written[1].DependsOn);
        Assert.Null(written[1].Epoch);
        Assert.Equal([all.Value, work.Value], _fixture.Collections(message.Thread).Order());
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task A_plan_with_no_operation_writes_no_batch()
    {
        (AccountId account, FolderId inbox) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        _planner.Result = threads => new OperationPlan([], [], [threads[0].Id], []);

        OperationOutcome outcome = await _operations.PerformAsync(Archive, Inbox, [message.Thread], OperationSource.User, Token);

        Assert.Null(outcome.Batch);
        Assert.False(outcome.CanUndo);
        Assert.Equal([message.Thread], outcome.Unchanged);
        Assert.Empty(_fixture.Query<long>("SELECT id FROM operation_batch"));
    }

    [Theory]
    [InlineData(OperationSource.User, false, true)]
    [InlineData(OperationSource.Notification, false, true)]
    [InlineData(OperationSource.Automatic, false, false)]
    [InlineData(OperationSource.Undo, false, false)]
    [InlineData(OperationSource.User, true, false)]
    public async Task A_batch_can_be_undone_only_when_the_user_asked_for_it_and_nothing_is_deleted_for_good(
        OperationSource source, bool permanent, bool expected)
    {
        (AccountId account, FolderId inbox) = await ImapAsync();
        FolderId trash = await _fixture.CollectionAsync(account, "Trash", CollectionRole.Trash);
        StoredMessage message = await _fixture.DeliverAsync(account, permanent ? trash : inbox, TestMail.Message("<a@test>"), uid: 5);
        _planner.Result = threads =>
        {
            PlannedOperation operation = permanent
                ? OperationTesting.Expunge(account, trash, message.Id, 1, 5)
                : OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, true, false);
            return new OperationPlan([operation], [threads[0].Id], [], []);
        };

        OperationOutcome outcome = await _operations.PerformAsync(Archive, Inbox, [message.Thread], source, Token);

        Assert.Equal(expected, outcome.CanUndo);
        Assert.NotNull(outcome.Batch);
    }

    [Fact]
    public async Task A_removal_from_the_inbox_is_described_as_the_archive_it_resolves_to()
    {
        (AccountId account, FolderId inbox) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        _planner.Result = threads => new OperationPlan(
            [OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, true, false)],
            [threads[0].Id],
            [],
            []);

        OperationOutcome outcome = await _operations.PerformAsync(
            new MailAction(MailActionKind.RemoveFromView), Inbox, [message.Thread], OperationSource.User, Token);

        Assert.Equal(MailActionKind.Archive, outcome.Action);
        Assert.Equal(["Archive"], _fixture.Query<string>("SELECT action FROM operation_batch"));
    }

    [Fact]
    public async Task An_outcome_without_operations_resolves_to_no_action()
    {
        (AccountId account, FolderId inbox) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);

        OperationOutcome outcome = await _operations.PerformAsync(
            new MailAction(MailActionKind.RemoveFromView), Inbox, [message.Thread], OperationSource.User, Token);

        Assert.Null(outcome.Action);
    }

    [Fact]
    public async Task Threads_that_no_longer_exist_are_left_out_of_the_facts()
    {
        (AccountId account, FolderId inbox) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);

        OperationOutcome outcome = await _operations.PerformAsync(
            Archive, Inbox, [new ThreadId(message.Thread.Value + 1000), message.Thread], OperationSource.User, Token);

        Assert.Equal([message.Thread], _planner.Threads.Select(t => t.Id));
        Assert.Empty(outcome.Skipped);
    }

    [Fact]
    public async Task Nothing_is_written_when_the_request_is_cancelled_before_it_starts()
    {
        (AccountId account, FolderId inbox) = await ImapAsync();
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@test>"), uid: 5);
        _planner.Result = threads => new OperationPlan(
            [OperationTesting.SetFlag(account, inbox, message.Id, 1, 5, MailFlagKind.Seen, true, false)],
            [threads[0].Id],
            [],
            []);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await _operations.PerformAsync(Archive, Inbox, [message.Thread], OperationSource.User, cancelled.Token));

        Assert.Empty(_planner.Threads);
        Assert.Empty(_fixture.Query<long>("SELECT id FROM operation"));
        Assert.Empty(_fixture.Query<long>("SELECT id FROM operation_batch"));
    }

    private static IncomingMessage Gmail(string messageId) =>
        TestMail.Message(messageId, providerMessageId: "1", providerThreadId: "1");

    private async Task<(AccountId Account, FolderId Inbox)> ImapAsync()
    {
        AccountId account = await _fixture.AddAccountAsync();
        return (account, await _fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox));
    }

    private async Task<(AccountId Account, FolderId All, FolderId Trash, FolderId Work)> GmailAsync()
    {
        AccountId account = await _fixture.AddAccountAsync("gmail@example.com", usesLabels: true);
        return (
            account,
            await _fixture.CollectionAsync(account, "[Gmail]/All Mail", CollectionRole.All),
            await _fixture.CollectionAsync(account, "[Gmail]/Trash", CollectionRole.Trash),
            await _fixture.CollectionAsync(account, "Work", CollectionRole.General, CollectionKind.Label));
    }

    /// <summary>記下看到的事實，並傳回測試指定的計畫；預設是沒有需要變更。</summary>
    private sealed class FakePlanner : IMailActionPlanner
    {
        public IReadOnlyList<ThreadFacts> Threads { get; private set; } = [];

        public IReadOnlyDictionary<AccountId, AccountFacts> Accounts { get; private set; } = new Dictionary<AccountId, AccountFacts>();

        public Func<IReadOnlyList<ThreadFacts>, OperationPlan>? Result { get; set; }

        public OperationPlan Plan(MailAction action, MailboxView view, IReadOnlyList<ThreadFacts> threads, IReadOnlyDictionary<AccountId, AccountFacts> accounts)
        {
            Threads = threads;
            Accounts = accounts;
            return Result?.Invoke(threads) ?? new OperationPlan([], [], [.. threads.Select(t => t.Id)], []);
        }
    }
}
