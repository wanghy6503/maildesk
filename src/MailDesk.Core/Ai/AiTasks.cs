using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Ai;

/// <summary>任務的識別碼（本機資料庫的列）。</summary>
public readonly record struct AiTaskId(long Value);

/// <summary>任務的狀態。轉移的規則見 <see cref="AiTaskStates.CanTransition"/>。</summary>
public enum AiTaskState
{
    /// <summary>排隊：等待執行的名額（也包含詢問同意與檢查預算的期間）。</summary>
    Queued,

    /// <summary>執行中：已送出請求。</summary>
    Running,

    /// <summary>完成：全部段落正常結束，沒有任何缺口。</summary>
    Completed,

    /// <summary>未完整：有結果但有缺口（<see cref="AiTaskSnapshot.Gaps"/>）。結果可以檢視，但要標示缺口。</summary>
    Incomplete,

    /// <summary>失敗：沒有可用的結果（<see cref="AiTaskSnapshot.Failures"/>）。</summary>
    Failed,

    /// <summary>已取消：使用者取消或應用程式結束（<see cref="AiTaskSnapshot.CancelReason"/>）。</summary>
    Cancelled,
}

/// <summary>任務的狀態機。</summary>
public static class AiTaskStates
{
    /// <summary>任務已經結束（完成、未完整、失敗或已取消），之後不再改變。</summary>
    public static bool IsFinished(AiTaskState state) => state is AiTaskState.Completed or AiTaskState.Incomplete or AiTaskState.Failed or AiTaskState.Cancelled;

    /// <summary>
    /// 允許的轉移：排隊 → 執行中、已取消、失敗；執行中 → 完成、未完整、失敗、已取消；結束的狀態不再轉移。
    /// 命中快取的任務建立時就是完成，不經過轉移。
    /// </summary>
    public static bool CanTransition(AiTaskState from, AiTaskState to) => (from, to) switch
    {
        (AiTaskState.Queued, AiTaskState.Running or AiTaskState.Cancelled or AiTaskState.Failed) => true,
        (AiTaskState.Running, AiTaskState.Completed or AiTaskState.Incomplete or AiTaskState.Failed or AiTaskState.Cancelled) => true,
        _ => false,
    };

    /// <summary>
    /// 任務還在排隊（沒有送出任何請求）時可能的失敗原因：設定、金鑰、同意、預算與能力。其他原因只在送出請求之後發生。
    /// </summary>
    public static bool CanFailWhileQueued(AiFailureReason reason) => reason is AiFailureReason.NotConfigured
        or AiFailureReason.KeyUnavailable or AiFailureReason.KeyNotConfirmed or AiFailureReason.ConsentRequired
        or AiFailureReason.BudgetExceeded or AiFailureReason.CapabilityMissing;
}

/// <summary>失敗的原因。</summary>
public enum AiFailureReason
{
    /// <summary>尚未設定：沒有可用的模型設定檔或供應者，或供應者在任務建立後被刪除、端點的來源被改變。</summary>
    NotConfigured,

    /// <summary>金鑰無法讀取（不存在或無法解密）。</summary>
    KeyUnavailable,

    /// <summary>端點的來源在保存金鑰之後改變了：金鑰不送出，使用者要重新輸入或確認沿用。</summary>
    KeyNotConfirmed,

    /// <summary>資料政策尚未同意（使用者取消了詢問、沒有介面可以詢問，或同意在執行中被撤回）。</summary>
    ConsentRequired,

    /// <summary>預算不足：估計的用量會超過每日或每月的上限。</summary>
    BudgetExceeded,

    /// <summary>驗證失敗（金鑰無效）。</summary>
    Authentication,

    /// <summary>權限不足。</summary>
    PermissionDenied,

    /// <summary>端點拒絕請求（參數或格式）；<see cref="AiFailure.ServerErrorType"/> 帶伺服器的錯誤類型。</summary>
    InvalidRequest,

    /// <summary>找不到模型。</summary>
    ModelNotFound,

    /// <summary>內容超過模型的上限。</summary>
    ContextTooLong,

    /// <summary>速率限制；<see cref="AiFailure.RetryAt"/> 是伺服器指示可以再試的時間（有的話）。</summary>
    RateLimited,

    /// <summary>服務過載；<see cref="AiFailure.RetryAt"/> 同上。</summary>
    Overloaded,

    /// <summary>伺服器錯誤。</summary>
    ServerError,

    /// <summary>網路錯誤（連線失敗、中斷、TLS）。</summary>
    Network,

    /// <summary>逾時（第一個事件、事件間隔或整體）。</summary>
    Timeout,

    /// <summary>端點轉址；不跟隨，<see cref="AiFailure.RedirectOrigin"/> 是目標的來源。</summary>
    Redirected,

    /// <summary>回應格式錯誤，包含結構化輸出驗證失敗。</summary>
    InvalidResponse,

    /// <summary>模型拒絕或內容過濾中止了回答；<see cref="AiFailure.RefusalCategory"/> 是類別（內容過濾是 <c>content_filter</c>）。</summary>
    Refusal,

    /// <summary>模型設定檔沒有宣告這個動作需要的能力（<see cref="AiFailure.MissingCapabilities"/>）。</summary>
    CapabilityMissing,
}

/// <summary>一個失敗與它的細節。不含任何提示詞、郵件內容、回應的內容或金鑰。</summary>
/// <param name="Reason">原因。</param>
public sealed record AiFailure(AiFailureReason Reason)
{
    /// <summary>伺服器的錯誤類型代碼（例如 <c>invalid_request_error</c>）。</summary>
    public string? ServerErrorType { get; init; }

    /// <summary>HTTP 狀態碼。</summary>
    public int? StatusCode { get; init; }

    /// <summary>伺服器指示可以再試的時間；超過閘道願意等待的上限時不自動重試，介面以它說明。</summary>
    public DateTimeOffset? RetryAt { get; init; }

    /// <summary>轉址目標的來源（scheme、主機與連接埠）。</summary>
    public string? RedirectOrigin { get; init; }

    /// <summary>拒絕的類別；內容過濾是 <c>content_filter</c>。</summary>
    public string? RefusalCategory { get; init; }

    /// <summary>缺少的能力（<see cref="AiFailureReason.CapabilityMissing"/>）。</summary>
    public AiModelCapabilities MissingCapabilities { get; init; }

    /// <summary>內容過濾的拒絕類別。</summary>
    public const string ContentFilterCategory = "content_filter";
}

/// <summary>未完整的缺口種類。</summary>
public enum AiGapKind
{
    /// <summary>輸出達到上限而被截斷。</summary>
    OutputTruncated,

    /// <summary>回應以無法辨識的原因結束。</summary>
    UnknownFinish,

    /// <summary>
    /// 已有輸出之後回應中斷：串流沒有結束訊號（<see cref="AiTaskGap.Failure"/> 為 <see langword="null"/>），
    /// 或逾時、網路與伺服器錯誤（<see cref="AiTaskGap.Failure"/> 說明）。
    /// </summary>
    Interrupted,

    /// <summary>一個段落沒有可用的結果（<see cref="AiTaskGap.Failure"/> 說明），其他段落有結果。</summary>
    SegmentFailed,

    /// <summary>呼叫端在定義中標示的來源缺口（<see cref="AiTaskGap.Source"/>）：部分郵件沒有內文、超出長度只處理了部分。</summary>
    SourceGap,

    /// <summary>任務建立之後討論串有新郵件，結果不包含它（<see cref="IAiTask.ReportSourceChanged"/>）。</summary>
    SourceChanged,
}

/// <summary>呼叫端標示的來源缺口種類。</summary>
public enum AiSourceGapKind
{
    /// <summary>郵件的內文沒有下載，沒有送出。</summary>
    MissingBody,

    /// <summary>超出長度，只處理了部分內容。</summary>
    InputTruncated,
}

/// <summary>呼叫端標示的來源缺口。</summary>
/// <param name="Kind">種類。</param>
/// <param name="Messages">受影響的郵件。</param>
public sealed record AiSourceGap(AiSourceGapKind Kind, IReadOnlyList<MessageId> Messages);

/// <summary>未完整的一個缺口。</summary>
/// <param name="Kind">種類。</param>
public sealed record AiTaskGap(AiGapKind Kind)
{
    /// <summary>缺口所在的段落識別；在彙整的請求中或與段落無關時為 <see langword="null"/>。</summary>
    public string? Segment { get; init; }

    /// <summary>中斷或段落失敗的原因。</summary>
    public AiFailure? Failure { get; init; }

    /// <summary>來源缺口的內容（<see cref="AiGapKind.SourceGap"/>）。</summary>
    public AiSourceGap? Source { get; init; }
}

/// <summary>取消的原因。</summary>
public enum AiCancelReason
{
    /// <summary>使用者取消。</summary>
    User,

    /// <summary>應用程式結束時任務還在排隊或執行中（下次啟動時標記）。</summary>
    ApplicationExited,
}

/// <summary>任務的來源郵件：識別碼與建立時的內容雜湊。</summary>
/// <param name="Message">郵件。</param>
/// <param name="ContentHash">呼叫端計算的內容雜湊（例如送出的文字的 SHA-256）；內容改變時必須改變，快取因此不會套用到改變後的內容。</param>
public sealed record AiSourceMessage(MessageId Message, string ContentHash);

/// <summary>
/// 任務的來源綁定，建立時凍結。結果只屬於這個來源：介面只把結果顯示在相符的來源上。
/// 只有郵件與選取文字的來源會寫入結果快取（結果隨郵件被清除或帳號被移除而刪除）；草稿與沒有來源的任務不快取。
/// </summary>
public abstract record AiTaskSource
{
    private protected AiTaskSource()
    {
    }

    /// <summary>沒有郵件來源（例如自然語言搜尋、每日簡報）。</summary>
    public static AiTaskSource None { get; } = new NoSource();

    /// <summary>單封或整串（依時間順序）。</summary>
    /// <exception cref="ArgumentException">清單是空的。</exception>
    public static AiTaskSource FromMessages(IReadOnlyList<AiSourceMessage> messages) => new MessagesSource(messages);

    /// <summary>郵件中選取的文字：來源是那封郵件，另帶選取文字的雜湊。</summary>
    public static AiTaskSource FromSelection(AiSourceMessage message, string selectionHash) => new SelectionSource(message, selectionHash);

    /// <summary>草稿與它的修訂（撰寫助手）；選取改寫時另帶選取文字的雜湊。</summary>
    public static AiTaskSource FromDraft(DraftId draft, long revision, string? selectionHash = null) => new DraftSource(draft, revision, selectionHash);

    /// <summary>沒有來源。</summary>
    public sealed record NoSource : AiTaskSource;

    /// <summary>郵件來源。</summary>
    public sealed record MessagesSource : AiTaskSource
    {
        public MessagesSource(IReadOnlyList<AiSourceMessage> messages)
        {
            ArgumentNullException.ThrowIfNull(messages);
            if (messages.Count == 0 || messages.Any(m => m is null || string.IsNullOrEmpty(m.ContentHash)))
            {
                throw new ArgumentException("At least one source message with a content hash is required.", nameof(messages));
            }

            Messages = messages;
        }

        public IReadOnlyList<AiSourceMessage> Messages { get; }
    }

    /// <summary>選取文字的來源。</summary>
    public sealed record SelectionSource : AiTaskSource
    {
        public SelectionSource(AiSourceMessage message, string selectionHash)
        {
            ArgumentNullException.ThrowIfNull(message);
            ArgumentException.ThrowIfNullOrEmpty(message.ContentHash);
            ArgumentException.ThrowIfNullOrEmpty(selectionHash);
            Message = message;
            SelectionHash = selectionHash;
        }

        public AiSourceMessage Message { get; }

        public string SelectionHash { get; }
    }

    /// <summary>草稿的來源。</summary>
    public sealed record DraftSource(DraftId Draft, long Revision, string? SelectionHash) : AiTaskSource;
}

/// <summary>
/// 驗證一個請求的輸出（例如結構化結果的 JSON）。輸出合格時傳回 <see langword="null"/>；
/// 不合格時傳回錯誤的說明（英文，會附在重試的請求中給模型看，不得含金鑰）。閘道附上錯誤再試一次，仍不合格就是「回應格式錯誤」。
/// 只驗證正常結束的輸出；在任務的執行緒上呼叫，不得擲出例外（擲出的例外視為不合格）。
/// </summary>
public delegate string? AiOutputValidator(string output);

/// <summary>任務的一個段落：一個模型請求與它的識別。</summary>
/// <param name="Id">段落識別（例如 <c>m1</c>、<c>m1#2</c>）；同一個任務中不得重複，記錄在缺口中。</param>
/// <param name="Request">請求。</param>
/// <param name="Validator">輸出的驗證；為 <see langword="null"/> 時不驗證。</param>
public sealed record AiTaskSegment(string Id, AiModelRequest Request, AiOutputValidator? Validator = null);

/// <summary>彙整各段落結果的最後一個請求。</summary>
/// <param name="Request">請求。</param>
/// <param name="Validator">輸出的驗證。</param>
public sealed record AiCombineRequest(AiModelRequest Request, AiOutputValidator? Validator = null);

/// <summary>一個段落的結果，交給彙整的函式。</summary>
/// <param name="Id">段落識別。</param>
/// <param name="Text">輸出的文字；沒有輸出時是空字串。截斷或中斷的段落也有（部分的）文字。</param>
/// <param name="Succeeded">正常結束且通過驗證。</param>
/// <param name="Finish">結束原因；沒有收到結束訊號時為 <see langword="null"/>。</param>
/// <param name="Failure">段落失敗或中斷的原因。</param>
public sealed record AiSegmentResult(string Id, string Text, bool Succeeded, AiFinishReason? Finish, AiFailure? Failure);

/// <summary>
/// 內容處理類動作的任務定義。建立時閘道凍結：動作、優先級、帳號、來源、供應者與端點的來源、模型設定檔與版本、
/// 推理強度、提示詞版本與輸出選項；之後設定的改變不影響這個任務（供應者被刪除或端點的來源改變時任務以「尚未設定」失敗）。
/// </summary>
public sealed record AiTaskDefinition
{
    public required AiAction Action { get; init; }

    public AiPriority Priority { get; init; } = AiPriority.Interactive;

    /// <summary>來源所屬的帳號；帳號被移除時任務的紀錄與快取的結果一併刪除。</summary>
    public AccountId? Account { get; init; }

    public required AiTaskSource Source { get; init; }

    /// <summary>使用者在面板中選的模型設定檔；<see langword="null"/> 時使用動作的模型或預設模型。</summary>
    public AiModelProfileId? Model { get; init; }

    /// <summary>提示詞的版本（程式定義，例如 <c>summarize/3</c>）；屬於快取鍵，改變提示詞時一定要改變它。</summary>
    public required string PromptVersion { get; init; }

    /// <summary>
    /// 輸出選項的固定文字（例如 <c>lang=zh-TW;target=en</c>）；屬於快取鍵。相同的選項必須產生相同的文字。
    /// </summary>
    public string OutputOptions { get; init; } = string.Empty;

    /// <summary>送出的內容種類；同意的畫面據此說明。</summary>
    public AiOutboundContent Content { get; init; } = AiOutboundContent.MessageText;

    /// <summary>
    /// 動作需要的能力；模型設定檔沒有宣告時任務以 <see cref="AiFailureReason.CapabilityMissing"/> 失敗。
    /// 請求帶有工具時另外需要 <see cref="AiModelCapabilities.ToolUse"/>。
    /// </summary>
    public AiModelCapabilities RequiredCapabilities { get; init; }

    /// <summary>
    /// 段落，至少一個，依序執行。單封、短的內容只有一個段落；超過長度的內容由呼叫端切成多段。
    /// </summary>
    public required IReadOnlyList<AiTaskSegment> Segments { get; init; }

    /// <summary>
    /// 以各段落的結果建立最後一個（彙整的）請求；為 <see langword="null"/> 時沒有彙整，任務的文字是各段落的文字依序以空行連接。
    /// 至少一個段落有輸出時才呼叫；它擲出的例外視為「回應格式錯誤」。
    /// </summary>
    public Func<IReadOnlyList<AiSegmentResult>, AiCombineRequest>? Combine { get; init; }

    /// <summary>呼叫端已知的來源缺口（沒有下載的內文、只處理了部分）；有任何一項時結果最多是未完整。</summary>
    public IReadOnlyList<AiSourceGap> SourceGaps { get; init; } = [];

    /// <summary>
    /// 先查結果快取；為否時一定執行（例如使用者按了「重試」），完成的結果仍然寫入快取並取代舊的。
    /// </summary>
    public bool ReadCache { get; init; } = true;
}

/// <summary>token 用量與費用的合計。欄位為 <see langword="null"/> 表示未知（不是零）：任何一次呼叫的用量或單價未知，合計就是未知。</summary>
/// <param name="InputTokens">輸入 token（含快取讀寫的輸入）。</param>
/// <param name="OutputTokens">輸出 token。</param>
/// <param name="CostUsd">費用（美元）。</param>
public sealed record AiUsageTotals(long? InputTokens, long? OutputTokens, decimal? CostUsd)
{
    /// <summary>沒有任何呼叫：零，而且是已知的。</summary>
    public static AiUsageTotals Zero { get; } = new(0, 0, 0m);

    /// <summary>合計：任一方未知則未知。</summary>
    public AiUsageTotals Add(AiUsageTotals other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new AiUsageTotals(InputTokens + other.InputTokens, OutputTokens + other.OutputTokens, CostUsd + other.CostUsd);
    }
}

/// <summary>段落的進度。</summary>
public enum AiSegmentState
{
    Pending,
    Running,

    /// <summary>有結果（可能是部分的，見任務的缺口）。</summary>
    Done,

    /// <summary>沒有可用的結果。</summary>
    Failed,
}

/// <summary>段落的快照。</summary>
/// <param name="Id">段落識別。</param>
/// <param name="State">進度。</param>
/// <param name="Text">目前的文字。</param>
public sealed record AiSegmentSnapshot(string Id, AiSegmentState State, string Text);

/// <summary>任務使用的模型（凍結的模型設定檔）。</summary>
/// <param name="Profile">模型設定檔。</param>
/// <param name="Version">模型設定檔的版本。</param>
/// <param name="ModelId">送出的模型識別碼。</param>
/// <param name="DisplayName">顯示的名稱。</param>
/// <param name="ResponseModel">實際回答的模型（供應者有回報時；拒絕時改用的模型也記錄在這裡）。</param>
public sealed record AiTaskModel(AiModelProfileId Profile, int Version, string ModelId, string DisplayName, string? ResponseModel);

/// <summary>命中快取時，先前的結果的資訊；介面標示「先前的結果」與當時的時間與模型。</summary>
/// <param name="CreatedAt">結果產生的時間。</param>
/// <param name="ModelDisplayName">當時的模型設定檔名稱。</param>
/// <param name="ResponseModel">當時實際回答的模型。</param>
/// <param name="Usage">當時的用量與費用。</param>
public sealed record AiCachedResultInfo(DateTimeOffset CreatedAt, string ModelDisplayName, string? ResponseModel, AiUsageTotals Usage);

/// <summary>任務的快照。不可變；任務改變時換成新的物件。</summary>
public sealed record AiTaskSnapshot
{
    public required AiTaskId Id { get; init; }

    public required AiTaskState State { get; init; }

    /// <summary>
    /// 目前的文字：有彙整時是彙整的輸出（彙整開始之前是空字串），沒有彙整時是各段落的文字依序以空行連接。
    /// 未完整、失敗與已取消的任務也保留已收到的文字，介面要依狀態標示。
    /// </summary>
    public string Text { get; init; } = string.Empty;

    public IReadOnlyList<AiSegmentSnapshot> Segments { get; init; } = [];

    /// <summary>失敗的原因；狀態是失敗時至少一項。</summary>
    public IReadOnlyList<AiFailure> Failures { get; init; } = [];

    /// <summary>缺口；狀態是未完整時至少一項。</summary>
    public IReadOnlyList<AiTaskGap> Gaps { get; init; } = [];

    /// <summary>取消的原因；只有已取消時有值。</summary>
    public AiCancelReason? CancelReason { get; init; }

    /// <summary>這次執行的用量與費用（命中快取時是零）；未知的部分是 <see langword="null"/>。</summary>
    public AiUsageTotals Usage { get; init; } = AiUsageTotals.Zero;

    /// <summary>使用的模型；AI 尚未設定時為 <see langword="null"/>。</summary>
    public AiTaskModel? Model { get; init; }

    /// <summary>命中快取時是先前的結果的資訊；其他時候為 <see langword="null"/>。</summary>
    public AiCachedResultInfo? Cached { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? StartedAt { get; init; }

    public DateTimeOffset? FinishedAt { get; init; }

    /// <summary>已經結束。</summary>
    public bool IsFinished => AiTaskStates.IsFinished(State);
}

/// <summary>
/// 一個任務的把手。快照的通知在任務的工作執行緒上依序引發；先訂閱 <see cref="Changed"/> 再讀 <see cref="Current"/>，就不會漏掉任何改變。
/// </summary>
public interface IAiTask
{
    AiTaskId Id { get; }

    /// <summary>建立時的定義。</summary>
    AiTaskDefinition Definition { get; }

    /// <summary>目前的快照。</summary>
    AiTaskSnapshot Current { get; }

    /// <summary>
    /// 快照改變之後引發（狀態、文字的增量、段落、用量）。在背景執行緒上，介面要自行切換到介面執行緒；處理常式必須立即返回、不得擲出例外。
    /// </summary>
    event EventHandler<AiTaskSnapshot>? Changed;

    /// <summary>任務結束時完成，結果是最後的快照（已經寫入資料庫）。不會以例外結束。</summary>
    Task<AiTaskSnapshot> Completion { get; }

    /// <summary>
    /// 取消：排隊中的任務離開佇列，執行中的請求停止（只保證本機停止；已收到的用量照記，沒收到用量時費用是未知）。
    /// 已經結束時不做任何事。
    /// </summary>
    void Cancel();

    /// <summary>
    /// 呼叫端偵測到任務建立之後討論串有新郵件：任務結束時加上 <see cref="AiGapKind.SourceChanged"/>（因此最多是未完整，不寫入快取）。
    /// 已經結束時不做任何事；結束之後的新郵件由介面自行標示。
    /// </summary>
    void ReportSourceChanged();
}
