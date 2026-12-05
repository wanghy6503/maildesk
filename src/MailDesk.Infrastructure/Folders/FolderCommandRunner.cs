using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Sync;

namespace MailDesk.Infrastructure.Folders;

/// <summary>
/// 把一個資料夾命令送到帳號的同步執行者，在它的命令連線上執行。
/// </summary>
/// <remarks>
/// 之所以是抽象類別而不是委派：命令的結果型別由呼叫端決定，泛型方法不能用委派表達。
/// </remarks>
public abstract class FolderCommandRunner
{
    /// <summary>
    /// 在帳號的命令連線上執行一個命令；詳見 <see cref="IAccountSyncActor.RunFolderCommandAsync{T}"/>。
    /// </summary>
    /// <exception cref="MailErrorException">帳號沒有在同步，或命令失敗。</exception>
    public abstract Task<T> RunAsync<T>(AccountId account, Func<ImapSession, CancellationToken, Task<T>> command, CancellationToken cancellationToken);
}

/// <summary>由同步的監督者找到帳號的執行者。</summary>
public sealed class SupervisorFolderCommandRunner : FolderCommandRunner
{
    private readonly MailSyncSupervisor _supervisor;

    public SupervisorFolderCommandRunner(MailSyncSupervisor supervisor)
    {
        ArgumentNullException.ThrowIfNull(supervisor);
        _supervisor = supervisor;
    }

    public override Task<T> RunAsync<T>(AccountId account, Func<ImapSession, CancellationToken, Task<T>> command, CancellationToken cancellationToken) =>
        _supervisor.RunFolderCommandAsync(account, command, cancellationToken);
}
