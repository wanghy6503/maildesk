namespace MailDesk.Core.Ai;

// 模型用戶端的契約：閘道以它呼叫各家供應者，配接器各自實作。
// 這裡刻意不使用任何供應者或通用 AI 函式庫的型別：拒絕、沒有結束訊號、用量不明、
// 需要原樣送回的供應者內容，都要是型別的一部分，而不是各呼叫端自行解讀的額外屬性。

/// <summary>供應者的種類；決定由哪一個配接器處理。Ollama 與其他本機伺服器使用 OpenAI 相容。</summary>
public enum AiProviderKind
{
    Anthropic,
    OpenAiCompatible,
}

/// <summary>模型的能力；模型設定檔逐項宣告，配接器只使用宣告的能力。</summary>
[Flags]
public enum AiModelCapabilities
{
    None = 0,

    /// <summary>支援串流回應；沒有宣告時配接器送出一般請求，完成後一次產生全部事件。</summary>
    Streaming = 1,

    /// <summary>支援以 JSON schema 約束輸出；沒有宣告時由呼叫端把 schema 寫進指令並自行驗證。</summary>
    StructuredOutput = 2,

    /// <summary>支援工具呼叫。</summary>
    ToolUse = 4,

    /// <summary>回應中回報 token 用量；沒有宣告時不要求用量，用量是未知。</summary>
    UsageReporting = 8,
}

/// <summary>推理強度；只有接受它的供應者會送出。</summary>
public enum AiEffort
{
    Low,
    Medium,
    High,
    ExtraHigh,
    Max,
}

/// <summary>OpenAI 相容端點以哪一個欄位表示輸出上限；不同的伺服器接受的欄位不同。</summary>
public enum AiTokenLimitField
{
    MaxTokens,
    MaxCompletionTokens,

    /// <summary>不送出輸出上限，由伺服器決定。</summary>
    None,
}

/// <summary>
/// API 金鑰。只在送出請求前從機密儲存讀出，生命週期限於一次呼叫；
/// <see cref="ToString"/> 永遠不輸出內容，所以被誤寫進日誌或例外訊息也不會洩漏。
/// </summary>
public sealed class AiApiKey
{
    public AiApiKey(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    /// <summary>金鑰的內容；只有配接器在組成驗證標頭時讀取。</summary>
    public string Value { get; }

    public override string ToString() => "***";
}

/// <summary>連線到一個供應者需要的資訊。</summary>
/// <param name="Kind">配接器的種類。</param>
/// <param name="BaseAddress">正規化後的基底網址；OpenAI 相容的路徑在它之後加上 <c>/chat/completions</c> 與 <c>/models</c>。</param>
/// <param name="ApiKey">金鑰；本機端點可以沒有。</param>
public sealed record AiConnection(AiProviderKind Kind, Uri BaseAddress, AiApiKey? ApiKey);

/// <summary>一次呼叫使用的模型與它可以送出的參數；由閘道從凍結的模型設定檔建立。</summary>
/// <param name="ModelId">送給供應者的模型識別碼。</param>
/// <param name="Capabilities">宣告的能力。</param>
/// <param name="MaxOutputTokens">輸出上限。</param>
/// <param name="Effort">推理強度；為 <see langword="null"/> 時不送出。OpenAI 相容一律不送。</param>
/// <param name="TokenLimitField">OpenAI 相容端點的輸出上限欄位；Anthropic 不使用。</param>
/// <param name="RefusalFallback">Anthropic 在模型拒絕時改由它建議的模型回答；實際回答的模型記錄在結束事件中。</param>
public sealed record AiModelSettings(
    string ModelId,
    AiModelCapabilities Capabilities,
    int MaxOutputTokens,
    AiEffort? Effort = null,
    AiTokenLimitField TokenLimitField = AiTokenLimitField.MaxTokens,
    bool RefusalFallback = false);

/// <summary>對話中的角色；固定指令另外放在 <see cref="AiModelRequest.Instructions"/>。</summary>
public enum AiRole
{
    User,
    Assistant,
}

/// <summary>訊息的內容片段。</summary>
public abstract record AiContent;

/// <summary>文字。郵件等不可信資料已由呼叫端放進圍欄，配接器原樣送出。</summary>
public sealed record AiTextContent(string Text) : AiContent;

/// <summary>助手訊息中的工具呼叫。</summary>
/// <param name="CallId">供應者給的呼叫識別碼；工具結果以它對應。</param>
/// <param name="ToolName">工具名稱。</param>
/// <param name="ArgumentsJson">參數的 JSON 物件文字；呼叫端必須自行驗證，不信任它符合 schema。</param>
public sealed record AiToolCallContent(string CallId, string ToolName, string ArgumentsJson) : AiContent;

/// <summary>使用者訊息中的工具結果。</summary>
public sealed record AiToolResultContent(string CallId, string Text, bool IsError) : AiContent;

/// <summary>
/// 配接器要求在之後的請求中原樣送回的供應者內容，例如 Anthropic 的思考區塊與完整的助手內容。
/// 只有產生它的同一種配接器會讀取；其他配接器忽略它。呼叫端不得修改或解讀。
/// </summary>
public sealed record AiOpaqueContent(AiProviderKind Provider, string Json) : AiContent;

/// <summary>一則訊息。</summary>
public sealed record AiMessage(AiRole Role, IReadOnlyList<AiContent> Content)
{
    public static AiMessage User(string text) => new(AiRole.User, [new AiTextContent(text)]);
}

/// <summary>提供給模型的工具。</summary>
/// <param name="Name">名稱（英文字母、數字與底線）。</param>
/// <param name="Description">說明。</param>
/// <param name="InputSchemaJson">參數的 JSON schema（物件）。</param>
public sealed record AiToolDefinition(string Name, string Description, string InputSchemaJson);

/// <summary>要求的輸出格式。</summary>
public abstract record AiOutputFormat
{
    /// <summary>自由文字。</summary>
    public static AiOutputFormat Text { get; } = new TextFormat();

    /// <summary>符合 schema 的 JSON；只在模型宣告 <see cref="AiModelCapabilities.StructuredOutput"/> 時以供應者的機制送出。</summary>
    public static AiOutputFormat Json(string name, string schemaJson) => new JsonSchemaFormat(name, schemaJson);

    public sealed record TextFormat : AiOutputFormat;

    public sealed record JsonSchemaFormat(string Name, string SchemaJson) : AiOutputFormat;
}

/// <summary>一次模型呼叫的請求。</summary>
public sealed record AiModelRequest
{
    /// <summary>應用程式的固定指令（系統層）；不含任何郵件內容。</summary>
    public required string Instructions { get; init; }

    /// <summary>對話，至少一則；最後一則是使用者訊息。</summary>
    public required IReadOnlyList<AiMessage> Messages { get; init; }

    /// <summary>可用的工具；內容處理類的動作一律是空的。</summary>
    public IReadOnlyList<AiToolDefinition> Tools { get; init; } = [];

    public AiOutputFormat Output { get; init; } = AiOutputFormat.Text;
}

/// <summary>串流的事件。</summary>
public abstract record AiStreamEvent;

/// <summary>輸出的文字增量；UTF-8 的多位元組字元不會被切在兩個增量之間。</summary>
public sealed record AiTextDelta(string Text) : AiStreamEvent;

/// <summary>一個完整的工具呼叫（參數已收齊）。</summary>
public sealed record AiToolCallRequested(string CallId, string ToolName, string ArgumentsJson) : AiStreamEvent;

/// <summary>用量；同一次呼叫可能回報多次，後面的值取代前面的。欄位不明時是 <see langword="null"/>，不是零。</summary>
public sealed record AiUsageReported(AiUsage Usage) : AiStreamEvent;

/// <summary>
/// 回應正常結束。串流在這個事件之前結束（連線中斷、伺服器沒有送出結束訊號）時，
/// 配接器不得自行補上它：呼叫端以「沒有收到結束事件」判斷結果未完整。
/// </summary>
/// <param name="Reason">結束原因。</param>
/// <param name="AssistantMessage">要放回對話歷史的助手訊息（含工具呼叫與供應者的不透明內容）。</param>
/// <param name="ResponseModel">實際回答的模型；供應者沒有回報時是 <see langword="null"/>。</param>
/// <param name="RefusalCategory">拒絕的類別；只有 <see cref="AiFinishReason.Refusal"/> 時可能有值。</param>
public sealed record AiResponseCompleted(
    AiFinishReason Reason,
    AiMessage AssistantMessage,
    string? ResponseModel = null,
    string? RefusalCategory = null) : AiStreamEvent;

/// <summary>結束原因。</summary>
public enum AiFinishReason
{
    /// <summary>模型完成了回答。</summary>
    EndTurn,

    /// <summary>模型要求呼叫工具。</summary>
    ToolUse,

    /// <summary>輸出達到上限而被截斷。</summary>
    MaxTokens,

    /// <summary>模型拒絕回答。</summary>
    Refusal,

    /// <summary>供應者的內容過濾中止了回答。</summary>
    ContentFilter,

    /// <summary>其他或無法辨識的原因；呼叫端視為未完整。</summary>
    Other,
}

/// <summary>token 用量；欄位不明時是 <see langword="null"/>。</summary>
/// <param name="InputTokens">全部的輸入 token，**包含**快取讀取與寫入的部分；費用以它計算（不另外折扣快取，估計偏保守）。</param>
/// <param name="OutputTokens">輸出 token。</param>
/// <param name="CacheReadInputTokens">其中由快取讀取的部分，只供顯示；供應者沒有分開回報時是 <see langword="null"/>。</param>
/// <param name="CacheWriteInputTokens">其中寫入快取的部分，只供顯示。</param>
public sealed record AiUsage(long? InputTokens, long? OutputTokens, long? CacheReadInputTokens = null, long? CacheWriteInputTokens = null);

/// <summary>模型清單中的一個模型。</summary>
public sealed record AiModelInfo(string Id, string? DisplayName);

/// <summary>列出模型的結果；端點不支援列出時 <see cref="Supported"/> 為否，使用者手動填寫模型識別碼。</summary>
public sealed record AiModelListResult(bool Supported, IReadOnlyList<AiModelInfo> Models)
{
    public static AiModelListResult NotSupported { get; } = new(false, []);
}

/// <summary>失敗的種類。</summary>
public enum AiFailureKind
{
    Authentication,
    PermissionDenied,

    /// <summary>端點拒絕請求（參數或格式）。</summary>
    InvalidRequest,
    ModelNotFound,

    /// <summary>輸入超過模型的上限。</summary>
    ContextTooLong,
    RateLimited,
    Overloaded,
    ServerError,

    /// <summary>連線失敗、中斷或 TLS 錯誤。</summary>
    Network,

    /// <summary>端點回應轉址；配接器不跟隨。</summary>
    Redirected,

    /// <summary>回應不是預期的格式（JSON 或 SSE 無法解析、缺少必要欄位）。</summary>
    InvalidResponse,
}

/// <summary>
/// 模型呼叫失敗。訊息與屬性不含金鑰、提示詞或回應的內容；
/// <see cref="ServerErrorType"/> 只帶伺服器的錯誤類型代碼（例如 <c>invalid_request_error</c>）。
/// </summary>
public sealed class AiModelException : Exception
{
    public AiModelException(AiFailureKind kind, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
    }

    public AiFailureKind Kind { get; }

    /// <summary>HTTP 狀態碼；不是 HTTP 錯誤時是 <see langword="null"/>。</summary>
    public int? StatusCode { get; init; }

    /// <summary>伺服器指示可以重試的等待時間。</summary>
    public TimeSpan? RetryAfter { get; init; }

    /// <summary>伺服器的錯誤類型代碼。</summary>
    public string? ServerErrorType { get; init; }

    /// <summary>轉址的目標來源（scheme、主機與連接埠，不含路徑）；只有 <see cref="AiFailureKind.Redirected"/> 時有值。</summary>
    public string? RedirectOrigin { get; init; }
}

/// <summary>
/// 一種供應者的配接器。無狀態、可以同時被多個呼叫使用；只由 AI 閘道呼叫。
/// 不跟隨轉址、不自行重試，只送出 <see cref="AiModelSettings"/> 宣告可以送的參數。
/// </summary>
public interface IAiProviderAdapter
{
    AiProviderKind Kind { get; }

    /// <summary>
    /// 送出請求並以事件串流回傳結果。HTTP 層的失敗在第一個事件之前以 <see cref="AiModelException"/> 擲出；
    /// 串流中途的錯誤同樣擲出（之前的事件已經產生）。取消以 <see cref="OperationCanceledException"/> 結束。
    /// </summary>
    IAsyncEnumerable<AiStreamEvent> StreamAsync(AiConnection connection, AiModelSettings model, AiModelRequest request, CancellationToken cancellationToken);

    /// <summary>列出模型；端點不支援時傳回 <see cref="AiModelListResult.NotSupported"/>，其他失敗擲出 <see cref="AiModelException"/>。</summary>
    Task<AiModelListResult> ListModelsAsync(AiConnection connection, CancellationToken cancellationToken);
}
