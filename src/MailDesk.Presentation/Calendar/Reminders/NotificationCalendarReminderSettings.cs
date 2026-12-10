using MailDesk.Core.Calendar;
using MailDesk.Presentation.Notifications;

namespace MailDesk.Presentation.Calendar.Reminders;

/// <summary>
/// <see cref="ICalendarReminderSettings"/> 的實作：通知設定中的「行事曆提醒」（<see cref="NotificationPreferences.CalendarReminders"/>）。
/// 只在這個開關改變時引發 <see cref="Changed"/>，其他通知設定的改變不引發。
/// </summary>
public sealed class NotificationCalendarReminderSettings : ICalendarReminderSettings, IDisposable
{
    private readonly INotificationSettings _settings;
    private readonly Lock _gate = new();
    private bool _last;

    /// <param name="settings">通知的設定。</param>
    public NotificationCalendarReminderSettings(INotificationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _last = settings.Current.CalendarReminders;
        _settings.Changed += OnChanged;
    }

    public event EventHandler? Changed;

    public bool Enabled => _settings.Current.CalendarReminders;

    public void Dispose() => _settings.Changed -= OnChanged;

    private void OnChanged(object? sender, EventArgs e)
    {
        bool current = _settings.Current.CalendarReminders;
        lock (_gate)
        {
            if (current == _last)
            {
                return;
            }

            _last = current;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
