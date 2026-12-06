using System.Runtime.ExceptionServices;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;
using MailKit.Search;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sync;

/// <summary>
/// 遠端搜尋的工作：使用者搜尋時在命令連線上的 <c>UID SEARCH</c>，以及把命中的郵件以完整摘要抓取並寫入。
/// </summary>
/// <remarks>
/// <para>
/// 每件工作是一個資料夾的一個命令（開啟資料夾之外）與它的寫入，依排入的順序執行；使用者正在等結果，所以排在資料夾命令與
/// 命令連線上的下載之後、快速同步與排程的一輪之前，完整的一輪中也在步驟之間執行。工作之間照常先送出操作日誌與資料夾命令，
/// 所以遠端搜尋不會讓同步或使用者的操作等超過一個命令。
/// </para>
/// <para>
/// 取消只在工作開始之前有效：已經送出的命令不中斷（中斷會讓命令連線斷線），它的寫入照常完成。帳號沒有連上伺服器
/// （需要使用者處理、正在退避或等待網路）時，排入的工作以目前的錯誤結束，不送出。命令失敗而連線仍可用時，錯誤原樣交給排入的一方，
/// 不影響同步；連線中斷時同時是帳號層級的失敗，閒置過久的連線上第一個命令的網路錯誤則在重新連線之後重做一次。
/// </para>
/// </remarks>
public sealed partial class AccountSyncActor
{
    /// <inheritdoc cref="IAccountSyncActor.SearchRemoteAsync" />
    public Task<RemoteFolderHits> SearchRemoteAsync(FolderId folder, SearchQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return EnqueueRemoteSearch((session, abort) => SearchFolderAsync(session, folder, query, abort), cancellationToken);
    }

    /// <inheritdoc cref="IAccountSyncActor.BringInRemoteHitsAsync" />
    public Task<RemoteBringInResult> BringInRemoteHitsAsync(FolderId folder, uint uidValidity, IReadOnlyList<uint> uids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(uids);
        uint[] copy = [.. uids];
        return EnqueueRemoteSearch((session, abort) => BringInAsync(session, folder, uidValidity, copy, abort), cancellationToken);
    }

    private Task<T> EnqueueRemoteSearch<T>(Func<ImapSession, CancellationToken, Task<T>> run, CancellationToken cancellationToken)
    {
        var work = new RemoteSearchWork<T>(run, cancellationToken);
        Request(() => _remoteSearches.Add(work));
        return work.Task;
    }

    /// <summary>
    /// 執行最早排入的一件遠端搜尋工作。
    /// </summary>
    /// <returns>是否使用了命令連線（開啟的資料夾可能已經改變）。</returns>
    private async Task<bool> RunRemoteSearchAsync()
    {
        RemoteSearchWork? work;
        lock (_gate)
        {
            work = _remoteSearches.Count > 0 ? _remoteSearches[0] : null;
            if (work is not null)
            {
                _remoteSearches.RemoveAt(0);
            }
        }

        if (work is null)
        {
            return false;
        }

        if (work.CancellationToken.IsCancellationRequested)
        {
            work.Cancel();
            return false;
        }

        ImapSession session = _command!;
        _currentCommandStale = _time.GetElapsedTime(_lastActivity) > StaleConnectionAge;
        Exception? failure;
        try
        {
            failure = await work.ExecuteAsync(session, _abort);
        }
        catch (OperationCanceledException)
        {
            // 結束應用程式時中斷了進行中的命令
            work.Cancel();
            throw;
        }
        finally
        {
            _lastActivity = _time.GetTimestamp();
        }

        if (failure is null)
        {
            work.Complete();
        }
        else if (failure is MailErrorException mail)
        {
            RemoteSearchFailed(_logger, _account.Value, mail.Error.Category, mail.Error.Reason, mail.Error.Diagnostic, session.IsConnected);
            if (!session.IsConnected)
            {
                if (mail.Error.Category == MailErrorCategory.Network && _currentCommandStale && !work.Retried)
                {
                    // 閒置過久的連線被切斷：重新連線之後重做這件工作一次
                    work.Retried = true;
                    lock (_gate)
                    {
                        _remoteSearches.Insert(0, work);
                    }
                }
                else
                {
                    work.Fail(mail);
                }

                throw new AccountFailureException(mail.Error, _currentCommandStale, mail);
            }

            work.Fail(mail);
            if (mail.Error.Reason == MailErrorReason.FolderMissing)
            {
                _listingDue = true;
            }
        }
        else
        {
            // 不是協定的失敗（程式錯誤）：交給排入的一方，也讓監督者記錄並重新啟動執行者
            work.Fail(failure);
            ExceptionDispatchInfo.Throw(failure);
        }

        await ApplyUnsolicitedChangesAsync();
        return true;
    }

    private async Task<RemoteFolderHits> SearchFolderAsync(ImapSession session, FolderId folderId, SearchQuery query, CancellationToken abort)
    {
        SyncFolder folder = FolderById(folderId) ?? throw FolderNotListed();
        uint validity = await OpenForRemoteSearchAsync(session, folder, abort);
        return await _remoteCommands.SearchAsync(session, folder.Id, validity, query, abort);
    }

    private async Task<RemoteBringInResult> BringInAsync(ImapSession session, FolderId folderId, uint searchedValidity, uint[] uids, CancellationToken abort)
    {
        SyncFolder folder = FolderById(folderId) ?? throw FolderNotListed();
        uint validity = await OpenForRemoteSearchAsync(session, folder, abort);
        LabelDirectory? labels = _labels?.Clone();
        RemoteBringInOutcome outcome;
        try
        {
            outcome = await _remoteCommands.BringInAsync(session, folder.Id, validity, searchedValidity, uids, labels, abort);
        }
        finally
        {
            // 中斷前已寫入的部分可能新增了標籤
            if (labels is not null)
            {
                _labels = labels;
            }
        }

        _listingDue |= outcome.LabelsCreated;
        foreach ((uint uid, MessageId message, Mime.MessageDataProblem problem) in outcome.Problems)
        {
            MessageDataProblemFound(_logger, _account.Value, folder.Id.Value, uid, message.Value, problem.Issue, problem.Section, problem.Detail);
        }

        RemoteHitsBroughtIn(_logger, _account.Value, folder.Id.Value, uids.Length, outcome.Result.Written.Count);
        return outcome.Result;
    }

    /// <summary>以 EXAMINE 開啟資料夾（命令連線上已經開啟它時沿用），記下這條連線開啟它的世代。</summary>
    private async Task<uint> OpenForRemoteSearchAsync(ImapSession session, SyncFolder folder, CancellationToken abort)
    {
        if (string.Equals(session.ExaminedFolder, folder.Path, StringComparison.Ordinal) && _openedValidity.TryGetValue(folder.Path, out OpenedFolder opened))
        {
            return opened.UidValidity;
        }

        FolderServerState state = await session.ExamineAsync(folder.Path, abort);
        _openedValidity[folder.Path] = new OpenedFolder(state.UidValidity, Writable: false);
        return state.UidValidity;
    }

    private static MailErrorException FolderNotListed() =>
        new(new MailError(MailErrorReason.FolderMissing, "REMOTE SEARCH folder not listed"));

    /// <summary>命令連線無法使用時，排入的遠端搜尋工作不送出，以目前的錯誤結束。</summary>
    private void FailRemoteSearches(MailError? error)
    {
        foreach (RemoteSearchWork work in TakeRemoteSearches())
        {
            work.Fail(new MailErrorException(error ?? new MailError(MailErrorReason.Unreachable, "REMOTE SEARCH account not connected")));
        }
    }

    /// <summary>結束應用程式：排入的遠端搜尋工作以取消結束。</summary>
    private void CancelRemoteSearches()
    {
        foreach (RemoteSearchWork work in TakeRemoteSearches())
        {
            work.Cancel();
        }
    }

    private List<RemoteSearchWork> TakeRemoteSearches()
    {
        lock (_gate)
        {
            List<RemoteSearchWork> pending = [.. _remoteSearches];
            _remoteSearches.Clear();
            return pending;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId}: a remote search command failed: {Category}/{Reason} ({Diagnostic}); connection usable: {Usable}")]
    private static partial void RemoteSearchFailed(ILogger logger, long accountId, MailErrorCategory category, MailErrorReason reason, string? diagnostic, bool usable);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Account {AccountId} folder {FolderId}: {Requested} remote search hit(s) requested, {Written} fetched and written")]
    private static partial void RemoteHitsBroughtIn(ILogger logger, long accountId, long folderId, int requested, int written);

    /// <summary>排入的一件遠端搜尋工作。</summary>
    private abstract class RemoteSearchWork(CancellationToken cancellationToken)
    {
        /// <summary>排入的一方的取消；只在開始之前有效。</summary>
        public CancellationToken CancellationToken { get; } = cancellationToken;

        /// <summary>已經因為閒置過久的連線被切斷而重做過一次。</summary>
        public bool Retried { get; set; }

        /// <summary>在命令連線上執行；結果先留著，由 <see cref="Complete"/> 交出。命令的例外傳回，不擲出（結束應用程式的取消除外）。</summary>
        public abstract Task<Exception?> ExecuteAsync(ImapSession session, CancellationToken abort);

        /// <summary>交出 <see cref="ExecuteAsync"/> 成功的結果。</summary>
        public abstract void Complete();

        public abstract void Fail(Exception exception);

        public abstract void Cancel();
    }

    private sealed class RemoteSearchWork<T>(Func<ImapSession, CancellationToken, Task<T>> run, CancellationToken cancellationToken)
        : RemoteSearchWork(cancellationToken)
    {
        private readonly TaskCompletionSource<T> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private T? _result;

        public Task<T> Task => _completion.Task;

        public override async Task<Exception?> ExecuteAsync(ImapSession session, CancellationToken abort)
        {
            try
            {
                _result = await run(session, abort);
                return null;
            }
            catch (OperationCanceledException) when (abort.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // 命令的任何例外都交給排入它的一方；執行者依連線是否可用決定之後怎麼做
            catch (Exception exception)
#pragma warning restore CA1031
            {
                return exception;
            }
        }

        public override void Complete() => _completion.TrySetResult(_result!);

        public override void Fail(Exception exception) => _completion.TrySetException(exception);

        public override void Cancel() => _completion.TrySetCanceled(CancellationToken.IsCancellationRequested ? CancellationToken : default);
    }
}
