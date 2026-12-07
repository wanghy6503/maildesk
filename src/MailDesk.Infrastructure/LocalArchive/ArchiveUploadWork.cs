using MailDesk.Core.Accounts;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mail;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Drafts.Sync;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync.Outbound;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.LocalArchive;

/// <summary>
/// 一個帳號的上傳：依建立的順序處理要求上傳到這個帳號的郵件，最後要求目的資料夾同步一次，讓上傳的副本寫入已確認狀態。
/// </summary>
/// <remarks>
/// <para>
/// APPEND 不是冪等的。附加之前先寫入附加中；下一次執行開始時仍是附加中的就是失去回覆或當機，一律改為結果不明，
/// 先以 Message-ID 在目的資料夾核對（搜尋的結果只是候選，再以 ENVELOPE 比對完全相同的 Message-ID），找到就完成、找不到才再附加。
/// 郵件沒有 Message-ID 時無法核對，上傳失敗並說明，由使用者決定是否重試。
/// </para>
/// <para>
/// 伺服器以 NO 明確拒絕時確定沒有附加：帳號層級的原因回到等待並交給執行者，其他原因計入次數、依 1、5、15 分鐘重試，之後失敗。
/// 連線中斷或取消時不寫入任何東西就交給執行者，上傳留在附加中。這裡只附加，不刪除任何郵件。
/// </para>
/// </remarks>
internal sealed partial class ArchiveUploadWork : IAccountOutboundWork
{
    private static readonly string[] NoHeaders = [];

    private readonly ArchiveUploadWorkSource _source;
    private readonly AccountId _account;
    private readonly IOutboundWorkHost _host;
    private readonly ILogger _logger;

    public ArchiveUploadWork(ArchiveUploadWorkSource source, AccountId account, IOutboundWorkHost host)
    {
        _source = source;
        _account = account;
        _host = host;
        _logger = source.Loggers.CreateLogger<ArchiveUploadWork>();
    }

    private DateTimeOffset Now => _source.Time.GetUtcNow();

    private ArchiveUploadStore Store => _source.Store;

    /// <summary>上傳不依同步的結果判斷，什麼都不做。</summary>
    public void FolderSynced(FolderId folder)
    {
    }

    public void Dispose() => _source.Detach(_host);

    public async Task<DateTimeOffset?> RunAsync(IOutboundSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        IReadOnlyList<PendingArchiveUpload> uploads = await ReadAsync(cancellationToken);
        if (uploads.Count == 0)
        {
            return null;
        }

        var run = new RunContext(session, cancellationToken);
        foreach (PendingArchiveUpload upload in uploads)
        {
            await UploadAsync(run, upload);
        }

        if (run.StaleFolder is { } stale)
        {
            await session.SyncFolderAsync(stale);
        }

        DateTimeOffset now = Now;
        return (await ReadAsync(cancellationToken))
            .Where(upload => upload.State == ArchiveUploadState.Pending && upload.NextAttemptAt > now)
            .Min(upload => upload.NextAttemptAt);
    }

    /// <summary>一封郵件：附加中改為結果不明；等待的在時間到時附加；結果不明的先核對，找不到才附加。</summary>
    private async Task UploadAsync(RunContext run, PendingArchiveUpload upload)
    {
        ArchiveUploadState state = upload.State;
        if (state == ArchiveUploadState.Appending)
        {
            if (!await WriteAsync(t => ArchiveUploadStore.MarkUnknown(t, upload.Id)))
            {
                return;
            }

            state = ArchiveUploadState.Unknown;
        }

        if (state == ArchiveUploadState.Pending && upload.NextAttemptAt > Now)
        {
            return;
        }

        if (upload is not { Folder: { } folder, FolderPath: { } path })
        {
            await FailAsync(upload, state, ErrorOf(new MailError(MailErrorReason.FolderMissing)));
            return;
        }

        if (state == ArchiveUploadState.Unknown)
        {
            if (upload.MessageId is not { } messageId)
            {
                await FailAsync(upload, state, new ActivityError(string.Empty, ArchiveUploads.ResultUnknown, null));
                return;
            }

            AppendedCopy? found = null;
            ActivityError? failure = await AttemptAsync(run, async () => found = await FindAsync(run, path, messageId));
            if (failure is not null)
            {
                await RecordFailureAsync(upload, state, failure, "check");
                return;
            }

            if (found is not null)
            {
                await CompleteAsync(run, upload, state, folder, found, appended: false);
                return;
            }
        }

        if (!_source.Content.TryOpenRead(upload.Content, out Stream? stream))
        {
            await FailAsync(upload, state, new ActivityError(string.Empty, ArchiveUploads.ContentMissing, null));
            return;
        }

        byte[] raw;
        await using (stream)
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, run.Cancellation);
            raw = buffer.ToArray();
        }

        if (!await WriteAsync(t => ArchiveUploadStore.BeginAppend(t, upload.Id, state)))
        {
            return;
        }

        AppendedCopy? appended;
        try
        {
            appended = await run.Session.CommandAsync((imap, ct) => imap.AppendAsync(path, raw, ImapFlagSet.Seen, upload.SentAt, ct));
        }
        catch (MailErrorException exception)
        {
            DraftSyncFailureHandling handling = DraftSyncRules.Classify(exception.Error);
            if (handling == DraftSyncFailureHandling.Account)
            {
                await WriteAsync(t => ArchiveUploadStore.Abandon(t, upload.Id));
                throw;
            }

            if (handling == DraftSyncFailureHandling.FolderMissing)
            {
                await RelistAsync(run);
            }

            await RecordFailureAsync(upload, ArchiveUploadState.Appending, ErrorOf(exception.Error), "append");
            return;
        }

        await CompleteAsync(run, upload, ArchiveUploadState.Appending, folder, appended, appended: true);
    }

    private async Task CompleteAsync(RunContext run, PendingArchiveUpload upload, ArchiveUploadState state, FolderId folder, AppendedCopy? copy, bool appended)
    {
        if (await WriteAsync(t => Store.Complete(t, upload.Id, state, copy)))
        {
            Completed(_logger, upload.Id, _account.Value, appended, copy?.Uid ?? 0);
        }

        // 標籤的郵件在所有郵件中：使用標籤的帳號同步所有郵件，副本才寫入已確認狀態
        run.StaleFolder = run.Session.FolderById(folder)?.Id
            ?? (run.Session.UsesLabels ? run.Session.FolderByRole(CollectionRole.All)?.Id : null)
            ?? run.StaleFolder;
    }

    /// <summary>
    /// 目的資料夾中 Message-ID 完全相同的郵件中 UID 最小的那一份：以 <c>UID SEARCH HEADER Message-ID</c> 找候選（子字串比對），
    /// 再抓 ENVELOPE 核對完全相同的 Message-ID。沒有時為 <see langword="null"/>。
    /// </summary>
    private static async Task<AppendedCopy?> FindAsync(RunContext run, string path, string messageId)
    {
        uint validity = await run.Session.SelectAsync(path);
        IReadOnlyList<uint> candidates = await run.Session.CommandAsync((imap, ct) => imap.SearchMessageIdAsync(messageId, ct));
        if (candidates.Count == 0)
        {
            return null;
        }

        string wanted = MessageIdentity.NormalizeMessageId(messageId);
        IReadOnlyList<CopySummary> copies = await run.Session.CommandAsync((imap, ct) => imap.FetchCopiesAsync(candidates, NoHeaders, ct));
        uint match = copies
            .Where(copy => string.Equals(MessageIdentity.NormalizeMessageId(copy.MessageId), wanted, StringComparison.Ordinal))
            .Select(copy => copy.Uid)
            .DefaultIfEmpty()
            .Min();
        return match > 0 ? new AppendedCopy(validity, match) : null;
    }

    /// <summary>
    /// 執行一個步驟並處理它的命令失敗：帳號層級的原原本本擲出（交給同步執行者）；資料夾不存在時重新列出資料夾（每次執行一次）；
    /// 傳回要記下的明確失敗，成功時為 <see langword="null"/>。
    /// </summary>
    private static async Task<ActivityError?> AttemptAsync(RunContext run, Func<Task> step)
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

    private static ActivityError ErrorOf(MailError error) => new(error.Category.ToString(), error.Reason.ToString(), null);

    private async Task RecordFailureAsync(PendingArchiveUpload upload, ArchiveUploadState state, ActivityError failure, string step)
    {
        ArchiveUploadState? next = await WriteAsync(t => Store.RecordFailure(t, upload.Id, state, upload.Failures, failure));
        StepFailed(_logger, upload.Id, _account.Value, step, failure.Category, failure.Reason);
        if (next == ArchiveUploadState.Failed)
        {
            UploadFailed(_logger, upload.Id, _account.Value, upload.Failures + 1);
        }
    }

    private async Task FailAsync(PendingArchiveUpload upload, ArchiveUploadState state, ActivityError failure)
    {
        if (await WriteAsync(t => ArchiveUploadStore.Fail(t, upload.Id, state, failure)))
        {
            StepFailed(_logger, upload.Id, _account.Value, "prepare", failure.Category, failure.Reason);
        }
    }

    private Task<IReadOnlyList<PendingArchiveUpload>> ReadAsync(CancellationToken cancellationToken) =>
        _source.Reader.ReadAsync((SqliteConnection connection, SqliteTransaction transaction) => ArchiveUploadStore.ReadWork(connection, transaction, _account), cancellationToken);

    /// <summary>在一個同步優先級、來源為同步的寫入交易中執行；不接受取消，結果一定寫入。寫入之後通知活動明細。</summary>
    private async Task<T> WriteAsync<T>(Func<IWriteTransaction, T> work)
    {
        T result = await _source.Writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, work, CancellationToken.None);
        _source.NotifyChanged();
        return result;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Archive upload {Upload} to account {AccountId}: done (appended: {Appended}, UID {Uid})")]
    private static partial void Completed(ILogger logger, long upload, long accountId, bool appended, uint uid);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Archive upload {Upload} to account {AccountId}: failed after {Failures} explicit failure(s); the user can retry or abandon it")]
    private static partial void UploadFailed(ILogger logger, long upload, long accountId, int failures);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Archive upload {Upload} to account {AccountId}: step {Step} failed ({Category}/{Reason})")]
    private static partial void StepFailed(ILogger logger, long upload, long accountId, string step, string category, string reason);

    /// <summary>一次執行的狀態：命令連線、是否已重新列出過資料夾、要同步的目的資料夾。</summary>
    private sealed class RunContext(IOutboundSession session, CancellationToken cancellation)
    {
        public IOutboundSession Session { get; } = session;

        public CancellationToken Cancellation { get; } = cancellation;

        public bool Relisted { get; set; }

        public FolderId? StaleFolder { get; set; }
    }
}
