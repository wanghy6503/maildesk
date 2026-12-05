using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Core.Sending.Freezing;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Sending;
using MailDesk.Presentation.Tests.Compose;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Sending;

/// <summary>可以設定每一步結果的凍結服務，記錄每一次呼叫。</summary>
internal sealed class FakeSendFreezer : ISendFreezer
{
    public List<(DraftId Draft, string UserText, int Unfilled)> Prepares { get; } = [];

    public List<SendFreezeRequest> Freezes { get; } = [];

    public List<DraftId> Waits { get; } = [];

    /// <summary>依序傳回的檢查結果；用完之後一直傳回最後一個。</summary>
    public List<SendPreparation?> Preparations { get; } = [];

    /// <summary>設定時等待附件會等它完成，以它的結果（是否就緒）回傳。</summary>
    public TaskCompletionSource<bool>? WaitGate { get; set; }

    public Func<SendFreezeRequest, SendFreezeResult> FreezeResult { get; set; } = _ => new SendFreezeResult(SendFreezeStatus.Frozen, SendingTest.Submission);

    public Task<SendPreparation?> PrepareAsync(DraftId draft, string userText, int unfilledVariables, CancellationToken cancellationToken = default)
    {
        Prepares.Add((draft, userText, unfilledVariables));
        SendPreparation? preparation = Preparations.Count == 0 ? null : Preparations[Math.Min(Prepares.Count, Preparations.Count) - 1];
        return Task.FromResult(preparation);
    }

    public async Task<bool> WaitForAttachmentsAsync(DraftId draft, CancellationToken cancellationToken = default)
    {
        Waits.Add(draft);
        return WaitGate is null || await WaitGate.Task;
    }

    /// <summary>凍結成功時呼叫（寄送的讀取因此讀得到新的寄送）。</summary>
    public Action<SendFreezeRequest, SubmissionId>? Frozen { get; set; }

    public Task<SendFreezeResult> FreezeAsync(SendFreezeRequest request, CancellationToken cancellationToken = default)
    {
        Freezes.Add(request);
        SendFreezeResult result = FreezeResult(request);
        if (result.Submission is { } submission)
        {
            Frozen?.Invoke(request, submission);
        }

        return Task.FromResult(result);
    }
}

/// <summary>寄送命令的替身：結果由測試決定，呼叫都記錄下來。</summary>
internal sealed class FakeSubmissionCommands : ISubmissionCommands
{
    public List<SubmissionId> SentNow { get; } = [];

    public List<SubmissionId> Returned { get; } = [];

    public SubmissionCommandResult SendNowResult { get; set; } = new(SubmissionCommandStatus.Completed, SubmissionState.Queued);

    public SubmissionCommandResult ReturnResult { get; set; } = new(SubmissionCommandStatus.Completed, null, SendingTest.Draft);

    public ValueTask<SubmissionCommandResult> SendNowAsync(SubmissionId submission, CancellationToken cancellationToken)
    {
        SentNow.Add(submission);
        return ValueTask.FromResult(SendNowResult);
    }

    public ValueTask<SubmissionCommandResult> ReturnToDraftAsync(SubmissionId submission, CancellationToken cancellationToken)
    {
        Returned.Add(submission);
        return ValueTask.FromResult(ReturnResult);
    }

    public ValueTask<SubmissionCommandResult> RescheduleAsync(SubmissionId submission, DateTimeOffset sendAt, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public ValueTask<SubmissionCommandResult> RetryAsync(SubmissionId submission, CancellationToken cancellationToken) => throw new NotSupportedException();

    public ValueTask<SubmissionCommandResult> DiscardAsync(SubmissionId submission, CancellationToken cancellationToken) => throw new NotSupportedException();

    public ValueTask<SubmissionCommandResult> ConfirmSentAsync(SubmissionId submission, CancellationToken cancellationToken) => throw new NotSupportedException();

    public ValueTask<SubmissionCommandResult> ResendAsync(SubmissionId submission, CancellationToken cancellationToken) => throw new NotSupportedException();

    public ValueTask<bool> SetSendingPausedAsync(AccountId account, bool paused, CancellationToken cancellationToken) => throw new NotSupportedException();
}

/// <summary>記憶體中的寄送讀取：測試改變寄送後以 <see cref="RaiseChanged"/> 通知。</summary>
internal sealed class FakeSubmissionReader : ISubmissionReader
{
    public Dictionary<SubmissionId, OutboxEntry> Entries { get; } = [];

    public event EventHandler? Changed;

    public void Set(SubmissionId submission, SubmissionState state, SubmissionAttentionReason? reason = null)
    {
        Entries[submission] = SendingTest.Entry(submission, state, reason);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Remove(SubmissionId submission)
    {
        Entries.Remove(submission);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public ValueTask<IReadOnlyList<OutboxEntry>> ListAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<OutboxEntry>>([.. Entries.Values]);

    public ValueTask<OutboxEntry?> GetAsync(SubmissionId submission, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Entries.GetValueOrDefault(submission));

    public ValueTask<bool> IsSendingPausedAsync(AccountId account, CancellationToken cancellationToken) => ValueTask.FromResult(false);
}

internal sealed class FakeLauncher : IComposeLauncher
{
    public List<DraftId> Opened { get; } = [];

    public Task<bool> OpenDraftAsync(DraftId draft, CancellationToken cancellationToken = default)
    {
        Opened.Add(draft);
        return Task.FromResult(true);
    }

    public Task<bool> StartFromMessageAsync(MessageId source, DraftKind kind, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<bool> NewMessageAsync(AccountId? viewAccount, MailtoMessage? mailto = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

/// <summary>記錄顯示的延後寄送選擇器，由測試選擇或取消。</summary>
internal sealed class FakeSendLaterPresenter : ISendLaterPresenter
{
    public List<(ComposeViewModel Compose, SendLaterPickerViewModel Picker)> Shown { get; } = [];

    public void Show(ComposeViewModel compose, SendLaterPickerViewModel picker) => Shown.Add((compose, picker));
}

internal static class SendingTest
{
    public static readonly DraftId Draft = new(1);
    public static readonly SubmissionId Submission = new(500);

    public static SendPreparation Ready(long revision = 2, DraftAddresses? addresses = null, bool pendingAttachments = false) =>
        new(Draft, revision, new SendCheckResult([], []), pendingAttachments, addresses ?? ComposeTest.To("bob@example.org"));

    public static SendPreparation Blocked(SendBlocker blocker, DraftAddresses? addresses = null) =>
        new(Draft, 2, new SendCheckResult([blocker], []), false, addresses ?? ComposeTest.To("bob@example.org"));

    public static SendPreparation Warned(params SendWarning[] warnings) =>
        new(Draft, 2, new SendCheckResult([], warnings), false, ComposeTest.To("bob@example.org"));

    public static OutboxEntry Entry(SubmissionId submission, SubmissionState state, SubmissionAttentionReason? reason = null) => new(
        submission,
        ComposeTest.Work,
        Draft,
        "Agenda",
        [new EmailAddress(null, "bob@example.org")],
        state,
        reason,
        null,
        0,
        null,
        null,
        [],
        null,
        SendAction.Send,
        new SentCopyStatus(SentCopyPolicy.CheckThenAppend, SentCopyState.NotStarted, null),
        DateTimeOffset.UnixEpoch,
        null,
        []);
}

/// <summary>寄送協調的測試環境：撰寫檢視的測試環境、可以設定的凍結服務與寄送、記錄的對話框與選擇器。</summary>
internal sealed class SendingHarness : IDisposable
{
    public SendingHarness()
    {
        // 凍結之後讀取得到排程中（有倒數或延後寄送）或待送出的寄送，與真正的服務相同
        Freezer.Frozen = (request, submission) => Reader.Entries[submission] = SendingTest.Entry(
            submission,
            request.Countdown > TimeSpan.Zero || request.SendAt is not null ? SubmissionState.Scheduled : SubmissionState.Queued);
        Coordinator = new SendCoordinator(new SendingServices(
            Freezer,
            Commands,
            Reader,
            Settings,
            Compose.Toasts,
            Clock,
            new InlineSynchronizationContext(),
            () => Launcher)
        {
            Attention = Attention,
            SendLater = SendLater,
            ReportFailure = Compose.Failures.Add,
        });
    }

    public ComposeHarness Compose { get; } = new(ComposeTest.WorkAccount);

    public FakeSendFreezer Freezer { get; } = new();

    public FakeSubmissionCommands Commands { get; } = new();

    public FakeSubmissionReader Reader { get; } = new();

    public InMemorySettingsStore Settings { get; } = new();

    public AttentionService Attention { get; } = new();

    public FakeLauncher Launcher { get; } = new();

    public FakeSendLaterPresenter SendLater { get; } = new();

    public RecordingConfirmationPresenter Dialogs { get; } = new();

    public FixedTimeProvider Clock { get; } = new(FixedTimeProvider.Thursday);

    public SendCoordinator Coordinator { get; }

    public ToastService Toasts => Compose.Toasts;

    /// <summary>開啟一份有寄件者與收件者的草稿，對話框顯示在記錄的對話框上。</summary>
    public async Task<(ComposeViewModel Compose, Compose.Editor.FakeComposeEditor Editor)> OpenAsync()
    {
        (ComposeViewModel compose, Compose.Editor.FakeComposeEditor editor) = await Compose.OpenAsync(
            ComposeTest.State(SendingTest.Draft.Value, identity: ComposeTest.WorkAccount.Id, addresses: ComposeTest.To("bob@example.org"), subject: "Agenda"));
        compose.Confirmations = new ConfirmationService(Dialogs);
        return (compose, editor);
    }

    public void Dispose() => Coordinator.Dispose();
}
