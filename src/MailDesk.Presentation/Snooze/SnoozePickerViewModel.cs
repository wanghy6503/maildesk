using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Snooze;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Snooze;

/// <summary>稍後處理選擇器中的一個時間選項。</summary>
/// <param name="Choice">選項。</param>
/// <param name="Label">名稱，例如「明天」。</param>
/// <param name="TimeText">喚回時間的顯示文字（本機時間）。</param>
/// <param name="WakeAt">喚回時間。</param>
public sealed record SnoozeOption(SnoozeChoice Choice, string Label, string TimeText, DateTimeOffset WakeAt)
{
    /// <summary>輔助介面的名稱：名稱與時間。</summary>
    public string AccessibleName => Label + " " + TimeText;
}

/// <summary>
/// 稍後處理的時間選擇器（覆蓋介面）：今天稍晚、今晚、明天、本週末、下週、下個月與自訂的日期時間（必須晚於現在）。
/// 時間以注入的時間來源與它的本機時區、在每次開啟時計算。選了選項或確認了合法的自訂時間就關閉，
/// 並以作用對象與喚回時間呼叫建立時給的動作；取消（Esc）時不做任何事。
/// </summary>
/// <remarks>只能在介面執行緒上使用。關閉時焦點回到開啟它之前的元素，由外殼的覆蓋介面處理。</remarks>
public sealed class SnoozePickerViewModel : OverlayViewModel
{
    private readonly TimeProvider _time;
    private readonly Action<IReadOnlyList<ThreadId>, DateTimeOffset> _snooze;
    private readonly StringTable _text = SnoozeStrings.Table;
    private IReadOnlyList<ThreadId> _threads = [];
    private IReadOnlyList<SnoozeOption> _options = [];
    private DateTime? _customDate;
    private string _customTime = string.Empty;
    private string? _customError;

    /// <param name="presenter">把覆蓋介面放到畫面上的一方。</param>
    /// <param name="time">現在的時間與本機時區。</param>
    /// <param name="snooze">選定時間之後執行稍後處理：作用對象與喚回時間。</param>
    public SnoozePickerViewModel(IOverlayPresenter presenter, TimeProvider time, Action<IReadOnlyList<ThreadId>, DateTimeOffset> snooze)
        : base(presenter)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(snooze);
        _time = time;
        _snooze = snooze;
    }

    public string Title => _text["Picker.Title"];

    public string CustomLabel => _text["Picker.Custom"];

    public string DateLabel => _text["Picker.Date"];

    public string TimeLabel => _text["Picker.Time"];

    public string TimeHint => _text["Picker.TimeHint"];

    public string ConfirmText => _text["Picker.Confirm"];

    public string CancelText => _text["Picker.Cancel"];

    /// <summary>稍後處理只存在這台電腦的說明。</summary>
    public string LocalOnlyText => _text["Picker.LocalOnly"];

    /// <summary>作用對象，依清單順序。</summary>
    public IReadOnlyList<ThreadId> Threads => _threads;

    /// <summary>時間選項，依今天稍晚、今晚、明天、本週末、下週、下個月的順序；開啟時以當時的時間計算。</summary>
    public IReadOnlyList<SnoozeOption> Options
    {
        get => _options;
        private set => SetProperty(ref _options, value);
    }

    /// <summary>自訂的日期（本機日期，時間部分不使用）。</summary>
    public DateTime? CustomDate
    {
        get => _customDate;
        set
        {
            if (SetProperty(ref _customDate, value))
            {
                CustomError = null;
            }
        }
    }

    /// <summary>自訂的時間，24 小時制的「時:分」。</summary>
    public string CustomTime
    {
        get => _customTime;
        set
        {
            if (SetProperty(ref _customTime, value ?? string.Empty))
            {
                CustomError = null;
            }
        }
    }

    /// <summary>自訂時間不合法的說明；沒有問題時為 <see langword="null"/>。</summary>
    public string? CustomError
    {
        get => _customError;
        private set
        {
            if (SetProperty(ref _customError, value))
            {
                OnPropertyChanged(nameof(HasCustomError));
            }
        }
    }

    public bool HasCustomError => _customError is not null;

    /// <summary>為作用對象開啟選擇器；是空的時不開啟。</summary>
    public void Open(IReadOnlyList<ThreadId> threads)
    {
        ArgumentNullException.ThrowIfNull(threads);
        if (threads.Count == 0)
        {
            return;
        }

        _threads = threads;
        Open();
    }

    /// <summary>選擇一個時間選項：關閉並以它的時間稍後處理。</summary>
    public void Choose(SnoozeOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        if (!IsOpen)
        {
            return;
        }

        // 選擇器開著的時候時間仍在前進：已經過去的選項（例如在 18:59 開啟、19:00 之後才選「今晚」）改用現在重算的時間
        DateTimeOffset wakeAt = option.WakeAt > _time.GetUtcNow() ? option.WakeAt : SnoozeTimes.For(option.Choice, _time.GetUtcNow(), _time.LocalTimeZone);
        Complete(wakeAt);
    }

    /// <summary>確認自訂的日期與時間：合法而且晚於現在時關閉並稍後處理，傳回 <see langword="true"/>；否則設定 <see cref="CustomError"/>。</summary>
    public bool ConfirmCustom()
    {
        if (!IsOpen)
        {
            return false;
        }

        if (_customDate is not { } date)
        {
            CustomError = _text["Picker.MissingDate"];
            return false;
        }

        if (!TimeSpan.TryParseExact(_customTime.Trim(), ["h\\:mm", "hh\\:mm"], CultureInfo.InvariantCulture, out TimeSpan time) || time >= TimeSpan.FromDays(1))
        {
            CustomError = _text["Picker.InvalidTime"];
            return false;
        }

        DateTimeOffset wakeAt = SnoozeTimes.ToInstant(date.Date + time, _time.LocalTimeZone);
        if (wakeAt <= _time.GetUtcNow())
        {
            CustomError = _text["Picker.NotInFuture"];
            return false;
        }

        Complete(wakeAt);
        return true;
    }

    /// <summary>以開啟當時的時間重新計算選項，自訂的欄位預設為第一個選項的時間。</summary>
    protected override void Refresh()
    {
        DateTimeOffset now = _time.GetUtcNow();
        TimeZoneInfo zone = _time.LocalTimeZone;
        Options = [.. SnoozeTimes.Choices.Select(choice => Option(choice, now, zone))];
        DateTime suggested = TimeZoneInfo.ConvertTime(Options[0].WakeAt, zone).DateTime;
        CustomDate = suggested.Date;
        CustomTime = suggested.ToString("HH:mm", CultureInfo.InvariantCulture);
        CustomError = null;
    }

    private void Complete(DateTimeOffset wakeAt)
    {
        IReadOnlyList<ThreadId> threads = _threads;
        Close();
        _snooze(threads, wakeAt);
    }

    private SnoozeOption Option(SnoozeChoice choice, DateTimeOffset now, TimeZoneInfo zone)
    {
        DateTimeOffset wakeAt = SnoozeTimes.For(choice, now, zone);
        string time = TimeZoneInfo.ConvertTime(wakeAt, zone).DateTime.ToString("g", CultureInfo.CurrentCulture);
        return new SnoozeOption(choice, _text["Picker.Choice." + choice], time, wakeAt);
    }
}
