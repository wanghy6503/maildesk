using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Compose;

namespace MailDesk.Presentation.Tests.Drafts;

/// <summary>記下每次呼叫的草稿服務；草稿的狀態與每個呼叫的結果由測試指定。只實作草稿卡片與當機復原用到的成員。</summary>
internal sealed class FakeDraftService : IDraftService
{
    public Dictionary<DraftId, DraftEditState> Drafts { get; } = [];

    public List<string> Calls { get; } = [];

    /// <summary>捨棄的結果；預設成功。</summary>
    public bool DiscardResult { get; set; } = true;

    /// <summary>復原捨棄的結果；預設成功。</summary>
    public bool UndoResult { get; set; } = true;

    /// <summary>捨棄伺服器草稿時建立的墓碑；<see langword="null"/> 表示無法捨棄。</summary>
    public DraftId? ServerTombstone { get; set; } = new(900);

    public DraftAdoptResult AdoptResult { get; set; } = new(DraftAdoptStatus.Created, new DraftId(800));

    public IReadOnlyList<RecoveredDraft> Recovered { get; set; } = [];

    /// <summary>加入一份編輯中的草稿。</summary>
    public void Add(long id, string subject, long? conflictOf = null) =>
        Drafts[new DraftId(id)] = new DraftEditState(
            new DraftId(id),
            new AccountId(1),
            DraftKind.New,
            DraftState.Editing,
            null,
            DraftAddresses.Empty,
            subject,
            DraftFormat.Html,
            1,
            false,
            DateTimeOffset.UnixEpoch,
            new DraftServerStatus(DraftServerState.LocalOnly))
        {
            ConflictOf = conflictOf is { } original ? new DraftId(original) : null,
        };

    public Task<DraftEditState?> GetAsync(DraftId draft, CancellationToken cancellationToken = default) =>
        Task.FromResult(Drafts.GetValueOrDefault(draft));

    public Task<bool> DiscardAsync(DraftId draft, CancellationToken cancellationToken = default)
    {
        Calls.Add($"discard {draft.Value}");
        return Task.FromResult(DiscardResult);
    }

    public Task<bool> UndoDiscardAsync(DraftId draft, CancellationToken cancellationToken = default)
    {
        Calls.Add($"undo {draft.Value}");
        return Task.FromResult(UndoResult);
    }

    public Task<DraftId?> DiscardServerDraftAsync(MessageId message, CancellationToken cancellationToken = default)
    {
        Calls.Add($"discard server {message.Value}");
        return Task.FromResult(ServerTombstone);
    }

    public Task<DraftAdoptResult> AdoptAsync(MessageId message, CancellationToken cancellationToken = default)
    {
        Calls.Add($"adopt {message.Value}");
        return Task.FromResult(AdoptResult);
    }

    public Task<IReadOnlyList<RecoveredDraft>> RecoverAfterCrashAsync(CancellationToken cancellationToken = default)
    {
        Calls.Add("recover");
        return Task.FromResult(Recovered);
    }

    public Task<DraftCreateResult> CreateAsync(DraftCreateRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<DraftId?> FindReplyDraftAsync(MessageId target, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<DraftSaveResult> SaveAsync(DraftSaveRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<AttachmentAddResult>> AddFilesAsync(DraftId draft, IReadOnlyList<string> paths, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<PastedImageResult> AddPastedImageAsync(DraftId draft, string fileName, string contentType, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<bool> RemoveAttachmentAsync(DraftId draft, long attachment, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<bool> RetryAttachmentAsync(DraftId draft, long attachment, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<DraftAttachmentContent?> OpenAttachmentAsync(DraftId draft, long attachment, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task WaitForAttachmentsAsync(DraftId draft, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<bool> OpenAsync(DraftId draft, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<DraftCloseResult> CloseAsync(DraftId draft, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<string> RenderQuoteAsync(DraftId draft, string quoteHtml, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<DraftQuote?> RefreshQuoteAsync(DraftId draft, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public IDisposable Watch(DraftId draft, Action<DraftChangeKinds> changed) => throw new NotSupportedException();
}

/// <summary>記下開啟的草稿的撰寫入口。</summary>
internal sealed class FakeComposeLauncher : IComposeLauncher
{
    public List<DraftId> Opened { get; } = [];

    /// <summary>開啟的結果；預設成功。</summary>
    public bool OpenResult { get; set; } = true;

    public Task<bool> OpenDraftAsync(DraftId draft, CancellationToken cancellationToken = default)
    {
        Opened.Add(draft);
        return Task.FromResult(OpenResult);
    }

    public Task<bool> StartFromMessageAsync(MessageId source, DraftKind kind, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<bool> NewMessageAsync(AccountId? viewAccount, MailtoMessage? mailto = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
