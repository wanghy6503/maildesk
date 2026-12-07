using MailDesk.Core.Accounts;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Compose;
using MailDesk.Infrastructure.Folders;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Identities;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Compose;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.LocalArchive;

/// <summary>
/// 以帳號種類分流：同步的監督者不為本機封存建立執行者、新信的預設帳號與寄件身分的清單不含它，
/// 資料夾的新增、更名與刪除在本機立即完成（不需要連線），只能刪除空的資料夾。
/// </summary>
public sealed class LocalArchiveRoutingTests : IDisposable
{
    private readonly MailFixture _fixture = new();
    private readonly ManualTimeProvider _time = new(MailFixture.Start);
    private readonly Lock _gate = new();
    private readonly List<AccountId> _actors = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task The_supervisor_runs_server_accounts_only_whatever_asks_for_the_archive()
    {
        AccountId server = await _fixture.AddAccountAsync();
        (AccountId archive, _) = await LocalArchiveStoreTests.ArchiveAsync(_fixture);
        await using MailSyncSupervisor supervisor = Supervisor();
        var published = new List<AccountId>();
        using IDisposable subscription = supervisor.Subscribe(status =>
        {
            lock (_gate)
            {
                published.Add(status.Account);
            }
        });

        await supervisor.StartAsync(Token);
        await WaitUntilAsync(() => Actors().Count >= 1);

        // 測試用的儲存只有一條連線、不能同時讀取，所以等伺服器帳號的執行者建立之後才要求本機封存；
        // 停止會等它的迴圈結束，之後就不可能再建立執行者或發布狀態
        await supervisor.StartAccountAsync(archive, Token);
        await supervisor.StopAccountAsync(archive, AccountStopReason.Removed, Token);

        Assert.Equal([server], Actors());
        Assert.Null(supervisor.StatusOf(archive));
        lock (_gate)
        {
            Assert.DoesNotContain(archive, published);
        }
    }

    [Fact]
    public async Task Sending_identities_never_list_the_archive()
    {
        (AccountId archive, _) = await LocalArchiveStoreTests.ArchiveAsync(_fixture);
        AccountId server = await _fixture.AddAccountAsync("me@example.com");

        IReadOnlyList<IdentityAccount> accounts = await _fixture.Storage.ReadAsync(IdentityStore.List, Token);

        Assert.Equal([server], accounts.Select(account => account.Account));
        Assert.NotEqual(server, archive);
    }

    [Fact]
    public async Task A_new_message_never_belongs_to_the_archive_and_archived_mail_is_no_draft_source()
    {
        await using var compose = new ComposeFixture();
        LocalArchiveAccount archive = await compose.WriteAsync(t => compose.Store.EnsureLocalArchive(t, "Archive", "Imported"));
        ArchivedMessage message = await compose.WriteAsync(t => compose.Store.WriteArchiveMessage(t, archive.Folder!.Value, TestMail.Message("<a@example.com>"), TestMail.Hash(1), PlacementFlagSet.Seen));

        ComposeResult<DraftCreateResult> fresh = await compose.Composer.CreateAsync(new DraftCreateRequest(DraftKind.New, DraftFormat.Html), Token);
        ComposeResult<DraftCreateResult> reply = await compose.Composer.CreateAsync(new DraftCreateRequest(DraftKind.Reply, DraftFormat.Html) { Source = message.Message }, Token);

        Assert.Equal(DraftCreateStatus.NoAccount, fresh.Result.Status);
        Assert.Equal(DraftCreateStatus.SourceNotFound, reply.Result.Status);
        Assert.Equal(0, compose.Scalar<long>("SELECT count(*) FROM draft"));
    }

    [Fact]
    public async Task Archive_folders_are_created_renamed_and_deleted_locally_without_a_connection()
    {
        (AccountId archive, FolderId imported) = await LocalArchiveStoreTests.ArchiveAsync(_fixture);
        await LocalArchiveStoreTests.ImportAsync(_fixture, imported, TestMail.Message("<a@example.com>"), seed: 1);
        FolderManagement management = Management();

        FolderCommandFacts? accountFacts = await management.GetFactsAsync(FolderTarget.ForAccount(archive), Token);
        Assert.True(accountFacts is { IsLocalArchive: true, IsConnected: true, CanOperate: true });

        FolderCommandResult created = await management.CreateAsync(archive, imported, " Projects ", Token);
        FolderId projects = Assert.IsType<FolderId>(created.Collection);
        Assert.True(created.Succeeded);
        Assert.Equal((string?)null, _fixture.Scalar<string?>("SELECT delimiter FROM folder WHERE id = @id", new { id = projects.Value }));

        Assert.True((await management.RenameAsync(projects, "Work", Token)).Succeeded);
        Assert.Equal("Work", _fixture.Scalar<string>("SELECT path FROM folder WHERE id = @id", new { id = projects.Value }));
        await Assert.ThrowsAsync<ArgumentException>(() => management.CreateAsync(archive, null, "work", Token).AsTask());

        FolderCommandFacts? facts = await management.GetFactsAsync(FolderTarget.ForCollection(archive, imported), Token);
        Assert.Equal(FolderCommandUnavailableReason.NotEmpty, FolderCommandAvailability.Evaluate(FolderCommandKind.Delete, facts!));
        Assert.False(FolderCommandAvailability.Applies(FolderCommandKind.Empty, facts!));
        Assert.False(FolderCommandAvailability.Applies(FolderCommandKind.AssignRole, facts!));
        Assert.False(FolderCommandAvailability.Applies(FolderCommandKind.Create, facts!));
        await Assert.ThrowsAsync<InvalidOperationException>(() => management.DeleteAsync(imported, Token).AsTask());

        Assert.True((await management.DeleteAsync(projects, Token)).Succeeded);
        Assert.Equal(0, _fixture.Scalar<long>("SELECT count(*) FROM folder WHERE id = @id", new { id = projects.Value }));
        _fixture.AssertConsistent();
    }

    private FolderManagement Management()
    {
        var log = new OperationLog(_time);
        return new FolderManagement(
            _fixture.Storage,
            _fixture.Storage,
            _fixture.Store,
            new MailOperations(_fixture.Storage, log, new MailActionPlanner(), _fixture.Store),
            log,
            new NoSync(),
            new NoRunner(),
            NullLogger<FolderManagement>.Instance);
    }

    private MailSyncSupervisor Supervisor() =>
        new(
            _fixture.Storage,
            (account, publish) =>
            {
                lock (_gate)
                {
                    _actors.Add(account);
                }

                return new IdleActor(account, publish);
            },
            new AlwaysOnline(),
            _time,
            NullLogger<MailSyncSupervisor>.Instance);

    private List<AccountId> Actors()
    {
        lock (_gate)
        {
            return [.. _actors];
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow + StorageScratch.Timeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The condition was not met in time.");
            await Task.Delay(10, Token);
        }
    }

    /// <summary>連線之後什麼都不做、直到被停止的執行者。</summary>
    private sealed class IdleActor(AccountId account, Action<AccountSyncStatus> publish) : IAccountSyncActor
    {
        public async Task RunAsync(CancellationToken stopToken)
        {
            publish(new AccountSyncStatus { Account = account, State = AccountSyncState.Connecting });
            try
            {
                await Task.Delay(Timeout.Infinite, stopToken);
            }
            catch (OperationCanceledException)
            {
                // 被停止
            }
        }

        public void SyncNow()
        {
        }

        public void Retry()
        {
        }

        public void SettingsChanged()
        {
        }

        public void ConnectionsMayBeStale()
        {
        }

        public void OutgoingAuthenticationFailed(MailError failure)
        {
        }

        public void WakeOutbound()
        {
        }

        public Task<T> RunDownloadAsync<T>(DownloadPriority priority, Func<ImapSession, CancellationToken, Task<T>> work, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<T> RunFolderCommandAsync<T>(Func<ImapSession, CancellationToken, Task<T>> command, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class AlwaysOnline : INetworkAvailability
    {
        public bool IsAvailable => true;

        public IDisposable Subscribe(Action<bool> changed) => new Nothing();

        private sealed class Nothing : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }

    /// <summary>沒有任何帳號在同步：有伺服器的帳號的資料夾命令一律因為沒有連線而不送出。</summary>
    private sealed class NoSync : IMailSyncService
    {
        public IReadOnlyList<AccountSyncStatus> Statuses => [];

        public AccountSyncStatus? StatusOf(AccountId account) => null;

        public IDisposable Subscribe(Action<AccountSyncStatus> handler) => throw new NotSupportedException();

        public Task StartAccountAsync(AccountId account, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task StopAccountAsync(AccountId account, AccountStopReason reason, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void SyncNow(AccountId account)
        {
        }

        public void Retry(AccountId account)
        {
        }

        public void SettingsChanged(AccountId account)
        {
        }

        public void SystemResumed()
        {
        }
    }

    /// <summary>資料夾命令一律因為沒有連線而不送出；本機封存的命令不會走到這裡。</summary>
    private sealed class NoRunner : FolderCommandRunner
    {
        public override Task<T> RunAsync<T>(AccountId account, Func<ImapSession, CancellationToken, Task<T>> command, CancellationToken cancellationToken) =>
            throw new MailErrorException(new MailError(MailErrorReason.Unreachable, "not syncing"));
    }
}
