using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Reminders;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Reminders;

/// <summary>
/// 撰寫檢視寄送選項中的「若沒有回覆就提醒我」：不提醒、1 天、2 天、3 天、1 週或自訂的時間。
/// 寄送時隨凍結記錄（<see cref="Request"/>），提交被伺服器接受之後才生效；寄送失敗或返回草稿時不會有提醒。
/// 選擇只保存在這個撰寫檢視中，關閉之後重新開啟草稿時回到不提醒。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
public sealed class ComposeReminderOption : ObservableObject
{
    private readonly TimeProvider _time;
    private readonly StringTable _text = ReminderStrings.Table;
    private ReminderRequest? _request;

    /// <param name="time">本機時區（自訂時間的顯示）。</param>
    public ComposeReminderOption(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        _time = time;
    }

    /// <summary>寄送時記錄的要求；不提醒時為 <see langword="null"/>。</summary>
    public ReminderRequest? Request
    {
        get => _request;
        private set
        {
            if (SetProperty(ref _request, value))
            {
                OnPropertyChanged(nameof(IsSet));
                OnPropertyChanged(nameof(Choice));
                OnPropertyChanged(nameof(IsCustom));
                OnPropertyChanged(nameof(MenuHeader));
            }
        }
    }

    /// <summary>已選擇提醒。</summary>
    public bool IsSet => _request is not null;

    /// <summary>選擇的預設選項；不提醒或自訂時為 <see langword="null"/>。</summary>
    public ReminderChoice? Choice => _request?.Delay is { } delay
        ? ReminderTimes.Choices.Cast<ReminderChoice?>().FirstOrDefault(choice => ReminderTimes.Delay(choice!.Value) == delay)
        : null;

    /// <summary>選擇的是自訂的時間。</summary>
    public bool IsCustom => _request?.DueAt is not null;

    /// <summary>選單的標題：沒有提醒時是「若沒有回覆就提醒我」，否則附上目前的選擇。</summary>
    public string MenuHeader => _request switch
    {
        null => _text["Compose.Menu"],
        { DueAt: { } dueAt } => _text.Format("Compose.MenuWithChoice", Format(dueAt)),
        _ => _text.Format("Compose.MenuWithChoice", Choice is { } choice ? ChoiceLabel(choice) : string.Empty),
    };

    /// <summary>「不提醒」的名稱。</summary>
    public string NoneLabel => _text["Compose.None"];

    /// <summary>「自訂日期與時間…」的名稱。</summary>
    public string CustomLabel => _text["Compose.Custom"];

    /// <summary>預設選項，依 1 天、2 天、3 天、1 週的順序。</summary>
    public static IReadOnlyList<ReminderChoice> Choices => ReminderTimes.Choices;

    /// <summary>預設選項的名稱，例如「2 天後」。</summary>
    public static string ChoiceLabel(ReminderChoice choice) => ReminderStrings.Table["Picker.Choice." + choice];

    /// <summary>選擇一個預設選項：寄出之後經過它的時間提醒。</summary>
    public void Choose(ReminderChoice choice) => Request = ReminderRequest.After(ReminderTimes.Delay(choice));

    /// <summary>以選擇器的結果設定（預設選項或自訂的時間）。</summary>
    public void Set(ReminderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Request = request;
    }

    /// <summary>不提醒。</summary>
    public void Clear() => Request = null;

    /// <summary>自訂時間的選擇器：以 <paramref name="presenter"/> 顯示，選定之後以 <see cref="Set"/> 記住結果。</summary>
    public ReminderPickerViewModel CreatePicker(IOverlayPresenter presenter) => new(presenter, _time);

    private string Format(DateTimeOffset time) =>
        TimeZoneInfo.ConvertTime(time, _time.LocalTimeZone).DateTime.ToString("g", CultureInfo.CurrentCulture);
}
