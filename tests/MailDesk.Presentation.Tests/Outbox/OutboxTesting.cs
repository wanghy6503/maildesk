using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Outbox;
using MailDesk.Presentation.Sending;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Tests.Drafts;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Outbox;

/// <summary>由測試推進的時間，固定在 UTC+8；推進時依到期的先後在呼叫端的執行緒上同步觸發計時器。</summary>
internal sealed class OutboxClock : TimeProvider
{
    private readonly List<ManualTimer> _timers = [];

    public DateTimeOffset Now { get; private set; } = FixedTimeProvider.Thursday;

    /// <summary>還會觸發的計時器數量。</summary>
    public int ActiveTimers => _timers.Count(timer => timer.Due is not null);

    public override TimeZoneInfo LocalTimeZone => FixedTimeProvider.Taipei;

    public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        _timers.Add(timer);
        timer.Change(dueTime, period);
        return timer;
    }

    public void Advance(TimeSpan duration)
    {
        DateTimeOffset target = Now + duration;
        while (_timers.Where(timer => timer.Due <= target).MinBy(timer => timer.Due) is { } next)
        {
            Now = next.Due!.Value;
            next.Fire();
        }

        Now = target;
    }

    private sealed class ManualTimer(OutboxClock owner, TimerCallback callback, object? state) : ITimer
    {
        private TimeSpan _period;

        public DateTimeOffset? Due { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Due = dueTime == Timeout.InfiniteTimeSpan ? null : owner.Now + dueTime;
            _period = period == Timeout.InfiniteTimeSpan ? TimeSpan.Zero : period;
            return true;
        }

        public void Fire()
        {
            Due = _period > TimeSpan.Zero ? Due + _period : null;
            callback(state);
        }

        public void Dispose()
        {
            Due = null;
            owner._timers.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>記憶體中的寄送讀取：測試設定寄送與寄件暫停後以 <see cref="Set"/> 通知。</summary>
internal sealed class FakeOutboxReader : ISubmissionReader
{
    public List<OutboxEntry> Entries { get; } = [];

    public HashSet<AccountId> Paused { get; } = [];

    public int Lists { get; private set; }

    public event EventHandler? Changed;

    public void Set(params OutboxEntry[] entries)
    {
        Entries.Clear();
        Entries.AddRange(entries);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>設定時讀取等它完成才傳回（傳回的是那時的寄送），用來讓通知在讀取進行中到達。</summary>
    public TaskCompletionSource? Gate { get; set; }

    public async ValueTask<IReadOnlyList<OutboxEntry>> ListAsync(CancellationToken cancellationToken)
    {
        Lists++;
        if (Gate is { } gate)
        {
            await gate.Task;
        }

        return [.. Entries];
    }

    public ValueTask<OutboxEntry?> GetAsync(SubmissionId submission, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Entries.Find(entry => entry.Id == submission));

    public ValueTask<bool> IsSendingPausedAsync(AccountId account, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Paused.Contains(account));
}

/// <summary>寄送與寄件副本命令的替身：每個呼叫記成「命令 寄送」，結果由測試指定（預設完成）。</summary>
internal sealed class FakeOutboxCommands : ISubmissionCommands, ISentCopyCommands
{
    public List<string> Calls { get; } = [];

    public List<DateTimeOffset> Rescheduled { get; } = [];

    /// <summary>依命令名稱指定的結果；沒有指定的命令完成，返回草稿與捨棄帶回同一個編號的草稿。</summary>
    public Dictionary<string, SubmissionCommandResult> Results { get; } = [];

    public ValueTask<SubmissionCommandResult> SendNowAsync(SubmissionId submission, CancellationToken cancellationToken) =>
        Record("SendNow", submission, SubmissionState.Queued);

    public ValueTask<SubmissionCommandResult> ReturnToDraftAsync(SubmissionId submission, CancellationToken cancellationToken) =>
        Record("ReturnToDraft", submission, null, new DraftId(submission.Value));

    public ValueTask<SubmissionCommandResult> RescheduleAsync(SubmissionId submission, DateTimeOffset sendAt, CancellationToken cancellationToken)
    {
        Rescheduled.Add(sendAt);
        return Record("Reschedule", submission, SubmissionState.Scheduled);
    }

    public ValueTask<SubmissionCommandResult> RetryAsync(SubmissionId submission, CancellationToken cancellationToken) =>
        Record("Retry", submission, SubmissionState.Queued);

    public ValueTask<SubmissionCommandResult> DiscardAsync(SubmissionId submission, CancellationToken cancellationToken) =>
        Record("Discard", submission, null, new DraftId(submission.Value));

    public ValueTask<SubmissionCommandResult> ConfirmSentAsync(SubmissionId submission, CancellationToken cancellationToken) =>
        Record("ConfirmSent", submission, SubmissionState.Accepted);

    public ValueTask<SubmissionCommandResult> ResendAsync(SubmissionId submission, CancellationToken cancellationToken) =>
        Record("Resend", submission, SubmissionState.Queued);

    public ValueTask<bool> SetSendingPausedAsync(AccountId account, bool paused, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public ValueTask<SubmissionCommandResult> ReconcileAsync(SubmissionId submission, CancellationToken cancellationToken) =>
        Record("Reconcile", submission, SubmissionState.OutcomeUnknown);

    public ValueTask<SubmissionCommandResult> RetryCopyAsync(SubmissionId submission, CancellationToken cancellationToken) =>
        Record("RetryCopy", submission, SubmissionState.Accepted);

    private ValueTask<SubmissionCommandResult> Record(string name, SubmissionId submission, SubmissionState? state, DraftId? draft = null)
    {
        Calls.Add(name + " " + submission.Value);
        return ValueTask.FromResult(Results.TryGetValue(name, out SubmissionCommandResult result)
            ? result
            : new SubmissionCommandResult(SubmissionCommandStatus.Completed, state, draft));
    }
}

/// <summary>開啟撰寫檢視的入口：記錄開啟的草稿；設定失敗時開啟擲出它。</summary>
internal sealed class FakeOutboxLauncher : IComposeLauncher
{
    public List<DraftId> Opened { get; } = [];

    public Exception? Failure { get; set; }

    public Task<bool> OpenDraftAsync(DraftId draft, CancellationToken cancellationToken = default)
    {
        if (Failure is { } failure)
        {
            throw failure;
        }

        Opened.Add(draft);
        return Task.FromResult(true);
    }

    public Task<bool> StartFromMessageAsync(MessageId source, DraftKind kind, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<bool> NewMessageAsync(AccountId? viewAccount, MailtoMessage? mailto = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

/// <summary>記錄顯示的寄送時間選擇器，由測試選擇或取消。</summary>
internal sealed class FakeSendTimePresenter : IOutboxSendTimePresenter
{
    public List<SendLaterPickerViewModel> Shown { get; } = [];

    /// <summary>顯示時立即執行的選擇；沒有設定時選擇器保持開啟，由測試自己操作。</summary>
    public Action<SendLaterPickerViewModel>? OnShow { get; set; }

    public void Show(SendLaterPickerViewModel picker)
    {
        Shown.Add(picker);
        OnShow?.Invoke(picker);
    }
}

internal static class OutboxTest
{
    public static readonly AccountId Work = Mail.Work;
    public static readonly AccountId Personal = Mail.Personal;

    /// <summary>
    /// 一筆寄送；合法的動作與真正的讀取一樣以 <see cref="SubmissionRules.AllowedActions"/> 決定，
    /// 所以以它驗證介面時同時驗證動作與規則一致。
    /// </summary>
    public static OutboxEntry Entry(
        long id,
        SubmissionState state,
        SubmissionAttentionReason? reason = null,
        SubmissionSchedule? schedule = null,
        SentCopyState copy = SentCopyState.NotStarted,
        AccountId? account = null,
        string subject = "Agenda",
        SentCopyPolicy policy = SentCopyPolicy.CheckThenAppend)
    {
        IReadOnlyList<SubmissionAction> actions = SubmissionRules.AllowedActions(new SubmissionFacts(state, reason, schedule?.IsDelayed ?? false), copy);
        return new OutboxEntry(
            new SubmissionId(id),
            account ?? Work,
            state == SubmissionState.Accepted ? null : new DraftId(id),
            subject,
            [new EmailAddress("Bob", "bob@example.org")],
            state,
            reason,
            schedule,
            0,
            null,
            null,
            [],
            null,
            SendAction.Send,
            new SentCopyStatus(policy, copy, null),
            FixedTimeProvider.Thursday.AddMinutes(-10),
            state == SubmissionState.Accepted ? FixedTimeProvider.Thursday.AddMinutes(-5) : null,
            actions);
    }

    /// <summary>送出前倒數：到期時間在現在之後幾秒。</summary>
    public static SubmissionSchedule Countdown(double seconds) => new(FixedTimeProvider.Thursday.AddSeconds(seconds), IsDelayed: false);

    /// <summary>延後寄送：明天上午 8:00（UTC+8）。</summary>
    public static SubmissionSchedule Delayed() => new(new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.FromHours(8)), IsDelayed: true);
}

/// <summary>待寄匣的測試環境：所有服務都是可以觀察的替身，介面執行緒的通知立即執行，介面文字是台灣繁體中文。</summary>
internal sealed class OutboxHarness : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();

    public OutboxHarness()
    {
        Sync = Mail.Sync(SyncService);
        Toasts = FeedbackTest.Create(() => new ToastService(Clock, new RecordingAnnouncer()));
        Confirmations = new ConfirmationService(Dialogs);
        Outbox = new OutboxViewModel(new OutboxServices(
            Reader,
            Commands,
            Commands,
            Drafts,
            () => Launcher,
            Directory,
            Sync,
            Workspace,
            Confirmations,
            Toasts,
            Attention,
            SendTime,
            Clock,
            new InlineSynchronizationContext())
        {
            ReportFailure = Failures.Add,
        });
    }

    public FakeOutboxReader Reader { get; } = new();

    public FakeOutboxCommands Commands { get; } = new();

    public FakeDraftService Drafts { get; } = new();

    public FakeOutboxLauncher Launcher { get; } = new();

    public FakeDirectory Directory { get; } = new();

    public FakeMailSyncService SyncService { get; } = new();

    public SyncStatusViewModel Sync { get; }

    public WorkspaceContext Workspace { get; } = new(new MailboxView(MailboxViewKind.UnifiedInbox));

    public RecordingConfirmationPresenter Dialogs { get; } = new();

    public ConfirmationService Confirmations { get; }

    public OutboxClock Clock { get; } = new();

    public ToastService Toasts { get; }

    public AttentionService Attention { get; } = new();

    public FakeSendTimePresenter SendTime { get; } = new();

    public List<Exception> Failures { get; } = [];

    public OutboxViewModel Outbox { get; }

    public string? Toast => Toasts.CurrentToast?.Message;

    /// <summary>以這些寄送開始待寄匣。</summary>
    public async Task StartAsync(params OutboxEntry[] entries)
    {
        Reader.Entries.AddRange(entries);
        await Outbox.ActivateAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>選取一筆寄送的列，傳回它的詳細區。</summary>
    public OutboxDetailViewModel Select(long id)
    {
        Outbox.SelectedRow = Outbox.Rows.Single(row => row.Id.Value == id);
        return Outbox.Detail ?? throw new InvalidOperationException("The detail is missing.");
    }

    public void Dispose()
    {
        Outbox.Dispose();
        Sync.Dispose();
        _culture.Dispose();
    }
}
