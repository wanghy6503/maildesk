using MailDesk.Core.Reminders;
using MailDesk.Presentation.Reminders;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Reminders;

/// <summary>
/// 提醒的選擇器：1 天、2 天、3 天、1 週的經過時間與自訂的時間；自訂的時間必須合法而且晚於現在；撰寫檢視的選項記住選擇。
/// </summary>
public sealed class ReminderPickerViewModelTests : IDisposable
{
    private static readonly TimeSpan Taipei = TimeSpan.FromHours(8);

    private readonly UiCultureScope _culture = new("zh-TW");
    private readonly FixedTimeProvider _time = new(FixedTimeProvider.Thursday);
    private readonly RecordingPresenter _presenter = new();
    private readonly ReminderPickerViewModel _picker;
    private readonly List<ReminderRequest> _chosen = [];

    public ReminderPickerViewModelTests()
    {
        _picker = new ReminderPickerViewModel(_presenter, _time);
    }

    public void Dispose() => _culture.Dispose();

    [Fact]
    public void The_options_are_one_two_three_days_and_a_week_after_now()
    {
        _picker.Open(_chosen.Add);

        Assert.Equal(
            [ReminderChoice.OneDay, ReminderChoice.TwoDays, ReminderChoice.ThreeDays, ReminderChoice.OneWeek],
            _picker.Options.Select(option => option.Choice));
        Assert.Equal(["1 天後", "2 天後", "3 天後", "1 週後"], _picker.Options.Select(option => option.Label));
        Assert.Equal(new DateTime(2026, 12, 25), _picker.CustomDate);
        Assert.Equal("15:30", _picker.CustomTime);

        _picker.Choose(_picker.Options[3]);

        Assert.False(_picker.IsOpen);
        Assert.Equal(TimeSpan.FromDays(7), Assert.Single(_chosen).Delay);
    }

    [Fact]
    public void A_custom_time_must_be_valid_and_in_the_future()
    {
        _picker.Open(_chosen.Add);

        _picker.CustomTime = "25:00";
        Assert.False(_picker.ConfirmCustom());
        Assert.Equal("時間要寫成「時:分」，例如 14:30。", _picker.CustomError);

        _picker.CustomDate = new DateTime(2026, 12, 24);
        _picker.CustomTime = "15:00";
        Assert.False(_picker.ConfirmCustom());
        Assert.Equal("提醒的時間必須晚於現在。", _picker.CustomError);
        Assert.Empty(_chosen);

        _picker.CustomDate = new DateTime(2026, 12, 28);
        _picker.CustomTime = "9:15";
        Assert.True(_picker.ConfirmCustom());

        Assert.Equal(new DateTimeOffset(2026, 12, 28, 9, 15, 0, Taipei), Assert.Single(_chosen).DueAt);
        Assert.False(_picker.IsOpen);
    }

    [Fact]
    public void The_compose_option_remembers_the_choice_and_describes_it_in_the_menu_header()
    {
        var option = new ComposeReminderOption(_time);
        Assert.Null(option.Request);
        Assert.Equal("若沒有回覆就提醒我", option.MenuHeader);

        option.Choose(ReminderChoice.ThreeDays);
        Assert.Equal(TimeSpan.FromDays(3), option.Request?.Delay);
        Assert.Equal(ReminderChoice.ThreeDays, option.Choice);
        Assert.Equal("若沒有回覆就提醒我：3 天後", option.MenuHeader);

        option.Set(ReminderRequest.At(new DateTimeOffset(2026, 12, 30, 9, 0, 0, Taipei)));
        Assert.True(option.IsCustom);
        Assert.Null(option.Choice);
        Assert.StartsWith("若沒有回覆就提醒我：", option.MenuHeader, StringComparison.Ordinal);
        Assert.Contains("9:00", option.MenuHeader, StringComparison.Ordinal);

        option.Clear();
        Assert.False(option.IsSet);
    }
}
