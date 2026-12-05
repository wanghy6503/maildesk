using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Sending.Freezing;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Tests.Compose;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;

namespace MailDesk.Infrastructure.Tests.Sending.Freezing;

/// <summary>
/// 凍結的測試環境：草稿服務的測試環境（記憶體中的資料庫、暫存的內容檔案區、可以推進的時間），
/// 加上真正的 MIME 組裝、寄送的狀態機（以真正的草稿儲存為草稿參與者）與凍結服務。
/// </summary>
internal sealed class FreezeFixture : IAsyncDisposable
{
    private readonly SubmissionChangeNotifier _notifier;
    private byte _random = 200;

    public FreezeFixture()
    {
        // 寄送的通知以寫入者上的下一個請求為界線；測試用的儲存在呼叫端的執行緒上立即執行，不能在交易之中再排入請求
        _notifier = new SubmissionChangeNotifier(new IdleWriter(), Compose.Database);
        Assembler = new MessageAssembler(Compose.Content, Fill);
        Submissions = new SubmissionStore(Compose.Drafts, _notifier, Compose.Time, NullLogger<SubmissionStore>.Instance);
        Freezer = CreateFreezer(Compose.Service);
    }

    public ComposeFixture Compose { get; } = new();

    public MessageAssembler Assembler { get; }

    public SubmissionStore Submissions { get; }

    public SendFreezer Freezer { get; }

    public static DraftSaveRequest Save(DraftId draft, long revision, IdentityId? identity, string subject, DraftAddresses? addresses = null) =>
        new(
            draft,
            revision,
            identity,
            addresses ?? new DraftAddresses([new EmailAddress("Bob", "bob@example.org")], [], []),
            subject,
            DraftFormat.Html,
            """{"type":"doc","content":[{"type":"paragraph"}]}""",
            $"<p>{subject}</p>",
            subject,
            UserModified: true);

    public SendFreezer CreateFreezer(IDraftService drafts) => new(
        Compose.Storage,
        Compose.Storage,
        Assembler,
        Submissions,
        Compose.Drafts,
        Compose.Feed,
        drafts,
        Compose.Time,
        Fill,
        NullLogger<SendFreezer>.Instance);

    /// <summary>新信並保存一次（修訂 2）：寄件身分、主旨與收件者（預設一位收件者）。</summary>
    public async Task<DraftId> DraftAsync(IdentityId? identity, string subject, DraftAddresses? addresses = null)
    {
        DraftCreateResult created = await Compose.Service.CreateAsync(new DraftCreateRequest(DraftKind.New, DraftFormat.Html), ComposeFixture.Token);
        DraftId draft = created.Draft!.Value;
        DraftSaveResult saved = await Compose.Service.SaveAsync(Save(draft, 1, identity, subject, addresses), ComposeFixture.Token);
        Assert.Equal((DraftSaveStatus.Saved, 2L), (saved.Status, saved.Revision));
        return draft;
    }

    /// <summary>帳號的另一個身分（別名）。</summary>
    public Task<IdentityId> AliasAsync(ComposeAccount account, string address) =>
        Compose.WriteAsync(t => new IdentityId(t.Connection.ExecuteScalar<long>(
            "INSERT INTO identity (account_id, address, display_name, sort_order, created_at) VALUES (@account, @address, 'Sales', 1, 0) RETURNING id",
            new { account = account.Id.Value, address },
            t.Transaction)));

    public SubmissionRow Submission(SubmissionId submission) =>
        Compose.Query<SubmissionRow>(
            """
            SELECT state AS State, is_delayed AS IsDelayed, send_action AS SendAction, header_message_id AS HeaderMessageId,
                   content_hash AS ContentHash, reply_kind AS ReplyKind, source_message_id AS SourceMessageId
            FROM submission WHERE id = @id
            """,
            new { id = submission.Value }).Single();

    /// <summary>快照的位元組解析成的郵件。</summary>
    public MimeMessage Snapshot(string contentHash)
    {
        Assert.True(Compose.Content.TryOpenRead(ContentHash.Parse(contentHash), out Stream? stream));
        using (stream)
        {
            return MimeMessage.Load(stream);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _notifier.Dispose();
        await Compose.DisposeAsync();
    }

    private void Fill(Span<byte> buffer)
    {
        for (int i = 0; i < buffer.Length; i++)
        {
            buffer[i] = _random++;
        }
    }

    internal sealed record SubmissionRow
    {
        public string State { get; init; } = string.Empty;

        public long IsDelayed { get; init; }

        public string SendAction { get; init; } = string.Empty;

        public string HeaderMessageId { get; init; } = string.Empty;

        public string ContentHash { get; init; } = string.Empty;

        public string? ReplyKind { get; init; }

        public long? SourceMessageId { get; init; }
    }

    /// <summary>不執行任何請求的寫入者：只給寄送的通知排入界線用。</summary>
    private sealed class IdleWriter : IStorageWriter
    {
        public Task<T> ExecuteAsync<T>(WritePriority priority, ChangeOrigin origin, Func<IWriteTransaction, T> work, CancellationToken cancellationToken = default) =>
            Task.FromResult(default(T)!);
    }
}

/// <summary>附件永遠加入不完的草稿服務：等待附件直到被取消，其他都交給真正的服務。</summary>
internal sealed class StuckAttachmentDrafts(IDraftService inner) : IDraftService
{
    public Task WaitForAttachmentsAsync(DraftId draft, CancellationToken cancellationToken = default) =>
        Task.Delay(Timeout.Infinite, cancellationToken);

    public Task<DraftCreateResult> CreateAsync(DraftCreateRequest request, CancellationToken cancellationToken = default) => inner.CreateAsync(request, cancellationToken);

    public Task<DraftId?> FindReplyDraftAsync(MessageId target, CancellationToken cancellationToken = default) => inner.FindReplyDraftAsync(target, cancellationToken);

    public Task<DraftEditState?> GetAsync(DraftId draft, CancellationToken cancellationToken = default) => inner.GetAsync(draft, cancellationToken);

    public Task<DraftSaveResult> SaveAsync(DraftSaveRequest request, CancellationToken cancellationToken = default) => inner.SaveAsync(request, cancellationToken);

    public Task<IReadOnlyList<AttachmentAddResult>> AddFilesAsync(DraftId draft, IReadOnlyList<string> paths, CancellationToken cancellationToken = default) =>
        inner.AddFilesAsync(draft, paths, cancellationToken);

    public Task<PastedImageResult> AddPastedImageAsync(DraftId draft, string fileName, string contentType, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default) =>
        inner.AddPastedImageAsync(draft, fileName, contentType, content, cancellationToken);

    public Task<bool> RemoveAttachmentAsync(DraftId draft, long attachment, CancellationToken cancellationToken = default) => inner.RemoveAttachmentAsync(draft, attachment, cancellationToken);

    public Task<bool> RetryAttachmentAsync(DraftId draft, long attachment, CancellationToken cancellationToken = default) => inner.RetryAttachmentAsync(draft, attachment, cancellationToken);

    public Task<DraftAttachmentContent?> OpenAttachmentAsync(DraftId draft, long attachment, CancellationToken cancellationToken = default) =>
        inner.OpenAttachmentAsync(draft, attachment, cancellationToken);

    public Task<bool> OpenAsync(DraftId draft, CancellationToken cancellationToken = default) => inner.OpenAsync(draft, cancellationToken);

    public Task<DraftCloseResult> CloseAsync(DraftId draft, CancellationToken cancellationToken = default) => inner.CloseAsync(draft, cancellationToken);

    public Task<bool> DiscardAsync(DraftId draft, CancellationToken cancellationToken = default) => inner.DiscardAsync(draft, cancellationToken);

    public Task<bool> UndoDiscardAsync(DraftId draft, CancellationToken cancellationToken = default) => inner.UndoDiscardAsync(draft, cancellationToken);

    public Task<DraftId?> DiscardServerDraftAsync(MessageId message, CancellationToken cancellationToken = default) => inner.DiscardServerDraftAsync(message, cancellationToken);

    public Task<DraftAdoptResult> AdoptAsync(MessageId message, CancellationToken cancellationToken = default) => inner.AdoptAsync(message, cancellationToken);

    public Task<IReadOnlyList<RecoveredDraft>> RecoverAfterCrashAsync(CancellationToken cancellationToken = default) => inner.RecoverAfterCrashAsync(cancellationToken);

    public Task<string> RenderQuoteAsync(DraftId draft, string quoteHtml, CancellationToken cancellationToken = default) => inner.RenderQuoteAsync(draft, quoteHtml, cancellationToken);

    public Task<DraftQuote?> RefreshQuoteAsync(DraftId draft, CancellationToken cancellationToken = default) => inner.RefreshQuoteAsync(draft, cancellationToken);

    public IDisposable Watch(DraftId draft, Action<DraftChangeKinds> changed) => inner.Watch(draft, changed);
}
