namespace MailDesk.Core.Ai;

/// <summary>遠端供應者的同意狀態。</summary>
public enum AiConsentState
{
    /// <summary>本機端點，不需要外傳的同意。</summary>
    NotRequired,

    /// <summary>已同意，而且同意時的來源與金鑰和現在相同。</summary>
    Granted,

    /// <summary>還沒同意，或端點的來源、金鑰改變之後同意失效；執行時會先詢問。</summary>
    Required,

    /// <summary>供應者設了「每次送出前確認」；每次執行都詢問。</summary>
    EachSend,
}

/// <summary>
/// 一次執行會使用的端點，供「檢視將送出的內容」與同意的畫面使用。路徑是顯示用的：
/// OpenAI 相容是 <c>{基底的路徑}/chat/completions</c>，Anthropic 是 <c>{基底的路徑}/v1/messages</c>。
/// </summary>
/// <param name="Provider">供應者。</param>
/// <param name="ProviderName">供應者的名稱。</param>
/// <param name="Kind">配接器的種類。</param>
/// <param name="Origin">端點的來源。</param>
/// <param name="Host">端點的主機。</param>
/// <param name="Path">請求的路徑。</param>
/// <param name="Model">模型設定檔。</param>
/// <param name="ModelVersion">模型設定檔的版本。</param>
/// <param name="ModelId">送出的模型識別碼。</param>
/// <param name="ModelDisplayName">模型設定檔的顯示名稱。</param>
/// <param name="IsLocal">本機端點（回送位址）。</param>
/// <param name="Consent">同意的狀態。</param>
/// <param name="Key">金鑰的狀態。</param>
/// <param name="Effort">會送出的推理強度；模型不接受時為 <see langword="null"/>。</param>
/// <param name="Capabilities">模型設定檔宣告的能力。</param>
/// <param name="ContextWindow">context 上限；輸入的預算以它減去輸出上限與固定指令。</param>
/// <param name="MaxOutputTokens">每次呼叫的輸出上限。</param>
public sealed record AiEndpointDescription(
    AiProviderId Provider,
    string ProviderName,
    AiProviderKind Kind,
    string Origin,
    string Host,
    string Path,
    AiModelProfileId Model,
    int ModelVersion,
    string ModelId,
    string ModelDisplayName,
    bool IsLocal,
    AiConsentState Consent,
    AiKeyState Key,
    AiEffort? Effort,
    AiModelCapabilities Capabilities,
    int ContextWindow,
    int MaxOutputTokens);

/// <summary>開啟單次呼叫的工作階段的選項。</summary>
public sealed record AiSessionOptions
{
    public required AiAction Action { get; init; }

    public AiPriority Priority { get; init; } = AiPriority.Interactive;

    /// <summary>使用者選的模型設定檔；<see langword="null"/> 時使用動作的模型或預設模型。</summary>
    public AiModelProfileId? Model { get; init; }

    /// <summary>送出的內容種類；同意的畫面據此說明。</summary>
    public AiOutboundContent Content { get; init; } = AiOutboundContent.UserText;

    /// <summary>需要的能力（例如代理迴圈需要 <see cref="AiModelCapabilities.ToolUse"/>）；沒有宣告時開啟失敗。</summary>
    public AiModelCapabilities RequiredCapabilities { get; init; }
}

/// <summary>
/// 單次呼叫的工作階段：代理迴圈的一個問題（或一次自然語言轉換）。開啟時凍結模型設定檔與端點，並在需要時詢問一次同意
/// （「每次送出前確認」也只在開啟時詢問一次）；之後每一次 <see cref="CallAsync"/> 都經過閘道的佇列、預算、逾時、重試與用量紀錄。
/// 不需要釋放；同時只應有一個呼叫在進行。
/// </summary>
public interface IAiCallSession
{
    /// <summary>使用的端點與模型。</summary>
    AiEndpointDescription Endpoint { get; }

    /// <summary>到目前為止所有呼叫的用量與費用（含重試的呼叫）；未知的部分是 <see langword="null"/>。</summary>
    AiUsageTotals Usage { get; }

    /// <summary>
    /// 送出一個請求並以事件串流回傳結果，事件的語意與 <see cref="IAiProviderAdapter.StreamAsync"/> 相同：
    /// 正常結束時最後是 <see cref="AiResponseCompleted"/>（拒絕與內容過濾也是以它的結束原因表達，由呼叫端處理）；
    /// 已有輸出之後串流在結束事件之前結束時，不會補上結束事件，呼叫端要把結果視為未完整。
    /// </summary>
    /// <remarks>
    /// 閘道在還沒有任何輸出、伺服器明確表示可以重試時自動重試；重試之前那次呼叫的用量事件不會出現在串流中（用量仍然記錄）。
    /// </remarks>
    /// <exception cref="AiGatewayException">
    /// 失敗：設定、金鑰、同意（在執行中被撤回）、預算、能力（請求帶工具而模型沒有宣告工具呼叫），以及送出之後的錯誤與逾時。
    /// 送出之後的錯誤在已產生的事件之後擲出；<see cref="AiGatewayException.HadOutput"/> 說明之前是否已有輸出。
    /// </exception>
    /// <exception cref="OperationCanceledException">取消；已收到的用量照記。</exception>
    IAsyncEnumerable<AiStreamEvent> CallAsync(AiModelRequest request, CancellationToken cancellationToken);
}

/// <summary>結果快取的查詢：與任務定義中屬於快取鍵的部分相同。</summary>
/// <param name="Action">動作。</param>
/// <param name="PromptVersion">提示詞的版本。</param>
/// <param name="OutputOptions">輸出選項的固定文字。</param>
/// <param name="Source">來源；只有郵件與選取文字的來源可能命中。</param>
/// <param name="Model">模型設定檔；<see langword="null"/> 時使用動作目前的模型。</param>
public sealed record AiResultLookup(AiAction Action, string PromptVersion, string OutputOptions, AiTaskSource Source, AiModelProfileId? Model = null);

/// <summary>快取中的結果。</summary>
/// <param name="Text">結果的文字（通過驗證的最後輸出）。</param>
/// <param name="CreatedAt">產生的時間。</param>
/// <param name="Model">模型設定檔。</param>
/// <param name="ModelVersion">模型設定檔的版本。</param>
/// <param name="ModelDisplayName">當時的顯示名稱。</param>
/// <param name="ResponseModel">實際回答的模型。</param>
/// <param name="Usage">當時的用量與費用。</param>
public sealed record AiCachedResult(
    string Text,
    DateTimeOffset CreatedAt,
    AiModelProfileId Model,
    int ModelVersion,
    string ModelDisplayName,
    string? ResponseModel,
    AiUsageTotals Usage);

/// <summary>連線測試的結果。</summary>
/// <param name="Succeeded">收到正常結束的回應（不論內容）。</param>
/// <param name="Latency">送出到回應結束的時間；沒有送出時為 <see langword="null"/>。</param>
/// <param name="ResponseModel">回應的模型。</param>
/// <param name="UsageReported">回應中有用量。</param>
/// <param name="Finish">結束原因。</param>
/// <param name="Failure">失敗的原因。</param>
public sealed record AiConnectionTestResult(
    bool Succeeded,
    TimeSpan? Latency,
    string? ResponseModel,
    bool UsageReported,
    AiFinishReason? Finish,
    AiFailure? Failure);

/// <summary>一段期間（今天或本月，當地日曆）的用量，與預算使用相同的計算。</summary>
/// <param name="Start">期間的開始。</param>
/// <param name="Calls">模型呼叫數。</param>
/// <param name="Tokens">計入預算的 token：回報的用量，沒有回報時是保守的估計。</param>
/// <param name="CostUsd">單價已知的呼叫計入預算的費用。</param>
/// <param name="CallsWithUnknownCost">費用未知（單價或用量未知）的呼叫數；大於零時介面要說明費用不完整。</param>
public sealed record AiUsagePeriod(DateTimeOffset Start, int Calls, long Tokens, decimal CostUsd, int CallsWithUnknownCost);

/// <summary>目前的用量與預算。</summary>
public sealed record AiUsageOverview(AiUsagePeriod Today, AiUsagePeriod ThisMonth, AiBudgetSettings Budget);

/// <summary>
/// AI 閘道：所有對模型的請求都經過它（配接器只由閘道呼叫）。它負責檢查設定與能力、金鑰綁定的端點來源、外傳的同意、
/// 預算、佇列與並行上限、分段逾時、有限的重試、用量紀錄、任務的狀態與結果快取。所有成員都可以從任何執行緒呼叫。
/// </summary>
/// <remarks>
/// <para>內容處理類的動作（摘要、翻譯、擷取、建議回覆、提問、撰寫助手、自訂動作、智慧整理）以 <see cref="StartTaskAsync"/> 執行；
/// 代理迴圈以 <see cref="OpenSessionAsync"/> 逐次呼叫；自然語言搜尋是有驗證函式的任務。</para>
/// <para>失敗一律帶原因（<see cref="AiFailure"/>）回到呼叫端，不靜默吞掉；部分結果是「未完整」，不當成成功。</para>
/// </remarks>
public interface IAiGateway
{
    /// <summary>
    /// 建立並開始一個任務。快取命中時傳回的任務已經完成（<see cref="AiTaskSnapshot.Cached"/> 有值）；
    /// 否則任務排隊，依序檢查設定、能力、金鑰、同意（需要時詢問）與預算，再執行各段落與彙整。
    /// 設定、同意與預算的問題不擲出例外，而是讓任務以對應的原因失敗。
    /// </summary>
    /// <param name="definition">任務的定義。</param>
    /// <param name="cancellationToken">只取消建立（寫入任務列之前）；建立之後以 <see cref="IAiTask.Cancel"/> 取消。</param>
    /// <exception cref="ArgumentException">定義不合法：沒有段落、段落識別重複或空白、提示詞版本空白。</exception>
    Task<IAiTask> StartTaskAsync(AiTaskDefinition definition, CancellationToken cancellationToken);

    /// <summary>
    /// 開啟單次呼叫的工作階段：凍結模型設定檔、檢查設定、能力與金鑰，遠端供應者需要時詢問同意。
    /// </summary>
    /// <exception cref="AiGatewayException">尚未設定、能力不足、金鑰無法使用，或使用者沒有同意。</exception>
    Task<IAiCallSession> OpenSessionAsync(AiSessionOptions options, CancellationToken cancellationToken);

    /// <summary>
    /// 動作會使用的端點與模型；AI 尚未設定、模型設定檔或供應者不存在、或保存的網址不被接受時為 <see langword="null"/>。
    /// </summary>
    AiEndpointDescription? DescribeEndpoint(AiAction action, AiModelProfileId? model = null);

    /// <summary>
    /// 查詢結果快取，不執行任何 AI（閱讀區的精簡卡片、清單列的重點）。結果與查詢依序對應，沒有命中的位置是 <see langword="null"/>。
    /// </summary>
    Task<IReadOnlyList<AiCachedResult?>> FindCachedResultsAsync(IReadOnlyList<AiResultLookup> lookups, CancellationToken cancellationToken);

    /// <summary>清除全部的結果快取；不影響設定、任務紀錄與用量。傳回刪除的結果數。</summary>
    Task<int> ClearCacheAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 列出供應者的模型（不送出任何郵件內容，不需要同意）。端點不支援時傳回 <see cref="AiModelListResult.NotSupported"/>，
    /// 使用者手動填寫模型識別碼。
    /// </summary>
    /// <exception cref="AiGatewayException">供應者不存在、金鑰無法使用、逾時或端點的錯誤。</exception>
    Task<AiModelListResult> ListModelsAsync(AiProviderId provider, CancellationToken cancellationToken);

    /// <summary>
    /// 連線測試：送出固定的文字 <c>Reply with the single word OK.</c>（沒有任何郵件內容，不需要同意），
    /// 回報是否成功、延遲、回應的模型與是否回報用量。不重試；用量照記並計入預算。失敗不擲出例外，而是放在結果中。
    /// </summary>
    Task<AiConnectionTestResult> TestConnectionAsync(AiModelProfileId model, CancellationToken cancellationToken);

    /// <summary>今天與本月的用量（設定畫面的「目前用量」）。</summary>
    Task<AiUsageOverview> GetUsageAsync(CancellationToken cancellationToken);
}

/// <summary>閘道的失敗。訊息只含原因的代碼，不含提示詞、郵件內容、回應或金鑰。</summary>
public sealed class AiGatewayException : Exception
{
    public AiGatewayException(AiFailure failure, bool hadOutput = false)
        : base($"The AI request failed ({failure?.Reason}).")
    {
        ArgumentNullException.ThrowIfNull(failure);
        Failure = failure;
        HadOutput = hadOutput;
    }

    /// <summary>失敗的原因與細節。</summary>
    public AiFailure Failure { get; }

    /// <summary>失敗之前已經產生了輸出（文字或工具呼叫）；結果應視為未完整。</summary>
    public bool HadOutput { get; }
}
