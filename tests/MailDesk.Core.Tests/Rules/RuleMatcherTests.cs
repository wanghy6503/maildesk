using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;

namespace MailDesk.Core.Tests.Rules;

/// <summary>
/// 依順序比對一個帳號的規則：比對方式、順序、「不再處理後續」、停用的規則、取決於還沒下載的內文的結果，
/// 以及正規表示式逾時或無法建立的規則被當成不符合而且之後略過。
/// </summary>
public sealed class RuleMatcherTests
{
    private static readonly RuleMessage Message = new()
    {
        Subject = "Weekly report",
        From = [new EmailAddress("Alice", "alice@example.com")],
        To = [new EmailAddress(null, "me@example.org")],
        Body = "numbers inside",
    };

    [Fact]
    public void Matching_rules_are_returned_in_order_and_a_rule_that_stops_processing_ends_the_list()
    {
        var matcher = new RuleMatcher(
        [
            Rule(1, 0, From("alice")),
            Rule(2, 1, Subject("nothing")),
            Rule(3, 2, Subject("report"), stop: true),
            Rule(4, 3, From("alice")),
        ]);

        RuleMatchResult result = matcher.Evaluate(Message, bodyDeadlinePassed: false);

        Assert.Equal([new RuleId(1), new RuleId(3)], result.Matched);
        Assert.False(result.NeedsBody);
        Assert.Empty(result.Failures);
    }

    [Fact]
    public void Rules_are_ordered_by_their_order_not_by_the_order_given()
    {
        var matcher = new RuleMatcher([Rule(1, 5, From("alice")), Rule(2, 1, From("alice"), stop: true)]);

        Assert.Equal([new RuleId(2)], matcher.Evaluate(Message, bodyDeadlinePassed: false).Matched);
    }

    [Fact]
    public void A_rule_that_does_not_match_does_not_stop_processing_even_when_it_would()
    {
        var matcher = new RuleMatcher([Rule(1, 0, Subject("invoice"), stop: true), Rule(2, 1, From("alice"))]);

        Assert.Equal([new RuleId(2)], matcher.Evaluate(Message, bodyDeadlinePassed: false).Matched);
    }

    [Fact]
    public void Disabled_rules_are_skipped()
    {
        var matcher = new RuleMatcher([Rule(1, 0, From("alice"), enabled: false), Rule(2, 1, From("alice"))]);

        Assert.Equal([new RuleId(2)], matcher.Evaluate(Message, bodyDeadlinePassed: false).Matched);
        Assert.True(matcher.HasRules);
    }

    [Theory]
    [InlineData(RuleMatchMode.All, true, true, true)]
    [InlineData(RuleMatchMode.All, true, false, false)]
    [InlineData(RuleMatchMode.All, false, false, false)]
    [InlineData(RuleMatchMode.Any, true, false, true)]
    [InlineData(RuleMatchMode.Any, false, true, true)]
    [InlineData(RuleMatchMode.Any, false, false, false)]
    public void The_match_mode_combines_the_conditions(RuleMatchMode mode, bool first, bool second, bool expected)
    {
        var matcher = new RuleMatcher([Rule(1, 0, mode, From(first ? "alice" : "bob"), Subject(second ? "report" : "invoice"))]);

        Assert.Equal(expected, matcher.Evaluate(Message, bodyDeadlinePassed: false).Matched.Count == 1);
    }

    [Fact]
    public void A_result_that_depends_on_a_body_not_yet_downloaded_waits_for_the_body()
    {
        var matcher = new RuleMatcher([Rule(1, 0, From("alice")), Rule(2, 1, From("alice"), Body("numbers"))]);

        RuleMatchResult result = matcher.Evaluate(Message with { Body = null }, bodyDeadlinePassed: false);

        Assert.True(result.NeedsBody);
        Assert.Empty(result.Matched);
        Assert.True(matcher.UsesBody);
    }

    [Fact]
    public void After_the_body_deadline_a_missing_body_makes_body_conditions_not_match()
    {
        var matcher = new RuleMatcher(
        [
            Rule(1, 0, From("alice"), Body("numbers")),
            Rule(2, 1, Condition(RuleField.Body, RuleComparison.DoesNotContain, "numbers")),
            Rule(3, 2, From("alice")),
        ]);

        RuleMatchResult result = matcher.Evaluate(Message with { Body = null }, bodyDeadlinePassed: true);

        Assert.False(result.NeedsBody);
        Assert.Equal([new RuleId(3)], result.Matched);
    }

    [Fact]
    public void A_body_condition_does_not_wait_when_the_other_conditions_already_decide()
    {
        var matcher = new RuleMatcher(
        [
            Rule(1, 0, RuleMatchMode.All, From("bob"), Body("numbers")),
            Rule(2, 1, RuleMatchMode.Any, From("alice"), Body("numbers")),
        ]);

        RuleMatchResult result = matcher.Evaluate(Message with { Body = null }, bodyDeadlinePassed: false);

        Assert.False(result.NeedsBody);
        Assert.Equal([new RuleId(2)], result.Matched);
    }

    [Fact]
    public void A_body_rule_after_a_matching_rule_that_stops_processing_does_not_wait()
    {
        var matcher = new RuleMatcher([Rule(1, 0, From("alice"), stop: true), Rule(2, 1, Body("numbers"))]);

        RuleMatchResult result = matcher.Evaluate(Message with { Body = null }, bodyDeadlinePassed: false);

        Assert.False(result.NeedsBody);
        Assert.Equal([new RuleId(1)], result.Matched);
    }

    [Fact]
    public void A_regex_that_times_out_fails_its_rule_which_is_skipped_afterwards_while_other_rules_still_match()
    {
        // 極短的上限與很長的內文讓逾時一定發生；產品的上限是 100 毫秒
        var matcher = new RuleMatcher(
            [Rule(1, 0, Condition(RuleField.Body, RuleComparison.MatchesRegex, "(a|aa)+b")), Rule(2, 1, From("alice"))],
            TimeSpan.FromTicks(1));
        RuleMessage slow = Message with { Body = new string('a', 2_000_000) };

        RuleMatchResult first = matcher.Evaluate(slow, bodyDeadlinePassed: false);
        RuleMatchResult second = matcher.Evaluate(slow, bodyDeadlinePassed: false);

        Assert.Equal([new RuleFailure(new RuleId(1), RuleDisabledReason.RegexTimeout)], first.Failures);
        Assert.Equal([new RuleId(2)], first.Matched);
        Assert.Empty(second.Failures);
        Assert.Equal([new RuleId(2)], second.Matched);
    }

    [Fact]
    public void A_stored_regex_the_engine_cannot_build_fails_its_rule_from_the_start()
    {
        var matcher = new RuleMatcher([Rule(1, 0, Condition(RuleField.Subject, RuleComparison.MatchesRegex, @"(a)\1")), Rule(2, 1, From("alice"))]);

        Assert.Equal([new RuleFailure(new RuleId(1), RuleDisabledReason.RegexInvalid)], matcher.CompileFailures);
        Assert.Equal([new RuleId(2)], matcher.Evaluate(Message, bodyDeadlinePassed: false).Matched);
    }

    [Fact]
    public void A_matcher_without_enabled_rules_matches_nothing()
    {
        var matcher = new RuleMatcher([Rule(1, 0, From("alice"), enabled: false)]);

        Assert.False(matcher.HasRules);
        Assert.Empty(matcher.Evaluate(Message, bodyDeadlinePassed: false).Matched);
    }

    private static RuleCondition From(string value) => Condition(RuleField.From, RuleComparison.Contains, value);

    private static RuleCondition Subject(string value) => Condition(RuleField.Subject, RuleComparison.Contains, value);

    private static RuleCondition Body(string value) => Condition(RuleField.Body, RuleComparison.Contains, value);

    private static RuleCondition Condition(RuleField field, RuleComparison comparison, string value) => new(field, comparison, value);

    private static MailRule Rule(long id, int order, RuleCondition condition, bool stop = false, bool enabled = true) =>
        Rule(id, order, RuleMatchMode.All, [condition], stop, enabled);

    private static MailRule Rule(long id, int order, RuleCondition first, RuleCondition second, bool stop = false) =>
        Rule(id, order, RuleMatchMode.All, [first, second], stop, enabled: true);

    private static MailRule Rule(long id, int order, RuleMatchMode mode, RuleCondition first, RuleCondition second) =>
        Rule(id, order, mode, [first, second], stop: false, enabled: true);

    private static MailRule Rule(long id, int order, RuleMatchMode mode, RuleCondition[] conditions, bool stop, bool enabled) => new(
        new RuleId(id),
        new AccountId(1),
        order,
        new RuleDefinition
        {
            Name = "Rule " + id,
            Enabled = enabled,
            MatchMode = mode,
            Conditions = conditions,
            Actions = [new RuleAction(RuleActionKind.MarkRead)],
            StopProcessing = stop,
        },
        null,
        DateTimeOffset.UnixEpoch,
        DateTimeOffset.UnixEpoch);
}
