using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Tests.Commands;

public sealed class CommandAvailabilityTests
{
    [Fact]
    public void A_command_without_a_target_is_available_and_runs_with_no_target()
    {
        CommandHarness harness = new();

        CommandAvailability availability = harness.Commands.Execute(CommandIds.ToggleFolderPane);

        Assert.True(availability.IsAvailable);
        Assert.Null(availability.Reason);
        Assert.Equal((CommandIds.ToggleFolderPane, (CommandTarget?)null), Assert.Single(harness.Executed));
    }

    [Fact]
    public void The_executor_receives_the_target_resolved_from_the_work_context()
    {
        CommandHarness harness = new();
        harness.Context.WithTarget(CommandTargetKind.SelectedConversations, "conversation-1", "conversation-2");

        harness.Commands.Execute(CommandIds.Archive);

        CommandTarget target = Assert.Single(harness.Executed).Target!;
        Assert.Equal(CommandTargetKind.SelectedConversations, target.Kind);
        Assert.Equal<object>(["conversation-1", "conversation-2"], target.Items);
    }

    [Theory]
    [InlineData(CommandIds.Archive, "請先選取討論串")]
    [InlineData(CommandIds.ListOpen, "請先只選取一個討論串")]
    [InlineData(CommandIds.Reply, "請先選取一封郵件")]
    public void A_missing_target_makes_the_command_unavailable_and_says_what_to_select(string commandId, string reason)
    {
        using UiCultureScope culture = new("zh-TW");
        CommandHarness harness = new();

        CommandAvailability availability = harness.Commands.Execute(commandId);

        Assert.False(availability.IsAvailable);
        Assert.Equal(reason, availability.Reason);
        Assert.Empty(harness.Executed);
    }

    [Fact]
    public void A_missing_folder_target_asks_for_a_folder_in_the_navigation_pane()
    {
        using UiCultureScope culture = new("zh-TW");
        CommandRegistry registry = new([new CommandDefinition("test.folder", "Folder", "Test", null, CommandScope.Navigation, CommandTargetKind.Folder)]);
        registry.Bind("test.folder", _ => { });
        CommandDispatcher commands = new(registry, new FakeCommandContext());

        Assert.Equal("請先在導覽中選取資料夾", commands.GetAvailability("test.folder").Reason);
    }

    [Theory]
    [InlineData(MailAccountState.NoAccounts, "尚未新增帳號")]
    [InlineData(MailAccountState.SampleData, "範例資料僅供瀏覽")]
    public void Mail_operations_are_unavailable_without_an_operable_account(MailAccountState state, string reason)
    {
        using UiCultureScope culture = new("zh-TW");
        CommandHarness harness = new();
        harness.Context.AccountState = state;
        harness.Context.WithTarget(CommandTargetKind.SelectedConversations, "conversation-1");
        harness.Context.WithTarget(CommandTargetKind.SingleMessage, "message-1");

        string[] mailCommands = [.. harness.Registry.All.Where(definition => definition.IsMailOperation).Select(definition => definition.Id)];
        foreach (string commandId in mailCommands)
        {
            CommandAvailability availability = harness.Commands.Execute(commandId);

            Assert.False(availability.IsAvailable, commandId);
            Assert.Equal(reason, availability.Reason);
        }

        Assert.Empty(harness.Executed);
    }

    [Fact]
    public void Without_an_operable_account_the_account_reason_wins_over_the_missing_selection()
    {
        using UiCultureScope culture = new("zh-TW");
        CommandHarness harness = new();
        harness.Context.AccountState = MailAccountState.SampleData;

        Assert.Equal("範例資料僅供瀏覽", harness.Commands.GetAvailability(CommandIds.Archive).Reason);
    }

    [Fact]
    public void Commands_that_are_not_mail_operations_do_not_depend_on_accounts()
    {
        CommandHarness harness = new();
        harness.Context.AccountState = MailAccountState.NoAccounts;

        Assert.True(harness.Commands.GetAvailability(CommandIds.ThemeDark).IsAvailable);
        Assert.True(harness.Commands.GetAvailability(CommandIds.GoToInbox).IsAvailable);
    }

    [Fact]
    public void Mail_operations_with_an_operable_account_and_a_target_are_available()
    {
        CommandHarness harness = new();
        harness.Context.WithTarget(CommandTargetKind.SelectedConversations, "conversation-1");

        Assert.True(harness.Commands.GetAvailability(CommandIds.Archive).IsAvailable);
        Assert.True(harness.Commands.GetAvailability(CommandIds.Compose).IsAvailable);
    }

    [Fact]
    public void A_command_without_an_executor_is_unavailable_with_a_reason_instead_of_doing_nothing()
    {
        using UiCultureScope culture = new("zh-TW");
        CommandRegistry registry = new(WorkspaceCommands.Create());
        CommandDispatcher commands = new(registry, new FakeCommandContext());

        CommandAvailability availability = commands.Execute(CommandIds.ThemeDark);

        Assert.False(availability.IsAvailable);
        Assert.Equal("這個命令尚未提供", availability.Reason);
    }

    [Fact]
    public void Reasons_follow_the_user_interface_language()
    {
        using UiCultureScope culture = new("en-US");
        CommandHarness harness = new();
        harness.Context.AccountState = MailAccountState.NoAccounts;

        Assert.Equal("No account has been added yet", harness.Commands.GetAvailability(CommandIds.Archive).Reason);
    }

    [Fact]
    public void Availability_and_execution_need_no_button_or_menu_for_the_command()
    {
        // 命令系統只依工作脈絡判斷：沒有建立任何選單或按鈕，命令仍然可以由快捷鍵執行
        CommandHarness harness = new(new ShortcutSettings { Template = ShortcutTemplate.Gmail });
        harness.Context.WithTarget(CommandTargetKind.SelectedConversations, "conversation-1");

        KeyResolution resolution = harness.Press("E", CommandScope.List);

        Assert.Equal(KeyResolutionKind.Executed, resolution.Kind);
        Assert.Equal([CommandIds.Archive], harness.ExecutedIds);
    }

    [Fact]
    public void An_unavailable_result_always_carries_a_reason()
    {
        Assert.Throws<ArgumentException>(() => CommandAvailability.Unavailable(" "));
    }
}
