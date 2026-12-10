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
    [InlineData(ShortcutTemplate.Outlook, CommandIds.CalendarNewEvent, "Ctrl+N")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.CalendarNewEvent, "Ctrl+N, C")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.CalendarEditEvent, "F2")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.CalendarDeleteEvent, "Delete")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.CalendarMoveEarlier, "Alt+Up")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.CalendarMoveLater, "Alt+Down")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.CalendarMovePreviousDay, "Alt+Left")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.CalendarMoveNextDay, "Alt+Right")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.CalendarEndEarlier, "Alt+Shift+Up")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.CalendarEndLater, "Alt+Shift+Down")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.Undo, "Ctrl+Z")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.Redo, "Ctrl+Y, Ctrl+Shift+Z")]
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

    /// <summary>
    /// 行事曆的綁定只遮蔽預期的外層命令：新增事件遮蔽新增郵件、事件上的 Delete 遮蔽刪除郵件、Alt+Left 遮蔽返回；
    /// 其他行事曆的按鍵（含重做的 Ctrl+Y 與 Ctrl+Shift+Z、移動的 Alt 加方向鍵）不與任何命令衝突。
    /// </summary>
    [Fact]
    public void The_calendar_bindings_shadow_only_new_mail_delete_mail_and_back()
    {
        foreach (ShortcutTemplate template in Enum.GetValues<ShortcutTemplate>())
        {
            CommandHarness harness = new(new ShortcutSettings { Template = template });

            IEnumerable<(string, string)> calendar = harness.Shortcuts.FindConflicts()
                .Where(conflict => conflict.Binding.Scope is CommandScope.Calendar or CommandScope.CalendarEvents
                    || conflict.Other.Scope is CommandScope.Calendar or CommandScope.CalendarEvents
                    || conflict.Binding.CommandId == CommandIds.GoToCalendar || conflict.Other.CommandId == CommandIds.GoToCalendar)
                .Select(conflict => (conflict.Binding.CommandId, conflict.Other.CommandId))
                .Distinct();

            (string, string)[] expected =
                [(CommandIds.CalendarNewEvent, CommandIds.Compose), (CommandIds.CalendarDeleteEvent, CommandIds.Delete), (CommandIds.CalendarMovePreviousDay, CommandIds.Back)];
            Assert.Equal(expected.Order(), calendar.Order());
        }
    }

    [Theory]
    [InlineData("Alt+Down", CommandScope.CalendarEvents, CommandIds.CalendarMoveLater)]
    [InlineData("Alt+Left", CommandScope.CalendarEvents, CommandIds.CalendarMovePreviousDay)]
    [InlineData("Alt+Shift+Down", CommandScope.CalendarEvents, CommandIds.CalendarEndLater)]
    [InlineData("F2", CommandScope.CalendarEvents, CommandIds.CalendarEditEvent)]
    [InlineData("Delete", CommandScope.CalendarEvents, CommandIds.CalendarDeleteEvent)]
    [InlineData("Ctrl+Alt+Right", CommandScope.CalendarEvents, CommandIds.CalendarNext)]
    [InlineData("Ctrl+N", CommandScope.CalendarEvents, CommandIds.CalendarNewEvent)]
    [InlineData("Ctrl+N", CommandScope.Calendar, CommandIds.CalendarNewEvent)]
    [InlineData("Ctrl+Y", CommandScope.Calendar, CommandIds.Redo)]
    [InlineData("Ctrl+Shift+Z", CommandScope.CalendarEvents, CommandIds.Redo)]
    [InlineData("Ctrl+Z", CommandScope.CalendarEvents, CommandIds.Undo)]
    [InlineData("Ctrl+N", CommandScope.List, CommandIds.Compose)]
    [InlineData("Delete", CommandScope.Calendar, CommandIds.Delete)]
    [InlineData("Alt+Left", CommandScope.Calendar, CommandIds.Back)]
    public void Event_keys_resolve_only_on_the_events_and_the_rest_of_the_calendar_keeps_the_outer_keys(string chord, CommandScope focus, string expected)
    {
        CommandHarness harness = new(new ShortcutSettings { Template = ShortcutTemplate.Outlook });

        Assert.Equal(expected, harness.Press(chord, focus).CommandId);
    }

    [Fact]
    public void The_event_keys_are_not_resolved_in_the_editor_and_redo_is_not_resolved_in_the_mail_list()
    {
        CommandHarness harness = new(new ShortcutSettings { Template = ShortcutTemplate.Outlook });

        // 編輯器在行事曆的作用域中（不是中間的事件）：Alt+Down 留給下拉清單，F2 留給文字方塊
        Assert.False(harness.Press("Alt+Down", CommandScope.Calendar).IsHandled);
        Assert.False(harness.Press("F2", CommandScope.Calendar, textInput: true).IsHandled);
        Assert.False(harness.Press("Ctrl+Y", CommandScope.List).IsHandled);
    }

    [Fact]
    public async Task Undo_follows_the_workspace_and_mail_undo_is_unchanged()
    {
        var undo = new FakeUndo();
        using var harness = new CalendarHarness(configure: services => services with { Undo = undo });
        await harness.OpenAsync();
        CommandRegistry registry = new(WorkspaceCommands.Create());
        CalendarCommands.Bind(registry, harness.Calendar, _ => { });
        List<string> mail = [];
        registry.Bind(CommandIds.Undo, _ => mail.Add("undo"));
        CalendarCommands.BindUndo(registry, harness.Calendar);
        var context = new CalendarFirstContext(harness.Calendar) { MailCanUndo = false };
        var dispatcher = new CommandDispatcher(registry, context);

        // 行事曆顯示中：郵件沒有可以復原的操作也不擋住行事曆的復原
        Assert.Equal("沒有可以復原的行事曆動作", dispatcher.GetAvailability(CommandIds.Undo).Reason);
        undo.CanUndo = true;
        Assert.True(dispatcher.Execute(CommandIds.Undo).IsAvailable);
        await harness.Calendar.CurrentChange;
        Assert.Equal([(long?)null], undo.Undone);
        Assert.Empty(mail);

        // 郵件的工作區：郵件的可用性與執行者
        harness.Workspace.NavigateTo(harness.Workspace.CurrentView);
        Assert.Equal("沒有可以復原的操作", dispatcher.GetAvailability(CommandIds.Undo).Reason);
        context.MailCanUndo = true;
        Assert.True(dispatcher.Execute(CommandIds.Undo).IsAvailable);
        Assert.Equal(["undo"], mail);
        Assert.Equal("只有行事曆可以重做", dispatcher.GetAvailability(CommandIds.Redo).Reason);
    }

    [Fact]
    public async Task The_editing_commands_report_why_they_are_unavailable()
    {
        using var harness = new CalendarHarness();
        await harness.OpenAsync();
        CommandRegistry registry = new(WorkspaceCommands.Create());
        CalendarCommands.Bind(registry, harness.Calendar, _ => { });
        var dispatcher = new CommandDispatcher(registry, new CalendarFirstContext(harness.Calendar));

        Assert.Equal("行事曆目前只能檢視", dispatcher.GetAvailability(CommandIds.CalendarNewEvent).Reason);
        Assert.Equal("行事曆目前只能檢視", dispatcher.GetAvailability(CommandIds.CalendarMoveLater).Reason);
        Assert.Equal("沒有可以重做的行事曆動作", dispatcher.GetAvailability(CommandIds.Redo).Reason);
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

        // 編輯的命令以可用性說明（命令面板中停用並說明原因）
        var calendarFirst = new CommandDispatcher(registry, new CalendarFirstContext(null));
        string[] editing =
        [
            CommandIds.CalendarNewEvent, CommandIds.CalendarEditEvent, CommandIds.CalendarDeleteEvent, CommandIds.CalendarMoveEarlier,
            CommandIds.CalendarMoveLater, CommandIds.CalendarMovePreviousDay, CommandIds.CalendarMoveNextDay, CommandIds.CalendarEndEarlier, CommandIds.CalendarEndLater,
        ];
        Assert.All(editing, id => Assert.Equal("以範例資料啟動時沒有行事曆", calendarFirst.GetAvailability(id).Reason));
        Assert.Equal("只有行事曆可以重做", calendarFirst.GetAvailability(CommandIds.Redo).Reason);
        Assert.DoesNotContain(registry.FindIncompleteCommands(), definition => ids.Contains(definition.Id) || editing.Contains(definition.Id) || definition.Id == CommandIds.Redo);
    }

    /// <summary>與外殼相同的順序：先問行事曆，再問郵件（郵件的復原堆疊是空的時候說明沒有可以復原的操作）。</summary>
    private sealed class CalendarFirstContext(CalendarViewModel? calendar) : ICommandContext
    {
        public bool MailCanUndo { get; set; }

        public MailAccountState AccountState => MailAccountState.Operable;

        public CommandTarget? GetTarget(CommandTargetKind kind) => null;

        public string? FindUnavailableReason(string commandId, CommandTarget? target) =>
            CalendarCommands.TryFindUnavailableReason(calendar, commandId, out string? reason) ? reason
            : commandId == CommandIds.Undo && !MailCanUndo ? "沒有可以復原的操作"
            : null;
    }
}
