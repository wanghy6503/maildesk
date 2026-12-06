using MailDesk.Core.Mailbox;
using MailDesk.Core.Snooze;
using MailDesk.Presentation.Snooze;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Snooze;

/// <summary>稍後處理的時間選擇器：選項與本機時間、選擇與自訂時間的驗證（必須在未來）、開啟時重新計算與關閉。</summary>
public sealed class SnoozePickerViewModelTests
{
    private static readonly TimeSpan Taipei = TimeSpan.FromHours(8);

    private readonly FixedTimeProvider _time = new(FixedTimeProvider.Thursday);
    private readonly RecordingPresenter _presenter = new();
    private readonly List<(IReadOnlyList<ThreadId> Threads, DateTimeOffset WakeAt)> _snoozed = [];

    [Fact]
    public void Opening_lists_the_options_in_order_with_their_times_in_the_local_time_zone()
    {
        using var culture = new UiCultureScope("zh-TW");
        SnoozePickerViewModel picker = Picker();

        picker.Open([new ThreadId(1)]);

        Assert.Same(picker, Assert.Single(_presenter.Shown));
        Assert.Equal(["今天稍晚", "今晚", "明天", "本週末", "下週", "下個月"], picker.Options.Select(option => option.Label));
        Assert.Equal(
            [
                new DateTimeOffset(2026, 12, 24, 19, 0, 0, Taipei),
                new DateTimeOffset(2026, 12, 24, 19, 0, 0, Taipei),
                new DateTimeOffset(2026, 12, 25, 8, 0, 0, Taipei),
                new DateTimeOffset(2026, 12, 26, 8, 0, 0, Taipei),
                new DateTimeOffset(2026, 12, 28, 8, 0, 0, Taipei),
                new DateTimeOffset(2027, 1, 24, 8, 0, 0, Taipei),
            ],
            picker.Options.Select(option => option.WakeAt));
        Assert.Equal((new DateTime(2026, 12, 24), "19:00"), (picker.CustomDate, picker.CustomTime));
        Assert.Contains("只存在這台電腦", picker.LocalOnlyText, StringComparison.Ordinal);
    }

    [Fact]
    public void Choosing_an_option_closes_the_picker_and_snoozes_the_threads_it_was_opened_for()
    {
        SnoozePickerViewModel picker = Picker();
        picker.Open([new ThreadId(1), new ThreadId(2)]);

        picker.Choose(picker.Options[2]);

        Assert.False(picker.IsOpen);
        (IReadOnlyList<ThreadId> threads, DateTimeOffset wakeAt) = Assert.Single(_snoozed);
        Assert.Equal([new ThreadId(1), new ThreadId(2)], threads);
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 8, 0, 0, Taipei), wakeAt);
    }

    [Fact]
    public void An_option_that_has_passed_while_the_picker_was_open_is_computed_again()
    {
        SnoozePickerViewModel picker = Picker();
        _time.Now = new DateTimeOffset(2026, 12, 24, 18, 59, 0, Taipei);
        picker.Open([new ThreadId(1)]);
        SnoozeOption tonight = picker.Options.Single(option => option.Choice == SnoozeChoice.Tonight);

        _time.Now = new DateTimeOffset(2026, 12, 24, 19, 1, 0, Taipei);
        picker.Choose(tonight);

        Assert.Equal(new DateTimeOffset(2026, 12, 25, 19, 0, 0, Taipei), Assert.Single(_snoozed).WakeAt);
    }

    [Fact]
    public void A_custom_time_must_be_a_valid_time_in_the_future()
    {
        using var culture = new UiCultureScope("zh-TW");
        SnoozePickerViewModel picker = Picker();
        picker.Open([new ThreadId(1)]);

        picker.CustomDate = null;
        Assert.False(picker.ConfirmCustom());
        Assert.Equal("請選擇日期。", picker.CustomError);

        picker.CustomDate = new DateTime(2026, 12, 24);
        picker.CustomTime = "25:00";
        Assert.False(picker.ConfirmCustom());
        Assert.Equal("時間要寫成「時:分」，例如 14:30。", picker.CustomError);

        picker.CustomTime = "15:00";
        Assert.False(picker.ConfirmCustom());
        Assert.Equal("喚回時間必須晚於現在。", picker.CustomError);
        Assert.True(picker.HasCustomError);
        Assert.True(picker.IsOpen);
        Assert.Empty(_snoozed);

        picker.CustomTime = "9:05";
        picker.CustomDate = new DateTime(2027, 2, 1);
        Assert.Null(picker.CustomError);
        Assert.True(picker.ConfirmCustom());

        Assert.False(picker.IsOpen);
        Assert.Equal(new DateTimeOffset(2027, 2, 1, 9, 5, 0, Taipei), Assert.Single(_snoozed).WakeAt);
    }

    [Fact]
    public void Reopening_computes_the_options_from_the_new_time_and_forgets_the_last_error()
    {
        SnoozePickerViewModel picker = Picker();
        picker.Open([new ThreadId(1)]);
        picker.CustomTime = "nonsense";
        picker.ConfirmCustom();
        picker.Close();

        _time.Now = new DateTimeOffset(2026, 12, 26, 9, 0, 0, Taipei);
        picker.Open([new ThreadId(2)]);

        Assert.Null(picker.CustomError);
        Assert.Equal(new DateTimeOffset(2027, 1, 2, 8, 0, 0, Taipei), picker.Options.Single(option => option.Choice == SnoozeChoice.ThisWeekend).WakeAt);
        Assert.Equal([new ThreadId(2)], picker.Threads);
    }

    [Fact]
    public void Cancelling_or_opening_without_threads_does_not_snooze()
    {
        SnoozePickerViewModel picker = Picker();

        picker.Open([]);
        Assert.Empty(_presenter.Shown);

        picker.Open([new ThreadId(1)]);
        picker.CloseCommand.Execute(null);
        picker.Choose(picker.Options[0]);

        Assert.False(picker.ConfirmCustom());
        Assert.Empty(_snoozed);
    }

    private SnoozePickerViewModel Picker() => new(_presenter, _time, (threads, wakeAt) => _snoozed.Add((threads, wakeAt)));
}
