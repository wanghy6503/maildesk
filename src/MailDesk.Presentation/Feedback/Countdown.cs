using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Feedback;

/// <summary>倒數的結果；三者互斥，每個倒數只會有一個。</summary>
public enum CountdownOutcome
{
    /// <summary>倒數結束，沒有人介入。</summary>
    Elapsed,

    /// <summary>使用者取消。</summary>
    Cancelled,

    /// <summary>使用者要求立即執行。</summary>
    RunNow,

    /// <summary>發起者在使用者介入之前關閉了倒數（例如等待的事情已經由別處完成）。</summary>
    Closed,
}

/// <summary>
/// 送出前的倒數這類「若不取消就會執行」的短暫通知。每秒更新一次剩餘秒數；
/// 結果由 <see cref="Completion"/> 回報，發起倒數的一方依結果決定是否執行。
/// </summary>
/// <remarks>
/// 以 <see cref="CountdownOptions.ClosesWhenElapsed"/> 為否開始的倒數在歸零時不結束，停在零秒，
/// 直到使用者取消、立即執行，或發起者以 <see cref="Close"/> 關閉：發起者等待的事情（例如排程的寄送）由別處決定完成的時刻。
/// </remarks>
/// <remarks>
/// 倒數結束、取消、立即執行可能在同一個時刻發生（例如最後一秒使用者剛好按下取消）。
/// 先完成的那一個決定結果，之後的都不再生效，所以發起者不會同時收到「取消」與「執行」。
/// 倒數被其他短暫通知取代時不會停止：使用者已經看過倒數開始，沒有介入就照常結束。
/// </remarks>
public sealed class Countdown : ObservableObject
{
    private static readonly TimeSpan OneSecond = TimeSpan.FromSeconds(1);

    private readonly TaskCompletionSource<CountdownOutcome> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly StringTable _text;
    private readonly TimeProvider _time;
    private readonly Action<Action> _post;
    private readonly Action<Countdown> _onFinished;
    private readonly string? _remainingFormat;
    private readonly bool _closesWhenElapsed;
    private ITimer? _timer;
    private int _finished;
    private int _remainingSeconds;

    internal Countdown(
        string message,
        int seconds,
        string runNowLabel,
        string cancelLabel,
        StringTable text,
        TimeProvider time,
        Action<Action> post,
        Action<Countdown> onFinished,
        string? remainingFormat = null,
        bool closesWhenElapsed = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ArgumentOutOfRangeException.ThrowIfLessThan(seconds, 1);
        ArgumentException.ThrowIfNullOrWhiteSpace(runNowLabel);
        ArgumentException.ThrowIfNullOrWhiteSpace(cancelLabel);
        Message = message;
        TotalSeconds = seconds;
        _remainingSeconds = seconds;
        RunNowLabel = runNowLabel;
        CancelLabel = cancelLabel;
        _text = text;
        _time = time;
        _post = post;
        _onFinished = onFinished;
        _remainingFormat = remainingFormat;
        _closesWhenElapsed = closesWhenElapsed;
    }

    public string Message { get; }

    public string RunNowLabel { get; }

    public string CancelLabel { get; }

    public int TotalSeconds { get; }

    public int RemainingSeconds
    {
        get => _remainingSeconds;
        private set
        {
            if (SetProperty(ref _remainingSeconds, value))
            {
                OnPropertyChanged(nameof(Progress));
                OnPropertyChanged(nameof(RemainingText));
            }
        }
    }

    /// <summary>已經過的比例，0 到 1。</summary>
    public double Progress => (double)(TotalSeconds - RemainingSeconds) / TotalSeconds;

    /// <summary>剩餘秒數的顯示文字。只用於畫面，不朗讀。</summary>
    public string RemainingText => _remainingFormat is null
        ? _text.Format("CountdownRemaining", RemainingSeconds)
        : string.Format(System.Globalization.CultureInfo.CurrentCulture, _remainingFormat, RemainingSeconds);

    public bool IsFinished => Volatile.Read(ref _finished) == 1;

    /// <summary>倒數的結果；在三種結果中第一個發生的那一刻完成。</summary>
    public Task<CountdownOutcome> Completion => _completion.Task;

    /// <returns>這次取消決定了結果時為 <see langword="true"/>；倒數已經有結果時為 <see langword="false"/>。</returns>
    public bool Cancel() => Finish(CountdownOutcome.Cancelled);

    /// <returns>這次要求決定了結果時為 <see langword="true"/>；倒數已經有結果時為 <see langword="false"/>。</returns>
    public bool RunNow() => Finish(CountdownOutcome.RunNow);

    /// <summary>發起者關閉倒數（不是使用者的決定）。</summary>
    /// <returns>這次關閉決定了結果時為 <see langword="true"/>；倒數已經有結果時為 <see langword="false"/>。</returns>
    public bool Close() => Finish(CountdownOutcome.Closed);

    internal void Start() => _timer = _time.CreateTimer(_ => _post(Tick), null, OneSecond, OneSecond);

    private void Tick()
    {
        if (IsFinished || RemainingSeconds == 0)
        {
            return;
        }

        RemainingSeconds--;
        if (RemainingSeconds > 0)
        {
            return;
        }

        if (_closesWhenElapsed)
        {
            Finish(CountdownOutcome.Elapsed);
        }
        else
        {
            // 停在零秒等待發起者或使用者，不再需要每秒更新
            _timer?.Dispose();
        }
    }

    private bool Finish(CountdownOutcome outcome)
    {
        // 只有第一個把狀態改成已結束的呼叫者能決定結果
        if (Interlocked.Exchange(ref _finished, 1) == 1)
        {
            return false;
        }

        _timer?.Dispose();
        _completion.SetResult(outcome);
        _post(() => _onFinished(this));
        return true;
    }
}
