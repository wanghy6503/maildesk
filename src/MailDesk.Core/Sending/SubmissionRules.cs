namespace MailDesk.Core.Sending;

/// <summary>對一筆寄送發生的事件：使用者的要求、排程、寄送工作者與啟動時的復原。</summary>
public enum SubmissionEvent
{
    /// <summary>排程在到期時間的容許範圍內觸發。</summary>
    ScheduleDue,

    /// <summary>排程超過到期時間的容許範圍才被看到。</summary>
    ScheduleMissed,

    /// <summary>使用者要求立即寄送。</summary>
    SendNow,

    /// <summary>使用者返回草稿（送出前倒數的「取消」也是它）：刪除寄送，草稿回到編輯中。</summary>
    ReturnToDraft,

    /// <summary>使用者變更延後寄送的時間。</summary>
    Reschedule,

    /// <summary>寄送工作者開始提交，提交前檢查通過。</summary>
    StartSubmission,

    /// <summary>寄送工作者開始提交，提交前檢查沒有通過；原因是提交前檢查的原因之一。</summary>
    PreflightFailed,

    /// <summary>提交的結果：伺服器接受。</summary>
    Accepted,

    /// <summary>提交的結果：確定沒有寄出、暫時性，計入嘗試次數。</summary>
    RetryableFailure,

    /// <summary>提交的結果：確定沒有寄出，因為系統沒有網路；不計入嘗試次數。</summary>
    NetworkUnavailable,

    /// <summary>提交的結果：確定沒有寄出、不能重試；原因是伺服器拒絕的原因之一。</summary>
    PermanentFailure,

    /// <summary>提交的結果：驗證被拒；不計入嘗試次數，由帳號的狀態擋住之後的提交。</summary>
    AuthenticationFailure,

    /// <summary>提交的結果：郵件內容開始傳送之後失去回覆，結果不明。</summary>
    OutcomeUnknown,

    /// <summary>應用程式在提交中結束，啟動時的復原。</summary>
    Interrupted,

    /// <summary>核對在寄件備份中找到 Message-ID 完全相同的郵件。</summary>
    ReconciliationFound,

    /// <summary>使用者確認郵件已經寄出。</summary>
    ConfirmSent,

    /// <summary>使用者在結果待確認時重新寄送（同一份快照與 Message-ID）。</summary>
    Resend,

    /// <summary>使用者在需要處理時重試。</summary>
    Retry,

    /// <summary>使用者在需要處理時捨棄：刪除寄送與它的草稿。</summary>
    Discard,

    /// <summary>
    /// 設定檔由備份還原：還沒寄出的寄送（排程中、待送出、提交中）改為需要處理，原因是還原，不自動寄送。
    /// 只在還原的資料庫第一次被開啟之前發生一次；結果待確認、需要處理與已接受的寄送不受影響。
    /// </summary>
    Restored,
}

/// <summary>待寄匣中一筆寄送可以採取的動作。</summary>
public enum SubmissionAction
{
    /// <summary>立即寄送：排程中，或排程已錯過與還原的需要處理。</summary>
    SendNow,

    /// <summary>變更時間：排程中的延後寄送，或還原的需要處理（重新選擇寄送的時間，改為延後寄送）。</summary>
    Reschedule,

    /// <summary>重試：需要處理（寄件者已被刪除、排程已錯過與還原除外）。</summary>
    Retry,

    /// <summary>核對寄件備份：結果待確認。核對本身由寄件副本的步驟執行，找到時寄送改為已接受。</summary>
    Reconcile,

    /// <summary>確認已寄出：結果待確認。</summary>
    ConfirmSent,

    /// <summary>重新寄送：結果待確認，收件者可能收到兩封，介面先確認。</summary>
    Resend,

    /// <summary>返回草稿：排程中、待送出、結果待確認、需要處理。</summary>
    ReturnToDraft,

    /// <summary>捨棄：需要處理（寄件者已被刪除與排程已錯過除外，它們各有指定的動作）。</summary>
    Discard,

    /// <summary>重試寄件副本：已接受而寄件副本失敗。</summary>
    RetryCopy,
}

/// <summary>決定轉換所需的寄送事實。</summary>
/// <param name="State">目前的提交狀態。</param>
/// <param name="AttentionReason">需要處理的原因；狀態是需要處理時必須有，其他狀態必須是 <see langword="null"/>。</param>
/// <param name="IsDelayed">延後寄送（排程的時間由使用者選擇）；送出前倒數與沒有排程的寄送為假。</param>
/// <param name="Attempts">已經失敗而計入次數的暫時性嘗試。</param>
public readonly record struct SubmissionFacts(
    SubmissionState State,
    SubmissionAttentionReason? AttentionReason = null,
    bool IsDelayed = false,
    int Attempts = 0);

/// <summary>一個事件的轉換結果。</summary>
public readonly record struct SubmissionTransition
{
    private SubmissionTransition(SubmissionState current, bool isAllowed, SubmissionState? next, SubmissionAttentionReason? reason)
    {
        Current = current;
        IsAllowed = isAllowed;
        Next = next;
        AttentionReason = reason;
    }

    /// <summary>事件發生時的狀態；不允許時就是回報給呼叫端的「目前狀態」。</summary>
    public SubmissionState Current { get; }

    /// <summary>事件在目前的狀態下允許。</summary>
    public bool IsAllowed { get; }

    /// <summary>允許而且寄送仍然存在時的新狀態；寄送被刪除與不允許時為 <see langword="null"/>。</summary>
    public SubmissionState? Next { get; }

    /// <summary>新狀態是需要處理時的原因。</summary>
    public SubmissionAttentionReason? AttentionReason { get; }

    /// <summary>允許，而且結果是刪除寄送（返回草稿、捨棄）。</summary>
    public bool DeletesSubmission => IsAllowed && Next is null;

    internal static SubmissionTransition Rejected(SubmissionState current) => new(current, false, null, null);

    internal static SubmissionTransition To(SubmissionState current, SubmissionState next) => new(current, true, next, null);

    internal static SubmissionTransition ToAttention(SubmissionState current, SubmissionAttentionReason reason) =>
        new(current, true, SubmissionState.NeedsAttention, reason);

    internal static SubmissionTransition Delete(SubmissionState current) => new(current, true, null, null);
}

/// <summary>
/// 提交狀態機的純邏輯：每個狀態可以接受的事件與結果、暫時性失敗的重試間隔、待寄匣的合法動作。
/// 儲存的每個轉換都先以這裡決定，再以「目前狀態」為條件寫入，所以規則只有一份。
/// </summary>
public static class SubmissionRules
{
    /// <summary>暫時性失敗計入次數的上限：第這麼多次仍失敗時改為需要處理。</summary>
    public const int MaxAttempts = 5;

    /// <summary>政策是核對後附加時，接受之後等這麼久才開始核對寄件備份，讓伺服器有時間自動保存。</summary>
    public static readonly TimeSpan SentCopyCheckDelay = TimeSpan.FromSeconds(30);

    // 第 1 到 4 次暫時性失敗之後的等待時間
    private static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromMinutes(1),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(15),
        TimeSpan.FromMinutes(60),
    ];

    // 介面列出動作的順序：主要的動作在前，返回草稿與捨棄在後
    private static readonly (SubmissionAction Action, SubmissionEvent Event)[] UserActions =
    [
        (SubmissionAction.SendNow, SubmissionEvent.SendNow),
        (SubmissionAction.Reschedule, SubmissionEvent.Reschedule),
        (SubmissionAction.Retry, SubmissionEvent.Retry),
        (SubmissionAction.Reconcile, SubmissionEvent.ReconciliationFound),
        (SubmissionAction.ConfirmSent, SubmissionEvent.ConfirmSent),
        (SubmissionAction.Resend, SubmissionEvent.Resend),
        (SubmissionAction.ReturnToDraft, SubmissionEvent.ReturnToDraft),
        (SubmissionAction.Discard, SubmissionEvent.Discard),
    ];

    /// <summary>提交前檢查的原因：寄件者已被刪除、帳號已停用、寄件設定已改變。</summary>
    public static bool IsPreflightReason(SubmissionAttentionReason reason) => reason is
        SubmissionAttentionReason.SenderDeleted
        or SubmissionAttentionReason.AccountDisabled
        or SubmissionAttentionReason.OutgoingSettingsChanged;

    /// <summary>伺服器永久拒絕的原因，也就是一次提交的結果可以帶的原因。</summary>
    public static bool IsServerRejection(SubmissionAttentionReason reason) => reason is
        SubmissionAttentionReason.RecipientsRejected
        or SubmissionAttentionReason.MessageTooLarge
        or SubmissionAttentionReason.SenderRejected
        or SubmissionAttentionReason.AuthenticationMethodDisabled
        or SubmissionAttentionReason.CertificateUntrusted
        or SubmissionAttentionReason.ServerRejected;

    /// <summary>
    /// 第 <paramref name="failedAttempts"/> 次暫時性失敗之後到下一次嘗試的等待時間：1、5、15、60 分鐘。
    /// </summary>
    /// <param name="failedAttempts">包含這一次的失敗次數，1 到 <see cref="MaxAttempts"/> 減一；達到上限時不再重試。</param>
    public static TimeSpan RetryDelay(int failedAttempts)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(failedAttempts, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(failedAttempts, RetryDelays.Length);
        return RetryDelays[failedAttempts - 1];
    }

    /// <summary>提交被接受時寄件副本的初始狀態：伺服器保存是不需要，核對後附加是等待。</summary>
    public static SentCopyState CopyStateWhenAccepted(SentCopyPolicy policy) => policy switch
    {
        SentCopyPolicy.ServerSaves => SentCopyState.NotNeeded,
        SentCopyPolicy.CheckThenAppend => SentCopyState.Pending,
        _ => throw new ArgumentOutOfRangeException(nameof(policy), policy, null),
    };

    /// <summary>
    /// 事件在目前的狀態下是否允許，以及結果。不允許時結果帶有目前的狀態，呼叫端以它回報「目前狀態是 X」。
    /// </summary>
    /// <param name="current">目前的事實。</param>
    /// <param name="submissionEvent">事件。</param>
    /// <param name="failureReason">
    /// <see cref="SubmissionEvent.PreflightFailed"/> 必須給提交前檢查的原因，<see cref="SubmissionEvent.PermanentFailure"/>
    /// 必須給伺服器拒絕的原因；其他事件必須是 <see langword="null"/>。
    /// </param>
    /// <exception cref="ArgumentException">事實不一致（需要處理卻沒有原因，或相反），或原因與事件不符。</exception>
    public static SubmissionTransition Decide(SubmissionFacts current, SubmissionEvent submissionEvent, SubmissionAttentionReason? failureReason = null)
    {
        if ((current.State == SubmissionState.NeedsAttention) != current.AttentionReason.HasValue)
        {
            throw new ArgumentException("A submission has an attention reason exactly when it needs attention.", nameof(current));
        }

        Validate(submissionEvent, failureReason);
        SubmissionState state = current.State;
        SubmissionAttentionReason? reason = current.AttentionReason;
        return (state, submissionEvent) switch
        {
            (SubmissionState.Scheduled, SubmissionEvent.ScheduleDue) => SubmissionTransition.To(state, SubmissionState.Queued),
            (SubmissionState.Scheduled, SubmissionEvent.ScheduleMissed) => SubmissionTransition.ToAttention(state, SubmissionAttentionReason.ScheduleMissed),
            (SubmissionState.Scheduled, SubmissionEvent.SendNow) => SubmissionTransition.To(state, SubmissionState.Queued),
            (SubmissionState.Scheduled, SubmissionEvent.ReturnToDraft) => SubmissionTransition.Delete(state),
            (SubmissionState.Scheduled, SubmissionEvent.Reschedule) when current.IsDelayed => SubmissionTransition.To(state, SubmissionState.Scheduled),

            (SubmissionState.Queued, SubmissionEvent.StartSubmission) => SubmissionTransition.To(state, SubmissionState.Submitting),
            (SubmissionState.Queued, SubmissionEvent.PreflightFailed) => SubmissionTransition.ToAttention(state, failureReason!.Value),
            (SubmissionState.Queued, SubmissionEvent.ReturnToDraft) => SubmissionTransition.Delete(state),

            (SubmissionState.Submitting, SubmissionEvent.Accepted) => SubmissionTransition.To(state, SubmissionState.Accepted),
            (SubmissionState.Submitting, SubmissionEvent.RetryableFailure) => current.Attempts + 1 >= MaxAttempts
                ? SubmissionTransition.ToAttention(state, SubmissionAttentionReason.TooManyTemporaryFailures)
                : SubmissionTransition.To(state, SubmissionState.Queued),
            (SubmissionState.Submitting, SubmissionEvent.NetworkUnavailable) => SubmissionTransition.To(state, SubmissionState.Queued),
            (SubmissionState.Submitting, SubmissionEvent.PermanentFailure) => SubmissionTransition.ToAttention(state, failureReason!.Value),
            (SubmissionState.Submitting, SubmissionEvent.AuthenticationFailure) => SubmissionTransition.To(state, SubmissionState.Queued),
            (SubmissionState.Submitting, SubmissionEvent.OutcomeUnknown) => SubmissionTransition.To(state, SubmissionState.OutcomeUnknown),
            (SubmissionState.Submitting, SubmissionEvent.Interrupted) => SubmissionTransition.To(state, SubmissionState.OutcomeUnknown),

            (SubmissionState.OutcomeUnknown, SubmissionEvent.ReconciliationFound) => SubmissionTransition.To(state, SubmissionState.Accepted),
            (SubmissionState.OutcomeUnknown, SubmissionEvent.ConfirmSent) => SubmissionTransition.To(state, SubmissionState.Accepted),
            (SubmissionState.OutcomeUnknown, SubmissionEvent.Resend) => SubmissionTransition.To(state, SubmissionState.Queued),
            (SubmissionState.OutcomeUnknown, SubmissionEvent.ReturnToDraft) => SubmissionTransition.Delete(state),

            // 還原：備份之後原來的設定檔可能已經寄出，還沒寄出的寄送一律交給使用者決定；結果待確認維持原狀
            (SubmissionState.Scheduled or SubmissionState.Queued or SubmissionState.Submitting, SubmissionEvent.Restored) =>
                SubmissionTransition.ToAttention(state, SubmissionAttentionReason.Restored),

            // 寄件者被刪除時只能返回草稿；排程錯過時以立即寄送代替重試，不提供捨棄；
            // 還原的寄送沒有失敗過，以立即寄送或重新選擇寄送時間代替重試，可以捨棄
            (SubmissionState.NeedsAttention, SubmissionEvent.Retry) when CanRetry(reason!.Value) => SubmissionTransition.To(state, SubmissionState.Queued),
            (SubmissionState.NeedsAttention, SubmissionEvent.SendNow) when reason is SubmissionAttentionReason.ScheduleMissed or SubmissionAttentionReason.Restored =>
                SubmissionTransition.To(state, SubmissionState.Queued),
            (SubmissionState.NeedsAttention, SubmissionEvent.Reschedule) when reason == SubmissionAttentionReason.Restored => SubmissionTransition.To(state, SubmissionState.Scheduled),
            (SubmissionState.NeedsAttention, SubmissionEvent.ReturnToDraft) => SubmissionTransition.Delete(state),
            (SubmissionState.NeedsAttention, SubmissionEvent.Discard) when CanDiscard(reason!.Value) => SubmissionTransition.Delete(state),

            _ => SubmissionTransition.Rejected(state),
        };
    }

    /// <summary>
    /// 待寄匣在這個狀態下提供的動作，依介面列出的順序；不合法的動作不在其中，所以沒有不分狀態的「全部重送」。
    /// </summary>
    /// <param name="current">目前的事實。</param>
    /// <param name="copyState">寄件副本的狀態；已接受而寄件副本失敗時提供重試副本。</param>
    public static IReadOnlyList<SubmissionAction> AllowedActions(SubmissionFacts current, SentCopyState copyState)
    {
        var actions = new List<SubmissionAction>();
        foreach ((SubmissionAction action, SubmissionEvent submissionEvent) in UserActions)
        {
            if (Decide(current, submissionEvent).IsAllowed)
            {
                actions.Add(action);
            }
        }

        if (current.State == SubmissionState.Accepted && copyState == SentCopyState.Failed)
        {
            actions.Add(SubmissionAction.RetryCopy);
        }

        return actions;
    }

    /// <summary>需要處理時是否提供重試：寄件者已被刪除、排程已錯過與還原各有指定的動作。</summary>
    private static bool CanRetry(SubmissionAttentionReason reason) =>
        reason is not (SubmissionAttentionReason.SenderDeleted or SubmissionAttentionReason.ScheduleMissed or SubmissionAttentionReason.Restored);

    /// <summary>需要處理時是否提供捨棄：寄件者已被刪除與排程已錯過各有指定的動作。</summary>
    private static bool CanDiscard(SubmissionAttentionReason reason) =>
        reason is not (SubmissionAttentionReason.SenderDeleted or SubmissionAttentionReason.ScheduleMissed);

    private static void Validate(SubmissionEvent submissionEvent, SubmissionAttentionReason? failureReason)
    {
        bool valid = submissionEvent switch
        {
            SubmissionEvent.PreflightFailed => failureReason is { } preflight && IsPreflightReason(preflight),
            SubmissionEvent.PermanentFailure => failureReason is { } rejection && IsServerRejection(rejection),
            _ => failureReason is null,
        };
        if (!valid)
        {
            throw new ArgumentException(
                "A preflight failure needs a preflight reason, a permanent failure needs a server rejection reason, and other events take no reason.",
                nameof(failureReason));
        }
    }
}
