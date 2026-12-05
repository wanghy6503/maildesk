using System.Windows;
using System.Windows.Automation;
using MailDesk.Core.Operations;
using MailDesk.DesignSystem.Feedback;
using MailDesk.DesignSystem.Mail;
using MailDesk.Presentation.ActivityDetails;

namespace MailDesk.Desktop.ActivityDetails;

/// <summary>
/// 把閱讀區的 <see cref="ReadingActivityNotice"/> 接到閱讀區上方的行內通知與標頭的待同步圖示。
/// 主視窗的閱讀窗格與獨立閱讀視窗各用一個；閱讀區卸載或關閉時以 <see cref="Detach"/> 解除接線。
/// </summary>
/// <remarks>
/// 行內通知出現或換成另一個批次時朗讀一次；同一個批次的內容重新讀取不再朗讀。只能在介面執行緒上使用。
/// </remarks>
internal sealed class ReadingNoticeBinder
{
    private readonly ReadingActivityNotice _notice;
    private readonly InlineNotice _view;
    private readonly FrameworkElement _pendingIcon;
    private long? _announced;

    public ReadingNoticeBinder(ReadingActivityNotice notice, InlineNotice view, FrameworkElement pendingIcon)
    {
        _notice = notice;
        _view = view;
        _pendingIcon = pendingIcon;
        _view.Severity = NoticeSeverity.Error;
        _view.Title = notice.Title;
        _notice.Changed += OnChanged;
        Update();
    }

    /// <summary>解除接線；通知本身不處置。</summary>
    public void Detach() => _notice.Changed -= OnChanged;

    private void OnChanged(object? sender, EventArgs e) => Update();

    private void Update()
    {
        _pendingIcon.Visibility = _notice.IsPendingSync ? Visibility.Visible : Visibility.Collapsed;
        _pendingIcon.ToolTip = _notice.PendingSyncText;
        AutomationProperties.SetName(_pendingIcon, _notice.PendingSyncText);

        if (_notice.Batch is not { } batch)
        {
            _view.Visibility = Visibility.Collapsed;
            _view.Actions = null;
            _announced = null;
            return;
        }

        _view.Message = _notice.Message;
        _view.Actions =
        [
            new CommandItem
            {
                Id = "MailDesk.ActivityNotice.Retry",
                Label = _notice.RetryLabel,
                Icon = "ArrowClockwise20",
                Command = _notice.RetryCommand,
                UnavailableReason = _notice.RetryUnavailableReason,
            },
            new CommandItem
            {
                Id = "MailDesk.ActivityNotice.Abandon",
                Label = _notice.AbandonLabel,
                Icon = "Dismiss20",
                Command = _notice.AbandonCommand,
            },
        ];
        _view.Visibility = Visibility.Visible;
        Announce(batch);
    }

    private void Announce(ActivityBatch batch)
    {
        if (_announced == batch.Batch)
        {
            return;
        }

        _announced = batch.Batch;
        FeedbackAnnouncer.Announce(_view, _view.ComposeAccessibleName());
    }
}
