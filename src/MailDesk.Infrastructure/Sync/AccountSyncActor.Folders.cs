using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sync;

/// <summary>一個資料夾的一輪：規劃、開啟、執行步驟、套用與寫入。</summary>
public sealed partial class AccountSyncActor
{
    /// <summary>
    /// 處理一個資料夾，含資料夾層級的錯誤處理：伺服器錯誤依退避重試 3 次、協定錯誤換一條新連線重試 1 次，之後與其他資料夾層級的錯誤
    /// 一樣讓這個資料夾在這一輪中略過、依資料夾的退避再試（資料夾不存在時也排定列出資料夾）；帳號狀態不變。
    /// 網路類與伺服器暫時性的錯誤升級為帳號層級。
    /// </summary>
    /// <returns>這個資料夾還有回補或到期的核對（完整的一輪結束後下一輪立即開始）。</returns>
    private async Task<bool> RunFolderAsync(SyncFolder folder, SyncPass pass, FolderServerState? listedStatus)
    {
        FolderSyncState state = StateOf(folder.Id);
        int serverRetries = 0;
        bool protocolRetried = false;
        FolderServerState? status = listedStatus;
        while (true)
        {
            try
            {
                bool moreWork = await RunFolderRoundAsync(folder, pass, status);

                // 這個資料夾剛完成一次成功的新郵件步驟：等著在這裡繫結的搬移現在可以繫結
                await BindPendingMovesAsync(folder.Id);

                // 寄出類工作依同步寫入的已確認狀態判斷（例如草稿資料夾中其他用戶端的修改），由它們決定要不要重新檢查
                NotifyFolderSynced(folder.Id);
                if (state.Failures > 0)
                {
                    state.Failures = 0;
                    state.RetryAt = null;
                    Republish();
                }

                return moreWork;
            }
            catch (FolderFailureException failure)
            {
                // 重試時重新取得伺服器的狀態
                status = null;
                FailureHandling handling = SyncFailurePolicy.Classify(failure.Error, FailureScope.Folder);
                if (handling == FailureHandling.Backoff)
                {
                    throw new AccountFailureException(failure.Error, staleConnection: false, failure);
                }

                if (handling == FailureHandling.RetryWithBackoff && ++serverRetries <= SyncFailurePolicy.ServerFailureRetries)
                {
                    FolderRetrying(_logger, _account.Value, folder.Id.Value, failure.Error.Category, failure.Error.Reason, failure.Error.Diagnostic);
                    await DelayAsync(SyncBackoff.Account(serverRetries, _deps.Random()));
                    continue;
                }

                if (handling == FailureHandling.RetryOnNewConnection && !protocolRetried)
                {
                    protocolRetried = true;
                    FolderRetrying(_logger, _account.Value, folder.Id.Value, failure.Error.Category, failure.Error.Reason, failure.Error.Diagnostic);
                    await DisposeCommandAsync();
                    await EnsureConnectedAsync();
                    continue;
                }

                if (failure.Error.Reason == MailErrorReason.FolderMissing)
                {
                    _listingDue = true;
                }

                state.Failures++;
                state.RetryAt = Now + SyncBackoff.Folder(state.Failures);
                FolderFailed(_logger, _account.Value, folder.Id.Value, failure.Error.Category, failure.Error.Reason, failure.Error.Diagnostic, state.Failures, state.RetryAt.Value);
                Republish();
                return false;
            }
        }
    }

    /// <summary>
    /// 一個資料夾的一輪：取得伺服器狀態與本機事實，以規劃器開始一輪，依序執行步驟。完整的一輪在步驟之間處理較優先的工作，
    /// 其中有同一個資料夾的快速同步時捨棄這一輪（下一輪立即開始）。
    /// </summary>
    /// <returns>這個資料夾還有回補或到期的核對，或這一輪被捨棄。</returns>
    private async Task<bool> RunFolderRoundAsync(SyncFolder folder, SyncPass pass, FolderServerState? listedStatus)
    {
        FolderSyncState state = StateOf(folder.Id);
        PublishActivity(folder, pass, null, 0, null);
        FolderServerState status = listedStatus ?? await StatusAsync(folder);
        (SyncCheckpoint? checkpoint, LocalFolderFacts facts) = await _checkpoints.ReadForPlanningAsync(folder.Id, _abort);
        FolderRound round = SyncPlanner.StartRound(new FolderRoundInput
        {
            Checkpoint = checkpoint,
            Server = status,
            Capabilities = _command!.Capabilities,
            Pass = pass,
            Memory = state.Memory ?? FolderScanMemory.AfterStart(_startedAt),
            LocalCopyCount = facts.CopyCount,
            NewestLocalUids = facts.NewestUids,
            HighestLocalUid = facts.HighestUid,
            Now = Now,
        });
        state.Memory = round.Memory;
        bool opened = false;
        long processed = 0;
        while (round.Current is { } step)
        {
            if (pass == SyncPass.Full)
            {
                (bool abandon, bool disturbed) = await ServicePendingWorkAsync(folder);
                if (abandon)
                {
                    return true;
                }

                opened &= !disturbed;
            }

            if (step.RequiresOpenFolder && !opened)
            {
                FolderServerState examined = await ExamineAsync(folder);
                round = round.Opened(examined);
                state.Memory = round.Memory;
                opened = true;
                continue;
            }

            PublishActivity(folder, pass, step.Purpose, processed, processed + RemainingUids(round));
            StepRun run = await ExecuteStepAsync(folder, round, step);
            round = run.Next;
            state.Memory = round.Memory;
            processed += run.Processed;
            await ApplyUnsolicitedChangesAsync();
            if (run.Error is { } error)
            {
                throw Failure(error);
            }
        }

        if (pass == SyncPass.Full && round.CoreStepsCompleted)
        {
            state.LastSuccessfulStart = round.StartedAt;
        }

        return round.HasMoreWork;
    }

    /// <summary>
    /// 完整的一輪中、步驟之間：控制要求與使用者的立即同步中斷這一輪；操作、資料夾命令、寄出類工作、
    /// IDLE 通知（與輪詢）的快速同步、命令連線上的下載與遠端搜尋在這裡執行。
    /// </summary>
    /// <returns>是否捨棄目前資料夾的一輪（有它自己的快速同步），以及命令連線是否被用來開啟其他資料夾。</returns>
    private async Task<(bool Abandon, bool Disturbed)> ServicePendingWorkAsync(SyncFolder current)
    {
        List<string> quick;
        bool downloads;
        lock (_gate)
        {
            if (_syncNowRequested || _resetRequested || _settingsChanged || _connectionsMayBeStale)
            {
                throw new RoundInterruptedException();
            }

            quick = [.. _quickRequests];
            _quickRequests.Clear();
            downloads = _commandDownloads.Count > 0;
        }

        // 每個步驟結束後先執行可以執行的操作與排入的資料夾命令，再繼續同步
        bool ranOperations = await RunOperationsAsync();
        bool abandonForOperations = _operationSyncedFolders.Contains(current.Id);

        // 資料夾命令之後已經重新列出資料夾，這一輪排定的資料夾可能已被更名或刪除：從新的清單重新開始一輪
        if (await RunFolderCommandsAsync())
        {
            lock (_gate)
            {
                _quickRequests.InsertRange(0, quick);
            }

            throw new RoundInterruptedException();
        }

        // 寄出類工作排在操作與資料夾命令之後；它重新列出了資料夾時同樣從新的清單重新開始一輪
        bool ranOutbound = await RunOutboundAsync();
        bool abandonForOutbound = _outboundSyncedFolders.Contains(current.Id);
        if (_outboundListed)
        {
            lock (_gate)
            {
                _quickRequests.InsertRange(0, quick);
            }

            throw new RoundInterruptedException();
        }

        if (_pollInsteadOfIdle && _nextPollAt is { } poll && Now >= poll && IdleFolder() is { } idleFolder && !quick.Contains(idleFolder.Path, StringComparer.Ordinal))
        {
            quick.Add(idleFolder.Path);
        }

        bool abandon = abandonForOperations || abandonForOutbound;
        bool disturbed = ranOperations || ranOutbound;
        foreach (string path in quick)
        {
            if (FolderByPath(path) is not { } folder)
            {
                continue;
            }

            abandon |= folder.Id == current.Id;
            await RunQuickSyncAsync(path);
            disturbed = true;
        }

        if (downloads)
        {
            await RunCommandDownloadsAsync();
            disturbed = true;
        }

        // 遠端搜尋的一件工作（一個命令）；它可能開啟了其他資料夾
        disturbed |= await RunRemoteSearchAsync();
        return (abandon, disturbed);
    }

    /// <summary>執行一個步驟：網路命令、讀出本機副本、以規劃器套用，再把結果與檢查點寫入。</summary>
    private async Task<StepRun> ExecuteStepAsync(SyncFolder folder, FolderRound round, SyncStep step)
    {
        SyncCheckpoint? previous = round.Checkpoint;
        switch (step)
        {
            case ResetGenerationStep reset:
                {
                    StepOutcome outcome = round.Apply(StepResult.Done, LocalCopies.None);
                    int removed = await _deps.Writer.ExecuteAsync(
                        WritePriority.Sync,
                        ChangeOrigin.Sync,
                        transaction =>
                        {
                            var writer = new FolderSyncWriter(_deps.Store, _account, folder.Id, reset.NewCheckpoint.UidValidity, null);
                            int count = writer.RemoveForGenerationReset(transaction, reset.RemoveAllCopies);
                            SyncCheckpointStore.Write(transaction, folder.Id, outcome.Checkpoint);
                            return count;
                        },
                        CancellationToken.None);
                    GenerationReset(_logger, _account.Value, folder.Id.Value, reset.RemoveAllCopies, removed);
                    return new StepRun(outcome.Next, 0, null);
                }

            case FetchFlagsStep flags:
                {
                    FetchResult<FlagSummary> result = await CommandAsync((session, ct) =>
                        flags.Uids is { } uids ? session.FetchFlagsAsync(uids, ct) : session.FetchFlagsAsync(flags.Range, flags.ChangedSince, ct));
                    uint validity = round.Checkpoint!.UidValidity;
                    IReadOnlyList<uint> local = await _checkpoints.ReadLocalUidsAsync(folder.Id, validity, flags.Range, _abort);
                    StepOutcome outcome = round.Apply(
                        StepResult.Fetched([.. result.Items.Select(item => item.Uid)], result.IsComplete, result.Vanished),
                        LocalCopies.Listed(local));
                    HashSet<uint> existing = [.. local];
                    existing.ExceptWith(outcome.RemovedUids);
                    List<WriteUnit> units =
                    [
                        .. result.Items.Where(item => existing.Contains(item.Uid)).Select(item => new WriteUnit(item.Uid, null, null, item)),
                    .. outcome.RemovedUids.Select(uid => new WriteUnit(uid, null, null, null)),
                ];
                    await WriteStepAsync(folder, validity, step.Priority, units, outcome.Checkpoint, previous);
                    return new StepRun(outcome.Next, result.Items.Count, result.Error);
                }

            case FetchSummariesStep summaries:
                {
                    FetchResult<FullMessageSummary> result = await CommandAsync((session, ct) =>
                        summaries.Uids is { } uids ? session.FetchSummariesAsync(uids, ct) : session.FetchSummariesAsync(summaries.Range, ct));
                    uint validity = round.Checkpoint!.UidValidity;
                    LocalCopies local = summaries.LocalCopiesNeeded == LocalCopiesNeeded.Uids
                        ? LocalCopies.Listed(await _checkpoints.ReadLocalUidsAsync(folder.Id, validity, summaries.Range, _abort))
                        : LocalCopies.None;
                    StepOutcome outcome = round.Apply(StepResult.Fetched([.. result.Items.Select(item => item.Uid)], result.IsComplete, result.Vanished), local);

                    // MIME 的對應是純計算，在交易之外完成
                    List<WriteUnit> units =
                    [
                        .. result.Items.Select(item => new WriteUnit(item.Uid, item, IncomingMessageMapper.Map(item), null)),
                    .. outcome.RemovedUids.Select(uid => new WriteUnit(uid, null, null, null)),
                ];

                    // 新到達的郵件：新郵件步驟寫入、而且這一輪開始時資料夾的回補已完成；初次的大量歷史同步因此不會被規則搬動
                    bool arrivals = summaries.Purpose == SyncStepPurpose.NewMessages && previous is { BackfillComplete: true };
                    await WriteStepAsync(folder, validity, step.Priority, units, outcome.Checkpoint, previous, arrivals);
                    return new StepRun(outcome.Next, result.Items.Count, result.Error);
                }

            case SearchUidsStep search:
                {
                    (IReadOnlyList<uint> found, bool complete) = await SearchAsync(search.Range);
                    uint validity = round.Checkpoint!.UidValidity;
                    IReadOnlyList<uint> local = await _checkpoints.ReadLocalUidsAsync(folder.Id, validity, search.Range, _abort);
                    StepOutcome outcome = round.Apply(StepResult.Searched(found, complete), LocalCopies.Listed(local));
                    await WriteStepAsync(folder, validity, step.Priority, [.. outcome.RemovedUids.Select(uid => new WriteUnit(uid, null, null, null))], outcome.Checkpoint, previous);
                    return new StepRun(outcome.Next, 0, null);
                }

            case CountUidsStep count:
                {
                    (int found, bool complete) = await CountAsync(count.Range);
                    uint validity = round.Checkpoint!.UidValidity;
                    int local = await _checkpoints.CountLocalAsync(folder.Id, validity, count.Range, _abort);
                    StepOutcome outcome = round.Apply(StepResult.Counted(found, complete), LocalCopies.Counted(local));
                    await WriteStepAsync(folder, validity, step.Priority, [], outcome.Checkpoint, previous);
                    return new StepRun(outcome.Next, 0, null);
                }

            case ComparePresenceStep compare:
                {
                    uint validity = round.Checkpoint!.UidValidity;
                    int local = await _checkpoints.CountLocalAsync(folder.Id, validity, compare.SyncedRange, _abort);
                    StepOutcome outcome = round.Apply(StepResult.Done, LocalCopies.Counted(local));
                    await WriteStepAsync(folder, validity, step.Priority, [], outcome.Checkpoint, previous);
                    return new StepRun(outcome.Next, 0, null);
                }

            default:
                {
                    // 清除或推進 MODSEQ、寫入核對時間：只寫入檢查點
                    StepOutcome outcome = round.Apply(StepResult.Done, LocalCopies.None);
                    await WriteStepAsync(folder, outcome.Checkpoint.UidValidity, step.Priority, [], outcome.Checkpoint, previous);
                    return new StepRun(outcome.Next, 0, null);
                }
        }
    }

    /// <summary>
    /// 把一個步驟的資料分成以時間決定大小的交易寫入；檢查點與最後一批在同一個交易中。沒有資料而檢查點沒有改變時不寫入。
    /// 新郵件寫入之後記錄 MIME 對應發現的資料問題（郵件識別碼、UID 與原因）。
    /// <paramref name="arrivals"/> 時建立的郵件記為新到達的（<see cref="FolderSyncWriter"/> 的同名參數）。
    /// </summary>
    private async Task WriteStepAsync(
        SyncFolder folder,
        uint uidValidity,
        SyncWritePriority priority,
        IReadOnlyList<WriteUnit> units,
        SyncCheckpoint checkpoint,
        SyncCheckpoint? previous,
        bool arrivals = false)
    {
        if (units.Count == 0 && checkpoint == previous)
        {
            return;
        }

        WritePriority writePriority = priority == SyncWritePriority.Sync ? WritePriority.Sync : WritePriority.Background;
        WriteUnit[] all = [.. units];
        int index = 0;
        do
        {
            int count = Math.Min(_writeSizer.Next, all.Length - index);
            bool last = index + count >= all.Length;
            var batch = new ArraySegment<WriteUnit>(all, index, count);
            LabelDirectory? labels = _labels?.Clone();
            var writer = new FolderSyncWriter(_deps.Store, _account, folder.Id, uidValidity, labels, arrivals);
            long started = 0;
            List<(uint Uid, MessageId Message, IReadOnlyList<MessageDataProblem> Problems)> problems = await _deps.Writer.ExecuteAsync(
                writePriority,
                ChangeOrigin.Sync,
                transaction =>
                {
                    started = _time.GetTimestamp();
                    var found = new List<(uint, MessageId, IReadOnlyList<MessageDataProblem>)>();
                    foreach (WriteUnit unit in batch)
                    {
                        if (unit.Summary is { } summary)
                        {
                            StoredMessage stored = writer.WriteMessage(transaction, summary, unit.Mapping!);
                            if (unit.Mapping!.Problems.Count > 0)
                            {
                                found.Add((unit.Uid, stored.Id, unit.Mapping.Problems));
                            }
                        }
                        else if (unit.Flags is { } flags)
                        {
                            writer.UpdateFlags(transaction, flags);
                        }
                        else
                        {
                            writer.Remove(transaction, unit.Uid);
                        }
                    }

                    if (last)
                    {
                        SyncCheckpointStore.Write(transaction, folder.Id, checkpoint);
                    }

                    return found;
                },
                CancellationToken.None);
            if (count > 0)
            {
                _writeSizer.Record(count, _time.GetElapsedTime(started));
                ReportWritten(batch.Count(unit => unit.Summary is not null || unit.Flags is not null));
            }

            if (labels is not null)
            {
                _labels = labels;
                _listingDue |= writer.LabelsCreated;
            }

            foreach ((uint uid, MessageId message, IReadOnlyList<MessageDataProblem> list) in problems)
            {
                foreach (MessageDataProblem problem in list)
                {
                    MessageDataProblemFound(_logger, _account.Value, folder.Id.Value, uid, message.Value, problem.Issue, problem.Section, problem.Detail);
                }
            }

            index += count;
        }
        while (index < all.Length);
    }

    /// <summary>
    /// 套用連線上未經請求的變更：VANISHED 與可對應到 UID 的 EXPUNGE 依規劃器只在檢查點的已同步範圍、同一個世代時移除副本；
    /// 已同步範圍內的旗標變更更新副本的旗標。資料夾以這條連線上次開啟它時的世代判斷。
    /// </summary>
    private async Task ApplyUnsolicitedChangesAsync()
    {
        if (_command is null)
        {
            return;
        }

        var groups = new List<(FolderId Folder, uint Validity, UnsolicitedChanges Changes)>();
        foreach (UnsolicitedChanges changes in _command.TakeUnsolicitedChanges())
        {
            if ((changes.RemovedUids.Count > 0 || changes.FlagChanges.Count > 0)
                && FolderByPath(changes.FolderPath) is { } folder
                && _openedValidity.TryGetValue(changes.FolderPath, out OpenedFolder opened))
            {
                groups.Add((folder.Id, opened.UidValidity, changes));
            }
        }

        if (groups.Count == 0)
        {
            return;
        }

        await _deps.Writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            transaction =>
            {
                foreach ((FolderId folder, uint validity, UnsolicitedChanges changes) in groups)
                {
                    SyncCheckpoint? checkpoint = SyncCheckpointStore.Read(transaction, folder);
                    if (checkpoint?.SyncedRange is not { } synced || checkpoint.UidValidity != validity)
                    {
                        continue;
                    }

                    HashSet<uint> removed = [.. SyncPlanner.RemovalsForVanished(checkpoint, validity, changes.RemovedUids)];
                    foreach (uint uid in removed)
                    {
                        _deps.Store.RemovePlacement(transaction, folder, validity, uid);
                    }

                    // 同一封郵件可能出現多次，後面的較新
                    foreach (UnsolicitedFlagChange change in changes.FlagChanges.Where(c => synced.Contains(c.Uid) && !removed.Contains(c.Uid)).GroupBy(c => c.Uid).Select(g => g.Last()))
                    {
                        _deps.Store.SetPlacementFlags(transaction, folder, validity, change.Uid, FolderSyncWriter.MapFlags(change.Flags, change.Keywords));
                    }
                }
            },
            CancellationToken.None);
    }

    /// <summary>STATUS；資料夾層級的失敗（例如不存在）以資料夾的失敗擲出。</summary>
    private async Task<FolderServerState> StatusAsync(SyncFolder folder)
    {
        IReadOnlyList<FolderStatus> statuses = await CommandAsync((session, ct) => session.GetStatusAsync([folder.Path], ct));
        await ApplyUnsolicitedChangesAsync();
        FolderStatus status = statuses[0];
        return status.State ?? throw new FolderFailureException(status.Error ?? new MailError(MailErrorReason.UnexpectedResponse, "STATUS without state"));
    }

    /// <summary>以 EXAMINE（唯讀）開啟資料夾，記下這條連線開啟它的世代與開啟的方式。</summary>
    private async Task<FolderServerState> ExamineAsync(SyncFolder folder)
    {
        FolderServerState state = await CommandAsync((session, ct) => session.ExamineAsync(folder.Path, ct));
        _openedValidity[folder.Path] = new OpenedFolder(state.UidValidity, Writable: false);
        await ApplyUnsolicitedChangesAsync();
        return state;
    }

    /// <summary>範圍內存在的 UID；伺服器回應 MESSAGELIMIT 時是不完整的結果（不推論刪除）。</summary>
    private async Task<(IReadOnlyList<uint> Uids, bool Complete)> SearchAsync(UidRange range)
    {
        try
        {
            return (await CommandAsync((session, ct) => session.SearchExistingAsync(range, ct)), true);
        }
        catch (FolderFailureException failure) when (IsMessageLimit(failure.Error))
        {
            return ([], false);
        }
    }

    /// <summary>範圍內的郵件數；伺服器回應 MESSAGELIMIT 時是不完整的結果。</summary>
    private async Task<(int Count, bool Complete)> CountAsync(UidRange range)
    {
        try
        {
            return (await CommandAsync((session, ct) => session.CountExistingAsync(range, ct)), true);
        }
        catch (FolderFailureException failure) when (IsMessageLimit(failure.Error))
        {
            return (0, false);
        }
    }

    /// <summary>配接器以這個診斷碼回報搜尋的回應帶有 <c>[MESSAGELIMIT]</c>（結果不完整，不是失敗）。</summary>
    private static bool IsMessageLimit(MailError error) =>
        error.Reason == MailErrorReason.ServerFailure && error.Diagnostic?.Contains("MESSAGELIMIT", StringComparison.Ordinal) == true;

    /// <summary>
    /// 在命令連線上執行一個命令。記下它是否是閒置超過 60 秒後的第一個命令；擲出的 <see cref="MailErrorException"/>
    /// 依連線是否仍然可用轉成資料夾層級或帳號層級的失敗。
    /// </summary>
    private async Task<T> CommandAsync<T>(Func<ImapSession, CancellationToken, Task<T>> command)
    {
        ImapSession session = _command ?? throw new InvalidOperationException("The command connection is not established.");
        _currentCommandStale = _time.GetElapsedTime(_lastActivity) > StaleConnectionAge;
        try
        {
            return await command(session, _abort);
        }
        catch (MailErrorException exception)
        {
            throw Failure(exception.Error, exception);
        }
        finally
        {
            _lastActivity = _time.GetTimestamp();
        }
    }

    /// <summary>命令失敗：連線仍然可用時是資料夾層級的失敗，否則是帳號層級的失敗。</summary>
    private Exception Failure(MailError error, Exception? inner = null) =>
        _command is { IsConnected: true }
            ? new FolderFailureException(error, inner)
            : new AccountFailureException(error, _currentCommandStale, inner);

    private void PublishActivity(SyncFolder folder, SyncPass pass, SyncStepPurpose? step, long processed, long? estimatedTotal) =>
        Publish(AccountSyncState.Syncing, activity: new SyncActivity(SyncActivityKind.SyncingFolder, pass, folder.Id, step, processed, estimatedTotal));

    /// <summary>步驟的一批郵件已寫入：已處理數增加，讓大的抓取在步驟之中也看得到進度。</summary>
    private void ReportWritten(int messages)
    {
        if (messages > 0 && _status.Activity is { Kind: SyncActivityKind.SyncingFolder } activity)
        {
            Publish(AccountSyncState.Syncing, activity: activity with { Processed = activity.Processed + messages });
        }
    }

    /// <summary>剩下的抓取步驟涵蓋的 UID 數，供進度的估計總數。</summary>
    private static long RemainingUids(FolderRound round) =>
        round.RemainingSteps.Sum(step => step switch
        {
            FetchFlagsStep flags => flags.Uids is { } uids ? uids.Count : flags.Range.Count,
            FetchSummariesStep summaries => summaries.Uids is { } uids ? uids.Count : summaries.Range.Count,
            _ => 0L,
        });

    /// <summary>步驟的一筆寫入：新郵件（<see cref="Summary"/>）、旗標的更新（<see cref="Flags"/>）或副本的移除（兩者都沒有）。</summary>
    private sealed record WriteUnit(uint Uid, FullMessageSummary? Summary, MessageMapping? Mapping, FlagSummary? Flags);

    /// <summary>一個步驟的結果：接下來的一輪、處理的郵件數，以及造成回應不完整而要捨棄這一輪的錯誤。</summary>
    private sealed record StepRun(FolderRound Next, long Processed, MailError? Error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account {AccountId} folder {FolderId}: {Category}/{Reason} ({Diagnostic}); retrying")]
    private static partial void FolderRetrying(ILogger logger, long accountId, long folderId, MailErrorCategory category, MailErrorReason reason, string? diagnostic);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Account {AccountId} folder {FolderId}: {Category}/{Reason} ({Diagnostic}); skipped after {Failures} failure(s) until {RetryAt:o}")]
    private static partial void FolderFailed(ILogger logger, long accountId, long folderId, MailErrorCategory category, MailErrorReason reason, string? diagnostic, int failures, DateTimeOffset retryAt);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId} folder {FolderId}: generation reset (all copies: {RemoveAll}) removed {Removed} copies")]
    private static partial void GenerationReset(ILogger logger, long accountId, long folderId, bool removeAll, int removed);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId} folder {FolderId} UID {Uid} message {MessageId}: {Issue} (part {Section}, {Detail})")]
    private static partial void MessageDataProblemFound(ILogger logger, long accountId, long folderId, uint uid, long messageId, MessageDataIssue issue, string? section, string? detail);
}
