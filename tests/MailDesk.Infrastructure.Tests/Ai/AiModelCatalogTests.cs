using System.Globalization;
using MailDesk.Core.Ai;
using MailDesk.Infrastructure.Ai.Settings;

namespace MailDesk.Infrastructure.Tests.Ai;

/// <summary>內嵌的範本與能力表。</summary>
public sealed class AiModelCatalogTests
{
    private const AiModelCapabilities All = AiModelCapabilities.Streaming | AiModelCapabilities.StructuredOutput | AiModelCapabilities.ToolUse | AiModelCapabilities.UsageReporting;

    private readonly AiModelCatalog _catalog = AiModelCatalog.LoadEmbedded();

    [Fact]
    public void The_three_templates_are_claude_openai_compatible_and_ollama()
    {
        Assert.Equal(["claude", "openai-compatible", "ollama"], _catalog.Templates.Select(t => t.Id));

        AiProviderTemplate claude = _catalog.Templates[0];
        Assert.Equal(AiProviderKind.Anthropic, claude.Kind);
        Assert.Equal("https://api.anthropic.com", claude.BaseAddress);
        Assert.True(claude.RequiresApiKey);
        Assert.Equal(
            [new AiSuggestedModel("claude-opus-5-5", AiModelPurpose.Quality), new AiSuggestedModel("claude-haiku-5-5", AiModelPurpose.Bulk)],
            claude.SuggestedModels);

        AiProviderTemplate blank = _catalog.Templates[1];
        Assert.Equal(AiProviderKind.OpenAiCompatible, blank.Kind);
        Assert.Null(blank.BaseAddress);

        AiProviderTemplate ollama = _catalog.Templates[2];
        Assert.Equal(AiProviderKind.OpenAiCompatible, ollama.Kind);
        Assert.Equal("http://127.0.0.1:11434/v1", ollama.BaseAddress);
        Assert.False(ollama.RequiresApiKey);
        Assert.True(AiEndpointAddress.Parse(ollama.BaseAddress).IsLoopback);
    }

    [Theory]
    [InlineData("claude-opus-5-5", "4.00", "20.00", true)]
    [InlineData("claude-sonnet-5-5", "2.00", "10.00", true)]
    [InlineData("claude-haiku-5-5", "0.10", "0.50", false)]
    [InlineData("claude-fable-5-2", "8.00", "40.00", true)]
    public void The_anthropic_models_declare_every_capability_their_limits_and_prices(string modelId, string input, string output, bool refusalFallback)
    {
        AiKnownModel model = _catalog.FindModel(AiProviderKind.Anthropic, modelId)!;

        Assert.Equal(All, model.Capabilities);
        Assert.Equal(1_000_000, model.ContextWindow);
        Assert.Equal(128_000, model.MaxOutputTokens);
        Assert.InRange(model.DefaultOutputTokens, 1, model.MaxOutputTokens);
        Assert.Equal(decimal.Parse(input, CultureInfo.InvariantCulture), model.InputPricePerMillion);
        Assert.Equal(decimal.Parse(output, CultureInfo.InvariantCulture), model.OutputPricePerMillion);
        Assert.Equal(refusalFallback, model.RefusalFallback);
        Assert.True(model.SupportsEffort);
    }

    [Fact]
    public void A_draft_for_a_known_model_uses_the_table()
    {
        var provider = new AiProviderId("p");

        AiModelProfileDraft draft = _catalog.CreateDraft(provider, AiProviderKind.Anthropic, " CLAUDE-OPUS-5-5 ");

        Assert.Equal("claude-opus-5-5", draft.ModelId);
        Assert.Equal("Claude Opus 5.5", draft.DisplayName);
        Assert.Equal(All, draft.Capabilities);
        Assert.True(draft.SupportsEffort);
        Assert.True(draft.RefusalFallback);
        Assert.Equal(4.00m, draft.InputPricePerMillion);
        Assert.Equal(provider, draft.Provider);
    }

    [Fact]
    public void A_draft_for_an_unknown_model_is_conservative_and_has_no_price()
    {
        AiModelProfileDraft local = _catalog.CreateDraft(new AiProviderId("p"), AiProviderKind.OpenAiCompatible, "llama-local");
        AiModelProfileDraft claude = _catalog.CreateDraft(new AiProviderId("p"), AiProviderKind.Anthropic, "claude-future");

        Assert.Equal("llama-local", local.ModelId);
        Assert.Equal(AiModelCapabilities.Streaming, local.Capabilities);
        Assert.Equal(AiTokenLimitField.MaxTokens, local.TokenLimitField);
        Assert.False(local.SupportsEffort);
        Assert.Null(local.InputPricePerMillion);
        Assert.Null(local.OutputPricePerMillion);
        Assert.InRange(local.MaxOutputTokens, 1, local.ContextWindow);

        Assert.Equal(All, claude.Capabilities);
        Assert.False(claude.SupportsEffort);
        Assert.False(claude.RefusalFallback);
        Assert.Null(claude.InputPricePerMillion);
    }

    [Fact]
    public void A_catalog_without_defaults_for_every_kind_is_rejected()
    {
        using var stream = new MemoryStream("""{"version":1,"templates":[],"defaults":[],"models":[]}"""u8.ToArray());

        Assert.Throws<InvalidDataException>(() => AiModelCatalog.Load(stream));
    }
}
