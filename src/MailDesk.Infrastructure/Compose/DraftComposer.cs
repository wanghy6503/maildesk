using System.Net;
using System.Text;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Signatures;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Compose;

/// <summary>
/// 建立草稿的協調：讀出來源郵件與它的內文（尚未下載時先下載），以內容管線取得引文，呼叫推導，
/// 再在一個互動優先級的寫入交易中寫入草稿、本機草稿郵件與要複製的附件列（加入中）。附件的內容在交易之外由附件的處理取得。
/// 同樣的協調也用於採用伺服器上的草稿，以及重新取得建立時無法取得的引文。
/// </summary>
public sealed partial class DraftComposer
{
    private static readonly IReadOnlyDictionary<DraftId, DraftChangeKinds> Empty = new Dictionary<DraftId, DraftChangeKinds>();

    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly DraftStore _store;
    private readonly IMessageBodySource _bodies;
    private readonly IMessageContentService _content;
    private readonly RandomFill _random;
    private readonly Func<ComposeFormatting> _formatting;
    private readonly ILogger<DraftComposer> _logger;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="writer">寫入者。</param>
    /// <param name="store">草稿儲存。</param>
    /// <param name="bodies">已下載的內文。</param>
    /// <param name="content">尚未下載的內文與附件的按需下載。</param>
    /// <param name="random">Message-ID 的亂數來源（正式環境是密碼學等級的來源）。</param>
    /// <param name="formatting">建立當時的在地化文字與格式（介面語言與本地時區）。</param>
    /// <param name="logger">日誌：只記錄草稿識別碼、帳號代碼、動作與結果。</param>
    public DraftComposer(
        IStorageReader reader,
        IStorageWriter writer,
        DraftStore store,
        IMessageBodySource bodies,
        IMessageContentService content,
        RandomFill random,
        Func<ComposeFormatting> formatting,
        ILogger<DraftComposer> logger)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(bodies);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(random);
        ArgumentNullException.ThrowIfNull(formatting);
        ArgumentNullException.ThrowIfNull(logger);
        _reader = reader;
        _writer = writer;
        _store = store;
        _bodies = bodies;
        _content = content;
        _random = random;
        _formatting = formatting;
        _logger = logger;
    }

    /// <summary>
    /// 建立一份草稿。回覆與全部回覆先找同一封目標郵件的編輯中回覆草稿，有時沿用它（種類不同時轉換）；
    /// 其他情形依推導寫入新的草稿。傳回結果與寫入的變動（呼叫端在之後通知監看者、開始取得附件的內容）。
    /// </summary>
    /// <exception cref="ArgumentException">新信以外的種類沒有提供來源郵件。</exception>
    public async Task<ComposeResult<DraftCreateResult>> CreateAsync(DraftCreateRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        MessageId? sourceId = request.Source;
        if (request.Kind != DraftKind.New && sourceId is null)
        {
            throw new ArgumentException("A source message is required for replies, forwards and resends.", nameof(request));
        }

        if (request.Kind is DraftKind.Reply or DraftKind.ReplyAll && sourceId is { } target)
        {
            ComposeResult<DraftCreateResult>? reused = await ReuseReplyDraftAsync(target, request.Kind, cancellationToken).ConfigureAwait(false);
            if (reused is not null)
            {
                return reused;
            }
        }

        (List<SendingIdentity> identities, LoadedSource? loaded, (AccountId Account, string Address)? first) = await _reader.ReadAsync(
            (connection, transaction) => (
                ComposeQueries.Identities(connection, transaction),
                sourceId is { } id ? ComposeQueries.Source(connection, transaction, id) : null,
                ComposeQueries.FirstAccount(connection, transaction)),
            cancellationToken).ConfigureAwait(false);
        if (request.Kind != DraftKind.New && loaded is null)
        {
            SourceNotFound(_logger, sourceId!.Value.Value);
            return new ComposeResult<DraftCreateResult>(new DraftCreateResult(DraftCreateStatus.SourceNotFound, null), Empty);
        }

        QuoteSource? content = request.Kind is DraftKind.Reply or DraftKind.ReplyAll or DraftKind.Forward or DraftKind.Resend
            ? await ReadContentAsync(loaded!.Message.Message, cancellationToken).ConfigureAwait(false)
            : null;
        DraftSeed seed = DraftDerivation.Create(new DraftRequest(request.Kind, request.Format, identities, _formatting())
        {
            Source = loaded?.Message,
            Content = content,
            ViewAccount = request.ViewAccount,
            DefaultIdentity = request.DefaultIdentity,
            Mailto = request.Mailto,
        });

        AccountId? owner = seed.Account ?? first?.Account;
        if (owner is not { } account)
        {
            return new ComposeResult<DraftCreateResult>(new DraftCreateResult(DraftCreateStatus.NoAccount, null), Empty);
        }

        SignatureId? defaultSignature = seed.Kind != DraftKind.Resend ? seed.Identity?.DefaultSignature : null;
        (string? accountAddress, SignatureContent? signature, IReadOnlyList<NewDraftAttachment> signatureImages) = await _reader.ReadAsync(
            (connection, transaction) => (
                ComposeQueries.AccountAddress(connection, transaction, account),
                defaultSignature is { } signatureId ? ComposeQueries.Signature(connection, transaction, signatureId) : null,
                defaultSignature is { } withImages && seed.Format == DraftFormat.Html
                    ? ComposeAssetStore.SignatureAttachments(connection, transaction, withImages)
                    : []),
            cancellationToken).ConfigureAwait(false);
        string messageId = DraftMessageId.Create(seed.Identity?.Address ?? accountAddress ?? string.Empty, _random);
        var draft = new NewDraft(account, seed.Kind, messageId, seed.Format)
        {
            Identity = seed.Identity?.Id,
            Addresses = seed.Addresses,
            Subject = seed.Subject,
            Document = InitialDocument.Create(seed, signature),
            ImportHtml = string.IsNullOrEmpty(seed.ImportHtml) ? null : seed.ImportHtml,
            Source = loaded?.Message,
            InReplyTo = seed.References.InReplyTo,
            References = seed.References.References,
            Thread = seed.Thread,
            // 預設簽名的內嵌圖片隨草稿一起寫入（已在內容檔案區，直接是就緒）
            Attachments = [.. seed.PartsToCopy.Select(part => Copy(part, loaded!.Message.Message)), .. signature is null ? [] : signatureImages],
        };

        // 來源郵件可能在讀取之後、寫入之前被清除；那時不建立草稿（草稿與附件列都參照它）
        (DraftId? created, IReadOnlyDictionary<DraftId, DraftChangeKinds> changes) = await WriteAsync(
            t => draft.Source is { } source && t.Int64OrNull("SELECT id FROM message WHERE id = @id", ("@id", source.Message.Value)) is null
                ? (DraftId?)null
                : _store.Create(t, draft),
            cancellationToken).ConfigureAwait(false);
        if (created is not { } id)
        {
            SourceNotFound(_logger, sourceId!.Value.Value);
            return new ComposeResult<DraftCreateResult>(new DraftCreateResult(DraftCreateStatus.SourceNotFound, null), Empty);
        }

        DraftCreated(_logger, id.Value, account.Value, seed.Kind);
        return new ComposeResult<DraftCreateResult>(new DraftCreateResult(DraftCreateStatus.Created, id), changes);
    }

    /// <summary>
    /// 採用伺服器上的草稿郵件：先下載它的內文與所有附件，再寫入一份沿用它 Message-ID 的編輯中草稿（記錄它為伺服器副本）。
    /// </summary>
    public async Task<ComposeResult<DraftAdoptResult>> AdoptAsync(MessageId message, CancellationToken cancellationToken)
    {
        (LoadedSource? loaded, DraftId? existing, List<SendingIdentity> identities) = await _reader.ReadAsync(
            (connection, transaction) => (
                ComposeQueries.Source(connection, transaction, message),
                DraftOwning(connection, transaction, message),
                ComposeQueries.Identities(connection, transaction)),
            cancellationToken).ConfigureAwait(false);
        if (existing is { } owned)
        {
            return new ComposeResult<DraftAdoptResult>(new DraftAdoptResult(DraftAdoptStatus.AlreadyLocal, owned), Empty);
        }

        if (loaded is not { IsDraft: true, Header: not null })
        {
            return new ComposeResult<DraftAdoptResult>(new DraftAdoptResult(DraftAdoptStatus.NotAdoptable, null), Empty);
        }

        SourceMessage source = loaded.Message;
        QuoteSource? content = await ReadContentAsync(message, cancellationToken).ConfigureAwait(false);
        if (content is null || !await DownloadPartsAsync(source, cancellationToken).ConfigureAwait(false))
        {
            AdoptionContentUnavailable(_logger, message.Value);
            return new ComposeResult<DraftAdoptResult>(new DraftAdoptResult(DraftAdoptStatus.ContentUnavailable, null), Empty);
        }

        bool html = content.Html.Length > 0;
        var draft = new NewDraft(source.Account, DraftKind.New, loaded.Header, html ? DraftFormat.Html : DraftFormat.Plain)
        {
            Identity = IdentitySelection.ForResend(source, identities)?.Id,
            Addresses = new DraftAddresses(source.To, source.Cc, loaded.Bcc),
            Subject = source.Subject,
            ImportHtml = html ? content.Html : Paragraphs(content.Text),
            InReplyTo = loaded.InReplyTo,
            References = source.References,
            Thread = source.Thread,
            Attachments =
            [
                .. source.Attachments.Select(part => Copy(new SourcePartCopy(SourcePartKind.Attachment, part.Section, null, part.FileName, part.ContentType, part.Size), message)),
                .. source.InlineParts.Where(part => part.ContentId is not null).Select(part =>
                    Copy(new SourcePartCopy(SourcePartKind.InlineResource, part.Section, part.ContentId, part.FileName, part.ContentType, part.Size), message)),
            ],
        };

        (DraftAdoptResult result, IReadOnlyDictionary<DraftId, DraftChangeKinds> changes) = await WriteAsync(
            t =>
            {
                // 另一個要求可能已經先採用了同一封郵件
                if (DraftStore.ServerDraftOf(t, message) is not { } server)
                {
                    return new DraftAdoptResult(DraftAdoptStatus.AlreadyLocal, null);
                }

                return new DraftAdoptResult(DraftAdoptStatus.Created, _store.Create(t, draft with { RemoteCopy = server.Copy }));
            },
            cancellationToken).ConfigureAwait(false);
        if (result.Draft is { } adopted)
        {
            DraftAdopted(_logger, adopted.Value, source.Account.Value);
        }

        return new ComposeResult<DraftAdoptResult>(result, changes);
    }

    /// <summary>
    /// 重新取得回覆或轉寄的來源內文：下載之後以推導產生新的引文，並把引文參照、草稿還沒有的內嵌資源加成內嵌附件（加入中）。
    /// 草稿沒有來源、不是回覆或轉寄，或仍無法取得時為 <see langword="null"/>。
    /// </summary>
    public async Task<ComposeResult<DraftQuote?>> RefreshQuoteAsync(DraftId draft, CancellationToken cancellationToken)
    {
        (DraftEditState? state, LoadedSource? loaded, List<SendingIdentity> identities) = await _reader.ReadAsync(
            (connection, transaction) =>
            {
                DraftEditState? read = DraftReader.ReadState(connection, transaction, draft);
                return (
                    read,
                    read?.Source is { } source ? ComposeQueries.Source(connection, transaction, source) : null,
                    ComposeQueries.Identities(connection, transaction));
            },
            cancellationToken).ConfigureAwait(false);
        if (state is not { State: DraftState.Editing, Kind: DraftKind.Reply or DraftKind.ReplyAll or DraftKind.Forward } || loaded is null)
        {
            return new ComposeResult<DraftQuote?>(null, Empty);
        }

        QuoteSource? content = await ReadContentAsync(loaded.Message.Message, cancellationToken).ConfigureAwait(false);
        if (content is null)
        {
            return new ComposeResult<DraftQuote?>(null, Empty);
        }

        DraftSeed seed = DraftDerivation.Create(new DraftRequest(state.Kind, state.Format, identities, _formatting()) { Source = loaded.Message, Content = content });
        HashSet<string> present = new(state.Attachments.Select(a => a.ContentId).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        NewDraftAttachment[] missing =
        [
            .. seed.PartsToCopy
                .Where(part => part.Kind == SourcePartKind.InlineResource && part.ContentId is { } id && !present.Contains(id))
                .Select(part => Copy(part, loaded.Message.Message)),
        ];
        (_, IReadOnlyDictionary<DraftId, DraftChangeKinds> changes) = await WriteAsync(
            t =>
            {
                foreach (NewDraftAttachment attachment in missing)
                {
                    DraftStore.AddAttachment(t, draft, attachment, userAction: false);
                }

                return true;
            },
            cancellationToken).ConfigureAwait(false);
        return new ComposeResult<DraftQuote?>(seed.Quote, changes);
    }

    /// <summary>
    /// 同一封目標郵件已有編輯中的回覆或全部回覆草稿時沿用最後保存的那一份；種類不同時轉換。沒有時為 <see langword="null"/>。
    /// </summary>
    private async Task<ComposeResult<DraftCreateResult>?> ReuseReplyDraftAsync(MessageId target, DraftKind kind, CancellationToken cancellationToken)
    {
        (DraftId? existing, List<SendingIdentity> identities) = await _reader.ReadAsync(
            (connection, transaction) => (DraftReader.FindReplyDraft(connection, transaction, target), ComposeQueries.Identities(connection, transaction)),
            cancellationToken).ConfigureAwait(false);
        if (existing is not { } draft)
        {
            return null;
        }

        (bool converted, IReadOnlyDictionary<DraftId, DraftChangeKinds> changes) = await WriteAsync(
            t => _store.ConvertReplyKind(t, draft, kind, MyAddresses.From(identities)),
            cancellationToken).ConfigureAwait(false);
        ReplyDraftReused(_logger, draft.Value, converted);
        return new ComposeResult<DraftCreateResult>(new DraftCreateResult(DraftCreateStatus.Reused, draft), changes);
    }

    /// <summary>
    /// 來源的內文，經內容管線取得引文的內容。尚未下載時先以下載服務下載；仍無法取得（離線、郵件已不存在）時為 <see langword="null"/>。
    /// </summary>
    private async Task<QuoteSource?> ReadContentAsync(MessageId source, CancellationToken cancellationToken)
    {
        BodyReadResult read = await _bodies.ReadBodiesAsync(source, cancellationToken).ConfigureAwait(false);
        if (read.State is BodyReadState.NotDownloaded or BodyReadState.Missing)
        {
            IReadOnlyList<MessageContentResult> results = await _content.RequestBodiesAsync(new BodyRequest([source], source), cancellationToken).ConfigureAwait(false);
            if (results.Any(result => result.Message == source && result.Outcome == ContentOutcome.Completed))
            {
                read = await _bodies.ReadBodiesAsync(source, cancellationToken).ConfigureAwait(false);
            }
        }

        if (read.State != BodyReadState.Available)
        {
            ContentUnavailable(_logger, source.Value, read.State);
            return null;
        }

        return await QuoteContent.FromBodiesAsync(read.Bodies, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>下載來源郵件尚未在本機的附件與內嵌資源（採用伺服器上的草稿之前）；任何一個無法下載時傳回否。</summary>
    private async Task<bool> DownloadPartsAsync(SourceMessage source, CancellationToken cancellationToken)
    {
        foreach (SourcePart part in source.Attachments.Concat(source.InlineParts))
        {
            ContentOutcome outcome = await _content.DownloadPartAsync(source.Message, part.Section, Stream.Null, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (outcome != ContentOutcome.Completed)
            {
                return false;
            }
        }

        return true;
    }

    private async Task<(T Result, IReadOnlyDictionary<DraftId, DraftChangeKinds> Changes)> WriteAsync<T>(Func<IWriteTransaction, T> work, CancellationToken cancellationToken) =>
        await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                T result = work(t);
                return (result, DraftStore.Changes(t).Snapshot());
            },
            cancellationToken).ConfigureAwait(false);

    /// <summary>郵件已經屬於哪一份草稿：它是本機草稿郵件，或同一帳號中有草稿使用它的 Message-ID。</summary>
    private static DraftId? DraftOwning(SqliteConnection connection, SqliteTransaction transaction, MessageId message)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            SELECT d.id FROM message m JOIN draft d ON d.account_id = m.account_id
            WHERE m.id = @message AND (d.message_id = m.id OR d.header_message_id = m.header_message_id)
            ORDER BY d.message_id = m.id DESC, d.id DESC LIMIT 1
            """;
        command.Parameters.AddWithValue("@message", message.Value);
        return command.ExecuteScalar() is long id ? new DraftId(id) : null;
    }

    /// <summary>要從來源郵件複製的部分成為一個加入中的附件列：一般附件、內嵌資源（保留 Content-ID）或整封原始郵件。</summary>
    private static NewDraftAttachment Copy(SourcePartCopy part, MessageId source) =>
        new(part.FileName, part.ContentType, DraftAttachmentSource.Message)
        {
            Size = part.Size ?? 0,
            ContentId = part.Kind == SourcePartKind.InlineResource ? part.ContentId : null,
            SourceMessage = source,
            SourceSection = part.Kind == SourcePartKind.OriginalMessage ? string.Empty : part.Section,
        };

    /// <summary>純文字的內文轉成匯入用的 HTML：每一行一個段落（HTML 編碼）。</summary>
    private static string Paragraphs(string text)
    {
        var html = new StringBuilder();
        foreach (string line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            html.Append("<p>").Append(line.Length == 0 ? "<br>" : WebUtility.HtmlEncode(line)).Append("</p>");
        }

        return html.ToString();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Draft {DraftId} created in account {AccountId} ({Kind})")]
    private static partial void DraftCreated(ILogger logger, long draftId, long accountId, DraftKind kind);

    [LoggerMessage(Level = LogLevel.Information, Message = "Reply draft {DraftId} reused (converted: {Converted})")]
    private static partial void ReplyDraftReused(ILogger logger, long draftId, bool converted);

    [LoggerMessage(Level = LogLevel.Information, Message = "Server draft adopted as draft {DraftId} in account {AccountId}")]
    private static partial void DraftAdopted(ILogger logger, long draftId, long accountId);

    [LoggerMessage(Level = LogLevel.Information, Message = "The source message {MessageId} of a new draft no longer exists")]
    private static partial void SourceNotFound(ILogger logger, long messageId);

    [LoggerMessage(Level = LogLevel.Information, Message = "The body of message {MessageId} is not available for a draft ({State})")]
    private static partial void ContentUnavailable(ILogger logger, long messageId, BodyReadState state);

    [LoggerMessage(Level = LogLevel.Information, Message = "Server draft {MessageId} could not be adopted: its content could not be downloaded")]
    private static partial void AdoptionContentUnavailable(ILogger logger, long messageId);
}

/// <summary>協調的結果與寫入的草稿變動；呼叫端在之後通知監看者並開始取得加入中附件的內容。</summary>
/// <param name="Result">結果。</param>
/// <param name="Changes">寫入的變動；沒有寫入時是空的。</param>
public sealed record ComposeResult<T>(T Result, IReadOnlyDictionary<DraftId, DraftChangeKinds> Changes);
