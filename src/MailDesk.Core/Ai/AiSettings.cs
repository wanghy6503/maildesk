using System.Text.Json;
using System.Text.Json.Serialization;
using MailDesk.Core.Accounts;

namespace MailDesk.Core.Ai;

/// <summary>
/// 供應者的識別碼：建立時隨機產生，永遠不重複使用，所以刪除後再新增的供應者不會沿用舊的同意或快取的結果。
/// </summary>
[JsonConverter(typeof(AiProviderIdJsonConverter))]
public readonly record struct AiProviderId
{
    /// <exception cref="ArgumentException"><paramref name="value"/> 是空白。</exception>
    public AiProviderId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    /// <summary>新的隨機識別碼。</summary>
    public static AiProviderId New() => new(Guid.NewGuid().ToString("N"));

    public override string ToString() => Value ?? string.Empty;
}

/// <summary>
/// 模型設定檔的識別碼：建立時隨機產生，永遠不重複使用；它與 <see cref="AiModelProfile.Version"/> 一起是任務凍結的內容與快取鍵的一部分。
/// </summary>
[JsonConverter(typeof(AiModelProfileIdJsonConverter))]
public readonly record struct AiModelProfileId
{
    /// <exception cref="ArgumentException"><paramref name="value"/> 是空白。</exception>
    public AiModelProfileId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    /// <summary>新的隨機識別碼。</summary>
    public static AiModelProfileId New() => new(Guid.NewGuid().ToString("N"));

    public override string ToString() => Value ?? string.Empty;
}

/// <summary>使用者對一個遠端供應者的資料政策同意：允許把內容送到這個來源、使用這把金鑰。</summary>
/// <param name="Origin">同意時端點的來源（<see cref="AiEndpointAddress.Origin"/>）。</param>
/// <param name="ApiKey">同意時金鑰的機密參照；沒有金鑰時為 <see langword="null"/>。</param>
/// <param name="GrantedAt">同意的時間。</param>
public sealed record AiConsentRecord(
    string Origin,
    [property: JsonConverter(typeof(NullableSecretIdJsonConverter))] SecretId? ApiKey,
    DateTimeOffset GrantedAt);

/// <summary>
/// 一個供應者：端點、金鑰的參照與資料政策的同意。金鑰本身在機密儲存，這裡只有參照。
/// 不可變；由 <see cref="IAiSettingsService"/> 建立與修改，它維持金鑰與同意綁定端點來源的規則。
/// </summary>
public sealed record AiProviderSettings
{
    public required AiProviderId Id { get; init; }

    [JsonConverter(typeof(JsonStringEnumConverter<AiProviderKind>))]
    public required AiProviderKind Kind { get; init; }

    /// <summary>顯示的名稱。</summary>
    public required string Name { get; init; }

    /// <summary>正規化的基底網址（<see cref="AiEndpointAddress.Normalized"/>）。</summary>
    public required string BaseAddress { get; init; }

    /// <summary>金鑰的機密參照；本機端點可以沒有。</summary>
    [JsonConverter(typeof(NullableSecretIdJsonConverter))]
    public SecretId? ApiKey { get; init; }

    /// <summary>
    /// 金鑰保存（或使用者確認沿用）時端點的來源。與目前的來源不同時金鑰不再送出，直到使用者重新輸入或確認沿用；
    /// 金鑰只送到它被保存時的那個來源。
    /// </summary>
    public string? KeyOrigin { get; init; }

    /// <summary>資料政策的同意；本機端點不需要。</summary>
    public AiConsentRecord? Consent { get; init; }

    /// <summary>每次送出前都詢問同意（預設關閉）。</summary>
    public bool ConfirmEachSend { get; init; }

    /// <summary>剖析後的端點；保存的網址已經不被接受（例如被外部修改）時為 <see langword="null"/>，這個供應者無法使用。</summary>
    [JsonIgnore]
    public AiEndpointAddress? Endpoint => AiEndpointAddress.TryParse(BaseAddress, out AiEndpointAddress? address, out _) ? address : null;

    /// <summary>端點是回送位址（本機）。</summary>
    [JsonIgnore]
    public bool IsLocal => Endpoint?.IsLoopback == true;

    /// <summary>金鑰的狀態。</summary>
    [JsonIgnore]
    public AiKeyState KeyState =>
        ApiKey is null ? AiKeyState.None
        : Endpoint is { } endpoint && string.Equals(KeyOrigin, endpoint.Origin, StringComparison.Ordinal) ? AiKeyState.Bound
        : AiKeyState.NeedsConfirmation;

    /// <summary>
    /// 保存的同意仍然有效：同意時的來源與金鑰都和現在相同。端點的來源或金鑰改變之後同意自動失效。
    /// 本機端點不需要同意，這個屬性對它沒有意義。
    /// </summary>
    [JsonIgnore]
    public bool HasValidConsent =>
        Consent is { } consent && Endpoint is { } endpoint
        && string.Equals(consent.Origin, endpoint.Origin, StringComparison.Ordinal)
        && consent.ApiKey == ApiKey;
}

/// <summary>供應者的金鑰狀態。</summary>
public enum AiKeyState
{
    /// <summary>沒有金鑰；請求不帶驗證。</summary>
    None,

    /// <summary>金鑰綁定目前的端點來源，可以送出。</summary>
    Bound,

    /// <summary>端點的來源在保存金鑰之後改變了：金鑰不再送出，使用者必須重新輸入或確認沿用。</summary>
    NeedsConfirmation,
}

/// <summary>
/// 模型設定檔：一個供應者上的一個模型與它可以送出的參數。任何修改都讓 <see cref="Version"/> 加一；
/// 版本是任務凍結的內容與結果快取的鍵的一部分，所以修改之後舊的快取不會被使用。
/// </summary>
public sealed record AiModelProfile
{
    public required AiModelProfileId Id { get; init; }

    public required AiProviderId Provider { get; init; }

    /// <summary>送給供應者的模型識別碼。</summary>
    public required string ModelId { get; init; }

    /// <summary>顯示的名稱。</summary>
    public required string DisplayName { get; init; }

    /// <summary>context 上限（token）。</summary>
    public required int ContextWindow { get; init; }

    /// <summary>每次呼叫的輸出上限（token）；送出前的預算估計也使用它。</summary>
    public required int MaxOutputTokens { get; init; }

    /// <summary>宣告的能力；配接器只使用宣告的能力。</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<AiModelCapabilities>))]
    public AiModelCapabilities Capabilities { get; init; }

    /// <summary>OpenAI 相容端點的輸出上限欄位；Anthropic 不使用。</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<AiTokenLimitField>))]
    public AiTokenLimitField TokenLimitField { get; init; } = AiTokenLimitField.MaxTokens;

    /// <summary>可以送出推理強度（只有 Anthropic 的模型）。</summary>
    public bool SupportsEffort { get; init; }

    /// <summary>開啟 Anthropic 的「拒絕時改用建議的模型」（只有支援的模型）。</summary>
    public bool RefusalFallback { get; init; }

    /// <summary>輸入的單價（美元，每百萬 token）；未知時為 <see langword="null"/>，這個模型的費用只能是未知，預算只計 token。</summary>
    public decimal? InputPricePerMillion { get; init; }

    /// <summary>輸出的單價（美元，每百萬 token）；未知時為 <see langword="null"/>。</summary>
    public decimal? OutputPricePerMillion { get; init; }

    /// <summary>版本，從 1 開始；任何修改都加一。</summary>
    public int Version { get; init; } = 1;

    /// <summary>輸入與輸出的單價都已知。</summary>
    [JsonIgnore]
    public bool HasPrice => InputPricePerMillion is not null && OutputPricePerMillion is not null;
}

/// <summary>一種動作的模型與推理強度。</summary>
/// <param name="Action">動作。</param>
/// <param name="Model">指定的模型設定檔；<see langword="null"/> 時使用預設模型。</param>
/// <param name="Effort">推理強度；只有模型設定檔宣告 <see cref="AiModelProfile.SupportsEffort"/> 時送出。</param>
public sealed record AiActionSettings(AiAction Action, AiModelProfileId? Model, [property: JsonConverter(typeof(JsonStringEnumConverter<AiEffort>))] AiEffort Effort);

/// <summary>
/// 預算：每日與每月的費用上限（美元）與 token 上限，都是選填，適用全部 AI 的用量。
/// 「每日」與「每月」以這台電腦的當地日曆計算。
/// </summary>
public sealed record AiBudgetSettings
{
    /// <summary>沒有任何上限。</summary>
    public static AiBudgetSettings None { get; } = new();

    public decimal? DailyCostLimit { get; init; }

    public decimal? MonthlyCostLimit { get; init; }

    public long? DailyTokenLimit { get; init; }

    public long? MonthlyTokenLimit { get; init; }

    /// <summary>沒有設定任何上限。</summary>
    [JsonIgnore]
    public bool IsUnlimited => DailyCostLimit is null && MonthlyCostLimit is null && DailyTokenLimit is null && MonthlyTokenLimit is null;
}

/// <summary>逐功能的開關。</summary>
public sealed record AiFeatureSettings
{
    public static AiFeatureSettings Default { get; } = new();

    /// <summary>閱讀區頂端的精簡卡片（只顯示已快取的摘要，不自動執行任何 AI）；預設開啟。</summary>
    public bool ReadingCard { get; init; } = true;

    /// <summary>郵件的語言與介面語言不同時提示翻譯；預設開啟。</summary>
    public bool TranslationPrompt { get; init; } = true;

    /// <summary>選擇「不再提示」的語言（語言代碼，例如 <c>en</c>、<c>ja</c>）。</summary>
    public IReadOnlyList<string> SuppressedTranslationLanguages { get; init; } = [];
}

/// <summary>
/// 設定檔的 <see cref="SectionName"/> 區段：供應者、模型設定檔、預設模型與「大量與背景」模型、每種動作的模型與推理強度、預算、逐功能的開關與自訂動作。
/// 不可變；以 <see cref="IAiSettingsService"/> 讀取與修改。
/// </summary>
public sealed record AiSettings
{
    public const string SectionName = "ai";

    /// <summary>沒有任何設定：AI 尚未設定，其他功能完整可用。</summary>
    public static AiSettings Default { get; } = new();

    public IReadOnlyList<AiProviderSettings> Providers { get; init; } = [];

    public IReadOnlyList<AiModelProfile> Models { get; init; } = [];

    /// <summary>沒有指定模型的動作使用的模型設定檔。</summary>
    public AiModelProfileId? DefaultModel { get; init; }

    /// <summary>智慧整理使用的「大量與背景」模型；沒有指定時使用智慧整理自己的設定或預設模型。</summary>
    public AiModelProfileId? BulkModel { get; init; }

    /// <summary>有設定的動作；沒有列出的動作使用預設模型與 <see cref="AiActions.DefaultEffort"/>。</summary>
    public IReadOnlyList<AiActionSettings> Actions { get; init; } = [];

    public AiBudgetSettings Budget { get; init; } = AiBudgetSettings.None;

    public AiFeatureSettings Features { get; init; } = AiFeatureSettings.Default;

    /// <summary>使用者的自訂動作，依顯示的順序（助手的動作清單也依這個順序）。</summary>
    public IReadOnlyList<AiCustomAction> CustomActions { get; init; } = [];

    /// <summary>預設模型存在而且它的供應者存在、端點可以使用：AI 已設定。</summary>
    [JsonIgnore]
    public bool IsConfigured => DefaultModel is { } model && FindModel(model) is { } profile && FindProvider(profile.Provider)?.Endpoint is not null;

    public AiProviderSettings? FindProvider(AiProviderId id) => Providers.FirstOrDefault(p => p.Id == id);

    public AiModelProfile? FindModel(AiModelProfileId id) => Models.FirstOrDefault(m => m.Id == id);

    public AiCustomAction? FindCustomAction(AiCustomActionId id) => CustomActions.FirstOrDefault(a => a.Id == id);

    /// <summary>適用於 <paramref name="scope"/>（一種範圍）的自訂動作，依顯示的順序；撰寫助手以 <see cref="AiCustomActionScopes.Draft"/> 取得它的清單。</summary>
    public IReadOnlyList<AiCustomAction> CustomActionsFor(AiCustomActionScopes scope) => [.. CustomActions.Where(a => a.AppliesTo(scope))];

    /// <summary>動作的推理強度：設定的值，沒有設定時是 <see cref="AiActions.DefaultEffort"/>。</summary>
    public AiEffort EffortFor(AiAction action) =>
        Actions.FirstOrDefault(a => a.Action == action)?.Effort ?? AiActions.DefaultEffort(action);

    /// <summary>
    /// 動作使用的模型設定檔：呼叫端指定的、動作設定的、（智慧整理）「大量與背景」模型、預設模型，依序取第一個存在的。
    /// 都沒有時為 <see langword="null"/>（AI 尚未設定）。
    /// </summary>
    public AiModelProfile? ModelFor(AiAction action, AiModelProfileId? requested = null)
    {
        if (requested is { } chosen)
        {
            return FindModel(chosen);
        }

        if (Actions.FirstOrDefault(a => a.Action == action)?.Model is { } configured && FindModel(configured) is { } profile)
        {
            return profile;
        }

        if (action == AiAction.SmartTriage && BulkModel is { } bulk && FindModel(bulk) is { } bulkProfile)
        {
            return bulkProfile;
        }

        return DefaultModel is { } fallback ? FindModel(fallback) : null;
    }
}

internal sealed class AiProviderIdJsonConverter : JsonConverter<AiProviderId>
{
    public override AiProviderId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        string? text = reader.GetString();
        return string.IsNullOrWhiteSpace(text) ? throw new JsonException("A provider identifier must not be empty.") : new AiProviderId(text);
    }

    public override void Write(Utf8JsonWriter writer, AiProviderId value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
}

internal sealed class AiModelProfileIdJsonConverter : JsonConverter<AiModelProfileId>
{
    public override AiModelProfileId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        string? text = reader.GetString();
        return string.IsNullOrWhiteSpace(text) ? throw new JsonException("A model profile identifier must not be empty.") : new AiModelProfileId(text);
    }

    public override void Write(Utf8JsonWriter writer, AiModelProfileId value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
}

/// <summary>機密參照以它的文字保存；不是合法識別碼的文字讓整個區段無法讀取（而不是默默變成沒有金鑰）。</summary>
internal sealed class NullableSecretIdJsonConverter : JsonConverter<SecretId?>
{
    public override bool HandleNull => true;

    public override SecretId? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        return SecretId.TryParse(reader.GetString(), out SecretId id) ? id : throw new JsonException("The secret reference is not valid.");
    }

    public override void Write(Utf8JsonWriter writer, SecretId? value, JsonSerializerOptions options)
    {
        if (value is { } id)
        {
            writer.WriteStringValue(id.Value);
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}
