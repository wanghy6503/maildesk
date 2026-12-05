using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Compose.Recipients;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Compose;

/// <summary>
/// 記憶體中的草稿服務：保存寫入新的修訂並更新狀態，呼叫都記錄下來；需要控制完成時機的保存以 <see cref="SaveGate"/> 擋住。
/// </summary>
internal sealed class FakeDraftService : IDraftService
{
    private readonly Dictionary<DraftId, List<Action<DraftChangeKinds>>> _watchers = [];
    private long _nextAttachment = 100;

    public Dictionary<DraftId, DraftEditState> States { get; } = [];

    public List<DraftSaveRequest> Saves { get; } = [];

    public List<DraftCreateRequest> Creates { get; } = [];

    public List<DraftId> Opened { get; } = [];

    public List<DraftId> ClosedDrafts { get; } = [];

    public List<DraftId> Discarded { get; } = [];

    public List<DraftId> UndoneDiscards { get; } = [];

    public List<(DraftId Draft, long Attachment)> Removed { get; } = [];

    public List<(DraftId Draft, long Attachment)> Retried { get; } = [];

    public List<(string Name, string Type)> PastedImages { get; } = [];

    public Dictionary<MessageId, DraftId> ReplyDrafts { get; } = [];

    /// <summary>設定時每次保存等待它完成（之後換一個新的才會再擋住）。</summary>
    public TaskCompletionSource? SaveGate { get; set; }

    /// <summary>保存的結果；預設寫入新的修訂。</summary>
    public Func<DraftSaveRequest, DraftSaveStatus> SaveStatus { get; set; } = _ => DraftSaveStatus.Saved;

    public Func<DraftCreateRequest, DraftCreateResult> CreateResult { get; set; } = _ => new DraftCreateResult(DraftCreateStatus.NoAccount, null);

    /// <summary>加入檔案的結果；預設每個檔案都以加入中加入。</summary>
    public Func<string, AttachmentAddStatus> AddStatus { get; set; } = _ => AttachmentAddStatus.Added;

    public AttachmentAddStatus PasteStatus { get; set; } = AttachmentAddStatus.Added;

    public DateTimeOffset Now { get; set; } = new(2026, 12, 6, 9, 30, 0, TimeSpan.Zero);

    public DraftEditState Add(DraftEditState state)
    {
        States[state.Id] = state;
        return state;
    }

    public void RaiseChanged(DraftId draft, DraftChangeKinds kinds)
    {
        foreach (Action<DraftChangeKinds> watcher in _watchers.GetValueOrDefault(draft, []).ToList())
        {
            watcher(kinds);
        }
    }

    public void Update(DraftId draft, Func<DraftEditState, DraftEditState> change) => States[draft] = change(States[draft]);

    public Task<DraftCreateResult> CreateAsync(DraftCreateRequest request, CancellationToken cancellationToken = default)
    {
        Creates.Add(request);
        return Task.FromResult(CreateResult(request));
    }

    public Task<DraftId?> FindReplyDraftAsync(MessageId target, CancellationToken cancellationToken = default) =>
        Task.FromResult(ReplyDrafts.TryGetValue(target, out DraftId draft) ? draft : (DraftId?)null);

    public Task<DraftEditState?> GetAsync(DraftId draft, CancellationToken cancellationToken = default) =>
        Task.FromResult(States.GetValueOrDefault(draft));

    public async Task<DraftSaveResult> SaveAsync(DraftSaveRequest request, CancellationToken cancellationToken = default)
    {
        Saves.Add(request);
        if (SaveGate is { } gate)
        {
            await gate.Task;
        }

        DraftSaveStatus status = SaveStatus(request);
        DraftEditState state = States[request.Draft];
        if (status != DraftSaveStatus.Saved)
        {
            return new DraftSaveResult(status, state.Revision, null);
        }

        if (request.ExpectedRevision != state.Revision)
        {
            return new DraftSaveResult(DraftSaveStatus.Conflict, state.Revision, null);
        }

        States[request.Draft] = state with
        {
            Revision = state.Revision + 1,
            Identity = request.Identity,
            Addresses = request.Addresses,
            Subject = request.Subject,
            Format = request.Format,
            IsPristine = state.IsPristine && !request.UserModified,
            SavedAt = Now,
            Document = request.Document,
            BodyHtml = request.Html,
            BodyText = request.Text,
            ImportHtml = null,
        };
        return new DraftSaveResult(DraftSaveStatus.Saved, state.Revision + 1, Now);
    }

    public Task<IReadOnlyList<AttachmentAddResult>> AddFilesAsync(DraftId draft, IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
    {
        List<AttachmentAddResult> results = [];
        foreach (string path in paths)
        {
            AttachmentAddStatus status = AddStatus(path);
            long? id = null;
            if (status == AttachmentAddStatus.Added)
            {
                id = ++_nextAttachment;
                AddAttachment(draft, new DraftAttachment(id.Value, Path.GetFileName(path), "application/octet-stream", 1000, DraftAttachmentState.Adding) { Source = DraftAttachmentSource.File });
            }

            results.Add(new AttachmentAddResult(path, status, id));
        }

        return Task.FromResult<IReadOnlyList<AttachmentAddResult>>(results);
    }

    public Task<PastedImageResult> AddPastedImageAsync(DraftId draft, string fileName, string contentType, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
    {
        PastedImages.Add((fileName, contentType));
        if (PasteStatus != AttachmentAddStatus.Added)
        {
            return Task.FromResult(new PastedImageResult(PasteStatus, null, null));
        }

        long id = ++_nextAttachment;
        string? contentId = States[draft].Format == DraftFormat.Html ? $"image{id}@example.com" : null;
        AddAttachment(draft, new DraftAttachment(id, fileName, contentType, content.Length, DraftAttachmentState.Ready) { ContentId = contentId, Source = DraftAttachmentSource.Paste });
        return Task.FromResult(new PastedImageResult(AttachmentAddStatus.Added, id, contentId));
    }

    public Task<bool> RemoveAttachmentAsync(DraftId draft, long attachment, CancellationToken cancellationToken = default)
    {
        Removed.Add((draft, attachment));
        Update(draft, state => state with { Attachments = [.. state.Attachments.Where(candidate => candidate.Id != attachment)] });
        return Task.FromResult(true);
    }

    public Task<bool> RetryAttachmentAsync(DraftId draft, long attachment, CancellationToken cancellationToken = default)
    {
        Retried.Add((draft, attachment));
        SetAttachmentState(draft, attachment, DraftAttachmentState.Adding, failure: null);
        return Task.FromResult(true);
    }

    public Task<DraftAttachmentContent?> OpenAttachmentAsync(DraftId draft, long attachment, CancellationToken cancellationToken = default) =>
        Task.FromResult<DraftAttachmentContent?>(new DraftAttachmentContent(new MemoryStream([0x89, 0x50, 0x4E, 0x47]), "image/png", "image.png", 4));

    public Task WaitForAttachmentsAsync(DraftId draft, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<bool> OpenAsync(DraftId draft, CancellationToken cancellationToken = default)
    {
        Opened.Add(draft);
        return Task.FromResult(States.TryGetValue(draft, out DraftEditState? state) && state.State == DraftState.Editing);
    }

    public Task<DraftCloseResult> CloseAsync(DraftId draft, CancellationToken cancellationToken = default)
    {
        ClosedDrafts.Add(draft);
        if (!States.TryGetValue(draft, out DraftEditState? state))
        {
            return Task.FromResult(DraftCloseResult.NotFound);
        }

        if (state is { State: DraftState.Editing, IsPristine: true })
        {
            States.Remove(draft);
            return Task.FromResult(DraftCloseResult.Deleted);
        }

        return Task.FromResult(DraftCloseResult.Closed);
    }

    public Task<bool> DiscardAsync(DraftId draft, CancellationToken cancellationToken = default)
    {
        Discarded.Add(draft);
        if (States.GetValueOrDefault(draft) is not { State: DraftState.Editing })
        {
            return Task.FromResult(false);
        }

        Update(draft, state => state with { State = DraftState.Discarded });
        return Task.FromResult(true);
    }

    public Task<bool> UndoDiscardAsync(DraftId draft, CancellationToken cancellationToken = default)
    {
        UndoneDiscards.Add(draft);
        if (States.GetValueOrDefault(draft) is not { State: DraftState.Discarded })
        {
            return Task.FromResult(false);
        }

        Update(draft, state => state with { State = DraftState.Editing });
        return Task.FromResult(true);
    }

    public Task<DraftId?> DiscardServerDraftAsync(MessageId message, CancellationToken cancellationToken = default) => Task.FromResult<DraftId?>(null);

    public Task<DraftAdoptResult> AdoptAsync(MessageId message, CancellationToken cancellationToken = default) =>
        Task.FromResult(new DraftAdoptResult(DraftAdoptStatus.NotAdoptable, null));

    public Task<IReadOnlyList<RecoveredDraft>> RecoverAfterCrashAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<RecoveredDraft>>([]);

    public Task<string> RenderQuoteAsync(DraftId draft, string quoteHtml, CancellationToken cancellationToken = default) =>
        Task.FromResult("rendered:" + quoteHtml);

    public Task<DraftQuote?> RefreshQuoteAsync(DraftId draft, CancellationToken cancellationToken = default) => Task.FromResult<DraftQuote?>(null);

    public IDisposable Watch(DraftId draft, Action<DraftChangeKinds> changed)
    {
        if (!_watchers.TryGetValue(draft, out List<Action<DraftChangeKinds>>? watchers))
        {
            _watchers[draft] = watchers = [];
        }

        watchers.Add(changed);
        return new Subscription(() => watchers.Remove(changed));
    }

    public void SetAttachmentState(DraftId draft, long attachment, DraftAttachmentState state, DraftAttachmentFailure? failure, bool canRetry = true) =>
        Update(draft, current => current with
        {
            Attachments = [.. current.Attachments.Select(candidate => candidate.Id == attachment ? candidate with { State = state, Failure = failure, CanRetry = canRetry } : candidate)],
        });

    private void AddAttachment(DraftId draft, DraftAttachment attachment) =>
        Update(draft, state => state with { Attachments = [.. state.Attachments, attachment], IsPristine = false });

    private sealed class Subscription(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}

internal sealed class FakeIdentities(params SendingIdentity[] identities) : IIdentityDirectory
{
    public List<SendingIdentity> All { get; } = [.. identities];

    public Task<IReadOnlyList<SendingIdentity>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SendingIdentity>>([.. All]);
}

internal sealed class FakeSignatures : ISignatureSource
{
    public Dictionary<SignatureId, SignatureContent> Signatures { get; } = [];

    public Task<SignatureContent?> GetAsync(SignatureId signature, CancellationToken cancellationToken = default) =>
        Task.FromResult(Signatures.GetValueOrDefault(signature));
}

/// <summary>記錄承載者收到的要求。</summary>
internal sealed class FakeComposeHost : IComposeHost
{
    public List<ComposeViewModel> InlineShown { get; } = [];

    public List<ComposeViewModel> WindowsShown { get; } = [];

    public List<ComposeViewModel> Activated { get; } = [];

    public List<ComposeViewModel> Removed { get; } = [];

    public void ShowInline(ComposeViewModel compose) => InlineShown.Add(compose);

    public void ShowWindow(ComposeViewModel compose) => WindowsShown.Add(compose);

    public void Activate(ComposeViewModel compose) => Activated.Add(compose);

    public void Remove(ComposeViewModel compose) => Removed.Add(compose);
}

internal static class ComposeTest
{
    public static readonly AccountId Work = new(1);
    public static readonly AccountId Personal = new(2);

    public static readonly SendingIdentity WorkAccount = new(new IdentityId(11), Work, "me@example.com", "Me", null, new SignatureId(501), true, 0, 1);
    public static readonly SendingIdentity WorkAlias = new(new IdentityId(12), Work, "sales@example.com", "Sales", null, new SignatureId(502), false, 1, 1);
    public static readonly SendingIdentity PersonalAccount = new(new IdentityId(21), Personal, "me@example.org", string.Empty, null, null, true, 0, 1);

    /// <summary>自動儲存等待沒有新改變的時間。</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(300);

    public static readonly ThreadId ReplyThread = new(7);
    public static readonly MessageId Source = new(70);

    public static DraftEditState State(
        long id,
        DraftKind kind = DraftKind.New,
        IdentityId? identity = null,
        DraftAddresses? addresses = null,
        string subject = "",
        DraftFormat format = DraftFormat.Html,
        AccountId? account = null) =>
        new(
            new DraftId(id),
            account ?? Work,
            kind,
            DraftState.Editing,
            identity,
            addresses ?? DraftAddresses.Empty,
            subject,
            format,
            Revision: 1,
            IsPristine: true,
            SavedAt: new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero),
            new DraftServerStatus(DraftServerState.Pending))
        {
            Document = format == DraftFormat.Html ? """{"type":"doc","content":[{"type":"paragraph"}]}""" : """{"type":"doc","content":[{"type":"paragraph"}]}""",
            Thread = kind == DraftKind.New ? new ThreadId(1000 + id) : ReplyThread,
            Source = kind == DraftKind.New ? null : Source,
        };

    public static DraftAddresses To(params string[] addresses) => new([.. addresses.Select(address => new EmailAddress(null, address))], [], []);

    /// <summary>含簽名節點的 HTML 文件。</summary>
    public static string DocumentWithSignature(string signatureId) =>
        "{\"type\":\"doc\",\"content\":[{\"type\":\"paragraph\"},{\"type\":\"signature\",\"attrs\":{\"id\":\"" + signatureId
        + "\",\"html\":\"<p>Sig</p>\",\"text\":\"Sig\"}}]}";

    /// <summary>含引文節點的 HTML 文件。</summary>
    public static string DocumentWithQuote(string html) =>
        "{\"type\":\"doc\",\"content\":[{\"type\":\"paragraph\"},{\"type\":\"quote\",\"attrs\":{\"sourceMessageId\":\"<source@example.com>\",\"kind\":\"reply\",\"attribution\":\"A wrote:\",\"html\":\"" + html
        + "\",\"text\":\"Hi\",\"collapsed\":true}}]}";

    /// <summary>反覆讓出執行緒直到條件成立；非同步的接續可能排在測試框架的同步內容上。</summary>
    public static async Task EventuallyAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail("The condition did not become true.");
            }

            await Task.Delay(1, TestContext.Current.CancellationToken);
        }
    }
}

/// <summary>撰寫檢視測試的環境：記憶體中的草稿服務、身分、假的編輯器與可以推進的時間。</summary>
internal sealed class ComposeHarness
{
    public ComposeHarness(params SendingIdentity[] identities)
    {
        Identities = new FakeIdentities(identities.Length == 0 ? [ComposeTest.WorkAccount] : identities);
        Toasts = FeedbackTest.Create(() => new ToastService(Time, new RecordingAnnouncer()));
        Services = new ComposeServices(Drafts, Identities, new FakeSuggestions(), Time, new InlineSynchronizationContext())
        {
            Signatures = Signatures,
            Toasts = Toasts,
            ReportFailure = Failures.Add,
        };
    }

    public FakeDraftService Drafts { get; } = new();

    public FakeIdentities Identities { get; }

    public FakeSignatures Signatures { get; } = new();

    public FakeTime Time { get; } = new();

    public ToastService Toasts { get; }

    public List<Exception> Failures { get; } = [];

    public ComposeServices Services { get; }

    /// <summary>載入草稿並接上一個已就緒、已載入文件的假編輯器。</summary>
    public async Task<(ComposeViewModel Compose, Editor.FakeComposeEditor Editor)> OpenAsync(DraftEditState state)
    {
        Drafts.Add(state);
        var compose = new ComposeViewModel(state.Id, Services);
        Assert.True(await compose.LoadAsync(TestContext.Current.CancellationToken));
        var editor = new Editor.FakeComposeEditor();
        compose.AttachEditor(editor);
        editor.RaiseReady();
        await ComposeTest.EventuallyAsync(() => editor.Documents.Count + editor.ImportedHtml.Count > 0);
        return (compose, editor);
    }
}
