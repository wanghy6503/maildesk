using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;
using MailDesk.Presentation.Attention;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Ai.Triage;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Rules;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Attention;

/// <summary>背景工作的來源：被自動停用的規則與失敗的智慧整理。</summary>
public sealed class BackgroundAttentionSourceTests
{
    private readonly InMemorySettingsStore _settings = new();
    private readonly FakeDirectory _directory = new();
    private readonly TestClock _clock = new();
    private readonly List<Exception> _failures = [];
    private readonly AttentionService _attention;

    public BackgroundAttentionSourceTests() => _attention = new AttentionService(_settings, _clock);

    [Fact]
    public async Task A_rule_disabled_in_an_earlier_run_is_an_item_whose_action_opens_that_rule()
    {
        using var culture = CultureScope.English();
        var rules = new FakeRules();
        rules.Add(Mail.Work, "Newsletters");
        MailRule broken = rules.Add(Mail.Personal, "Receipts", FakeRules.Definition("Receipts", enabled: false), RuleDisabledReason.RegexTimeout);
        rules.Add(Mail.Personal, "Paused by me", FakeRules.Definition("Paused by me", enabled: false));
        List<(AccountId, RuleId)> opened = [];
        using RuleAttentionSource source = Rules(rules, opened);

        source.Start();
        await source.CurrentLoad;

        AttentionItem item = Assert.Single(_attention.Items);
        Assert.Equal("rule.disabled:" + broken.Id.Value, item.Key);
        Assert.Contains("Receipts", item.Title, StringComparison.Ordinal);
        Assert.Equal(broken.ModifiedAt, item.OccurredAt);
        Assert.False(item.CanDismiss);
        _attention.Invoke(item.PrimaryAction);
        Assert.Equal([(Mail.Personal, broken.Id)], opened);
    }

    [Fact]
    public async Task A_rule_disabled_while_running_appears_and_disappears_when_it_is_enabled_again()
    {
        var rules = new FakeRules();
        MailRule rule = rules.Add(Mail.Work, "Newsletters");
        using RuleAttentionSource source = Rules(rules, []);
        source.Start();
        await source.CurrentLoad;

        rules.Disable(rule.Id, RuleDisabledReason.DestinationMissing);
        await source.CurrentLoad;
        Assert.Equal(1, _attention.Count);

        await rules.UpdateAsync(rule.Id, FakeRules.Definition("Newsletters"), TestContext.Current.CancellationToken);
        await source.CurrentLoad;

        Assert.Equal(0, _attention.Count);
    }

    [Fact]
    public async Task Smart_triage_failures_today_are_a_dismissable_item_per_account_that_opens_its_settings()
    {
        using var culture = CultureScope.English();
        var results = new FakeTriageResults();
        results.Today.Add(Day(Mail.Work, failed: 2));
        results.Today.Add(Day(Mail.Personal, failed: 0));
        int opened = 0;
        using SmartTriageAttentionSource source = Triage(results, () => opened++);

        source.Start();
        await source.CurrentLoad;

        AttentionItem item = Assert.Single(_attention.Items);
        Assert.Equal("ai.triage.failed:1.20261224", item.Key);
        Assert.Equal("Smart triage: 青嶼科技", item.Title);
        Assert.Equal("2 messages couldn't be processed today.", item.Description);
        Assert.True(item.CanDismiss);
        _attention.Invoke(item.PrimaryAction);
        Assert.Equal(1, opened);
    }

    [Fact]
    public async Task Smart_triage_failures_are_read_again_when_the_center_opens_because_failures_send_no_notification()
    {
        var results = new FakeTriageResults();
        using SmartTriageAttentionSource source = Triage(results, () => { });
        source.Start();
        await source.CurrentLoad;
        Assert.Empty(_attention.Items);

        results.Today.Add(Day(Mail.Work, failed: 1));
        _attention.RequestRefresh();
        await source.CurrentLoad;

        Assert.Equal(1, _attention.Count);
    }

    [Fact]
    public async Task A_dismissed_smart_triage_item_returns_when_more_messages_fail()
    {
        var results = new FakeTriageResults();
        results.Today.Add(Day(Mail.Work, failed: 2));
        using SmartTriageAttentionSource source = Triage(results, () => { });
        source.Start();
        await source.CurrentLoad;
        _attention.Dismiss("ai.triage.failed:1.20261224");

        results.Raise(new ThreadId(1));
        await source.CurrentLoad;
        Assert.Equal(0, _attention.Count);

        results.Today[0] = Day(Mail.Work, failed: 3);
        results.Raise(new ThreadId(2));
        await source.CurrentLoad;

        Assert.Equal(1, _attention.Count);
    }

    private RuleAttentionSource Rules(FakeRules rules, List<(AccountId, RuleId)> opened) => new(
        _attention,
        rules,
        _directory,
        (account, rule) =>
        {
            opened.Add((account, rule));
            return Task.CompletedTask;
        },
        new InlineSynchronizationContext(),
        _failures.Add);

    private SmartTriageAttentionSource Triage(FakeTriageResults results, Action open) =>
        new(_attention, results, _directory, open, _clock, new InlineSynchronizationContext(), _failures.Add);

    private static SmartTriageDay Day(AccountId account, int failed) =>
        new(account, new DateOnly(2026, 12, 24), Messages: 10, CostUsd: 0.1m, MessagesWithUnknownCost: 0, Stopped: null, Failed: failed, Blocked: null);
}
