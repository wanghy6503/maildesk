using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Snooze;
using MailDesk.Presentation.Ai.Proposals;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Operations;

namespace MailDesk.Presentation.Tests.Ai.Proposals;

/// <summary>
/// 提案的測試環境：記憶體中的提案保存（狀態轉換與真正的保存相同），以及記錄每一次呼叫的郵件操作、復原、稍後處理、草稿與撰寫入口。
/// 帳號 1 以資料夾分類（討論串 1 ～ 30），帳號 2 使用標籤（討論串 40 ～ 49）。
/// </summary>
internal sealed class ProposalHarness
{
    public static readonly AiProposalOrigin Chat = new(AiClientKind.Assistant, "chat-1", "Assistant");
    public static readonly AiProposalOrigin OtherChat = new(AiClientKind.Assistant, "chat-2", "Assistant");
    public static readonly AiProposalOrigin Agent = new(AiClientKind.Mcp, "mcp-1", "Desk agent");

    public static readonly SendingIdentity WorkIdentity = new(new IdentityId(1), Ops.Work, "me@example.com", "Me", null, null, IsAccountIdentity: true, 0, 1);
    public static readonly SendingIdentity WorkAlias = new(new IdentityId(2), Ops.Work, "sales@example.com", "Sales", null, null, IsAccountIdentity: false, 1, 1);
    public static readonly SendingIdentity PersonalIdentity = new(new IdentityId(3), Ops.Personal, "me@example.org", "Me", null, null, IsAccountIdentity: true, 0, 1);

    public ProposalHarness()
    {
        Toasts = FeedbackTest.Create(() => new ToastService(new FakeTime(), new RecordingAnnouncer()));
        Store = new FakeProposalStore(Time);
        Facts = new FakeOperationFacts()
            .With(Ops.FolderAccount(), [.. Enumerable.Range(1, 30).Select(i => (long)i)])
            .With(Ops.LabelAccount(), [.. Enumerable.Range(40, 10).Select(i => (long)i)]);
        Executor = new AiProposalExecutor(new AiProposalExecutionServices(
            Store,
            Policy,
            Operations,
            Undo,
            Snooze,
            Drafts,
            Compose,
            Identities,
            Facts,
            Memory,
            Toasts,
            Time,
            () => DraftFormat.Html,
            Failures.Add));
        CardServices = new AiProposalCardServices(Executor, Facts, Time, Failures.Add);
    }

    public FixedTimeProvider Time { get; } = new(FixedTimeProvider.Thursday);

    public FakeProposalStore Store { get; }

    public FakeAccessPolicy Policy { get; } = new();

    public FakeMailOperations Operations { get; } = new();

    public FakeUndoHistory Undo { get; } = new();

    public FakeSnoozeService Snooze { get; } = new();

    public RecordingDraftService Drafts { get; } = new();

    public RecordingComposeLauncher Compose { get; } = new();

    public FakeIdentityDirectory Identities { get; } = new(WorkIdentity, WorkAlias, PersonalIdentity);

    public FakeOperationFacts Facts { get; }

    public AiProposalMemory Memory { get; } = new();

    public ToastService Toasts { get; }

    public List<Exception> Failures { get; } = [];

    public AiProposalExecutor Executor { get; }

    public AiProposalCardServices CardServices { get; }

    /// <summary>
    /// 任何會造成副作用的呼叫：郵件操作、加入或復原堆疊、稍後處理、草稿的建立與保存、撰寫視窗的開啟。存取政策的檢查不算。
    /// </summary>
    public int SideEffects =>
        Operations.Calls.Count + Undo.Pushed.Count + Undo.Undone.Count + Snooze.Calls.Count + Drafts.Calls.Count + Compose.Calls.Count;

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>經由提案的入口（工具與代理使用的介面）建立提案。</summary>
    public async Task<AiProposalId> SubmitAsync(AiProposalKind kind, long[] threads, AiProposalParameters? parameters = null, AiProposalOrigin? origin = null, string? explanation = null) =>
        await ((IAiProposalSink)Store).SubmitAsync(
            new AiProposalRequest(origin ?? Chat, kind, [.. threads.Select(id => new ThreadId(id))], parameters ?? NoProposalParameters.Instance, explanation),
            Token);

    public Task<AiProposal?> GetAsync(AiProposalId id) => Store.GetAsync(id, Token);

    public AiProposalCardViewModel Card(AiProposal proposal) => new(proposal, [WorkIdentity, WorkAlias, PersonalIdentity], CardServices);

    public static DraftParameters Draft(params string[] to) => new(Ops.Work, to, ["cc@example.org"], [], "Hello", "First line\nSecond line");
}

/// <summary>
/// 記憶體中的提案保存：與真正的保存相同的狀態轉換（只有待確認才能改為處理中、24 小時後過期、已決定的不再改變）。
/// 帳號依討論串的編號決定（40 以上屬於帳號 2），草稿類依參數；回覆的郵件所在的討論串由 <see cref="MessageThreads"/> 決定。
/// </summary>
internal sealed class FakeProposalStore(TimeProvider time) : IAiProposalStore, IAiProposalSink
{
    private readonly Lock _gate = new();
    private readonly Dictionary<AiProposalId, AiProposal> _proposals = [];
    private long _next;

    public event EventHandler<AiProposalSubmittedEventArgs>? Submitted;

    public event EventHandler<AiProposalsChangedEventArgs>? Changed;

    /// <summary>郵件所在的討論串（回覆草稿執行前的檢查）；沒有列出的郵件視為不存在。</summary>
    public Dictionary<MessageId, ThreadId> MessageThreads { get; } = [];

    /// <summary>設定時，讀取提案等它完成（讓兩個採用在改為處理中之前交錯）。</summary>
    public TaskCompletionSource? ReadGate { get; set; }

    public ValueTask<AiProposalId> SubmitAsync(AiProposalRequest request, CancellationToken cancellationToken)
    {
        AiProposal proposal;
        lock (_gate)
        {
            var id = new AiProposalId(++_next);
            (AccountId account, IReadOnlyList<AiProposalThread> threads) = request.Parameters switch
            {
                DraftParameters draft => (draft.Account, (IReadOnlyList<AiProposalThread>)[]),
                ReplyDraftParameters reply => (Ops.Work, [Snapshot(MessageThreads.GetValueOrDefault(reply.Message, new ThreadId(1)))]),
                _ => (request.Threads[0].Value >= 40 ? Ops.Personal : Ops.Work, [.. request.Threads.Distinct().Select(Snapshot)]),
            };
            proposal = new AiProposal(id, request.Origin, request.Kind, account, threads, request.Parameters, request.Explanation, AiProposalStatus.Pending, time.GetUtcNow());
            _proposals[id] = proposal;
        }

        Submitted?.Invoke(this, new AiProposalSubmittedEventArgs(proposal));
        Changed?.Invoke(this, new AiProposalsChangedEventArgs([proposal.Id]));
        return ValueTask.FromResult(proposal.Id);
    }

    public ValueTask<AiProposalStatus?> GetStatusAsync(AiProposalId id, AiProposalOrigin origin, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return ValueTask.FromResult<AiProposalStatus?>(
                _proposals.TryGetValue(id, out AiProposal? p) && p.Origin.Client == origin.Client && p.Origin.SessionId == origin.SessionId ? p.Status : null);
        }
    }

    public Task<IReadOnlyList<AiProposal>> ListOpenAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            DateTimeOffset cutoff = time.GetUtcNow() - AiProposalRules.Lifetime;
            return Task.FromResult<IReadOnlyList<AiProposal>>(
                [.. _proposals.Values.Where(p => p.Status == AiProposalStatus.Pending && (p.IsApplying || p.CreatedAt > cutoff)).OrderBy(p => p.CreatedAt).ThenBy(p => p.Id.Value)]);
        }
    }

    public Task<IReadOnlyList<AiProposal>> ListRecentAsync(int limit, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<AiProposal>>(
                [.. _proposals.Values.Where(p => p.Status != AiProposalStatus.Pending).OrderByDescending(p => p.DecidedAt).ThenByDescending(p => p.Id.Value).Take(limit)]);
        }
    }

    public async Task<AiProposal?> GetAsync(AiProposalId id, CancellationToken cancellationToken)
    {
        if (ReadGate is { } gate)
        {
            await gate.Task;
        }

        lock (_gate)
        {
            return _proposals.GetValueOrDefault(id);
        }
    }

    public Task<AiProposal?> BeginApplyAsync(AiProposalId id, AiProposalParameters parameters, CancellationToken cancellationToken)
    {
        AiProposal? claimed;
        lock (_gate)
        {
            if (!_proposals.TryGetValue(id, out AiProposal? current) || !current.IsOpen)
            {
                return Task.FromResult<AiProposal?>(null);
            }

            if (current.CreatedAt <= time.GetUtcNow() - AiProposalRules.Lifetime)
            {
                _proposals[id] = current with { Status = AiProposalStatus.Expired, DecidedAt = time.GetUtcNow() };
                claimed = null;
            }
            else
            {
                if (!AiProposalRules.Fits(current.Kind, parameters))
                {
                    throw new ArgumentException("Parameters do not fit.", nameof(parameters));
                }

                claimed = _proposals[id] = current with { IsApplying = true, Parameters = parameters, DecidedAt = time.GetUtcNow() };
            }
        }

        Changed?.Invoke(this, new AiProposalsChangedEventArgs([id]));
        return Task.FromResult(claimed);
    }

    public Task<bool> CompleteAsync(AiProposalId id, AiProposalResult result, CancellationToken cancellationToken) =>
        Transition(id, p => p.IsApplying, p => p with { IsApplying = false, Status = AiProposalStatus.Accepted, Result = result });

    public Task<bool> FailAsync(AiProposalId id, AiProposalFailure failure, CancellationToken cancellationToken) =>
        Transition(id, p => p.IsApplying, p => p with { IsApplying = false, Status = AiProposalStatus.Failed, Failure = failure });

    public Task<bool> RejectAsync(AiProposalId id, CancellationToken cancellationToken) =>
        Transition(id, p => p.IsOpen, p => p with { Status = AiProposalStatus.Rejected, DecidedAt = time.GetUtcNow() });

    public Task<int> ExpireAsync(CancellationToken cancellationToken)
    {
        List<AiProposalId> expired;
        lock (_gate)
        {
            DateTimeOffset cutoff = time.GetUtcNow() - AiProposalRules.Lifetime;
            expired = [.. _proposals.Values.Where(p => p.IsOpen && p.CreatedAt <= cutoff).Select(p => p.Id)];
            foreach (AiProposalId id in expired)
            {
                _proposals[id] = _proposals[id] with { Status = AiProposalStatus.Expired, DecidedAt = time.GetUtcNow() };
            }
        }

        if (expired.Count > 0)
        {
            Changed?.Invoke(this, new AiProposalsChangedEventArgs(expired));
        }

        return Task.FromResult(expired.Count);
    }

    public Task<int> RecoverAfterRestartAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<ThreadId?> FindThreadOfMessageAsync(MessageId message, CancellationToken cancellationToken) =>
        Task.FromResult<ThreadId?>(MessageThreads.TryGetValue(message, out ThreadId thread) ? thread : null);

    private Task<bool> Transition(AiProposalId id, Func<AiProposal, bool> allowed, Func<AiProposal, AiProposal> change)
    {
        lock (_gate)
        {
            if (!_proposals.TryGetValue(id, out AiProposal? current) || !allowed(current))
            {
                return Task.FromResult(false);
            }

            _proposals[id] = change(current);
        }

        Changed?.Invoke(this, new AiProposalsChangedEventArgs([id]));
        return Task.FromResult(true);
    }

    private static AiProposalThread Snapshot(ThreadId thread) =>
        new(thread, $"Sender {thread.Value}", $"Subject {thread.Value}", FixedTimeProvider.Thursday.AddHours(-thread.Value));
}

/// <summary>存取政策：預設全部允許；可以拒絕指定的討論串或帳號，或整個不允許。記錄每一次檢查。</summary>
internal sealed class FakeAccessPolicy : IMailboxAccessPolicy
{
    public bool AllowsEverything { get; set; } = true;

    public HashSet<ThreadId> DeniedThreads { get; } = [];

    public HashSet<AccountId> DeniedAccounts { get; } = [];

    public List<(AiClientKind Client, MailboxAccessLevel Level, IReadOnlyList<ThreadId> Threads, AccountId? Account)> Checks { get; } = [];

    public MailboxGrant GetGrant(AiClientKind client) => MailboxGrant.None;

    public void SetGrant(AiClientKind client, MailboxGrant grant) => throw new NotSupportedException();

    public ValueTask<MailboxAccessResult> CheckThreadsAsync(AiClientKind client, MailboxAccessLevel required, IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken)
    {
        Checks.Add((client, required, threads, null));
        return ValueTask.FromResult(AllowsEverything && threads.Count > 0 && !threads.Any(DeniedThreads.Contains) ? MailboxAccessResult.Allowed : MailboxAccessResult.Denied);
    }

    public ValueTask<MailboxAccessResult> CheckAccountAsync(AiClientKind client, MailboxAccessLevel required, AccountId account, CancellationToken cancellationToken)
    {
        Checks.Add((client, required, [], account));
        return ValueTask.FromResult(AllowsEverything && !DeniedAccounts.Contains(account) ? MailboxAccessResult.Allowed : MailboxAccessResult.Denied);
    }
}

/// <summary>記錄稍後處理與復原的稍後處理服務；每個討論串都改變。</summary>
internal sealed class FakeSnoozeService : ISnoozeService
{
    public event EventHandler<SnoozeChangedEventArgs>? Changed;

    public List<string> Calls { get; } = [];

    public List<(IReadOnlyList<ThreadId> Threads, DateTimeOffset WakeAt)> Snoozed { get; } = [];

    public List<SnoozeChange> Undone { get; } = [];

    public bool WakesOnReply => true;

    public void SetWakesOnReply(bool value) => Calls.Add("setWakesOnReply");

    public Task<SnoozeChange> SnoozeAsync(IReadOnlyList<ThreadId> threads, DateTimeOffset wakeAt, CancellationToken cancellationToken)
    {
        Calls.Add("snooze");
        Snoozed.Add((threads, wakeAt));
        Changed?.Invoke(this, new SnoozeChangedEventArgs(threads));
        return Task.FromResult(new SnoozeChange(threads, [.. threads.Select(thread => new SnoozeRestore(thread, null))]));
    }

    public Task<SnoozeChange> UnsnoozeAsync(IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken)
    {
        Calls.Add("unsnooze");
        return Task.FromResult(new SnoozeChange([], []));
    }

    public Task UndoAsync(SnoozeChange change, CancellationToken cancellationToken)
    {
        Calls.Add("undo");
        Undone.Add(change);
        return Task.CompletedTask;
    }

    public Task<ThreadSnooze?> GetAsync(ThreadId thread, CancellationToken cancellationToken) => Task.FromResult<ThreadSnooze?>(null);

    public Task ClearWakeOrderAsync(ThreadId thread, CancellationToken cancellationToken)
    {
        Calls.Add("clearWakeOrder");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<ThreadSnooze>> ListLateWakesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ThreadSnooze>>([]);
}

/// <summary>
/// 記錄建立、保存與查詢的草稿服務。建立的草稿的文件是新建立的回覆草稿的形式（開頭一個空段落，接著引文），身分是帳號身分。
/// 其他成員的呼叫一律擲出例外（執行者不應該使用它們）。
/// </summary>
internal sealed class RecordingDraftService : IDraftService
{
    public const string ReplyDocument = """{"type":"doc","content":[{"type":"paragraph"},{"type":"quote","attrs":{"sourceMessageId":"<m@example.com>","kind":"reply","attribution":"Earlier","html":"","text":"","collapsed":true}}]}""";

    private readonly Dictionary<DraftId, DraftEditState> _drafts = [];
    private long _next = 500;

    /// <summary>每一次會改變草稿的呼叫（建立、保存）與查詢回覆草稿。</summary>
    public List<string> Calls { get; } = [];

    public List<DraftCreateRequest> Created { get; } = [];

    public List<DraftSaveRequest> Saved { get; } = [];

    /// <summary>回覆的郵件已有的編輯中回覆草稿。</summary>
    public DraftId? ExistingReply { get; set; }

    /// <summary>建立的結果。</summary>
    public DraftCreateStatus CreateStatus { get; set; } = DraftCreateStatus.Created;

    public Task<DraftCreateResult> CreateAsync(DraftCreateRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Add("create");
        Created.Add(request);
        if (CreateStatus is not (DraftCreateStatus.Created or DraftCreateStatus.Reused))
        {
            return Task.FromResult(new DraftCreateResult(CreateStatus, null));
        }

        var id = new DraftId(++_next);
        _drafts[id] = new DraftEditState(
            id,
            request.ViewAccount ?? Ops.Work,
            request.Kind,
            DraftState.Editing,
            ProposalHarness.WorkIdentity.Id,
            DraftAddresses.Empty,
            string.Empty,
            request.Format,
            1,
            IsPristine: true,
            FixedTimeProvider.Thursday,
            new DraftServerStatus(DraftServerState.Pending))
        {
            Document = ReplyDocument,
        };
        return Task.FromResult(new DraftCreateResult(CreateStatus, id));
    }

    public Task<DraftId?> FindReplyDraftAsync(MessageId target, CancellationToken cancellationToken = default)
    {
        Calls.Add("findReply");
        return Task.FromResult(ExistingReply);
    }

    public Task<DraftEditState?> GetAsync(DraftId draft, CancellationToken cancellationToken = default) => Task.FromResult(_drafts.GetValueOrDefault(draft));

    public Task<DraftSaveResult> SaveAsync(DraftSaveRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Add("save");
        Saved.Add(request);
        DraftEditState current = _drafts[request.Draft];
        _drafts[request.Draft] = current with { Revision = current.Revision + 1, Identity = request.Identity, Document = request.Document };
        return Task.FromResult(new DraftSaveResult(DraftSaveStatus.Saved, current.Revision + 1, FixedTimeProvider.Thursday));
    }

    public Task<IReadOnlyList<AttachmentAddResult>> AddFilesAsync(DraftId draft, IReadOnlyList<string> paths, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<PastedImageResult> AddPastedImageAsync(DraftId draft, string fileName, string contentType, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<bool> RemoveAttachmentAsync(DraftId draft, long attachment, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<bool> RetryAttachmentAsync(DraftId draft, long attachment, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<DraftAttachmentContent?> OpenAttachmentAsync(DraftId draft, long attachment, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task WaitForAttachmentsAsync(DraftId draft, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<bool> OpenAsync(DraftId draft, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<DraftCloseResult> CloseAsync(DraftId draft, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<bool> DiscardAsync(DraftId draft, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<bool> UndoDiscardAsync(DraftId draft, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<DraftId?> DiscardServerDraftAsync(MessageId message, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<DraftAdoptResult> AdoptAsync(MessageId message, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<RecoveredDraft>> RecoverAfterCrashAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<string> RenderQuoteAsync(DraftId draft, string quoteHtml, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<DraftQuote?> RefreshQuoteAsync(DraftId draft, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public IDisposable Watch(DraftId draft, Action<DraftChangeKinds> changed) => throw new NotSupportedException();
}

/// <summary>記錄每一次開啟（含選項）的撰寫入口。</summary>
internal sealed class RecordingComposeLauncher : IComposeLauncher
{
    public List<string> Calls { get; } = [];

    public List<(DraftId Draft, ComposeOpenOptions? Options)> Opened { get; } = [];

    public Task<bool> OpenDraftAsync(DraftId draft, CancellationToken cancellationToken = default)
    {
        Calls.Add("open");
        Opened.Add((draft, null));
        return Task.FromResult(true);
    }

    public Task<bool> OpenDraftAsync(DraftId draft, ComposeOpenOptions options, CancellationToken cancellationToken = default)
    {
        Calls.Add("openWithOptions");
        Opened.Add((draft, options));
        return Task.FromResult(true);
    }

    public Task<bool> StartFromMessageAsync(MessageId source, DraftKind kind, CancellationToken cancellationToken = default)
    {
        Calls.Add("startFromMessage");
        return Task.FromResult(true);
    }

    public Task<bool> NewMessageAsync(AccountId? viewAccount, MailtoMessage? mailto = null, CancellationToken cancellationToken = default)
    {
        Calls.Add("newMessage");
        return Task.FromResult(true);
    }
}

internal sealed class FakeIdentityDirectory(params SendingIdentity[] identities) : IIdentityDirectory
{
    public Task<IReadOnlyList<SendingIdentity>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SendingIdentity>>(identities);
}
