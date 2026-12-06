using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Rules;

/// <summary>
/// 規則在執行時被自動停用時，在通知列說明「規則「名稱」已停用」與原因，並提供「開啟規則」。
/// 每條規則一則通知；同一條規則再次被停用時更新同一則，使用者關閉過也會再次出現（那是新的一次停用）。
/// </summary>
/// <remarks>
/// 停用的事件在背景執行緒上引發，這裡先轉到建立時指定的同步內容再發布；<see cref="Publish"/> 只能在介面執行緒上呼叫。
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
    private readonly StringTable _text = RuleStrings.Table;

    /// <param name="rules">規則；訂閱它的停用事件。</param>
    /// <param name="notifications">內容區頂端的通知列。</param>
    /// <param name="uiContext">停用的事件要轉送到的同步內容，通常是介面執行緒的同步內容。</param>
    /// <param name="openRules">開啟帳號的規則設定並選取規則；還沒有規則的設定頁時為 <see langword="null"/>，通知沒有動作。</param>
    /// <param name="onFailure">開啟規則時預期之外的例外（已在介面執行緒上）。</param>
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
    }

    /// <summary>一條規則的通知識別碼。</summary>
    public static string NotificationId(RuleId rule) =>
        NotificationIdPrefix + rule.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>發布一條規則被停用的通知。只能在介面執行緒上呼叫。</summary>
    public void Publish(RuleDisabledEventArgs disabled)
    {
        ArgumentNullException.ThrowIfNull(disabled);
        string id = NotificationId(disabled.Rule);
        IReadOnlyList<FeedbackAction> actions = _openRules is { } open
            ? [new FeedbackAction(_text["OpenRules"], () => OpenAsync(open, id, disabled), _onFailure)]
            : [];
        _notifications.Publish(new Notification(id, NotificationSeverity.Warning, _text.Format("DisabledTitle", disabled.Name), Reason(disabled.Reason))
        {
            Actions = actions,
            ShowAgainAfterDismissed = true,
        });
    }

    public void Dispose() => _rules.RuleDisabled -= OnRuleDisabled;

    private string Reason(RuleDisabledReason reason) => _text["Reason." + reason];

    private void OnRuleDisabled(object? sender, RuleDisabledEventArgs e) => _ui.Post(_ => Publish(e), null);

    private Task OpenAsync(Func<AccountId, RuleId, Task> open, string id, RuleDisabledEventArgs disabled)
    {
        _notifications.Remove(id);
        return open(disabled.Account, disabled.Rule);
    }
}
