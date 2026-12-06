using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Folders;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Operations;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Folders;

/// <summary>
/// 資料夾與標籤管理在本機的部分：可用性的事實、名稱規則、前置條件、指定用途、清空與全部標為已讀，
/// 以及送到執行者的命令失敗時給使用者的原因。伺服器上的建立、更名與刪除由對 Dovecot 的整合測試涵蓋。
/// </summary>
public sealed class FolderManagementTests : IDisposable
{
    private readonly MailFixture _fixture = new();
    private readonly FakeSync _sync = new();
    private readonly FakeRunner _runner = new();
    private readonly FolderManagement _folders;

    public FolderManagementTests() =>
        _folders = new FolderManagement(
            _fixture.Storage,
            _fixture.Storage,
            _fixture.Store,
            new MailOperations(_fixture.Storage, _fixture.Operations, new MailActionPlanner()),
            _fixture.Operations,
            _sync,
            _runner,
            NullLogger<FolderManagement>.Instance);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task The_facts_of_a_collection_come_from_its_role_children_open_operations_checkpoint_and_messages()
    {
        AccountId account = await _fixture.AddAccountAsync();
        FolderId inbox = await _fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        FolderId work = await _fixture.CollectionAsync(account, "Work");
        await _fixture.CollectionAsync(account, "Work/2024");
        FolderId trash = await _fixture.CollectionAsync(account, "Trash", CollectionRole.Trash);
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@example.com>"), uid: 3);
        await _fixture.WriteAsync(t => SyncCheckpointStore.Write(t, trash, new SyncCheckpoint(1, 10, 1, null, null)));
        await _fixture.AppendAsync(OperationTesting.Move(account, inbox, trash, message.Id, 1, 3));
        _sync.Connected = true;

        FolderCommandFacts workFacts = (await _folders.GetFactsAsync(FolderTarget.ForCollection(account, work), Token))!;
        FolderCommandFacts trashFacts = (await _folders.GetFactsAsync(FolderTarget.ForCollection(account, trash), Token))!;

        Assert.Equal(FolderTargetKind.Collection, workFacts.Target);
        Assert.True(workFacts.CanOperate);
        Assert.True(workFacts.IsConnected);
        Assert.True(workFacts.HasChildren);
        Assert.False(workFacts.UsedByOpenOperation);
        Assert.False(workFacts.HasCheckpoint);
        Assert.Equal(FolderRole.General, workFacts.Role);
        Assert.Equal(FolderRole.Trash, trashFacts.Role);
        Assert.False(trashFacts.HasChildren);
        Assert.True(trashFacts.UsedByOpenOperation);
        Assert.True(trashFacts.HasCheckpoint);

        // 搬移的待定副本不是集合中已確認的郵件
        Assert.False(trashFacts.HasMessages);
    }

    [Fact]
    public async Task An_account_that_is_not_syncing_or_synced_is_not_connected()
    {
        AccountId account = await _fixture.AddAccountAsync();
        _sync.State = AccountSyncState.Offline;

        FolderCommandFacts facts = (await _folders.GetFactsAsync(FolderTarget.ForAccount(account), Token))!;

        Assert.Equal(FolderTargetKind.Account, facts.Target);
        Assert.True(facts.CanOperate);
        Assert.False(facts.IsConnected);
    }

    [Fact]
    public async Task The_facts_of_a_collection_that_no_longer_exists_are_null() =>
        Assert.Null(await _folders.GetFactsAsync(FolderTarget.ForCollection(new AccountId(1), new FolderId(999)), Token));

    /// <summary>最上層的鄰居是深度最淺的項目，個人命名空間的前綴不會讓最上層看起來像第二層。</summary>
    [Fact]
    public async Task The_naming_rules_list_the_siblings_at_the_requested_level()
    {
        AccountId account = await _fixture.AddAccountAsync();
        FolderId work = await _fixture.CollectionAsync(account, "INBOX/Work");
        await _fixture.CollectionAsync(account, "INBOX/Home");
        await _fixture.CollectionAsync(account, "INBOX/Work/2024");

        FolderNamingRules top = (await _folders.GetNamingRulesAsync(account, null, Token))!;
        FolderNamingRules below = (await _folders.GetNamingRulesAsync(account, work, Token))!;

        Assert.Equal('/', top.Separator);
        Assert.Null(top.ParentPath);
        Assert.Equal(["Home", "Work"], top.Siblings.Order());
        Assert.Equal("INBOX/Work", below.ParentPath);
        Assert.Equal(["2024"], below.Siblings);
    }

    [Fact]
    public async Task Creating_on_an_account_that_is_not_connected_sends_nothing_and_says_so()
    {
        AccountId account = await _fixture.AddAccountAsync();
        _sync.State = AccountSyncState.NeedsReauthorization;

        FolderCommandResult result = await _folders.CreateAsync(account, null, "Projects", Token);

        Assert.Equal(FolderCommandFailure.NotConnected, result.Failure);
        Assert.Equal(0, _runner.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("work")]
    public async Task Creating_with_a_name_that_breaks_the_rules_is_a_caller_error(string name)
    {
        AccountId account = await _fixture.AddAccountAsync();
        await _fixture.CollectionAsync(account, "Work");
        _sync.Connected = true;

        await Assert.ThrowsAsync<ArgumentException>(async () => await _folders.CreateAsync(account, null, name, Token));
        Assert.Equal(0, _runner.Calls);
    }

    [Theory]
    [InlineData(CollectionRole.Inbox)]
    [InlineData(CollectionRole.Sent)]
    public async Task The_inbox_and_collections_with_a_role_cannot_be_renamed(CollectionRole role)
    {
        AccountId account = await _fixture.AddAccountAsync();
        FolderId folder = await _fixture.CollectionAsync(account, role.ToString(), role);
        _sync.Connected = true;

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await _folders.RenameAsync(folder, "Other", Token));
    }

    /// <summary>介面在開啟確認之前查過一次；服務在送出之前再查一次，期間被操作使用的資料夾不會被刪除。</summary>
    [Fact]
    public async Task A_folder_an_open_operation_still_needs_is_not_deleted()
    {
        AccountId account = await _fixture.AddAccountAsync();
        FolderId inbox = await _fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        FolderId work = await _fixture.CollectionAsync(account, "Work");
        StoredMessage message = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@example.com>"), uid: 3);
        await _fixture.AppendAsync(OperationTesting.Move(account, inbox, work, message.Id, 1, 3));
        _sync.Connected = true;

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await _folders.DeleteAsync(work, Token));
        Assert.Equal(0, _runner.Calls);
    }

    [Fact]
    public async Task A_folder_with_children_is_not_deleted()
    {
        AccountId account = await _fixture.AddAccountAsync();
        FolderId work = await _fixture.CollectionAsync(account, "Work");
        await _fixture.CollectionAsync(account, "Work/2024");
        _sync.Connected = true;

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await _folders.DeleteAsync(work, Token));
    }

    public static TheoryData<FolderCommandKind, MailError, FolderCommandFailure> Failures => new()
    {
        { FolderCommandKind.Create, new MailError(MailErrorReason.CommandRejected, "CREATE NO"), FolderCommandFailure.NameRejected },
        { FolderCommandKind.Create, new MailError(MailErrorReason.AccessBlocked, "CREATE NO [NOPERM]"), FolderCommandFailure.NoPermission },
        { FolderCommandKind.Create, new MailError(MailErrorReason.FolderMissing, "CREATE NO [NONEXISTENT]"), FolderCommandFailure.NotFound },
        { FolderCommandKind.Rename, new MailError(MailErrorReason.CommandRejected, "RENAME NO [ALREADYEXISTS]"), FolderCommandFailure.AlreadyExists },
        { FolderCommandKind.Rename, new MailError(MailErrorReason.ConnectionLost, "RENAME disconnected"), FolderCommandFailure.Unknown },
        { FolderCommandKind.Delete, new MailError(MailErrorReason.CommandRejected, "DELETE NO"), FolderCommandFailure.Rejected },
        { FolderCommandKind.Delete, new MailError(MailErrorReason.TimedOut, "DELETE timed out"), FolderCommandFailure.Unknown },
        { FolderCommandKind.Delete, new MailError(MailErrorReason.Unreachable, "FOLDER COMMAND not sent"), FolderCommandFailure.NotConnected },
        { FolderCommandKind.Delete, new MailError(MailErrorReason.ServerFailure, "DELETE NO [SERVERBUG]"), FolderCommandFailure.ServerFailure },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task A_failed_folder_command_is_reported_with_a_reason_the_user_can_act_on(
        FolderCommandKind command,
        MailError error,
        FolderCommandFailure expected)
    {
        AccountId account = await _fixture.AddAccountAsync();
        FolderId work = await _fixture.CollectionAsync(account, "Work");
        _sync.Connected = true;
        _runner.Failure = error;

        FolderCommandResult result = command switch
        {
            FolderCommandKind.Create => await _folders.CreateAsync(account, null, "Projects", Token),
            FolderCommandKind.Rename => await _folders.RenameAsync(work, "Projects", Token),
            _ => await _folders.DeleteAsync(work, Token),
        };

        Assert.Equal(expected, result.Failure);
        Assert.Null(result.Collection);
        Assert.Equal(1, _runner.Calls);

        // 失敗時本機的集合不變
        Assert.Equal("Work", _fixture.Scalar<string>("SELECT path FROM folder WHERE id = @id", new { id = work.Value }));
    }

    [Fact]
    public async Task Assigning_a_role_takes_it_from_the_folder_that_held_it_and_records_the_user_as_its_source()
    {
        AccountId account = await _fixture.AddAccountAsync();
        FolderId detected = await _fixture.CollectionAsync(account, "Sent", CollectionRole.Sent);
        FolderId chosen = await _fixture.CollectionAsync(account, "Sent Items");

        await _folders.AssignRoleAsync(chosen, FolderRole.Sent, Token);

        Assert.Equal(("sent", "user"), RoleOf(chosen));
        Assert.Equal("general", RoleOf(detected).Role);
    }

    /// <summary>取消指定：資料夾成為一般，但角色來源仍是使用者，偵測不會把角色還給它。</summary>
    [Fact]
    public async Task Unassigning_a_role_leaves_a_general_folder_whose_role_the_user_decided()
    {
        AccountId account = await _fixture.AddAccountAsync();
        FolderId sent = await _fixture.CollectionAsync(account, "Sent", CollectionRole.Sent);

        await _folders.AssignRoleAsync(sent, FolderRole.General, Token);

        Assert.Equal(("general", "user"), RoleOf(sent));
    }

    [Fact]
    public async Task An_account_that_uses_labels_cannot_assign_a_role()
    {
        AccountId account = await _fixture.AddAccountAsync(usesLabels: true);
        FolderId folder = await _fixture.CollectionAsync(account, "[Gmail]/Spam", CollectionRole.Junk);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await _folders.AssignRoleAsync(folder, FolderRole.Trash, Token));
    }

    [Fact]
    public async Task The_inbox_role_cannot_be_assigned()
    {
        AccountId account = await _fixture.AddAccountAsync();
        FolderId folder = await _fixture.CollectionAsync(account, "Other");

        await Assert.ThrowsAsync<ArgumentException>(async () => await _folders.AssignRoleAsync(folder, FolderRole.Inbox, Token));
    }

    [Fact]
    public async Task Emptying_writes_one_operation_bounded_by_the_checkpoint_that_cannot_be_undone()
    {
        AccountId account = await _fixture.AddAccountAsync();
        FolderId trash = await _fixture.CollectionAsync(account, "Trash", CollectionRole.Trash);
        StoredMessage first = await _fixture.DeliverAsync(account, trash, TestMail.Message("<a@example.com>"), uid: 3);
        StoredMessage second = await _fixture.DeliverAsync(account, trash, TestMail.Message("<b@example.com>", subject: "Other"), uid: 7);

        // UID 9 在檢查點之後才到達：清空的上界之外
        await _fixture.DeliverAsync(account, trash, TestMail.Message("<c@example.com>", subject: "Late"), uid: 9);
        await _fixture.WriteAsync(t => SyncCheckpointStore.Write(t, trash, new SyncCheckpoint(1, 8, 1, null, null)));

        OperationOutcome outcome = await _folders.EmptyAsync(trash, Token);

        Assert.NotNull(outcome.Batch);
        Assert.False(outcome.CanUndo);
        Assert.Equal([first.Thread, second.Thread], outcome.Changed.OrderBy(thread => thread.Value));
        Assert.Equal("EmptyFolder", _fixture.Scalar<string>("SELECT action FROM operation_batch WHERE id = @id", new { id = outcome.Batch }));
        Assert.Equal(7, _fixture.Scalar<long>("SELECT through_uid FROM operation WHERE batch_id = @id", new { id = outcome.Batch }));
        Assert.Equal([3L, 7L], _fixture.Query<long>("SELECT t.uid FROM operation_target t JOIN operation o ON o.id = t.operation_id WHERE o.batch_id = @id ORDER BY t.uid", new { id = outcome.Batch }));
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Emptying_a_folder_other_than_trash_or_junk_or_without_a_checkpoint_is_a_caller_error()
    {
        AccountId account = await _fixture.AddAccountAsync();
        FolderId work = await _fixture.CollectionAsync(account, "Work");
        FolderId junk = await _fixture.CollectionAsync(account, "Junk", CollectionRole.Junk);
        await _fixture.WriteAsync(t => SyncCheckpointStore.Write(t, work, new SyncCheckpoint(1, 8, 1, null, null)));

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await _folders.EmptyAsync(work, Token));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await _folders.EmptyAsync(junk, Token));
    }

    [Fact]
    public async Task Marking_a_folder_read_writes_one_batch_that_can_be_undone()
    {
        AccountId account = await _fixture.AddAccountAsync();
        FolderId work = await _fixture.CollectionAsync(account, "Work");
        FolderId other = await _fixture.CollectionAsync(account, "Other");
        StoredMessage unread = await _fixture.DeliverAsync(account, work, TestMail.Message("<a@example.com>"), uid: 3);
        await _fixture.DeliverAsync(account, work, TestMail.Message("<b@example.com>", subject: "Read"), uid: 4, flags: PlacementFlagSet.Seen);
        StoredMessage elsewhere = await _fixture.DeliverAsync(account, other, TestMail.Message("<c@example.com>", subject: "Elsewhere"), uid: 5);

        OperationOutcome outcome = await _folders.MarkAllReadAsync(FolderTarget.ForCollection(account, work), Token);

        Assert.NotNull(outcome.Batch);
        Assert.True(outcome.CanUndo);
        Assert.Equal(MailActionKind.MarkRead, outcome.Action);
        Assert.Equal([unread.Thread], outcome.Changed);
        Assert.False(_fixture.Flags(unread.Id).Unread);
        Assert.True(_fixture.Flags(elsewhere.Id).Unread);
        _fixture.AssertConsistent();
    }

    [Fact]
    public async Task Marking_a_label_read_acts_on_the_threads_that_carry_the_label()
    {
        AccountId account = await _fixture.AddAccountAsync(usesLabels: true);
        FolderId all = await _fixture.CollectionAsync(account, "[Gmail]/All Mail", CollectionRole.All);
        FolderId label = await _fixture.CollectionAsync(account, "Receipts", CollectionRole.General, CollectionKind.Label);
        StoredMessage labelled = await _fixture.DeliverAsync(account, all, TestMail.Message("<a@example.com>"), uid: 3);
        StoredMessage plain = await _fixture.DeliverAsync(account, all, TestMail.Message("<b@example.com>", subject: "Other"), uid: 4);
        await _fixture.WriteAsync(t => _fixture.Store.SetLabels(t, labelled.Id, [label]));

        OperationOutcome outcome = await _folders.MarkAllReadAsync(FolderTarget.ForCollection(account, label), Token);

        Assert.Equal([labelled.Thread], outcome.Changed);
        Assert.False(_fixture.Flags(labelled.Id).Unread);
        Assert.True(_fixture.Flags(plain.Id).Unread);
    }

    /// <summary>跨帳號檢視作用在範圍內每個帳號的對應集合。</summary>
    [Fact]
    public async Task Marking_the_unified_inbox_read_acts_on_the_inbox_of_every_account()
    {
        AccountId first = await _fixture.AddAccountAsync("one@example.com");
        AccountId second = await _fixture.AddAccountAsync("two@example.com");
        FolderId firstInbox = await _fixture.CollectionAsync(first, "INBOX", CollectionRole.Inbox);
        FolderId secondInbox = await _fixture.CollectionAsync(second, "INBOX", CollectionRole.Inbox);
        FolderId archive = await _fixture.CollectionAsync(second, "Archive", CollectionRole.Archive);
        StoredMessage a = await _fixture.DeliverAsync(first, firstInbox, TestMail.Message("<a@example.com>"), uid: 3);
        StoredMessage b = await _fixture.DeliverAsync(second, secondInbox, TestMail.Message("<b@example.com>"), uid: 3);
        StoredMessage archived = await _fixture.DeliverAsync(second, archive, TestMail.Message("<c@example.com>", subject: "Old"), uid: 4);

        OperationOutcome outcome = await _folders.MarkAllReadAsync(FolderTarget.ForCrossAccountView(MailboxViewKind.UnifiedInbox), Token);

        Assert.Equal([a.Thread, b.Thread], outcome.Changed.OrderBy(thread => thread.Value));
        Assert.Single(_fixture.Query<long>("SELECT id FROM operation_batch"));
        Assert.True(_fixture.Flags(archived.Id).Unread);
    }

    /// <summary>與清單一致：收件匣不含稍後處理中的討論串，「稍後處理」只含它們。</summary>
    [Fact]
    public async Task Marking_the_inbox_read_leaves_snoozed_conversations_and_marking_the_snoozed_view_read_takes_only_them()
    {
        AccountId account = await _fixture.AddAccountAsync();
        FolderId inbox = await _fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        StoredMessage snoozed = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@example.com>"), uid: 3);
        StoredMessage visible = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<b@example.com>", subject: "Other"), uid: 4);
        await _fixture.WriteAsync(t => t.Connection.Execute(
            "INSERT INTO snooze (thread_id, account_id, state, wake_at, snoozed_at) VALUES (@thread, @account, 'snoozed', 1, 0)",
            new { thread = snoozed.Thread.Value, account = account.Value },
            t.Transaction));

        OperationOutcome inboxOutcome = await _folders.MarkAllReadAsync(FolderTarget.ForCollection(account, inbox), Token);

        Assert.Equal([visible.Thread], inboxOutcome.Changed);
        Assert.True(_fixture.Flags(snoozed.Id).Unread);

        OperationOutcome snoozedOutcome = await _folders.MarkAllReadAsync(FolderTarget.ForCrossAccountView(MailboxViewKind.Snoozed), Token);

        Assert.Equal([snoozed.Thread], snoozedOutcome.Changed);
        Assert.False(_fixture.Flags(snoozed.Id).Unread);
    }

    /// <summary>與「提醒」的清單一致：只含有等待中或已觸發的提醒的討論串。</summary>
    [Fact]
    public async Task Marking_the_reminders_view_read_takes_only_conversations_with_an_active_reminder()
    {
        AccountId account = await _fixture.AddAccountAsync();
        FolderId inbox = await _fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox);
        StoredMessage reminded = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<a@example.com>"), uid: 3);
        StoredMessage other = await _fixture.DeliverAsync(account, inbox, TestMail.Message("<b@example.com>", subject: "Other"), uid: 4);
        await _fixture.WriteAsync(t => t.Connection.Execute(
            "INSERT INTO reminder (thread_id, account_id, header_message_id, due_at, created_at) VALUES (@thread, @account, 'a@example.com', 1, 0)",
            new { thread = reminded.Thread.Value, account = account.Value },
            t.Transaction));

        OperationOutcome outcome = await _folders.MarkAllReadAsync(FolderTarget.ForCrossAccountView(MailboxViewKind.Reminders), Token);

        Assert.Equal([reminded.Thread], outcome.Changed);
        Assert.False(_fixture.Flags(reminded.Id).Unread);
        Assert.True(_fixture.Flags(other.Id).Unread);
    }

    [Fact]
    public async Task Marking_a_folder_without_unread_mail_read_writes_nothing()
    {
        AccountId account = await _fixture.AddAccountAsync();
        FolderId work = await _fixture.CollectionAsync(account, "Work");
        await _fixture.DeliverAsync(account, work, TestMail.Message("<a@example.com>"), uid: 3, flags: PlacementFlagSet.Seen);

        OperationOutcome outcome = await _folders.MarkAllReadAsync(FolderTarget.ForCollection(account, work), Token);

        Assert.Null(outcome.Batch);
        Assert.False(outcome.CanUndo);
        Assert.Empty(_fixture.Query<long>("SELECT id FROM operation_batch"));
    }

    private (string Role, string Source) RoleOf(FolderId folder) =>
        _fixture.Query<(string, string)>("SELECT role, role_source FROM folder WHERE id = @id", new { id = folder.Value }).Single();

    /// <summary>帳號的同步狀態：只有 <see cref="StatusOf"/> 被使用。</summary>
    private sealed class FakeSync : IMailSyncService
    {
        public AccountSyncState State { get; set; } = AccountSyncState.Synced;

        public bool Connected
        {
            set => State = value ? AccountSyncState.Synced : AccountSyncState.Offline;
        }

        public IReadOnlyList<AccountSyncStatus> Statuses => [];

        public AccountSyncStatus? StatusOf(AccountId account) => new() { Account = account, State = State };

        public IDisposable Subscribe(Action<AccountSyncStatus> handler) => throw new NotSupportedException();

        public Task StartAccountAsync(AccountId account, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task StopAccountAsync(AccountId account, AccountStopReason reason, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public void SyncNow(AccountId account) => throw new NotSupportedException();

        public void Retry(AccountId account) => throw new NotSupportedException();

        public void SettingsChanged(AccountId account) => throw new NotSupportedException();

        public void SystemResumed() => throw new NotSupportedException();
    }

    /// <summary>不連到伺服器的執行者入口：記錄呼叫次數，以設定的錯誤結束命令。</summary>
    private sealed class FakeRunner : FolderCommandRunner
    {
        public int Calls { get; private set; }

        public MailError? Failure { get; set; }

        public override Task<T> RunAsync<T>(AccountId account, Func<ImapSession, CancellationToken, Task<T>> command, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromException<T>(new MailErrorException(Failure ?? new MailError(MailErrorReason.Unreachable, "not connected in tests")));
        }
    }
}
