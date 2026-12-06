using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Ai.Triage;

/// <summary>結構化卡片的種類。</summary>
public enum SmartTriageCardKind
{
    /// <summary>包裹：承運者、追蹤號碼、預計送達。</summary>
    Parcel,

    /// <summary>收據：商家、金額、日期。</summary>
    Receipt,

    /// <summary>訂位：類型、日期與時間、地點。</summary>
    Reservation,
}

/// <summary>結果的來源。</summary>
public enum SmartTriageOrigin
{
    /// <summary>郵件中的結構化標記（JSON-LD 或 microdata）；沒有呼叫模型。</summary>
    Markup,

    /// <summary>模型的結果，經過確定性的後處理（值必須出現在原文中、金額的格式、日期確定到日）。</summary>
    Model,
}

/// <summary>
/// 結構化卡片。只有屬於 <see cref="Kind"/> 的欄位可能有值；未知的值是 <see langword="null"/>，不以猜測填補。
/// 模型擷取的值都已確認出現在郵件的原文中；結構化標記的值取自寄件者宣告的標記。
/// </summary>
/// <param name="Kind">種類。</param>
public sealed record SmartTriageCard(SmartTriageCardKind Kind)
{
    /// <summary>包裹的承運者。</summary>
    public string? Carrier { get; init; }

    /// <summary>包裹的追蹤號碼。</summary>
    public string? TrackingNumber { get; init; }

    /// <summary>包裹的預計送達日。</summary>
    public DateOnly? ExpectedDelivery { get; init; }

    /// <summary>收據的商家。</summary>
    public string? Merchant { get; init; }

    /// <summary>收據的金額（原文的寫法，含幣別，例如 <c>NT$1,280</c>）。</summary>
    public string? Amount { get; init; }

    /// <summary>收據的日期，或訂位的日期。</summary>
    public DateOnly? Date { get; init; }

    /// <summary>訂位的類型（例如餐廳、航班、住宿；原文的寫法）。</summary>
    public string? ReservationType { get; init; }

    /// <summary>訂位的時間（原文的寫法，或標記中的 <c>HH:mm</c>）。</summary>
    public string? Time { get; init; }

    /// <summary>訂位的地點。</summary>
    public string? Location { get; init; }

    /// <summary>屬於這個種類的欄位都沒有值。</summary>
    public bool IsEmpty => Kind switch
    {
        SmartTriageCardKind.Parcel => Carrier is null && TrackingNumber is null && ExpectedDelivery is null,
        SmartTriageCardKind.Receipt => Merchant is null && Amount is null && Date is null,
        _ => ReservationType is null && Date is null && Time is null && Location is null,
    };
}

/// <summary>一封郵件的智慧整理結果。</summary>
/// <param name="Message">郵件。</param>
/// <param name="Thread">郵件所屬的討論串。</param>
/// <param name="Origin">來源。</param>
/// <param name="Gist">一句話的重點（最多 <see cref="SmartTriageLimits.MaxGistLength"/> 個字元；不可信的模型文字，只以文字呈現）；結構化標記沒有重點。</param>
/// <param name="NeedsAction">是否可能需要處理（電子報、行銷、收據與自動通知是否）。</param>
/// <param name="Card">結構化卡片；沒有時為 <see langword="null"/>。</param>
/// <param name="ProcessedAt">產生的時間。</param>
public sealed record SmartTriageResult(
    MessageId Message,
    ThreadId Thread,
    SmartTriageOrigin Origin,
    string? Gist,
    AiNeedsAction NeedsAction,
    SmartTriageCard? Card,
    DateTimeOffset ProcessedAt);

/// <summary>智慧整理的固定上限。</summary>
public static class SmartTriageLimits
{
    /// <summary>一句話的重點最多的字元數。</summary>
    public const int MaxGistLength = 60;

    /// <summary>每日封數上限的預設值。</summary>
    public const int DefaultDailyMessageLimit = 200;

    /// <summary>每日簡報最多送出的重點數（今天最新的）。</summary>
    public const int MaxBriefingHighlights = 100;
}

/// <summary>一個帳號的智慧整理設定。預設關閉。</summary>
/// <param name="Account">帳號。</param>
/// <param name="Enabled">啟用：之後新到達的郵件才會被處理。</param>
/// <param name="DailyMessageLimit">每天最多送給模型處理的郵件數，至少 1。</param>
/// <param name="DailyCostLimit">每天的費用上限（美元）；<see langword="null"/> 時沒有費用上限（仍受 AI 的整體預算限制）。</param>
public sealed record SmartTriageAccountSettings(
    AccountId Account,
    bool Enabled = false,
    int DailyMessageLimit = SmartTriageLimits.DefaultDailyMessageLimit,
    decimal? DailyCostLimit = null);

/// <summary>今天停止處理的原因。</summary>
public enum SmartTriageStop
{
    /// <summary>達到每日的封數上限。</summary>
    MessageLimit,

    /// <summary>達到每日的費用上限。</summary>
    CostLimit,

    /// <summary>AI 的整體預算不足。</summary>
    Budget,
}

/// <summary>今天有郵件沒有處理的原因（預算之外）；設定中據此說明要怎麼做。</summary>
public enum SmartTriageBlock
{
    /// <summary>AI 尚未設定，或智慧整理使用的模型設定檔、供應者不能使用。</summary>
    NotConfigured,

    /// <summary>遠端的供應者還沒有外傳的同意（或同意已失效）；背景功能不會跳出詢問。</summary>
    ConsentRequired,

    /// <summary>供應者設了「每次送出前確認」，背景功能無法逐封詢問。</summary>
    ConfirmEachSend,
}

/// <summary>一個帳號今天（當地日曆）的狀態。</summary>
/// <param name="Account">帳號。</param>
/// <param name="Day">當地日期。</param>
/// <param name="Messages">今天送給模型處理的郵件數。</param>
/// <param name="CostUsd">今天已知的費用。</param>
/// <param name="MessagesWithUnknownCost">費用未知的郵件數；大於零時介面要說明費用不完整。</param>
/// <param name="Stopped">今天停止處理的原因；沒有停止時為 <see langword="null"/>。</param>
/// <param name="Failed">今天模型的任務失敗的郵件數。</param>
/// <param name="Blocked">今天最近一封因為設定或同意而沒有處理的原因；沒有時為 <see langword="null"/>。</param>
public sealed record SmartTriageDay(
    AccountId Account,
    DateOnly Day,
    int Messages,
    decimal CostUsd,
    int MessagesWithUnknownCost,
    SmartTriageStop? Stopped,
    int Failed,
    SmartTriageBlock? Blocked);

/// <summary>
/// 智慧整理的設定：逐帳號的啟用與每日上限，保存在設定檔。整個程序一個，所有成員都可以從任何執行緒呼叫。
/// 使用的模型是 AI 設定中智慧整理的動作模型（沒有指定時是「大量與背景」模型，再沒有時是預設模型）。
/// </summary>
public interface ISmartTriageSettings
{
    /// <summary>帳號的設定；沒有設定過的帳號是預設值（關閉、每日 200 封、沒有費用上限）。</summary>
    SmartTriageAccountSettings ForAccount(AccountId account);

    /// <summary>有任何帳號啟用。</summary>
    bool AnyEnabled { get; }

    /// <summary>保存一個帳號的設定；之後到達的郵件依新的設定處理（停用時還沒處理的郵件不再處理）。</summary>
    /// <exception cref="ArgumentOutOfRangeException">封數上限小於 1，或費用上限是負數。</exception>
    /// <exception cref="IOException">設定無法保存；設定維持原狀。</exception>
    void Save(SmartTriageAccountSettings settings);

    /// <summary>設定改變之後引發，在呼叫 <see cref="Save"/> 的執行緒上；介面要自行切換到介面執行緒。</summary>
    event EventHandler? Changed;
}

/// <summary>結果改變的討論串。</summary>
/// <param name="threads">有新結果的討論串。</param>
public sealed class SmartTriageResultsChangedEventArgs(IReadOnlyList<ThreadId> threads) : EventArgs
{
    public IReadOnlyList<ThreadId> Threads { get; } = threads;
}

/// <summary>
/// 已產生的智慧整理結果與今天用量的讀取：<b>只讀本機已有的資料，不執行任何 AI、不下載內文</b>。清單列與閱讀區的卡片使用它，
/// 所以捲動清單與開啟郵件都不會觸發任何外傳。所有成員都可以從任何執行緒呼叫。
/// </summary>
/// <remarks>
/// 模型產生的結果在 AI 快取被清除時一併消失；郵件被清除或帳號被移除時結果一併刪除。
/// </remarks>
public interface ISmartTriageResults
{
    /// <summary>
    /// 每個討論串最新一封有結果的郵件的結果（清單列的重點與提示）；沒有結果的討論串不在字典中。
    /// </summary>
    Task<IReadOnlyDictionary<ThreadId, SmartTriageResult>> FindLatestAsync(IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken);

    /// <summary>討論串中最新一封有結構化卡片的郵件的結果（閱讀區的卡片）；沒有時為 <see langword="null"/>。</summary>
    Task<SmartTriageResult?> FindCardAsync(ThreadId thread, CancellationToken cancellationToken);

    /// <summary>每個帳號今天（當地日曆）的狀態；今天沒有任何用量、略過或失敗的帳號不列出。</summary>
    Task<IReadOnlyList<SmartTriageDay>> GetTodayAsync(CancellationToken cancellationToken);

    /// <summary>有新的結果寫入之後引發，在背景執行緒上；處理常式必須立即返回、不得擲出例外。</summary>
    event EventHandler<SmartTriageResultsChangedEventArgs>? ResultsChanged;
}
