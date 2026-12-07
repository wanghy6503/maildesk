using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sync;

/// <summary>
/// 把操作日誌當成使用者請求的工作來源：核對送出中的操作、依建立的順序送出可以執行的操作，並把結果、繫結與失敗寫回日誌。
/// </summary>
/// <remarks>
/// <para>
/// 操作一律在命令連線上、以 SELECT 開啟資料夾執行，所以 IDLE 連線不受影響；之後的同步步驟照常以 EXAMINE 開啟。
/// 每個操作送出的命令只以 UID 指稱郵件，而且只在伺服器的 UIDVALIDITY 等於意圖記錄的世代時送出。
/// </para>
/// <para>
/// 非冪等的命令（搬移、永久刪除、清空資料夾）送出之前先經日誌改為送出中並寫入核對需要的資料，當機或斷線之後
/// 一律先核對伺服器的實際狀態再決定是否重做，不盲目重做複製。
/// </para>
/// <para>
/// 喚醒：執行者訂閱變更集，來源是本機操作、動到這個帳號的郵件的提交（使用者的動作、復原、需要處理的重試）讓它在下一個步驟之間執行操作；
/// 另外在建立命令連線後、退避到期時、繫結讓相依的操作可以執行時，以及延後的操作所需的資料夾列出之後執行。
/// </para>
/// </remarks>
public sealed partial class AccountSyncActor
{
    /// <summary>
    /// 執行現在可以執行的操作：先核對送出中的，再依建立的順序送出等待中的，直到沒有為止。
    /// 這一次中每個操作最多處理一次；失敗後要重試的等退避到期或重新連線之後的下一次。
    /// </summary>
    /// <returns>這一次有沒有執行任何操作（有的話命令連線上開啟的資料夾已經改變）。</returns>
    private async Task<bool> RunOperationsAsync()
    {
        // 每一次都清空：呼叫端以它判斷目前的一輪是不是被這些操作同步過，上一次的結果不能留下來
        _operationSyncedFolders.Clear();

        // 還沒列出資料夾時無法把操作的資料夾對應到路徑；要求留著，列出之後的步驟之間再執行
        if (_deps.Operations is not { } log || _command is null || _folders is null || !TakeOperationWork())
        {
            return false;
        }

        // 還原後的暫停中不送出任何操作：要求已經取走，所以不會反覆喚醒；解除時再喚醒
        if (_deps.RestoreHold?.IsHeld == true)
        {
            _operationsDueAt = null;
            return false;
        }

        var handled = new HashSet<long>();
        bool ran = false;
        while (!_stop.IsCancellationRequested)
        {
            OperationWork? work = await NextOperationAsync(log, handled);
            if (work is null)
            {
                break;
            }

            handled.Add(work.Operation.Id);
            ran = true;
            await RunOneOperationAsync(log, work);
        }

        _operationsDueAt = await NextAttemptAtAsync();
        return ran;
    }

    /// <summary>
    /// 日誌裡有沒有要處理的東西：有新的意圖寫入或其他喚醒，或退避中的操作到了重試的時間。
    /// 沒有時不查詢資料庫，同步的每個步驟之間才不會為了檢查而多一次交易。
    /// </summary>
    private bool TakeOperationWork()
    {
        lock (_gate)
        {
            if (_operationsPending)
            {
                _operationsPending = false;
                return true;
            }
        }

        return _operationsDueAt is { } due && Now >= due;
    }

    /// <summary>請執行者在下一個步驟之間查看日誌；沒有操作日誌的環境不做任何事。</summary>
    private void WakeOperations()
    {
        if (_deps.Operations is not null)
        {
            Request(() => _operationsPending = true);
        }
    }

    /// <summary>
    /// 下一個要處理的操作與執行它需要的本機事實，在同一個交易中讀出：先是退避已到期、這一次還沒處理過的送出中操作，
    /// 再是可以執行的操作。資料夾還不在列出的結果中的操作這一次略過（並排定列出資料夾）；都沒有時為 <see langword="null"/>。
    /// </summary>
    /// <remarks>
    /// 略過一個操作不會打亂同一封郵件的順序：日誌只把「目標郵件沒有更早的未結束操作」的操作列為可以執行。
    /// </remarks>
    private Task<OperationWork?> NextOperationAsync(OperationLog log, HashSet<long> handled) =>
        _deps.Writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction =>
            {
                DateTimeOffset now = Now;
                IEnumerable<LoggedOperation> candidates = log.ReadSending(transaction, _account)
                    .Where(operation => operation.NextAttemptAt is not { } at || at <= now)
                    .Concat(log.ReadRunnable(transaction, _account));
                foreach (LoggedOperation operation in candidates)
                {
                    if (handled.Contains(operation.Id))
                    {
                        continue;
                    }

                    if (Describe(transaction, operation) is { } work)
                    {
                        return work;
                    }

                    handled.Add(operation.Id);
                }

                return null;
            },
            CancellationToken.None);

    /// <summary>
    /// 讀出一個操作的資料夾、目的地、標籤與目標副本是否還在已確認狀態中。
    /// 資料夾、目的地或標籤不在目前列出的結果中時為 <see langword="null"/>，並排定列出資料夾、列出之後再喚醒。
    /// </summary>
    private OperationWork? Describe(IWriteTransaction transaction, LoggedOperation operation)
    {
        if (operation.Folder is not { } folderId || FolderById(folderId) is not { } folder)
        {
            return DeferUntilListing();
        }

        SyncFolder? destination = null;
        if (operation.Kind == OperationKind.Move)
        {
            if (operation.Destination is not { } destinationId || FolderById(destinationId) is not { } found)
            {
                return DeferUntilListing();
            }

            destination = found;
        }

        string? label = null;
        if (operation.Kind == OperationKind.SetLabel)
        {
            if (operation.Label is not { } labelId || LabelValue(transaction, labelId) is not { } value)
            {
                return DeferUntilListing();
            }

            label = value;
        }

        uint[] all = [.. operation.Targets.Where(t => t.Uid is > 0).Select(t => (uint)t.Uid!.Value).Distinct().Order()];
        HashSet<long> present = [.. transaction.Query(
            """
            SELECT uid FROM placement
            WHERE folder_id = @folder AND uid_validity = @epoch AND uid IN (SELECT value FROM json_each(@uids))
            """,
            r => r.GetInt64(0),
            ("@folder", folder.Id.Value),
            ("@epoch", operation.Epoch),
            ("@uids", MailSql.JsonArray(all.Select(uid => (long)uid))))];
        return new OperationWork
        {
            Operation = operation,
            Folder = folder,
            Destination = destination,
            Label = label,
            AllUids = all,
            PresentUids = [.. all.Where(uid => present.Contains(uid))],
            Skipped = operation.Targets
                .Where(t => t.Uid is not { } uid || !present.Contains(uid))
                .ToDictionary(t => t.Id, _ => TargetOutcome.Skipped),
            Started = _time.GetTimestamp(),
        };
    }

    private OperationWork? DeferUntilListing()
    {
        _listingDue = true;
        _operationsAwaitListing = true;
        return null;
    }

    /// <summary>設定標籤送往伺服器的值；標籤已不存在時為 <see langword="null"/>。</summary>
    private static string? LabelValue(IWriteTransaction transaction, FolderId label) =>
        transaction.Query(
                "SELECT path, role FROM folder WHERE id = @id",
                r => (Path: r.GetString(0), Role: r.GetString(1)),
                ("@id", label.Value))
            .Select(row => GmailLabel.StoreValue(row.Path, inbox: row.Role == MailSql.Name(CollectionRole.Inbox)))
            .FirstOrDefault();

    /// <summary>執行一個操作並記錄結果；命令的失敗交給失敗政策。</summary>
    private async Task RunOneOperationAsync(OperationLog log, OperationWork work)
    {
        try
        {
            OperationResult result = await ExecuteOperationAsync(log, work);
            double elapsed = Elapsed(work);
            OperationRan(
                _logger,
                _account.Value,
                work.Operation.Id,
                work.Operation.Kind,
                work.Folder.Id.Value,
                work.Operation.Targets.Count,
                result.State,
                result.Skipped,
                elapsed);
        }
        catch (MailErrorException exception)
        {
            await HandleOperationFailureAsync(log, work, exception);
        }
    }

    /// <summary>
    /// 依失敗政策處理一個命令的失敗：維持原狀並讓帳號離線、退避重試、換連線重試，或讓操作失敗。
    /// 命令失敗時連線也已中斷的，處理之後交給帳號重新連線，不在失效的連線上送出下一個命令。
    /// </summary>
    private async Task HandleOperationFailureAsync(OperationLog log, OperationWork work, MailErrorException exception)
    {
        LoggedOperation operation = work.Operation;
        OperationFailureDecision decision = OperationFailurePolicy.Decide(exception.Error, operation.Attempts);
        switch (decision.Action)
        {
            case OperationFailureAction.LeavePending:
                // 不計入操作的失敗：只記下錯誤供活動明細說明，不增加嘗試次數；送出中的操作維持送出中，重新連線之後先核對
                LogFailure(work, decision);
                await WriteAsync(transaction => log.RecordError(transaction, operation.Id, decision.Failure));
                throw new AccountFailureException(exception.Error, _currentCommandStale, exception);

            case OperationFailureAction.RetryWithBackoff:
                LogFailure(work, decision);
                DateTimeOffset next = Now + SyncBackoff.Account(operation.Attempts + 1, _deps.Random());
                await WriteAsync(transaction => log.RecordAttempt(transaction, operation.Id, next, decision.Failure));
                break;

            case OperationFailureAction.RetryOnNewConnection:
                // 建立新連線會喚醒下一次的執行，這個操作在那裡重試
                LogFailure(work, decision);
                await WriteAsync(transaction => log.RecordAttempt(transaction, operation.Id, null, decision.Failure));
                await DisposeCommandAsync();
                await EnsureConnectedAsync();
                return;

            default:
                await FailAsync(log, work, decision);
                break;
        }

        if (_command is not { IsConnected: true })
        {
            throw new AccountFailureException(exception.Error, _currentCommandStale, exception);
        }
    }

    /// <summary>送出一個操作的命令並寫入結果。</summary>
    private async Task<OperationResult> ExecuteOperationAsync(OperationLog log, OperationWork work)
    {
        LoggedOperation operation = work.Operation;
        bool verifying = operation.State == OperationState.Sending;
        if (UnsupportedReason(operation.Kind, work.Folder) is { } unsupported)
        {
            await FailAsync(log, work, OperationFailurePolicy.NotSupported(unsupported));
            return OperationResult.Failed;
        }

        if (!await OpenSourceAsync(log, work, verifying))
        {
            return OperationResult.Failed;
        }

        switch (operation.Kind)
        {
            case OperationKind.SetFlag:
                if (work.PresentUids.Length > 0)
                {
                    await OperationCommandAsync((session, ct) => StoreAsync(session, work.PresentUids, operation.Flag!.Value, operation.Value!.Value, ct));
                }

                return await FinishAsync(log, work);

            case OperationKind.SetLabel:
                if (work.PresentUids.Length > 0)
                {
                    await OperationCommandAsync((session, ct) => session.StoreLabelAsync(work.PresentUids, work.Label!, operation.Value!.Value, ct));
                }

                return await FinishAsync(log, work);

            case OperationKind.Expunge:
                // 結果不明時重做：標記刪除與只清除這些 UID 都是冪等的
                if (work.PresentUids.Length > 0)
                {
                    await BeginSendingAsync(log, work, verifying, null);
                    await OperationCommandAsync((session, ct) => session.StoreFlagAsync(work.PresentUids, ImapFlagSet.Deleted, true, ct));
                    await OperationCommandAsync((session, ct) => session.ExpungeAsync(work.PresentUids, ct));
                    await ApplyUnsolicitedChangesAsync();
                }

                return await FinishAsync(log, work);

            case OperationKind.EmptyFolder:
                return await EmptyFolderAsync(log, work, verifying);

            default:
                return verifying ? await VerifyMoveAsync(log, work) : await MoveAsync(log, work);
        }
    }

    /// <summary>
    /// 以 SELECT 開啟操作的資料夾，並檢查伺服器的 UIDVALIDITY 等於操作記錄的世代；
    /// 不相等時操作失敗（已經送出過命令的是「結果不明，而且資料夾已被重建」），不送出任何命令。
    /// </summary>
    private async Task<bool> OpenSourceAsync(OperationLog log, OperationWork work, bool verifying)
    {
        uint epoch = await OpenForWritingAsync(work.Folder);
        if (epoch == work.Operation.Epoch)
        {
            return true;
        }

        await FailAsync(
            log,
            work,
            verifying ? OperationFailurePolicy.UnknownResultAfterFolderRecreated : OperationFailurePolicy.FolderRecreated);
        return false;
    }

    /// <summary>
    /// 清空資料夾：以操作記錄的上界為範圍標記刪除再清除；之後才到達的郵件（UID 大於上界）不受影響。
    /// 伺服器沒有 UIDPLUS 時送出一般 EXPUNGE，這是使用者確認過、唯一允許的情形。結果不明時重做。
    /// </summary>
    private async Task<OperationResult> EmptyFolderAsync(OperationLog log, OperationWork work, bool verifying)
    {
        if (work.Operation.ThroughUid is not { } through || through < 1)
        {
            return await FinishAsync(log, work);
        }

        var range = new UidRange(1, (uint)through);
        await BeginSendingAsync(log, work, verifying, null);
        await OperationCommandAsync((session, ct) => session.StoreFlagAsync(range, ImapFlagSet.Deleted, true, ct));
        if (_command!.Capabilities.UidPlus)
        {
            await OperationCommandAsync((session, ct) => session.ExpungeAsync(range, ct));
        }
        else
        {
            await OperationCommandAsync((session, ct) => session.ExpungeAllAsync(ct));
        }

        await ApplyUnsolicitedChangesAsync();
        return await FinishAsync(log, work);
    }

    /// <summary>
    /// 搬移：記下目的地的 UIDNEXT 並改為送出中，然後才送出命令；完成後離開來源、以目的資料夾的新郵件步驟繫結。
    /// 目標副本都已不存在時不送出任何命令。
    /// </summary>
    private async Task<OperationResult> MoveAsync(OperationLog log, OperationWork work)
    {
        if (work.PresentUids.Length == 0)
        {
            return await LeaveSourceAsync(log, work, work.Skipped, anyMoved: false);
        }

        long uidNext = await DestinationUidNextAsync(work.Destination!);
        await BeginSendingAsync(log, work, verifying: false, uidNext);
        await SendMoveAsync(log, work, work.PresentUids);
        await ApplyUnsolicitedChangesAsync();
        return await LeaveSourceAsync(log, work, work.Skipped, anyMoved: true);
    }

    /// <summary>
    /// 核對一個送出中的搬移：以 <c>UID SEARCH UID</c> 判斷哪些目標仍在來源、以目的資料夾的新郵件步驟與識別鍵判斷哪些已在目的地，
    /// 然後只重做沒有完成的、只對完成了複製的標記刪除並清除，不再重複複製；兩邊都找不到的略過。
    /// </summary>
    private async Task<OperationResult> VerifyMoveAsync(OperationLog log, OperationWork work)
    {
        LoggedOperation operation = work.Operation;
        IReadOnlyList<uint> inSource = work.AllUids.Length == 0
            ? []
            : await OperationCommandAsync((session, ct) => session.SearchExistingAsync(work.AllUids, ct));
        var stillThere = new HashSet<uint>(inSource);

        IReadOnlySet<long> arrived;
        bool sourceOpen = true;
        if (operation.Progress is not null)
        {
            // 複製已經記錄完成，所以每一個目標都已經在目的地；只剩來源要清掉
            arrived = new HashSet<long>(operation.Targets.Select(t => t.Id));
        }
        else
        {
            await SyncDestinationForVerificationAsync(work.Destination!);
            arrived = await ArrivedInDestinationAsync(work);
            sourceOpen = false;
        }

        var skipped = new Dictionary<long, TargetOutcome>();
        var redo = new List<uint>();
        var finish = new List<uint>();
        foreach (LoggedTarget target in operation.Targets)
        {
            if (target.Uid is not { } value)
            {
                skipped[target.Id] = TargetOutcome.Skipped;
                continue;
            }

            bool source = stillThere.Contains((uint)value);
            bool destination = arrived.Contains(target.Id);
            if (source && !destination)
            {
                redo.Add((uint)value);
            }
            else if (source)
            {
                finish.Add((uint)value);
            }
            else if (!destination)
            {
                skipped[target.Id] = TargetOutcome.Skipped;
            }
        }

        if (finish.Count > 0 && !_command!.Capabilities.UidPlus)
        {
            await FailAsync(log, work, OperationFailurePolicy.NotSupported("UIDPLUS"));
            return OperationResult.Failed;
        }

        // 同步目的地之後命令連線開著別的資料夾：重做之前回到來源，並再確認一次世代
        if ((redo.Count > 0 || finish.Count > 0) && !sourceOpen && !await OpenSourceAsync(log, work, verifying: true))
        {
            return OperationResult.Failed;
        }

        if (redo.Count > 0)
        {
            await SendMoveAsync(log, work, redo);
        }

        if (finish.Count > 0)
        {
            await OperationCommandAsync((session, ct) => session.StoreFlagAsync(finish, ImapFlagSet.Deleted, true, ct));
            await OperationCommandAsync((session, ct) => session.ExpungeAsync(finish, ct));
        }

        await ApplyUnsolicitedChangesAsync();
        return await LeaveSourceAsync(log, work, skipped, anyMoved: skipped.Count < operation.Targets.Count);
    }

    /// <summary>
    /// 送出搬移的命令：有 MOVE 就一個命令；否則複製、標記刪除、只清除這些 UID，每一步完成後記錄進度，
    /// 重新開始時核對從下一步繼續，不再重複複製。
    /// </summary>
    private async Task SendMoveAsync(OperationLog log, OperationWork work, IReadOnlyList<uint> uids)
    {
        long id = work.Operation.Id;
        string destination = work.Destination!.Path;
        if (_command!.Capabilities.Move)
        {
            await OperationCommandAsync((session, ct) => session.MoveAsync(uids, destination, ct));
            return;
        }

        await OperationCommandAsync((session, ct) => session.CopyAsync(uids, destination, ct));
        await WriteAsync(transaction => log.RecordProgress(transaction, id, MoveProgress.Copied));
        await OperationCommandAsync((session, ct) => session.StoreFlagAsync(uids, ImapFlagSet.Deleted, true, ct));
        await WriteAsync(transaction => log.RecordProgress(transaction, id, MoveProgress.Marked));
        await OperationCommandAsync((session, ct) => session.ExpungeAsync(uids, ct));
    }

    /// <summary>
    /// 搬移在伺服器上完成：改為等待目的地，接著立即對目的資料夾做一次新郵件步驟以繫結。
    /// 沒有任何目標真的被搬移時，目的地不會出現新的副本、它的 UIDNEXT 也不會前進，所以直接以空的繫結完成。
    /// </summary>
    private async Task<OperationResult> LeaveSourceAsync(OperationLog log, OperationWork work, Dictionary<long, TargetOutcome> skipped, bool anyMoved)
    {
        long id = work.Operation.Id;
        if (!anyMoved)
        {
            await WriteAsync(transaction =>
            {
                log.MoveLeftSource(transaction, id, skipped);
                log.BindMove(transaction, id, new Dictionary<MessageId, IReadOnlyList<BoundCopy>>());
            });
            return new OperationResult(OperationState.Done, skipped.Count);
        }

        await WriteAsync(transaction => log.MoveLeftSource(transaction, id, skipped));
        await SyncFolderForOperationsAsync(work.Destination!);
        return new OperationResult(OperationState.AwaitingDestination, skipped.Count);
    }

    /// <summary>送出非冪等的命令之前先改為送出中並寫入核對資料；已經在送出中（核對後重做）時不重複。</summary>
    private Task BeginSendingAsync(OperationLog log, OperationWork work, bool verifying, long? destinationUidNext) =>
        verifying
            ? Task.CompletedTask
            : WriteAsync(transaction => log.BeginSending(transaction, work.Operation.Id, destinationUidNext));

    /// <summary>寫入結果：目標副本已不存在的記為略過，其餘記為已套用，並把效果寫進已確認狀態。</summary>
    private async Task<OperationResult> FinishAsync(OperationLog log, OperationWork work)
    {
        await WriteAsync(transaction => log.Complete(transaction, work.Operation.Id, work.Skipped));
        return new OperationResult(OperationState.Done, work.Skipped.Count);
    }

    /// <summary>讓操作失敗（需要使用者處理）並記錄原因；資料夾不存在時排定列出資料夾。</summary>
    private async Task FailAsync(OperationLog log, OperationWork work, OperationFailureDecision decision)
    {
        if (decision.ListFolders)
        {
            _listingDue = true;
        }

        await WriteAsync(transaction => log.Fail(transaction, work.Operation.Id, decision.Failure));
        LogFailure(work, decision);
    }

    /// <summary>送出搬移之前目的資料夾的 UIDNEXT；伺服器沒有回報時以本機檢查點的值代替。</summary>
    private async Task<long> DestinationUidNextAsync(SyncFolder destination)
    {
        IReadOnlyList<FolderStatus> statuses = await OperationCommandAsync((session, ct) => session.GetStatusAsync([destination.Path], ct));
        FolderStatus status = statuses[0];
        if (status.Error is { } error)
        {
            throw new MailErrorException(error);
        }

        SyncCheckpoint? checkpoint = await _checkpoints.ReadAsync(destination.Id, _abort);
        long fromServer = status.State?.UidNext ?? 0;
        return Math.Max(Math.Max(fromServer, checkpoint?.UidNext ?? 0), 1);
    }

    /// <summary>
    /// 已經到達目的資料夾的目標：目的地的新副本（以識別鍵對應，UID 不小於送出前記錄的 UIDNEXT）與目標依繫結的規則配對，
    /// 同一封郵件有多份副本被一起搬移、只到達一部分時，只有配對到的目標算已到達，其餘的重做。
    /// </summary>
    private Task<IReadOnlySet<long>> ArrivedInDestinationAsync(OperationWork work) =>
        _deps.Writer.ExecuteAsync<IReadOnlySet<long>>(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction => new HashSet<long>(
                OperationLog.PairMoved(work.Operation, NewCopies(transaction, work.Destination!.Id, work.Operation)).Keys),
            CancellationToken.None);

    /// <summary>為了操作而同步一個資料夾（搬移的繫結）；成功的新郵件步驟結束時會繫結等待中的搬移，失敗時等它下一次成功的步驟。</summary>
    private async Task SyncFolderForOperationsAsync(SyncFolder folder)
    {
        _operationSyncedFolders.Add(folder.Id);
        await RunFolderAsync(folder, SyncPass.Quick, null);
    }

    /// <summary>
    /// 核對搬移時同步目的資料夾。這一步沒有成功就無法判斷哪些目標已經到達，重做可能複製第二份，
    /// 所以資料夾層級的失敗以命令的失敗交給操作的失敗政策（操作維持送出中，之後再核對），不當成「沒有到達」。
    /// </summary>
    private async Task SyncDestinationForVerificationAsync(SyncFolder destination)
    {
        _operationSyncedFolders.Add(destination.Id);
        try
        {
            await RunFolderRoundAsync(destination, SyncPass.Quick, null);
        }
        catch (FolderFailureException failure)
        {
            throw new MailErrorException(failure.Error, failure);
        }

        await BindPendingMovesAsync(destination.Id);
    }

    /// <summary>
    /// 一個資料夾剛完成新郵件步驟：把等著在它繫結的搬移繫結起來——移除來源副本、記下每個目標繫結到的副本、
    /// 操作完成，並填上相依操作的世代與 UID。已同步範圍還沒涵蓋記錄的 UIDNEXT 之後時這一次不繫結，等下一次成功的步驟。
    /// </summary>
    private async Task BindPendingMovesAsync(FolderId destination)
    {
        if (_deps.Operations is not { } log)
        {
            return;
        }

        // 大部分的步驟沒有等著繫結的搬移：先以唯讀連線確認，每個資料夾每一輪才不會多一個寫入交易
        bool waiting = await _deps.Reader.ReadAsync(
            (connection, transaction) => connection.ExecuteScalar<long>(
                $"""
                SELECT EXISTS (
                    SELECT 1 FROM operation
                    WHERE account_id = @Account AND state = '{OperationSql.AwaitingDestination}' AND destination_id = @Folder)
                """,
                new { Account = _account.Value, Folder = destination.Value },
                transaction) != 0,
            _abort);
        if (!waiting)
        {
            return;
        }

        List<(long Operation, int Targets, int Bound)> bound = await _deps.Writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction =>
            {
                var done = new List<(long, int, int)>();
                if (SyncCheckpointStore.Read(transaction, destination) is not { } checkpoint)
                {
                    return done;
                }

                List<long> waitingIds = transaction.Query(
                    $"""
                    SELECT id FROM operation
                    WHERE account_id = @account AND destination_id = @folder AND state = '{OperationSql.AwaitingDestination}'
                    ORDER BY id
                    """,
                    r => r.GetInt64(0),
                    ("@account", _account.Value),
                    ("@folder", destination.Value));
                foreach (long id in waitingIds)
                {
                    if (log.Read(transaction, id) is not { } operation)
                    {
                        continue;
                    }

                    // 目的地的 UIDNEXT 還沒越過送出前記錄的值，或已同步範圍沒有涵蓋它：新的副本還沒同步進來
                    long uidNext = operation.DestinationUidNext ?? 1;
                    if (checkpoint.SyncedMinUid > uidNext || checkpoint.UidNext <= uidNext)
                    {
                        continue;
                    }

                    int boundTargets = log.BindMove(transaction, id, NewCopies(transaction, destination, operation));
                    done.Add((id, operation.Targets.Count, boundTargets));
                }

                return done;
            },
            CancellationToken.None);
        foreach ((long operation, int targets, int boundTargets) in bound)
        {
            MoveBound(_logger, _account.Value, operation, destination.Value, targets, boundTargets);
        }

        // 繫結讓相依的操作得到世代與 UID，它們因此變成可以執行
        if (bound.Count > 0)
        {
            WakeOperations();
        }
    }

    /// <summary>
    /// 目的資料夾中屬於目標郵件、UID 不小於記錄的 UIDNEXT 的副本，每封郵件依 UID 排序。
    /// 同一封郵件有多份副本被一起搬走時，目的地也有多份，由日誌逐一配對給它們的目標。
    /// </summary>
    private static Dictionary<MessageId, IReadOnlyList<BoundCopy>> NewCopies(IWriteTransaction transaction, FolderId destination, LoggedOperation operation)
    {
        if (SyncCheckpointStore.Read(transaction, destination) is not { } checkpoint)
        {
            return [];
        }

        long uidNext = operation.DestinationUidNext ?? 1;
        return transaction.Query(
                """
                SELECT message_id, uid FROM placement
                WHERE folder_id = @folder AND uid_validity = @epoch AND uid >= @uidNext
                  AND message_id IN (SELECT value FROM json_each(@messages))
                ORDER BY message_id, uid
                """,
                r => (Message: new MessageId(r.GetInt64(0)), Copy: new BoundCopy(checkpoint.UidValidity, r.GetInt64(1))),
                ("@folder", destination.Value),
                ("@epoch", (long)checkpoint.UidValidity),
                ("@uidNext", uidNext),
                ("@messages", MailSql.JsonArray(operation.Targets.Select(t => t.Message.Value).Distinct())))
            .GroupBy(row => row.Message, row => row.Copy)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<BoundCopy>)[.. group]);
    }

    /// <summary>以 SELECT 開啟資料夾，記下這條連線開啟它的世代與開啟的方式；已經以讀寫開啟時沿用。</summary>
    private async Task<uint> OpenForWritingAsync(SyncFolder folder)
    {
        if (_command!.OpenedForWriting
            && string.Equals(_command.ExaminedFolder, folder.Path, StringComparison.Ordinal)
            && _openedValidity.TryGetValue(folder.Path, out OpenedFolder opened)
            && opened.Writable)
        {
            return opened.UidValidity;
        }

        FolderServerState state = await OperationCommandAsync((session, ct) => session.SelectAsync(folder.Path, ct));
        _openedValidity[folder.Path] = new OpenedFolder(state.UidValidity, Writable: true);
        await ApplyUnsolicitedChangesAsync();
        return state.UidValidity;
    }

    /// <summary>
    /// 在命令連線上送出一個操作的命令。失敗以 <see cref="MailErrorException"/> 原樣交給失敗政策，
    /// 由它決定是操作的失敗還是帳號的狀態。
    /// </summary>
    private async Task<T> OperationCommandAsync<T>(Func<ImapSession, CancellationToken, Task<T>> command)
    {
        ImapSession session = _command ?? throw new InvalidOperationException("The command connection is not established.");
        _currentCommandStale = _time.GetElapsedTime(_lastActivity) > StaleConnectionAge;
        try
        {
            return await command(session, _abort);
        }
        finally
        {
            _lastActivity = _time.GetTimestamp();
        }
    }

    private async Task OperationCommandAsync(Func<ImapSession, CancellationToken, Task> command) =>
        await OperationCommandAsync<bool>(async (session, ct) =>
        {
            await command(session, ct);
            return true;
        });

    private Task WriteAsync(Action<IWriteTransaction> work) =>
        _deps.Writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, work, CancellationToken.None);

    /// <summary>
    /// 退避中的操作（等待中或送出中）下次可以嘗試的時間；沒有時為 <see langword="null"/>。只看還沒到的時間：
    /// 已經過了時間卻仍然沒有被執行的操作，是被同一封郵件更早的操作擋住的，等它解決時會另外喚醒迴圈。
    /// </summary>
    private Task<DateTimeOffset?> NextAttemptAtAsync() =>
        _deps.Reader.ReadAsync<DateTimeOffset?>(
            (connection, transaction) => connection.ExecuteScalar<long?>(
                $"""
                SELECT min(next_attempt_at) FROM operation
                WHERE account_id = @Account AND state IN ('{OperationSql.Pending}', '{OperationSql.Sending}') AND next_attempt_at > @Now
                """,
                new { Account = _account.Value, Now = Now.ToUnixTimeMilliseconds() },
                transaction) is { } next
                ? DateTimeOffset.FromUnixTimeMilliseconds(next)
                : null,
            _abort);

    /// <summary>本機操作的提交：這個帳號有郵件被動到時喚醒迴圈，讓剛寫入的意圖立即送出。</summary>
    private void LocalChangeCommitted(ChangeSet changes)
    {
        if (changes.Origin != ChangeOrigin.LocalAction)
        {
            return;
        }

        if (!changes.Messages.Any(message => message.Account == _account) && !changes.Threads.Any(thread => thread.Account == _account))
        {
            return;
        }

        WakeOperations();
    }

    /// <summary>伺服器缺少安全完成這個操作所需的擴充時的說明；可以執行時為 <see langword="null"/>。</summary>
    /// <remarks>
    /// Gmail 的所有郵件上標記刪除再清除會把郵件從整個帳號刪除，所以那裡不送出任何清除：
    /// 從所有郵件搬出只能以 MOVE 一步完成，永久刪除與清空資料夾不在所有郵件上執行。
    /// </remarks>
    private string? UnsupportedReason(OperationKind kind, SyncFolder folder)
    {
        ServerCapabilities capabilities = _command!.Capabilities;
        bool allMail = folder.Role == CollectionRole.All;
        return kind switch
        {
            OperationKind.Move when !capabilities.Move && !capabilities.UidPlus => "MOVE or UIDPLUS",
            OperationKind.Move when allMail && !capabilities.Move => "MOVE",
            OperationKind.Expunge or OperationKind.EmptyFolder when allMail => "EXPUNGE in All Mail",
            OperationKind.Expunge when !capabilities.UidPlus => "UIDPLUS",
            _ => null,
        };
    }

    private void LogFailure(OperationWork work, OperationFailureDecision decision)
    {
        double elapsed = Elapsed(work);
        OperationFailed(
            _logger,
            _account.Value,
            work.Operation.Id,
            work.Operation.Kind,
            work.Folder.Id.Value,
            work.Operation.Targets.Count,
            decision.Failure.Category,
            decision.Failure.Reason,
            decision.Failure.Code,
            decision.Action,
            elapsed);
    }

    private double Elapsed(OperationWork work) => _time.GetElapsedTime(work.Started).TotalMilliseconds;

    /// <summary>已轉寄是關鍵字 <c>$Forwarded</c> 而不是系統旗標，以關鍵字的命令送出；其他是系統旗標。</summary>
    private static Task StoreAsync(ImapSession session, uint[] uids, MailFlagKind flag, bool value, CancellationToken cancellationToken) => flag switch
    {
        MailFlagKind.Seen => session.StoreFlagAsync(uids, ImapFlagSet.Seen, value, cancellationToken),
        MailFlagKind.Flagged => session.StoreFlagAsync(uids, ImapFlagSet.Flagged, value, cancellationToken),
        MailFlagKind.Answered => session.StoreFlagAsync(uids, ImapFlagSet.Answered, value, cancellationToken),
        MailFlagKind.Forwarded => session.StoreKeywordAsync(uids, ImapSession.ForwardedKeyword, value, cancellationToken),
        _ => throw new ArgumentOutOfRangeException(nameof(flag), flag, null),
    };

    private SyncFolder? FolderById(FolderId folder) => _folders?.FirstOrDefault(candidate => candidate.Id == folder);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId}: operation {OperationId} {Kind} on folder {FolderId} with {Targets} target(s) ended {Result} ({Skipped} skipped) in {ElapsedMilliseconds:0} ms")]
    private static partial void OperationRan(ILogger logger, long accountId, long operationId, OperationKind kind, long folderId, int targets, OperationState result, int skipped, double elapsedMilliseconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account {AccountId}: operation {OperationId} {Kind} on folder {FolderId} with {Targets} target(s) failed: {Category}/{Reason} ({Code}); handled as {Action} after {ElapsedMilliseconds:0} ms")]
    private static partial void OperationFailed(ILogger logger, long accountId, long operationId, OperationKind kind, long folderId, int targets, string category, string reason, string? code, OperationFailureAction action, double elapsedMilliseconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId}: move {OperationId} bound {Bound} of {Targets} target(s) in folder {FolderId}")]
    private static partial void MoveBound(ILogger logger, long accountId, long operationId, long folderId, int targets, int bound);

    /// <summary>一個操作處理完的狀態與略過的目標數，供日誌記錄。</summary>
    private readonly record struct OperationResult(OperationState State, int Skipped)
    {
        public static OperationResult Failed => new(OperationState.Failed, 0);
    }

    /// <summary>一個待執行的操作與執行它需要的本機事實，在同一個交易中讀出。</summary>
    private sealed record OperationWork
    {
        public required LoggedOperation Operation { get; init; }

        /// <summary>送出命令的資料夾。</summary>
        public required SyncFolder Folder { get; init; }

        /// <summary>搬移的目的資料夾。</summary>
        public SyncFolder? Destination { get; init; }

        /// <summary>設定標籤送往伺服器的值。</summary>
        public string? Label { get; init; }

        /// <summary>所有有 UID 的目標；核對時以伺服器上的實際狀態為準，所以不看本機還有沒有副本。</summary>
        public required uint[] AllUids { get; init; }

        /// <summary>已確認狀態中還存在的目標副本；只對它們送出命令。</summary>
        public required uint[] PresentUids { get; init; }

        /// <summary>副本已不存在、不送出命令的目標。</summary>
        public required Dictionary<long, TargetOutcome> Skipped { get; init; }

        /// <summary>開始處理的時間戳記，計算耗時用。</summary>
        public required long Started { get; init; }
    }
}
