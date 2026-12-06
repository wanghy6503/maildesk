using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using MailDesk.DesignSystem.Mail;
using MailDesk.Presentation.Snooze;

namespace MailDesk.Desktop.Snooze;

/// <summary>
/// 把 <see cref="SnoozeNoticeViewModel"/> 接到閱讀區上方的行內通知：說明喚回時間（或延遲、提早的喚回），
/// 稍後處理中時提供「取消稍後處理」。閱讀區卸載時以 <see cref="Detach"/> 解除接線。只能在介面執行緒上使用。
/// </summary>
internal sealed class SnoozeNoticeBinder
{
    private readonly SnoozeNoticeViewModel _notice;
    private readonly InlineNotice _view;

    public SnoozeNoticeBinder(SnoozeNoticeViewModel notice, InlineNotice view)
    {
        _notice = notice;
        _view = view;
        _view.Severity = NoticeSeverity.Info;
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

        _view.Message = _notice.Message;
        _view.Actions = _notice.CanUnsnooze
            ?
            [
                new CommandItem
                {
                    Id = "MailDesk.SnoozeNotice.Unsnooze",
                    Label = _notice.UnsnoozeLabel,
                    Icon = "ClockDismiss20",
                    Command = _notice.UnsnoozeCommand,
                },
            ]
            : null;
        _view.Visibility = Visibility.Visible;
    }
}
