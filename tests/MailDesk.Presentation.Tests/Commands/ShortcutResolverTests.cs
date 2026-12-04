using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Tests.Commands;

public sealed class ShortcutResolverTests
{
    private static readonly TimeSpan Tick = TimeSpan.FromTicks(1);

    private static CommandHarness Gmail() => new(new ShortcutSettings { Template = ShortcutTemplate.Gmail });

    private static Shortcut[] Keys(params string[] shortcuts) => [.. shortcuts.Select(Shortcut.Parse)];

    [Fact]
    public void A_bound_key_executes_its_command()
    {
        CommandHarness harness = new();

        KeyResolution resolution = harness.Press("Ctrl+Shift+P");

        Assert.Equal(new KeyResolution(KeyResolutionKind.Executed, CommandIds.CommandPalette), resolution);
        Assert.True(resolution.IsHandled);
        Assert.Equal([CommandIds.CommandPalette], harness.ExecutedIds);
    }

    [Theory]
    [InlineData("Esc")]
    [InlineData("Ctrl+Shift+P")]
    [InlineData("J")]
    public void Keys_are_not_resolved_while_the_input_method_is_composing(string chord)
    {
        CommandHarness harness = Gmail();

        KeyResolution resolution = harness.Press(chord, CommandScope.List, composing: true);

        Assert.Equal(KeyResolution.Unhandled, resolution);
        Assert.Empty(harness.Executed);
    }

    [Theory]
    [InlineData("J")]
    [InlineData("Shift+3")]
    [InlineData("Shift+I")]
    [InlineData("/")]
    [InlineData("Down")]
    [InlineData("Enter")]
    [InlineData("Backspace")]
    [InlineData("Delete")]
    [InlineData("Insert")]
    public void Keys_without_Ctrl_or_Alt_go_to_a_focused_text_input(string chord)
    {
        CommandHarness harness = Gmail();
        harness.Context.WithTarget(CommandTargetKind.SelectedConversations, "conversation-1");
        harness.Context.WithTarget(CommandTargetKind.SingleConversation, "conversation-1");

        Assert.True(harness.Press(chord, CommandScope.List).IsHandled);
        harness.Executed.Clear();

        Assert.Equal(KeyResolution.Unhandled, harness.Press(chord, CommandScope.List, textInput: true));
        Assert.Empty(harness.Executed);
    }

    [Theory]
    [InlineData("Esc", CommandIds.Escape)]
    [InlineData("F6", CommandIds.FocusNextRegion)]
    [InlineData("Shift+F6", CommandIds.FocusPreviousRegion)]
    [InlineData("Alt+1", CommandIds.FocusNavigation)]
    [InlineData("Ctrl+E", CommandIds.FocusSearch)]
    [InlineData("Ctrl+Shift+P", CommandIds.CommandPalette)]
    public void Function_keys_Esc_and_non_editing_combinations_still_work_in_a_text_input(string chord, string commandId)
    {
        CommandHarness harness = new();

        KeyResolution resolution = harness.Press(chord, textInput: true);

        Assert.Equal(KeyResolutionKind.Executed, resolution.Kind);
        Assert.Equal(commandId, resolution.CommandId);
    }

    [Theory]
    [InlineData("Ctrl+A")]
    [InlineData("Ctrl+C")]
    [InlineData("Ctrl+X")]
    [InlineData("Ctrl+V")]
    [InlineData("Ctrl+Z")]
    [InlineData("Ctrl+Y")]
    [InlineData("Ctrl+Left")]
    [InlineData("Ctrl+Right")]
    [InlineData("Ctrl+Up")]
    [InlineData("Ctrl+Down")]
    [InlineData("Ctrl+Home")]
    [InlineData("Ctrl+End")]
    [InlineData("Ctrl+Backspace")]
    [InlineData("Ctrl+Delete")]
    [InlineData("Ctrl+Shift+Left")]
    [InlineData("Ctrl+Shift+End")]
    [InlineData("Ctrl+Shift+Z")]
    public void Editing_combinations_go_to_a_focused_text_input_even_when_bound(string chord)
    {
        CommandHarness harness = new();

        // 編輯用的組合可能已經是某個命令的預設綁定（Ctrl+Z 是復原）；先清掉才換成折疊窗格持有
        Assert.Empty(harness.Shortcuts.SetCustomBindings(CommandIds.Undo, []));
        Assert.Empty(harness.Shortcuts.SetCustomBindings(CommandIds.ToggleFolderPane, Keys(chord)));

        Assert.Equal(KeyResolutionKind.Executed, harness.Press(chord).Kind);
        Assert.Equal(KeyResolution.Unhandled, harness.Press(chord, textInput: true));
    }

    [Theory]
    [InlineData("Ctrl+Alt+A", false)]
    [InlineData("Alt+Left", false)]
    [InlineData("Ctrl+N", false)]
    [InlineData("Ctrl+Shift+V", true)]
    [InlineData("Shift+Esc", false)]
    [InlineData("Shift+F1", false)]
    [InlineData("Space", true)]
    [InlineData("Tab", true)]
    public void Only_typing_and_editing_keys_are_reserved_for_text_input(string chord, bool reserved)
    {
        Assert.Equal(reserved, ShortcutResolver.IsReservedForTextInput(KeyChord.Parse(chord)));
    }

    [Fact]
    public void Single_key_bindings_are_not_resolved_when_single_key_shortcuts_are_off()
    {
        CommandHarness harness = new(new ShortcutSettings { Template = ShortcutTemplate.Gmail, SingleKeyShortcuts = false });

        Assert.Equal(KeyResolution.Unhandled, harness.Press("J", CommandScope.List));
        Assert.Equal(KeyResolution.Unhandled, harness.Press("G", CommandScope.List));
        Assert.Equal(KeyResolution.Unhandled, harness.Press("/"));
        Assert.Equal(KeyResolutionKind.Executed, harness.Press("Down", CommandScope.List).Kind);
        Assert.Equal(KeyResolutionKind.Executed, harness.Press("Shift+Down", CommandScope.List).Kind);
        Assert.Equal(KeyResolutionKind.Executed, harness.Press("Ctrl+E").Kind);
        Assert.Equal([CommandIds.ListSelectNext, CommandIds.ListExtendNext, CommandIds.FocusSearch], harness.ExecutedIds);
    }

    [Fact]
    public void The_innermost_scope_with_a_binding_decides_the_command()
    {
        CommandHarness harness = Gmail();

        harness.Press("J", CommandScope.List);
        harness.Press("J", CommandScope.Reading);

        Assert.Equal([CommandIds.ListSelectNext, CommandIds.ReadingNextConversation], harness.ExecutedIds);
    }

    [Fact]
    public void Region_bindings_do_not_apply_outside_their_region()
    {
        CommandHarness harness = Gmail();

        Assert.Equal(KeyResolution.Unhandled, harness.Press("J", CommandScope.Navigation));
        Assert.Equal(KeyResolution.Unhandled, harness.Press("Down"));
        Assert.Empty(harness.Executed);
    }

    [Fact]
    public void Window_and_application_bindings_apply_in_every_region()
    {
        CommandHarness harness = new();

        harness.Press("Ctrl+/", CommandScope.Reading);
        harness.Press("Alt+F1", CommandScope.Navigation);

        Assert.Equal([CommandIds.ShowShortcuts, CommandIds.ToggleFolderPane], harness.ExecutedIds);
    }

    [Fact]
    public void An_inner_binding_shadows_the_same_key_in_an_outer_scope()
    {
        CommandHarness harness = Gmail();
        Assert.Empty(harness.Shortcuts.SetCustomBindings(CommandIds.ToggleFolderPane, Keys("J")));

        harness.Press("J", CommandScope.List);
        harness.Press("J", CommandScope.Navigation);

        Assert.Equal([CommandIds.ListSelectNext, CommandIds.ToggleFolderPane], harness.ExecutedIds);
    }

    [Fact]
    public void The_search_stops_at_the_first_binding_even_when_its_command_is_unavailable()
    {
        using UiCultureScope culture = new("zh-TW");
        CommandHarness harness = new();
        Assert.Empty(harness.Shortcuts.SetCustomBindings(CommandIds.ToggleFolderPane, Keys("Enter")));

        KeyResolution resolution = harness.Press("Enter", CommandScope.List);

        Assert.Equal(new KeyResolution(KeyResolutionKind.Unavailable, CommandIds.ListOpen, "請先只選取一個討論串"), resolution);
        Assert.Empty(harness.Executed);
    }

    [Fact]
    public void A_shortcut_for_an_unavailable_command_is_handled_and_reports_the_reason()
    {
        using UiCultureScope culture = new("zh-TW");
        CommandHarness harness = new();
        harness.Context.AccountState = MailAccountState.NoAccounts;

        KeyResolution resolution = harness.Press("Ctrl+N");

        Assert.Equal(KeyResolutionKind.Unavailable, resolution.Kind);
        Assert.True(resolution.IsHandled);
        Assert.Equal(CommandIds.Compose, resolution.CommandId);
        Assert.Equal("尚未新增帳號", resolution.Reason);
        Assert.Empty(harness.Executed);
    }

    [Fact]
    public void The_first_key_of_a_sequence_waits_for_the_second()
    {
        CommandHarness harness = Gmail();

        Assert.Equal(KeyResolution.AwaitingNextKey, harness.Press("G", CommandScope.List));
        Assert.True(KeyResolution.AwaitingNextKey.IsHandled);
        Assert.Empty(harness.Executed);

        Assert.Equal(new KeyResolution(KeyResolutionKind.Executed, CommandIds.GoToInbox), harness.Press("I", CommandScope.List));
    }

    [Fact]
    public void The_second_key_is_accepted_up_to_one_and_a_half_seconds_later()
    {
        CommandHarness harness = Gmail();

        harness.Press("G");
        harness.Time.Advance(ShortcutResolver.SequenceTimeout);
        harness.Press("S");

        Assert.Equal([CommandIds.GoToStarred], harness.ExecutedIds);
    }

    [Fact]
    public void After_the_wait_expires_the_second_key_is_resolved_on_its_own()
    {
        CommandHarness harness = Gmail();

        harness.Press("G");
        harness.Time.Advance(ShortcutResolver.SequenceTimeout + Tick);
        KeyResolution resolution = harness.Press("S");

        // S 單獨是「加上或移除星號」，不是「前往星號」
        Assert.Equal(CommandIds.ToggleStar, resolution.CommandId);
        Assert.DoesNotContain(CommandIds.GoToStarred, harness.ExecutedIds);
    }

    [Fact]
    public void A_second_key_that_completes_no_sequence_cancels_it_and_is_resolved_as_a_new_first_key()
    {
        CommandHarness harness = Gmail();

        harness.Press("G", CommandScope.List);
        KeyResolution resolution = harness.Press("J", CommandScope.List);

        Assert.Equal(new KeyResolution(KeyResolutionKind.Executed, CommandIds.ListSelectNext), resolution);
        Assert.Equal(KeyResolution.Unhandled, harness.Press("I", CommandScope.List));
    }

    [Fact]
    public void A_repeated_first_key_starts_a_new_wait()
    {
        CommandHarness harness = Gmail();

        harness.Press("G");
        Assert.Equal(KeyResolution.AwaitingNextKey, harness.Press("G"));
        harness.Press("D");

        Assert.Equal([CommandIds.GoToDrafts], harness.ExecutedIds);
    }

    [Fact]
    public void A_key_given_to_the_input_method_ends_the_wait()
    {
        CommandHarness harness = Gmail();

        harness.Press("G");
        harness.Press("I", composing: true);

        Assert.Equal(KeyResolution.Unhandled, harness.Press("I"));
        Assert.Empty(harness.Executed);
    }

    [Fact]
    public void Sequences_bound_in_an_outer_scope_complete_while_focus_is_in_a_region()
    {
        CommandHarness harness = Gmail();

        harness.Press("G", CommandScope.Reading);
        harness.Press("T", CommandScope.Reading);

        Assert.Equal([CommandIds.GoToSent], harness.ExecutedIds);
    }

    [Fact]
    public void Keys_without_a_binding_are_handed_back()
    {
        CommandHarness harness = new();

        Assert.Equal(KeyResolution.Unhandled, harness.Press("Ctrl+Shift+F12"));
        Assert.Equal(KeyResolution.Unhandled, harness.Press("J", CommandScope.List));
        Assert.Empty(harness.Executed);
    }

    [Theory]
    [InlineData("Ctrl+N", CommandScope.Window)]
    [InlineData("Delete", CommandScope.List)]
    [InlineData("Down", CommandScope.List)]
    [InlineData("F6", CommandScope.Window)]
    [InlineData("Ctrl+Shift+P", CommandScope.Window)]
    public void While_a_modal_overlay_is_open_workspace_commands_are_not_resolved(string chord, CommandScope focus)
    {
        CommandHarness harness = new();
        harness.Context.WithTarget(CommandTargetKind.SelectedConversations, "conversation");

        Assert.Equal(KeyResolution.Unhandled, harness.Press(chord, focus, overlayOpen: true));
        Assert.Empty(harness.Executed);

        // 同一個按鍵在沒有覆蓋介面時確實有綁定，上面的結果不是因為按鍵本來就沒有作用
        Assert.True(harness.Press(chord, focus).IsHandled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Esc_still_cancels_while_a_modal_overlay_is_open(bool focusInTextInput)
    {
        CommandHarness harness = new();

        KeyResolution resolution = harness.Press("Esc", textInput: focusInTextInput, overlayOpen: true);

        Assert.Equal(KeyResolutionKind.Executed, resolution.Kind);
        Assert.Equal([CommandIds.Escape], harness.ExecutedIds);
    }

    [Fact]
    public void A_sequence_started_before_the_overlay_opened_does_not_complete_behind_it()
    {
        CommandHarness harness = new(new ShortcutSettings { Template = ShortcutTemplate.Gmail });

        Assert.Equal(KeyResolution.AwaitingNextKey, harness.Press("G"));
        Assert.Equal(KeyResolution.Unhandled, harness.Press("I", overlayOpen: true));
        Assert.Empty(harness.Executed);
    }
}
