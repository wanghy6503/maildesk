using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;

namespace MailDesk.Infrastructure.Tests.Rules;

/// <summary>
/// 規則的新增、修改、刪除與排序：內容完整地往返、順序連續、每次改變讓規則版本加一、內容與目的地的檢查，
/// 以及改變之後的事件。
/// </summary>
public sealed class RuleStoreTests : IDisposable
{
    private readonly RuleFixture _rules = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _rules.Dispose();

    [Fact]
    public async Task A_created_rule_round_trips_with_every_part_and_is_appended_at_the_end()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        var changed = new List<AccountId>();
        _rules.Rules.Changed += (_, e) => changed.Add(e.Account);
        var definition = new RuleDefinition
        {
            Name = "  Clients  ",
            MatchMode = RuleMatchMode.Any,
            Conditions =
            [
                new RuleCondition(RuleField.Recipients, RuleComparison.EndsWith, "@example.org"),
                new RuleCondition(RuleField.Subject, RuleComparison.MatchesRegex, @"^\[(north|south)\]"),
                RuleCondition.HasAttachment(true),
            ],
            Actions = [new RuleAction(RuleActionKind.MoveToFolder, mailbox.Projects), new RuleAction(RuleActionKind.Star)],
            StopProcessing = true,
        };

        MailRule first = await _rules.Rules.CreateAsync(mailbox.Account, definition with { Name = "First" }, Token);
        _rules.Time.Advance(TimeSpan.FromMinutes(1));
        MailRule second = await _rules.Rules.CreateAsync(mailbox.Account, definition, Token);

        RuleSet set = await _rules.Rules.GetRulesAsync(mailbox.Account, Token);
        Assert.Equal(2, set.Version);
        Assert.Equal([first.Id, second.Id], set.Rules.Select(r => r.Id));
        Assert.Equal([0, 1], set.Rules.Select(r => r.Order));
        MailRule read = set.Rules[1];
        Assert.Equal("Clients", read.Name);
        Assert.True(read.Enabled);
        Assert.Equal(RuleMatchMode.Any, read.Definition.MatchMode);
        Assert.Equal(definition.Conditions, read.Definition.Conditions);
        Assert.Equal(definition.Actions, read.Definition.Actions);
        Assert.True(read.Definition.StopProcessing);
        Assert.Null(read.DisabledReason);
        Assert.Equal(RuleFixture.Start + TimeSpan.FromMinutes(1), read.CreatedAt);
        Assert.Equal(read.CreatedAt, read.ModifiedAt);
        Assert.Equal([mailbox.Account, mailbox.Account], changed);
    }

    [Fact]
    public async Task Rules_of_another_account_and_a_missing_account_are_kept_apart()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        TestMailbox other = await _rules.MailboxAsync(address: "other@example.com");
        await _rules.RuleAsync(mailbox, "Mine", [Subject("x")], [new RuleAction(RuleActionKind.MarkRead)]);

        Assert.Empty((await _rules.Rules.GetRulesAsync(other.Account, Token)).Rules);
        RuleSet missing = await _rules.Rules.GetRulesAsync(new AccountId(99), Token);
        Assert.Equal((0L, 0), (missing.Version, missing.Rules.Count));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => _rules.Rules.CreateAsync(new AccountId(99), Definition(), Token));
    }

    [Fact]
    public async Task Updating_replaces_the_content_keeps_the_order_and_clears_the_disabled_reason_only_when_enabled()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        MailRule rule = await _rules.RuleAsync(mailbox, "Rule", [Subject("x")], [new RuleAction(RuleActionKind.MarkRead)]);
        await _rules.RuleAsync(mailbox, "After", [Subject("y")], [new RuleAction(RuleActionKind.MarkRead)]);
        await _rules.WriteAsync(t => t.Connection.Execute(
            "UPDATE mail_rule SET enabled = 0, disabled_reason = 'regexTimeout' WHERE id = @id", new { id = rule.Id.Value }, t.Transaction));
        _rules.Time.Advance(TimeSpan.FromMinutes(5));

        MailRule renamed = await _rules.Rules.UpdateAsync(rule.Id, rule.Definition with { Name = "Renamed", Enabled = false }, Token);
        Assert.Equal(RuleDisabledReason.RegexTimeout, renamed.DisabledReason);
        Assert.Equal(0, renamed.Order);
        Assert.Equal(RuleFixture.Start + TimeSpan.FromMinutes(5), renamed.ModifiedAt);

        MailRule enabled = await _rules.Rules.UpdateAsync(rule.Id, renamed.Definition with { Enabled = true }, Token);
        Assert.Null(enabled.DisabledReason);
        Assert.True(enabled.Enabled);
        Assert.Equal(4, _rules.Version(mailbox.Account));
    }

    [Fact]
    public async Task Deleting_closes_the_gap_in_the_order_and_a_missing_rule_is_ignored()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        MailRule a = await _rules.RuleAsync(mailbox, "A", [Subject("a")], [new RuleAction(RuleActionKind.MarkRead)]);
        MailRule b = await _rules.RuleAsync(mailbox, "B", [Subject("b")], [new RuleAction(RuleActionKind.MarkRead)]);
        MailRule c = await _rules.RuleAsync(mailbox, "C", [Subject("c")], [new RuleAction(RuleActionKind.MarkRead)]);

        await _rules.Rules.DeleteAsync(b.Id, Token);
        await _rules.Rules.DeleteAsync(b.Id, Token);

        RuleSet set = await _rules.Rules.GetRulesAsync(mailbox.Account, Token);
        Assert.Equal([(a.Id, 0), (c.Id, 1)], set.Rules.Select(r => (r.Id, r.Order)));
        Assert.Equal(4, set.Version);
    }

    [Fact]
    public async Task Reordering_takes_a_permutation_of_the_accounts_rules_and_rejects_anything_else()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        MailRule a = await _rules.RuleAsync(mailbox, "A", [Subject("a")], [new RuleAction(RuleActionKind.MarkRead)]);
        MailRule b = await _rules.RuleAsync(mailbox, "B", [Subject("b")], [new RuleAction(RuleActionKind.MarkRead)]);
        MailRule c = await _rules.RuleAsync(mailbox, "C", [Subject("c")], [new RuleAction(RuleActionKind.MarkRead)]);

        await _rules.Rules.ReorderAsync(mailbox.Account, [c.Id, a.Id, b.Id], Token);
        await Assert.ThrowsAsync<ArgumentException>(() => _rules.Rules.ReorderAsync(mailbox.Account, [c.Id, a.Id], Token));
        await Assert.ThrowsAsync<ArgumentException>(() => _rules.Rules.ReorderAsync(mailbox.Account, [c.Id, a.Id, a.Id], Token));
        await Assert.ThrowsAsync<ArgumentException>(() => _rules.Rules.ReorderAsync(mailbox.Account, [c.Id, a.Id, new RuleId(99)], Token));

        RuleSet set = await _rules.Rules.GetRulesAsync(mailbox.Account, Token);
        Assert.Equal([c.Id, a.Id, b.Id], set.Rules.Select(r => r.Id));
        Assert.Equal([0, 1, 2], set.Rules.Select(r => r.Order));
        Assert.Equal(4, set.Version);
    }

    [Fact]
    public async Task An_invalid_definition_is_rejected_without_writing_anything()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();

        RuleValidationException exception = await Assert.ThrowsAsync<RuleValidationException>(() => _rules.Rules.CreateAsync(
            mailbox.Account,
            Definition() with { Conditions = [new RuleCondition(RuleField.Body, RuleComparison.MatchesRegex, @"(\w)\1")] },
            Token));

        Assert.Equal([new RuleValidationProblem(RuleValidationError.RegexInvalid, Condition: 0)], exception.Problems);
        Assert.Empty((await _rules.Rules.GetRulesAsync(mailbox.Account, Token)).Rules);
        Assert.Equal(0, _rules.Version(mailbox.Account));
    }

    [Fact]
    public async Task Destinations_must_be_collections_of_the_right_kind_in_the_same_account()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        TestMailbox labels = await _rules.MailboxAsync(usesLabels: true, address: "gmail@example.com");

        async Task<RuleValidationError> Problem(TestMailbox owner, RuleAction action) =>
            Assert.Single((await Assert.ThrowsAsync<RuleValidationException>(
                () => _rules.Rules.CreateAsync(owner.Account, Definition() with { Actions = [action] }, Token))).Problems).Error;

        Assert.Equal(RuleValidationError.DestinationMissing, await Problem(mailbox, new RuleAction(RuleActionKind.MoveToFolder, new FolderId(9_999))));
        Assert.Equal(RuleValidationError.DestinationMissing, await Problem(mailbox, new RuleAction(RuleActionKind.MoveToFolder, labels.Arrival)));
        Assert.Equal(RuleValidationError.DestinationMissing, await Problem(mailbox, new RuleAction(RuleActionKind.MoveToFolder, mailbox.Sent)));
        Assert.Equal(RuleValidationError.ActionNotSupported, await Problem(mailbox, new RuleAction(RuleActionKind.AddLabel, mailbox.Projects)));
        Assert.Equal(RuleValidationError.ActionNotSupported, await Problem(labels, new RuleAction(RuleActionKind.MoveToFolder, labels.Trash)));
        Assert.Equal(RuleValidationError.DestinationMissing, await Problem(labels, new RuleAction(RuleActionKind.AddLabel, labels.Arrival)));
        Assert.Equal(RuleValidationError.DestinationMissing, await Problem(labels, new RuleAction(RuleActionKind.AddLabel, labels.Sent)));

        Assert.NotNull(await _rules.Rules.CreateAsync(mailbox.Account, Definition() with { Actions = [new RuleAction(RuleActionKind.MoveToFolder, mailbox.Archive)] }, Token));
        Assert.NotNull(await _rules.Rules.CreateAsync(labels.Account, Definition() with { Actions = [new RuleAction(RuleActionKind.AddLabel, labels.Projects)] }, Token));
    }

    [Fact]
    public async Task Updating_a_missing_rule_fails()
    {
        await _rules.MailboxAsync();

        await Assert.ThrowsAsync<KeyNotFoundException>(() => _rules.Rules.UpdateAsync(new RuleId(42), Definition(), Token));
    }

    [Fact]
    public async Task Deleting_the_account_deletes_its_rules_and_evaluations()
    {
        TestMailbox mailbox = await _rules.MailboxAsync();
        await _rules.RuleAsync(mailbox, "Rule", [Subject("x")], [new RuleAction(RuleActionKind.MarkRead)]);
        await _rules.ArriveAsync(mailbox, RuleFixture.Mail("Hello"));

        await _rules.WriteAsync(t => _rules.Store.DeleteAccount(t, mailbox.Account));

        Assert.Equal(0, _rules.Scalar<long>("SELECT count(*) FROM mail_rule"));
        Assert.Equal(0, _rules.Scalar<long>("SELECT count(*) FROM rule_evaluation"));
    }

    private static RuleCondition Subject(string value) => new(RuleField.Subject, RuleComparison.Contains, value);

    private static RuleDefinition Definition() => new()
    {
        Name = "Rule",
        Conditions = [Subject("x")],
        Actions = [new RuleAction(RuleActionKind.MarkRead)],
    };
}
