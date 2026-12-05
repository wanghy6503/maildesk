using MailDesk.Core.Accounts;
using MailDesk.Core.Mail;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Drafts.Sync;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Sync.Outbound;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sending.SentCopy;

/// <summary>
/// 一個帳號提交成功之後的處理。每次執行依序：送出後的處理（只寫入操作日誌）、使用者要求的核對、到期的寄件副本、
/// 晚到的重複副本，最後要求寄件備份同步一次，讓剛附加或刪除的副本寫入已確認狀態。
/// </summary>
/// <remarks>
/// <para>
/// 安全的界線：這裡沒有任何提交的路徑，核對與附加都不會再次寄出郵件。附加之前先寫入附加中，下一次執行開始時仍是附加中的一律當成結果不明，
/// 先以 Message-ID 核對、找不到才再附加（附加寄件副本不會寄出郵件，所以可以安全地再附加）。只送 <c>UID EXPUNGE</c>，絕不送一般 EXPUNGE；
/// 只刪除自己附加、而伺服器之後另外保存了一份的那一份副本。
/// </para>
/// <para>
/// 使用標籤的帳號（Gmail）的寄件副本政策是伺服器保存，不會出現在這裡；伺服器宣告標籤的其他帳號在所有郵件中核對，
/// 找不到時不附加（附加到所有郵件不會帶寄件備份的標籤，而這類伺服器會自己保存），以明確失敗重試，之後由使用者決定。
/// </para>
/// </remarks>
internal sealed partial class SentCopyWork : IAccountOutboundWork
{
    private static readonly string[] NoHeaders = [];

    private readonly SentCopyWorkSource _source;
    private readonly AccountId _account;
    private readonly IOutboundWorkHost _host;
    private readonly ILogger _logger;
    private FolderId? _watchedFolder;
    private DateTimeOffset? _reconcileRetryAt;

    public SentCopyWork(SentCopyWorkSource source, AccountId account, IOutboundWorkHost host)
    {
        _source = source;
        _account = account;
        _host = host;
        _logger = source.Loggers.CreateLogger<SentCopyWork>();
    }

    private DateTimeOffset Now => _source.Time.GetUtcNow();

    private SentCopyStore Store => _source.Store;

    public void FolderSynced(FolderId folder)
    {
        // 寄件備份同步之後才看得到伺服器晚到的副本；還不知道寄件備份是哪一個時每次同步都檢查
        if (_watchedFolder is null || _watchedFolder == folder)
        {
            _host.Wake();
        }
    }

    public void Dispose() => _source.Detach(_host);

    public async Task<DateTimeOffset?> RunAsync(IOutboundSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        await _source.PostSend.ProcessAsync(_account, cancellationToken);

        var run = new RunContext(session, cancellationToken);
        _watchedFolder = SearchFolder(session)?.Id;
        await ReconcileAsync(run);
        await SaveCopiesAsync(run);
        await RemoveDuplicatesAsync(run);
        if (run.StaleFolder is { } stale)
        {
            // 剛附加與刪除的副本寫入已確認狀態：寄出的收件者在這時記入收件者歷史，重複副本的判斷也以它為準
            await session.SyncFolderAsync(stale);
        }

        DateTimeOffset now = Now;
        IReadOnlyList<PendingSentCopy> rows = await ReadAsync((connection, transaction) => SentCopyStore.ReadWork(connection, transaction, _account), cancellationToken);
        DateTimeOffset? next = rows.Where(row => row.State == SentCopyState.Pending && row.NextAttemptAt > now).Min(row => row.NextAttemptAt);
        if (_reconcileRetryAt is { } retry && retry > now && (next is null || retry < next))
        {
            next = retry;
        }

        return next;
    }

    /// <summary>
    /// 在寄件備份（使用標籤的帳號為所有郵件）中以 Message-ID 找使用者要求核對的結果待確認寄送：找到時寄送改為已接受、
    /// 找到的那一份就是寄件副本；找不到時記下找不到，寄送維持結果待確認。核對不會重新寄送。
    /// 伺服器明確拒絕搜尋時要求保留，一分鐘後再試。
    /// </summary>
    private async Task ReconcileAsync(RunContext run)
    {
        IReadOnlyList<ReconcileRequest> requests = await ReadAsync(
            (connection, transaction) => SentCopyStore.ReadReconcileRequests(connection, transaction, _account),
            run.Cancellation);
        if (requests.Count == 0)
        {
            // 沒有要求時不留下重試的時間，否則過期的時間會讓執行者每一步都呼叫這個工作
            _reconcileRetryAt = null;
            return;
        }

        if (_reconcileRetryAt is { } retry && retry > Now)
        {
            return;
        }

        _reconcileRetryAt = null;
        foreach (ReconcileRequest request in requests)
        {
            if (SearchFolder(run.Session) is not { } folder)
            {
                await WriteAsync(t => Store.RecordNotFound(t, request.Submission));
                continue;
            }

            FoundSentCopy? found = null;
            SubmissionError? failure = await AttemptAsync(run, async () => found = await FindAsync(run, folder, request.MessageId));
            if (failure is not null)
            {
                _reconcileRetryAt = Now + TimeSpan.FromMinutes(1);
                StepFailed(_logger, request.Submission.Value, _account.Value, "reconcile", failure.Category, failure.Reason);
                continue;
            }

            if (found is { } copy)
            {
                SubmissionCommandResult result = await _source.Submissions.CompleteWithFoundCopyAsync(request.Submission, copy, CancellationToken.None);
                Reconciled(_logger, request.Submission.Value, _account.Value, true, result.Status);
            }
            else
            {
                await WriteAsync(t => Store.RecordNotFound(t, request.Submission));
                Reconciled(_logger, request.Submission.Value, _account.Value, false, SubmissionCommandStatus.Completed);
            }
        }
    }

    /// <summary>依寄件副本狀態機處理到期的寄件副本，依建立的順序。</summary>
    private async Task SaveCopiesAsync(RunContext run)
    {
        IReadOnlyList<PendingSentCopy> rows = await ReadAsync((connection, transaction) => SentCopyStore.ReadWork(connection, transaction, _account), run.Cancellation);
        foreach (PendingSentCopy row in rows)
        {
            await SaveCopyAsync(run, row);
        }
    }

    /// <summary>
    /// 一份寄件副本：上一次執行留下的附加中改為結果不明；等待的在時間到時開始核對；核對找到就完成，沒有才寫入附加中並附加快照
    /// （已讀旗標），以 APPENDUID 記下自己附加的那一份與重複副本的期限。
    /// </summary>
    private async Task SaveCopyAsync(RunContext run, PendingSentCopy row)
    {
        SentCopyState state = row.State;

        // 執行之間不會有進行中的附加：仍是附加中就是上一次失去回覆或當機，伺服器可能已經保存了，先核對
        if (state == SentCopyState.Appending)
        {
            if (!await WriteAsync(t => Store.RecordAppendOutcomeUnknown(t, row.Submission)))
            {
                return;
            }

            state = SentCopyState.OutcomeUnknown;
        }

        if (state == SentCopyState.Pending && row.NextAttemptAt > Now)
        {
            return;
        }

        SyncFolder? folder = SearchFolder(run.Session);
        if (folder is null)
        {
            await WriteAsync(t => Store.RecordCannotSave(t, row.Submission, state, new SubmissionError(null, SentCopyReasons.NoSentFolder, null)));
            StepFailed(_logger, row.Submission.Value, _account.Value, "folder", null, SentCopyReasons.NoSentFolder);
            return;
        }

        if (state is SentCopyState.Pending or SentCopyState.Checking)
        {
            if (!await WriteAsync(t => Store.BeginCheck(t, row.Submission, state)))
            {
                return;
            }

            state = SentCopyState.Checking;
        }

        FoundSentCopy? found = null;
        SubmissionError? failure = await AttemptAsync(run, async () => found = await FindAsync(run, folder, row.MessageId));
        if (failure is not null)
        {
            await RecordFailureAsync(row, state, failure, "check");
            return;
        }

        if (found is { } existing)
        {
            await WriteAsync(t => Store.RecordFound(t, row.Submission, state, existing));
            CopyFound(_logger, row.Submission.Value, _account.Value, state);
            return;
        }

        if (run.Session.UsesLabels)
        {
            await RecordFailureAsync(row, state, new SubmissionError(null, SentCopyReasons.NotSavedByServer, null), "check");
            return;
        }

        if (!_source.Content.TryOpenRead(row.Content, out Stream? stream))
        {
            await WriteAsync(t => Store.RecordCannotSave(t, row.Submission, state, new SubmissionError(null, SentCopyReasons.SnapshotMissing, null)));
            StepFailed(_logger, row.Submission.Value, _account.Value, "snapshot", null, SentCopyReasons.SnapshotMissing);
            return;
        }

        byte[] snapshot;
        await using (stream)
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, run.Cancellation);
            snapshot = buffer.ToArray();
        }

        await AppendAsync(run, row, folder, state, snapshot);
    }

    /// <summary>
    /// 寫入附加中，再把快照附加到寄件備份。伺服器以 NO 明確拒絕時確定沒有附加：帳號層級的原因回到等待並交給執行者，其他原因計入次數；
    /// 連線中斷或取消時不寫入任何東西就交給執行者，寄件副本留在附加中，下一次執行改為結果不明並先核對。
    /// </summary>
    private async Task AppendAsync(RunContext run, PendingSentCopy row, SyncFolder folder, SentCopyState state, byte[] snapshot)
    {
        if (!await WriteAsync(t => Store.BeginAppend(t, row.Submission, state)))
        {
            return;
        }

        AppendedCopy? appended;
        try
        {
            appended = await run.Session.CommandAsync((session, ct) => session.AppendAsync(folder.Path, snapshot, ImapFlagSet.Seen, ct));
        }
        catch (MailErrorException exception)
        {
            DraftSyncFailureHandling handling = DraftSyncRules.Classify(exception.Error);
            if (handling == DraftSyncFailureHandling.Account)
            {
                await WriteAsync(t => Store.AbandonAppend(t, row.Submission));
                throw;
            }

            if (handling == DraftSyncFailureHandling.FolderMissing)
            {
                await RelistAsync(run);
            }

            await RecordFailureAsync(row, SentCopyState.Appending, ErrorOf(exception.Error), "append");
            return;
        }

        run.StaleFolder = folder.Id;
        FoundSentCopy? copy = appended is { } added ? new FoundSentCopy(folder.Id, added.UidValidity, added.Uid) : null;
        if (copy is null)
        {
            // 伺服器沒有回報新副本的 UID：以 Message-ID 找到它；不確定哪一份是自己附加的，所以不找重複副本
            SubmissionError? failure = await AttemptAsync(run, async () => copy = await FindAsync(run, folder, row.MessageId));
            if (failure is not null)
            {
                StepFailed(_logger, row.Submission.Value, _account.Value, "bind", failure.Category, failure.Reason);
            }
        }

        // 只清除指定的 UID 需要 UIDPLUS；沒有時保留可能的重複，不找它
        DateTimeOffset? dedupeUntil = appended is not null && run.Session.Capabilities.UidPlus ? Now + SentCopyRules.DuplicateWindow : null;
        await WriteAsync(t => Store.RecordAppended(t, row.Submission, copy, dedupeUntil));
        CopyAppended(_logger, row.Submission.Value, _account.Value, copy?.Uid ?? 0);
    }

    /// <summary>
    /// 晚到的重複副本：自己附加的寄件副本還在期限內，寄件備份的同步又看到另一份 Message-ID 相同的郵件（伺服器在核對之後才自動保存）。
    /// 先在伺服器上確認兩份都在，再只刪除自己附加的那一份（<c>UID STORE +FLAGS.SILENT (\Deleted)</c> 加 <c>UID EXPUNGE</c>），
    /// 寄件副本改為指向留下的那一份。伺服器沒有 UIDPLUS 或資料夾已被重建時保留重複、不再找。
    /// </summary>
    private async Task RemoveDuplicatesAsync(RunContext run)
    {
        DateTimeOffset now = Now;
        IReadOnlyList<AppendedSentCopy> candidates = await ReadAsync(
            (connection, transaction) => SentCopyStore.ReadDuplicateCandidates(connection, transaction, _account, now),
            run.Cancellation);
        foreach (AppendedSentCopy candidate in candidates)
        {
            FoundSentCopy own = candidate.Copy;
            if (run.Session.FolderById(own.Folder) is not { } folder)
            {
                continue;
            }

            if (!run.Session.Capabilities.UidPlus)
            {
                await WriteAsync(t => Store.EndDuplicateWindow(t, candidate.Submission));
                DuplicateKept(_logger, candidate.Submission.Value, _account.Value, "no UIDPLUS");
                continue;
            }

            FoundSentCopy? remaining = null;
            bool rebuilt = false;
            bool deleted = false;
            SubmissionError? failure = await AttemptAsync(run, async () =>
            {
                uint validity = await run.Session.SelectAsync(folder.Path);
                if (validity != own.UidValidity)
                {
                    rebuilt = true;
                    return;
                }

                IReadOnlyList<uint> copies = await MatchingUidsAsync(run, candidate.MessageId);
                if (copies.FirstOrDefault(uid => uid != own.Uid) is not (> 0u and var other))
                {
                    // 已確認狀態比伺服器舊（另一份已經不在了）：留著自己的，期限內再看
                    return;
                }

                remaining = new FoundSentCopy(folder.Id, validity, other);
                if (copies.Contains(own.Uid))
                {
                    uint[] mine = [own.Uid];
                    await run.Session.CommandAsync((session, ct) => session.StoreFlagAsync(mine, ImapFlagSet.Deleted, true, ct));
                    await run.Session.CommandAsync((session, ct) => session.ExpungeAsync(mine, ct));
                    deleted = true;
                }
            });
            if (failure is not null)
            {
                StepFailed(_logger, candidate.Submission.Value, _account.Value, "duplicate", failure.Category, failure.Reason);
                continue;
            }

            if (rebuilt)
            {
                await WriteAsync(t => Store.EndDuplicateWindow(t, candidate.Submission));
                DuplicateKept(_logger, candidate.Submission.Value, _account.Value, "folder rebuilt");
            }
            else if (remaining is { } kept)
            {
                await WriteAsync(t => Store.ReplaceDuplicate(t, candidate.Submission, own, kept));
                run.StaleFolder = folder.Id;
                DuplicateRemoved(_logger, candidate.Submission.Value, _account.Value, deleted);
            }
        }
    }

    /// <summary>
    /// 寄件備份中 Message-ID 完全相同的郵件中 UID 最小的那一份：以 <c>UID SEARCH HEADER Message-ID</c> 找候選（子字串比對），
    /// 再抓 ENVELOPE 核對完全相同的 Message-ID。沒有時為 <see langword="null"/>。
    /// </summary>
    private static async Task<FoundSentCopy?> FindAsync(RunContext run, SyncFolder folder, string messageId)
    {
        uint validity = await run.Session.SelectAsync(folder.Path);
        IReadOnlyList<uint> matching = await MatchingUidsAsync(run, messageId);
        return matching.Count > 0 ? new FoundSentCopy(folder.Id, validity, matching[0]) : null;
    }

    /// <summary>開啟的信箱中 Message-ID 完全等於 <paramref name="messageId"/> 的郵件，依 UID 由小到大。</summary>
    private static async Task<IReadOnlyList<uint>> MatchingUidsAsync(RunContext run, string messageId)
    {
        IReadOnlyList<uint> candidates = await run.Session.CommandAsync((session, ct) => session.SearchMessageIdAsync(messageId, ct));
        if (candidates.Count == 0)
        {
            return [];
        }

        string wanted = MessageIdentity.NormalizeMessageId(messageId);
        IReadOnlyList<CopySummary> copies = await run.Session.CommandAsync((session, ct) => session.FetchCopiesAsync(candidates, NoHeaders, ct));
        return [.. copies.Where(copy => string.Equals(MessageIdentity.NormalizeMessageId(copy.MessageId), wanted, StringComparison.Ordinal)).Select(copy => copy.Uid)];
    }

    /// <summary>寄件副本與核對要找的信箱：不使用標籤的帳號是寄件備份資料夾，使用標籤的帳號是所有郵件。</summary>
    private static SyncFolder? SearchFolder(IOutboundSession session) =>
        session.FolderByRole(session.UsesLabels ? CollectionRole.All : CollectionRole.Sent);

    /// <summary>
    /// 執行一個步驟並處理它的命令失敗：帳號層級的原原本本擲出（交給同步執行者）；資料夾不存在時重新列出資料夾（每次執行一次）；
    /// 傳回要記下的明確失敗，成功時為 <see langword="null"/>。
    /// </summary>
    private static async Task<SubmissionError?> AttemptAsync(RunContext run, Func<Task> step)
    {
        try
        {
            await step();
            return null;
        }
        catch (MailErrorException exception)
        {
            DraftSyncFailureHandling handling = DraftSyncRules.Classify(exception.Error);
            if (handling == DraftSyncFailureHandling.Account)
            {
                throw;
            }

            if (handling == DraftSyncFailureHandling.FolderMissing)
            {
                await RelistAsync(run);
            }

            return ErrorOf(exception.Error);
        }
    }

    private static async Task RelistAsync(RunContext run)
    {
        if (!run.Relisted)
        {
            run.Relisted = true;
            await run.Session.ListFoldersAsync();
        }
    }

    private static SubmissionError ErrorOf(MailError error) => new(error.Category.ToString(), error.Reason.ToString(), null);

    private async Task RecordFailureAsync(PendingSentCopy row, SentCopyState state, SubmissionError failure, string step)
    {
        SentCopyState? next = await WriteAsync(t => Store.RecordFailure(t, row.Submission, state, row.Failures, failure));
        StepFailed(_logger, row.Submission.Value, _account.Value, step, failure.Category, failure.Reason);
        if (next == SentCopyState.Failed)
        {
            CopyFailed(_logger, row.Submission.Value, _account.Value, row.Failures + 1);
        }
    }

    private Task<T> ReadAsync<T>(Func<SqliteConnection, SqliteTransaction, T> query, CancellationToken cancellationToken) =>
        _source.Reader.ReadAsync(query, cancellationToken);

    /// <summary>在一個同步優先級、來源為同步的寫入交易中執行；不接受取消，結果一定寫入。</summary>
    private Task<T> WriteAsync<T>(Func<IWriteTransaction, T> work) =>
        _source.Writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, work, CancellationToken.None);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sent copy of submission {Submission} in account {AccountId}: found in the sent folder while {State}")]
    private static partial void CopyFound(ILogger logger, long submission, long accountId, SentCopyState state);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sent copy of submission {Submission} in account {AccountId}: appended as UID {Uid}")]
    private static partial void CopyAppended(ILogger logger, long submission, long accountId, uint uid);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sent copy of submission {Submission} in account {AccountId}: failed after {Failures} explicit failure(s); the user can retry it")]
    private static partial void CopyFailed(ILogger logger, long submission, long accountId, int failures);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sent copy of submission {Submission} in account {AccountId}: step {Step} failed ({Category}/{Reason})")]
    private static partial void StepFailed(ILogger logger, long submission, long accountId, string step, string? category, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Submission {Submission} in account {AccountId}: reconciliation found a copy: {Found} ({Status})")]
    private static partial void Reconciled(ILogger logger, long submission, long accountId, bool found, SubmissionCommandStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sent copy of submission {Submission} in account {AccountId}: late duplicate handled (own copy deleted: {Deleted})")]
    private static partial void DuplicateRemoved(ILogger logger, long submission, long accountId, bool deleted);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sent copy of submission {Submission} in account {AccountId}: a possible duplicate is kept ({Reason})")]
    private static partial void DuplicateKept(ILogger logger, long submission, long accountId, string reason);

    /// <summary>一次執行的狀態：命令連線、是否已重新列出過資料夾、要同步的寄件備份。</summary>
    private sealed class RunContext(IOutboundSession session, CancellationToken cancellation)
    {
        public IOutboundSession Session { get; } = session;

        public CancellationToken Cancellation { get; } = cancellation;

        /// <summary>這次執行已經因為資料夾不存在重新列出過資料夾。</summary>
        public bool Relisted { get; set; }

        /// <summary>這次附加或刪除了伺服器上的副本的資料夾，已確認狀態要同步。</summary>
        public FolderId? StaleFolder { get; set; }
    }
}

/// <summary>寄件副本特有的失敗原因（寄件副本最後一次錯誤的原因欄位）；介面以它對應說明文字。</summary>
public static class SentCopyReasons
{
    /// <summary>帳號沒有寄件備份資料夾。</summary>
    public const string NoSentFolder = "NoSentFolder";

    /// <summary>快照的內容已不在內容檔案區。</summary>
    public const string SnapshotMissing = "SnapshotMissing";

    /// <summary>伺服器宣告標籤（會自己保存寄出的郵件），但所有郵件中找不到這封郵件。</summary>
    public const string NotSavedByServer = "NotSavedByServer";
}
