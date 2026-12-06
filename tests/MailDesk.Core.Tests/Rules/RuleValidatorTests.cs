using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;

namespace MailDesk.Core.Tests.Rules;

/// <summary>規則內容的檢查：名稱、條件與動作的數量、條件的值、正規表示式在儲存時的驗證，以及動作的目的地。</summary>
public sealed class RuleValidatorTests
{
    private static readonly RuleDefinition Valid = new()
    {
        Name = "Newsletters",
        Conditions = [new RuleCondition(RuleField.From, RuleComparison.Contains, "news")],
        Actions = [new RuleAction(RuleActionKind.MoveToFolder, new FolderId(7)), new RuleAction(RuleActionKind.MarkRead)],
    };

    [Fact]
    public void A_valid_definition_has_no_problems() => Assert.Empty(RuleValidator.Validate(Valid));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_name_is_a_problem(string name) =>
        Assert.Equal([new RuleValidationProblem(RuleValidationError.NameEmpty)], RuleValidator.Validate(Valid with { Name = name }));

    [Fact]
    public void A_rule_needs_at_least_one_condition_and_one_action()
    {
        IReadOnlyList<RuleValidationProblem> problems = RuleValidator.Validate(Valid with { Conditions = [], Actions = [] });

        Assert.Equal(
            [new RuleValidationProblem(RuleValidationError.NoConditions), new RuleValidationProblem(RuleValidationError.NoActions)],
            problems);
    }

    public static TheoryData<RuleCondition, RuleValidationError?> ConditionRows => new()
    {
        { new RuleCondition(RuleField.Subject, RuleComparison.Contains, string.Empty), RuleValidationError.ValueEmpty },
        { new RuleCondition(RuleField.Subject, RuleComparison.Contains, " "), null },
        { RuleCondition.HasAttachment(true), null },
        { RuleCondition.HasAttachment(false), null },
        { new RuleCondition(RuleField.HasAttachment, RuleComparison.EqualTo, "yes"), RuleValidationError.HasAttachmentValueInvalid },
        { new RuleCondition(RuleField.HasAttachment, RuleComparison.Contains, RuleCondition.True), RuleValidationError.HasAttachmentValueInvalid },
        { new RuleCondition(RuleField.Subject, RuleComparison.MatchesRegex, @"^\[(news|digest)\]"), null },
        { new RuleCondition(RuleField.Subject, RuleComparison.MatchesRegex, "([a-z]"), RuleValidationError.RegexInvalid },
        { new RuleCondition(RuleField.Subject, RuleComparison.MatchesRegex, @"(a)\1"), RuleValidationError.RegexInvalid },
        { new RuleCondition(RuleField.Subject, RuleComparison.MatchesRegex, "foo(?=bar)"), RuleValidationError.RegexInvalid },
        { new RuleCondition(RuleField.Subject, RuleComparison.MatchesRegex, "(?<!x)y"), RuleValidationError.RegexInvalid },
    };

    [Theory]
    [MemberData(nameof(ConditionRows))]
    public void Each_condition_is_checked_and_regular_expressions_must_build_on_the_non_backtracking_engine(RuleCondition condition, RuleValidationError? expected)
    {
        IReadOnlyList<RuleValidationProblem> problems = RuleValidator.Validate(Valid with { Conditions = [Valid.Conditions[0], condition] });

        Assert.Equal(expected is { } error ? [new RuleValidationProblem(error, Condition: 1)] : [], problems);
    }

    public static TheoryData<RuleAction, RuleValidationError?> ActionRows => new()
    {
        { new RuleAction(RuleActionKind.MoveToFolder), RuleValidationError.DestinationRequired },
        { new RuleAction(RuleActionKind.AddLabel), RuleValidationError.DestinationRequired },
        { new RuleAction(RuleActionKind.AddLabel, new FolderId(3)), null },
        { new RuleAction(RuleActionKind.Archive, new FolderId(3)), RuleValidationError.DestinationNotAllowed },
        { new RuleAction(RuleActionKind.MoveToTrash), null },
        { new RuleAction(RuleActionKind.Star), null },
    };

    [Theory]
    [MemberData(nameof(ActionRows))]
    public void Moving_and_labelling_need_a_destination_and_other_actions_take_none(RuleAction action, RuleValidationError? expected)
    {
        IReadOnlyList<RuleValidationProblem> problems = RuleValidator.Validate(Valid with { Actions = [action] });

        Assert.Equal(expected is { } error ? [new RuleValidationProblem(error, Action: 0)] : [], problems);
    }

    [Fact]
    public void Throwing_reports_every_problem()
    {
        RuleValidationException exception = Assert.Throws<RuleValidationException>(() => RuleValidator.ThrowIfInvalid(
            Valid with { Name = string.Empty, Conditions = [new RuleCondition(RuleField.Body, RuleComparison.MatchesRegex, "(")] }));

        Assert.Equal([RuleValidationError.NameEmpty, RuleValidationError.RegexInvalid], exception.Problems.Select(p => p.Error));
    }
}
