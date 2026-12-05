using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Protocols.Imap;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sync;

/// <summary>
/// 資料夾與標籤的建立、更名與刪除：由介面排入，執行者在命令連線上立即執行。
/// </summary>
/// <remarks>
/// <para>
/// 這些命令改變其他意圖所依賴的結構，所以不進入操作日誌、不重試，也不能復原：執行者只負責讓它們
/// 在正確的連線上、正確的時機送出，成功與失敗都原樣交給排入的一方，由介面立即告訴使用者。
/// </para>
/// <para>
/// 時機是「操作日誌之後、同步的步驟之前」：每一件工作開始前與完整的一輪的步驟之間，都先送出可以執行的操作，
/// 再執行排入的資料夾命令。帳號需要使用者處理、正在退避或等待網路時不執行，排入的命令以目前的錯誤結束。
/// </para>
/// <para>
/// 命令執行之後立即重新列出資料夾（連線中斷時排定在重新連線之後）：結果不明（送出後斷線或逾時）的情形因此由那一次 LIST 決定實際的狀態，不自動重做。
/// </para>
/// </remarks>
public sealed partial class AccountSyncActor
{
    /// <inheritdoc cref="IAccountSyncActor.RunFolderCommandAsync{T}" />
    public Task<T> RunFolderCommandAsync<T>(Func<ImapSession, CancellationToken, Task<T>> command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var work = new FolderCommandWork<T>(command, cancellationToken);
        Request(() => _folderCommands.Add(work));
        return work.Task;
    }

    /// <summary>
    /// 執行排入的資料夾命令，直到沒有為止；執行過任何一個就立即重新列出資料夾。
    /// </summary>
    /// <remarks>
    /// 列出之後執行者記得的路徑才與伺服器一致：更名之後以舊路徑開啟資料夾會失敗，新建立的資料夾要列出之後
    /// 才能作為操作的目的地，結果不明的命令也由這次列出決定實際的狀態。
    /// </remarks>
    /// <returns>這一次有沒有執行任何命令（有的話資料夾的清單與命令連線上開啟的資料夾都可能已經改變）。</returns>
    private async Task<bool> RunFolderCommandsAsync()
    {
        bool ran = false;
        while (!_stop.IsCancellationRequested)
        {
            FolderCommandWork? work;
            lock (_gate)
            {
                work = _folderCommands.Count > 0 ? _folderCommands[0] : null;
                if (work is not null)
                {
                    _folderCommands.RemoveAt(0);
                }
            }

            if (work is null)
            {
                break;
            }

            ran = true;
            ImapSession session = _command!;
            bool failed = await work.RunAsync(session, _abort);
            _lastActivity = _time.GetTimestamp();
            if (failed)
            {
                FolderCommandFailed(_logger, _account.Value);
            }

            if (!session.IsConnected)
            {
                // 結果不明：下一次連線之後的列出資料夾決定實際的狀態
                _listingDue = true;
                throw new AccountFailureException(new MailError(MailErrorReason.ConnectionLost, "FOLDER COMMAND disconnected"), staleConnection: false);
            }
        }

        if (ran)
        {
            await ListFoldersAsync();
        }

        return ran;
    }

    /// <summary>
    /// 命令連線無法使用時，排入的資料夾命令不送出，一律以無法連線結束（診斷碼帶有帳號目前的錯誤）：
    /// 呼叫端因此能分辨「沒有送出」與「送出之後連線中斷、結果不明」。
    /// </summary>
    private void FailFolderCommands(MailError? error)
    {
        List<FolderCommandWork> pending;
        lock (_gate)
        {
            pending = [.. _folderCommands];
            _folderCommands.Clear();
        }

        foreach (FolderCommandWork work in pending)
        {
            work.Fail(new MailErrorException(new MailError(MailErrorReason.Unreachable, $"FOLDER COMMAND not sent ({error?.Reason.ToString() ?? "account not connected"})")));
        }
    }

    /// <summary>結束應用程式：排入的資料夾命令以取消結束。</summary>
    private void CancelFolderCommands()
    {
        List<FolderCommandWork> pending;
        lock (_gate)
        {
            pending = [.. _folderCommands];
            _folderCommands.Clear();
        }

        foreach (FolderCommandWork work in pending)
        {
            work.Cancel();
        }
    }

    private bool HasFolderCommands()
    {
        lock (_gate)
        {
            return _folderCommands.Count > 0;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId}: a folder command failed; the folder list will be refreshed")]
    private static partial void FolderCommandFailed(ILogger logger, long accountId);

    /// <summary>排入的一個資料夾命令。</summary>
    private abstract class FolderCommandWork
    {
        protected FolderCommandWork(CancellationToken cancellationToken) => CancellationToken = cancellationToken;

        /// <summary>排入的一方的取消。</summary>
        public CancellationToken CancellationToken { get; }

        /// <summary>在 <paramref name="session"/> 上執行；不擲出例外，結果或例外都交給排入的一方。</summary>
        /// <param name="session">命令連線。</param>
        /// <param name="abort">結束應用程式時中斷進行中的命令。</param>
        /// <returns>命令以例外結束（伺服器拒絕、連線中斷或逾時）。</returns>
        public abstract Task<bool> RunAsync(ImapSession session, CancellationToken abort);

        /// <summary>不執行，以 <paramref name="exception"/> 結束。</summary>
        public abstract void Fail(Exception exception);

        /// <summary>不執行，以取消結束。</summary>
        public abstract void Cancel();
    }

    private sealed class FolderCommandWork<T>(Func<ImapSession, CancellationToken, Task<T>> command, CancellationToken cancellationToken)
        : FolderCommandWork(cancellationToken)
    {
        private readonly TaskCompletionSource<T> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<T> Task => _completion.Task;

        public override async Task<bool> RunAsync(ImapSession session, CancellationToken abort)
        {
            if (CancellationToken.IsCancellationRequested)
            {
                _completion.TrySetCanceled(CancellationToken);
                return false;
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken, abort);
            try
            {
                _completion.TrySetResult(await command(session, linked.Token));
                return false;
            }
            catch (OperationCanceledException) when (CancellationToken.IsCancellationRequested)
            {
                _completion.TrySetCanceled(CancellationToken);
                return false;
            }
#pragma warning disable CA1031 // 命令的任何例外都原樣交給排入它的一方；執行者只記下要重新列出資料夾
            catch (Exception exception)
#pragma warning restore CA1031
            {
                _completion.TrySetException(exception);
                return true;
            }
        }

        public override void Fail(Exception exception) => _completion.TrySetException(exception);

        public override void Cancel() => _completion.TrySetCanceled();
    }
}
