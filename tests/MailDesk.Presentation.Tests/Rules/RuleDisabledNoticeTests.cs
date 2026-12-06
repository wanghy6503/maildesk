using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Rules;
using MailDesk.Presentation.ActivityDetails;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Rules;
using MailDesk.Presentation.Tests.ActivityDetails;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Rules;

/// <summary>
/// 規則被自動停用時的通知：標題帶規則的名稱、說明原因、提供「開啟規則」，事件轉到介面的同步內容才發布；
/// 規則重新啟用或被刪除時移除；以及活動明細中規則的批次帶出規則的名稱。
/// </summary>
public sealed class RuleDisabledNoticeTests : IDisposable
{
    private static readonly AccountId Account = new(3);

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly FakeRules _rules = new();
    private readonly NotificationBarService _notifications = new(new RecordingAnnouncer());
    private readonly QueuedSynchronizationContext _ui = new();
    private readonly List<(AccountId Account, RuleId Rule)> _opened = [];

    public void Dispose() => _culture.Dispose();

    [Theory]
    [InlineData(RuleDisabledReason.RegexTimeout, "它的正規表示式比對一封郵件超過 100 毫秒，為了不拖慢收信已停用。修改條件之後再啟用它。")]
    [InlineData(RuleDisabledReason.RegexInvalid, "它的正規表示式無法使用。修改條件之後再啟用它。")]
    [InlineData(RuleDisabledReason.DestinationMissing, "動作的目的資料夾或標籤已不存在。選擇其他目的地之後再啟用它。")]
    public async Task A_disabled_rule_is_announced_on_the_notification_bar_with_its_name_and_reason(RuleDisabledReason reason, string message)
    {
        using RuleDisabledNotice notice = Notice();
        MailRule rule = _rules.Add(Account, "電子報");

        _rules.Disable(rule.Id, reason);
        Assert.Empty(_notifications.Items);
        _ui.RunAll();
        await notice.CurrentCheck;

        Notification notification = Assert.Single(_notifications.Items);
        Assert.Equal(RuleDisabledNotice.NotificationId(rule.Id), notification.Id);
        Assert.Equal(NotificationSeverity.Warning, notification.Severity);
        Assert.Equal("規則「電子報」已停用", notification.Title);
        Assert.Equal(message, notification.Message);
        Assert.Equal(["開啟規則"], notification.Actions.Select(action => action.Label));
    }

    [Fact]
    public async Task Open_rules_goes_to_the_rule_and_the_notification_stays_until_the_rule_is_turned_back_on()
    {
        using RuleDisabledNotice notice = Notice();
        MailRule rule = _rules.Add(Account, "電子報");
        _rules.Disable(rule.Id, RuleDisabledReason.DestinationMissing);
        _ui.RunAll();
        await notice.CurrentCheck;

        await _notifications.InvokeActionAsync(RuleDisabledNotice.NotificationId(rule.Id), 0);

        Assert.Equal([(Account, rule.Id)], _opened);
        Assert.Single(_notifications.Items);

        await _rules.UpdateAsync(rule.Id, _rules.Of(Account)[0].Definition with { Enabled = true }, TestContext.Current.CancellationToken);
        _ui.RunAll();
        await notice.CurrentCheck;

        Assert.Empty(_notifications.Items);
    }

    [Fact]
    public async Task Deleting_a_disabled_rule_removes_its_notification_and_other_changes_keep_it()
    {
        using RuleDisabledNotice notice = Notice();
        MailRule rule = _rules.Add(Account, "電子報");
        MailRule other = _rules.Add(Account, "收據");
        _rules.Disable(rule.Id, RuleDisabledReason.RegexTimeout);
        _ui.RunAll();
        await notice.CurrentCheck;

        await _rules.UpdateAsync(other.Id, other.Definition with { Name = "收據 2" }, TestContext.Current.CancellationToken);
        _ui.RunAll();
        await notice.CurrentCheck;
        Assert.Single(_notifications.Items);

        await _rules.DeleteAsync(rule.Id, TestContext.Current.CancellationToken);
        _ui.RunAll();
        await notice.CurrentCheck;
        Assert.Empty(_notifications.Items);
    }

    [Fact]
    public void Without_a_rules_page_the_notification_has_no_action_and_a_dismissed_rule_shows_again_when_disabled_again()
    {
        using var notice = new RuleDisabledNotice(_rules, _notifications, _ui, openRules: null, _ => throw new InvalidOperationException());
        var disabled = new RuleDisabledEventArgs(Account, new RuleId(7), "電子報", RuleDisabledReason.RegexTimeout);
        notice.Publish(disabled);
        Assert.Empty(_notifications.Items[0].Actions);

        Assert.True(_notifications.Dismiss(RuleDisabledNotice.NotificationId(new RuleId(7))));
        notice.Publish(disabled);

        Assert.Single(_notifications.Items);
    }

    [Fact]
    public void After_disposal_disabled_rules_are_no_longer_announced()
    {
        RuleDisabledNotice notice = Notice();
        notice.Dispose();
        MailRule rule = _rules.Add(Account, "電子報");

        _rules.Disable(rule.Id, RuleDisabledReason.RegexTimeout);

        Assert.Equal(0, _ui.Pending);
    }

    [Fact]
    public void The_text_is_in_english_under_an_english_interface()
    {
        using CultureScope english = CultureScope.English();
        using RuleDisabledNotice notice = Notice();

        notice.Publish(new RuleDisabledEventArgs(Account, new RuleId(7), "News", RuleDisabledReason.RegexInvalid));

        Notification notification = Assert.Single(_notifications.Items);
        Assert.Equal("Rule \"News\" was turned off", notification.Title);
        Assert.Equal("Open rules", notification.Actions[0].Label);
    }

    [Fact]
    public void A_batch_written_by_a_rule_names_the_rule_in_the_activity_details()
    {
        ActivityBatch byRule = Activities.Pending(1, Account, 10, 11) with { RuleName = "電子報" };

        Assert.Equal("封存（規則「電子報」）：2 個討論串", ActivityText.Batch(byRule));
        Assert.Equal("封存：2 個討論串", ActivityText.Batch(Activities.Pending(1, Account, 10, 11)));
        Assert.Equal("移到垃圾桶（規則「清理」）：1 個討論串", ActivityText.Batch(Activities.Pending(2, Account, 10) with { Action = nameof(MailActionKind.Delete), RuleName = "清理" }));
    }

    private RuleDisabledNotice Notice() => new(
        _rules,
        _notifications,
        _ui,
        (account, rule) =>
        {
            _opened.Add((account, rule));
            return Task.CompletedTask;
        },
        exception => throw new InvalidOperationException("Unexpected failure.", exception));
}
