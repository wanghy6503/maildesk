using MailDesk.Core.Accounts;
using MailDesk.Core.Ai;
using MailDesk.Core.Settings;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Settings;

/// <summary>
/// <see cref="IAiSettingsService"/> 的實作：設定保存在 <see cref="ISettingsStore"/> 的 <see cref="AiSettings.SectionName"/> 區段，
/// 金鑰保存在 <see cref="ISecretStore"/>。修改以「讀取目前的值、建立新的值、保存、再公開」的順序在一個鎖中進行，
/// 所以同時的修改不會互相覆蓋，保存失敗時記憶體中的設定不變。
/// </summary>
/// <remarks>
/// 機密的建立與刪除不在鎖中：新的金鑰先保存到機密儲存再寫進設定（設定保存失敗時刪除剛建立的機密），
/// 舊的金鑰在設定保存之後才刪除（刪除失敗只記錄，沒有任何設定參照的機密由啟動時的清理刪除）。
/// 日誌只記錄識別碼與動作，不記錄金鑰、網址與名稱。
/// </remarks>
public sealed partial class AiSettingsService : IAiSettingsService
{
    private readonly ISettingsStore _store;
    private readonly ISecretStore _secrets;
    private readonly TimeProvider _time;
    private readonly ILogger<AiSettingsService> _logger;
    private readonly Lock _gate = new();
    private AiSettings _current;

    public AiSettingsService(ISettingsStore store, ISecretStore secrets, TimeProvider time, ILogger<AiSettingsService> logger)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(secrets);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _store = store;
        _secrets = secrets;
        _time = time;
        _logger = logger;
        _current = store.Read(AiSettings.SectionName, AiSettings.Default);
    }

    public AiSettings Current => Volatile.Read(ref _current);

    public event EventHandler<AiSettingsChangedEventArgs>? Changed;

    public AiProviderSettings AddProvider(AiProviderKind kind, string name, string baseAddress, string? apiKey)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        string trimmedName = RequireName(name);
        AiEndpointAddress endpoint = AiEndpointAddress.Parse(baseAddress);
        SecretId? key = string.IsNullOrWhiteSpace(apiKey) ? null : _secrets.Create(apiKey.Trim());
        var provider = new AiProviderSettings
        {
            Id = AiProviderId.New(),
            Kind = kind,
            Name = trimmedName,
            BaseAddress = endpoint.Normalized,
            ApiKey = key,
            KeyOrigin = key is null ? null : endpoint.Origin,
        };

        try
        {
            Mutate(settings => settings with { Providers = [.. settings.Providers, provider] });
        }
        catch
        {
            DeleteSecretQuietly(key);
            throw;
        }

        ProviderChanged(_logger, provider.Id.Value, "added");
        return provider;
    }

    public AiProviderSettings UpdateProvider(AiProviderId id, string name, string baseAddress, bool confirmEachSend)
    {
        string trimmedName = RequireName(name);
        AiEndpointAddress endpoint = AiEndpointAddress.Parse(baseAddress);
        AiProviderSettings? updated = null;
        Mutate(settings =>
        {
            AiProviderSettings current = RequireProvider(settings, id);

            // 金鑰的綁定來源與同意都不動：來源改變時它們自然與新的來源不符，金鑰不再送出、同意失效；
            // 使用者把網址改回原本的來源時，兩者又恢復有效
            updated = current with { Name = trimmedName, BaseAddress = endpoint.Normalized, ConfirmEachSend = confirmEachSend };
            return settings with { Providers = Replace(settings.Providers, updated) };
        });
        ProviderChanged(_logger, id.Value, "updated");
        return updated!;
    }

    public void SetApiKey(AiProviderId id, string apiKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        if (Current.FindProvider(id) is null)
        {
            throw new KeyNotFoundException("The AI provider does not exist.");
        }

        // 一律以新的機密保存：換金鑰因此一定讓同意（綁定金鑰的參照）失效
        SecretId key = _secrets.Create(apiKey.Trim());
        SecretId? previous = null;
        try
        {
            Mutate(settings =>
            {
                AiProviderSettings current = RequireProvider(settings, id);
                AiEndpointAddress endpoint = current.Endpoint ?? throw new InvalidOperationException("The AI provider's base address is not usable.");
                previous = current.ApiKey;
                return settings with { Providers = Replace(settings.Providers, current with { ApiKey = key, KeyOrigin = endpoint.Origin }) };
            });
        }
        catch
        {
            DeleteSecretQuietly(key);
            throw;
        }

        DeleteSecretQuietly(previous);
        ProviderChanged(_logger, id.Value, "key replaced");
    }

    public void RemoveApiKey(AiProviderId id)
    {
        SecretId? previous = null;
        Mutate(settings =>
        {
            AiProviderSettings current = RequireProvider(settings, id);
            previous = current.ApiKey;
            return settings with { Providers = Replace(settings.Providers, current with { ApiKey = null, KeyOrigin = null }) };
        });
        DeleteSecretQuietly(previous);
        ProviderChanged(_logger, id.Value, "key removed");
    }

    public void ConfirmKeyForEndpoint(AiProviderId id)
    {
        Mutate(settings =>
        {
            AiProviderSettings current = RequireProvider(settings, id);
            if (current.ApiKey is null)
            {
                throw new InvalidOperationException("The AI provider has no key to confirm.");
            }

            AiEndpointAddress endpoint = current.Endpoint ?? throw new InvalidOperationException("The AI provider's base address is not usable.");
            return settings with { Providers = Replace(settings.Providers, current with { KeyOrigin = endpoint.Origin }) };
        });
        ProviderChanged(_logger, id.Value, "key confirmed for the endpoint");
    }

    public void GrantConsent(AiProviderId id)
    {
        Mutate(settings =>
        {
            AiProviderSettings current = RequireProvider(settings, id);
            AiEndpointAddress endpoint = current.Endpoint ?? throw new InvalidOperationException("The AI provider's base address is not usable.");
            var consent = new AiConsentRecord(endpoint.Origin, current.ApiKey, _time.GetUtcNow());
            return settings with { Providers = Replace(settings.Providers, current with { Consent = consent }) };
        });
        ProviderChanged(_logger, id.Value, "consent granted");
    }

    public void RevokeConsent(AiProviderId id)
    {
        Mutate(settings =>
        {
            AiProviderSettings current = RequireProvider(settings, id);
            return settings with { Providers = Replace(settings.Providers, current with { Consent = null }) };
        });
        ProviderChanged(_logger, id.Value, "consent revoked");
    }

    public void RemoveProvider(AiProviderId id)
    {
        SecretId? key = null;
        Mutate(settings =>
        {
            AiProviderSettings current = RequireProvider(settings, id);
            key = current.ApiKey;
            HashSet<AiModelProfileId> removed = [.. settings.Models.Where(m => m.Provider == id).Select(m => m.Id)];
            return WithoutModels(settings with { Providers = [.. settings.Providers.Where(p => p.Id != id)] }, removed);
        });
        DeleteSecretQuietly(key);
        ProviderChanged(_logger, id.Value, "removed");
    }

    public AiModelProfile AddModel(AiModelProfileDraft draft)
    {
        AiModelProfile? added = null;
        Mutate(settings =>
        {
            added = Build(settings, draft, AiModelProfileId.New(), version: 1);
            return settings with { Models = [.. settings.Models, added] };
        });
        ModelChanged(_logger, added!.Id.Value, added.Version, "added");
        return added;
    }

    public AiModelProfile UpdateModel(AiModelProfileId id, AiModelProfileDraft draft)
    {
        AiModelProfile? result = null;
        bool changed = false;
        Mutate(settings =>
        {
            AiModelProfile current = settings.FindModel(id) ?? throw new KeyNotFoundException("The AI model profile does not exist.");
            AiModelProfile candidate = Build(settings, draft, id, current.Version);
            if (candidate == current)
            {
                result = current;
                return settings;
            }

            changed = true;
            result = candidate with { Version = current.Version + 1 };
            return settings with { Models = [.. settings.Models.Select(m => m.Id == id ? result : m)] };
        });
        if (changed)
        {
            ModelChanged(_logger, id.Value, result!.Version, "updated");
        }

        return result!;
    }

    public void RemoveModel(AiModelProfileId id)
    {
        Mutate(settings =>
        {
            _ = settings.FindModel(id) ?? throw new KeyNotFoundException("The AI model profile does not exist.");
            return WithoutModels(settings, [id]);
        });
        ModelChanged(_logger, id.Value, 0, "removed");
    }

    public void SetDefaultModel(AiModelProfileId? model) =>
        Mutate(settings => settings with { DefaultModel = RequireModelOrNull(settings, model) });

    public void SetBulkModel(AiModelProfileId? model) =>
        Mutate(settings => settings with { BulkModel = RequireModelOrNull(settings, model) });

    public void SetAction(AiAction action, AiModelProfileId? model, AiEffort effort)
    {
        if (!Enum.IsDefined(action))
        {
            throw new ArgumentOutOfRangeException(nameof(action));
        }

        if (!Enum.IsDefined(effort))
        {
            throw new ArgumentOutOfRangeException(nameof(effort));
        }

        Mutate(settings =>
        {
            var entry = new AiActionSettings(action, RequireModelOrNull(settings, model), effort);
            return settings with { Actions = [.. settings.Actions.Where(a => a.Action != action), entry] };
        });
    }

    public void SetBudget(AiBudgetSettings budget)
    {
        ArgumentNullException.ThrowIfNull(budget);
        if (budget.DailyCostLimit < 0 || budget.MonthlyCostLimit < 0 || budget.DailyTokenLimit < 0 || budget.MonthlyTokenLimit < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(budget), "Budget limits must not be negative.");
        }

        Mutate(settings => settings with { Budget = budget });
    }

    public void SetFeatures(AiFeatureSettings features)
    {
        ArgumentNullException.ThrowIfNull(features);
        AiFeatureSettings normalized = features with
        {
            SuppressedTranslationLanguages =
            [
                .. features.SuppressedTranslationLanguages
                    .Where(language => !string.IsNullOrWhiteSpace(language))
                    .Select(language => language.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase),
            ],
        };
        Mutate(settings => settings with { Features = normalized });
    }

    public AiCustomAction AddCustomAction(AiCustomActionDraft draft)
    {
        AiCustomAction? added = null;
        Mutate(settings =>
        {
            added = AiCustomActionRules.Build(settings, draft, AiCustomActionId.New(), version: 1);
            return settings with { CustomActions = [.. settings.CustomActions, added] };
        });
        CustomActionChanged(_logger, added!.Id.Value, added.Version, "added");
        return added;
    }

    public AiCustomAction UpdateCustomAction(AiCustomActionId id, AiCustomActionDraft draft)
    {
        AiCustomAction? result = null;
        bool changed = false;
        Mutate(settings =>
        {
            AiCustomAction current = RequireCustomAction(settings, id);
            result = AiCustomActionRules.Update(settings, current, draft);
            if (ReferenceEquals(result, current))
            {
                return settings;
            }

            changed = true;
            return settings with { CustomActions = [.. settings.CustomActions.Select(a => a.Id == id ? result : a)] };
        });
        if (changed)
        {
            CustomActionChanged(_logger, id.Value, result!.Version, "updated");
        }

        return result!;
    }

    public void RemoveCustomAction(AiCustomActionId id)
    {
        Mutate(settings =>
        {
            _ = RequireCustomAction(settings, id);
            return settings with { CustomActions = [.. settings.CustomActions.Where(a => a.Id != id)] };
        });
        CustomActionChanged(_logger, id.Value, 0, "removed");
    }

    public void MoveCustomAction(AiCustomActionId id, int index)
    {
        Mutate(settings =>
        {
            _ = RequireCustomAction(settings, id);
            IReadOnlyList<AiCustomAction> moved = AiCustomActionRules.Move(settings.CustomActions, id, index);
            return moved.SequenceEqual(settings.CustomActions) ? settings : settings with { CustomActions = moved };
        });
    }

    private void Mutate(Func<AiSettings, AiSettings> change)
    {
        AiSettings next;
        lock (_gate)
        {
            AiSettings current = _current;
            next = change(current);
            if (ReferenceEquals(next, current))
            {
                return;
            }

            _store.Write(AiSettings.SectionName, next);
            Volatile.Write(ref _current, next);
        }

        Changed?.Invoke(this, new AiSettingsChangedEventArgs(next));
    }

    private static AiProviderSettings RequireProvider(AiSettings settings, AiProviderId id) =>
        settings.FindProvider(id) ?? throw new KeyNotFoundException("The AI provider does not exist.");

    private static AiCustomAction RequireCustomAction(AiSettings settings, AiCustomActionId id) =>
        settings.FindCustomAction(id) ?? throw new KeyNotFoundException("The custom action does not exist.");

    private static AiModelProfileId? RequireModelOrNull(AiSettings settings, AiModelProfileId? model)
    {
        if (model is { } id && settings.FindModel(id) is null)
        {
            throw new KeyNotFoundException("The AI model profile does not exist.");
        }

        return model;
    }

    private static IReadOnlyList<AiProviderSettings> Replace(IReadOnlyList<AiProviderSettings> providers, AiProviderSettings updated) =>
        [.. providers.Select(p => p.Id == updated.Id ? updated : p)];

    private static AiSettings WithoutModels(AiSettings settings, HashSet<AiModelProfileId> removed) => settings with
    {
        Models = [.. settings.Models.Where(m => !removed.Contains(m.Id))],
        DefaultModel = settings.DefaultModel is { } model && removed.Contains(model) ? null : settings.DefaultModel,
        BulkModel = settings.BulkModel is { } bulk && removed.Contains(bulk) ? null : settings.BulkModel,
        Actions = [.. settings.Actions.Select(a => a.Model is { } chosen && removed.Contains(chosen) ? a with { Model = null } : a)],
        CustomActions = AiCustomActionRules.WithoutModels(settings.CustomActions, removed),
    };

    private static string RequireName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string trimmed = name.Trim();
        return trimmed.Length == 0 ? throw new ArgumentException("A provider name is required.", nameof(name)) : trimmed;
    }

    private static AiModelProfile Build(AiSettings settings, AiModelProfileDraft draft, AiModelProfileId id, int version)
    {
        ArgumentNullException.ThrowIfNull(draft);
        AiProviderSettings provider = settings.FindProvider(draft.Provider) ?? throw new ArgumentException("The model profile's provider does not exist.", nameof(draft));
        string modelId = draft.ModelId?.Trim() ?? string.Empty;
        if (modelId.Length == 0 || modelId.Any(char.IsControl))
        {
            throw new ArgumentException("A model identifier is required.", nameof(draft));
        }

        if (draft.ContextWindow < 1 || draft.MaxOutputTokens < 1 || draft.MaxOutputTokens > draft.ContextWindow)
        {
            throw new ArgumentException("The context window and the output limit must be positive, and the output limit must not exceed the context window.", nameof(draft));
        }

        if (draft.InputPricePerMillion < 0 || draft.OutputPricePerMillion < 0
            || (draft.InputPricePerMillion is null) != (draft.OutputPricePerMillion is null))
        {
            throw new ArgumentException("Prices must be non-negative and given for both input and output, or for neither.", nameof(draft));
        }

        if (!Enum.IsDefined(draft.TokenLimitField))
        {
            throw new ArgumentException("The output limit field is not defined.", nameof(draft));
        }

        // 推理強度與拒絕時的改用只有 Anthropic 的配接器會送出；OpenAI 相容的設定檔一律不宣告，避免設定看起來會送出卻沒有送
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
            Capabilities = draft.Capabilities & (AiModelCapabilities.Streaming | AiModelCapabilities.StructuredOutput | AiModelCapabilities.ToolUse | AiModelCapabilities.UsageReporting),
            TokenLimitField = draft.TokenLimitField,
            SupportsEffort = anthropic && draft.SupportsEffort,
            RefusalFallback = anthropic && draft.RefusalFallback,
            InputPricePerMillion = draft.InputPricePerMillion,
            OutputPricePerMillion = draft.OutputPricePerMillion,
            Version = version,
        };
    }

    private void DeleteSecretQuietly(SecretId? secret)
    {
        if (secret is not { } id)
        {
            return;
        }

        try
        {
            _secrets.Delete(id);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 設定已經不參照它：啟動時的機密清理會刪除
            SecretDeleteFailed(_logger, id.LogPrefix, exception.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "AI provider {Provider} {Change}")]
    private static partial void ProviderChanged(ILogger logger, string provider, string change);

    [LoggerMessage(Level = LogLevel.Information, Message = "AI model profile {Profile} {Change} (version {Version})")]
    private static partial void ModelChanged(ILogger logger, string profile, int version, string change);

    [LoggerMessage(Level = LogLevel.Information, Message = "AI custom action {CustomAction} {Change} (version {Version})")]
    private static partial void CustomActionChanged(ILogger logger, string customAction, int version, string change);

    [LoggerMessage(Level = LogLevel.Warning, Message = "An AI key {SecretPrefix} that is no longer referenced could not be deleted ({ErrorKind}); the secret cleanup removes it later")]
    private static partial void SecretDeleteFailed(ILogger logger, string secretPrefix, string errorKind);
}
