using System.Globalization;
using MailDesk.Core.Accounts;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Drafts.Sync;
using MailDesk.Infrastructure.Sync.Outbound;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Compose.Sync;

/// <summary>
/// 一個帳號的草稿同步。每次執行依序：完成已被同步確認的墓碑、核對上傳中的副本、刪除到期的墓碑負責的伺服器副本、
/// 依已確認狀態處理其他用戶端的修改與刪除、上傳到期的草稿並刪除上一份副本，最後要求草稿資料夾同步一次，讓剛附加與刪除的副本
/// 寫入已確認狀態。
/// </summary>
/// <remarks>
/// <para>
/// 前提：帳號有草稿角色的集合，而且伺服器有 UIDPLUS。不符合時草稿是「只保存在這台電腦」，不上傳也不刪除伺服器上的任何東西；
/// 之後具備條件時回到尚未上傳。
/// </para>
/// <para>
/// 安全的界線：只送 <c>UID EXPUNGE</c>，絕不送一般 EXPUNGE；只刪除草稿資料夾中（使用標籤的帳號：以 X-GM-MSGID 在草稿標籤的信箱找到的）
/// 草稿副本，寄出的郵件也帶同一個 Message-ID，但不在其中；APPEND 之前先寫入上傳中，所以當機或回覆遺失之後一定先以 Message-ID
/// 與修訂核對，找到就繫結、不重複上傳；開啟中的草稿從不被伺服器上的內容覆寫或刪除。
/// </para>
/// </remarks>
internal sealed partial class DraftSyncWork : IAccountOutboundWork
{
    private static readonly string[] RevisionHeaders = [DraftSyncRules.RevisionHeader];

    private readonly DraftSyncWorkSource _source;
    private readonly AccountId _account;
    private readonly IOutboundWorkHost _host;
    private readonly DraftContentPreparer _preparer;
    private readonly ILogger _logger;
    private FolderId? _confirmedFolder;
    private string? _unsupportedReason;

    public DraftSyncWork(DraftSyncWorkSource source, AccountId account, IOutboundWorkHost host)
    {
        _source = source;
        _account = account;
        _host = host;
        _logger = source.Loggers.CreateLogger<DraftSyncWork>();
        _preparer = new DraftContentPreparer(source.Reader, source.Bodies, source.Downloads, source.Content, source.Time, host.Wake, _logger);
    }

    private DateTimeOffset Now => _source.Time.GetUtcNow();

    private DraftSyncStore Store => _source.Store;

    public void FolderSynced(FolderId folder)
    {
        // 副本的已確認狀態所在的資料夾同步之後，依新的狀態判斷其他用戶端的修改，並確認墓碑的刪除。
        // 還沒有草稿資料夾（不支援）時每次同步都重新檢查：草稿資料夾可能剛列出，或使用者剛指定了用途
        if (_confirmedFolder is null || _confirmedFolder == folder)
        {
            _host.Wake();
        }
    }

    public void Dispose()
    {
        _source.Detach(_host);
        _preparer.Dispose();
    }

    public async Task<DateTimeOffset?> RunAsync(IOutboundSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        DraftsMailbox? mailbox = await MailboxAsync(session, cancellationToken);
        _confirmedFolder = mailbox?.ConfirmedFolder;
        IReadOnlyList<DraftSyncRow> rows = await ReadAsync((connection, transaction) => DraftSyncStore.ReadRows(connection, transaction, _account), cancellationToken);
        string? unsupported = mailbox is null ? "no drafts folder" : !session.Capabilities.UidPlus ? "no UIDPLUS" : null;
        if (unsupported is not null || mailbox is null)
        {
            // 只在有草稿要改變時才寫入：喚醒很頻繁（每次保存），沒有要做的事時只讀取
            bool anyToMark = rows.Any(row => row.IsEditing && row.Record is null && row.RemoteState is DraftSyncSql.Local or DraftSyncSql.Failed);
            int marked = anyToMark ? await WriteAsync(t => DraftSyncStore.MarkUnsupported(t, _account)) : 0;
            if (marked > 0 || !string.Equals(_unsupportedReason, unsupported, StringComparison.Ordinal))
            {
                Unsupported(_logger, _account.Value, unsupported!, marked);
            }

            _unsupportedReason = unsupported;
            return null;
        }

        _unsupportedReason = null;
        if (rows.Any(row => row.RemoteState == DraftSyncSql.Unsupported))
        {
            await WriteAsync(t => DraftSyncStore.MarkSupported(t, _account));
        }

        var run = new RunContext(session, mailbox, cancellationToken);
        await CompleteConfirmedTombstonesAsync(run);
        await ReconcileUploadsAsync(run);
        await DeleteDueCopiesAsync(run);
        IReadOnlySet<DraftId> blocked = await ResolveServerChangesAsync(run);
        await DeleteDueCopiesAsync(run);
        await UploadDueAsync(run, blocked);
        await DeleteDueCopiesAsync(run);
        if (run.ConfirmedStateStale && !run.MailboxGone)
        {
            // 剛附加與刪除的副本寫入已確認狀態：新的副本才不會被當成別人的副本、刪除的墓碑才能完成
            await session.SyncFolderAsync(run.Mailbox.ConfirmedFolder);
            await CompleteConfirmedTombstonesAsync(run);
        }

        DateTimeOffset now = Now;
        DateTimeOffset? next = await ReadAsync((connection, transaction) => DraftSyncStore.ReadNextDueAt(connection, transaction, _account, now), cancellationToken);
        DateTimeOffset? retry = _preparer.NextRetryAt;
        return next is null ? retry : retry is null || next < retry ? next : retry;
    }

    /// <summary>帳號的草稿資料夾；還沒有列出（不在被同步的資料夾中）或與帳號是否使用標籤不符時為 <see langword="null"/>。</summary>
    private async Task<DraftsMailbox?> MailboxAsync(IOutboundSession session, CancellationToken cancellationToken)
    {
        DraftsMailbox? mailbox = await ReadAsync((connection, transaction) => DraftSyncStore.ReadMailbox(connection, transaction, _account), cancellationToken);
        return mailbox is not null && mailbox.IsLabel == session.UsesLabels && session.FolderById(mailbox.ConfirmedFolder) is not null ? mailbox : null;
    }

    /// <summary>
    /// 核對上傳中的列（草稿、已提交的草稿或接手的墓碑）：上次上傳時當機或回覆遺失。以 Message-ID 搜尋候選、抓 ENVELOPE 與修訂的標頭核對，
    /// 找到這次修訂的副本就繫結，否則回到上傳之前的狀態，之後依上傳的規則重新上傳。
    /// </summary>
    private async Task ReconcileUploadsAsync(RunContext run)
    {
        long now = Now.ToUnixTimeMilliseconds();
        foreach (DraftSyncRow row in await RowsAsync(run))
        {
            if (run.MailboxGone)
            {
                return;
            }

            if (!row.IsUploading || row.UploadingRevision is not { } revision || (row.NextAttemptAt is { } next && next > now))
            {
                continue;
            }

            IReadOnlyList<DraftRemoteCopy> found = [];
            StepResult result = await AttemptAsync(run, async () => found = await FindCopiesAsync(run, row.Header, revision));
            if (result.Succeeded)
            {
                await WriteAsync(t => Store.CompleteReconcile(t, row.Id, revision, found));
                run.ConfirmedStateStale |= found.Count > 0;
                Reconciled(_logger, row.Id.Value, _account.Value, revision, found.Count);
            }
            else if (result.Failure is { } failure)
            {
                await WriteAsync(t => Store.RecordFailure(t, row.Id, failure));
                StepFailed(_logger, row.Id.Value, _account.Value, "reconcile", failure.Category, failure.Reason);
            }
        }
    }

    /// <summary>
    /// 墓碑過了復原時間：在伺服器上刪除它記錄的副本，以及（沒有編輯中或已提交的草稿使用同一個 Message-ID 時）別人的副本。
    /// 刪除之後墓碑留到已確認狀態也看不到那些副本。
    /// </summary>
    private async Task DeleteDueCopiesAsync(RunContext run)
    {
        long now = Now.ToUnixTimeMilliseconds();
        long undo = (long)DraftStore.UndoWindow.TotalMilliseconds;
        foreach (DraftSyncRow tombstone in await RowsAsync(run))
        {
            if (run.MailboxGone)
            {
                return;
            }

            if (!tombstone.IsTombstone || tombstone.IsUploading || tombstone.RemoteDeletedAt is not null
                || tombstone.DiscardedAt is not { } discardedAt || discardedAt + undo > now
                || (tombstone.NextAttemptAt is { } next && next > now))
            {
                continue;
            }

            if (!tombstone.HasServerCopy)
            {
                await WriteAsync(t => Store.CompleteTombstone(t, tombstone.Id));
                continue;
            }

            IReadOnlyList<ServerDraftCopy> others = await ReadAsync((connection, transaction) => OthersOf(connection, transaction, run.Mailbox, tombstone), run.Cancellation);
            int deleted = 0;
            StepResult result = await AttemptAsync(run, async () => deleted = await DeleteCopiesAsync(run, tombstone, others));
            if (result.Succeeded)
            {
                await WriteAsync(t => Store.RecordTombstoneDeleted(t, tombstone.Id));
                run.ConfirmedStateStale = true;
                CopiesDeleted(_logger, tombstone.Id.Value, _account.Value, deleted);
            }
            else if (result.Failure is { } failure)
            {
                await WriteAsync(t => Store.RecordFailure(t, tombstone.Id, failure));
                StepFailed(_logger, tombstone.Id.Value, _account.Value, "delete", failure.Category, failure.Reason);
            }
        }
    }

    /// <summary>
    /// 刪除過伺服器副本的墓碑：已確認狀態中已經看不到它負責的副本時刪除墓碑（捨棄的草稿與它的附件也一起刪除）；
    /// 刪除之後過了 <see cref="DraftSyncRules.RedeleteAfter"/> 仍看得到時再刪除一次（例如之後又出現了別人的副本）。
    /// </summary>
    private async Task CompleteConfirmedTombstonesAsync(RunContext run)
    {
        long redeleteBefore = (Now - DraftSyncRules.RedeleteAfter).ToUnixTimeMilliseconds();
        List<(DraftSyncRow Tombstone, bool Present)> progress = await ReadAsync(
            (connection, transaction) =>
            {
                IReadOnlyList<DraftSyncRow> rows = DraftSyncStore.ReadRows(connection, transaction, _account);
                return rows
                    .Where(row => row.IsTombstone && row.RemoteDeletedAt is not null)
                    .Select(row => (row, ResponsibleCopiesPresent(connection, transaction, run.Mailbox, row, rows)))
                    .ToList();
            },
            run.Cancellation);
        foreach ((DraftSyncRow tombstone, bool present) in progress)
        {
            if (!present)
            {
                if (await WriteAsync(t => Store.CompleteTombstone(t, tombstone.Id)))
                {
                    TombstoneCompleted(_logger, tombstone.Id.Value, _account.Value);
                }
            }
            else if (tombstone.RemoteDeletedAt <= redeleteBefore)
            {
                await WriteAsync(t => DraftSyncStore.ResetTombstoneDeletion(t, tombstone.Id));
            }
        }
    }

    /// <summary>
    /// 依已確認狀態處理其他用戶端的修改與刪除（編輯中的草稿）。需要別人的副本的內容而還沒準備好時開始準備，
    /// 這次不上傳那份草稿（上傳之前一定先處理別人的副本），傳回這些草稿。
    /// </summary>
    private async Task<IReadOnlySet<DraftId>> ResolveServerChangesAsync(RunContext run)
    {
        var blocked = new HashSet<DraftId>();
        List<ServerChange> changes = await ReadAsync((connection, transaction) => Changes(connection, transaction, run.Mailbox), run.Cancellation);
        foreach (ServerChange change in changes)
        {
            DraftSyncRow draft = change.Draft;
            switch (change.Action)
            {
                case ServerChangeAction.DeleteLocal:
                    if (await WriteAsync(t => StillDecides(t, run.Mailbox, draft, ServerChangeAction.DeleteLocal) && Store.DeleteDraft(t, draft.Id)))
                    {
                        DeletedByOtherClient(_logger, draft.Id.Value, _account.Value);
                    }

                    break;

                case ServerChangeAction.ClearRecord:
                    if (await WriteAsync(t => DraftSyncStore.ClearRecord(t, draft.Id, draft.Record!)))
                    {
                        RecordCleared(_logger, draft.Id.Value, _account.Value, change.Recorded);
                    }

                    break;

                case ServerChangeAction.Adopt:
                case ServerChangeAction.Conflict:
                    List<MessageId> missing = [.. change.Others.Where(copy => _preparer.Ready(copy.Message) is null).Select(copy => copy.Message)];
                    if (missing.Count > 0)
                    {
                        foreach (MessageId message in missing)
                        {
                            _preparer.Request(message);
                        }

                        blocked.Add(draft.Id);
                        break;
                    }

                    var handled = new List<MessageId>();
                    ServerChangeOutcome outcome = await WriteAsync(t => ServerDraftImport.Resolve(t, Store, _source.Drafts, run.Mailbox, draft.Id, _preparer.Ready, _source.Random, handled));
                    foreach (MessageId message in handled)
                    {
                        _preparer.Forget(message);
                    }

                    if (outcome is ServerChangeOutcome.Adopted or ServerChangeOutcome.Conflicted)
                    {
                        ServerVersionsResolved(_logger, draft.Id.Value, _account.Value, outcome, handled.Count);
                    }
                    else
                    {
                        // 情形在準備內容的期間變了：這次不上傳，下一次依新的狀態再判斷
                        blocked.Add(draft.Id);
                    }

                    break;
            }
        }

        return blocked;
    }

    /// <summary>上傳到期的草稿（上傳之前已經處理過別人的副本，<paramref name="blocked"/> 中的這次不上傳）。</summary>
    private async Task UploadDueAsync(RunContext run, IReadOnlySet<DraftId> blocked)
    {
        DateTimeOffset now = Now;
        foreach (DraftSyncRow draft in (await RowsAsync(run)).Where(row => !blocked.Contains(row.Id) && DraftSyncRules.IsUploadDue(row, now)).OrderBy(row => row.UpdatedAt))
        {
            if (run.MailboxGone)
            {
                return;
            }

            await UploadAsync(run, draft);
        }
    }

    /// <summary>
    /// 上傳一份草稿：組裝草稿副本（保留密件副本、帶修訂的標頭），寫入上傳中與這次的修訂，再附加到草稿資料夾（已讀與草稿旗標）；
    /// 以 APPENDUID 記下新副本（使用標籤的帳號另以 <c>UID FETCH</c> 取得 X-GM-MSGID），上一份副本交給墓碑刪除。
    /// </summary>
    private async Task UploadAsync(RunContext run, DraftSyncRow draft)
    {
        MessageAssembly? assembly = await ReadAsync(
            (connection, transaction) => DraftAssemblyReader.Read(connection, transaction, draft.Id, MessageAssemblyPurpose.DraftCopy, _source.Time.GetLocalNow()),
            run.Cancellation);
        if (assembly is null || assembly.DraftRevision != draft.Revision)
        {
            return;
        }

        long revision = draft.Revision;
        byte[] bytes;
        try
        {
            bytes = _source.Assembler.Assemble(assembly, run.Cancellation).Bytes;
        }
        catch (MessageAssemblyException exception)
        {
            // 附件的內容不在內容檔案區等：上傳確定沒有開始，記下原因後依重試的間隔再試
            var failure = new DraftSyncFailure(nameof(MailErrorCategory.Data), exception.Reason.ToString());
            await WriteAsync(t => DraftSyncStore.BeginUpload(t, draft.Id, revision) && Store.FailUpload(t, draft.Id, revision, failure));
            StepFailed(_logger, draft.Id.Value, _account.Value, "assemble", failure.Category, failure.Reason);
            return;
        }

        if (!await WriteAsync(t => DraftSyncStore.BeginUpload(t, draft.Id, revision)))
        {
            return;
        }

        AppendedCopy? appended = null;
        StepResult append;
        try
        {
            append = await AttemptAsync(
                run,
                async () => appended = await run.Session.CommandAsync((session, ct) => session.AppendAsync(run.Mailbox.Path, bytes, ImapFlagSet.Seen | ImapFlagSet.Draft, ct)));
        }
        catch (MailErrorException)
        {
            // 伺服器以 NO 回應了 APPEND（連線仍可用）：確定沒有附加，回到上傳之前的狀態，帳號依它的規則重試
            await WriteAsync(t => DraftSyncStore.AbandonUpload(t, draft.Id, revision));
            throw;
        }

        if (!append.Succeeded)
        {
            await WriteAsync(t => append.Failure is { } failure ? Store.FailUpload(t, draft.Id, revision, failure) : DraftSyncStore.AbandonUpload(t, draft.Id, revision));
            if (append.Failure is { } recorded)
            {
                StepFailed(_logger, draft.Id.Value, _account.Value, "append", recorded.Category, recorded.Reason);
            }

            return;
        }

        run.ConfirmedStateStale = true;
        UploadBinding? binding = null;
        int reconciled = -1;
        StepResult bind = await AttemptAsync(
            run,
            async () =>
            {
                string? gmail = appended is { } copy && run.Mailbox.IsLabel ? await GmailMessageIdAsync(run, copy) : null;
                if (appended is { } added && (!run.Mailbox.IsLabel || gmail is not null))
                {
                    var recorded = new DraftRemoteCopy(run.Mailbox.Collection, added.UidValidity, added.Uid, gmail);
                    binding = await WriteAsync(t => Store.CompleteUpload(t, draft.Id, _account, draft.Header, revision, recorded));
                    return;
                }

                // 伺服器沒有回報新副本的 UID（或 X-GM-MSGID）：以 Message-ID 與修訂找到它
                IReadOnlyList<DraftRemoteCopy> found = await FindCopiesAsync(run, draft.Header, revision);
                await WriteAsync(t => Store.CompleteReconcile(t, draft.Id, revision, found));
                reconciled = found.Count;
            });
        if (!bind.Succeeded)
        {
            // APPEND 已經成功：維持上傳中，退避之後以核對繫結，不重新附加
            if (bind.Failure is { } failure)
            {
                await WriteAsync(t => Store.RecordFailure(t, draft.Id, failure));
                StepFailed(_logger, draft.Id.Value, _account.Value, "bind", failure.Category, failure.Reason);
            }

            return;
        }

        if (binding is { } bound)
        {
            Uploaded(_logger, draft.Id.Value, _account.Value, revision, bound);
        }
        else
        {
            Reconciled(_logger, draft.Id.Value, _account.Value, revision, reconciled);
        }
    }

    /// <summary>剛附加到草稿標籤信箱的副本的 X-GM-MSGID；伺服器沒有回報時為 <see langword="null"/>。</summary>
    private static async Task<string?> GmailMessageIdAsync(RunContext run, AppendedCopy copy)
    {
        await run.Session.SelectAsync(run.Mailbox.Path);
        IReadOnlyDictionary<uint, ulong> ids = await run.Session.CommandAsync((session, ct) => session.FetchGmailMessageIdsAsync([copy.Uid], ct));
        return ids.TryGetValue(copy.Uid, out ulong id) ? id.ToString(CultureInfo.InvariantCulture) : null;
    }

    /// <summary>
    /// 草稿資料夾中 Message-ID 與修訂都符合的副本：以 <c>UID SEARCH HEADER Message-ID</c> 找候選（子字串比對），
    /// 再抓 ENVELOPE 與修訂的標頭核對完全相同的 Message-ID 與修訂。依 UID。
    /// </summary>
    private static async Task<IReadOnlyList<DraftRemoteCopy>> FindCopiesAsync(RunContext run, string header, long revision)
    {
        uint validity = await run.Session.SelectAsync(run.Mailbox.Path);
        IReadOnlyList<uint> candidates = await run.Session.CommandAsync((session, ct) => session.SearchMessageIdAsync(header, ct));
        if (candidates.Count == 0)
        {
            return [];
        }

        IReadOnlyList<CopySummary> copies = await run.Session.CommandAsync((session, ct) => session.FetchCopiesAsync(candidates, RevisionHeaders, ct));
        return
        [
            .. copies
                .Where(copy => string.Equals(DraftSql.NormalizeId(copy.MessageId), header, StringComparison.Ordinal) && RevisionOf(copy) == revision)
                .Select(copy => new DraftRemoteCopy(run.Mailbox.Collection, validity, copy.Uid, copy.GmailMessageId?.ToString(CultureInfo.InvariantCulture))),
        ];
    }

    /// <summary>
    /// 在伺服器上刪除墓碑負責的副本：<c>UID STORE +FLAGS.SILENT (\Deleted)</c> 加 <c>UID EXPUNGE</c>，只清除這些 UID。
    /// 不使用標籤的帳號只刪除草稿資料夾中、世代相同的副本；使用標籤的帳號在草稿標籤的信箱以 X-GM-MSGID 找到它們。
    /// </summary>
    /// <returns>刪除的副本數。</returns>
    private static async Task<int> DeleteCopiesAsync(RunContext run, DraftSyncRow tombstone, IReadOnlyList<ServerDraftCopy> others)
    {
        uint validity = await run.Session.SelectAsync(run.Mailbox.Path);
        var uids = new SortedSet<uint>();
        RecordedCopy? record = tombstone.Record;
        if (run.Mailbox.IsLabel)
        {
            IEnumerable<string> ids = new[] { record?.GmailMessageId }.Concat(others.Select(copy => copy.GmailMessageId)).OfType<string>().Distinct(StringComparer.Ordinal);
            foreach (string id in ids)
            {
                if (ulong.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out ulong gmail))
                {
                    uids.UnionWith(await run.Session.CommandAsync((session, ct) => session.SearchGmailMessageIdAsync(gmail, ct)));
                }
            }

            // 沒有 X-GM-MSGID 的記錄只能以它在草稿標籤信箱的 UID 指認（世代相同時）
            if (record is { GmailMessageId: null } labelled && labelled.Folder == run.Mailbox.Collection && labelled.UidValidity == validity && labelled.Uid is > 0 and <= uint.MaxValue - 1)
            {
                uids.Add((uint)labelled.Uid);
            }
        }
        else
        {
            if (record is not null && record.Folder == run.Mailbox.Collection && record.UidValidity == validity && record.Uid is > 0 and <= uint.MaxValue - 1)
            {
                uids.Add((uint)record.Uid);
            }

            foreach (ServerDraftCopy copy in others.Where(copy => copy.Folder == run.Mailbox.Collection && copy.UidValidity == validity && copy.Uid is > 0 and <= uint.MaxValue - 1))
            {
                uids.Add((uint)copy.Uid);
            }
        }

        if (uids.Count == 0)
        {
            return 0;
        }

        await run.Session.CommandAsync((session, ct) => session.StoreFlagAsync(uids, ImapFlagSet.Deleted, true, ct));
        await run.Session.CommandAsync((session, ct) => session.ExpungeAsync(uids, ct));
        return uids.Count;
    }

    /// <summary>
    /// 執行一個步驟並處理它的命令失敗：帳號層級的原原本本擲出（交給同步執行者）；資料夾不存在時重新列出資料夾後重試一次；
    /// 其他失敗傳回要記下的原因。重新列出之後草稿資料夾已不存在時，這一次執行停止（下一次執行時是不支援）。
    /// </summary>
    private async Task<StepResult> AttemptAsync(RunContext run, Func<Task> step)
    {
        while (true)
        {
            try
            {
                await step();
                return StepResult.Done;
            }
            catch (MailErrorException exception)
            {
                switch (DraftSyncRules.Classify(exception.Error))
                {
                    case DraftSyncFailureHandling.Account:
                        throw;
                    case DraftSyncFailureHandling.FolderMissing when !run.Relisted:
                        run.Relisted = true;
                        await run.Session.ListFoldersAsync();
                        if (await MailboxAsync(run.Session, run.Cancellation) is not { } mailbox)
                        {
                            run.MailboxGone = true;
                            return StepResult.Stopped;
                        }

                        run.Mailbox = mailbox;
                        continue;
                    default:
                        return StepResult.Failed(DraftSyncRules.FailureOf(exception.Error));
                }
            }
        }
    }

    /// <summary>編輯中的草稿要處理的伺服器上的變化，以已確認狀態判斷。</summary>
    private List<ServerChange> Changes(SqliteConnection connection, SqliteTransaction transaction, DraftsMailbox mailbox)
    {
        IReadOnlyList<DraftSyncRow> rows = DraftSyncStore.ReadRows(connection, transaction, _account);
        var changes = new List<ServerChange>();
        foreach (DraftSyncRow draft in rows.Where(row => row.IsEditing && row.RemoteState is DraftSyncSql.Local or DraftSyncSql.Synced or DraftSyncSql.Failed))
        {
            IReadOnlyList<ServerDraftCopy> others = Others(connection, transaction, mailbox, draft, rows);
            RecordedCopyState recorded = DraftSyncStore.ReadRecordedState(connection, transaction, _account, mailbox, draft.Record);
            ServerChangeAction action = DraftSyncRules.Decide(IsSynced(draft), draft.IsOpen, others.Count, recorded);
            if (action != ServerChangeAction.None)
            {
                changes.Add(new ServerChange(draft, action, others, recorded));
            }
        }

        return changes;
    }

    /// <summary>在寫入交易中重新判斷一次：草稿與它的記錄沒有改變，而且仍得到同樣的處理。</summary>
    private bool StillDecides(IWriteTransaction transaction, DraftsMailbox mailbox, DraftSyncRow expected, ServerChangeAction action)
    {
        if (DraftSyncStore.ReadRow(transaction.Connection, transaction.Transaction, expected.Id) is not { } current
            || current.Revision != expected.Revision || current.Record != expected.Record || current.RemoteState != expected.RemoteState)
        {
            return false;
        }

        IReadOnlyList<DraftSyncRow> rows = DraftSyncStore.ReadRows(transaction.Connection, transaction.Transaction, _account);
        IReadOnlyList<ServerDraftCopy> others = Others(transaction.Connection, transaction.Transaction, mailbox, current, rows);
        RecordedCopyState recorded = DraftSyncStore.ReadRecordedState(transaction.Connection, transaction.Transaction, _account, mailbox, current.Record);
        return DraftSyncRules.Decide(IsSynced(current), current.IsOpen, others.Count, recorded) == action;
    }

    private static bool IsSynced(DraftSyncRow draft) =>
        draft.Revision == draft.SyncedRevision && draft.RemoteState == DraftSyncSql.Synced && draft.Record is not null;

    /// <summary>別人的副本：Message-ID 相同、沒有被同一帳號任何一列（草稿或墓碑）記錄的草稿副本。</summary>
    private IReadOnlyList<ServerDraftCopy> Others(SqliteConnection connection, SqliteTransaction transaction, DraftsMailbox mailbox, DraftSyncRow draft, IReadOnlyList<DraftSyncRow> rows)
    {
        DraftSyncRow[] sameMessage = [.. rows.Where(row => row.Header == draft.Header)];
        return
        [
            .. DraftSyncStore.ReadServerCopies(connection, transaction, _account, mailbox, draft.Header)
                .Where(copy => !sameMessage.Any(row => copy.IsRecordedBy(row.Record))),
        ];
    }

    /// <summary>
    /// 墓碑要一併刪除的別人的副本：只在沒有編輯中或已提交的草稿使用同一個 Message-ID 時（有的話那些副本由那份草稿判斷是採用還是衝突）。
    /// </summary>
    private IReadOnlyList<ServerDraftCopy> OthersOf(SqliteConnection connection, SqliteTransaction transaction, DraftsMailbox mailbox, DraftSyncRow tombstone)
    {
        IReadOnlyList<DraftSyncRow> rows = DraftSyncStore.ReadRows(connection, transaction, _account);
        return rows.Any(row => row.Header == tombstone.Header && !row.IsTombstone) ? [] : Others(connection, transaction, mailbox, tombstone, rows);
    }

    /// <summary>
    /// 墓碑負責的副本仍在已確認狀態中：它記錄的草稿資料夾中的副本，以及（它負責時）別人的副本。
    /// 不在草稿資料夾的記錄（不使用標籤的帳號）不會被刪除，所以不算。
    /// </summary>
    private bool ResponsibleCopiesPresent(SqliteConnection connection, SqliteTransaction transaction, DraftsMailbox mailbox, DraftSyncRow tombstone, IReadOnlyList<DraftSyncRow> rows)
    {
        RecordedCopy? record = tombstone.Record;
        bool deletable = record is not null && (mailbox.IsLabel || record.Folder == mailbox.Collection);
        if (deletable && DraftSyncStore.IsRecordedCopyPresent(connection, transaction, _account, mailbox, record))
        {
            return true;
        }

        return !rows.Any(row => row.Header == tombstone.Header && !row.IsTombstone) && Others(connection, transaction, mailbox, tombstone, rows).Count > 0;
    }

    private static long? RevisionOf(CopySummary copy) =>
        copy.Headers.TryGetValue(DraftSyncRules.RevisionHeader, out string? value)
        && long.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long revision)
            ? revision
            : null;

    private Task<IReadOnlyList<DraftSyncRow>> RowsAsync(RunContext run) =>
        ReadAsync((connection, transaction) => DraftSyncStore.ReadRows(connection, transaction, _account), run.Cancellation);

    private Task<T> ReadAsync<T>(Func<SqliteConnection, SqliteTransaction, T> query, CancellationToken cancellationToken) =>
        _source.Reader.ReadAsync(query, cancellationToken);

    /// <summary>在一個同步優先級的寫入交易中執行，提交之後通知草稿的變動（撰寫檢視看到伺服器的保存狀態）。</summary>
    private async Task<T> WriteAsync<T>(Func<IWriteTransaction, T> work)
    {
        (T result, IReadOnlyDictionary<DraftId, DraftChangeKinds> changes) = await _source.Writer.ExecuteAsync(
            WritePriority.Sync,
            ChangeOrigin.Sync,
            t =>
            {
                T value = work(t);
                return (value, DraftStore.Changes(t).Snapshot());
            },
            CancellationToken.None);
        _source.Feed.Publish(changes);
        return result;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Draft sync in account {AccountId}: drafts are kept only on this computer ({Reason}); {Count} draft(s) marked")]
    private static partial void Unsupported(ILogger logger, long accountId, string reason, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Draft {DraftId} in account {AccountId}: revision {Revision} uploaded ({Binding})")]
    private static partial void Uploaded(ILogger logger, long draftId, long accountId, long revision, UploadBinding binding);

    [LoggerMessage(Level = LogLevel.Information, Message = "Draft {DraftId} in account {AccountId}: revision {Revision} reconciled, {Found} copy(ies) found")]
    private static partial void Reconciled(ILogger logger, long draftId, long accountId, long revision, int found);

    [LoggerMessage(Level = LogLevel.Information, Message = "Draft tombstone {DraftId} in account {AccountId}: {Count} server copy(ies) deleted")]
    private static partial void CopiesDeleted(ILogger logger, long draftId, long accountId, int count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Draft tombstone {DraftId} in account {AccountId}: completed")]
    private static partial void TombstoneCompleted(ILogger logger, long draftId, long accountId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Draft {DraftId} in account {AccountId}: step {Step} failed ({Category}/{Reason}); it is retried later")]
    private static partial void StepFailed(ILogger logger, long draftId, long accountId, string step, string category, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Draft {DraftId} in account {AccountId}: deleted because another client deleted its server copy")]
    private static partial void DeletedByOtherClient(ILogger logger, long draftId, long accountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Draft {DraftId} in account {AccountId}: server copy record cleared ({State}); it is uploaded again")]
    private static partial void RecordCleared(ILogger logger, long draftId, long accountId, RecordedCopyState state);

    [LoggerMessage(Level = LogLevel.Information, Message = "Draft {DraftId} in account {AccountId}: server versions from another client resolved ({Outcome}, {Count} copy(ies))")]
    private static partial void ServerVersionsResolved(ILogger logger, long draftId, long accountId, ServerChangeOutcome outcome, int count);

    /// <summary>一份編輯中草稿要處理的伺服器上的變化。</summary>
    private sealed record ServerChange(DraftSyncRow Draft, ServerChangeAction Action, IReadOnlyList<ServerDraftCopy> Others, RecordedCopyState Recorded);

    /// <summary>一個步驟的結果：完成、記下原因的失敗，或因為草稿資料夾已不存在而停止。</summary>
    private readonly record struct StepResult(bool Succeeded, DraftSyncFailure? Failure)
    {
        public static StepResult Done => new(true, null);

        public static StepResult Stopped => new(false, null);

        public static StepResult Failed(DraftSyncFailure failure) => new(false, failure);
    }

    /// <summary>一次執行的狀態：命令連線、草稿資料夾（重新列出之後可能改變）、是否已重新列出過、是否要同步草稿資料夾。</summary>
    private sealed class RunContext(IOutboundSession session, DraftsMailbox mailbox, CancellationToken cancellation)
    {
        public IOutboundSession Session { get; } = session;

        public DraftsMailbox Mailbox { get; set; } = mailbox;

        public CancellationToken Cancellation { get; } = cancellation;

        /// <summary>這次執行已經因為資料夾不存在重新列出過資料夾（只重試一次）。</summary>
        public bool Relisted { get; set; }

        /// <summary>重新列出之後草稿資料夾已不存在：這次執行停止。</summary>
        public bool MailboxGone { get; set; }

        /// <summary>這次附加或刪除了伺服器上的副本，已確認狀態要同步。</summary>
        public bool ConfirmedStateStale { get; set; }
    }
}
