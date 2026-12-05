using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Content;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Storage.Drafts;

/// <summary>
/// 取得加入中附件的內容：每份草稿依加入的順序一次處理一個，在交易之外把內容寫進內容檔案區
/// （檔案、內容檔案區已有的部分，或經下載服務下載的部分與整封原始郵件），再以一個交易改為就緒或失敗並通知監看者。
/// 不同的草稿同時處理。
/// </summary>
/// <remarks>
/// 內容一律經由內容檔案區重新寫入（同樣的內容得到同樣的雜湊）：內容檔案區因此記得它是這次執行寫入的，
/// 在參照它的交易提交之前不會被清理或回收刪除。
/// </remarks>
public sealed partial class DraftAttachmentWorker
{
    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly ContentStore _content;
    private readonly IMessageContentService _downloads;
    private readonly DraftChangeFeed _feed;
    private readonly ILogger<DraftAttachmentWorker> _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<long, Loop> _loops = [];

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="writer">寫入者；完成與失敗各是一個互動優先級的寫入。</param>
    /// <param name="content">內容檔案區。</param>
    /// <param name="downloads">來源郵件的部分與原始內容的按需下載。</param>
    /// <param name="feed">完成之後通知監看者。</param>
    /// <param name="logger">日誌：只記錄草稿與附件的識別碼、動作與結果。</param>
    public DraftAttachmentWorker(
        IStorageReader reader,
        IStorageWriter writer,
        ContentStore content,
        IMessageContentService downloads,
        DraftChangeFeed feed,
        ILogger<DraftAttachmentWorker> logger)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(downloads);
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(logger);
        _reader = reader;
        _writer = writer;
        _content = content;
        _downloads = downloads;
        _feed = feed;
        _logger = logger;
    }

    /// <summary>草稿有新的加入中附件（或要繼續處理上次沒有完成的）：沒有在處理時開始處理，處理中時處理完目前的之後再看一次。</summary>
    public void Kick(DraftId draft)
    {
        lock (_gate)
        {
            if (_loops.TryGetValue(draft.Value, out Loop? running))
            {
                running.Again = true;
                return;
            }

            var loop = new Loop();
            _loops[draft.Value] = loop;
            loop.Completion = Task.Run(() => RunAsync(draft, loop));
        }
    }

    /// <summary>
    /// 等到目前所有草稿的附件處理都結束（之後才開始的不算）。關閉儲存之前呼叫，處理就不會在寫入者釋放之後還要寫入。
    /// </summary>
    public async Task WhenIdleAsync()
    {
        while (true)
        {
            Task[] running;
            lock (_gate)
            {
                running = [.. _loops.Values.Select(loop => loop.Completion)];
            }

            if (running.Length == 0)
            {
                return;
            }

            await Task.WhenAll(running).ConfigureAwait(false);
        }
    }

    /// <summary>等到草稿沒有加入中的附件；草稿不存在時立即完成。</summary>
    /// <exception cref="OperationCanceledException">在附件完成之前被取消。</exception>
    public async Task WaitAsync(DraftId draft, CancellationToken cancellationToken)
    {
        while (true)
        {
            Task? running;
            lock (_gate)
            {
                running = _loops.TryGetValue(draft.Value, out Loop? loop) ? loop.Completion : null;
            }

            if (running is not null)
            {
                await running.WaitAsync(cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (await NextAsync(draft, cancellationToken).ConfigureAwait(false) is null)
            {
                return;
            }

            Kick(draft);
        }
    }

#pragma warning disable CA1031 // 背景處理沒有呼叫端；任何失敗都記錄，附件改為失敗，不影響其他附件
    private async Task RunAsync(DraftId draft, Loop loop)
    {
        try
        {
            while (true)
            {
                AttachmentRow? next = await NextAsync(draft, CancellationToken.None).ConfigureAwait(false);
                if (next is null)
                {
                    lock (_gate)
                    {
                        if (!loop.Again)
                        {
                            _loops.Remove(draft.Value);
                            return;
                        }

                        loop.Again = false;
                    }

                    continue;
                }

                await ProcessAsync(draft, next).ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            ProcessingFailed(_logger, draft.Value, exception);
            lock (_gate)
            {
                _loops.Remove(draft.Value);
            }
        }
    }

    private async Task ProcessAsync(DraftId draft, AttachmentRow attachment)
    {
        Fetched fetched;
        try
        {
            fetched = await FetchAsync(draft, attachment).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            FetchFailed(_logger, draft.Value, attachment.Id, exception.GetType().Name);
            fetched = Fetched.Failed(DraftAttachmentFailure.ReadFailed);
        }

        IReadOnlyDictionary<DraftId, DraftChangeKinds> changes = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                if (fetched.Content is { } stored)
                {
                    AttachmentCompletion completion = DraftStore.CompleteAttachment(t, attachment.Id, stored.Hash.Value, stored.Length);
                    AttachmentCompleted(_logger, draft.Value, attachment.Id, completion);
                }
                else
                {
                    DraftStore.FailAttachment(t, attachment.Id, fetched.Failure!.Value);
                    AttachmentFailed(_logger, draft.Value, attachment.Id, fetched.Failure.Value);
                }

                return DraftStore.Changes(t).Snapshot();
            }).ConfigureAwait(false);
        _feed.Publish(changes);
    }
#pragma warning restore CA1031

    /// <summary>
    /// 取得一個附件的內容並寫進內容檔案區。已知的大小已經超過剩下的額度時不下載，直接是超過大小
    /// （完成時仍以實際的大小再檢查一次）。
    /// </summary>
    private async Task<Fetched> FetchAsync(DraftId draft, AttachmentRow attachment)
    {
        if (attachment.Size > 0 && attachment.Size > await RemainingAsync(draft, attachment).ConfigureAwait(false))
        {
            return Fetched.Failed(DraftAttachmentFailure.TooLarge);
        }

        if (attachment.SourcePath is { } path)
        {
            try
            {
                var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true);
                await using (stream.ConfigureAwait(false))
                {
                    return Fetched.Success(await _content.WriteAsync(stream).ConfigureAwait(false));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return Fetched.Failed(DraftAttachmentFailure.ReadFailed);
            }
        }

        if (attachment.SourceMessage is not { } source || attachment.SourceSection is not { } section)
        {
            return Fetched.Failed(DraftAttachmentFailure.ReadFailed);
        }

        var message = new MessageId(source);
        if (await ExistingAsync(message, section).ConfigureAwait(false) is { } existing)
        {
            return Fetched.Success(existing);
        }

        using var buffer = new MemoryStream();
        ContentOutcome outcome = section.Length == 0
            ? (await _downloads.ExportRawAsync(message, buffer).ConfigureAwait(false)).Outcome
            : await _downloads.DownloadPartAsync(message, section, buffer).ConfigureAwait(false);
        if (outcome != ContentOutcome.Completed)
        {
            return Fetched.Failed(DraftAttachmentFailure.SourceUnavailable);
        }

        buffer.Position = 0;
        return Fetched.Success(await _content.WriteAsync(buffer).ConfigureAwait(false));
    }

    /// <summary>內容檔案區已有的部分（或整封原始郵件）重新寫入一次；沒有時為 <see langword="null"/>。</summary>
    private async Task<StoredContent?> ExistingAsync(MessageId message, string section)
    {
        string? hash = await _reader.ReadAsync(
            (connection, transaction) => section.Length == 0
                ? connection.ExecuteScalar<string?>("SELECT raw_content_hash FROM message WHERE id = @id", new { id = message.Value }, transaction)
                : connection.ExecuteScalar<string?>(
                    "SELECT content_hash FROM message_part WHERE message_id = @id AND section = @section",
                    new { id = message.Value, section },
                    transaction)).ConfigureAwait(false);
        if (!ContentHash.TryParse(hash, out ContentHash parsed) || !_content.TryOpenRead(parsed, out Stream? stream))
        {
            return null;
        }

        await using (stream.ConfigureAwait(false))
        {
            return await _content.WriteAsync(stream).ConfigureAwait(false);
        }
    }

    /// <summary>這個附件還能使用的額度：上限減去已就緒、與排在它之前仍在加入中的附件。</summary>
    private Task<long> RemainingAsync(DraftId draft, AttachmentRow attachment) =>
        _reader.ReadAsync(
            (connection, transaction) => DraftStore.MaxAttachmentBytes - connection.ExecuteScalar<long>(
                """
                SELECT coalesce(sum(size), 0) FROM draft_attachment
                WHERE draft_id = @draft AND id <> @id
                  AND (state = 'ready' OR (state = 'adding' AND ordinal < (SELECT ordinal FROM draft_attachment WHERE id = @id)))
                """,
                new { draft = draft.Value, id = attachment.Id },
                transaction));

    /// <summary>草稿依加入的順序下一個加入中的附件；沒有時（或草稿已不是編輯中）為 <see langword="null"/>。</summary>
    private Task<AttachmentRow?> NextAsync(DraftId draft, CancellationToken cancellationToken) =>
        _reader.ReadAsync(
            (connection, transaction) =>
                connection.ExecuteScalar<long>("SELECT count(*) FROM draft WHERE id = @id AND state = 'editing'", new { id = draft.Value }, transaction) > 0
                    ? DraftReader.Attachments(connection, transaction, draft).FirstOrDefault(row => row.State == DraftSql.Adding)
                    : null,
            cancellationToken);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Attachment {AttachmentId} of draft {DraftId}: {Completion}")]
    private static partial void AttachmentCompleted(ILogger logger, long draftId, long attachmentId, AttachmentCompletion completion);

    [LoggerMessage(Level = LogLevel.Information, Message = "Attachment {AttachmentId} of draft {DraftId} failed: {Failure}")]
    private static partial void AttachmentFailed(ILogger logger, long draftId, long attachmentId, DraftAttachmentFailure failure);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading the content of attachment {AttachmentId} of draft {DraftId} failed ({Reason})")]
    private static partial void FetchFailed(ILogger logger, long draftId, long attachmentId, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Processing the attachments of draft {DraftId} stopped; it resumes the next time the draft is opened")]
    private static partial void ProcessingFailed(ILogger logger, long draftId, Exception exception);

    /// <summary>一份草稿的處理：完成的工作，以及處理中是否又有新的附件。</summary>
    private sealed class Loop
    {
        public Task Completion { get; set; } = Task.CompletedTask;

        public bool Again { get; set; }
    }

    /// <summary>取得內容的結果：寫進內容檔案區的內容，或失敗的原因。</summary>
    private readonly record struct Fetched(StoredContent? Content, DraftAttachmentFailure? Failure)
    {
        public static Fetched Success(StoredContent content) => new(content, null);

        public static Fetched Failed(DraftAttachmentFailure failure) => new(null, failure);
    }
}
