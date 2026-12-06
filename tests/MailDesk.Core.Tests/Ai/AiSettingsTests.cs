using MailDesk.Core.Accounts;
using MailDesk.Core.Ai;

namespace MailDesk.Core.Tests.Ai;

public sealed class AiSettingsTests
{
    private static readonly AiProviderId Provider = new("provider-1");
    private static readonly AiModelProfileId Default = new("default");
    private static readonly AiModelProfileId Chosen = new("chosen");
    private static readonly AiModelProfileId ForSummary = new("summary");
    private static readonly AiModelProfileId Bulk = new("bulk");

    [Theory]
    [InlineData(AiAction.Summarize, AiEffort.Low)]
    [InlineData(AiAction.Translate, AiEffort.Low)]
    [InlineData(AiAction.ExtractTodos, AiEffort.Low)]
    [InlineData(AiAction.SuggestSubject, AiEffort.Low)]
    [InlineData(AiAction.NaturalLanguageSearch, AiEffort.Low)]
    [InlineData(AiAction.SmartTriage, AiEffort.Low)]
    [InlineData(AiAction.SuggestReplies, AiEffort.Medium)]
    [InlineData(AiAction.AskThread, AiEffort.Medium)]
    [InlineData(AiAction.Draft, AiEffort.Medium)]
    [InlineData(AiAction.Rewrite, AiEffort.Medium)]
    [InlineData(AiAction.AskMailbox, AiEffort.Medium)]
    [InlineData(AiAction.DailyBriefing, AiEffort.Medium)]
    [InlineData(AiAction.CustomAction, AiEffort.Medium)]
    public void Every_action_has_the_default_effort(AiAction action, AiEffort effort)
    {
        Assert.Equal(effort, AiActions.DefaultEffort(action));
        Assert.Equal(effort, AiSettings.Default.EffortFor(action));
    }

    [Fact]
    public void All_thirteen_actions_are_enumerated()
    {
        Assert.Equal(13, AiActions.All.Count);
    }

    [Fact]
    public void The_model_of_an_action_is_the_chosen_then_the_configured_then_the_default()
    {
        AiSettings settings = Configured() with
        {
            Actions = [new AiActionSettings(AiAction.Summarize, ForSummary, AiEffort.High)],
        };

        Assert.Equal(Chosen, settings.ModelFor(AiAction.Summarize, Chosen)!.Id);
        Assert.Equal(ForSummary, settings.ModelFor(AiAction.Summarize)!.Id);
        Assert.Equal(Default, settings.ModelFor(AiAction.Translate)!.Id);
        Assert.Equal(AiEffort.High, settings.EffortFor(AiAction.Summarize));
        Assert.Null(settings.ModelFor(AiAction.Summarize, new AiModelProfileId("missing")));
    }

    [Fact]
    public void Smart_triage_uses_its_own_model_then_the_bulk_model_then_the_default()
    {
        AiSettings settings = Configured() with { BulkModel = Bulk };

        Assert.Equal(Bulk, settings.ModelFor(AiAction.SmartTriage)!.Id);
        Assert.Equal(Default, settings.ModelFor(AiAction.DailyBriefing)!.Id);
        Assert.Equal(
            ForSummary,
            (settings with { Actions = [new AiActionSettings(AiAction.SmartTriage, ForSummary, AiEffort.Low)] }).ModelFor(AiAction.SmartTriage)!.Id);
    }

    [Fact]
    public void Ai_is_configured_only_with_a_default_model_whose_provider_exists()
    {
        Assert.False(AiSettings.Default.IsConfigured);
        Assert.True(Configured().IsConfigured);
        Assert.False((Configured() with { Providers = [] }).IsConfigured);
        Assert.False((Configured() with { DefaultModel = null }).IsConfigured);
    }

    [Fact]
    public void A_key_is_bound_only_to_the_origin_it_was_saved_for()
    {
        SecretId key = SecretId.New();
        AiProviderSettings provider = Remote("https://api.example.com/v1") with { ApiKey = key, KeyOrigin = "https://api.example.com" };

        Assert.Equal(AiKeyState.Bound, provider.KeyState);
        Assert.Equal(AiKeyState.Bound, (provider with { BaseAddress = "https://api.example.com/v2" }).KeyState);
        Assert.Equal(AiKeyState.NeedsConfirmation, (provider with { BaseAddress = "https://other.example.com/v1" }).KeyState);
        Assert.Equal(AiKeyState.NeedsConfirmation, (provider with { BaseAddress = "https://api.example.com:8443/v1" }).KeyState);
        Assert.Equal(AiKeyState.None, (provider with { ApiKey = null }).KeyState);
    }

    [Fact]
    public void Consent_is_valid_only_for_the_origin_and_key_it_was_given_for()
    {
        SecretId key = SecretId.New();
        AiProviderSettings provider = Remote("https://api.example.com/v1") with
        {
            ApiKey = key,
            KeyOrigin = "https://api.example.com",
            Consent = new AiConsentRecord("https://api.example.com", key, DateTimeOffset.UnixEpoch),
        };

        Assert.True(provider.HasValidConsent);
        Assert.False((provider with { BaseAddress = "https://other.example.com/v1" }).HasValidConsent);
        Assert.False((provider with { ApiKey = SecretId.New() }).HasValidConsent);
        Assert.False((provider with { ApiKey = null }).HasValidConsent);
        Assert.False((provider with { Consent = null }).HasValidConsent);
    }

    private static AiSettings Configured() => new()
    {
        Providers = [Remote("https://api.example.com/v1")],
        Models = [Profile(Default), Profile(Chosen), Profile(ForSummary), Profile(Bulk)],
        DefaultModel = Default,
    };

    private static AiProviderSettings Remote(string address) => new()
    {
        Id = Provider,
        Kind = AiProviderKind.OpenAiCompatible,
        Name = "Example",
        BaseAddress = address,
    };

    private static AiModelProfile Profile(AiModelProfileId id) => new()
    {
        Id = id,
        Provider = Provider,
        ModelId = "model-" + id.Value,
        DisplayName = id.Value,
        ContextWindow = 8192,
        MaxOutputTokens = 1024,
    };
}
