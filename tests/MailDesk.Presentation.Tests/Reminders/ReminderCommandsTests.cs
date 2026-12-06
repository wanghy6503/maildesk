using MailDesk.Core.Mailbox;
using MailDesk.Core.Reminders;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Reminders;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Reminders;

/// <summary>
/// 提醒的命令：設定提醒開啟選擇器，選定後寫入並以短暫通知說明；「取消提醒」與「已看過」是兩個不同的動作，
/// 各自只在作用對象中有對應的提醒時可用；已觸發而未看過的提醒計入需要處理並可以前往；沒有帳號時都不可用。
/// </summary>
public sealed class ReminderCommandsTests : IDisposable
{
    private static readonly TimeSpan Taipei = TimeSpan.FromHours(8);

    private readonly UiCultureScope _culture = new("zh-TW");
    private readonly ReminderHarness _harness = new();

    public void Dispose()
    {
        _harness.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public async Task Setting_a_reminder_opens_the_picker_for_one_conversation_and_writes_the_chosen_due_time()
    {
        await _harness.StartAsync();
        _harness.Select(1);

        CommandAvailability availability = _harness.Dispatcher.Execute(CommandIds.SetReminder);

        Assert.True(availability.IsAvailable);
        Assert.Same(_harness.Picker, Assert.Single(_harness.Operations.Overlays.Shown));
        _harness.Picker.Choose(_harness.Picker.Options.Single(option => option.Choice == ReminderChoice.TwoDays));
        await WaitForAsync(() => _harness.Message is not null);

        (ThreadId thread, DateTimeOffset dueAt) = Assert.Single(_harness.Service.Set);
        Assert.Equal(new ThreadId(1), thread);
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 15, 30, 0, Taipei), dueAt);
        Assert.StartsWith("若到 ", _harness.Message, StringComparison.Ordinal);
        Assert.EndsWith("還沒有回覆，會提醒你", _harness.Message, StringComparison.Ordinal);
        Assert.NotNull(_harness.Board.Find(new ThreadId(1)));
    }

    [Fact]
    public async Task Setting_a_reminder_needs_exactly_one_conversation_and_explains_when_the_last_message_is_not_mine()
    {
        await _harness.StartAsync();
        _harness.Select(1, 2);
        Assert.False(_harness.Dispatcher.GetAvailability(CommandIds.SetReminder).IsAvailable);

        _harness.Service.NotFromMe.Add(new ThreadId(3));
        _harness.Select(3);
        _harness.Dispatcher.Execute(CommandIds.SetReminder);
        _harness.Picker.Choose(_harness.Picker.Options[0]);
        await WaitForAsync(() => _harness.Message is not null);

        Assert.Equal("最後一封郵件不是你寄出的，沒有設定提醒", _harness.Message);
        Assert.Empty(_harness.Service.Reminders);
    }

    [Fact]
    public async Task Cancel_and_mark_seen_are_different_actions_each_available_only_for_its_kind_of_reminder()
    {
        _harness.Service.Reminders[new ThreadId(1)] = _harness.Service.Fired(new ThreadId(1));
        _harness.Service.Reminders[new ThreadId(2)] = _harness.Service.Pending(new ThreadId(2), FixedTimeProvider.Thursday.AddDays(2));
        await _harness.StartAsync();

        _harness.Select(3);
        Assert.Equal("選取的討論串沒有提醒", _harness.Dispatcher.GetAvailability(CommandIds.CancelReminder).Reason);
        Assert.Equal("選取的討論串沒有到期而未看過的提醒", _harness.Dispatcher.GetAvailability(CommandIds.MarkReminderSeen).Reason);

        _harness.Select(2);
        Assert.True(_harness.Dispatcher.GetAvailability(CommandIds.CancelReminder).IsAvailable);
        Assert.False(_harness.Dispatcher.GetAvailability(CommandIds.MarkReminderSeen).IsAvailable);

        // 已看過：提醒保留，只是不再需要處理
        _harness.Select(1);
        Assert.True(_harness.Dispatcher.GetAvailability(CommandIds.MarkReminderSeen).IsAvailable);
        _harness.Dispatcher.Execute(CommandIds.MarkReminderSeen);
        await WaitForAsync(() => _harness.Message is not null);
        await _harness.Board.CurrentLoad;

        Assert.Equal([new ThreadId(1)], Assert.Single(_harness.Service.Seen));
        Assert.Empty(_harness.Service.Cancelled);
        Assert.Equal("已看過 1 個提醒", _harness.Message);
        Assert.Equal(ReminderState.Fired, _harness.Service.Reminders[new ThreadId(1)].State);
        Assert.False(_harness.Dispatcher.GetAvailability(CommandIds.MarkReminderSeen).IsAvailable);
        Assert.True(_harness.Dispatcher.GetAvailability(CommandIds.CancelReminder).IsAvailable);

        // 取消提醒：提醒刪除
        _harness.Select(1, 2);
        _harness.Dispatcher.Execute(CommandIds.CancelReminder);
        await WaitForAsync(() => _harness.Message == "已取消 2 個討論串的提醒");
        await _harness.Board.CurrentLoad;

        Assert.Single(_harness.Service.Seen);
        Assert.Empty(_harness.Service.Reminders);
        Assert.False(_harness.Commands.AnyActive([new ThreadId(1), new ThreadId(2)]));
    }

    [Fact]
    public async Task A_fired_unseen_reminder_counts_as_needing_attention_and_going_there_shows_its_conversation()
    {
        _harness.Service.Reminders[new ThreadId(1)] = _harness.Service.Fired(new ThreadId(1));
        _harness.Service.Reminders[new ThreadId(2)] = _harness.Service.Pending(new ThreadId(2), FixedTimeProvider.Thursday.AddDays(2));
        await _harness.StartAsync();

        Assert.Equal(1, _harness.Attention.Count);
        Assert.True(_harness.Attention.ShowOldest());
        Assert.Equal([new ThreadId(1)], _harness.Shown);

        // 背景的觸發讓第二個也需要處理；已看過與收到回覆都讓它不再需要處理
        _harness.Service.Reminders[new ThreadId(2)] = _harness.Service.Fired(new ThreadId(2));
        _harness.Service.Raise([new ThreadId(2)]);
        await _harness.Board.CurrentLoad;
        Assert.Equal(2, _harness.Attention.Count);

        await _harness.Commands.MarkSeenAsync([new ThreadId(1)]);
        await _harness.Board.CurrentLoad;
        Assert.Equal(1, _harness.Attention.Count);

        _harness.Service.Reminders.Remove(new ThreadId(2));
        _harness.Service.Raise([new ThreadId(2)]);
        await _harness.Board.CurrentLoad;
        Assert.Equal(0, _harness.Attention.Count);
        Assert.Equal("reminder:2", ReminderBoard.AttentionItem(new ThreadId(2)));
    }

    [Fact]
    public async Task Without_an_operable_account_the_reminder_commands_are_unavailable()
    {
        _harness.Service.Reminders[new ThreadId(1)] = _harness.Service.Fired(new ThreadId(1));
        await _harness.StartAsync();
        _harness.Select(1);
        _harness.Context.AccountState = MailAccountState.SampleData;

        Assert.False(_harness.Dispatcher.GetAvailability(CommandIds.SetReminder).IsAvailable);
        Assert.False(_harness.Dispatcher.GetAvailability(CommandIds.CancelReminder).IsAvailable);
        Assert.False(_harness.Dispatcher.GetAvailability(CommandIds.MarkReminderSeen).IsAvailable);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
}
