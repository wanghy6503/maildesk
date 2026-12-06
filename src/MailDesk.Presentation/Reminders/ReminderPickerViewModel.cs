using System.Globalization;
using MailDesk.Core.Reminders;
using MailDesk.Core.Snooze;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Reminders;

/// <summary>提醒選擇器中的一個預設選項。</summary>
/// <param name="Choice">選項。</param>
/// <param name="Label">名稱，例如「2 天後」。</param>
/// <param name="TimeText">從現在算起的提醒時間（本機時間）；撰寫時是寄出之後才開始計算，這裡只是參考。</param>
public sealed record ReminderOption(ReminderChoice Choice, string Label, string TimeText)
{
    /// <summary>輔助介面的名稱：名稱與時間。</summary>
    public string AccessibleName => Label + " " + TimeText;
}

/// <summary>
/// 「若沒有回覆就提醒我」的選擇器（覆蓋介面）：1 天、2 天、3 天、1 週與自訂的日期時間（必須晚於現在）。
/// 選了選項或確認了合法的自訂時間就關閉，並以要求呼叫建立時給的動作：預設選項是經過的時間，自訂是那個時間；
/// 取消（Esc）時不做任何事。
/// </summary>
/// <remarks>只能在介面執行緒上使用。關閉時焦點回到開啟它之前的元素，由呈現覆蓋介面的一方處理。</remarks>
public sealed class ReminderPickerViewModel : OverlayViewModel
{
    private readonly TimeProvider _time;
    private readonly StringTable _text = ReminderStrings.Table;
    private Action<ReminderRequest>? _chosen;
    private IReadOnlyList<ReminderOption> _options = [];
    private DateTime? _customDate;
    private string _customTime = string.Empty;
    private string? _customError;

    /// <param name="presenter">把覆蓋介面放到畫面上的一方。</param>
    /// <param name="time">現在的時間與本機時區。</param>
    public ReminderPickerViewModel(IOverlayPresenter presenter, TimeProvider time)
        : base(presenter)
    {
        ArgumentNullException.ThrowIfNull(time);
        _time = time;
    }

    public string Title => _text["Picker.Title"];

    public string CustomLabel => _text["Picker.Custom"];

    public string DateLabel => _text["Picker.Date"];

    public string TimeLabel => _text["Picker.Time"];

    public string TimeHint => _text["Picker.TimeHint"];

    public string ConfirmText => _text["Picker.Confirm"];

    public string CancelText => _text["Picker.Cancel"];

    /// <summary>提醒只存在這台電腦、收到回覆時自動取消的說明。</summary>
    public string LocalOnlyText => _text["Picker.LocalOnly"];

    /// <summary>預設選項，依 1 天、2 天、3 天、1 週的順序；開啟時以當時的時間計算顯示的時間。</summary>
    public IReadOnlyList<ReminderOption> Options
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

    /// <summary>開啟選擇器；選定之後以要求呼叫 <paramref name="chosen"/>（只呼叫一次）。</summary>
    public void Open(Action<ReminderRequest> chosen)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        _chosen = chosen;
        Open();
    }

    /// <summary>選擇一個預設選項：關閉並以它的經過時間完成。</summary>
    public void Choose(ReminderOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        if (IsOpen)
        {
            Complete(ReminderRequest.After(ReminderTimes.Delay(option.Choice)));
        }
    }

    /// <summary>確認自訂的日期與時間：合法而且晚於現在時關閉並完成，傳回 <see langword="true"/>；否則設定 <see cref="CustomError"/>。</summary>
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

        DateTimeOffset dueAt = SnoozeTimes.ToInstant(date.Date + time, _time.LocalTimeZone);
        if (dueAt <= _time.GetUtcNow())
        {
            CustomError = _text["Picker.NotInFuture"];
            return false;
        }

        Complete(ReminderRequest.At(dueAt));
        return true;
    }

    /// <summary>以開啟當時的時間重新計算選項，自訂的欄位預設為第一個選項的時間。</summary>
    protected override void Refresh()
    {
        DateTimeOffset now = _time.GetUtcNow();
        Options = [.. ReminderTimes.Choices.Select(choice => Option(choice, now))];
        DateTime suggested = Local(now + ReminderTimes.Delay(ReminderTimes.Choices[0]));
        CustomDate = suggested.Date;
        CustomTime = suggested.ToString("HH:mm", CultureInfo.InvariantCulture);
        CustomError = null;
    }

    private void Complete(ReminderRequest request)
    {
        Action<ReminderRequest>? chosen = _chosen;
        _chosen = null;
        Close();
        chosen?.Invoke(request);
    }

    private ReminderOption Option(ReminderChoice choice, DateTimeOffset now) =>
        new(choice, _text["Picker.Choice." + choice], Local(now + ReminderTimes.Delay(choice)).ToString("g", CultureInfo.CurrentCulture));

    private DateTime Local(DateTimeOffset time) => TimeZoneInfo.ConvertTime(time, _time.LocalTimeZone).DateTime;
}
