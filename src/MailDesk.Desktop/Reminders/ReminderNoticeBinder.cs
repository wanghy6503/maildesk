using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using MailDesk.DesignSystem.Mail;
using MailDesk.Presentation.Reminders;

namespace MailDesk.Desktop.Reminders;

/// <summary>
/// 把 <see cref="ReminderNoticeViewModel"/> 接到閱讀區上方的行內通知：說明期限或到期還沒有回覆，
/// 提供「已看過」（已觸發而未看過時）與「取消提醒」兩個不同的動作。已觸發而未看過時以警告的樣式顯示。
/// 閱讀區卸載時以 <see cref="Detach"/> 解除接線。只能在介面執行緒上使用。
/// </summary>
internal sealed class ReminderNoticeBinder
{
    private readonly ReminderNoticeViewModel _notice;
    private readonly InlineNotice _view;

    public ReminderNoticeBinder(ReminderNoticeViewModel notice, InlineNotice view)
    {
        _notice = notice;
        _view = view;
        _view.ToolTip = notice.HelpText;
        AutomationProperties.SetHelpText(_view, notice.HelpText);
        _notice.PropertyChanged += OnChanged;
        Update();
    }

    /// <summary>解除接線；通知本身不處置。</summary>
    public void Detach() => _notice.PropertyChanged -= OnChanged;

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Update();

    private void Update()
    {
        if (!_notice.HasNotice)
        {
            _view.Visibility = Visibility.Collapsed;
            _view.Actions = null;
            return;
        }

        var actions = new List<CommandItem>();
        if (_notice.CanMarkSeen)
        {
            actions.Add(new CommandItem
            {
                Id = "MailDesk.ReminderNotice.MarkSeen",
                Label = _notice.MarkSeenLabel,
                Icon = "CheckmarkCircle20",
                Command = _notice.MarkSeenCommand,
            });
        }

        if (_notice.CanCancel)
        {
            actions.Add(new CommandItem
            {
                Id = "MailDesk.ReminderNotice.Cancel",
                Label = _notice.CancelLabel,
                Icon = "AlertOff20",
                Command = _notice.CancelCommand,
            });
        }

        _view.Severity = _notice.IsDue ? NoticeSeverity.Warning : NoticeSeverity.Info;
        _view.Message = _notice.Message;
        _view.Actions = actions;
        _view.Visibility = Visibility.Visible;
    }
}
