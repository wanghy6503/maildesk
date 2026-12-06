using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;

namespace MailDesk.Core.Tests.Ai;

public sealed class AiCustomActionTests
{
    private static readonly AiCustomActionDraft Valid = new("List decisions", "List every decision in the data.", AiCustomActionScopes.Thread, AiCustomActionOutput.Text);

    public static TheoryData<AiCustomActionDraft, AiCustomActionProblems> Drafts => new()
    {
        { Valid, AiCustomActionProblems.None },
        { Valid with { Name = "  " }, AiCustomActionProblems.NameRequired },
        { Valid with { Name = new string('n', AiCustomActionRules.MaxNameLength) }, AiCustomActionProblems.None },
        { Valid with { Name = new string('n', AiCustomActionRules.MaxNameLength + 1) }, AiCustomActionProblems.NameTooLong },
        { Valid with { Name = "  " + new string('n', AiCustomActionRules.MaxNameLength) + "  " }, AiCustomActionProblems.None },
        { Valid with { Instructions = "\r\n \t" }, AiCustomActionProblems.InstructionsRequired },
        { Valid with { Instructions = new string('i', AiCustomActionRules.MaxInstructionsLength) }, AiCustomActionProblems.None },
        { Valid with { Instructions = new string('i', AiCustomActionRules.MaxInstructionsLength + 1) }, AiCustomActionProblems.InstructionsTooLong },
        { Valid with { Scopes = AiCustomActionScopes.None }, AiCustomActionProblems.ScopeRequired },
        { Valid with { Scopes = (AiCustomActionScopes)64 }, AiCustomActionProblems.ScopeRequired },
        { Valid with { Output = (AiCustomActionOutput)9 }, AiCustomActionProblems.ScopeRequired },
        { new AiCustomActionDraft("", "", AiCustomActionScopes.None, AiCustomActionOutput.Text), AiCustomActionProblems.NameRequired | AiCustomActionProblems.InstructionsRequired | AiCustomActionProblems.ScopeRequired },
    };

    [Theory]
    [MemberData(nameof(Drafts))]
    public void Name_and_instructions_are_required_within_their_limits_and_at_least_one_scope_is_chosen(AiCustomActionDraft draft, AiCustomActionProblems expected) =>
        Assert.Equal(expected, AiCustomActionRules.Validate(draft));

    [Fact]
    public void Building_normalizes_the_name_and_the_line_endings_of_the_instructions()
    {
        AiCustomAction action = AiCustomActionRules.Build(AiSettings.Default, Valid with { Name = "  Decisions ", Instructions = "\r\n Line one\r\nLine two \n" }, new AiCustomActionId("a"), 1);

        Assert.Equal("Decisions", action.Name);
        Assert.Equal("Line one\nLine two", action.Instructions);
        Assert.Equal(1, action.Version);
    }

    [Fact]
    public void Building_rejects_invalid_content_and_a_model_that_does_not_exist()
    {
        Assert.Throws<ArgumentException>(() => AiCustomActionRules.Build(AiSettings.Default, Valid with { Name = "" }, new AiCustomActionId("a"), 1));
        Assert.Throws<ArgumentException>(() => AiCustomActionRules.Build(AiSettings.Default, Valid with { Model = new AiModelProfileId("missing") }, new AiCustomActionId("a"), 1));
    }

    [Fact]
    public void Only_a_real_change_increments_the_version()
    {
        AiCustomAction action = AiCustomActionRules.Build(AiSettings.Default, Valid, new AiCustomActionId("a"), 1);

        Assert.Same(action, AiCustomActionRules.Update(AiSettings.Default, action, Valid with { Name = " List decisions " }));
        Assert.Equal(2, AiCustomActionRules.Update(AiSettings.Default, action, Valid with { Instructions = "Something else." }).Version);
        Assert.Equal(2, AiCustomActionRules.Update(AiSettings.Default, action, Valid with { Scopes = AiCustomActionScopes.Thread | AiCustomActionScopes.Draft }).Version);
        Assert.Equal(2, AiCustomActionRules.Update(AiSettings.Default, action, Valid with { Output = AiCustomActionOutput.ReplySuggestions }).Version);
    }

    [Theory]
    [InlineData(AiCustomActionScopes.Message, true)]
    [InlineData(AiCustomActionScopes.Thread, true)]
    [InlineData(AiCustomActionScopes.Selection, false)]
    [InlineData(AiCustomActionScopes.Draft, false)]
    [InlineData(AiCustomActionScopes.None, false)]
    public void An_action_applies_only_to_the_scopes_it_lists(AiCustomActionScopes scope, bool applies)
    {
        AiCustomAction action = Action("a", AiCustomActionScopes.Message | AiCustomActionScopes.Thread);

        Assert.Equal(applies, action.AppliesTo(scope));
    }

    [Fact]
    public void The_settings_list_the_actions_of_a_scope_in_their_order()
    {
        AiSettings settings = AiSettings.Default with
        {
            CustomActions = [Action("a", AiCustomActionScopes.Thread), Action("b", AiCustomActionScopes.Draft), Action("c", AiCustomActionScopes.Thread | AiCustomActionScopes.Draft)],
        };

        Assert.Equal(["a", "c"], settings.CustomActionsFor(AiCustomActionScopes.Thread).Select(action => action.Id.Value));
        Assert.Equal(["b", "c"], settings.CustomActionsFor(AiCustomActionScopes.Draft).Select(action => action.Id.Value));
        Assert.Empty(settings.CustomActionsFor(AiCustomActionScopes.Selection));
        Assert.Equal("b", settings.FindCustomAction(new AiCustomActionId("b"))!.Id.Value);
    }

    [Theory]
    [InlineData(0, 0, "a,b,c")]
    [InlineData(0, 2, "b,c,a")]
    [InlineData(2, 0, "c,a,b")]
    [InlineData(1, 99, "a,c,b")]
    [InlineData(1, -5, "b,a,c")]
    public void Moving_keeps_the_order_of_the_others(int from, int to, string expected)
    {
        IReadOnlyList<AiCustomAction> actions = [Action("a", AiCustomActionScopes.Thread), Action("b", AiCustomActionScopes.Thread), Action("c", AiCustomActionScopes.Thread)];

        IReadOnlyList<AiCustomAction> moved = AiCustomActionRules.Move(actions, actions[from].Id, to);

        Assert.Equal(expected, string.Join(',', moved.Select(action => action.Id.Value)));
        Assert.Throws<KeyNotFoundException>(() => AiCustomActionRules.Move(actions, new AiCustomActionId("missing"), 0));
    }

    [Fact]
    public void Removing_a_model_profile_returns_its_actions_to_the_default_and_increments_their_version()
    {
        var removed = new AiModelProfileId("removed");
        AiCustomAction pointing = Action("a", AiCustomActionScopes.Thread) with { Model = removed };
        AiCustomAction other = Action("b", AiCustomActionScopes.Thread) with { Model = new AiModelProfileId("kept") };

        IReadOnlyList<AiCustomAction> result = AiCustomActionRules.WithoutModels([pointing, other], new HashSet<AiModelProfileId> { removed });

        Assert.Null(result[0].Model);
        Assert.Equal(2, result[0].Version);
        Assert.Same(other, result[1]);
    }

    [Theory]
    [InlineData(AiReadingScopeKind.Message, AiCustomActionScopes.Message)]
    [InlineData(AiReadingScopeKind.Thread, AiCustomActionScopes.Thread)]
    [InlineData(AiReadingScopeKind.Selection, AiCustomActionScopes.Selection)]
    public void Reading_scopes_map_to_custom_action_scopes(AiReadingScopeKind kind, AiCustomActionScopes expected) =>
        Assert.Equal(expected, AiCustomActionRules.ScopeOf(kind));

    [Fact]
    public void Custom_actions_survive_a_json_round_trip()
    {
        AiSettings settings = AiSettings.Default with
        {
            CustomActions = [Action("a", AiCustomActionScopes.Message | AiCustomActionScopes.Draft) with { Output = AiCustomActionOutput.ReplySuggestions, Model = new AiModelProfileId("m"), Version = 3 }],
        };
        var options = new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };

        string json = System.Text.Json.JsonSerializer.Serialize(settings, options);
        AiSettings read = System.Text.Json.JsonSerializer.Deserialize<AiSettings>(json, options)!;

        Assert.Equal(settings.CustomActions.Single(), read.CustomActions.Single());
        Assert.Contains("\"Message, Draft\"", json, StringComparison.Ordinal);
        Assert.Contains("\"ReplySuggestions\"", json, StringComparison.Ordinal);
        Assert.Empty(System.Text.Json.JsonSerializer.Deserialize<AiSettings>("{}", options)!.CustomActions);
    }

    private static AiCustomAction Action(string id, AiCustomActionScopes scopes) => new()
    {
        Id = new AiCustomActionId(id),
        Name = "Action " + id,
        Instructions = "Do " + id + ".",
        Scopes = scopes,
    };
}
