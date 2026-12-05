using MailDesk.Core.Compose;
using MailDesk.Presentation.Compose.Recipients;
using static MailDesk.Presentation.Tests.Compose.Recipients.Recipients;

namespace MailDesk.Presentation.Tests.Compose.Recipients;

public sealed class RecipientFieldTests
{
    [Theory]
    [InlineData(",")]
    [InlineData(";")]
    public void Typing_a_separator_turns_the_text_before_it_into_a_token(string separator)
    {
        RecipientFieldViewModel to = Fields().To;

        Type(to, "ming@example.com" + separator);

        Assert.Equal(["ming@example.com"], Addresses(to));
        Assert.Equal(string.Empty, to.InputText);
    }

    [Fact]
    public void A_space_breaks_only_after_a_valid_address()
    {
        RecipientFieldViewModel to = Fields().To;

        Type(to, "Wang Ming");
        Assert.Empty(to.Tokens);
        Assert.Equal("Wang Ming", to.InputText);

        to.InputText = string.Empty;
        Type(to, "ming@example.com ");
        Assert.Equal(["ming@example.com"], Addresses(to));
        Assert.Equal(string.Empty, to.InputText);
    }

    [Fact]
    public void A_separator_inside_a_quoted_name_or_angle_brackets_does_not_break()
    {
        RecipientFieldViewModel to = Fields().To;

        Type(to, "\"Wang, Ming\" <ming@example.com>");
        Assert.Empty(to.Tokens);

        Type(to, ";");
        RecipientToken token = Assert.Single(to.Tokens);
        Assert.Equal("Wang, Ming", token.DisplayName);
        Assert.Equal("ming@example.com", token.Address);
    }

    [Fact]
    public void Enter_turns_the_typed_text_into_a_token_and_is_handled()
    {
        RecipientFieldViewModel to = Fields().To;
        Type(to, "Wang Ming <ming@example.com>");

        bool handled = to.HandleKey(RecipientKey.Enter, shift: false, caretAtStart: false);

        Assert.True(handled);
        Assert.Equal(["Wang Ming"], Shown(to));
        Assert.Equal(string.Empty, to.InputText);
    }

    [Fact]
    public void Enter_with_nothing_typed_is_left_to_the_view()
    {
        RecipientFieldViewModel to = Fields().To;

        Assert.False(to.HandleKey(RecipientKey.Enter, shift: false, caretAtStart: true));
    }

    [Fact]
    public void Tab_turns_the_typed_text_into_a_token_and_lets_the_focus_move_on()
    {
        RecipientFieldViewModel to = Fields().To;
        Type(to, "ming@example.com");

        bool handled = to.HandleKey(RecipientKey.Tab, shift: false, caretAtStart: false);

        Assert.False(handled);
        Assert.Equal(["ming@example.com"], Addresses(to));
    }

    [Fact]
    public void Losing_the_focus_turns_the_typed_text_into_a_token()
    {
        RecipientFieldViewModel to = Fields().To;
        Type(to, "not an address");

        to.CommitInput();

        RecipientToken token = Assert.Single(to.Tokens);
        Assert.Equal("not an address", token.Address);
        Assert.Equal(RecipientTokenProblem.Invalid, token.Problem);
        Assert.Equal(string.Empty, to.InputText);
    }

    [Theory]
    [InlineData("ming@example.com", null)]
    [InlineData("Wang Ming <ming@example.com>", "Wang Ming")]
    [InlineData("\"Wang Ming\" <ming@example.com>", "Wang Ming")]
    [InlineData("ming@example.com (Wang Ming)", "Wang Ming")]
    public void Pasting_recognizes_the_four_address_forms(string text, string? name)
    {
        RecipientFieldViewModel to = Fields().To;

        Assert.True(to.Paste(text));

        RecipientToken token = Assert.Single(to.Tokens);
        Assert.Equal(name, token.DisplayName);
        Assert.Equal("ming@example.com", token.Address);
        Assert.Equal(RecipientTokenProblem.None, token.Problem);
    }

    [Fact]
    public void Pasting_with_mixed_separators_adds_every_address_at_once()
    {
        var fields = Fields();
        int changes = 0;
        fields.Changed += (_, _) => changes++;

        Assert.True(fields.To.Paste("a@example.com, B <b@example.org>; c@example.net\r\nd@example.com"));

        Assert.Equal(["a@example.com", "b@example.org", "c@example.net", "d@example.com"], Addresses(fields.To));
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Fragments_that_cannot_be_parsed_become_invalid_tokens_instead_of_being_dropped()
    {
        RecipientFieldViewModel to = Fields().To;

        to.Paste("a@example.com, not an address, Ming <broken");

        Assert.Equal(["a@example.com", "not an address", "Ming <broken"], Addresses(to));
        Assert.Equal(
            [RecipientTokenProblem.None, RecipientTokenProblem.Invalid, RecipientTokenProblem.Invalid],
            to.Tokens.Select(token => token.Problem));
    }

    [Fact]
    public void An_address_with_a_non_ascii_local_part_is_marked_unsupported()
    {
        RecipientFieldViewModel to = Fields().To;

        to.Paste("王小明@example.com");

        Assert.Equal(RecipientTokenProblem.Unsupported, Assert.Single(to.Tokens).Problem);
    }

    [Fact]
    public void Pasting_part_of_a_name_is_left_to_the_text_input()
    {
        RecipientFieldViewModel to = Fields().To;

        Assert.False(to.Paste("Wang"));
        Assert.Empty(to.Tokens);
    }

    [Fact]
    public void Recipients_copied_inside_the_app_keep_their_names()
    {
        RecipientFieldViewModel cc = Fields().Cc;
        string payload = RecipientText.Serialize([Address("ming@example.com", "Wang, Ming"), Address("not valid")]);

        cc.PasteRecipients(RecipientText.Deserialize(payload)!);

        Assert.Equal(["Wang, Ming", "not valid"], Shown(cc));
        Assert.Equal(RecipientTokenProblem.Invalid, cc.Tokens[1].Problem);
    }

    [Fact]
    public void The_same_address_appears_only_once_in_a_field_regardless_of_case()
    {
        RecipientFieldViewModel to = Fields().To;

        to.Paste("Ming@Example.com, ming@example.com");
        Type(to, "MING@EXAMPLE.COM,");

        Assert.Equal(["Ming@Example.com"], Addresses(to));
    }

    [Fact]
    public void Adding_an_address_to_one_field_removes_it_from_the_others()
    {
        var fields = Fields();
        fields.To.Paste("a@example.com, b@example.com");
        fields.Bcc.Paste("c@example.com");

        fields.Cc.Paste("A@EXAMPLE.COM, C@example.com");

        Assert.Equal(["b@example.com"], Addresses(fields.To));
        Assert.Equal(["A@EXAMPLE.COM", "C@example.com"], Addresses(fields.Cc));
        Assert.Empty(fields.Bcc.Tokens);
    }

    [Fact]
    public void Setting_the_addresses_keeps_the_first_occurrence_in_field_order()
    {
        var fields = Fields();

        fields.SetAddresses(new DraftAddresses(
            [Address("a@example.com")],
            [Address("A@example.com"), Address("b@example.com")],
            [Address("B@EXAMPLE.COM"), Address("c@example.com")]));

        Assert.Equal(["a@example.com"], Addresses(fields.To));
        Assert.Equal(["b@example.com"], Addresses(fields.Cc));
        Assert.Equal(["c@example.com"], Addresses(fields.Bcc));
    }

    [Fact]
    public void Dragging_a_token_moves_it_to_the_other_field_without_copying()
    {
        var fields = Fields();
        fields.To.Paste("Wang Ming <ming@example.com>, b@example.com");
        List<(RecipientFieldKind, RecipientChangeSource)> changes = [];
        fields.Changed += (_, e) => changes.Add((e.Field, e.Source));

        fields.Move(fields.To.Tokens[0], RecipientFieldKind.Bcc);

        Assert.Equal(["b@example.com"], Addresses(fields.To));
        Assert.Equal(["Wang Ming"], Shown(fields.Bcc));
        Assert.Equal([(RecipientFieldKind.To, RecipientChangeSource.User), (RecipientFieldKind.Bcc, RecipientChangeSource.User)], changes);
        Assert.True(fields.IsBccVisible);
    }

    [Fact]
    public void Dropping_a_token_on_its_own_field_changes_nothing()
    {
        var fields = Fields();
        fields.To.Paste("a@example.com, b@example.com");
        int changes = 0;
        fields.Changed += (_, _) => changes++;

        fields.Move(fields.To.Tokens[0], RecipientFieldKind.To);

        Assert.Equal(["a@example.com", "b@example.com"], Addresses(fields.To));
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Backspace_at_the_start_selects_the_last_token_and_a_second_press_deletes_it()
    {
        RecipientFieldViewModel to = Fields().To;
        to.Paste("a@example.com, b@example.com");

        Assert.True(to.HandleKey(RecipientKey.Backspace, shift: false, caretAtStart: true));
        Assert.Same(to.Tokens[1], to.FocusedToken);
        Assert.Equal([false, true], to.Tokens.Select(token => token.IsSelected));

        Assert.True(to.HandleKey(RecipientKey.Backspace, shift: false, caretAtStart: true));
        Assert.Equal(["a@example.com"], Addresses(to));
        Assert.Null(to.FocusedToken);
        Assert.False(to.HasSelection);
    }

    [Fact]
    public void Backspace_after_some_text_is_left_to_the_text_input()
    {
        RecipientFieldViewModel to = Fields().To;
        to.Paste("a@example.com");
        to.InputText = "b";

        Assert.False(to.HandleKey(RecipientKey.Backspace, shift: false, caretAtStart: false));
        Assert.False(to.HasSelection);
    }

    [Fact]
    public void Left_and_right_move_the_selection_between_tokens_and_shift_extends_it()
    {
        RecipientFieldViewModel to = Fields().To;
        to.Paste("a@example.com, b@example.com, c@example.com");

        to.HandleKey(RecipientKey.Left, shift: false, caretAtStart: true);
        Assert.Equal(["c@example.com"], to.SelectedTokens.Select(token => token.Address));

        to.HandleKey(RecipientKey.Left, shift: false, caretAtStart: true);
        Assert.Equal(["b@example.com"], to.SelectedTokens.Select(token => token.Address));

        to.HandleKey(RecipientKey.Left, shift: true, caretAtStart: true);
        Assert.Equal(["a@example.com", "b@example.com"], to.SelectedTokens.Select(token => token.Address));
        Assert.Same(to.Tokens[0], to.FocusedToken);

        to.HandleKey(RecipientKey.Left, shift: true, caretAtStart: true);
        Assert.Same(to.Tokens[0], to.FocusedToken);

        to.HandleKey(RecipientKey.Right, shift: false, caretAtStart: true);
        Assert.Equal(["b@example.com"], to.SelectedTokens.Select(token => token.Address));

        to.HandleKey(RecipientKey.Right, shift: false, caretAtStart: true);
        to.HandleKey(RecipientKey.Right, shift: false, caretAtStart: true);
        Assert.False(to.HasSelection);
        Assert.Null(to.FocusedToken);
    }

    [Fact]
    public void Right_without_a_selection_is_left_to_the_text_input()
    {
        RecipientFieldViewModel to = Fields().To;
        to.Paste("a@example.com");

        Assert.False(to.HandleKey(RecipientKey.Right, shift: false, caretAtStart: true));
        Assert.False(to.HandleKey(RecipientKey.Left, shift: false, caretAtStart: false));
    }

    [Fact]
    public void Delete_removes_all_selected_tokens()
    {
        RecipientFieldViewModel to = Fields().To;
        to.Paste("a@example.com, b@example.com, c@example.com");
        to.Select(to.Tokens[1], extend: false);
        to.Select(to.Tokens[2], extend: true);

        Assert.True(to.HandleKey(RecipientKey.Delete, shift: false, caretAtStart: false));

        Assert.Equal(["a@example.com"], Addresses(to));
        Assert.False(to.HasSelection);
    }

    [Fact]
    public void Escape_clears_the_selection()
    {
        RecipientFieldViewModel to = Fields().To;
        to.Paste("a@example.com");
        to.Select(to.Tokens[0], extend: false);

        Assert.True(to.HandleKey(RecipientKey.Escape, shift: false, caretAtStart: true));
        Assert.False(to.HasSelection);
        Assert.False(to.HandleKey(RecipientKey.Escape, shift: false, caretAtStart: true));
    }

    [Fact]
    public void F2_edits_the_focused_token_and_the_result_can_split_into_several_tokens_in_place()
    {
        RecipientFieldViewModel to = Fields().To;
        to.Paste("a@example.com, Wang Ming <ming@example.com>, c@example.com");
        to.Select(to.Tokens[1], extend: false);

        Assert.True(to.HandleKey(RecipientKey.F2, shift: false, caretAtStart: true));
        Assert.Equal("Wang Ming <ming@example.com>", to.InputText);
        Assert.Equal(["a@example.com", "c@example.com"], Addresses(to));
        Assert.Null(to.FocusedToken);

        to.InputText = "x@example.com, y@example.com";
        to.CommitInput();

        Assert.Equal(["a@example.com", "x@example.com", "y@example.com", "c@example.com"], Addresses(to));
    }

    [Fact]
    public void Editing_a_token_whose_name_has_a_comma_quotes_the_name_so_it_parses_back()
    {
        RecipientFieldViewModel to = Fields().To;
        to.PasteRecipients([Address("ming@example.com", "Wang, Ming")]);

        to.Edit(to.Tokens[0]);
        Assert.Equal("\"Wang, Ming\" <ming@example.com>", to.InputText);

        to.CommitInput();
        RecipientToken token = Assert.Single(to.Tokens);
        Assert.Equal("Wang, Ming", token.DisplayName);
    }

    [Fact]
    public void While_composing_nothing_is_broken_into_tokens_and_keys_belong_to_the_input_method()
    {
        var suggestions = new FakeSuggestions();
        RecipientFieldViewModel to = Fields(suggestions).To;

        to.IsComposing = true;
        to.InputText = "王小明 <ming@example.com>,";
        bool enter = to.HandleKey(RecipientKey.Enter, shift: false, caretAtStart: false);
        bool tab = to.HandleKey(RecipientKey.Tab, shift: false, caretAtStart: false);

        Assert.False(enter);
        Assert.False(tab);
        Assert.Empty(to.Tokens);
        Assert.Empty(suggestions.Queries);

        to.IsComposing = false;
        Assert.Equal(["ming@example.com"], Addresses(to));
    }

    [Fact]
    public void User_changes_and_programmatic_changes_are_reported_separately()
    {
        var fields = Fields();
        List<(RecipientFieldKind, RecipientChangeSource)> changes = [];
        fields.Changed += (_, e) => changes.Add((e.Field, e.Source));

        fields.SetAddresses(new DraftAddresses([Address("a@example.com")], [], []));
        changes.Clear();

        fields.To.Add([Address("b@example.com")]);
        Type(fields.Cc, "c@example.com,");
        fields.To.Remove(fields.To.Tokens[0], RecipientChangeSource.User);

        Assert.Equal(
            [
                (RecipientFieldKind.To, RecipientChangeSource.Program),
                (RecipientFieldKind.Cc, RecipientChangeSource.User),
                (RecipientFieldKind.To, RecipientChangeSource.User),
            ],
            changes);
        Assert.Equal(["b@example.com"], fields.Addresses.To.Select(address => address.Address));
        Assert.Equal(["c@example.com"], fields.Addresses.Cc.Select(address => address.Address));
    }

    [Fact]
    public void Typing_without_a_separator_is_not_a_change()
    {
        var fields = Fields();
        int changes = 0;
        fields.Changed += (_, _) => changes++;

        Type(fields.To, "ming");

        Assert.Equal(0, changes);
    }

    [Fact]
    public void Replace_puts_the_new_addresses_where_the_token_was()
    {
        RecipientFieldViewModel to = Fields().To;
        to.Paste("a@example.com, b@example.com, c@example.com");

        to.Replace(to.Tokens[1], [Address("x@example.com"), Address("y@example.com")]);

        Assert.Equal(["a@example.com", "x@example.com", "y@example.com", "c@example.com"], Addresses(to));
    }

    [Fact]
    public void Cc_and_bcc_are_hidden_until_they_have_values_or_are_expanded()
    {
        var fields = Fields();
        List<RecipientFieldKind> focus = [];
        fields.FocusRequested += (_, kind) => focus.Add(kind);

        Assert.False(fields.IsCcVisible);
        Assert.False(fields.IsBccVisible);

        fields.SetAddresses(new DraftAddresses([], [Address("a@example.com")], []));
        Assert.True(fields.IsCcVisible);
        Assert.False(fields.IsBccVisible);
        Assert.Empty(focus);

        fields.ShowBccCommand.Execute(null);
        Assert.True(fields.IsBccVisible);
        Assert.Equal([RecipientFieldKind.Bcc], focus);
    }

    [Fact]
    public void An_emptied_cc_stays_visible_until_backspace_collapses_it_and_returns_the_focus()
    {
        var fields = Fields();
        List<RecipientFieldKind> focus = [];
        fields.FocusRequested += (_, kind) => focus.Add(kind);
        fields.SetAddresses(new DraftAddresses([], [Address("a@example.com")], []));

        fields.Cc.Remove(fields.Cc.Tokens[0], RecipientChangeSource.User);
        Assert.True(fields.IsCcVisible);

        Assert.True(fields.Cc.HandleKey(RecipientKey.Backspace, shift: false, caretAtStart: true));
        Assert.False(fields.IsCcVisible);
        Assert.Equal([RecipientFieldKind.To], focus);
    }

    [Fact]
    public void Backspace_in_an_empty_bcc_returns_the_focus_to_a_visible_cc_and_the_to_field_never_collapses()
    {
        var fields = Fields();
        List<RecipientFieldKind> focus = [];
        fields.ShowCc();
        fields.ShowBcc();
        fields.FocusRequested += (_, kind) => focus.Add(kind);

        Assert.True(fields.Bcc.HandleKey(RecipientKey.Backspace, shift: false, caretAtStart: true));
        Assert.False(fields.To.HandleKey(RecipientKey.Backspace, shift: false, caretAtStart: true));

        Assert.False(fields.IsBccVisible);
        Assert.True(fields.IsCcVisible);
        Assert.Equal([RecipientFieldKind.Cc], focus);
    }

    [Fact]
    public void Committing_all_fields_turns_pending_text_into_tokens()
    {
        var fields = Fields();
        Type(fields.To, "a@example.com");
        fields.ShowCc();
        Type(fields.Cc, "b@example.com");

        fields.CommitInput();

        Assert.Equal(["a@example.com"], fields.Addresses.To.Select(address => address.Address));
        Assert.Equal(["b@example.com"], fields.Addresses.Cc.Select(address => address.Address));
    }

    [Fact]
    public void Field_labels_are_localized()
    {
        var fields = Fields();

        using (Mailbox.CultureScope.English())
        {
            Assert.Equal(["To", "Cc", "Bcc"], new[] { fields.To.Label, fields.Cc.Label, fields.Bcc.Label });
        }

        using (Mailbox.CultureScope.Chinese())
        {
            Assert.Equal("收件者", fields.To.Label);
        }
    }
}
