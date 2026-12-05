using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Sending;

/// <summary>延後寄送的預設選項。</summary>
public enum SendLaterChoice
{
    /// <summary>今天稍晚：三小時後，進位到整點。</summary>
    LaterToday,

    /// <summary>明天上午 8:00。</summary>
    TomorrowMorning,

    /// <summary>明天下午 1:00。</summary>
    TomorrowAfternoon,

    /// <summary>下週一上午 8:00（今天是週一時是七天後）。</summary>
    NextMonday,
}

/// <summary>延後寄送選擇器中的一個預設選項。</summary>
/// <param name="Choice">選項。</param>
/// <param name="Label">名稱，例如「明天上午」。</param>
/// <param name="TimeText">寄送時間的顯示文字（本地時間）。</param>
/// <param name="SendAt">寄送時間。</param>
public sealed record SendLaterOption(SendLaterChoice Choice, string Label, string TimeText, DateTimeOffset SendAt)
{
    /// <summary>輔助介面的名稱：名稱與時間。</summary>
    public string AccessibleName => Label + " " + TimeText;
}

/// <summary>
/// 把延後寄送的選擇器顯示在撰寫檢視所在的視窗上，由桌面程式實作。選擇器在 <see cref="SendLaterPickerViewModel.Result"/>
/// 完成時關閉；使用者關閉視窗或按 Esc 時呼叫 <see cref="SendLaterPickerViewModel.Cancel"/>。
/// </summary>
public interface ISendLaterPresenter
{
    void Show(ComposeViewModel compose, SendLaterPickerViewModel picker);
}

/// <summary>
/// 延後寄送的選擇器：四個預設選項與自訂的日期時間（必須晚於現在）。時間以注入的時間來源與它的本地時區計算。
/// 選擇、確認自訂時間或取消之後 <see cref="Result"/> 完成（取消時是 <see langword="null"/>），之後的操作沒有效果。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
public sealed class SendLaterPickerViewModel : ObservableObject
{
    private readonly TaskCompletionSource<DateTimeOffset?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TimeProvider _time;
    private readonly StringTable _text = SendingStrings.Table;
    private DateTime? _customDate;
    private string _customTime;
    private string? _customError;

    /// <param name="time">現在的時間與本地時區。</param>
    public SendLaterPickerViewModel(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        _time = time;
        DateTimeOffset now = LocalNow();
        Options =
        [
            Option(SendLaterChoice.LaterToday, now),
            Option(SendLaterChoice.TomorrowMorning, now),
            Option(SendLaterChoice.TomorrowAfternoon, now),
            Option(SendLaterChoice.NextMonday, now),
        ];
        DateTimeOffset suggested = Options[0].SendAt;
        _customDate = suggested.Date;
        _customTime = suggested.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    public string Title => _text["SendLater.Title"];

    public string CustomLabel => _text["SendLater.Custom"];

    public string DateLabel => _text["SendLater.Date"];

    public string TimeLabel => _text["SendLater.Time"];

    public string TimeHint => _text["SendLater.TimeHint"];

    public string ScheduleText => _text["SendLater.Schedule"];

    public string CancelText => _text["SendLater.Cancel"];

    /// <summary>預設的選項，依今天稍晚、明天上午、明天下午、下週一上午的順序。</summary>
    public IReadOnlyList<SendLaterOption> Options { get; }

    /// <summary>自訂的日期（本地日期，時間部分不使用）。</summary>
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

    /// <summary>選擇器的結果：選擇的寄送時間；取消時為 <see langword="null"/>。</summary>
    public Task<DateTimeOffset?> Result => _result.Task;

    public bool IsCompleted => _result.Task.IsCompleted;

    /// <summary>
    /// 預設選項的寄送時間：<paramref name="now"/> 是本地時間（含位移）。今天稍晚是三小時後進位到整點；
    /// 明天是隔天的 8:00 或 13:00；下週一是之後的第一個週一 8:00，今天是週一時是七天後。
    /// </summary>
    public static DateTime LocalTimeFor(SendLaterChoice choice, DateTime now)
    {
        DateTime today = now.Date;
        return choice switch
        {
            SendLaterChoice.LaterToday => RoundUpToHour(now.AddHours(3)),
            SendLaterChoice.TomorrowMorning => today.AddDays(1).AddHours(8),
            SendLaterChoice.TomorrowAfternoon => today.AddDays(1).AddHours(13),
            SendLaterChoice.NextMonday => today.AddDays(DaysUntilNextMonday(today.DayOfWeek)).AddHours(8),
            _ => throw new ArgumentOutOfRangeException(nameof(choice), choice, "Unknown send later choice."),
        };
    }

    /// <summary>選擇一個預設選項：以它的時間完成。</summary>
    public void Choose(SendLaterOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        _result.TrySetResult(option.SendAt);
    }

    /// <summary>確認自訂的日期與時間：合法而且晚於現在時完成並傳回 <see langword="true"/>，否則設定 <see cref="CustomError"/>。</summary>
    public bool ConfirmCustom()
    {
        if (IsCompleted)
        {
            return false;
        }

        if (_customDate is not { } date)
        {
            CustomError = _text["SendLater.MissingDate"];
            return false;
        }

        if (!TimeSpan.TryParseExact(_customTime.Trim(), ["h\\:mm", "hh\\:mm"], CultureInfo.InvariantCulture, out TimeSpan time) || time >= TimeSpan.FromDays(1))
        {
            CustomError = _text["SendLater.InvalidTime"];
            return false;
        }

        DateTimeOffset sendAt = ToOffset(date.Date + time);
        if (sendAt <= _time.GetUtcNow())
        {
            CustomError = _text["SendLater.NotInFuture"];
            return false;
        }

        return _result.TrySetResult(sendAt);
    }

    /// <summary>取消：以 <see langword="null"/> 完成。</summary>
    public void Cancel() => _result.TrySetResult(null);

    private static DateTime RoundUpToHour(DateTime value)
    {
        DateTime hour = new(value.Year, value.Month, value.Day, value.Hour, 0, 0, value.Kind);
        return hour == value ? hour : hour.AddHours(1);
    }

    private static int DaysUntilNextMonday(DayOfWeek today)
    {
        int days = ((int)DayOfWeek.Monday - (int)today + 7) % 7;
        return days == 0 ? 7 : days;
    }

    private DateTimeOffset LocalNow() => TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _time.LocalTimeZone);

    private DateTimeOffset ToOffset(DateTime local)
    {
        DateTime unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        return new DateTimeOffset(unspecified, _time.LocalTimeZone.GetUtcOffset(unspecified));
    }

    private SendLaterOption Option(SendLaterChoice choice, DateTimeOffset now)
    {
        DateTimeOffset sendAt = ToOffset(LocalTimeFor(choice, now.DateTime));
        return new SendLaterOption(choice, _text["SendLater." + choice], sendAt.ToString("g", CultureInfo.CurrentCulture), sendAt);
    }
}
