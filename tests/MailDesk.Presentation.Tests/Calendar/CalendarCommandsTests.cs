using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Tests.Commands;

namespace MailDesk.Presentation.Tests.Calendar;

public sealed class CalendarCommandsTests : IDisposable
{
    private readonly CalendarHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Theory]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.GoToCalendar, "Ctrl+2")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.CalendarPrevious, "Ctrl+Alt+Left")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.CalendarNext, "Ctrl+Alt+Right")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.CalendarViewDay, "Ctrl+Alt+1")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.CalendarViewWeek, "Ctrl+Alt+2")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.CalendarViewMonth, "Ctrl+Alt+3")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.CalendarViewAgenda, "Ctrl+Alt+4")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.CalendarToday, "")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.CalendarToday, "T")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.CalendarViewDay, "Ctrl+Alt+1, 1")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.CalendarViewWeek, "Ctrl+Alt+2, 2")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.CalendarViewMonth, "Ctrl+Alt+3, 3")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.CalendarViewAgenda, "Ctrl+Alt+4, 4")]
    public void The_templates_bind_the_calendar_keys(ShortcutTemplate template, string commandId, string expected)
    {
        CommandHarness harness = new(new ShortcutSettings { Template = template });

        Assert.Equal(expected, string.Join(", ", harness.Shortcuts.Keymap.ShortcutsFor(commandId)));
    }

    [Theory]
    [InlineData("Ctrl+Alt+Right", CommandIds.CalendarNext)]
    [InlineData("Ctrl+Alt+Left", CommandIds.CalendarPrevious)]
    [InlineData("T", CommandIds.CalendarToday)]
    [InlineData("3", CommandIds.CalendarViewMonth)]
    [InlineData("Ctrl+Alt+4", CommandIds.CalendarViewAgenda)]
    [InlineData("Ctrl+2", CommandIds.GoToCalendar)]
    public void Calendar_keys_resolve_only_while_the_calendar_has_focus(string chord, string expected)
    {
        CommandHarness harness = new(new ShortcutSettings { Template = ShortcutTemplate.Gmail });

        Assert.Equal(expected, harness.Press(chord, CommandScope.Calendar).CommandId);
        if (expected != CommandIds.GoToCalendar)
        {
            Assert.NotEqual(expected, harness.Press(chord, CommandScope.List).CommandId);
        }
    }

    [Fact]
    public void Arrow_keys_and_enter_in_the_calendar_are_left_to_the_view()
    {
        CommandHarness harness = new(new ShortcutSettings { Template = ShortcutTemplate.Gmail });

        foreach (string chord in new[] { "Up", "Down", "Left", "Right", "Enter" })
        {
            Assert.False(harness.Press(chord, CommandScope.Calendar).IsHandled, chord);
        }
    }

    [Fact]
    public void The_calendar_bindings_do_not_shadow_any_other_command()
    {
        foreach (ShortcutTemplate template in Enum.GetValues<ShortcutTemplate>())
        {
            CommandHarness harness = new(new ShortcutSettings { Template = template });

            Assert.DoesNotContain(
                harness.Shortcuts.FindConflicts(),
                conflict => conflict.Binding.Scope == CommandScope.Calendar || conflict.Other.Scope == CommandScope.Calendar
                    || conflict.Binding.CommandId == CommandIds.GoToCalendar || conflict.Other.CommandId == CommandIds.GoToCalendar);
        }
    }

    [Fact]
    public async Task The_commands_open_the_calendar_first_and_then_act()
    {
        await _harness.Calendar.ActivateAsync(TestContext.Current.CancellationToken);
        await _harness.SettleAsync();
        CommandRegistry registry = new(WorkspaceCommands.Create());
        CalendarCommands.Bind(registry, _harness.Calendar, reason => throw new InvalidOperationException(reason));
        var dispatcher = new CommandDispatcher(registry, new FakeCommandContext());

        Assert.True(dispatcher.Execute(CommandIds.CalendarViewMonth).IsAvailable);
        await _harness.SettleAsync();
        Assert.True(_harness.Workspace.IsCalendarShown);
        Assert.Equal(CalendarViewMode.Month, _harness.Calendar.DisplayedMode);

        dispatcher.Execute(CommandIds.CalendarNext);
        await _harness.SettleAsync();
        Assert.Equal(new DateOnly(2027, 1, 1), _harness.Calendar.DisplayedPeriod.Start);

        dispatcher.Execute(CommandIds.CalendarToday);
        dispatcher.Execute(CommandIds.CalendarViewAgenda);
        await _harness.SettleAsync();
        Assert.Equal(new CalendarPeriod(CalendarViewMode.Agenda, new DateOnly(2026, 12, 24), new DateOnly(2027, 1, 23)), _harness.Calendar.DisplayedPeriod);

        dispatcher.Execute(CommandIds.CalendarRefresh);
        Assert.Equal(1, _harness.Sync.SyncNowCalls);

        _harness.Workspace.NavigateTo(_harness.Workspace.CurrentView);
        dispatcher.Execute(CommandIds.GoToCalendar);
        Assert.True(_harness.Workspace.IsCalendarShown);
    }

    [Fact]
    public void Without_a_calendar_every_calendar_command_explains_why()
    {
        CommandRegistry registry = new(WorkspaceCommands.Create());
        List<string> reasons = [];
        CalendarCommands.Bind(registry, null, reasons.Add);
        var dispatcher = new CommandDispatcher(registry, new FakeCommandContext());

        string[] ids =
        [
            CommandIds.GoToCalendar, CommandIds.CalendarToday, CommandIds.CalendarPrevious, CommandIds.CalendarNext, CommandIds.CalendarViewDay,
            CommandIds.CalendarViewWeek, CommandIds.CalendarViewMonth, CommandIds.CalendarViewAgenda, CommandIds.CalendarRefresh,
        ];
        foreach (string id in ids)
        {
            dispatcher.Execute(id);
        }

        Assert.Equal(ids.Length, reasons.Count);
        Assert.All(reasons, reason => Assert.Equal("以範例資料啟動時沒有行事曆", reason));
        Assert.DoesNotContain(registry.FindIncompleteCommands(), definition => ids.Contains(definition.Id));
    }
}
