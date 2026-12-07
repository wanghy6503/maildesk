using MailDesk.Core.Ai;
using MailDesk.Infrastructure.Ai.Settings;
using MailDesk.Infrastructure.Settings;
using MailDesk.Infrastructure.Tests.Conversion;
using MailDesk.Infrastructure.Tests.OAuth;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Ai.Custom;

/// <summary>設定服務中的自訂動作：新增、修改與版本、刪除、排序、模型設定檔被刪除、變更通知與保存。</summary>
public sealed class AiCustomActionSettingsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    private static readonly AiCustomActionDraft Decisions = new("  Decisions ", "List every decision.\r\nSay who made it.", AiCustomActionScopes.Thread | AiCustomActionScopes.Message, AiCustomActionOutput.Text);

    private readonly MemorySettingsStore _store = new();
    private readonly AiSettingsService _service;

    public AiCustomActionSettingsTests()
    {
        _service = new AiSettingsService(_store, new InMemorySecretStore(), new AiTestClock(Now), NullLogger<AiSettingsService>.Instance);
    }

    [Fact]
    public void A_new_custom_action_is_normalized_saved_at_the_end_with_version_one_and_announced()
    {
        var received = new List<AiSettings>();
        _service.Changed += (_, args) => received.Add(args.Settings);

        AiCustomAction first = _service.AddCustomAction(Decisions);
        AiCustomAction second = _service.AddCustomAction(Decisions with { Name = "Replies", Output = AiCustomActionOutput.ReplySuggestions });

        Assert.Equal("Decisions", first.Name);
        Assert.Equal("List every decision.\nSay who made it.", first.Instructions);
        Assert.Equal(1, first.Version);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal([first.Id, second.Id], _service.Current.CustomActions.Select(action => action.Id));
        Assert.Equal(2, received.Count);
        Assert.Same(_service.Current, received[^1]);
        Assert.Equal(2, _store.Writes);
    }

    [Fact]
    public void Every_real_change_increments_the_version_and_an_identical_update_changes_nothing()
    {
        AiCustomAction action = _service.AddCustomAction(Decisions);
        int writes = _store.Writes;
        int changes = 0;
        _service.Changed += (_, _) => changes++;

        Assert.Equal(1, _service.UpdateCustomAction(action.Id, Decisions with { Name = "Decisions" }).Version);
        Assert.Equal(writes, _store.Writes);
        Assert.Equal(0, changes);
        Assert.Equal(2, _service.UpdateCustomAction(action.Id, Decisions with { Instructions = "List the open questions." }).Version);
        Assert.Equal(3, _service.UpdateCustomAction(action.Id, Decisions with { Instructions = "List the open questions.", Scopes = AiCustomActionScopes.Draft }).Version);
        Assert.Equal(3, _service.Current.FindCustomAction(action.Id)!.Version);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Invalid_content_unknown_models_and_unknown_actions_are_rejected_without_saving()
    {
        AiCustomAction action = _service.AddCustomAction(Decisions);
        int writes = _store.Writes;

        Assert.Throws<ArgumentException>(() => _service.AddCustomAction(Decisions with { Name = " " }));
        Assert.Throws<ArgumentException>(() => _service.AddCustomAction(Decisions with { Instructions = new string('x', AiCustomActionRules.MaxInstructionsLength + 1) }));
        Assert.Throws<ArgumentException>(() => _service.AddCustomAction(Decisions with { Scopes = AiCustomActionScopes.None }));
        Assert.Throws<ArgumentException>(() => _service.AddCustomAction(Decisions with { Model = new AiModelProfileId("missing") }));
        Assert.Throws<ArgumentException>(() => _service.UpdateCustomAction(action.Id, Decisions with { Name = new string('n', AiCustomActionRules.MaxNameLength + 1) }));
        Assert.Throws<KeyNotFoundException>(() => _service.UpdateCustomAction(new AiCustomActionId("missing"), Decisions));
        Assert.Throws<KeyNotFoundException>(() => _service.RemoveCustomAction(new AiCustomActionId("missing")));
        Assert.Throws<KeyNotFoundException>(() => _service.MoveCustomAction(new AiCustomActionId("missing"), 0));
        Assert.Equal(writes, _store.Writes);
        Assert.Equal([action], _service.Current.CustomActions);
    }

    [Fact]
    public void Removing_and_moving_change_the_list_and_moving_to_the_same_place_saves_nothing()
    {
        AiCustomAction a = _service.AddCustomAction(Decisions with { Name = "A" });
        AiCustomAction b = _service.AddCustomAction(Decisions with { Name = "B" });
        AiCustomAction c = _service.AddCustomAction(Decisions with { Name = "C" });

        _service.MoveCustomAction(c.Id, 0);
        Assert.Equal(["C", "A", "B"], _service.Current.CustomActions.Select(action => action.Name));
        int writes = _store.Writes;
        _service.MoveCustomAction(c.Id, 0);
        Assert.Equal(writes, _store.Writes);
        _service.MoveCustomAction(a.Id, 10);
        Assert.Equal(["C", "B", "A"], _service.Current.CustomActions.Select(action => action.Name));

        _service.RemoveCustomAction(b.Id);
        Assert.Equal(["C", "A"], _service.Current.CustomActions.Select(action => action.Name));
        Assert.Null(_service.Current.FindCustomAction(b.Id));
    }

    [Fact]
    public void Removing_a_model_profile_returns_the_actions_that_use_it_to_the_default()
    {
        AiProviderSettings provider = _service.AddProvider(AiProviderKind.OpenAiCompatible, "Local", "http://127.0.0.1:11434/v1", null);
        AiModelProfile kept = _service.AddModel(Model(provider.Id, "kept"));
        AiModelProfile removed = _service.AddModel(Model(provider.Id, "removed"));
        AiCustomAction pointing = _service.AddCustomAction(Decisions with { Model = removed.Id });
        AiCustomAction other = _service.AddCustomAction(Decisions with { Model = kept.Id });

        _service.RemoveModel(removed.Id);

        AiCustomAction after = _service.Current.FindCustomAction(pointing.Id)!;
        Assert.Null(after.Model);
        Assert.Equal(2, after.Version);
        Assert.Equal(other, _service.Current.FindCustomAction(other.Id));

        _service.RemoveProvider(provider.Id);
        Assert.All(_service.Current.CustomActions, action => Assert.Null(action.Model));
        Assert.Equal(2, _service.Current.CustomActions.Count);
    }

    [Fact]
    public void Custom_actions_survive_a_round_trip_through_the_settings_file()
    {
        string directory = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "settings.json");
            var service = new AiSettingsService(JsonSettingsStore.Open(path, TimeProvider.System, NullLogger.Instance), new InMemorySecretStore(), new AiTestClock(Now), NullLogger<AiSettingsService>.Instance);
            AiProviderSettings provider = service.AddProvider(AiProviderKind.OpenAiCompatible, "Local", "http://127.0.0.1:11434/v1", null);
            AiModelProfile model = service.AddModel(Model(provider.Id, "local"));
            AiCustomAction action = service.AddCustomAction(Decisions with { Output = AiCustomActionOutput.ReplySuggestions, Model = model.Id, Scopes = AiCustomActionScopes.Selection | AiCustomActionScopes.Draft });
            service.UpdateCustomAction(action.Id, Decisions with { Output = AiCustomActionOutput.ReplySuggestions, Model = model.Id, Scopes = AiCustomActionScopes.Selection | AiCustomActionScopes.Draft, Name = "Renamed" });

            string json = File.ReadAllText(path);
            var reloaded = new AiSettingsService(JsonSettingsStore.Open(path, TimeProvider.System, NullLogger.Instance), new InMemorySecretStore(), new AiTestClock(Now), NullLogger<AiSettingsService>.Instance);

            Assert.Equal(service.Current.CustomActions.Single(), reloaded.Current.CustomActions.Single());
            Assert.Equal(2, reloaded.Current.CustomActions.Single().Version);
            Assert.Contains("\"customActions\"", json, StringComparison.Ordinal);
            Assert.Contains("\"Selection, Draft\"", json, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static AiModelProfileDraft Model(AiProviderId provider, string id) =>
        new(provider, id, id, ContextWindow: 8192, MaxOutputTokens: 1024, Capabilities: AiModelCapabilities.Streaming);
}
