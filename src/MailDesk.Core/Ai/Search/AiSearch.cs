using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Search;

namespace MailDesk.Core.Ai.Search;

/// <summary>
/// 建構完成、可以預覽與執行的自然語言搜尋轉換。預覽與執行使用同一個物件：<see cref="Preview"/> 的段落就是 <see cref="Definition"/> 的段落，
/// <see cref="IAiSearchConverter.ConvertAsync"/> 把 <see cref="Definition"/> 原樣交給閘道。
/// </summary>
/// <remarks>
/// 送給模型的只有：使用者的描述、今天的日期與時區的時差、介面語言，以及查詢語言的欄位說明（固定指令）。
/// 不送出任何資料夾或標籤的名稱、聯絡人或郵件內容。
/// </remarks>
public sealed record AiSearchRequest
{
    /// <summary>使用者的描述（去掉前後的空白）。</summary>
    public required string Description { get; init; }

    /// <summary>建構時的今天：當地時區的日期。模型以它換算「上個月」「最近一週」等相對的時間。</summary>
    public required DateOnly Today { get; init; }

    /// <summary>建構時當地時區與 UTC 的時差。</summary>
    public required TimeSpan UtcOffset { get; init; }

    /// <summary>說明的語言（介面語言）。</summary>
    public required AiOutputLanguage Language { get; init; }

    /// <summary>交給閘道的任務定義：一個段落，帶有查詢的驗證（解析器不接受時閘道附上錯誤再試一次）。</summary>
    public required AiTaskDefinition Definition { get; init; }

    /// <summary>送出前的檢視：端點、模型、估計的大小與完整的文字。</summary>
    public required AiRequestPreview Preview { get; init; }
}

/// <summary>轉換的結果種類。</summary>
public enum AiSearchOutcome
{
    /// <summary>得到查詢解析器接受、沒有任何錯誤或修正的查詢與說明。</summary>
    Converted,

    /// <summary>
    /// 無法轉換：模型的輸出不是合格的結構，或查詢在附上錯誤重試一次之後仍然無效；輸出被截斷或沒有正常結束也是無法轉換。
    /// </summary>
    NotConvertible,

    /// <summary>失敗：設定、金鑰、同意、預算、網路、端點等原因（<see cref="AiSearchResult.Failures"/>）。</summary>
    Failed,

    /// <summary>使用者取消了轉換。</summary>
    Cancelled,
}

/// <summary>一次轉換的結果。</summary>
public sealed record AiSearchResult
{
    public required AiSearchOutcome Outcome { get; init; }

    /// <summary>
    /// 轉換的查詢（語法樹）；只有 <see cref="AiSearchOutcome.Converted"/> 有值。它是解析模型的查詢文字得到的語法樹，
    /// 以 <see cref="SearchNode.ToQueryText"/> 寫回的正規文字再解析會得到同一棵樹。
    /// </summary>
    public SearchNode? Query { get; init; }

    /// <summary>模型對查詢的說明（介面語言；不可信的文字，只以純文字呈現）；只有 <see cref="AiSearchOutcome.Converted"/> 有值。</summary>
    public string Explanation { get; init; } = string.Empty;

    /// <summary>失敗的原因；<see cref="AiSearchOutcome.Failed"/> 時至少一項。</summary>
    public IReadOnlyList<AiFailure> Failures { get; init; } = [];
}

/// <summary>
/// 自然語言搜尋：把使用者的描述轉成查詢語言的文字與說明。先以 <see cref="Prepare"/> 建構可以預覽的請求，
/// 再以 <see cref="ConvertAsync"/> 執行。轉換的結果只是查詢，不執行任何搜尋，也不造成任何副作用。所有成員都可以從任何執行緒呼叫。
/// </summary>
public interface IAiSearchConverter
{
    /// <summary>
    /// 建構轉換的請求：今天的日期取自注入的時間來源，模型是動作的模型或 <paramref name="model"/>。不讀取任何郵件資料。
    /// </summary>
    /// <param name="description">使用者的描述。</param>
    /// <param name="language">說明的語言（介面語言）。</param>
    /// <param name="model">使用者選的模型設定檔；<see langword="null"/> 時使用動作的模型或預設模型。</param>
    /// <exception cref="ArgumentException">描述是空白。</exception>
    /// <exception cref="AiGatewayException">AI 尚未設定（<see cref="AiFailureReason.NotConfigured"/>）。</exception>
    AiSearchRequest Prepare(string description, AiOutputLanguage language, AiModelProfileId? model = null);

    /// <summary>
    /// 把請求交給閘道並等待結束。設定、同意與預算等問題不擲出例外，而是以 <see cref="AiSearchOutcome.Failed"/> 與原因傳回；
    /// 取消 <paramref name="cancellationToken"/> 會取消任務並傳回 <see cref="AiSearchOutcome.Cancelled"/>（不擲出例外）。
    /// </summary>
    Task<AiSearchResult> ConvertAsync(AiSearchRequest request, CancellationToken cancellationToken);
}
