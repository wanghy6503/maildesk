using System.Security.Cryptography;
using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Compose;

/// <summary>
/// <see cref="IDraftService"/> 的實作：建立與採用交給 <see cref="DraftComposer"/>，草稿的寫入交給 <see cref="DraftStore"/>，
/// 附件的內容交給 <see cref="DraftAttachmentWorker"/>，引文的顯示交給 <see cref="DraftQuoteRenderer"/>；
/// 每次寫入提交之後以 <see cref="DraftChangeFeed"/> 通知監看者。
/// </summary>
public sealed partial class DraftService : IDraftService
{
    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly DraftStore _store;
    private readonly DraftComposer _composer;
    private readonly DraftAttachmentWorker _attachments;
    private readonly DraftQuoteRenderer _quotes;
    private readonly ContentStore _content;
    private readonly DraftChangeFeed _feed;
    private readonly TimeProvider _time;
    private readonly RandomFill _random;
    private readonly ILogger<DraftService> _logger;
    private readonly Dictionary<CreateKey, InFlight> _creating = [];
    private readonly HashSet<Task> _purges = [];

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="writer">寫入者；所有寫入都是互動優先級、來源為本機操作。</param>
    /// <param name="store">草稿儲存。</param>
    /// <param name="composer">建立與採用的協調。</param>
    /// <param name="attachments">附件內容的取得。</param>
    /// <param name="quotes">引文的顯示。</param>
    /// <param name="content">內容檔案區。</param>
    /// <param name="feed">草稿的變動通知。</param>
    /// <param name="timeProvider">復原時間的計時。</param>
    /// <param name="logger">日誌：只記錄草稿識別碼、帳號代碼、動作與結果。</param>
    /// <param name="random">內嵌圖片 Content-ID 的亂數來源；沒有時使用密碼學等級的來源。</param>
    public DraftService(
        IStorageReader reader,
        IStorageWriter writer,
        DraftStore store,
        DraftComposer composer,
        DraftAttachmentWorker attachments,
        DraftQuoteRenderer quotes,
        ContentStore content,
        DraftChangeFeed feed,
        TimeProvider timeProvider,
        ILogger<DraftService> logger,
        RandomFill? random = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(composer);
        ArgumentNullException.ThrowIfNull(attachments);
        ArgumentNullException.ThrowIfNull(quotes);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _reader = reader;
        _writer = writer;
        _store = store;
        _composer = composer;
        _attachments = attachments;
        _quotes = quotes;
        _content = content;
        _feed = feed;
        _time = timeProvider;
        _logger = logger;
        _random = random ?? RandomNumberGenerator.Fill;
    }

    /// <inheritdoc/>
    public Task<DraftCreateResult> CreateAsync(DraftCreateRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (KeyOf(request) is not { } key)
        {
            return CreateCoreAsync(request, cancellationToken);
        }

        Task<DraftCreateResult> shared;
        lock (_creating)
        {
            if (_creating.TryGetValue(key, out InFlight? running) && running.Kind == request.Kind)
            {
                shared = running.Task;
            }
            else
            {
                // 另一種回覆正在建立時，等它完成再建立：那時會找到它的草稿並轉換種類，不會產生第二份
                shared = RunSharedAsync(running?.Task ?? Task.CompletedTask, request);
                var entry = new InFlight(request.Kind, shared);
                _creating[key] = entry;
                _ = shared.ContinueWith(
                    _ =>
                    {
                        lock (_creating)
                        {
                            if (_creating.TryGetValue(key, out InFlight? current) && current == entry)
                            {
                                _creating.Remove(key);
                            }
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }

        return shared.WaitAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public Task<DraftId?> FindReplyDraftAsync(MessageId target, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync((connection, transaction) => DraftReader.FindReplyDraft(connection, transaction, target), cancellationToken);

    /// <inheritdoc/>
    public Task<DraftEditState?> GetAsync(DraftId draft, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync((connection, transaction) => DraftReader.ReadState(connection, transaction, draft), cancellationToken);

    /// <inheritdoc/>
    public async Task<DraftSaveResult> SaveAsync(DraftSaveRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var content = new DraftContent(request.Identity, request.Addresses, request.Subject, request.Format, request.Document, request.Html, request.Text);
        DraftSaveOutcome outcome = await WriteAsync(
            t => _store.Save(t, request.Draft, request.ExpectedRevision, content, request.UserModified),
            cancellationToken).ConfigureAwait(false);
        if (outcome.Status != DraftSaveStatus.Saved)
        {
            SaveRejected(_logger, request.Draft.Value, outcome.Status);
        }

        return new DraftSaveResult(outcome.Status, outcome.Revision, outcome.SavedAt);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<AttachmentAddResult>> AddFilesAsync(DraftId draft, IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var checkedFiles = new List<(string Path, AttachmentAddStatus? Rejected, long Size)>(paths.Count);
        foreach (string path in paths)
        {
            checkedFiles.Add(Inspect(path));
        }

        List<AttachmentAddResult> results = await WriteAsync(
            t =>
            {
                var added = new List<AttachmentAddResult>(checkedFiles.Count);
                foreach ((string path, AttachmentAddStatus? rejected, long size) in checkedFiles)
                {
                    if (rejected is { } reason)
                    {
                        added.Add(new AttachmentAddResult(path, reason, null));
                        continue;
                    }

                    if (DraftStore.AttachmentBytes(t, draft) + size > DraftStore.MaxAttachmentBytes)
                    {
                        added.Add(new AttachmentAddResult(path, AttachmentAddStatus.TooLarge, null));
                        continue;
                    }

                    string fileName = Path.GetFileName(path);
                    long? id = DraftStore.AddAttachment(
                        t,
                        draft,
                        new NewDraftAttachment(fileName, MimeKit.MimeTypes.GetMimeType(fileName), DraftAttachmentSource.File) { Size = size, SourcePath = path },
                        userAction: true);
                    added.Add(id is { } attachment
                        ? new AttachmentAddResult(path, AttachmentAddStatus.Added, attachment)
                        : new AttachmentAddResult(path, AttachmentAddStatus.NotEditable, null));
                }

                return added;
            },
            cancellationToken).ConfigureAwait(false);
        _attachments.Kick(draft);
        return results;
    }

    /// <inheritdoc/>
    public async Task<PastedImageResult> AddPastedImageAsync(DraftId draft, string fileName, string contentType, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        ArgumentException.ThrowIfNullOrEmpty(contentType);
        StoredContent stored = await _content.WriteAsync(content, cancellationToken).ConfigureAwait(false);
        return await WriteAsync(
            t =>
            {
                List<(string Format, string Address)> rows = t.Connection.Query<(string, string)>(
                    """
                    SELECT d.format, coalesce(i.address, a.address) FROM draft d JOIN account a ON a.id = d.account_id
                    LEFT JOIN identity i ON i.id = d.identity_id
                    WHERE d.id = @id AND d.state = 'editing'
                    """,
                    new { id = draft.Value },
                    t.Transaction).AsList();
                if (rows.Count == 0)
                {
                    return new PastedImageResult(AttachmentAddStatus.NotEditable, null, null);
                }

                if (DraftStore.AttachmentBytes(t, draft) + stored.Length > DraftStore.MaxAttachmentBytes)
                {
                    return new PastedImageResult(AttachmentAddStatus.TooLarge, null, null);
                }

                // HTML 草稿中成為內嵌圖片：Content-ID 是亂數加身分（沒有時帳號）位址的網域；純文字草稿中是一般附件
                string? contentId = rows[0].Format == "html" ? DraftMessageId.Create(rows[0].Address, _random).Trim('<', '>') : null;
                long? id = DraftStore.AddAttachment(
                    t,
                    draft,
                    new NewDraftAttachment(fileName, contentType, DraftAttachmentSource.Paste) { Size = stored.Length, ContentHash = stored.Hash.Value, ContentId = contentId },
                    userAction: true);
                return new PastedImageResult(AttachmentAddStatus.Added, id, contentId);
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task<bool> RemoveAttachmentAsync(DraftId draft, long attachment, CancellationToken cancellationToken = default) =>
        WriteAsync(t => DraftStore.RemoveAttachment(t, draft, attachment), cancellationToken);

    /// <inheritdoc/>
    public async Task<bool> RetryAttachmentAsync(DraftId draft, long attachment, CancellationToken cancellationToken = default)
    {
        bool retried = await WriteAsync(t => DraftStore.RetryAttachment(t, draft, attachment), cancellationToken).ConfigureAwait(false);
        if (retried)
        {
            _attachments.Kick(draft);
        }

        return retried;
    }

    /// <inheritdoc/>
    public async Task<DraftAttachmentContent?> OpenAttachmentAsync(DraftId draft, long attachment, CancellationToken cancellationToken = default)
    {
        AttachmentRow? row = await _reader.ReadAsync(
            (connection, transaction) => DraftReader.Attachments(connection, transaction, draft).FirstOrDefault(a => a.Id == attachment && a.State == DraftSql.Ready),
            cancellationToken).ConfigureAwait(false);
        if (row is null || !ContentHash.TryParse(row.ContentHash, out ContentHash hash) || !_content.TryOpenRead(hash, out Stream? stream))
        {
            return null;
        }

        return new DraftAttachmentContent(stream, row.ContentType, row.FileName, stream.Length);
    }

    /// <inheritdoc/>
    public Task WaitForAttachmentsAsync(DraftId draft, CancellationToken cancellationToken = default) => _attachments.WaitAsync(draft, cancellationToken);

    /// <inheritdoc/>
    public async Task<bool> OpenAsync(DraftId draft, CancellationToken cancellationToken = default)
    {
        bool opened = await WriteAsync(t => DraftStore.Open(t, draft), cancellationToken).ConfigureAwait(false);
        if (opened)
        {
            _attachments.Kick(draft);
        }

        return opened;
    }

    /// <inheritdoc/>
    public async Task<DraftCloseResult> CloseAsync(DraftId draft, CancellationToken cancellationToken = default)
    {
        DraftCloseResult result = await WriteAsync(t => _store.Close(t, draft), cancellationToken).ConfigureAwait(false);
        if (result == DraftCloseResult.Deleted)
        {
            PristineDraftDeleted(_logger, draft.Value);
        }

        return result;
    }

    /// <inheritdoc/>
    public async Task<bool> DiscardAsync(DraftId draft, CancellationToken cancellationToken = default)
    {
        bool discarded = await WriteAsync(t => _store.Discard(t, draft), cancellationToken).ConfigureAwait(false);
        if (discarded)
        {
            DraftDiscarded(_logger, draft.Value);
            SchedulePurge();
        }

        return discarded;
    }

    /// <inheritdoc/>
    public async Task<bool> UndoDiscardAsync(DraftId draft, CancellationToken cancellationToken = default)
    {
        bool restored = await WriteAsync(t => _store.UndoDiscard(t, draft), cancellationToken).ConfigureAwait(false);
        DiscardUndone(_logger, draft.Value, restored);
        return restored;
    }

    /// <inheritdoc/>
    public async Task<DraftId?> DiscardServerDraftAsync(MessageId message, CancellationToken cancellationToken = default)
    {
        DraftId? tombstone = await WriteAsync(t => _store.DiscardServerDraft(t, message), cancellationToken).ConfigureAwait(false);
        if (tombstone is { } id)
        {
            DraftDiscarded(_logger, id.Value);
        }

        return tombstone;
    }

    /// <inheritdoc/>
    public async Task<DraftAdoptResult> AdoptAsync(MessageId message, CancellationToken cancellationToken = default)
    {
        ComposeResult<DraftAdoptResult> result = await _composer.AdoptAsync(message, cancellationToken).ConfigureAwait(false);
        Published(result.Changes);
        return result.Result;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<RecoveredDraft>> RecoverAfterCrashAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<OpenDraftRecovery> recovered = await WriteAsync(
            t =>
            {
                _store.PurgeExpiredDiscards(t);
                return _store.RecoverOpenDrafts(t);
            },
            cancellationToken).ConfigureAwait(false);
        DraftsRecovered(_logger, recovered.Count);
        return [.. recovered.Select(d => new RecoveredDraft(d.Draft, d.Account, d.Kind, d.Subject, d.SavedAt))];
    }

    /// <inheritdoc/>
    public Task<string> RenderQuoteAsync(DraftId draft, string quoteHtml, CancellationToken cancellationToken = default) =>
        _quotes.RenderAsync(draft, quoteHtml, cancellationToken);

    /// <inheritdoc/>
    public async Task<DraftQuote?> RefreshQuoteAsync(DraftId draft, CancellationToken cancellationToken = default)
    {
        ComposeResult<DraftQuote?> result = await _composer.RefreshQuoteAsync(draft, cancellationToken).ConfigureAwait(false);
        Published(result.Changes);
        return result.Result;
    }

    /// <inheritdoc/>
    public IDisposable Watch(DraftId draft, Action<DraftChangeKinds> changed) => _feed.Watch(draft, changed);

    /// <summary>
    /// 刪除已超過復原時間、沒有伺服器副本的已捨棄草稿。捨棄之後經過復原時間會自動執行；啟動時的當機復原也會執行。
    /// </summary>
    public Task<IReadOnlyList<DraftId>> PurgeExpiredDiscardsAsync(CancellationToken cancellationToken = default) =>
        WriteAsync(t => _store.PurgeExpiredDiscards(t), cancellationToken);

    /// <summary>同一個要求的鍵：回覆的各種類以來源郵件為鍵，其他有來源的種類以種類與來源，新信以檢視、格式與預設身分；<c>mailto:</c> 不合併。</summary>
    private static CreateKey? KeyOf(DraftCreateRequest request) => request switch
    {
        { Kind: DraftKind.Reply or DraftKind.ReplyAll, Source: { } source } => new CreateKey(DraftKind.Reply, source.Value, null, request.Format, null),
        { Kind: not DraftKind.New, Source: { } source } => new CreateKey(request.Kind, source.Value, null, request.Format, null),
        { Kind: DraftKind.New, Mailto: null } => new CreateKey(DraftKind.New, null, request.ViewAccount?.Value, request.Format, request.DefaultIdentity?.Value),
        _ => null,
    };

    /// <summary>檢查一個要加入的路徑：資料夾、不存在或無法取得大小的檔案在交易之前就拒絕。</summary>
    private static (string Path, AttachmentAddStatus? Rejected, long Size) Inspect(string path)
    {
        if (Directory.Exists(path))
        {
            return (path, AttachmentAddStatus.Folder, 0);
        }

        try
        {
            var file = new FileInfo(path);
            return file.Exists ? (path, null, file.Length) : (path, AttachmentAddStatus.Unreadable, 0);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (path, AttachmentAddStatus.Unreadable, 0);
        }
    }

    private async Task<DraftCreateResult> RunSharedAsync(Task previous, DraftCreateRequest request)
    {
#pragma warning disable CA1031 // 前一個要求的失敗由它自己的呼叫端處理；這裡只要等它結束
        try
        {
            await previous.ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
#pragma warning restore CA1031

        // 所有等待同一個結果的呼叫端共用這次建立，所以不以任何一個呼叫端的取消中斷它
        return await CreateCoreAsync(request, CancellationToken.None).ConfigureAwait(false);
    }

    private async Task<DraftCreateResult> CreateCoreAsync(DraftCreateRequest request, CancellationToken cancellationToken)
    {
        ComposeResult<DraftCreateResult> result = await _composer.CreateAsync(request, cancellationToken).ConfigureAwait(false);
        Published(result.Changes);
        return result.Result;
    }

    /// <summary>通知寫入的變動；有附件的變動時開始取得加入中附件的內容。</summary>
    private void Published(IReadOnlyDictionary<DraftId, DraftChangeKinds> changes)
    {
        _feed.Publish(changes);
        foreach ((DraftId draft, DraftChangeKinds kinds) in changes)
        {
            if ((kinds & DraftChangeKinds.Attachments) != 0)
            {
                _attachments.Kick(draft);
            }
        }
    }

    /// <summary>在一個互動優先級的寫入交易中執行，提交之後通知寫入的變動。</summary>
    private async Task<T> WriteAsync<T>(Func<IWriteTransaction, T> work, CancellationToken cancellationToken)
    {
        (T result, IReadOnlyDictionary<DraftId, DraftChangeKinds> changes) = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                T value = work(t);
                return (value, DraftStore.Changes(t).Snapshot());
            },
            cancellationToken).ConfigureAwait(false);
        _feed.Publish(changes);
        return result;
    }

    /// <summary>捨棄之後經過復原時間刪除過期的捨棄；等待中的工作保留在集合中，計時器因此不會在觸發前被回收。</summary>
    private void SchedulePurge()
    {
        Task purge = PurgeAfterUndoWindowAsync();
        lock (_purges)
        {
            if (!purge.IsCompleted)
            {
                _purges.Add(purge);
            }
        }

        _ = purge.ContinueWith(
            finished =>
            {
                lock (_purges)
                {
                    _purges.Remove(finished);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

#pragma warning disable CA1031 // 沒有呼叫端等待這個工作；失敗只記錄，下一次捨棄或啟動時會再清除
    private async Task PurgeAfterUndoWindowAsync()
    {
        try
        {
            await Task.Delay(DraftStore.UndoWindow, _time).ConfigureAwait(false);
            await PurgeExpiredDiscardsAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            PurgeFailed(_logger, exception);
        }
    }
#pragma warning restore CA1031

    [LoggerMessage(Level = LogLevel.Information, Message = "Saving draft {DraftId} was rejected: {Status}")]
    private static partial void SaveRejected(ILogger logger, long draftId, DraftSaveStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Pristine draft {DraftId} was deleted when its compose view closed")]
    private static partial void PristineDraftDeleted(ILogger logger, long draftId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Draft {DraftId} discarded")]
    private static partial void DraftDiscarded(ILogger logger, long draftId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Undoing the discard of draft {DraftId}: {Restored}")]
    private static partial void DiscardUndone(ILogger logger, long draftId, bool restored);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} draft(s) were still open when the previous run ended")]
    private static partial void DraftsRecovered(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Removing expired discarded drafts failed; it is retried on the next discard or startup")]
    private static partial void PurgeFailed(ILogger logger, Exception exception);

    /// <summary>合併同一個要求的鍵。</summary>
    private readonly record struct CreateKey(DraftKind Family, long? Source, long? ViewAccount, DraftFormat Format, long? DefaultIdentity);

    /// <summary>進行中的建立與它的種類。</summary>
    private sealed record InFlight(DraftKind Kind, Task<DraftCreateResult> Task);
}
