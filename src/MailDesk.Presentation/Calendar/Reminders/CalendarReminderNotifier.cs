using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Presentation.Launch;
using MailDesk.Presentation.Notifications;

namespace MailDesk.Presentation.Calendar.Reminders;

/// <summary>行事曆提醒的通知需要的服務。</summary>
/// <param name="Reminders">提醒的排程。</param>
/// <param name="Presenter">行事曆提醒的系統通知的呈現。</param>
/// <param name="Settings">通知的設定（隱私與音效；「行事曆提醒」的開關由排程讀取）。</param>
/// <param name="Navigator">在行事曆中顯示某一次發生。</param>
/// <param name="Shell">主視窗的操作；按通知時先把主視窗帶到前面（它可能隱藏在系統匣）。</param>
/// <param name="IsSuppressed">這次執行完全不顯示通知（以無人值守啟動）：排程不開始，提醒不記為已通知。</param>
/// <param name="TimeProvider">現在的時間與本機時區。</param>
/// <param name="UiContext">呈現與導覽要轉送到的同步內容，通常是介面執行緒的同步內容。</param>
/// <param name="OnFailure">背景的呈現或稍後提醒失敗時呼叫；由呼叫端決定怎麼回報。</param>
public sealed record CalendarReminderNotifierServices(
    ICalendarReminders Reminders,
    ICalendarReminderPresenter Presenter,
    INotificationSettings Settings,
    ICalendarOccurrenceNavigator Navigator,
    ILaunchShell Shell,
    bool IsSuppressed,
    TimeProvider TimeProvider,
    SynchronizationContext UiContext,
    Action<Exception> OnFailure);

/// <summary>
/// 行事曆提醒的通知，整個應用程式一個：訂閱到了的提醒，依政策顯示通知；按通知顯示主視窗並在行事曆中選取那一次發生，
/// 「稍後提醒」依通知上選的選項（5、10、15 分鐘後或開始時，預設 5 分鐘）再提醒；結束時移除通知中心裡行事曆提醒的通知。
/// </summary>
/// <remarks>
/// <see cref="Start"/> 與 <see cref="Dispose"/> 在介面執行緒上呼叫；到了的提醒在背景引發，呈現與導覽都轉回建立時指定的同步內容。
/// </remarks>
public sealed class CalendarReminderNotifier : IDisposable
{
    private readonly CalendarReminderNotifierServices _services;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, CalendarReminderNotification> _shown = [];
    private readonly CancellationTokenSource _lifetime = new();
    private long _tags;
    private bool _started;
    private bool _disposed;

    /// <param name="services">需要的服務。</param>
    public CalendarReminderNotifier(CalendarReminderNotifierServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(services.Reminders);
        ArgumentNullException.ThrowIfNull(services.Presenter);
        ArgumentNullException.ThrowIfNull(services.Settings);
        ArgumentNullException.ThrowIfNull(services.Navigator);
        ArgumentNullException.ThrowIfNull(services.Shell);
        ArgumentNullException.ThrowIfNull(services.TimeProvider);
        ArgumentNullException.ThrowIfNull(services.UiContext);
        ArgumentNullException.ThrowIfNull(services.OnFailure);
        _services = services;
    }

    /// <summary>目前顯示中的通知的識別字，依顯示的順序；供測試與診斷使用。</summary>
    public IReadOnlyList<string> Shown
    {
        get
        {
            lock (_gate)
            {
                return [.. _shown.Keys];
            }
        }
    }

    /// <summary>開始訂閱並開始排程（第一次計算處理錯過的提醒）。不顯示通知的執行不開始排程。重複呼叫不做任何事。</summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started || _services.IsSuppressed)
        {
            return;
        }

        _started = true;
        _services.Reminders.Due += OnDue;
        _services.Presenter.Activated += OnActivated;
        _services.Reminders.Start();
    }

    /// <summary>停止訂閱並移除通知中心裡行事曆提醒的通知（應用程式結束時）。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_started)
        {
            _services.Reminders.Due -= OnDue;
            _services.Presenter.Activated -= OnActivated;
        }

        _lifetime.Cancel();
        lock (_gate)
        {
            _shown.Clear();
        }

        _services.Presenter.RemoveAll();
        _lifetime.Dispose();
    }

    private void OnDue(object? sender, CalendarRemindersDueEventArgs e)
    {
        IReadOnlyList<CalendarReminderNotification> notifications;
        try
        {
            notifications = CalendarReminderNotificationPolicy.Decide(
                e,
                _services.Settings.Current,
                _services.TimeProvider.GetUtcNow(),
                _services.TimeProvider.LocalTimeZone,
                NextTag);
        }
#pragma warning disable CA1031 // 通知的失敗不應讓排程的執行緒中斷；由呼叫端決定怎麼回報
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.OnFailure(exception);
            return;
        }

        if (notifications.Count == 0)
        {
            return;
        }

        Post(() =>
        {
            foreach (CalendarReminderNotification notification in notifications)
            {
                lock (_gate)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    _shown[notification.Tag] = notification;
                }

                _services.Presenter.Show(notification);
            }
        });
    }

    private void OnActivated(object? sender, CalendarReminderActivatedEventArgs e)
    {
        CalendarReminderNotification? notification;
        lock (_gate)
        {
            if (_disposed || !_shown.Remove(e.Tag, out notification))
            {
                return;
            }
        }

        // 使用者已經處理了這則通知：讓它從通知中心消失
        _services.Presenter.Remove(e.Tag);
        switch (e.Action)
        {
            case CalendarReminderActions.Open:
                CalendarReminder first = notification.Reminders[0];
                _services.Shell.BringMainWindowToFront();
                _services.Navigator.ShowOccurrence(new CalendarOccurrenceTarget(first.Calendar, first.Resource, first.RecurrenceId, first.StartsAt));
                break;
            case CalendarReminderActions.Snooze:
                DateTimeOffset now = _services.TimeProvider.GetUtcNow();
                string? choice = e.Choice;
                _ = SnoozeAsync(notification.Reminders, reminder => CalendarReminderNotificationPolicy.SnoozeUntil(choice, reminder, now));
                break;
        }
    }

    private async Task SnoozeAsync(IReadOnlyList<CalendarReminder> reminders, Func<CalendarReminder, DateTimeOffset> until)
    {
        CancellationToken cancellationToken = _lifetime.Token;
        try
        {
            foreach (CalendarReminder reminder in reminders)
            {
                await _services.Reminders.SnoozeAsync(reminder, until(reminder), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 結束中：不是錯誤
        }
#pragma warning disable CA1031 // 背景的稍後提醒失敗不應讓程序結束；由呼叫端決定怎麼回報
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.OnFailure(exception);
        }
    }

    private string NextTag() => "calendar-" + Interlocked.Increment(ref _tags).ToString(CultureInfo.InvariantCulture);

    /// <summary>把工作轉到介面執行緒；通知已經處置時不再執行。</summary>
    private void Post(Action work) => _services.UiContext.Post(
        _ =>
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                work();
            }
#pragma warning disable CA1031 // 通知的失敗不應讓介面執行緒上的其他工作中斷；由呼叫端決定怎麼回報
            catch (Exception exception)
#pragma warning restore CA1031
            {
                _services.OnFailure(exception);
            }
        },
        null);
}
