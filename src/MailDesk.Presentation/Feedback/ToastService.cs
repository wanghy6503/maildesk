using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Feedback;

/// <summary>
/// 短暫通知與倒數通知共用的一個位置：同時只顯示一則，新的取代舊的。
/// <see cref="CurrentToast"/> 與 <see cref="CurrentCountdown"/> 最多一個不是 <see langword="null"/>。
/// </summary>
/// <remarks>
/// 只能在介面執行緒上呼叫。計時器的回呼會轉回建立這個服務時的同步內容（介面執行緒），
/// 沒有同步內容時（例如測試）直接在計時器觸發的地方執行。
/// </remarks>
public sealed class ToastService : ObservableObject
{
    private readonly TimeProvider _time;
    private readonly IAnnouncer _announcer;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private readonly StringTable _text = StringTable.For<FeedbackStrings>();
    private Toast? _currentToast;
    private Countdown? _currentCountdown;
    private ITimer? _timer;
    private int _generation;
    private long _startedAt;
    private TimeSpan _remaining;
    private bool _isPaused;
    private Toast? _running;

    public ToastService(TimeProvider time, IAnnouncer announcer)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(announcer);
        _time = time;
        _announcer = announcer;
    }

    public Toast? CurrentToast
    {
        get => _currentToast;
        private set => SetProperty(ref _currentToast, value);
    }

    public Countdown? CurrentCountdown
    {
        get => _currentCountdown;
        private set => SetProperty(ref _currentCountdown, value);
    }

    /// <summary>目前的短暫通知是否因滑鼠停留或鍵盤焦點而暫停計時。</summary>
    public bool IsPaused => _isPaused;

    /// <summary>顯示一則短暫通知，取代目前的通知，並朗讀一次。</summary>
    public void Show(Toast toast)
    {
        ArgumentNullException.ThrowIfNull(toast);
        Clear();
        CurrentToast = toast;
        _remaining = toast.Duration;
        StartTimer(toast);
        _announcer.Announce(toast.Action is null ? toast.Message : _text.Format("ToastAnnouncementWithAction", toast.Message, toast.Action.Label));
    }

    /// <summary>
    /// 開始一個倒數並顯示，取代目前的通知；只在開始時朗讀一次總秒數。
    /// 動作的文字沒有指定時使用「立即執行」與「取消」。
    /// </summary>
    public Countdown StartCountdown(string message, int seconds, string? runNowLabel = null, string? cancelLabel = null) =>
        StartCountdown(message, seconds, new CountdownOptions { RunNowLabel = runNowLabel, CancelLabel = cancelLabel });

    /// <summary>
    /// 依 <paramref name="options"/> 開始一個倒數並顯示，取代目前的通知；只在開始時朗讀一次
    /// （<see cref="CountdownOptions.Announcement"/>，沒有指定時是訊息與總秒數）。
    /// </summary>
    public Countdown StartCountdown(string message, int seconds, CountdownOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var countdown = new Countdown(
            message,
            seconds,
            options.RunNowLabel ?? _text["CountdownRunNow"],
            options.CancelLabel ?? _text["CountdownCancel"],
            _text,
            _time,
            Post,
            OnCountdownFinished,
            options.RemainingFormat,
            options.ClosesWhenElapsed);
        Clear();
        CurrentCountdown = countdown;
        countdown.Start();
        _announcer.Announce(options.Announcement ?? _text.Format("CountdownAnnouncement", message, seconds));
        return countdown;
    }

    /// <summary>暫停短暫通知的計時；滑鼠停在通知上或鍵盤焦點在其中時由介面呼叫。已暫停時沒有效果。</summary>
    public void Pause()
    {
        if (CurrentToast is not { } toast || _isPaused || ReferenceEquals(_running, toast))
        {
            return;
        }

        _isPaused = true;
        _remaining -= _time.GetElapsedTime(_startedAt);
        StopTimer();
    }

    /// <summary>以暫停前剩下的時間繼續計時；沒有暫停時沒有效果。</summary>
    public void Resume()
    {
        if (!_isPaused)
        {
            return;
        }

        _isPaused = false;
        if (CurrentToast is { } toast)
        {
            StartTimer(toast);
        }
    }

    /// <summary>使用者關閉短暫通知。倒數不受影響，倒數要以取消結束。</summary>
    public void Dismiss()
    {
        if (CurrentToast is not null)
        {
            Clear();
        }
    }

    /// <summary>
    /// 執行目前短暫通知的動作；執行期間不再計時，執行完畢（不論成功或失敗）後通知關閉，失敗時例外交給動作指定的處理方式。
    /// 同一則通知的動作執行中再次呼叫沒有效果。
    /// </summary>
    public async Task InvokeActionAsync()
    {
        if (CurrentToast is not { Action: { } action } toast || ReferenceEquals(_running, toast))
        {
            return;
        }

        _running = toast;
        StopTimer();
        try
        {
            // 動作執行期間可能已經被新的通知取代，此時不關閉新的通知
            await action.RunAsync(() =>
            {
                if (ReferenceEquals(CurrentToast, toast))
                {
                    Clear();
                }
            });
        }
        finally
        {
            if (ReferenceEquals(_running, toast))
            {
                _running = null;
            }
        }
    }

    private void StartTimer(Toast toast)
    {
        int generation = ++_generation;
        _startedAt = _time.GetTimestamp();
        TimeSpan due = _remaining > TimeSpan.Zero ? _remaining : TimeSpan.Zero;
        _timer = _time.CreateTimer(_ => Post(() => Expire(toast, generation)), null, due, Timeout.InfiniteTimeSpan);
    }

    private void Expire(Toast toast, int generation)
    {
        // 已經被暫停、取代或重新計時的計時器所排入的回呼不再生效
        if (generation == _generation && ReferenceEquals(CurrentToast, toast))
        {
            Clear();
        }
    }

    private void StopTimer()
    {
        _generation++;
        _timer?.Dispose();
        _timer = null;
    }

    private void Clear()
    {
        StopTimer();
        _isPaused = false;
        CurrentToast = null;
        CurrentCountdown = null;
    }

    private void OnCountdownFinished(Countdown countdown)
    {
        if (ReferenceEquals(CurrentCountdown, countdown))
        {
            CurrentCountdown = null;
        }
    }

    private void Post(Action action)
    {
        if (_context is null)
        {
            action();
        }
        else
        {
            _context.Post(_ => action(), null);
        }
    }
}
