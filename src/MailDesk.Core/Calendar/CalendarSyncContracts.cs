using MailDesk.Core.Accounts;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Calendar;

/// <summary>開啟一個帳號的行事曆同步的結果。</summary>
public enum CalendarEnableOutcome
{
    /// <summary>已開啟：探索成功、行事曆已建立，第一次同步已排入。</summary>
    Enabled,

    /// <summary>這個帳號已經開啟。</summary>
    AlreadyEnabled,

    /// <summary>這種帳號不支援行事曆同步（Microsoft 帳號、本機封存）。</summary>
    NotSupported,

    /// <summary>帳號不存在，或連線設定無法使用（需要重新設定）。</summary>
    AccountUnavailable,

    /// <summary>還原後的暫停期間不連線，解除之後再開啟。</summary>
    PausedAfterRestore,

    /// <summary>OAuth 帳號還沒有行事曆的授權（需要先完成漸進同意），或密碼類帳號的密碼無法讀取。</summary>
    AuthorizationRequired,

    /// <summary>使用者輸入的網址不是 https，或伺服器轉址到不是 https 的網址。</summary>
    HttpsRequired,

    /// <summary>無法連線、逾時或伺服器暫時無法服務。</summary>
    Unreachable,

    /// <summary>伺服器拒絕帳密或權杖。</summary>
    CredentialRejected,

    /// <summary>伺服器的憑證不受信任，而且不是帳號放行的憑證。</summary>
    CertificateUntrusted,

    /// <summary>找不到行事曆服務（沒有主體或首頁），或伺服器的回應無法使用。</summary>
    ServiceNotFound,

    /// <summary>
    /// DNS 服務紀錄指向與電子郵件不同網域的主機（<see cref="CalendarEnableResult.Host"/>）：DNS 的回應沒有驗證，
    /// 所以送出帳密之前需要使用者確認那台主機；確認後帶著它再開啟一次。
    /// </summary>
    HostConfirmationRequired,
}

/// <summary>開啟行事曆同步的結果。</summary>
/// <param name="Outcome">結果。</param>
/// <param name="Calendars">開啟時建立的行事曆數；沒有開啟時是 0。</param>
public sealed record CalendarEnableResult(CalendarEnableOutcome Outcome, int Calendars = 0)
{
    /// <summary>憑證不受信任時伺服器的憑證，供使用者檢視後放行；其他情形為 <see langword="null"/>。</summary>
    public ServerCertificateInfo? Certificate { get; init; }

    /// <summary>需要使用者確認的主機（<see cref="CalendarEnableOutcome.HostConfirmationRequired"/>，ASCII 形式）；其他情形為 <see langword="null"/>。</summary>
    public string? Host { get; init; }
}

/// <summary>關閉同步之前要讓使用者確認的內容：會從這台電腦移除的資料。</summary>
/// <param name="Calendars">行事曆數。</param>
/// <param name="Events">事件數（資源數）。</param>
/// <param name="PendingChanges">還沒有送出、會被捨棄的寫入。</param>
public sealed record CalendarDisableImpact(int Calendars, int Events, int PendingChanges);

/// <summary>一個帳號的行事曆同步的狀態。</summary>
public enum CalendarSyncState
{
    /// <summary>沒有開啟。</summary>
    Disabled,

    /// <summary>還原後的暫停期間不同步。</summary>
    PausedAfterRestore,

    /// <summary>已同步，等待下一次。</summary>
    Idle,

    /// <summary>正在同步或送出寫入。</summary>
    Syncing,

    /// <summary>暫時的錯誤，等待退避之後重試。</summary>
    Waiting,

    /// <summary>帳密或權杖重試後仍被拒，需要重新登入；只影響行事曆同步。</summary>
    NeedsSignIn,

    /// <summary>錯誤超過重試上限或不會因重試而改善（例如憑證不受信任、沒有權限）；等使用者立即同步。</summary>
    Failed,
}

/// <summary>一個帳號的行事曆同步的狀態，供帳號設定的「行事曆」區段與需要處理中心顯示。</summary>
/// <param name="Account">帳號。</param>
/// <param name="State">狀態。</param>
public sealed record CalendarSyncStatus(AccountId Account, CalendarSyncState State)
{
    /// <summary>最近一次完成整輪同步的時間；還沒有完成過時為 <see langword="null"/>。</summary>
    public DateTimeOffset? LastCompletedAt { get; init; }

    /// <summary>最近一次失敗的錯誤；成功之後為 <see langword="null"/>。</summary>
    public MailError? Error { get; init; }

    /// <summary>連續失敗的輪數。</summary>
    public int ConsecutiveFailures { get; init; }

    /// <summary>等待中時，下一次嘗試的時間。</summary>
    public DateTimeOffset? NextAttemptAt { get; init; }

    /// <summary>連續失敗達到這個輪數時列入需要處理（暫時的錯誤仍依退避繼續重試）。</summary>
    public const int AttentionThreshold = 5;

    /// <summary>需要使用者處理（列入需要處理中心）：需要重新登入、不會因重試而改善的錯誤，或連續失敗超過重試上限。</summary>
    public bool NeedsAttention => State is CalendarSyncState.NeedsSignIn or CalendarSyncState.Failed || ConsecutiveFailures >= AttentionThreshold;
}

/// <summary>
/// 行事曆同步：每個帳號明確開啟，與郵件的同步執行者分開，同一個帳號的行事曆依序同步。
/// 還原後的暫停期間不同步、不送出寫入。
/// </summary>
public interface ICalendarSync
{
    /// <summary>任何帳號的同步狀態改變時引發；可能在任何執行緒上引發。</summary>
    event EventHandler? StatusChanged;

    /// <summary>帳號是否開啟了行事曆同步。</summary>
    Task<bool> IsEnabledAsync(AccountId account, CancellationToken cancellationToken = default);

    /// <summary>
    /// 開啟同步：先探索（密碼類帳號依序使用 <paramref name="userUrl"/>、供應者描述的端點、DNS 服務紀錄、固定的探索路徑；
    /// Google 使用 Google 的端點），成功後在一個交易中建立行事曆並排入第一次同步。失敗時維持關閉。
    /// </summary>
    /// <param name="account">帳號。</param>
    /// <param name="userUrl">使用者輸入的網址（只接受 https）；沒有時為 <see langword="null"/>。</param>
    /// <param name="confirmedHost">
    /// 使用者確認過的主機（上一次的結果是 <see cref="CalendarEnableOutcome.HostConfirmationRequired"/> 時它的 <see cref="CalendarEnableResult.Host"/>）；
    /// 沒有時為 <see langword="null"/>。之後的同步從探索成功的網址開始，不再經過 DNS 服務紀錄，所以不保存這個主機。
    /// </param>
    /// <param name="cancellationToken">取消。</param>
    Task<CalendarEnableResult> EnableAsync(AccountId account, Uri? userUrl, string? confirmedHost, CancellationToken cancellationToken = default);

    /// <summary>關閉之前要讓使用者確認的內容。</summary>
    Task<CalendarDisableImpact> GetDisableImpactAsync(AccountId account, CancellationToken cancellationToken = default);

    /// <summary>關閉同步：停止同步，在一個交易中刪除帳號的行事曆、資源與待送出的意圖。伺服器上的資料不受影響。</summary>
    Task DisableAsync(AccountId account, CancellationToken cancellationToken = default);

    /// <summary>使用者要求立即同步（「重新整理」或「立即同步」）：重設退避並立即同步；<see langword="null"/> 時是所有開啟的帳號。</summary>
    void SyncNow(AccountId? account = null);

    /// <summary>開啟行事曆檢視：上次同步超過 2 分鐘的帳號立即同步。</summary>
    void ViewOpened();

    /// <summary>收到含行事曆部分的新郵件：同一個帳號每分鐘最多一次同步。</summary>
    void CalendarMailArrived(AccountId account);

    /// <summary>網路恢復或系統從睡眠恢復：重設退避並立即同步所有開啟的帳號。</summary>
    void ConnectivityRestored();

    /// <summary>開啟了同步的帳號目前的狀態。</summary>
    IReadOnlyList<CalendarSyncStatus> GetStatuses();
}

/// <summary>本機的行事曆顯示設定（顏色與隱藏）：存在設定中，不寫回伺服器。</summary>
public interface ICalendarDisplaySettings
{
    /// <summary>設定本機的顏色（<c>#RRGGBB</c>）；<see langword="null"/> 時恢復伺服器的顏色。</summary>
    /// <exception cref="ArgumentException">顏色不是 <c>#RRGGBB</c>。</exception>
    Task SetColorAsync(CalendarId calendar, string? color, CancellationToken cancellationToken = default);

    /// <summary>在檢視中隱藏或顯示行事曆。</summary>
    Task SetHiddenAsync(CalendarId calendar, bool hidden, CancellationToken cancellationToken = default);
}

/// <summary>待送出的寫入在本機的識別碼。</summary>
public readonly record struct CalendarChangeId(long Value);

/// <summary>寫入的種類。</summary>
public enum CalendarWriteKind
{
    /// <summary>把邀請的事件加入行事曆。</summary>
    AddToCalendar,

    /// <summary>把我的回覆狀態寫回我的副本。</summary>
    WriteBackAnswer,

    /// <summary>建立事件。</summary>
    Create,

    /// <summary>修改事件的欄位（包括移動）。</summary>
    Edit,

    /// <summary>刪除事件、某一次或某一次及之後。</summary>
    Delete,

    /// <summary>「這一次及之後」的修改：分割系列。</summary>
    Split,

    /// <summary>復原或重做。</summary>
    Restore,
}

/// <summary>新增寫入意圖的結果。</summary>
public enum CalendarWriteOutcome
{
    /// <summary>已更新本機的顯示並排入待送出。</summary>
    Queued,

    /// <summary>帳號沒有開啟行事曆同步。</summary>
    NotSyncing,

    /// <summary>行事曆不存在、不是自己的或唯讀（不寫入擁有者不明或唯讀的行事曆）。</summary>
    CalendarNotWritable,

    /// <summary>寫回回覆狀態時找不到可以寫入的我的副本。</summary>
    NoCopy,

    /// <summary>邀請已在這個行事曆中（加入行事曆時）。</summary>
    AlreadyInCalendar,

    /// <summary>帳號的身分都不在與會者中。</summary>
    NotAnAttendee,

    /// <summary>主辦人是自己：不寫回答案。</summary>
    OrganizerIsMe,

    /// <summary>邀請無法解讀。</summary>
    InvitationUnreadable,

    /// <summary>行事曆的內容無法安全地修改：沒有寫入，意圖直接列入需要處理。</summary>
    UnsafeContent,
}

/// <summary>新增寫入意圖的結果。</summary>
/// <param name="Outcome">結果。</param>
/// <param name="Change">排入或列入需要處理的意圖；沒有建立時為 <see langword="null"/>。</param>
/// <param name="Resource">本機顯示改變的資源；沒有時為 <see langword="null"/>。</param>
public sealed record CalendarWriteResult(CalendarWriteOutcome Outcome, CalendarChangeId? Change = null, CalendarResourceId? Resource = null);

/// <summary>把邀請加入行事曆的要求。</summary>
/// <param name="Account">帳號。</param>
/// <param name="Calendar">目的行事曆（必須是自己的、可寫入的）。</param>
/// <param name="Invitation">邀請郵件的行事曆檔原文。</param>
/// <param name="Answer">我的回覆。</param>
/// <param name="SourceMessage">邀請的郵件；沒有時為 <see langword="null"/>。</param>
public sealed record CalendarAddRequest(AccountId Account, CalendarId Calendar, string Invitation, InviteAnswer Answer, MessageId? SourceMessage);

/// <summary>把我的回覆狀態寫回我的副本的要求。副本較舊時以邀請的版本寫入（送出時以當時的副本判斷）。</summary>
/// <param name="Account">帳號。</param>
/// <param name="Invitation">邀請郵件的行事曆檔原文。</param>
/// <param name="Answer">我的回覆。</param>
/// <param name="SourceMessage">邀請的郵件；沒有時為 <see langword="null"/>。</param>
public sealed record CalendarAnswerRequest(AccountId Account, string Invitation, InviteAnswer Answer, MessageId? SourceMessage);

/// <summary>邀請在我的行事曆中的副本。</summary>
/// <param name="Resource">資源。</param>
/// <param name="Calendar">所在的行事曆。</param>
/// <param name="CalendarName">行事曆的名稱。</param>
/// <param name="IsOutdated">副本比邀請舊（序號較小，或序號相同而時間戳記較舊），而且來賓看得到的內容不同。</param>
/// <param name="HasUnsyncedChange">副本有尚未同步的變更。</param>
public sealed record CalendarCopy(CalendarResourceId Resource, CalendarId Calendar, string CalendarName, bool IsOutdated, bool HasUnsyncedChange);

/// <summary>寫入被放棄或暫停而需要使用者處理的原因。</summary>
public enum CalendarWriteProblemReason
{
    /// <summary>這份行事曆的內容無法安全地修改（結構錯誤或有無法照原樣保留的內容）；沒有寫入。</summary>
    UnsafeContent,

    /// <summary>帳號的身分已不在與會者中。</summary>
    NotAnAttendee,

    /// <summary>副本已是另一個事件（<c>UID</c> 不同）。</summary>
    DifferentEvent,

    /// <summary>行事曆已不是自己的或已唯讀。</summary>
    NotWritable,

    /// <summary>副本已在伺服器刪除；可以改為加入行事曆。</summary>
    CopyDeleted,

    /// <summary>行事曆已在伺服器刪除。</summary>
    CalendarDeleted,

    /// <summary>伺服器拒絕這次寫入（沒有權限或不接受內容）；本機已回到伺服器的版本。</summary>
    Rejected,

    /// <summary>連續 5 輪都遇到版本衝突；可以再試一次或放棄。</summary>
    RepeatedConflicts,

    /// <summary>
    /// 伺服器上的事件在其他地方被修改，而且使用者也修改的欄位已有不同的值；沒有寫入。可以以我的修改覆寫，或放棄。
    /// </summary>
    Diverged,
}

/// <summary>一個需要使用者處理的寫入。</summary>
/// <param name="Change">意圖。</param>
/// <param name="Account">帳號。</param>
/// <param name="Kind">種類。</param>
/// <param name="Reason">原因。</param>
/// <param name="Summary">事件的標題（加入行事曆與寫回回覆狀態取自邀請，事件的編輯取自看到的值）；沒有時是空字串。</param>
/// <param name="OccurredAt">列入需要處理的時間。</param>
/// <param name="SourceMessage">邀請的郵件；沒有時為 <see langword="null"/>。</param>
public sealed record CalendarWriteProblem(
    CalendarChangeId Change,
    AccountId Account,
    CalendarWriteKind Kind,
    CalendarWriteProblemReason Reason,
    string Summary,
    DateTimeOffset OccurredAt,
    MessageId? SourceMessage)
{
    /// <summary>伺服器拒絕時的狀態碼與條件（例如 <c>403</c>、<c>409 no-uid-conflict</c>），供診斷；沒有時為 <see langword="null"/>。</summary>
    public string? ServerDetail { get; init; }

    /// <summary>
    /// 已分歧時，他人已改成不同的值而與我的修改衝突的欄位，依固定的順序。事件或那一次已不存在（他人刪除或移走）時是空的：
    /// 這時不能以我的修改覆寫，只能放棄。其他原因是空的。
    /// </summary>
    public IReadOnlyList<CalendarEditableField> DivergedFields { get; init; } = [];
}

/// <summary>
/// 行事曆的寫入：加入行事曆與寫回回覆狀態。使用者的動作在一個交易中更新本機的顯示並新增一筆待送出的意圖，
/// 同步迴圈依建立的順序以條件寫入送出。只寫入擁有者是自己、可寫入的行事曆；寫入不進入復原堆疊。
/// </summary>
public interface ICalendarWrites
{
    /// <summary>待送出或需要處理的寫入改變時引發；可能在任何執行緒上引發。</summary>
    event EventHandler? Changed;

    /// <summary>
    /// 邀請的事件在帳號中我的副本：同一個帳號的行事曆中有相同 <c>UID</c> 的資源、而且行事曆是自己的；
    /// 有多份時取可寫入的第一份（沒有可寫入的時取第一份，它不會被寫入）。沒有時為 <see langword="null"/>。
    /// </summary>
    Task<CalendarCopy?> FindMyCopyAsync(AccountId account, string invitation, CancellationToken cancellationToken = default);

    /// <summary>帳號中可以加入事件的行事曆（自己的、可寫入的），依排列順序。</summary>
    Task<IReadOnlyList<CalendarInfo>> GetWritableCalendarsAsync(AccountId account, CancellationToken cancellationToken = default);

    /// <summary>把邀請加入行事曆並設定我的回覆狀態。</summary>
    Task<CalendarWriteResult> AddToCalendarAsync(CalendarAddRequest request, CancellationToken cancellationToken = default);

    /// <summary>把我的回覆狀態寫回我的副本。</summary>
    Task<CalendarWriteResult> WriteBackAnswerAsync(CalendarAnswerRequest request, CancellationToken cancellationToken = default);

    /// <summary>資源有尚未同步到伺服器的變更。</summary>
    Task<bool> HasUnsyncedChangesAsync(CalendarResourceId resource, CancellationToken cancellationToken = default);

    /// <summary>需要使用者處理的寫入，依時間由新到舊。</summary>
    Task<IReadOnlyList<CalendarWriteProblem>> GetProblemsAsync(CancellationToken cancellationToken = default);

    /// <summary>再試一次：意圖回到待送出（連續衝突的輪數歸零）。意圖不存在時不做任何事。</summary>
    Task RetryAsync(CalendarChangeId change, CancellationToken cancellationToken = default);

    /// <summary>放棄這個意圖；本機的顯示回到伺服器的版本。意圖不存在時不做任何事。</summary>
    Task DiscardAsync(CalendarChangeId change, CancellationToken cancellationToken = default);
}
