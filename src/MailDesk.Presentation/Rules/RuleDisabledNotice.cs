using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Rules;

/// <summary>
/// 規則在執行時被自動停用時，在通知列說明「規則「名稱」已停用」與原因，並提供「開啟規則」（前往那條規則）。
/// 每條規則一則通知；同一條規則再次被停用時更新同一則，使用者關閉過也會再次出現（那是新的一次停用）。
/// 問題解決時自動移除：規則重新啟用或被刪除之後（不論在哪裡改變），通知就不再顯示；只開啟規則不算解決。
/// </summary>
/// <remarks>
/// 停用與規則改變的事件在背景執行緒上引發，這裡先轉到建立時指定的同步內容再處理；<see cref="Publish"/> 只能在介面執行緒上呼叫。
/// </remarks>
public sealed class RuleDisabledNotice : IDisposable
{
    /// <summary>通知識別碼的前置字串，後面接規則的識別碼。</summary>
    public const string NotificationIdPrefix = "rules.disabled.";

    private readonly IMailRules _rules;
    private readonly NotificationBarService _notifications;
    private readonly SynchronizationContext _ui;
    private readonly Func<AccountId, RuleId, Task>? _openRules;
    private readonly Action<Exception> _onFailure;
    private readonly Dictionary<RuleId, AccountId> _published = [];
    private bool _disposed;

    /// <param name="rules">規則；訂閱它的停用與改變的事件。</param>
    /// <param name="notifications">內容區頂端的通知列。</param>
    /// <param name="uiContext">事件要轉送到的同步內容，通常是介面執行緒的同步內容。</param>
    /// <param name="openRules">開啟帳號的規則設定並選取規則；沒有規則的管理介面時為 <see langword="null"/>，通知沒有動作。</param>
    /// <param name="onFailure">開啟規則或重新讀取規則時預期之外的例外（已在介面執行緒上）。</param>
    public RuleDisabledNotice(
        IMailRules rules,
        NotificationBarService notifications,
        SynchronizationContext uiContext,
        Func<AccountId, RuleId, Task>? openRules,
        Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(uiContext);
        ArgumentNullException.ThrowIfNull(onFailure);
        _rules = rules;
        _notifications = notifications;
        _ui = uiContext;
        _openRules = openRules;
        _onFailure = onFailure;
        _rules.RuleDisabled += OnRuleDisabled;
        _rules.Changed += OnRulesChanged;
    }

    /// <summary>一條規則的通知識別碼。</summary>
    public static string NotificationId(RuleId rule) =>
        NotificationIdPrefix + rule.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>最近一次因規則改變而重新檢查的工作；供呼叫端等待，這個工作本身不會失敗。</summary>
    public Task CurrentCheck { get; private set; } = Task.CompletedTask;

    /// <summary>發布一條規則被停用的通知。只能在介面執行緒上呼叫。</summary>
    public void Publish(RuleDisabledEventArgs disabled)
    {
        ArgumentNullException.ThrowIfNull(disabled);
        string id = NotificationId(disabled.Rule);
        IReadOnlyList<FeedbackAction> actions = _openRules is { } open
            ? [new FeedbackAction(RuleStrings.Get("OpenRules"), () => open(disabled.Account, disabled.Rule), _onFailure)]
            : [];
        _published[disabled.Rule] = disabled.Account;
        _notifications.Publish(new Notification(id, NotificationSeverity.Warning, RuleStrings.Format("DisabledTitle", disabled.Name), RuleText.Reason(disabled.Reason))
        {
            Actions = actions,
            ShowAgainAfterDismissed = true,
        });
    }

    public void Dispose()
    {
        _disposed = true;
        _rules.RuleDisabled -= OnRuleDisabled;
        _rules.Changed -= OnRulesChanged;
    }

    private void OnRuleDisabled(object? sender, RuleDisabledEventArgs e) => _ui.Post(_ => Publish(e), null);

    private void OnRulesChanged(object? sender, RulesChangedEventArgs e) => _ui.Post(_ => CurrentCheck = CheckAsync(e.Account), null);

    /// <summary>帳號的規則改變了：這個帳號已發布通知的規則中，重新啟用或已不存在的移除通知。</summary>
    private async Task CheckAsync(AccountId account)
    {
        if (_disposed || !_published.ContainsValue(account))
        {
            return;
        }

        try
        {
            RuleSet set = await _rules.GetRulesAsync(account, CancellationToken.None);
            if (_disposed)
            {
                return;
            }

            foreach (RuleId rule in _published.Where(entry => entry.Value == account).Select(entry => entry.Key).ToList())
            {
                if (set.Rules.FirstOrDefault(candidate => candidate.Id == rule) is not { Enabled: false })
                {
                    _published.Remove(rule);
                    _notifications.Remove(NotificationId(rule));
                }
            }
        }
#pragma warning disable CA1031 // 重新檢查失敗不得成為未觀察的例外；交給呼叫端記錄，通知維持原狀
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _onFailure(exception);
        }
    }
}
