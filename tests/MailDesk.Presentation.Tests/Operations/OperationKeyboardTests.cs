using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Operations;

/// <summary>郵件操作與復原的快捷鍵範本，以及以鍵盤觸發時的可用性與原因。</summary>
public sealed class OperationKeyboardTests
{
    private static readonly StringTable Commands = Ops.CommandText;

    [Theory]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.DeletePermanently, "Shift+Delete")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.Undo, "Ctrl+Z")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.RemoveFromView, "")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.MarkJunk, "")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.MarkNotJunk, "")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.Label, "")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.MessageMarkUnread, "")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.MessageToggleStar, "")]
    [InlineData(ShortcutTemplate.Outlook, CommandIds.MessageDelete, "")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.RemoveFromView, "Y")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.MarkJunk, "Shift+1")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.MarkNotJunk, "")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.Label, "L")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.DeletePermanently, "Shift+Delete")]
    [InlineData(ShortcutTemplate.Gmail, CommandIds.Undo, "Ctrl+Z, Z")]
    public void The_templates_bind_the_new_commands(ShortcutTemplate template, string commandId, string expected)
    {
        CommandHarness harness = new(new ShortcutSettings { Template = template });

        Assert.Equal(expected, string.Join(", ", harness.Shortcuts.Keymap.ShortcutsFor(commandId)));
    }

    [Fact]
    public void Ctrl_Z_in_a_text_input_is_left_to_the_control()
    {
        CommandHarness harness = new();

        Assert.Equal(KeyResolution.Unhandled, harness.Press("Ctrl+Z", textInput: true));
        Assert.Empty(harness.Executed);

        Assert.Equal(KeyResolutionKind.Executed, harness.Press("Ctrl+Z", CommandScope.List).Kind);
        Assert.Equal([CommandIds.Undo], harness.ExecutedIds);
    }

    [Fact]
    public void The_undo_key_with_an_empty_stack_is_handled_and_explains_why()
    {
        using var culture = new UiCultureScope("zh-TW");
        using var harness = new OperationHarness();
        ShortcutResolver resolver = Resolver(harness);

        KeyResolution result = resolver.Resolve(new KeyInput(KeyChord.Parse("Ctrl+Z"), CommandScope.List, false, false, false));

        Assert.Equal(KeyResolutionKind.Unavailable, result.Kind);
        Assert.Equal("沒有可以復原的操作", result.Reason);
        Assert.Empty(harness.Undo.Undone);
    }

    [Fact]
    public async Task The_undo_key_undoes_the_latest_entry_once_there_is_one()
    {
        using var harness = new OperationHarness();
        ShortcutResolver resolver = Resolver(harness);
        harness.Undo.Push(MailActionKind.Archive, FakeMailOperations.Changed(new MailAction(MailActionKind.Archive), Ops.Ids(1), 9));

        KeyResolution result = resolver.Resolve(new KeyInput(KeyChord.Parse("Ctrl+Z"), CommandScope.List, false, false, false));
        await Task.Yield();

        Assert.Equal(KeyResolutionKind.Executed, result.Kind);
        Assert.Equal([null], harness.Undo.Undone);
    }

    [Fact]
    public async Task Each_mail_shortcut_runs_its_command_on_the_selection()
    {
        using var harness = new OperationHarness(Ops.FolderView(Ops.Trash));
        await harness.LoadAsync(Mail.Thread(1));
        harness.Context.Target = new CommandTarget(CommandTargetKind.SelectedConversations, [Ops.T(1)]);
        ShortcutResolver resolver = Resolver(harness);

        KeyResolution result = resolver.Resolve(new KeyInput(KeyChord.Parse("Shift+Delete"), CommandScope.List, false, false, false));

        Assert.Equal(KeyResolutionKind.Executed, result.Kind);
        Assert.Equal(CommandIds.DeletePermanently, result.CommandId);

        // 永久刪除先確認，按鍵本身不寫入任何東西
        Assert.Single(harness.Confirmation.Shown);
        Assert.Empty(harness.Operations.Calls);
    }

    [Fact]
    public async Task A_shortcut_for_an_unavailable_mail_command_gives_the_same_reason_as_the_menu()
    {
        using var culture = new UiCultureScope("zh-TW");
        using var harness = new OperationHarness(Ops.FolderView(Ops.Inbox));
        await harness.LoadAsync(Mail.Thread(1));
        harness.Context.Target = new CommandTarget(CommandTargetKind.SelectedConversations, [Ops.T(1)]);
        ShortcutResolver resolver = Resolver(harness);

        KeyResolution result = resolver.Resolve(new KeyInput(KeyChord.Parse("Shift+Delete"), CommandScope.List, false, false, false));

        Assert.Equal(KeyResolutionKind.Unavailable, result.Kind);
        Assert.Equal(Commands["Unavailable.OnlyInTrashOrJunkView"], result.Reason);
        Assert.Equal(harness.Commands.GetAvailability(CommandIds.DeletePermanently).Reason, result.Reason);
    }

    private static ShortcutResolver Resolver(OperationHarness harness) => new(
        new ShortcutService(harness.Registry, new InMemoryShortcutSettingsStore()),
        harness.Commands,
        TimeProvider.System);
}
