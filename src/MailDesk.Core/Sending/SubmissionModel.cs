using MailDesk.Core.Accounts;

namespace MailDesk.Core.Sending;

/// <summary>
/// 提交（把郵件交給 SMTP 伺服器）的狀態。返回草稿與捨棄直接刪除寄送，所以「已取消」不是保存的狀態。
/// </summary>
public enum SubmissionState
{
    /// <summary>排程中：等待送出前倒數或延後寄送的時間。這時寄送恰好有一個等待中的寄送排程。</summary>
    Scheduled,

    /// <summary>待送出：等待寄送工作者開始提交（可能還在等下次嘗試的時間）。</summary>
    Queued,

    /// <summary>提交中：先寫入這個狀態才建立連線；應用程式在這個狀態結束時，下次啟動改為結果待確認。</summary>
    Submitting,

    /// <summary>結果待確認：郵件內容已開始傳送卻沒有得到最終回覆，或應用程式在提交中結束。不自動重送，由使用者決定。</summary>
    OutcomeUnknown,

    /// <summary>需要處理：使用者要依 <see cref="SubmissionAttentionReason"/> 的原因決定怎麼做。</summary>
    NeedsAttention,

    /// <summary>已接受：伺服器接受了郵件、核對找到或使用者確認已寄出。提交到此結束，接著是寄件副本與送出後的處理。</summary>
    Accepted,
}

/// <summary>寄送需要使用者處理的原因。</summary>
public enum SubmissionAttentionReason
{
    /// <summary>提交前檢查：寄件身分已被刪除，或不再屬於寄送的帳號。只能返回草稿，不改用其他身分。</summary>
    SenderDeleted,

    /// <summary>提交前檢查：帳號已停用。</summary>
    AccountDisabled,

    /// <summary>提交前檢查：帳號的寄件設定或寄件身分在凍結之後改變。</summary>
    OutgoingSettingsChanged,

    /// <summary>伺服器拒絕了一位以上的收件者；被拒的收件者與原因另外記錄。</summary>
    RecipientsRejected,

    /// <summary>郵件大於伺服器宣告的上限，或伺服器以大小為由拒絕。</summary>
    MessageTooLarge,

    /// <summary>伺服器拒絕以這個寄件者寄出。</summary>
    SenderRejected,

    /// <summary>伺服器不允許這個帳號以 SMTP 驗證，或沒有可用的驗證方式。</summary>
    AuthenticationMethodDisabled,

    /// <summary>伺服器的憑證不受信任。</summary>
    CertificateUntrusted,

    /// <summary>伺服器以其他原因永久拒絕這封郵件（例如內容被拒）。</summary>
    ServerRejected,

    /// <summary>暫時性的失敗達到嘗試次數的上限。</summary>
    TooManyTemporaryFailures,

    /// <summary>應用程式沒有執行或電腦睡眠而錯過排程的時間；不自動補寄。</summary>
    ScheduleMissed,

    /// <summary>
    /// 設定檔由備份還原，這封郵件在備份時還沒有寄出（排程中、待送出或提交中）：原來的設定檔之後可能已經寄出，
    /// 所以不自動寄送，由使用者逐筆決定立即寄送、重新選擇寄送時間、返回草稿或捨棄。
    /// </summary>
    Restored,
}

/// <summary>凍結時選擇的送出動作；排程到期時照樣執行。</summary>
public enum SendAction
{
    /// <summary>寄送。</summary>
    Send,

    /// <summary>寄送之後封存來源郵件的討論串。</summary>
    SendAndArchive,
}

/// <summary>寄出之後要在來源郵件上標記的回覆種類。</summary>
public enum SubmissionReplyKind
{
    /// <summary>回覆或全部回覆：標上已回覆。</summary>
    Reply,

    /// <summary>轉寄或以附件轉寄：標上已轉寄。</summary>
    Forward,
}

/// <summary>寄件備份中保留寄出郵件副本的方式，依帳號的供應者在凍結時決定。</summary>
public enum SentCopyPolicy
{
    /// <summary>伺服器自動保存寄出的郵件（Gmail）：不核對、不附加，所以不會有重複的副本。</summary>
    ServerSaves,

    /// <summary>先核對伺服器是否已經自動保存，沒有才把快照附加到寄件備份。</summary>
    CheckThenAppend,
}

/// <summary>
/// 寄件副本的狀態。提交被接受之前一律是 <see cref="NotStarted"/>；寄件副本的任何狀態與動作都不會改變提交，也不會再次提交。
/// </summary>
public enum SentCopyState
{
    /// <summary>提交還沒有被接受。</summary>
    NotStarted,

    /// <summary>政策是伺服器保存，不需要做任何事。</summary>
    NotNeeded,

    /// <summary>等待核對的時間（接受之後一段時間、帳號已連線時開始）。</summary>
    Pending,

    /// <summary>正在寄件備份中核對伺服器是否已經保存。</summary>
    Checking,

    /// <summary>附加快照之前先寫入的狀態。</summary>
    Appending,

    /// <summary>附加的回覆遺失或在附加中結束：重新連線後先核對。</summary>
    OutcomeUnknown,

    /// <summary>寄件備份中有這封郵件的副本。</summary>
    Done,

    /// <summary>沒有寄件備份資料夾，或明確的失敗達到上限；只能由使用者重試副本。</summary>
    Failed,
}

/// <summary>寄送最後一次失敗的細節，供待寄匣顯示與診斷。</summary>
/// <param name="Category">
/// 錯誤類別：<see cref="MailErrorCategory"/> 的名稱；不是連線或協定的錯誤（例如應用程式在提交中結束）時為 <see langword="null"/>。
/// </param>
/// <param name="Reason">
/// 原因：<see cref="MailErrorReason"/> 的名稱，或寄送特有的原因的名稱（例如 <see cref="Interrupted"/> 的原因、被拒的 SMTP 階段）。
/// 介面以它對應說明文字，不認得的原因使用一般的說明。
/// </param>
/// <param name="Code">SMTP 的狀態碼與增強狀態碼（例如 <c>550 5.1.1</c>）或其他診斷代碼；沒有時為 <see langword="null"/>。不得含有位址。</param>
public sealed record SubmissionError(string? Category, string Reason, string? Code)
{
    /// <summary>應用程式在提交中結束，啟動時把寄送改為結果待確認所記下的錯誤。</summary>
    public static SubmissionError Interrupted { get; } = new(null, "Interrupted", null);

    /// <summary>由分類過的連線錯誤建立：類別與原因取名稱，診斷代碼成為代碼。</summary>
    public static SubmissionError From(MailError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new SubmissionError(error.Category.ToString(), error.Reason.ToString(), error.Diagnostic);
    }
}

/// <summary>一位被伺服器拒絕的收件者。</summary>
/// <param name="Address">收件者的位址（信封中的值）。</param>
/// <param name="Code">SMTP 的狀態碼，可以附增強狀態碼，例如 <c>550 5.1.1</c>。</param>
/// <param name="Message">伺服器的回應文字；沒有時為 <see langword="null"/>。可能含有位址，只保存供顯示，不寫入日誌。</param>
public sealed record RejectedRecipient(string Address, string Code, string? Message);

/// <summary>
/// 一次提交的結果，由寄送工作者依 SMTP 的結果分類產生：已接受、確定沒有寄出而可以重試、確定沒有寄出而不能重試、
/// 驗證被拒、結果不明。只有「郵件內容開始傳送之後」的失敗是結果不明。
/// </summary>
public abstract record SubmissionResult
{
    private protected SubmissionResult()
    {
    }
}

/// <summary>伺服器接受了郵件。</summary>
/// <param name="ServerResponse">伺服器的最終回應（通常帶有佇列編號）；沒有時為 <see langword="null"/>。</param>
public sealed record SubmissionAccepted(string? ServerResponse) : SubmissionResult;

/// <summary>確定沒有寄出、暫時性的失敗：回到待送出，依嘗試次數延後重試，次數達到上限時改為需要處理。</summary>
/// <param name="Error">失敗的細節。</param>
/// <param name="NetworkUnavailable">系統沒有網路：回到待送出等待連線，不計入嘗試次數、不延後。</param>
public sealed record SubmissionRetryableFailure(SubmissionError Error, bool NetworkUnavailable = false) : SubmissionResult;

/// <summary>確定沒有寄出、不能自動重試：改為需要處理。</summary>
/// <param name="Reason">需要處理的原因；必須是伺服器拒絕的原因之一（<see cref="SubmissionRules.IsServerRejection"/>）。</param>
/// <param name="Error">失敗的細節。</param>
/// <param name="RejectedRecipients">每一位被拒的收件者與原因；原因不是收件者被拒時通常是空的。</param>
/// <param name="ServerResponse">伺服器的回應文字；沒有時為 <see langword="null"/>。</param>
public sealed record SubmissionPermanentFailure(
    SubmissionAttentionReason Reason,
    SubmissionError Error,
    IReadOnlyList<RejectedRecipient> RejectedRecipients,
    string? ServerResponse) : SubmissionResult;

/// <summary>
/// 驗證被拒：寄送回到待送出、不計入嘗試次數；帳號改為需要重新授權（由寄送工作者通知帳號的狀態），恢復之後再提交。
/// </summary>
/// <param name="Error">失敗的細節。</param>
public sealed record SubmissionAuthenticationFailure(SubmissionError Error) : SubmissionResult;

/// <summary>結果不明：郵件內容已開始傳送卻沒有得到最終回覆。改為結果待確認，任何路徑都不自動重送。</summary>
/// <param name="Error">失敗的細節。</param>
public sealed record SubmissionOutcomeUnknown(SubmissionError Error) : SubmissionResult;
