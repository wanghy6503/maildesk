namespace MailDesk.Core.Ai;

/// <summary>AI 的設定改變了。</summary>
/// <param name="settings">改變之後的設定。</param>
public sealed class AiSettingsChangedEventArgs(AiSettings settings) : EventArgs
{
    public AiSettings Settings { get; } = settings;
}

/// <summary>新增或修改模型設定檔的內容。</summary>
/// <param name="Provider">供應者；必須存在。</param>
/// <param name="ModelId">送給供應者的模型識別碼（去掉前後空白之後不得是空的）。</param>
/// <param name="DisplayName">顯示的名稱；空白時使用模型識別碼。</param>
/// <param name="ContextWindow">context 上限，至少 1。</param>
/// <param name="MaxOutputTokens">每次呼叫的輸出上限，至少 1，不超過 context 上限。</param>
/// <param name="Capabilities">宣告的能力。</param>
/// <param name="TokenLimitField">OpenAI 相容端點的輸出上限欄位。</param>
/// <param name="SupportsEffort">可以送出推理強度；OpenAI 相容的供應者一律視為否。</param>
/// <param name="RefusalFallback">開啟拒絕時改用建議的模型；OpenAI 相容的供應者一律視為否。</param>
/// <param name="InputPricePerMillion">輸入的單價（美元，每百萬 token），不得是負數；與輸出的單價要同時有值或同時是空值。</param>
/// <param name="OutputPricePerMillion">輸出的單價。</param>
public sealed record AiModelProfileDraft(
    AiProviderId Provider,
    string ModelId,
    string? DisplayName,
    int ContextWindow,
    int MaxOutputTokens,
    AiModelCapabilities Capabilities,
    AiTokenLimitField TokenLimitField = AiTokenLimitField.MaxTokens,
    bool SupportsEffort = false,
    bool RefusalFallback = false,
    decimal? InputPricePerMillion = null,
    decimal? OutputPricePerMillion = null);

/// <summary>
/// AI 的設定：讀取、修改與變更通知，整個程序一個。設定保存在設定檔的 <see cref="AiSettings.SectionName"/> 區段，
/// 金鑰保存在機密儲存，設定只存參照。所有成員都可以從任何執行緒呼叫。
/// </summary>
/// <remarks>
/// <para>這個服務維持下列規則，呼叫端不需要自己處理：</para>
/// <list type="bullet">
/// <item>基底網址一律正規化後保存，不被接受的網址擲出 <see cref="AiEndpointAddressException"/>，設定不變。</item>
/// <item>
/// 端點的來源改變時，原本的金鑰不再送出（<see cref="AiKeyState.NeedsConfirmation"/>），直到 <see cref="SetApiKey"/> 或
/// <see cref="ConfirmKeyForEndpoint"/>；同意綁定來源與金鑰的參照，任一個改變就失效（<see cref="AiProviderSettings.HasValidConsent"/>）。
/// </item>
/// <item>新的金鑰一律以新的機密參照保存（不覆寫舊的機密），所以換金鑰一定讓同意失效；舊的機密在設定保存之後刪除。</item>
/// <item>模型設定檔任何實際的修改都讓版本加一；內容相同的修改不改變版本。</item>
/// <item>刪除供應者時一併刪除它的模型設定檔、指向它們的預設與動作設定，以及它的金鑰。</item>
/// <item>刪除模型設定檔時，指向它的自訂動作改回未指定模型，版本加一。自訂動作任何實際的修改都讓它的版本加一。</item>
/// </list>
/// <para>
/// 修改的方法在設定保存之後才更新 <see cref="Current"/> 並引發 <see cref="Changed"/>；保存失敗時擲出
/// 設定儲存的例外（例如 <see cref="IOException"/>），設定維持原狀。識別碼不存在時擲出 <see cref="KeyNotFoundException"/>。
/// </para>
/// </remarks>
public interface IAiSettingsService
{
    /// <summary>目前的設定。不可變；修改時換成新的物件。</summary>
    AiSettings Current { get; }

    /// <summary>設定改變之後引發，在呼叫修改方法的執行緒上；介面要自行切換到介面執行緒。</summary>
    event EventHandler<AiSettingsChangedEventArgs>? Changed;

    /// <summary>新增供應者。</summary>
    /// <param name="kind">種類。</param>
    /// <param name="name">顯示的名稱（去掉前後空白之後不得是空的）。</param>
    /// <param name="baseAddress">基底網址；正規化後保存。</param>
    /// <param name="apiKey">金鑰；為 <see langword="null"/> 或空白時沒有金鑰。保存到機密儲存並綁定這個端點的來源。</param>
    /// <returns>新增的供應者。</returns>
    /// <exception cref="AiEndpointAddressException">基底網址不被接受。</exception>
    /// <exception cref="ArgumentException">名稱是空白。</exception>
    AiProviderSettings AddProvider(AiProviderKind kind, string name, string baseAddress, string? apiKey);

    /// <summary>
    /// 修改供應者的名稱、基底網址與「每次送出前確認」。基底網址的來源改變時金鑰需要重新輸入或確認沿用、同意失效。
    /// </summary>
    /// <exception cref="AiEndpointAddressException">基底網址不被接受。</exception>
    /// <exception cref="ArgumentException">名稱是空白。</exception>
    AiProviderSettings UpdateProvider(AiProviderId id, string name, string baseAddress, bool confirmEachSend);

    /// <summary>以新的金鑰取代（或加上）供應者的金鑰，綁定目前端點的來源；同意因此失效。</summary>
    /// <exception cref="ArgumentException"><paramref name="apiKey"/> 是空白。</exception>
    void SetApiKey(AiProviderId id, string apiKey);

    /// <summary>移除供應者的金鑰並從機密儲存刪除。</summary>
    void RemoveApiKey(AiProviderId id);

    /// <summary>使用者明確確認在目前端點的來源沿用原本的金鑰。同意仍然失效（來源改變了），下一次遠端執行會再詢問。</summary>
    /// <exception cref="InvalidOperationException">供應者沒有金鑰。</exception>
    void ConfirmKeyForEndpoint(AiProviderId id);

    /// <summary>記錄使用者對目前端點來源與金鑰的同意（閘道在使用者選擇「允許」之後呼叫）。</summary>
    void GrantConsent(AiProviderId id);

    /// <summary>撤回同意；下一次遠端執行會再詢問。</summary>
    void RevokeConsent(AiProviderId id);

    /// <summary>刪除供應者、它的模型設定檔與指向它們的設定，並刪除它的金鑰。</summary>
    void RemoveProvider(AiProviderId id);

    /// <summary>新增模型設定檔（版本 1）。</summary>
    /// <exception cref="ArgumentException">內容不合法（見 <see cref="AiModelProfileDraft"/>）。</exception>
    AiModelProfile AddModel(AiModelProfileDraft draft);

    /// <summary>修改模型設定檔；內容實際改變時版本加一，相同時不做任何事。</summary>
    /// <exception cref="ArgumentException">內容不合法。</exception>
    AiModelProfile UpdateModel(AiModelProfileId id, AiModelProfileDraft draft);

    /// <summary>刪除模型設定檔，並清除指向它的預設與動作設定。</summary>
    void RemoveModel(AiModelProfileId id);

    /// <summary>設定預設模型；<see langword="null"/> 時 AI 視為尚未設定。</summary>
    void SetDefaultModel(AiModelProfileId? model);

    /// <summary>設定「大量與背景」模型（智慧整理使用）。</summary>
    void SetBulkModel(AiModelProfileId? model);

    /// <summary>設定一種動作的模型（<see langword="null"/> 是使用預設模型）與推理強度。</summary>
    void SetAction(AiAction action, AiModelProfileId? model, AiEffort effort);

    /// <summary>設定預算。</summary>
    /// <exception cref="ArgumentOutOfRangeException">任何上限是負數。</exception>
    void SetBudget(AiBudgetSettings budget);

    /// <summary>設定逐功能的開關。</summary>
    void SetFeatures(AiFeatureSettings features);

    /// <summary>新增自訂動作（版本 1），加在清單的最後。內容以 <see cref="AiCustomActionRules.Build"/> 的規則正規化與檢查。</summary>
    /// <exception cref="ArgumentException">內容不合法（<see cref="AiCustomActionRules.Validate"/>），或指定的模型設定檔不存在。</exception>
    AiCustomAction AddCustomAction(AiCustomActionDraft draft);

    /// <summary>修改自訂動作；內容實際改變時版本加一，相同時不做任何事（也不引發 <see cref="Changed"/>）。</summary>
    /// <exception cref="ArgumentException">內容不合法，或指定的模型設定檔不存在。</exception>
    AiCustomAction UpdateCustomAction(AiCustomActionId id, AiCustomActionDraft draft);

    /// <summary>刪除自訂動作。</summary>
    void RemoveCustomAction(AiCustomActionId id);

    /// <summary>把自訂動作移到清單的第 <paramref name="index"/> 個位置（從 0 開始，超出範圍時限制在清單之內）；位置相同時不做任何事。</summary>
    void MoveCustomAction(AiCustomActionId id, int index);
}

/// <summary>建議的模型的用途。</summary>
public enum AiModelPurpose
{
    /// <summary>品質。</summary>
    Quality,

    /// <summary>大量與低延遲。</summary>
    Bulk,
}

/// <summary>範本建議的模型。</summary>
public sealed record AiSuggestedModel(string ModelId, AiModelPurpose Purpose);

/// <summary>供應者的範本。</summary>
/// <param name="Id">範本的識別（<c>claude</c>、<c>openai-compatible</c>、<c>ollama</c>）；介面以它選擇在地化的說明。</param>
/// <param name="Kind">配接器的種類。</param>
/// <param name="Name">預設的供應者名稱。</param>
/// <param name="BaseAddress">預設的基底網址；空白的範本為 <see langword="null"/>，由使用者填寫。</param>
/// <param name="RequiresApiKey">這個服務需要金鑰。</param>
/// <param name="SuggestedModels">建議的模型。</param>
public sealed record AiProviderTemplate(
    string Id,
    AiProviderKind Kind,
    string Name,
    string? BaseAddress,
    bool RequiresApiKey,
    IReadOnlyList<AiSuggestedModel> SuggestedModels);

/// <summary>資料檔中已知的模型與它的能力。</summary>
/// <param name="Kind">供應者的種類。</param>
/// <param name="ModelId">模型識別碼。</param>
/// <param name="DisplayName">顯示的名稱。</param>
/// <param name="ContextWindow">context 上限。</param>
/// <param name="MaxOutputTokens">模型的輸出上限。</param>
/// <param name="DefaultOutputTokens">新的模型設定檔預設的每次輸出上限（不超過 <paramref name="MaxOutputTokens"/>）。</param>
/// <param name="Capabilities">能力。</param>
/// <param name="SupportsEffort">接受推理強度。</param>
/// <param name="RefusalFallback">支援拒絕時改用建議的模型。</param>
/// <param name="InputPricePerMillion">輸入的單價（美元，每百萬 token）。</param>
/// <param name="OutputPricePerMillion">輸出的單價。</param>
public sealed record AiKnownModel(
    AiProviderKind Kind,
    string ModelId,
    string DisplayName,
    int ContextWindow,
    int MaxOutputTokens,
    int DefaultOutputTokens,
    AiModelCapabilities Capabilities,
    bool SupportsEffort,
    bool RefusalFallback,
    decimal? InputPricePerMillion,
    decimal? OutputPricePerMillion);

/// <summary>
/// 供應者的範本與已知模型的能力表。內容來自隨應用程式發布、可以更新的資料檔，不寫在程式邏輯中。不可變，可以從任何執行緒使用。
/// </summary>
public interface IAiModelCatalog
{
    /// <summary>範本：Claude、OpenAI 相容（空白）、Ollama。</summary>
    IReadOnlyList<AiProviderTemplate> Templates { get; }

    /// <summary>已知的模型。</summary>
    IReadOnlyList<AiKnownModel> KnownModels { get; }

    /// <summary>以種類與模型識別碼（不分大小寫）找已知的模型；找不到時為 <see langword="null"/>。</summary>
    AiKnownModel? FindModel(AiProviderKind kind, string modelId);

    /// <summary>
    /// 新模型設定檔的預設內容：已知的模型使用能力表的值；未知的模型使用保守的預設（使用者可以修改），
    /// 單價未知。模型識別碼可以來自模型清單，也可以是手動填寫的。
    /// </summary>
    AiModelProfileDraft CreateDraft(AiProviderId provider, AiProviderKind kind, string modelId);
}
