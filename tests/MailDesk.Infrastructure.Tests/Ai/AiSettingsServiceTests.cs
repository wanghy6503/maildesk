using MailDesk.Core.Accounts;
using MailDesk.Core.Ai;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Ai.Settings;
using MailDesk.Infrastructure.Settings;
using MailDesk.Infrastructure.Tests.Conversion;
using MailDesk.Infrastructure.Tests.OAuth;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Ai;

/// <summary>設定服務：網址的正規化、金鑰與同意綁定端點的來源、模型設定檔的版本、刪除供應者與保存。</summary>
public sealed class AiSettingsServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    private readonly MemorySettingsStore _store = new();
    private readonly InMemorySecretStore _secrets = new();
    private readonly AiSettingsService _service;

    public AiSettingsServiceTests()
    {
        _service = new AiSettingsService(_store, _secrets, new AiTestClock(Now), NullLogger<AiSettingsService>.Instance);
    }

    [Fact]
    public void A_new_provider_saves_the_normalized_address_and_binds_its_key_to_the_origin()
    {
        AiProviderSettings provider = _service.AddProvider(AiProviderKind.OpenAiCompatible, "  Example  ", "https://API.example.com/v1/", "  sk-abc  ");

        Assert.Equal("Example", provider.Name);
        Assert.Equal("https://api.example.com/v1", provider.BaseAddress);
        Assert.Equal("https://api.example.com", provider.KeyOrigin);
        Assert.Equal(AiKeyState.Bound, provider.KeyState);
        Assert.Equal("sk-abc", _secrets.ValueOf(provider.ApiKey!.Value));
        Assert.False(provider.HasValidConsent);
        Assert.Same(provider, _service.Current.FindProvider(provider.Id));
        Assert.Equal(1, _store.Writes);
    }

    [Fact]
    public void A_local_provider_needs_no_key()
    {
        AiProviderSettings provider = _service.AddProvider(AiProviderKind.OpenAiCompatible, "Ollama", "http://127.0.0.1:11434/v1", apiKey: "  ");

        Assert.Null(provider.ApiKey);
        Assert.Equal(AiKeyState.None, provider.KeyState);
        Assert.True(provider.IsLocal);
        Assert.Empty(_secrets.Values);
    }

    [Theory]
    [InlineData("http://api.example.com/v1", AiEndpointAddressError.InsecureRemote)]
    [InlineData("https://user:pw@api.example.com", AiEndpointAddressError.UserInfo)]
    [InlineData("https://api.example.com/v1?k=1", AiEndpointAddressError.Query)]
    public void A_rejected_address_saves_nothing_and_creates_no_secret(string address, AiEndpointAddressError error)
    {
        AiEndpointAddressException exception = Assert.Throws<AiEndpointAddressException>(() => _service.AddProvider(AiProviderKind.OpenAiCompatible, "Example", address, "sk-abc"));

        Assert.Equal(error, exception.Error);
        Assert.Empty(_service.Current.Providers);
        Assert.Empty(_secrets.Values);
        Assert.Equal(0, _store.Writes);
    }

    [Fact]
    public void Changing_the_origin_stops_the_key_and_the_consent_until_the_user_confirms_or_reenters()
    {
        AiProviderSettings provider = _service.AddProvider(AiProviderKind.OpenAiCompatible, "Example", "https://api.example.com/v1", "sk-old");
        _service.GrantConsent(provider.Id);
        SecretId oldKey = provider.ApiKey!.Value;

        AiProviderSettings samePath = _service.UpdateProvider(provider.Id, "Example", "https://api.example.com/v2", confirmEachSend: false);
        Assert.Equal(AiKeyState.Bound, samePath.KeyState);
        Assert.True(samePath.HasValidConsent);

        AiProviderSettings moved = _service.UpdateProvider(provider.Id, "Example", "https://other.example.net/v1", confirmEachSend: false);
        Assert.Equal(AiKeyState.NeedsConfirmation, moved.KeyState);
        Assert.False(moved.HasValidConsent);
        Assert.Equal(oldKey, moved.ApiKey);

        _service.ConfirmKeyForEndpoint(provider.Id);
        AiProviderSettings confirmed = _service.Current.FindProvider(provider.Id)!;
        Assert.Equal(AiKeyState.Bound, confirmed.KeyState);
        Assert.Equal("https://other.example.net", confirmed.KeyOrigin);
        Assert.False(confirmed.HasValidConsent);
        Assert.Equal(oldKey, confirmed.ApiKey);
    }

    [Fact]
    public void A_new_key_is_a_new_secret_the_old_one_is_deleted_and_the_consent_lapses()
    {
        AiProviderSettings provider = _service.AddProvider(AiProviderKind.Anthropic, "Claude", "https://api.anthropic.com", "sk-old");
        _service.GrantConsent(provider.Id);
        SecretId oldKey = provider.ApiKey!.Value;

        _service.SetApiKey(provider.Id, "sk-new");

        AiProviderSettings updated = _service.Current.FindProvider(provider.Id)!;
        Assert.NotEqual(oldKey, updated.ApiKey);
        Assert.Equal("sk-new", _secrets.ValueOf(updated.ApiKey!.Value));
        Assert.Null(_secrets.ValueOf(oldKey));
        Assert.False(updated.HasValidConsent);
        Assert.Equal(AiKeyState.Bound, updated.KeyState);

        _service.RemoveApiKey(provider.Id);
        Assert.Null(_service.Current.FindProvider(provider.Id)!.ApiKey);
        Assert.Empty(_secrets.Values);
    }

    [Fact]
    public void Re_entering_the_key_after_an_origin_change_binds_it_to_the_new_origin()
    {
        AiProviderSettings provider = _service.AddProvider(AiProviderKind.OpenAiCompatible, "Example", "https://api.example.com/v1", "sk-old");
        _service.UpdateProvider(provider.Id, "Example", "https://other.example.net/v1", confirmEachSend: false);

        _service.SetApiKey(provider.Id, "sk-other");

        AiProviderSettings updated = _service.Current.FindProvider(provider.Id)!;
        Assert.Equal("https://other.example.net", updated.KeyOrigin);
        Assert.Equal(AiKeyState.Bound, updated.KeyState);
        Assert.Equal(["sk-other"], _secrets.Values.Values);
    }

    [Fact]
    public void Consent_records_the_origin_key_and_time_and_can_be_revoked()
    {
        AiProviderSettings provider = _service.AddProvider(AiProviderKind.OpenAiCompatible, "Example", "https://api.example.com/v1", "sk-abc");

        _service.GrantConsent(provider.Id);
        AiConsentRecord consent = _service.Current.FindProvider(provider.Id)!.Consent!;
        Assert.Equal(new AiConsentRecord("https://api.example.com", provider.ApiKey, Now), consent);

        _service.RevokeConsent(provider.Id);
        Assert.Null(_service.Current.FindProvider(provider.Id)!.Consent);
    }

    [Fact]
    public void Removing_a_provider_deletes_its_key_its_models_and_every_reference_to_them()
    {
        AiProviderSettings keep = _service.AddProvider(AiProviderKind.OpenAiCompatible, "Keep", "http://127.0.0.1:11434/v1", null);
        AiProviderSettings remove = _service.AddProvider(AiProviderKind.OpenAiCompatible, "Remove", "https://api.example.com/v1", "sk-abc");
        AiModelProfile kept = _service.AddModel(Draft(keep.Id));
        AiModelProfile removed = _service.AddModel(Draft(remove.Id));
        _service.SetDefaultModel(removed.Id);
        _service.SetBulkModel(removed.Id);
        _service.SetAction(AiAction.Translate, removed.Id, AiEffort.High);
        _service.SetAction(AiAction.Summarize, kept.Id, AiEffort.Low);

        _service.RemoveProvider(remove.Id);

        AiSettings settings = _service.Current;
        Assert.Equal([keep.Id], settings.Providers.Select(p => p.Id));
        Assert.Equal([kept.Id], settings.Models.Select(m => m.Id));
        Assert.Null(settings.DefaultModel);
        Assert.Null(settings.BulkModel);
        Assert.Null(settings.Actions.Single(a => a.Action == AiAction.Translate).Model);
        Assert.Equal(AiEffort.High, settings.EffortFor(AiAction.Translate));
        Assert.Equal(kept.Id, settings.Actions.Single(a => a.Action == AiAction.Summarize).Model);
        Assert.Empty(_secrets.Values);
    }

    [Fact]
    public void Every_real_change_to_a_model_profile_increments_its_version_and_an_identical_update_does_not()
    {
        AiProviderSettings provider = _service.AddProvider(AiProviderKind.OpenAiCompatible, "Local", "http://127.0.0.1:11434/v1", null);
        AiModelProfile profile = _service.AddModel(Draft(provider.Id));
        Assert.Equal(1, profile.Version);

        Assert.Equal(1, _service.UpdateModel(profile.Id, Draft(provider.Id)).Version);
        Assert.Equal(2, _service.UpdateModel(profile.Id, Draft(provider.Id) with { MaxOutputTokens = 512 }).Version);
        Assert.Equal(3, _service.UpdateModel(profile.Id, Draft(provider.Id) with { MaxOutputTokens = 512, DisplayName = "Renamed" }).Version);
        Assert.Equal(4, _service.UpdateModel(profile.Id, Draft(provider.Id) with { MaxOutputTokens = 512, DisplayName = "Renamed", InputPricePerMillion = 1m, OutputPricePerMillion = 2m }).Version);
        Assert.Equal(4, _service.Current.FindModel(profile.Id)!.Version);
    }

    [Fact]
    public void Openai_compatible_profiles_never_declare_effort_or_refusal_fallback()
    {
        AiProviderSettings openAi = _service.AddProvider(AiProviderKind.OpenAiCompatible, "Local", "http://127.0.0.1:11434/v1", null);
        AiProviderSettings claude = _service.AddProvider(AiProviderKind.Anthropic, "Claude", "https://api.anthropic.com", "sk-abc");

        AiModelProfile compatible = _service.AddModel(Draft(openAi.Id) with { SupportsEffort = true, RefusalFallback = true });
        AiModelProfile anthropic = _service.AddModel(Draft(claude.Id) with { SupportsEffort = true, RefusalFallback = true });

        Assert.False(compatible.SupportsEffort);
        Assert.False(compatible.RefusalFallback);
        Assert.True(anthropic.SupportsEffort);
        Assert.True(anthropic.RefusalFallback);
    }

    [Fact]
    public void Invalid_model_drafts_are_rejected()
    {
        AiProviderSettings provider = _service.AddProvider(AiProviderKind.OpenAiCompatible, "Local", "http://127.0.0.1:11434/v1", null);
        AiModelProfileDraft valid = Draft(provider.Id);

        Assert.Throws<ArgumentException>(() => _service.AddModel(valid with { ModelId = "  " }));
        Assert.Throws<ArgumentException>(() => _service.AddModel(valid with { ContextWindow = 0 }));
        Assert.Throws<ArgumentException>(() => _service.AddModel(valid with { MaxOutputTokens = 9000 }));
        Assert.Throws<ArgumentException>(() => _service.AddModel(valid with { InputPricePerMillion = 1m }));
        Assert.Throws<ArgumentException>(() => _service.AddModel(valid with { InputPricePerMillion = -1m, OutputPricePerMillion = 1m }));
        Assert.Throws<ArgumentException>(() => _service.AddModel(valid with { Provider = new AiProviderId("missing") }));
        Assert.Empty(_service.Current.Models);
    }

    [Fact]
    public void Unknown_identifiers_and_negative_budgets_are_rejected()
    {
        Assert.Throws<KeyNotFoundException>(() => _service.RemoveProvider(new AiProviderId("missing")));
        Assert.Throws<KeyNotFoundException>(() => _service.SetDefaultModel(new AiModelProfileId("missing")));
        Assert.Throws<KeyNotFoundException>(() => _service.SetApiKey(new AiProviderId("missing"), "sk"));
        Assert.Throws<ArgumentOutOfRangeException>(() => _service.SetBudget(new AiBudgetSettings { DailyCostLimit = -1m }));
        Assert.Empty(_secrets.Values);
    }

    [Fact]
    public void Changes_raise_the_event_with_the_new_settings()
    {
        var received = new List<AiSettings>();
        _service.Changed += (_, args) => received.Add(args.Settings);

        _service.SetBudget(new AiBudgetSettings { DailyTokenLimit = 1000 });
        _service.SetFeatures(new AiFeatureSettings { ReadingCard = false, SuppressedTranslationLanguages = ["en", " EN ", "", "ja"] });

        Assert.Equal(2, received.Count);
        Assert.Same(_service.Current, received[^1]);
        Assert.Equal(["en", "ja"], _service.Current.Features.SuppressedTranslationLanguages);
        Assert.False(_service.Current.Features.ReadingCard);
    }

    [Fact]
    public void A_failed_save_keeps_the_settings_and_deletes_the_secret_it_created()
    {
        var failing = new FailingSettingsStore();
        var service = new AiSettingsService(failing, _secrets, new AiTestClock(Now), NullLogger<AiSettingsService>.Instance);

        Assert.Throws<IOException>(() => service.AddProvider(AiProviderKind.OpenAiCompatible, "Example", "https://api.example.com/v1", "sk-abc"));

        Assert.Empty(service.Current.Providers);
        Assert.Empty(_secrets.Values);
    }

    [Fact]
    public void Settings_survive_a_round_trip_through_the_settings_file()
    {
        string directory = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "settings.json");
            JsonSettingsStore file = JsonSettingsStore.Open(path, TimeProvider.System, NullLogger.Instance);
            var service = new AiSettingsService(file, _secrets, new AiTestClock(Now), NullLogger<AiSettingsService>.Instance);
            AiProviderSettings provider = service.AddProvider(AiProviderKind.Anthropic, "Claude", "https://api.anthropic.com", "sk-abc");
            service.GrantConsent(provider.Id);
            AiModelProfile profile = service.AddModel(Draft(provider.Id) with
            {
                Capabilities = AiModelCapabilities.Streaming | AiModelCapabilities.ToolUse,
                TokenLimitField = AiTokenLimitField.MaxCompletionTokens,
                SupportsEffort = true,
                InputPricePerMillion = 4.00m,
                OutputPricePerMillion = 20.00m,
            });
            service.SetDefaultModel(profile.Id);
            service.SetAction(AiAction.Rewrite, profile.Id, AiEffort.ExtraHigh);
            service.SetBudget(new AiBudgetSettings { MonthlyCostLimit = 12.5m, DailyTokenLimit = 100_000 });

            string json = File.ReadAllText(path);
            var reloaded = new AiSettingsService(JsonSettingsStore.Open(path, TimeProvider.System, NullLogger.Instance), _secrets, new AiTestClock(Now), NullLogger<AiSettingsService>.Instance);

            AiSettings settings = reloaded.Current;
            Assert.Equal(service.Current.Providers.Single(), settings.Providers.Single());
            Assert.Equal(service.Current.Models.Single(), settings.Models.Single());
            Assert.Equal(profile.Id, settings.DefaultModel);
            Assert.Equal(AiEffort.ExtraHigh, settings.EffortFor(AiAction.Rewrite));
            Assert.Equal(12.5m, settings.Budget.MonthlyCostLimit);
            Assert.True(settings.IsConfigured);
            Assert.Contains("\"Anthropic\"", json, StringComparison.Ordinal);
            Assert.Contains("Streaming, ToolUse", json, StringComparison.Ordinal);
            Assert.DoesNotContain("sk-abc", json, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task The_secret_reference_source_lists_the_ai_keys_even_when_the_section_cannot_be_read()
    {
        AiProviderSettings provider = _service.AddProvider(AiProviderKind.OpenAiCompatible, "Example", "https://api.example.com/v1", "sk-abc");
        var source = new AiSettingsSecretSource(_store);

        Assert.Contains(provider.ApiKey!.Value, await source.ListReferencedSecretsAsync(TestContext.Current.CancellationToken));

        SecretId orphanCandidate = SecretId.New();
        _store.Put(AiSettings.SectionName, $$"""{"providers":[{"id":5,"apiKey":"{{orphanCandidate.Value}}","kind":"Unknown"}]}""");
        Assert.Equal(AiSettings.Default.Providers, new AiSettingsService(_store, _secrets, new AiTestClock(Now), NullLogger<AiSettingsService>.Instance).Current.Providers);
        Assert.Contains(orphanCandidate, await source.ListReferencedSecretsAsync(TestContext.Current.CancellationToken));
    }

    private static AiModelProfileDraft Draft(AiProviderId provider) =>
        new(provider, "model-x", "Model X", ContextWindow: 8192, MaxOutputTokens: 1024, Capabilities: AiModelCapabilities.Streaming);

    private sealed class FailingSettingsStore : ISettingsStore
    {
        public SettingsRecovery? Recovery => null;

        public T Read<T>(string section, T defaultValue) => defaultValue;

        public void Write<T>(string section, T value) => throw new IOException("The settings file is locked.");
    }
}
