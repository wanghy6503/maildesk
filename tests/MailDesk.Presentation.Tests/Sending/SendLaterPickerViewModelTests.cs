using MailDesk.Presentation.Sending;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Sending;

/// <summary>延後寄送的選擇器：預設選項的時間、自訂時間的驗證（必須在未來）與結果。</summary>
public sealed class SendLaterPickerViewModelTests
{
    private static readonly TimeSpan Taipei = TimeSpan.FromHours(8);

    [Theory]
    [InlineData("2026-12-24T15:30", SendLaterChoice.LaterToday, "2026-12-24T19:00")]
    [InlineData("2026-12-24T16:00", SendLaterChoice.LaterToday, "2026-12-24T19:00")]
    [InlineData("2026-12-24T22:10", SendLaterChoice.LaterToday, "2026-12-25T02:00")]
    [InlineData("2026-12-24T15:30", SendLaterChoice.TomorrowMorning, "2026-12-25T08:00")]
    [InlineData("2026-12-24T15:30", SendLaterChoice.TomorrowAfternoon, "2026-12-25T13:00")]
    [InlineData("2026-12-24T15:30", SendLaterChoice.NextMonday, "2026-12-28T08:00")]
    [InlineData("2026-12-28T07:00", SendLaterChoice.NextMonday, "2027-01-04T08:00")]
    [InlineData("2026-12-27T20:00", SendLaterChoice.NextMonday, "2026-12-28T08:00")]
    public void Each_preset_is_computed_from_the_local_time(string now, SendLaterChoice choice, string expected)
    {
        DateTime local = SendLaterPickerViewModel.LocalTimeFor(choice, DateTime.Parse(now, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), local);
    }

    [Fact]
    public void The_options_are_listed_in_order_with_times_in_the_local_time_zone()
    {
        using UiCultureScope culture = new("zh-TW");
        var picker = new SendLaterPickerViewModel(new FixedTimeProvider(FixedTimeProvider.Thursday));

        Assert.Equal(["今天稍晚", "明天上午", "明天下午", "下週一上午"], picker.Options.Select(option => option.Label));
        Assert.Equal(
            [
                new DateTimeOffset(2026, 12, 24, 19, 0, 0, Taipei),
                new DateTimeOffset(2026, 12, 25, 8, 0, 0, Taipei),
                new DateTimeOffset(2026, 12, 25, 13, 0, 0, Taipei),
                new DateTimeOffset(2026, 12, 28, 8, 0, 0, Taipei),
            ],
            picker.Options.Select(option => option.SendAt));
        Assert.Equal((new DateTime(2026, 12, 24), "19:00"), (picker.CustomDate, picker.CustomTime));
    }

    [Fact]
    public async Task Choosing_a_preset_completes_with_its_time()
    {
        var picker = new SendLaterPickerViewModel(new FixedTimeProvider(FixedTimeProvider.Thursday));

        picker.Choose(picker.Options[2]);

        Assert.Equal(new DateTimeOffset(2026, 12, 25, 13, 0, 0, Taipei), await picker.Result);
    }

    [Fact]
    public async Task A_custom_time_must_be_a_valid_time_in_the_future()
    {
        using UiCultureScope culture = new("zh-TW");
        var picker = new SendLaterPickerViewModel(new FixedTimeProvider(FixedTimeProvider.Thursday));

        picker.CustomDate = null;
        Assert.False(picker.ConfirmCustom());
        Assert.Equal("請選擇日期。", picker.CustomError);

        picker.CustomDate = new DateTime(2026, 12, 24);
        Assert.Null(picker.CustomError);
        picker.CustomTime = "25:00";
        Assert.False(picker.ConfirmCustom());
        Assert.Equal("請以「時:分」輸入時間，例如 14:30。", picker.CustomError);

        picker.CustomTime = "15:30";
        Assert.False(picker.ConfirmCustom());
        Assert.Equal("寄送時間必須晚於現在。", picker.CustomError);
        Assert.False(picker.IsCompleted);

        picker.CustomTime = "9:05";
        picker.CustomDate = new DateTime(2026, 12, 31);
        Assert.True(picker.ConfirmCustom());
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 9, 5, 0, Taipei), await picker.Result);
    }

    [Fact]
    public async Task Cancelling_completes_without_a_time_and_later_choices_are_ignored()
    {
        var picker = new SendLaterPickerViewModel(new FixedTimeProvider(FixedTimeProvider.Thursday));

        picker.Cancel();
        picker.Choose(picker.Options[0]);

        Assert.Null(await picker.Result);
        Assert.False(picker.ConfirmCustom());
    }
}
