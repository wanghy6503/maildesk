using MailDesk.Core.Accounts;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Downloads;

/// <summary>
/// 郵件內容的下載：按需（閱讀畫面的內文與內嵌部分、使用者開啟或儲存的部分、匯出原始郵件）與背景的預抓。
/// 所有下載都經由 <see cref="IDownloadGateway"/> 在帳號的下載連線上進行，以 EXAMINE 開啟資料夾、以 <c>BODY.PEEK</c> 分段下載，
/// 不改變伺服器上的郵件。
/// </summary>
/// <remarks>
/// <para>
/// <b>副本的選擇</b>：收件匣的副本優先，其次其他不在垃圾郵件與垃圾桶的副本，最後是垃圾郵件與垃圾桶的副本。
/// 開啟資料夾回傳的 UIDVALIDITY 與副本的世代不同、資料夾不存在或郵件不存在時換下一份副本；都不能用時這次不下載
/// （<see cref="ContentOutcome.NotOnServer"/>），等下一輪同步之後再試。
/// </para>
/// <para>
/// <b>寫入</b>：部分依 <c>message_part.transfer_encoding</c> 解除傳輸編碼後寫入內容檔案區（完整原始內容不解碼），
/// 全部下載完成後才在一個交易中寫入參照；下載完整性由儲存重新計算。寫入了內文部分而且所有內文部分都已下載時，
/// 同一個交易以 <see cref="BodyTextDecoder"/> 與 <see cref="MessageSnippet.FromBody"/> 更新摘要；全文索引由既有的交易參與者處理。
/// 下載失敗或取消時，已寫入內容檔案區、但沒有被參照的檔案留給下次啟動的清理。
/// </para>
/// <para>日誌只記錄帳號、郵件與資料夾的識別碼與錯誤的類別與原因，不記錄位址、主旨與內容。</para>
/// </remarks>
public sealed partial class MessageContentDownloader : IMessageContentService
{
    /// <summary>預抓的內文部分的大小上限（解碼後的位元組）。</summary>
    public const long PrefetchBodyLimit = 2L * 1024 * 1024;

    /// <summary>預抓的內嵌部分的大小上限（解碼後的位元組）。</summary>
    public const long PrefetchInlineLimit = 512L * 1024;

    private readonly IDownloadGateway _gateway;
    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly MailStore _store;
    private readonly ContentStore _content;
    private readonly BodyTextDecoder _decoder;
    private readonly ILogger _logger;

    /// <param name="gateway">下載連線的入口。</param>
    /// <param name="reader">讀取郵件的部分與副本。</param>
    /// <param name="writer">寫入內容的參照與摘要。</param>
    /// <param name="store">郵件儲存。</param>
    /// <param name="content">內容檔案區。</param>
    /// <param name="decoder">摘要的內文解碼器。</param>
    /// <param name="logger">日誌。</param>
    public MessageContentDownloader(
        IDownloadGateway gateway,
        IStorageReader reader,
        IStorageWriter writer,
        MailStore store,
        ContentStore content,
        BodyTextDecoder decoder,
        ILogger<MessageContentDownloader> logger)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(decoder);
        ArgumentNullException.ThrowIfNull(logger);
        _gateway = gateway;
        _reader = reader;
        _writer = writer;
        _store = store;
        _content = content;
        _decoder = decoder;
        _logger = logger;
    }

    public Task<IReadOnlyList<MessageContentResult>> RequestBodiesAsync(BodyRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Messages);
        List<MessageId> order = request.Displayed is { } displayed ? [displayed, .. request.Messages] : [.. request.Messages];
        return DownloadBodiesAsync([.. order.Distinct()], DownloadPriority.Interactive, cancellationToken);
    }

    /// <summary>
    /// 背景預抓：以預抓優先級下載郵件中尚未下載的、<see cref="PrefetchBodyLimit"/> 以下的內文部分與
    /// <see cref="PrefetchInlineLimit"/> 以下的內嵌部分。郵件一封完成才排入下一封，所以互動的請求最多等一封；
    /// 一封的結果是帳號層級的（需要連線、帳號沒有在同步、<see cref="ContentOutcome.AccountError"/>）時，
    /// 其餘郵件不再嘗試，以同一個結果回報，不會為每封郵件各建立一次連線。
    /// </summary>
    /// <param name="messages">郵件，依處理的順序。</param>
    /// <param name="cancellationToken">取消尚未完成的下載。</param>
    /// <returns>每封郵件的結果，順序與 <paramref name="messages"/> 相同。</returns>
    public Task<IReadOnlyList<MessageContentResult>> PrefetchAsync(IReadOnlyList<MessageId> messages, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return DownloadBodiesAsync([.. messages.Distinct()], DownloadPriority.Prefetch, cancellationToken);
    }

    /// <summary>這個結果是帳號層級的狀況：同一批中的其他郵件也不能下載，不必各自嘗試。</summary>
    public static bool IsAccountLevel(ContentOutcome outcome) =>
        outcome is ContentOutcome.NeedsConnection or ContentOutcome.AccountNotSyncing or ContentOutcome.AccountError;

    public async Task<ContentOutcome> DownloadPartAsync(
        MessageId message,
        string section,
        Stream destination,
        IProgress<ContentDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(destination);
        for (int attempt = 0; ; attempt++)
        {
            MessagePlan? plan = await ReadPlanAsync(message, cancellationToken);
            PartRow? part = plan?.Parts.FirstOrDefault(p => p.Section == section);
            if (plan is null || part is null)
            {
                return ContentOutcome.NotFound;
            }

            if (!part.IsDownloaded)
            {
                ContentOutcome outcome = await DownloadAsync(plan, [part], raw: false, DownloadPriority.Interactive, progress, cancellationToken);
                if (outcome != ContentOutcome.Completed)
                {
                    return outcome;
                }

                part = (await ReadPlanAsync(message, cancellationToken))?.Parts.FirstOrDefault(p => p.Section == section);
                if (part?.ContentHash is null)
                {
                    return ContentOutcome.NotFound;
                }
            }

            if (await CopyContentAsync(part.ContentHash!, destination, cancellationToken))
            {
                return ContentOutcome.Completed;
            }

            if (attempt > 0)
            {
                return ContentOutcome.Failed;
            }

            // 內容檔案被外部刪除：移除參照、視為尚未下載，再下載一次
            await RemoveMissingReferenceAsync(message, part.ContentHash!);
        }
    }

    public async Task<RawExportResult> ExportRawAsync(
        MessageId message,
        Stream destination,
        IProgress<ContentDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        for (int attempt = 0; ; attempt++)
        {
            MessagePlan? plan = await ReadPlanAsync(message, cancellationToken);
            if (plan is null)
            {
                return new RawExportResult(ContentOutcome.NotFound, []);
            }

            string? raw = plan.RawContentHash;
            if (raw is null)
            {
                ContentOutcome outcome = await DownloadAsync(plan, [], raw: true, DownloadPriority.Interactive, progress, cancellationToken);
                if (outcome != ContentOutcome.Completed)
                {
                    return new RawExportResult(outcome, [.. plan.Parts.Where(p => !p.IsDownloaded).Select(p => p.ToMissingPart())]);
                }

                raw = (await ReadPlanAsync(message, cancellationToken))?.RawContentHash;
                if (raw is null)
                {
                    return new RawExportResult(ContentOutcome.NotFound, []);
                }
            }

            if (await CopyContentAsync(raw, destination, cancellationToken))
            {
                return new RawExportResult(ContentOutcome.Completed, []);
            }

            if (attempt > 0)
            {
                return new RawExportResult(ContentOutcome.Failed, []);
            }

            await RemoveMissingReferenceAsync(message, raw);
        }
    }

    /// <summary>
    /// 帳號層級的錯誤：建立連線或驗證時的驗證類與政策類錯誤，以及伺服器暫時無法服務、拒絕更多連線。
    /// 換一封郵件也會一樣失敗，再試只會送出更多錯誤的登入。
    /// </summary>
    private static bool IsAccountError(MailError error) =>
        error.Category is MailErrorCategory.Authentication or MailErrorCategory.Policy
        || error.Reason is MailErrorReason.ServerUnavailable or MailErrorReason.TooManyConnections;

    private static bool Wanted(PartRow part, DownloadPriority priority) =>
        (part.Kind, priority) switch
        {
            (ContentPartKind.Body, DownloadPriority.Interactive) or (ContentPartKind.Inline, DownloadPriority.Interactive) => true,
            (ContentPartKind.Body, DownloadPriority.Prefetch) => part.Size <= PrefetchBodyLimit,
            (ContentPartKind.Inline, DownloadPriority.Prefetch) => part.Size <= PrefetchInlineLimit,
            _ => false,
        };

    private async Task<IReadOnlyList<MessageContentResult>> DownloadBodiesAsync(IReadOnlyList<MessageId> messages, DownloadPriority priority, CancellationToken cancellationToken)
    {
        Dictionary<MessageId, MessagePlan> plans = await _reader.ReadAsync((connection, transaction) => DownloadQueries.Plans(connection, transaction, messages), cancellationToken);
        var outcomes = new ContentOutcome?[messages.Count];
        var jobs = new List<(int Index, MessagePlan Plan, List<PartRow> Parts)>();
        for (int i = 0; i < messages.Count; i++)
        {
            if (!plans.TryGetValue(messages[i], out MessagePlan? plan))
            {
                outcomes[i] = ContentOutcome.NotFound;
                continue;
            }

            List<PartRow> parts = [.. plan.Parts.Where(p => !p.IsDownloaded && Wanted(p, priority))];
            if (parts.Count == 0)
            {
                outcomes[i] = ContentOutcome.Completed;
            }
            else
            {
                jobs.Add((i, plan, parts));
            }
        }

        // 每個排隊的工作在沒有下載連線時都會嘗試建立一次。所以先只排入第一封：它以帳號層級的錯誤（例如密碼被拒）失敗時，
        // 其他郵件以同一個結果回報，不會逐封送出錯誤的登入。預抓一封完成才排入下一封；按需請求在第一封成功之後，
        // 其餘郵件同時依序排入，互動的請求之間不會插入預抓。
        ContentOutcome? accountLevel = null;
        int next = 0;
        while (next < jobs.Count)
        {
            int batch = priority == DownloadPriority.Prefetch || next == 0 ? 1 : jobs.Count - next;
            List<(int Index, Task<ContentOutcome> Outcome)> running = [.. jobs.Skip(next).Take(batch).Select(job =>
                (job.Index, DownloadAsync(job.Plan, job.Parts, raw: false, priority, progress: null, cancellationToken)))];
            next += batch;
            foreach ((int index, Task<ContentOutcome> outcome) in running)
            {
                outcomes[index] = await outcome;
                if (IsAccountLevel(outcomes[index]!.Value))
                {
                    accountLevel ??= outcomes[index];
                }
            }

            if (accountLevel is not null)
            {
                break;
            }
        }

        foreach ((int index, _, _) in jobs.Skip(next))
        {
            outcomes[index] = accountLevel;
        }

        return [.. messages.Select((message, i) => new MessageContentResult(message, outcomes[i]!.Value))];
    }

    private async Task<MessagePlan?> ReadPlanAsync(MessageId message, CancellationToken cancellationToken) =>
        (await _reader.ReadAsync((connection, transaction) => DownloadQueries.Plans(connection, transaction, [message]), cancellationToken)).GetValueOrDefault(message);

    /// <summary>排入下載工作並在完成後寫入；呼叫時就排入下載連線的佇列。</summary>
    private Task<ContentOutcome> DownloadAsync(
        MessagePlan plan,
        IReadOnlyList<PartRow> parts,
        bool raw,
        DownloadPriority priority,
        IProgress<ContentDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (plan.Copies.Count == 0)
        {
            NoCopyOnServer(_logger, plan.Account.Value, plan.Message.Value);
            return Task.FromResult(ContentOutcome.NotOnServer);
        }

        long? total = raw ? plan.Size : parts.Aggregate<PartRow, long?>(0, (sum, part) => sum + part.EncodedSizeEstimate);
        var transfer = new TransferProgress(progress, total);
        Task<List<StoredPart>?> fetched = _gateway.RunAsync(
            plan.Account,
            priority,
            (session, token) => FetchAsync(session, plan, parts, raw, transfer, token),
            cancellationToken);
        return FinishAsync(plan, raw, priority, fetched);
    }

    /// <summary>依選擇的順序嘗試每份副本；全部都不能用時為 <see langword="null"/>。</summary>
    private async Task<List<StoredPart>?> FetchAsync(
        IDownloadSession session,
        MessagePlan plan,
        IReadOnlyList<PartRow> parts,
        bool raw,
        TransferProgress transfer,
        CancellationToken cancellationToken)
    {
        foreach (CopyRow copy in plan.OrderedCopies)
        {
            try
            {
                uint validity = await session.ExamineAsync(copy.Path, cancellationToken);
                if (validity != copy.UidValidity)
                {
                    CopyGenerationChanged(_logger, plan.Message.Value, copy.FolderId);
                    continue;
                }

                transfer.Restart();
                var stored = new List<StoredPart>();
                if (raw)
                {
                    stored.Add(new StoredPart(string.Empty, null, await PartTransfer.DownloadAsync(session, (uint)copy.Uid, string.Empty, null, _content, transfer, cancellationToken)));
                }
                else
                {
                    foreach (PartRow part in parts)
                    {
                        transfer.NextPart();
                        StoredContent content = await PartTransfer.DownloadAsync(session, (uint)copy.Uid, part.Section, part.TransferEncoding, _content, transfer, cancellationToken);
                        stored.Add(new StoredPart(part.Section, part.Role, content));
                    }
                }

                return stored;
            }
            catch (MailErrorException exception) when (exception.Error.Reason is MailErrorReason.FolderMissing or MailErrorReason.MessageMissing)
            {
                CopyMissing(_logger, plan.Message.Value, copy.FolderId, exception.Error.Reason);
            }
        }

        NoCopyOnServer(_logger, plan.Account.Value, plan.Message.Value);
        return null;
    }

    private async Task<ContentOutcome> FinishAsync(MessagePlan plan, bool raw, DownloadPriority priority, Task<List<StoredPart>?> fetched)
    {
        List<StoredPart>? stored;
        try
        {
            stored = await fetched;
        }
        catch (DownloadUnavailableException)
        {
            AccountNotSyncing(_logger, plan.Account.Value, plan.Message.Value);
            return ContentOutcome.AccountNotSyncing;
        }
        catch (MailErrorException exception) when (exception.Error.Category == MailErrorCategory.Network)
        {
            ConnectionNeeded(_logger, plan.Account.Value, plan.Message.Value, exception.Error.Reason);
            return ContentOutcome.NeedsConnection;
        }
        catch (MailErrorException exception) when (IsAccountError(exception.Error))
        {
            AccountErrorOccurred(_logger, plan.Account.Value, plan.Message.Value, exception.Error.Category, exception.Error.Reason);
            return ContentOutcome.AccountError;
        }
        catch (MailErrorException exception)
        {
            DownloadFailed(_logger, plan.Account.Value, plan.Message.Value, exception.Error.Category, exception.Error.Reason);
            return ContentOutcome.Failed;
        }
        catch (IOException exception)
        {
            StoringFailed(_logger, plan.Message.Value, exception.HResult);
            return ContentOutcome.Failed;
        }

        if (stored is null)
        {
            return ContentOutcome.NotOnServer;
        }

        WritePriority writePriority = priority == DownloadPriority.Interactive ? WritePriority.Interactive : WritePriority.Background;
        try
        {
            // 內容已經在內容檔案區：即使呼叫端在這之後取消，也寫入參照，下載的成果不浪費
            return await _writer.ExecuteAsync(writePriority, ChangeOrigin.Sync, transaction => Write(transaction, plan.Message, stored, raw));
        }
#pragma warning disable CA1031 // 寫入失敗只影響這封郵件；以結果回報，例外記錄在日誌
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            WritingFailed(_logger, exception, plan.Message.Value);
            return ContentOutcome.Failed;
        }
    }

    private ContentOutcome Write(IWriteTransaction transaction, MessageId message, List<StoredPart> stored, bool raw)
    {
        // 下載期間郵件可能已被清除；檔案留給下次啟動的清理
        if (transaction.Int64OrNull("SELECT 1 FROM message WHERE id = @id", ("@id", message.Value)) is null)
        {
            return ContentOutcome.NotFound;
        }

        if (raw)
        {
            _store.WriteRawContent(transaction, message, stored[0].Content.Hash.Value);
            return ContentOutcome.Completed;
        }

        HashSet<string> sections = [.. transaction.Query("SELECT section FROM message_part WHERE message_id = @id", r => r.GetString(0), ("@id", message.Value))];
        bool body = false;
        foreach (StoredPart part in stored.Where(p => sections.Contains(p.Section)))
        {
            _store.WritePartContent(transaction, message, part.Section, part.Content.Hash.Value, part.Content.Length);
            body |= part.Role == MailSql.BodyPartRole;
        }

        if (body)
        {
            UpdateSnippet(transaction, message);
        }

        return ContentOutcome.Completed;
    }

    /// <summary>所有內文部分都已下載時，由內文產生摘要（取代伺服器的預覽文字）；還有內文部分沒有下載時不變。</summary>
    private void UpdateSnippet(IWriteTransaction transaction, MessageId message)
    {
        List<(string Section, string ContentType, string? Charset, string? Hash)> parts = transaction.Query(
            "SELECT section, content_type, charset, content_hash FROM message_part WHERE message_id = @id AND role = 'body' ORDER BY section",
            r => (r.GetString(0), r.GetString(1), r.StringOrNull(2), r.StringOrNull(3)),
            ("@id", message.Value));
        if (parts.Count == 0 || parts.Any(p => p.Hash is null))
        {
            return;
        }

        var decoded = new List<DecodedBodyPart>(parts.Count);
        foreach ((string section, string contentType, string? charset, string? hash) in parts)
        {
            if (!_content.TryOpenRead(ContentHash.Parse(hash!), out Stream? stream))
            {
                return;
            }

            using (stream)
            {
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                decoded.Add(new DecodedBodyPart(contentType, _decoder.Decode(buffer.ToArray(), charset, message, section).Text));
            }
        }

        _store.SetSnippet(transaction, message, MessageSnippet.FromBody(decoded));
    }

    private async Task<bool> CopyContentAsync(string hash, Stream destination, CancellationToken cancellationToken)
    {
        if (!_content.TryOpenRead(ContentHash.Parse(hash), out Stream? stream))
        {
            return false;
        }

        await using (stream)
        {
            await stream.CopyToAsync(destination, cancellationToken);
        }

        return true;
    }

    private async Task RemoveMissingReferenceAsync(MessageId message, string hash)
    {
        MissingContentFile(_logger, message.Value);
        await _writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.Maintenance, transaction => _store.RemoveContentReferences(transaction, hash));
    }

    /// <summary>寫入內容檔案區的一個部分。</summary>
    /// <param name="Section">部分編號；完整原始內容是空字串。</param>
    /// <param name="Role">部分的角色；完整原始內容為 <see langword="null"/>。</param>
    /// <param name="Content">內容檔案。</param>
    private sealed record StoredPart(string Section, string? Role, StoredContent Content);

    [LoggerMessage(Level = LogLevel.Debug, Message = "The copy of message {MessageId} in folder {FolderId} is gone from the server ({Reason}); trying the next copy")]
    private static partial void CopyMissing(ILogger logger, long messageId, long folderId, MailErrorReason reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "The folder {FolderId} holding a copy of message {MessageId} has a new UIDVALIDITY; trying the next copy")]
    private static partial void CopyGenerationChanged(ILogger logger, long messageId, long folderId);

    [LoggerMessage(Level = LogLevel.Information, Message = "No copy of message {MessageId} of account {AccountId} could be downloaded; it is retried after the next sync")]
    private static partial void NoCopyOnServer(ILogger logger, long accountId, long messageId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Downloading message {MessageId} of account {AccountId} needs a connection ({Reason})")]
    private static partial void ConnectionNeeded(ILogger logger, long accountId, long messageId, MailErrorReason reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Downloading message {MessageId} of account {AccountId} stopped on an account-level error ({Category}/{Reason}); the rest of the request is not attempted")]
    private static partial void AccountErrorOccurred(ILogger logger, long accountId, long messageId, MailErrorCategory category, MailErrorReason reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Message {MessageId} was not downloaded: account {AccountId} has no running sync actor")]
    private static partial void AccountNotSyncing(ILogger logger, long accountId, long messageId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Downloading message {MessageId} of account {AccountId} failed ({Category}/{Reason})")]
    private static partial void DownloadFailed(ILogger logger, long accountId, long messageId, MailErrorCategory category, MailErrorReason reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Storing the downloaded content of message {MessageId} failed (HRESULT {HResult:X8})")]
    private static partial void StoringFailed(ILogger logger, long messageId, int hResult);

    [LoggerMessage(Level = LogLevel.Error, Message = "Writing the downloaded content of message {MessageId} failed")]
    private static partial void WritingFailed(ILogger logger, Exception exception, long messageId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A content file of message {MessageId} was missing; the reference was removed and the content is downloaded again")]
    private static partial void MissingContentFile(ILogger logger, long messageId);
}
