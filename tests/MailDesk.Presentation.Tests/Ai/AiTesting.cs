using System.Text.Json;
using MailDesk.Core.Accounts;
using MailDesk.Core.Ai;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Ai;

/// <summary>
/// 記憶體中的 AI 設定，遵守設定服務的規則（網址正規化、金鑰綁定來源、新金鑰一律是新的機密、同意綁定來源與金鑰、
/// 實際修改才讓版本加一、刪除供應者時一併刪除它的模型與參照）。金鑰放在 <see cref="Secrets"/>（代表機密儲存），
/// 每次寫入的設定以 JSON 記在 <see cref="SavedSettings"/>（代表設定檔）；<see cref="Calls"/> 記錄呼叫，不含金鑰。
/// </summary>
internal sealed class FakeAiSettingsService : IAiSettingsService
{
    private AiSettings _current = AiSettings.Default;

    public event EventHandler<AiSettingsChangedEventArgs>? Changed;

    public AiSettings Current => _current;

    /// <summary>機密儲存：參照與金鑰。</summary>
    public Dictionary<SecretId, string> Secrets { get; } = [];

    /// <summary>每次保存的設定檔內容。</summary>
    public List<string> SavedSettings { get; } = [];

    public List<string> Calls { get; } = [];

    /// <summary>下一次保存擲出的例外；擲出之後清除。</summary>
    public Exception? NextWriteFailure { get; set; }

    public DateTimeOffset Now { get; set; } = FixedTimeProvider.Thursday;

    public AiProviderSettings AddProvider(AiProviderKind kind, string name, string baseAddress, string? apiKey)
    {
        Calls.Add($"AddProvider {kind} {name}");
        string trimmed = RequireName(name);
        AiEndpointAddress endpoint = AiEndpointAddress.Parse(baseAddress);
        SecretId? key = string.IsNullOrWhiteSpace(apiKey) ? null : CreateSecret(apiKey.Trim());
        var provider = new AiProviderSettings
        {
            Id = AiProviderId.New(),
            Kind = kind,
            Name = trimmed,
            BaseAddress = endpoint.Normalized,
            ApiKey = key,
            KeyOrigin = key is null ? null : endpoint.Origin,
        };
        Write(_current with { Providers = [.. _current.Providers, provider] });
        return provider;
    }

    public AiProviderSettings UpdateProvider(AiProviderId id, string name, string baseAddress, bool confirmEachSend)
    {
        Calls.Add($"UpdateProvider {name}");
        string trimmed = RequireName(name);
        AiEndpointAddress endpoint = AiEndpointAddress.Parse(baseAddress);
        AiProviderSettings updated = Provider(id) with { Name = trimmed, BaseAddress = endpoint.Normalized, ConfirmEachSend = confirmEachSend };
        Write(Replace(updated));
        return updated;
    }

    public void SetApiKey(AiProviderId id, string apiKey)
    {
        Calls.Add("SetApiKey");
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        AiProviderSettings current = Provider(id);
        SecretId key = CreateSecret(apiKey.Trim());
        Write(Replace(current with { ApiKey = key, KeyOrigin = current.Endpoint!.Origin }));
        if (current.ApiKey is { } previous)
        {
            Secrets.Remove(previous);
        }
    }

    public void RemoveApiKey(AiProviderId id)
    {
        Calls.Add("RemoveApiKey");
        AiProviderSettings current = Provider(id);
        Write(Replace(current with { ApiKey = null, KeyOrigin = null }));
        if (current.ApiKey is { } previous)
        {
            Secrets.Remove(previous);
        }
    }

    public void ConfirmKeyForEndpoint(AiProviderId id)
    {
        Calls.Add("ConfirmKeyForEndpoint");
        AiProviderSettings current = Provider(id);
        if (current.ApiKey is null)
        {
            throw new InvalidOperationException("The AI provider has no key to confirm.");
        }

        Write(Replace(current with { KeyOrigin = current.Endpoint!.Origin }));
    }

    public void GrantConsent(AiProviderId id)
    {
        Calls.Add("GrantConsent");
        AiProviderSettings current = Provider(id);
        Write(Replace(current with { Consent = new AiConsentRecord(current.Endpoint!.Origin, current.ApiKey, Now) }));
    }

    public void RevokeConsent(AiProviderId id)
    {
        Calls.Add("RevokeConsent");
        Write(Replace(Provider(id) with { Consent = null }));
    }

    public void RemoveProvider(AiProviderId id)
    {
        Calls.Add("RemoveProvider");
        AiProviderSettings current = Provider(id);
        HashSet<AiModelProfileId> removed = [.. _current.Models.Where(model => model.Provider == id).Select(model => model.Id)];
        Write(Without(_current with { Providers = [.. _current.Providers.Where(provider => provider.Id != id)] }, removed));
        if (current.ApiKey is { } key)
        {
            Secrets.Remove(key);
        }
    }

    public AiModelProfile AddModel(AiModelProfileDraft draft)
    {
        Calls.Add($"AddModel {draft.ModelId} {draft.MaxOutputTokens}");
        AiModelProfile added = Build(draft, AiModelProfileId.New(), 1);
        Write(_current with { Models = [.. _current.Models, added] });
        return added;
    }

    public AiModelProfile UpdateModel(AiModelProfileId id, AiModelProfileDraft draft)
    {
        Calls.Add($"UpdateModel {draft.ModelId} {draft.MaxOutputTokens}");
        AiModelProfile current = _current.FindModel(id) ?? throw new KeyNotFoundException();
        AiModelProfile candidate = Build(draft, id, current.Version);
        if (candidate == current)
        {
            return current;
        }

        AiModelProfile updated = candidate with { Version = current.Version + 1 };
        Write(_current with { Models = [.. _current.Models.Select(model => model.Id == id ? updated : model)] });
        return updated;
    }

    public void RemoveModel(AiModelProfileId id)
    {
        Calls.Add("RemoveModel");
        _ = _current.FindModel(id) ?? throw new KeyNotFoundException();
        Write(Without(_current, [id]));
    }

    public void SetDefaultModel(AiModelProfileId? model)
    {
        Calls.Add("SetDefaultModel " + (model is { } id ? _current.FindModel(id)?.ModelId : "none"));
        Write(_current with { DefaultModel = RequireModelOrNull(model) });
    }

    public void SetBulkModel(AiModelProfileId? model)
    {
        Calls.Add("SetBulkModel " + (model is { } id ? _current.FindModel(id)?.ModelId : "none"));
        Write(_current with { BulkModel = RequireModelOrNull(model) });
    }

    public void SetAction(AiAction action, AiModelProfileId? model, AiEffort effort)
    {
        Calls.Add($"SetAction {action} {(model is { } id ? _current.FindModel(id)?.ModelId : "default")} {effort}");
        var entry = new AiActionSettings(action, RequireModelOrNull(model), effort);
        Write(_current with { Actions = [.. _current.Actions.Where(a => a.Action != action), entry] });
    }

    public void SetBudget(AiBudgetSettings budget)
    {
        Calls.Add("SetBudget");
        Write(_current with { Budget = budget });
    }

    public void SetFeatures(AiFeatureSettings features)
    {
        Calls.Add("SetFeatures");
        Write(_current with { Features = features });
    }

    public AiCustomAction AddCustomAction(AiCustomActionDraft draft)
    {
        Calls.Add($"AddCustomAction {draft.Name}");
        AiCustomAction added = AiCustomActionRules.Build(_current, draft, AiCustomActionId.New(), 1);
        Write(_current with { CustomActions = [.. _current.CustomActions, added] });
        return added;
    }

    public AiCustomAction UpdateCustomAction(AiCustomActionId id, AiCustomActionDraft draft)
    {
        Calls.Add($"UpdateCustomAction {draft.Name}");
        AiCustomAction current = _current.FindCustomAction(id) ?? throw new KeyNotFoundException();
        AiCustomAction updated = AiCustomActionRules.Update(_current, current, draft);
        if (!ReferenceEquals(updated, current))
        {
            Write(_current with { CustomActions = [.. _current.CustomActions.Select(action => action.Id == id ? updated : action)] });
        }

        return updated;
    }

    public void RemoveCustomAction(AiCustomActionId id)
    {
        Calls.Add("RemoveCustomAction " + (_current.FindCustomAction(id)?.Name ?? "missing"));
        _ = _current.FindCustomAction(id) ?? throw new KeyNotFoundException();
        Write(_current with { CustomActions = [.. _current.CustomActions.Where(action => action.Id != id)] });
    }

    public void MoveCustomAction(AiCustomActionId id, int index)
    {
        Calls.Add($"MoveCustomAction {_current.FindCustomAction(id)?.Name ?? "missing"} {index}");
        IReadOnlyList<AiCustomAction> moved = AiCustomActionRules.Move(_current.CustomActions, id, index);
        if (!moved.SequenceEqual(_current.CustomActions))
        {
            Write(_current with { CustomActions = moved });
        }
    }

    /// <summary>直接放入一個已保存的自訂動作（測試的初始狀態），不經過記錄。</summary>
    public AiCustomAction SeedCustomAction(string name, AiCustomActionScopes scopes, AiCustomActionOutput output = AiCustomActionOutput.Text, string instructions = "List the decisions.", AiModelProfileId? model = null)
    {
        AiCustomAction action = AiCustomActionRules.Build(_current, new AiCustomActionDraft(name, instructions, scopes, output, model), AiCustomActionId.New(), 1);
        _current = _current with { CustomActions = [.. _current.CustomActions, action] };
        return action;
    }

    /// <summary>直接放入一個已保存的供應者（測試的初始狀態），不經過檢查。</summary>
    public AiProviderSettings Seed(AiProviderSettings provider)
    {
        _current = _current with { Providers = [.. _current.Providers, provider] };
        return provider;
    }

    /// <summary>以預設值建立並保存一個模型設定檔（測試的初始狀態）。</summary>
    public AiModelProfile SeedModel(AiProviderId provider, string modelId, int maxOutput = 4_000, bool makeDefault = false, bool supportsEffort = true)
    {
        AiModelProfile profile = Build(
            new AiModelProfileDraft(provider, modelId, null, 200_000, maxOutput, AiModelCapabilities.Streaming | AiModelCapabilities.UsageReporting, SupportsEffort: supportsEffort),
            AiModelProfileId.New(),
            1);
        _current = _current with { Models = [.. _current.Models, profile], DefaultModel = makeDefault ? profile.Id : _current.DefaultModel };
        return profile;
    }

    /// <summary>直接取代目前的設定並引發改變的通知（代表別處的修改）。</summary>
    public void Replace(Func<AiSettings, AiSettings> change) => Write(change(_current));

    private static string RequireName(string name)
    {
        string trimmed = name.Trim();
        return trimmed.Length == 0 ? throw new ArgumentException("A provider name is required.", nameof(name)) : trimmed;
    }

    private SecretId CreateSecret(string value)
    {
        SecretId id = SecretId.New();
        Secrets[id] = value;
        return id;
    }

    private AiProviderSettings Provider(AiProviderId id) => _current.FindProvider(id) ?? throw new KeyNotFoundException();

    private AiSettings Replace(AiProviderSettings updated) =>
        _current with { Providers = [.. _current.Providers.Select(provider => provider.Id == updated.Id ? updated : provider)] };

    private AiModelProfileId? RequireModelOrNull(AiModelProfileId? model) =>
        model is { } id && _current.FindModel(id) is null ? throw new KeyNotFoundException() : model;

    private static AiSettings Without(AiSettings settings, HashSet<AiModelProfileId> removed) => settings with
    {
        Models = [.. settings.Models.Where(model => !removed.Contains(model.Id))],
        DefaultModel = settings.DefaultModel is { } model && removed.Contains(model) ? null : settings.DefaultModel,
        BulkModel = settings.BulkModel is { } bulk && removed.Contains(bulk) ? null : settings.BulkModel,
        Actions = [.. settings.Actions.Select(action => action.Model is { } chosen && removed.Contains(chosen) ? action with { Model = null } : action)],
        CustomActions = AiCustomActionRules.WithoutModels(settings.CustomActions, removed),
    };

    private AiModelProfile Build(AiModelProfileDraft draft, AiModelProfileId id, int version)
    {
        AiProviderSettings provider = _current.FindProvider(draft.Provider) ?? throw new ArgumentException("The provider does not exist.", nameof(draft));
        string modelId = draft.ModelId.Trim();
        if (modelId.Length == 0 || draft.ContextWindow < 1 || draft.MaxOutputTokens < 1 || draft.MaxOutputTokens > draft.ContextWindow)
        {
            throw new ArgumentException("The model profile is not valid.", nameof(draft));
        }

        bool anthropic = provider.Kind == AiProviderKind.Anthropic;
        string? displayName = draft.DisplayName?.Trim();
        return new AiModelProfile
        {
            Id = id,
            Provider = provider.Id,
            ModelId = modelId,
            DisplayName = string.IsNullOrEmpty(displayName) ? modelId : displayName,
            ContextWindow = draft.ContextWindow,
            MaxOutputTokens = draft.MaxOutputTokens,
            Capabilities = draft.Capabilities,
            TokenLimitField = draft.TokenLimitField,
            SupportsEffort = anthropic && draft.SupportsEffort,
            RefusalFallback = anthropic && draft.RefusalFallback,
            InputPricePerMillion = draft.InputPricePerMillion,
            OutputPricePerMillion = draft.OutputPricePerMillion,
            Version = version,
        };
    }

    private void Write(AiSettings next)
    {
        if (NextWriteFailure is { } failure)
        {
            NextWriteFailure = null;
            throw failure;
        }

        SavedSettings.Add(JsonSerializer.Serialize(next));
        _current = next;
        Changed?.Invoke(this, new AiSettingsChangedEventArgs(next));
    }
}

/// <summary>範本與能力表的替身：與隨應用程式發布的資料檔相同的三個範本，以及兩個已知的 Claude 模型（預設輸出上限 64,000）。</summary>
internal sealed class FakeAiModelCatalog : IAiModelCatalog
{
    public IReadOnlyList<AiProviderTemplate> Templates { get; } =
    [
        new("claude", AiProviderKind.Anthropic, "Claude", "https://claude.example.com", true,
            [new AiSuggestedModel("claude-opus-5-5", AiModelPurpose.Quality), new AiSuggestedModel("claude-haiku-5-5", AiModelPurpose.Bulk)]),
        new("openai-compatible", AiProviderKind.OpenAiCompatible, "OpenAI compatible", null, true, []),
        new("ollama", AiProviderKind.OpenAiCompatible, "Ollama", "http://127.0.0.1:11434/v1", false, []),
    ];

    public IReadOnlyList<AiKnownModel> KnownModels { get; } =
    [
        new(AiProviderKind.Anthropic, "claude-opus-5-5", "Claude Opus 5.5", 1_000_000, 128_000, 64_000,
            AiModelCapabilities.Streaming | AiModelCapabilities.StructuredOutput | AiModelCapabilities.ToolUse | AiModelCapabilities.UsageReporting, true, true, 4.00m, 20.00m),
        new(AiProviderKind.Anthropic, "claude-haiku-5-5", "Claude Haiku 5.5", 1_000_000, 128_000, 64_000,
            AiModelCapabilities.Streaming | AiModelCapabilities.StructuredOutput | AiModelCapabilities.ToolUse | AiModelCapabilities.UsageReporting, true, false, 0.10m, 0.50m),
    ];

    public AiKnownModel? FindModel(AiProviderKind kind, string modelId) =>
        KnownModels.FirstOrDefault(model => model.Kind == kind && string.Equals(model.ModelId, modelId, StringComparison.OrdinalIgnoreCase));

    public AiModelProfileDraft CreateDraft(AiProviderId provider, AiProviderKind kind, string modelId)
    {
        if (FindModel(kind, modelId) is { } known)
        {
            return new AiModelProfileDraft(provider, known.ModelId, known.DisplayName, known.ContextWindow, known.DefaultOutputTokens, known.Capabilities,
                AiTokenLimitField.MaxTokens, known.SupportsEffort, known.RefusalFallback, known.InputPricePerMillion, known.OutputPricePerMillion);
        }

        return kind == AiProviderKind.Anthropic
            ? new AiModelProfileDraft(provider, modelId, null, 200_000, 16_000, AiModelCapabilities.Streaming | AiModelCapabilities.UsageReporting)
            : new AiModelProfileDraft(provider, modelId, null, 8_192, 2_048, AiModelCapabilities.Streaming);
    }
}

/// <summary>
/// 閘道的替身：記錄設定介面的每個呼叫。設定介面不得執行任何 AI，所以建立任務與工作階段會直接失敗並留下紀錄。
/// 端點的描述依目前的設定計算，與真正的閘道相同。
/// </summary>
internal sealed class FakeAiGateway(FakeAiSettingsService settings) : IAiGateway
{
    public List<string> Calls { get; } = [];

    public Func<AiProviderId, AiModelListResult> ListModels { get; set; } = _ => AiModelListResult.NotSupported;

    public Exception? ListModelsFailure { get; set; }

    public Func<AiModelProfileId, AiConnectionTestResult> TestConnection { get; set; } =
        _ => new AiConnectionTestResult(true, TimeSpan.FromMilliseconds(230), "test-model-2026", true, AiFinishReason.EndTurn, null);

    public AiUsageOverview Usage { get; set; } = new(
        new AiUsagePeriod(FixedTimeProvider.Thursday, 0, 0, 0m, 0),
        new AiUsagePeriod(FixedTimeProvider.Thursday, 0, 0, 0m, 0),
        AiBudgetSettings.None);

    public int CachedResults { get; set; } = 3;

    public Exception? ClearFailure { get; set; }

    public Task<IAiTask> StartTaskAsync(AiTaskDefinition definition, CancellationToken cancellationToken)
    {
        Calls.Add("StartTask");
        throw new InvalidOperationException("The settings must not run AI.");
    }

    public Task<IAiCallSession> OpenSessionAsync(AiSessionOptions options, CancellationToken cancellationToken)
    {
        Calls.Add("OpenSession");
        throw new InvalidOperationException("The settings must not run AI.");
    }

    public AiEndpointDescription? DescribeEndpoint(AiAction action, AiModelProfileId? model = null)
    {
        AiSettings current = settings.Current;
        if (current.ModelFor(action, model) is not { } profile || current.FindProvider(profile.Provider) is not { Endpoint: { } endpoint } provider)
        {
            return null;
        }

        AiConsentState consent = endpoint.IsLoopback ? AiConsentState.NotRequired
            : provider.ConfirmEachSend ? AiConsentState.EachSend
            : provider.HasValidConsent ? AiConsentState.Granted
            : AiConsentState.Required;
        return new AiEndpointDescription(provider.Id, provider.Name, provider.Kind, endpoint.Origin, endpoint.Host, endpoint.Path + "/chat/completions",
            profile.Id, profile.Version, profile.ModelId, profile.DisplayName, endpoint.IsLoopback, consent, provider.KeyState,
            profile.SupportsEffort ? current.EffortFor(action) : null, profile.Capabilities, profile.ContextWindow, profile.MaxOutputTokens);
    }

    public Task<IReadOnlyList<AiCachedResult?>> FindCachedResultsAsync(IReadOnlyList<AiResultLookup> lookups, CancellationToken cancellationToken)
    {
        Calls.Add("FindCachedResults");
        return Task.FromResult<IReadOnlyList<AiCachedResult?>>([.. lookups.Select(_ => (AiCachedResult?)null)]);
    }

    public Task<int> ClearCacheAsync(CancellationToken cancellationToken)
    {
        Calls.Add("ClearCache");
        return ClearFailure is { } failure ? Task.FromException<int>(failure) : Task.FromResult(CachedResults);
    }

    public Task<AiModelListResult> ListModelsAsync(AiProviderId provider, CancellationToken cancellationToken)
    {
        Calls.Add("ListModels " + settings.Current.FindProvider(provider)?.Name);
        return ListModelsFailure is { } failure ? Task.FromException<AiModelListResult>(failure) : Task.FromResult(ListModels(provider));
    }

    public Task<AiConnectionTestResult> TestConnectionAsync(AiModelProfileId model, CancellationToken cancellationToken)
    {
        Calls.Add("TestConnection " + settings.Current.FindModel(model)?.ModelId);
        return Task.FromResult(TestConnection(model));
    }

    public Task<AiUsageOverview> GetUsageAsync(CancellationToken cancellationToken)
    {
        Calls.Add("GetUsage");
        return Task.FromResult(Usage);
    }
}

/// <summary>密碼欄的替身：測試以 <see cref="Type"/> 輸入金鑰，讀取與清除都記錄下來。</summary>
internal sealed class FakeKeyInput : IAiKeyInput
{
    private string _text = string.Empty;

    public int Reads { get; private set; }

    public int Clears { get; private set; }

    public string Text => _text;

    /// <summary>模擬使用者輸入，並像檢視一樣通知編輯器欄位中有沒有文字。</summary>
    public void Type(AiProviderEditorViewModel editor, string key)
    {
        _text = key;
        editor.KeyInput = this;
        editor.HasKeyText = key.Trim().Length > 0;
    }

    public string ReadKey()
    {
        Reads++;
        return _text;
    }

    public void Clear()
    {
        Clears++;
        _text = string.Empty;
    }
}

/// <summary>
/// AI 設定介面的測試環境：記憶體中的設定、範本、記錄呼叫的閘道與對話框，介面執行緒的通知立即執行，介面文字是台灣繁體中文。
/// </summary>
internal sealed class AiHarness : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();

    public AiHarness()
    {
        Gateway = new FakeAiGateway(Settings);
        Confirmations = new ConfirmationService(Dialogs);
        Services = new AiSettingsServices(Settings, Catalog, Gateway, Time, new InlineSynchronizationContext())
        {
            ReportFailure = Failures.Add,
        };
        Context = new AiSettingsPageContext(() => Confirmations, ShownPages.Add, CancellationToken.None);
    }

    public FakeAiSettingsService Settings { get; } = new();

    public FakeAiModelCatalog Catalog { get; } = new();

    public FakeAiGateway Gateway { get; }

    public FixedTimeProvider Time { get; } = new(FixedTimeProvider.Thursday);

    public RecordingConfirmationPresenter Dialogs { get; } = new();

    public ConfirmationService Confirmations { get; }

    public List<Exception> Failures { get; } = [];

    public List<string> ShownPages { get; } = [];

    public AiSettingsServices Services { get; }

    public AiSettingsPageContext Context { get; }

    public static AiProviderSettings Remote(string name = "Example AI", string address = "https://ai.example.com/v1", SecretId? key = null, bool consent = false) =>
        new()
        {
            Id = AiProviderId.New(),
            Kind = AiProviderKind.OpenAiCompatible,
            Name = name,
            BaseAddress = address,
            ApiKey = key,
            KeyOrigin = key is null ? null : AiEndpointAddress.Parse(address).Origin,
            Consent = consent ? new AiConsentRecord(AiEndpointAddress.Parse(address).Origin, key, FixedTimeProvider.Thursday.AddDays(-1)) : null,
        };

    /// <summary>回答最後一個顯示的對話框。</summary>
    public void Answer(ConfirmationChoice choice) => Dialogs.Shown[^1].Result.SetResult(new ConfirmationResult(choice, false));

    public void Dispose() => _culture.Dispose();
}
