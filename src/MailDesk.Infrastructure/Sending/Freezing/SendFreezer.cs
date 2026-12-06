using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Sending;
using MailDesk.Core.Sending.Freezing;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Reminders;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Drafts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Sending.Freezing;

/// <summary>
/// 送出前檢查的事實、寄送前等待附件與凍結。凍結分三步：在讀取交易中讀出草稿的修訂並建立組裝的輸入、
/// 組裝快照並寫入內容檔案區（非同步、不在交易中），最後在一個互動優先級的寫入交易中以「同一個修訂、同樣的附件」為條件
/// 建立寄送並把草稿改為已提交。條件不成立時什麼都不寫入。
/// </summary>
/// <remarks>日誌只記錄草稿與寄送的識別碼與結果，不記錄位址、主旨與內文。</remarks>
public sealed partial class SendFreezer : ISendFreezer
{
    private const string IdentitySql =
        """
        SELECT i.address AS Address, a.enabled AS Enabled FROM identity i JOIN account a ON a.id = i.account_id
        WHERE i.id = @identity AND i.account_id = @account
        """;

    private const string DraftSql =
        "SELECT revision AS Revision, state AS State, identity_id AS Identity, account_id AS Account FROM draft WHERE id = @id";

    private const string AttachmentsSql =
        "SELECT id AS Id, content_hash AS ContentHash FROM draft_attachment WHERE draft_id = @id ORDER BY ordinal, id";

    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly IMessageAssembler _assembler;
    private readonly SubmissionStore _submissions;
    private readonly DraftStore _drafts;
    private readonly DraftChangeFeed _feed;
    private readonly IDraftService _draftService;
    private readonly TimeProvider _time;
    private readonly RandomFill _random;
    private readonly ILogger<SendFreezer> _logger;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="writer">寫入者。</param>
    /// <param name="assembler">MIME 組裝。</param>
    /// <param name="submissions">寄送的狀態機（建立寄送）。</param>
    /// <param name="drafts">草稿儲存（換新 Message-ID）。</param>
    /// <param name="feed">凍結之後通知監看草稿的撰寫檢視。</param>
    /// <param name="draftService">草稿服務（等待附件）。</param>
    /// <param name="timeProvider">凍結的時間（Date 標頭、延後寄送的時間檢查）與等待附件的計時。</param>
    /// <param name="random">換新 Message-ID 的亂數來源；正式環境是密碼學等級的亂數。</param>
    /// <param name="logger">日誌。</param>
    public SendFreezer(
        IStorageReader reader,
        IStorageWriter writer,
        IMessageAssembler assembler,
        SubmissionStore submissions,
        DraftStore drafts,
        DraftChangeFeed feed,
        IDraftService draftService,
        TimeProvider timeProvider,
        RandomFill random,
        ILogger<SendFreezer> logger)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(assembler);
        ArgumentNullException.ThrowIfNull(submissions);
        ArgumentNullException.ThrowIfNull(drafts);
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(draftService);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(random);
        ArgumentNullException.ThrowIfNull(logger);
        _reader = reader;
        _writer = writer;
        _assembler = assembler;
        _submissions = submissions;
        _drafts = drafts;
        _feed = feed;
        _draftService = draftService;
        _time = timeProvider;
        _random = random;
        _logger = logger;
    }

    /// <inheritdoc/>
    public Task<SendPreparation?> PrepareAsync(DraftId draft, string userText, int unfilledVariables, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userText);
        return _reader.ReadAsync<SendPreparation?>(
            (connection, transaction) =>
            {
                if (DraftReader.ReadState(connection, transaction, draft) is not { State: DraftState.Editing } state)
                {
                    return null;
                }

                SendIdentityStatus identity = state.Identity is not { } id ? SendIdentityStatus.NotSelected
                    : ReadIdentity(connection, transaction, id, state) is { Enabled: 1 } ? SendIdentityStatus.Available
                    : SendIdentityStatus.Unavailable;
                SendCheckResult check = SendCheck.Evaluate(new SendCheckFacts(
                    identity,
                    state.Addresses,
                    state.Subject,
                    [.. state.Attachments.Select(a => new SendCheckAttachment(a.Id, a.FileName, a.State, a.Size, a.IsInline))],
                    userText,
                    unfilledVariables));
                return new SendPreparation(
                    draft,
                    state.Revision,
                    check,
                    state.Attachments.Any(a => a.State == DraftAttachmentState.Adding),
                    state.Addresses);
            },
            cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<bool> WaitForAttachmentsAsync(DraftId draft, CancellationToken cancellationToken = default)
    {
        using var timeout = new CancellationTokenSource(ISendFreezer.AttachmentWait, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            await _draftService.WaitForAttachmentsAsync(draft, linked.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            LogAttachmentWaitTimedOut(draft.Value);
            return false;
        }
    }

    /// <inheritdoc/>
    public async Task<SendFreezeResult> FreezeAsync(SendFreezeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfLessThan(request.Countdown, TimeSpan.Zero, nameof(request));
        if (request.SendAt.HasValue && request.Countdown > TimeSpan.Zero)
        {
            throw new ArgumentException("A delayed send has no countdown.", nameof(request));
        }

        DateTimeOffset now = _time.GetLocalNow();
        if (request.SendAt is { } sendAt && sendAt <= now)
        {
            return Failed(request, SendFreezeStatus.SendTimeInPast);
        }

        Snapshot snapshot = await _reader.ReadAsync(
            (connection, transaction) => ReadSnapshot(connection, transaction, request, now),
            cancellationToken).ConfigureAwait(false);
        if (snapshot.Failure is { } failure)
        {
            return Failed(request, failure);
        }

        StoredAssembledMessage stored;
        try
        {
            stored = await _assembler.AssembleToStoreAsync(snapshot.Assembly!, cancellationToken).ConfigureAwait(false);
        }
        catch (MessageAssemblyException exception) when (exception.Reason == MessageAssemblyFailure.AttachmentContentMissing)
        {
            return Failed(request, SendFreezeStatus.AttachmentContentMissing);
        }

        (SendFreezeResult result, IReadOnlyDictionary<DraftId, DraftChangeKinds> changes) = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                SendFreezeResult written = Write(t, request, snapshot, stored);
                return (written, DraftStore.Changes(t).Snapshot());
            },
            cancellationToken).ConfigureAwait(false);
        _feed.Publish(changes);
        if (result.Submission is { } submission)
        {
            LogFrozen(request.Draft.Value, submission.Value, snapshot.MessageIdReplaced is not null);
        }
        else
        {
            LogNotFrozen(request.Draft.Value, result.Status);
        }

        return result;
    }

    private static IdentityRow? ReadIdentity(SqliteConnection connection, SqliteTransaction transaction, IdentityId identity, DraftEditState state) =>
        connection.QuerySingleOrDefault<IdentityRow>(IdentitySql, new { identity = identity.Value, account = state.Account.Value }, transaction);

    private static List<AttachmentRow> ReadAttachments(SqliteConnection connection, SqliteTransaction transaction, DraftId draft) =>
        connection.Query<AttachmentRow>(AttachmentsSql, new { id = draft.Value }, transaction).AsList();

    private static SubmissionReplyKind? ReplyKindOf(DraftKind kind) => kind switch
    {
        DraftKind.Reply or DraftKind.ReplyAll => SubmissionReplyKind.Reply,
        DraftKind.Forward or DraftKind.ForwardAsAttachment => SubmissionReplyKind.Forward,
        _ => null,
    };

    private SendFreezeResult Failed(SendFreezeRequest request, SendFreezeStatus status)
    {
        LogNotFrozen(request.Draft.Value, status);
        return new SendFreezeResult(status);
    }

    /// <summary>在讀取交易中確認可以凍結，並建立組裝的輸入（必要時換上新的 Message-ID）。</summary>
    private Snapshot ReadSnapshot(SqliteConnection connection, SqliteTransaction transaction, SendFreezeRequest request, DateTimeOffset now)
    {
        if (DraftReader.ReadState(connection, transaction, request.Draft) is not { State: DraftState.Editing } state)
        {
            return Snapshot.Fail(SendFreezeStatus.DraftNotEditable);
        }

        if (state.Revision != request.ExpectedRevision)
        {
            return Snapshot.Fail(SendFreezeStatus.DraftChanged);
        }

        if (state.Identity is not { } identity || ReadIdentity(connection, transaction, identity, state) is not { Enabled: 1 } row)
        {
            return Snapshot.Fail(SendFreezeStatus.IdentityUnavailable);
        }

        if (!state.Addresses.All.Any())
        {
            return Snapshot.Fail(SendFreezeStatus.NoRecipients);
        }

        if (state.Attachments.Any(a => a.State != DraftAttachmentState.Ready))
        {
            return Snapshot.Fail(SendFreezeStatus.AttachmentsNotReady);
        }

        MessageAssembly assembly = DraftAssemblyReader.Read(connection, transaction, request.Draft, MessageAssemblyPurpose.Submission, now)!;

        // 草稿建立之後換了不同網域的身分：Message-ID 的網域要跟著寄件者，換一個新的並在凍結時寫回草稿
        string? domain = DomainOf(row.Address);
        string? replacement = domain is null || DraftMessageId.DomainOf(state.MessageIdHeader) == domain
            ? null
            : DraftMessageId.Create(row.Address, _random);
        SubmissionReplyKind? replyKind = ReplyKindOf(state.Kind);
        return new Snapshot(
            replacement is null ? assembly : assembly with { MessageId = replacement },
            identity,
            state,
            ReadAttachments(connection, transaction, request.Draft),
            replyKind,
            replacement,
            null);
    }

    private static string? DomainOf(string address)
    {
        try
        {
            return DraftMessageId.AsciiDomainOf(address);
        }
        catch (ArgumentException)
        {
            // 位址的網域無法轉為 ASCII：沿用草稿原本的 Message-ID，不因此擋下寄送
            return null;
        }
    }

    /// <summary>寫入交易：以修訂、附件與身分為條件，換新 Message-ID、建立寄送、草稿改為已提交。</summary>
    private SendFreezeResult Write(IWriteTransaction t, SendFreezeRequest request, Snapshot snapshot, StoredAssembledMessage stored)
    {
        DraftRow? draft = t.Connection.QuerySingleOrDefault<DraftRow>(DraftSql, new { id = request.Draft.Value }, t.Transaction);
        if (draft is not { State: "editing" })
        {
            return new SendFreezeResult(SendFreezeStatus.DraftNotEditable);
        }

        if (draft.Revision != request.ExpectedRevision
            || draft.Identity != snapshot.Identity.Value
            || !ReadAttachments(t.Connection, t.Transaction, request.Draft).SequenceEqual(snapshot.Attachments))
        {
            return new SendFreezeResult(SendFreezeStatus.DraftChanged);
        }

        IdentityRow? identity = t.Connection.QuerySingleOrDefault<IdentityRow>(
            IdentitySql,
            new { identity = snapshot.Identity.Value, account = draft.Account },
            t.Transaction);
        if (identity is not { Enabled: 1 })
        {
            return new SendFreezeResult(SendFreezeStatus.IdentityUnavailable);
        }

        if (request.SendAt is { } sendAt && sendAt <= _time.GetUtcNow())
        {
            return new SendFreezeResult(SendFreezeStatus.SendTimeInPast);
        }

        if (snapshot.MessageIdReplaced is { } replacement)
        {
            _drafts.ReplaceMessageId(t, request.Draft, replacement);
        }

        DraftEditState state = snapshot.State;
        SubmissionId submission = _submissions.Create(t, new NewSubmission
        {
            Draft = request.Draft,
            Account = state.Account,
            Identity = snapshot.Identity,
            Content = stored.Content,
            Size = stored.Size,
            Envelope = stored.Envelope!,
            MessageId = stored.MessageId,
            Action = snapshot.ReplyKind is null ? SendAction.Send : request.Action,
            SourceMessage = snapshot.ReplyKind is null ? null : state.Source,
            ReplyKind = snapshot.ReplyKind,
            Subject = state.Subject,
            Recipients = [.. state.Addresses.All],
            Countdown = request.Countdown,
            SendAt = request.SendAt,
        });
        if (request.Reminder is { } reminder)
        {
            ReminderRequests.Record(t, submission, reminder, _time.GetUtcNow());
        }

        return new SendFreezeResult(SendFreezeStatus.Frozen, submission);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Draft {DraftId} was frozen into submission {SubmissionId} (new Message-ID: {MessageIdReplaced})")]
    private partial void LogFrozen(long draftId, long submissionId, bool messageIdReplaced);

    [LoggerMessage(Level = LogLevel.Information, Message = "Draft {DraftId} was not frozen: {Status}")]
    private partial void LogNotFrozen(long draftId, SendFreezeStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Draft {DraftId} still had attachments being added when the wait before sending ended")]
    private partial void LogAttachmentWaitTimedOut(long draftId);

    /// <summary>讀取交易的結果：可以凍結時是組裝的輸入與寫入時要比對的條件，否則是失敗的原因。</summary>
    private sealed record Snapshot(
        MessageAssembly? Assembly,
        IdentityId Identity,
        DraftEditState State,
        IReadOnlyList<AttachmentRow> Attachments,
        SubmissionReplyKind? ReplyKind,
        string? MessageIdReplaced,
        SendFreezeStatus? Failure)
    {
        public static Snapshot Fail(SendFreezeStatus status) => new(null, default, null!, [], null, null, status);
    }

#pragma warning disable CA1812 // 由 Dapper 以反射建立
    private sealed record IdentityRow
    {
        public string Address { get; init; } = string.Empty;

        public long Enabled { get; init; }
    }

    private sealed record DraftRow
    {
        public long Revision { get; init; }

        public string State { get; init; } = string.Empty;

        public long? Identity { get; init; }

        public long Account { get; init; }
    }

    private sealed record AttachmentRow
    {
        public long Id { get; init; }

        public string? ContentHash { get; init; }
    }
#pragma warning restore CA1812
}
