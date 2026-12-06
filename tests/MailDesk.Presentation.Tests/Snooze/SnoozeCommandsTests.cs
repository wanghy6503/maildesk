using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;
using MailDesk.Core.Snooze;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Snooze;

/// <summary>
/// 稍後處理的命令：稍後處理開啟時間選擇器，選定後寫入並以短暫通知說明、提供復原；取消稍後處理只在作用對象中有稍後處理中的討論串時可用；
/// 沒有帳號或以範例資料啟動時兩者都不可用；快速動作與右鍵選單經由同一個命令。
/// </summary>
public sealed class SnoozeCommandsTests : IDisposable
{
    private static readonly TimeSpan Taipei = TimeSpan.FromHours(8);

    private readonly UiCultureScope _culture = new("zh-TW");
    private readonly SnoozeHarness _harness = new();

    public void Dispose()
    {
        _harness.Dispose();
        _culture.Dispose();
    }

    [Fact]
    public async Task Snoozing_opens_the_picker_and_the_chosen_time_is_written_with_a_toast_that_can_undo()
    {
        await _harness.Operations.LoadAsync(Mail.Thread(1), Mail.Thread(2));
        _harness.Select(1, 2);

        CommandAvailability availability = _harness.Dispatcher.Execute(CommandIds.Snooze);

        Assert.True(availability.IsAvailable);
        Assert.Same(_harness.Picker, Assert.Single(_harness.Operations.Overlays.Shown));
        Assert.Equal([new ThreadId(1), new ThreadId(2)], _harness.Picker.Threads);

        _harness.Picker.Choose(_harness.Picker.Options.Single(option => option.Choice == SnoozeChoice.Tomorrow));
        await WaitForAsync(() => _harness.Message is not null);

        (IReadOnlyList<ThreadId> threads, DateTimeOffset wakeAt) = Assert.Single(_harness.Service.Snoozed);
        Assert.Equal([new ThreadId(1), new ThreadId(2)], threads);
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 8, 0, 0, Taipei), wakeAt);
        Assert.StartsWith("已稍後處理 2 個討論串，", _harness.Message, StringComparison.Ordinal);
        Assert.Equal("復原", _harness.Operations.ActionLabel);

        await _harness.Operations.Toasts.InvokeActionAsync();

        Assert.Equal([new ThreadId(1), new ThreadId(2)], Assert.Single(_harness.Service.Undone).Changed);
        Assert.Empty(_harness.Service.States);
        Assert.Equal("已復原稍後處理的變更", _harness.Message);
    }

    [Fact]
    public async Task Unsnooze_is_available_only_when_a_target_is_known_to_be_snoozed()
    {
        DateTimeOffset until = FixedTimeProvider.Thursday.AddDays(1);
        await _harness.Operations.LoadAsync(Mail.Thread(1) with { SnoozedUntil = until }, Mail.Thread(2));

        _harness.Select(2);
        Assert.Equal("選取的討論串都不在稍後處理中", _harness.Dispatcher.GetAvailability(CommandIds.Unsnooze).Reason);
        Assert.True(_harness.Dispatcher.GetAvailability(CommandIds.Snooze).IsAvailable);

        _harness.Select(1, 2);
        Assert.True(_harness.Dispatcher.GetAvailability(CommandIds.Unsnooze).IsAvailable);
        Assert.True(_harness.Commands.AnyKnownSnoozed([new ThreadId(2), new ThreadId(1)]));
        Assert.False(_harness.Commands.AnyKnownSnoozed([new ThreadId(2)]));
    }

    [Fact]
    public async Task Unsnoozing_writes_and_shows_a_toast_that_can_undo()
    {
        _harness.Service.States[new ThreadId(1)] = _harness.Service.Snooze(new ThreadId(1), FixedTimeProvider.Thursday.AddDays(2));
        await _harness.Operations.LoadAsync(Mail.Thread(1) with { SnoozedUntil = FixedTimeProvider.Thursday.AddDays(2) });
        _harness.Select(1);

        _harness.Dispatcher.Execute(CommandIds.Unsnooze);
        await WaitForAsync(() => _harness.Message is not null);

        Assert.Equal([new ThreadId(1)], Assert.Single(_harness.Service.Unsnoozed));
        Assert.Equal("已取消稍後處理 1 個討論串", _harness.Message);

        await _harness.Operations.Toasts.InvokeActionAsync();

        Assert.True(_harness.Service.States[new ThreadId(1)].IsSnoozed);
    }

    [Fact]
    public async Task Nothing_to_change_is_said_without_an_undo()
    {
        var thread = new ThreadId(1);
        DateTimeOffset wakeAt = new(2026, 12, 25, 8, 0, 0, Taipei);
        _harness.Service.States[thread] = _harness.Service.Snooze(thread, wakeAt);

        await _harness.Commands.SnoozeAsync([thread], wakeAt);

        Assert.Equal("沒有需要變更的討論串", _harness.Message);
        Assert.Null(_harness.Operations.ActionLabel);
    }

    [Theory]
    [InlineData(MailAccountState.NoAccounts, "尚未新增帳號")]
    [InlineData(MailAccountState.SampleData, "範例資料僅供瀏覽")]
    public async Task Without_operable_accounts_both_commands_are_unavailable_for_the_account_reason(MailAccountState state, string reason)
    {
        await _harness.Operations.LoadAsync(Mail.Thread(1) with { SnoozedUntil = FixedTimeProvider.Thursday.AddDays(1) });
        _harness.Select(1);
        _harness.Context.AccountState = state;

        Assert.Equal(reason, _harness.Dispatcher.GetAvailability(CommandIds.Snooze).Reason);
        Assert.Equal(reason, _harness.Dispatcher.GetAvailability(CommandIds.Unsnooze).Reason);
    }

    [Fact]
    public void Without_a_selection_both_commands_ask_for_one()
    {
        Assert.Equal("請先選取討論串", _harness.Dispatcher.GetAvailability(CommandIds.Snooze).Reason);
        Assert.Equal("請先選取討論串", _harness.Dispatcher.GetAvailability(CommandIds.Unsnooze).Reason);
    }

    [Fact]
    public async Task The_snooze_quick_action_opens_the_picker_for_that_row()
    {
        await _harness.Operations.LoadAsync(Mail.Thread(1), Mail.Thread(2));
        _harness.Operations.QuickActions.Choose([QuickAction.Snooze, QuickAction.Archive]);

        QuickActionItemAssert(_harness.Operations.QuickActions.For(new ThreadId(2))[0]);
        _harness.Operations.QuickActions.Invoke(new ThreadId(2), QuickAction.Snooze);

        Assert.Same(_harness.Picker, Assert.Single(_harness.Operations.Overlays.Shown));
        Assert.Equal([new ThreadId(2)], _harness.Picker.Threads);
        Assert.Equal("稍後處理", Presentation.Operations.QuickActionsViewModel.ChoiceName(QuickAction.Snooze));
    }

    [Fact]
    public void The_commands_are_mail_operations_with_their_titles_and_icons()
    {
        CommandDefinition snooze = _harness.Operations.Registry.Get(CommandIds.Snooze);
        CommandDefinition unsnooze = _harness.Operations.Registry.Get(CommandIds.Unsnooze);

        Assert.True(snooze.IsMailOperation);
        Assert.True(unsnooze.IsMailOperation);
        Assert.Equal(("稍後處理", "Clock24", CommandTargetKind.SelectedConversations), (snooze.Title, snooze.Icon, snooze.TargetKind));
        Assert.Equal(("取消稍後處理", "ClockDismiss24", CommandTargetKind.SelectedConversations), (unsnooze.Title, unsnooze.Icon, unsnooze.TargetKind));
    }

    private static void QuickActionItemAssert(Presentation.Operations.QuickActionItem item)
    {
        Assert.Equal(CommandIds.Snooze, item.CommandId);
        Assert.Equal("稍後處理", item.Label);
        Assert.True(item.IsAvailable);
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
