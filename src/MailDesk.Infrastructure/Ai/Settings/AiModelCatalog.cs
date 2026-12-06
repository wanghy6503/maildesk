using System.Text.Json;
using System.Text.Json.Serialization;
using MailDesk.Core.Ai;

namespace MailDesk.Infrastructure.Ai.Settings;

/// <summary>
/// 以組件內嵌的資料檔建立的範本與能力表。資料檔隨應用程式發布，更新模型或單價只需要改資料檔。
/// </summary>
public sealed class AiModelCatalog : IAiModelCatalog
{
    private const string ResourceName = "MailDesk.Ai.ModelCatalog.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly IReadOnlyList<KindDefaults> _defaults;

    private AiModelCatalog(IReadOnlyList<AiProviderTemplate> templates, IReadOnlyList<AiKnownModel> models, IReadOnlyList<KindDefaults> defaults)
    {
        Templates = templates;
        KnownModels = models;
        _defaults = defaults;
    }

    public IReadOnlyList<AiProviderTemplate> Templates { get; }

    public IReadOnlyList<AiKnownModel> KnownModels { get; }

    /// <summary>讀取組件內嵌的資料檔。</summary>
    /// <exception cref="InvalidDataException">資料檔不存在或內容不完整；那是建置的錯誤。</exception>
    public static AiModelCatalog LoadEmbedded()
    {
        using Stream stream = typeof(AiModelCatalog).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidDataException("The AI model catalog is not embedded in the assembly.");
        return Load(stream);
    }

    /// <summary>從資料檔的內容建立。</summary>
    /// <exception cref="InvalidDataException">內容不完整或不一致。</exception>
    public static AiModelCatalog Load(Stream json)
    {
        ArgumentNullException.ThrowIfNull(json);
        CatalogDocument document;
        try
        {
            document = JsonSerializer.Deserialize<CatalogDocument>(json, Options) ?? throw new InvalidDataException("The AI model catalog is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The AI model catalog could not be read.", exception);
        }

        var templates = document.Templates
            .Select(t => new AiProviderTemplate(
                t.Id,
                t.Kind,
                t.Name,
                t.BaseAddress is null ? null : AiEndpointAddress.Parse(t.BaseAddress).Normalized,
                t.RequiresApiKey,
                [.. t.SuggestedModels.Select(s => new AiSuggestedModel(s.ModelId, s.Purpose))]))
            .ToList();
        var models = document.Models
            .Select(m => new AiKnownModel(
                m.Kind,
                m.ModelId,
                m.DisplayName,
                m.ContextWindow,
                m.MaxOutputTokens,
                Math.Min(m.DefaultOutputTokens, m.MaxOutputTokens),
                m.Capabilities,
                m.SupportsEffort,
                m.RefusalFallback,
                m.InputPricePerMillion,
                m.OutputPricePerMillion))
            .ToList();
        foreach (AiProviderKind kind in Enum.GetValues<AiProviderKind>())
        {
            if (document.Defaults.All(d => d.Kind != kind))
            {
                throw new InvalidDataException($"The AI model catalog has no defaults for {kind}.");
            }
        }

        if (models.Any(m => m.ContextWindow < 1 || m.MaxOutputTokens < 1 || m.DefaultOutputTokens < 1))
        {
            throw new InvalidDataException("The AI model catalog has a model with an invalid limit.");
        }

        return new AiModelCatalog(templates, models, document.Defaults);
    }

    public AiKnownModel? FindModel(AiProviderKind kind, string modelId)
    {
        ArgumentNullException.ThrowIfNull(modelId);
        string trimmed = modelId.Trim();
        return KnownModels.FirstOrDefault(m => m.Kind == kind && string.Equals(m.ModelId, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    public AiModelProfileDraft CreateDraft(AiProviderId provider, AiProviderKind kind, string modelId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        string trimmed = modelId.Trim();
        if (FindModel(kind, trimmed) is { } known)
        {
            return new AiModelProfileDraft(
                provider,
                known.ModelId,
                known.DisplayName,
                known.ContextWindow,
                known.DefaultOutputTokens,
                known.Capabilities,
                AiTokenLimitField.MaxTokens,
                known.SupportsEffort,
                known.RefusalFallback,
                known.InputPricePerMillion,
                known.OutputPricePerMillion);
        }

        KindDefaults defaults = _defaults.First(d => d.Kind == kind);
        return new AiModelProfileDraft(
            provider,
            trimmed,
            trimmed,
            defaults.ContextWindow,
            Math.Min(defaults.OutputTokens, defaults.ContextWindow),
            defaults.Capabilities,
            defaults.TokenLimitField);
    }

    private sealed record CatalogDocument(
        int Version,
        IReadOnlyList<TemplateEntry> Templates,
        IReadOnlyList<KindDefaults> Defaults,
        IReadOnlyList<ModelEntry> Models);

    private sealed record TemplateEntry(
        string Id,
        AiProviderKind Kind,
        string Name,
        string? BaseAddress,
        bool RequiresApiKey,
        IReadOnlyList<SuggestionEntry> SuggestedModels);

    private sealed record SuggestionEntry(string ModelId, AiModelPurpose Purpose);

    private sealed record KindDefaults(
        AiProviderKind Kind,
        int ContextWindow,
        int OutputTokens,
        AiModelCapabilities Capabilities,
        AiTokenLimitField TokenLimitField);

    private sealed record ModelEntry(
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
}
