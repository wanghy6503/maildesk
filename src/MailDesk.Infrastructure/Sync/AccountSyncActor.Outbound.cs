using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync.Outbound;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sync;

/// <summary>
/// 寄出類工作（草稿同步、寄件副本）的掛點：在操作日誌與資料夾命令之後、以及完整一輪的步驟之間，依順序執行登錄的工作，
/// 提供它們命令連線、帳號的資料夾與要求同步一個資料夾的方法。
/// </summary>
/// <remarks>
/// <para>
/// 工作在被喚醒（<see cref="IOutboundWorkHost.Wake"/>、<see cref="WakeOutbound"/>）、上一次傳回的到期時間已到，或恢復連線之後執行；
/// 沒有這些情形時步驟之間不呼叫它們，同步的每個步驟之間才不會多出資料庫的查詢。帳號不是連線中、同步中或已同步時不執行
/// （這裡只在命令連線建立之後的流程中呼叫），還沒列出資料夾時要求留著，列出之後的步驟之間再執行。
/// </para>
/// <para>
/// 工作的命令失敗而連線仍可用時由工作自己處理；它無法處理而擲出的 <see cref="MailErrorException"/> 與連線中斷一樣是帳號層級的失敗，
/// 依帳號的規則離線、退避與重試，恢復連線之後再喚醒工作。
/// </para>
/// </remarks>
public sealed partial class AccountSyncActor
{
    /// <inheritdoc cref="IAccountSyncActor.WakeOutbound" />
    public void WakeOutbound()
    {
        if (_outboundWorks.Length > 0)
        {
            Request(() => _outboundPending = true);
        }
    }

    /// <summary>為登錄的每個來源建立這個帳號的工作，依來源的順序。</summary>
    private IAccountOutboundWork[] CreateOutboundWorks(IReadOnlyList<IOutboundWorkSource> sources)
    {
        var host = new OutboundHost(this);
        return [.. sources.OrderBy(source => source.Order).Select(source => source.Create(_account, host))];
    }

    /// <summary>
    /// 執行寄出類工作（有要求或到期時），並記下它們下一次的到期時間。
    /// </summary>
    /// <returns>
    /// 工作有沒有使用命令連線（送出命令、同步了資料夾或重新列出資料夾）；有的話命令連線上開啟的資料夾已經改變。
    /// </returns>
    private async Task<bool> RunOutboundAsync()
    {
        // 每一次都清空：呼叫端以它們判斷目前的一輪是不是被這些工作打斷，上一次的結果不能留下來
        _outboundSyncedFolders.Clear();
        _outboundListed = false;
        _outboundCommands = 0;
        if (_outboundWorks.Length == 0 || _command is null || _folders is null || !TakeOutboundWork())
        {
            return false;
        }

        // 還原後的暫停中不上傳草稿、不核對與附加寄件副本、不把本機封存的郵件上傳到帳號：要求已經取走，所以不會反覆喚醒；解除時再喚醒
        if (_deps.RestoreHold?.IsHeld == true)
        {
            _outboundDueAt = null;
            return false;
        }

        var session = new OutboundSession(this);
        DateTimeOffset? next = null;
        foreach (IAccountOutboundWork work in _outboundWorks)
        {
            _stop.ThrowIfCancellationRequested();
            DateTimeOffset? due;
            try
            {
                due = await work.RunAsync(session, _abort);
            }
            catch (MailErrorException exception)
            {
                OutboundFailed(_logger, _account.Value, exception.Error.Category, exception.Error.Reason, exception.Error.Diagnostic);

                // 連線也已中斷時是一般的帳號失敗；仍可用時是工作處理不了的帳號狀況（伺服器暫時無法服務、驗證被拒等）
                throw new AccountFailureException(exception.Error, _currentCommandStale, exception);
            }

            if (due is { } at && (next is null || at < next))
            {
                next = at;
            }
        }

        _outboundDueAt = next;
        return _outboundCommands > 0 || _outboundSyncedFolders.Count > 0 || _outboundListed;
    }

    /// <summary>有要求（喚醒）或上一次的到期時間已到。沒有時不呼叫工作。</summary>
    private bool TakeOutboundWork()
    {
        lock (_gate)
        {
            if (_outboundPending)
            {
                _outboundPending = false;
                return true;
            }
        }

        return _outboundDueAt is { } due && Now >= due;
    }

    /// <summary>一個資料夾剛完成一次成功的同步：通知每個工作，由它們決定要不要喚醒自己。</summary>
    private void NotifyFolderSynced(FolderId folder)
    {
        foreach (IAccountOutboundWork work in _outboundWorks)
        {
            work.FolderSynced(folder);
        }
    }

    private void DisposeOutboundWorks()
    {
        foreach (IAccountOutboundWork work in _outboundWorks)
        {
            work.Dispose();
        }
    }

    /// <summary>在命令連線上送出寄出類工作的一個命令；連線中斷時轉成帳號層級的失敗，仍可用時原樣交給工作。</summary>
    private async Task<T> OutboundCommandAsync<T>(Func<ImapSession, CancellationToken, Task<T>> command)
    {
        ImapSession session = _command ?? throw new InvalidOperationException("The command connection is not established.");
        _outboundCommands++;
        _currentCommandStale = _time.GetElapsedTime(_lastActivity) > StaleConnectionAge;
        T result;
        try
        {
            result = await command(session, _abort);
        }
        catch (MailErrorException exception) when (!session.IsConnected)
        {
            throw new AccountFailureException(exception.Error, _currentCommandStale, exception);
        }
        finally
        {
            _lastActivity = _time.GetTimestamp();
        }

        await ApplyUnsolicitedChangesAsync();
        return result;
    }

    /// <summary>
    /// 以 SELECT 開啟寄出類工作要用的信箱，記下這條連線開啟它的世代；已經以讀寫開啟同一個信箱時沿用。
    /// 開啟的是被同步的資料夾時，之後的未經請求的變更照常套用到它。
    /// </summary>
    private async Task<uint> OutboundSelectAsync(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (_command!.OpenedForWriting
            && string.Equals(_command.ExaminedFolder, path, StringComparison.Ordinal)
            && _openedValidity.TryGetValue(path, out OpenedFolder opened)
            && opened.Writable)
        {
            return opened.UidValidity;
        }

        FolderServerState state = await OutboundCommandAsync((session, ct) => session.SelectAsync(path, ct));
        _openedValidity[path] = new OpenedFolder(state.UidValidity, Writable: true);
        return state.UidValidity;
    }

    /// <summary>寄出類工作要求的一次快速同步；資料夾層級的失敗依資料夾的退避處理。</summary>
    private async Task SyncFolderForOutboundAsync(FolderId id)
    {
        if (FolderById(id) is not { } folder)
        {
            return;
        }

        _outboundSyncedFolders.Add(folder.Id);
        await RunFolderAsync(folder, SyncPass.Quick, null);
    }

    private async Task ListFoldersForOutboundAsync()
    {
        _outboundListed = true;
        await ListFoldersAsync();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account {AccountId}: outbound work could not handle {Category}/{Reason} ({Diagnostic}); handled as an account failure")]
    private static partial void OutboundFailed(ILogger logger, long accountId, MailErrorCategory category, MailErrorReason reason, string? diagnostic);

    /// <summary>交給寄出類工作的喚醒方法。</summary>
    private sealed class OutboundHost(AccountSyncActor actor) : IOutboundWorkHost
    {
        public void Wake() => actor.WakeOutbound();
    }

    /// <summary>一次執行中交給寄出類工作的命令連線與資料夾。</summary>
    private sealed class OutboundSession(AccountSyncActor actor) : IOutboundSession
    {
        public AccountId Account => actor._account;

        public ServerCapabilities Capabilities => actor._command!.Capabilities;

        public bool UsesLabels => actor._labels is not null;

        public IReadOnlyList<SyncFolder> Folders => actor._folders ?? [];

        public SyncFolder? FolderById(FolderId folder) => actor.FolderById(folder);

        public SyncFolder? FolderByRole(CollectionRole role) => Folders.FirstOrDefault(folder => folder.Role == role);

        public Task<T> CommandAsync<T>(Func<ImapSession, CancellationToken, Task<T>> command)
        {
            ArgumentNullException.ThrowIfNull(command);
            return actor.OutboundCommandAsync(command);
        }

        public Task CommandAsync(Func<ImapSession, CancellationToken, Task> command)
        {
            ArgumentNullException.ThrowIfNull(command);
            return actor.OutboundCommandAsync<bool>(async (session, ct) =>
            {
                await command(session, ct);
                return true;
            });
        }

        public Task<uint> SelectAsync(string path) => actor.OutboundSelectAsync(path);

        public Task SyncFolderAsync(FolderId folder) => actor.SyncFolderForOutboundAsync(folder);

        public Task ListFoldersAsync() => actor.ListFoldersForOutboundAsync();
    }
}
