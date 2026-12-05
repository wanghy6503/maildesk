using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Folders;
using MailDesk.Infrastructure.Protocols;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Integration.Tests.Protocols;
using MailDesk.Integration.Tests.Sync;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.Folders;

/// <summary>
/// 以同步測試環境組成資料夾與標籤管理：資料夾命令交給環境中的同步執行者，帳號的狀態取自它最近發布的狀態，
/// 清空與全部標為已讀寫進同一個操作日誌。與桌面程式的組成相同，只是沒有監督者。
/// </summary>
internal static class FolderTesting
{
    public static FolderManagement Folders(this SyncHarness harness) =>
        new(
            harness.Writer,
            harness.Reader,
            harness.Store,
            new MailOperations(harness.Writer, harness.Operations, new MailActionPlanner()),
            harness.Operations,
            new HarnessSync(harness),
            new HarnessRunner(harness),
            NullLogger<FolderManagement>.Instance);

    public static UndoHistory Undo(this SyncHarness harness) =>
        new(harness.Writer, harness.Operations, NullLogger<UndoHistory>.Instance);

    /// <summary>以另一條直接連到伺服器的連線列出資料夾的路徑。</summary>
    public static async Task<IReadOnlyList<string>> ServerFoldersAsync(this SyncHarness harness, DovecotFixture fixture)
    {
        var connector = new ImapConnector(new SwitchablePasswordSource(harness.Account.Password), new MailConnectionOptions(), NullLoggerFactory.Instance);
        await using ImapSession session = await connector.ConnectAsync(
            ProtocolTestSupport.PasswordSettings(fixture.Server.Host, fixture.Server.Port, harness.Account.UserName),
            TestContext.Current.CancellationToken);
        FolderListing listing = await session.ListFoldersAsync(TestContext.Current.CancellationToken);
        return [.. listing.Folders.Select(folder => folder.Path).Order(StringComparer.Ordinal)];
    }

    /// <summary>集合在資料庫中的路徑；已不存在時為 <see langword="null"/>。</summary>
    public static async Task<string?> PathOfAsync(this SyncHarness harness, FolderId folder) =>
        (await harness.QueryAsync<string>("SELECT path FROM folder WHERE id = @Id", new { Id = folder.Value })).SingleOrDefault();

    /// <summary>集合的角色與角色的來源。</summary>
    public static async Task<(string Role, string Source)> RoleOfAsync(this SyncHarness harness, FolderId folder) =>
        (await harness.QueryAsync<(string, string)>("SELECT role, role_source FROM folder WHERE id = @Id", new { Id = folder.Value })).Single();

    /// <summary>
    /// 重新列出資料夾：捨棄連線重新連線（重新連線之後一定先列出資料夾），等完整的一輪完成。
    /// </summary>
    public static async Task RelistAsync(this SyncHarness harness)
    {
        int listings = harness.Commands().Count(IsListAll);
        harness.Actor!.Retry();
        await harness.WaitUntilAsync(() => Task.FromResult(harness.Commands().Count(IsListAll) > listings), "the folders to be listed again");
        await harness.SyncNowAsync();
    }

    private static bool IsListAll(string command) =>
        command.StartsWith("LIST ", StringComparison.OrdinalIgnoreCase) && command.Contains('*', StringComparison.Ordinal);

    /// <summary>帳號的狀態取自同步執行者最近發布的狀態，與監督者提供給介面的相同。</summary>
    private sealed class HarnessSync(SyncHarness harness) : IMailSyncService
    {
        public IReadOnlyList<AccountSyncStatus> Statuses => harness.Status is { } status ? [status] : [];

        public AccountSyncStatus? StatusOf(AccountId account) => account == harness.AccountId ? harness.Status : null;

        public IDisposable Subscribe(Action<AccountSyncStatus> handler) => throw new NotSupportedException();

        public Task StartAccountAsync(AccountId account, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task StopAccountAsync(AccountId account, AccountStopReason reason, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public void SyncNow(AccountId account) => harness.Actor?.SyncNow();

        public void Retry(AccountId account) => harness.Actor?.Retry();

        public void SettingsChanged(AccountId account) => harness.Actor?.SettingsChanged();

        public void SystemResumed() => harness.Actor?.ConnectionsMayBeStale();
    }

    /// <summary>資料夾命令交給環境中執行的同步執行者；沒有執行者時命令不送出，以無法連線結束。</summary>
    private sealed class HarnessRunner(SyncHarness harness) : FolderCommandRunner
    {
        public override Task<T> RunAsync<T>(AccountId account, Func<ImapSession, CancellationToken, Task<T>> command, CancellationToken cancellationToken) =>
            harness.Actor is { } actor
                ? actor.RunFolderCommandAsync(command, cancellationToken)
                : Task.FromException<T>(new MailErrorException(new MailError(MailErrorReason.Unreachable, "FOLDER COMMAND no actor")));
    }
}
