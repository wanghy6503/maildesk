using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.Presentation.Compose.Recipients;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Compose.Editor;
using MailDesk.Presentation.Tests.Feedback;
using static MailDesk.Presentation.Tests.Compose.ComposeTest;

namespace MailDesk.Presentation.Tests.Compose;

public sealed class ComposeViewModelTests
{
    private readonly ComposeHarness _harness = new(WorkAccount, WorkAlias, PersonalAccount);

    private FakeDraftService Drafts => _harness.Drafts;

    [Fact]
    public async Task A_new_message_without_an_identity_leaves_the_sender_empty_and_required()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync(State(1, identity: null));

        Assert.Null(compose.SelectedIdentity);
        Assert.True(compose.IsIdentityRequired);
        Assert.Equal(3, compose.IdentityOptions.Count);
        Assert.Equal([Work, Personal], compose.Recipients.SuggestionAccounts);
    }

    [Fact]
    public async Task A_new_message_with_the_identity_of_a_single_account_view_shows_it_selected()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync(State(1, identity: PersonalAccount.Id, account: Personal));

        Assert.Equal(PersonalAccount, compose.SelectedIdentity!.Identity);
        Assert.False(compose.IsIdentityRequired);
        Assert.Equal([Personal], compose.Recipients.SuggestionAccounts);
        Assert.Equal("me@example.org", compose.SelectedIdentity.Text);
    }

    [Fact]
    public async Task A_reply_offers_only_the_identities_of_the_source_account_grouped_under_the_account_address()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync(State(1, DraftKind.Reply, WorkAccount.Id, To("alice@example.com"), "Re: Hello"));

        Assert.Equal([WorkAccount.Id, WorkAlias.Id], compose.IdentityOptions.Select(option => option.Identity.Id));
        Assert.All(compose.IdentityOptions, option => Assert.Equal("me@example.com", option.AccountText));
        Assert.Equal("Sales <sales@example.com>", compose.IdentityOptions[1].Text);
    }

    [Fact]
    public async Task A_copy_field_with_a_value_is_always_visible()
    {
        DraftAddresses addresses = new([new EmailAddress(null, "a@example.com")], [new EmailAddress(null, "b@example.com")], []);

        (ComposeViewModel compose, _) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id, addresses: addresses));

        Assert.True(compose.Recipients.IsCcVisible);
        Assert.False(compose.Recipients.IsBccVisible);
    }

    [Fact]
    public async Task An_empty_copy_field_can_be_shown_and_collapses_with_backspace_once_cleared()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        RecipientFieldsViewModel recipients = compose.Recipients;
        Assert.False(recipients.IsCcVisible);

        recipients.ShowCc();
        recipients.Cc.InputText = "b@example.com";
        recipients.Cc.CommitInput();
        Assert.True(recipients.IsCcVisible);

        recipients.Cc.Remove(recipients.Cc.Tokens[0], RecipientChangeSource.User);
        Assert.True(recipients.IsCcVisible);
        Assert.True(recipients.Cc.HandleKey(RecipientKey.Backspace, shift: false, caretAtStart: true));

        Assert.False(recipients.IsCcVisible);
    }

    [Theory]
    [InlineData(DraftKind.Reply, false)]
    [InlineData(DraftKind.ReplyAll, false)]
    [InlineData(DraftKind.Forward, true)]
    [InlineData(DraftKind.New, true)]
    public async Task Replies_collapse_the_subject_field_while_forwards_and_new_messages_show_it(DraftKind kind, bool visible)
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync(State(1, kind, WorkAccount.Id, To("alice@example.com"), "Re: Hello"));

        Assert.Equal(visible, compose.IsSubjectVisible);
        Assert.Equal("Re: Hello", compose.Subject);
    }

    [Fact]
    public async Task The_subject_link_shows_the_collapsed_subject_and_moves_the_focus_there()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync(State(1, DraftKind.Reply, WorkAccount.Id, To("alice@example.com"), "Re: Hello"));
        List<ComposeFocusTarget> focus = [];
        compose.FocusRequested += (_, target) => focus.Add(target);

        compose.ShowSubjectCommand.Execute(null);

        Assert.True(compose.IsSubjectVisible);
        Assert.Equal([ComposeFocusTarget.Subject], focus);
    }

    [Fact]
    public async Task The_window_title_is_the_subject_or_new_message_when_it_is_blank()
    {
        using UiCultureScope culture = new("zh-TW");
        (ComposeViewModel compose, _) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));

        Assert.Equal("新郵件", compose.WindowTitle);
        compose.Subject = "  Plans  ";
        Assert.Equal("Plans", compose.WindowTitle);
    }

    [Fact]
    public async Task A_body_first_draft_puts_the_focus_at_the_start_of_the_editor_once_the_document_is_in()
    {
        (_, FakeComposeEditor editor) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id, addresses: To("alice@example.com"), subject: "Hi"));

        Assert.Equal([ComposeEditorFocusPosition.Start], editor.Focuses);
    }

    [Fact]
    public async Task The_quote_is_shown_with_the_rendered_html_and_inline_images_are_registered()
    {
        DraftEditState state = State(1, DraftKind.Reply, WorkAccount.Id, To("alice@example.com"), "Re: Hi") with
        {
            Document = DocumentWithQuote("<p>original</p>"),
            Attachments = [new DraftAttachment(5, "logo.png", "image/png", 4, DraftAttachmentState.Ready) { ContentId = "logo@example.com" }],
        };

        (_, FakeComposeEditor editor) = await _harness.OpenAsync(state);

        Assert.Equal([("<source@example.com>", "rendered:<p>original</p>")], editor.QuoteDisplays);
        Assert.Contains(editor.ImageSources, sources => sources.ContainsKey("logo@example.com"));
    }

    [Fact]
    public async Task An_adopted_draft_imports_its_html_and_saves_once_without_becoming_modified()
    {
        DraftEditState state = State(1, identity: WorkAccount.Id) with { Document = null, ImportHtml = "<p>from another client</p>" };

        (ComposeViewModel compose, FakeComposeEditor editor) = await _harness.OpenAsync(state);
        _harness.Time.Advance(Quiet);

        Assert.Equal(["<p>from another client</p>"], editor.ImportedHtml);
        DraftSaveRequest save = Assert.Single(Drafts.Saves);
        Assert.False(save.UserModified);
        Assert.False(compose.IsAutoSaveStopped);
    }

    [Fact]
    public async Task Changes_are_saved_after_three_hundred_milliseconds_without_another_change()
    {
        (_, FakeComposeEditor editor) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));

        editor.RaiseChanged();
        _harness.Time.Advance(TimeSpan.FromMilliseconds(299));
        Assert.Empty(Drafts.Saves);

        _harness.Time.Advance(TimeSpan.FromMilliseconds(1));
        DraftSaveRequest save = Assert.Single(Drafts.Saves);
        Assert.True(save.UserModified);
        Assert.Equal(1, save.ExpectedRevision);
    }

    [Fact]
    public async Task Continuous_typing_is_saved_two_seconds_after_the_first_unsaved_change()
    {
        (_, FakeComposeEditor editor) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));

        for (int i = 0; i < 19; i++)
        {
            editor.RaiseChanged();
            _harness.Time.Advance(TimeSpan.FromMilliseconds(100));
        }

        Assert.Empty(Drafts.Saves);
        editor.RaiseChanged();
        _harness.Time.Advance(TimeSpan.FromMilliseconds(100));

        Assert.Single(Drafts.Saves);
    }

    [Fact]
    public async Task A_change_during_a_save_is_saved_again_as_soon_as_the_save_completes()
    {
        (_, FakeComposeEditor editor) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        Drafts.SaveGate = new TaskCompletionSource();

        editor.RaiseChanged();
        _harness.Time.Advance(Quiet);
        Assert.Single(Drafts.Saves);
        editor.RaiseChanged();
        _harness.Time.Advance(TimeSpan.FromSeconds(5));
        Assert.Single(Drafts.Saves);

        TaskCompletionSource gate = Drafts.SaveGate;
        Drafts.SaveGate = null;
        gate.SetResult();

        await EventuallyAsync(() => Drafts.Saves.Count == 2);
        Assert.Equal(2, Drafts.Saves[1].ExpectedRevision);
    }

    [Fact]
    public async Task While_the_input_method_is_composing_the_save_is_retried_later()
    {
        (_, FakeComposeEditor editor) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        ComposeEditorContentResult content = editor.ContentResult;
        editor.ContentResult = new ComposeEditorContentResult(ComposeEditorStatus.Composing, null);

        editor.RaiseChanged();
        _harness.Time.Advance(Quiet);
        Assert.Empty(Drafts.Saves);
        Assert.Equal(1, editor.ContentRequests);

        editor.ContentResult = content;
        _harness.Time.Advance(Quiet);

        Assert.Single(Drafts.Saves);
    }

    [Fact]
    public async Task A_conflicting_save_stops_autosave_and_explains_why_inline()
    {
        using UiCultureScope culture = new("zh-TW");
        (ComposeViewModel compose, FakeComposeEditor editor) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        Drafts.Update(new DraftId(1), state => state with { Revision = 5 });

        editor.RaiseChanged();
        _harness.Time.Advance(Quiet);
        editor.RaiseChanged();
        _harness.Time.Advance(TimeSpan.FromSeconds(5));

        Assert.Single(Drafts.Saves);
        Assert.True(compose.IsAutoSaveStopped);
        Assert.Contains("另一個視窗", compose.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Changes_made_by_the_host_and_expanding_the_quote_do_not_save_or_modify_the_draft()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));

        editor.RaiseChanged(ComposeEditorChangeOrigin.Host);
        _harness.Time.Advance(TimeSpan.FromSeconds(5));
        Assert.Empty(Drafts.Saves);

        Assert.True(await compose.CloseAsync());
        Assert.Empty(Drafts.Saves);
        Assert.False(Drafts.States.ContainsKey(new DraftId(1)));
    }

    [Fact]
    public async Task Recipient_and_subject_edits_by_the_user_modify_the_draft_but_loading_them_does_not()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id, addresses: To("alice@example.com"), subject: "Hi"));
        _harness.Time.Advance(TimeSpan.FromSeconds(5));
        Assert.Empty(Drafts.Saves);

        compose.Subject = "Hi there";
        _harness.Time.Advance(Quiet);
        compose.Recipients.To.InputText = "bob@example.com";
        compose.Recipients.To.CommitInput();
        _harness.Time.Advance(Quiet);

        Assert.Equal(2, Drafts.Saves.Count);
        Assert.All(Drafts.Saves, save => Assert.True(save.UserModified));
        Assert.Equal("Hi there", Drafts.Saves[0].Subject);
        Assert.Equal(["alice@example.com", "bob@example.com"], Drafts.Saves[1].Addresses.To.Select(address => address.Address));
    }

    [Fact]
    public async Task Formatting_commands_from_the_toolbar_are_user_modifications()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));

        await compose.RunFormatAsync("format.bold");
        _harness.Time.Advance(Quiet);

        Assert.Equal([ComposeEditorCommand.ToggleBold], editor.Commands);
        Assert.True(Assert.Single(Drafts.Saves).UserModified);
    }

    [Fact]
    public async Task The_toolbar_follows_the_selection_and_is_hidden_for_plain_text()
    {
        (ComposeViewModel html, FakeComposeEditor editor) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        editor.RaiseSelection(new ComposeEditorSelection(true, ["bold"], "c3", null, "left", ["paragraph", "blockquote"], null, true, false, false));

        Assert.True(html.Toolbar.IsVisible);
        Assert.True(html.Toolbar.IsBold);
        Assert.False(html.Toolbar.IsItalic);
        Assert.True(html.Toolbar.IsQuote);
        Assert.Equal("c3", html.Toolbar.Color);

        (ComposeViewModel plain, _) = await _harness.OpenAsync(State(2, identity: WorkAccount.Id, format: DraftFormat.Plain));
        Assert.False(plain.Toolbar.IsVisible);
        Assert.True(plain.IsPlainText);
    }

    [Fact]
    public async Task Switching_to_plain_text_asks_first_and_keeps_html_when_cancelled()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        var presenter = new RecordingConfirmationPresenter();
        compose.Confirmations = new ConfirmationService(presenter);

        Task cancelled = compose.ConvertToPlainAsync();
        presenter.Shown[0].Result.SetResult(ConfirmationResult.Cancelled);
        await cancelled;
        Assert.Empty(editor.Commands);

        Task confirmed = compose.ConvertToPlainAsync();
        presenter.Shown[1].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await confirmed;

        Assert.Equal([ComposeEditorCommand.ConvertToPlain], editor.Commands);
        Assert.True(compose.IsPlainText);
        Assert.False(compose.Toolbar.IsVisible);
    }

    [Fact]
    public async Task Switching_identity_replaces_the_default_signature_of_the_previous_identity_and_saves_at_once()
    {
        _harness.Signatures.Signatures[new SignatureId(502)] = new SignatureContent(new SignatureId(502), "<p>Sales</p>", "Sales");
        (ComposeViewModel compose, FakeComposeEditor editor) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        editor.ContentResult = Content(DocumentWithSignature("501"));

        compose.SelectedIdentity = compose.IdentityOptions.Single(option => option.Identity == WorkAlias);
        await EventuallyAsync(() => Drafts.Saves.Count == 1);

        ComposeEditorCommand command = Assert.Single(editor.Commands);
        Assert.Equal("setSignature", command.Name);
        Assert.Contains("\"id\":\"502\"", command.ArgumentsJson, StringComparison.Ordinal);
        DraftSaveRequest save = Drafts.Saves[0];
        Assert.Equal(WorkAlias.Id, save.Identity);
        Assert.True(save.UserModified);
        Assert.Equal([Work], compose.Recipients.SuggestionAccounts);
    }

    [Fact]
    public async Task Switching_to_an_identity_without_a_default_signature_removes_the_previous_default_signature()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        editor.ContentResult = Content(DocumentWithSignature("501"));

        compose.SelectedIdentity = compose.IdentityOptions.Single(option => option.Identity == PersonalAccount);
        await EventuallyAsync(() => Drafts.Saves.Count == 1);

        Assert.Equal([ComposeEditorCommand.RemoveSignature], editor.Commands);
    }

    [Fact]
    public async Task A_signature_the_user_chose_or_no_signature_is_left_alone_when_switching_identity()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        editor.ContentResult = Content(DocumentWithSignature("999"));

        compose.SelectedIdentity = compose.IdentityOptions.Single(option => option.Identity == PersonalAccount);
        await EventuallyAsync(() => Drafts.Saves.Count == 1);

        Assert.Empty(editor.Commands);
    }

    [Fact]
    public async Task A_new_message_switched_to_another_accounts_identity_moves_to_that_account_after_saving()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync(State(1, identity: null));
        Drafts.SaveStatus = request =>
        {
            Drafts.Update(request.Draft, state => state with { Account = Personal, Thread = new ThreadId(99) });
            return DraftSaveStatus.Saved;
        };

        compose.SelectedIdentity = compose.IdentityOptions.Single(option => option.Identity == PersonalAccount);
        await EventuallyAsync(() => compose.Account == Personal);

        Assert.Equal(PersonalAccount.Id, Assert.Single(Drafts.Saves).Identity);
        Assert.Equal(new ThreadId(99), compose.Thread);
        Assert.False(compose.IsIdentityRequired);
    }

    [Fact]
    public async Task Added_files_appear_as_adding_and_rejected_files_are_explained()
    {
        using UiCultureScope culture = new("zh-TW");
        (ComposeViewModel compose, _) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        Drafts.AddStatus = path => path.EndsWith("big.iso", StringComparison.Ordinal) ? AttachmentAddStatus.TooLarge : AttachmentAddStatus.Added;

        await compose.AddFilesAsync([@"C:\files\report.pdf", @"C:\files\big.iso"]);

        ComposeAttachmentItem item = Assert.Single(compose.Attachments);
        Assert.Equal("report.pdf", item.FileName);
        Assert.True(item.IsAdding);
        Assert.Equal("加入中", item.StatusText);
        Assert.Contains("big.iso", _harness.Toasts.CurrentToast!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_attachment_shows_its_reason_and_can_be_retried_or_removed()
    {
        using UiCultureScope culture = new("zh-TW");
        (ComposeViewModel compose, _) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        await compose.AddFilesAsync([@"C:\files\report.pdf"]);
        long id = compose.Attachments[0].Id;

        Drafts.SetAttachmentState(new DraftId(1), id, DraftAttachmentState.Failed, DraftAttachmentFailure.ReadFailed);
        Drafts.RaiseChanged(new DraftId(1), DraftChangeKinds.Attachments);
        await EventuallyAsync(() => compose.Attachments[0].IsFailed);
        ComposeAttachmentItem failed = compose.Attachments[0];
        Assert.Equal("無法讀取檔案", failed.StatusText);
        Assert.True(failed.CanRetry);

        await failed.RetryCommand.ExecuteAsync(null);
        Assert.Equal([(new DraftId(1), id)], Drafts.Retried);
        Assert.True(compose.Attachments[0].IsAdding);

        await compose.Attachments[0].RemoveCommand.ExecuteAsync(null);
        Assert.Empty(compose.Attachments);
        Assert.Equal([(new DraftId(1), id)], Drafts.Removed);
    }

    [Fact]
    public async Task A_pasted_image_becomes_an_inline_image_inserted_at_the_cursor_and_stays_out_of_the_attachment_list()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));

        editor.RaiseImagePasted(new ComposePastedImage("screenshot.png", "image/png", new byte[] { 0x89, 0x50, 0x4E, 0x47 }));
        await EventuallyAsync(() => editor.Commands.Count == 1);

        Assert.Equal("insertImage", editor.Commands[0].Name);
        Assert.Contains("\"cid\":\"image101@example.com\"", editor.Commands[0].ArgumentsJson, StringComparison.Ordinal);
        Assert.Empty(compose.Attachments);
        Assert.Contains(editor.ImageSources, sources => sources.ContainsKey("image101@example.com"));
    }

    [Fact]
    public async Task Files_dropped_on_the_editor_are_added_as_attachments()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));

        editor.RaiseFilesDropped(@"C:\files\a.txt", @"C:\files\b.txt");
        await EventuallyAsync(() => compose.Attachments.Count == 2);

        Assert.Equal(["a.txt", "b.txt"], compose.Attachments.Select(item => item.FileName));
    }

    [Fact]
    public async Task Closing_waits_for_the_running_save_and_then_clears_the_open_flag()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        int closed = 0;
        compose.Closed += (_, _) => closed++;
        Drafts.SaveGate = new TaskCompletionSource();
        editor.RaiseChanged();
        _harness.Time.Advance(Quiet);

        Task<bool> closing = compose.CloseAsync();
        Assert.False(closing.IsCompleted);
        Assert.Empty(Drafts.ClosedDrafts);

        Drafts.SaveGate.SetResult();
        Assert.True(await closing);
        Assert.Equal([new DraftId(1)], Drafts.ClosedDrafts);
        Assert.Equal(1, closed);
        Assert.Equal(1, editor.EndedDrafts);
    }

    [Fact]
    public async Task A_failed_save_keeps_the_view_open_and_explains_why()
    {
        (ComposeViewModel compose, FakeComposeEditor editor) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        Drafts.SaveStatus = _ => throw new IOException("The disk is full.");
        editor.RaiseChanged();

        Assert.False(await compose.CloseAsync());

        Assert.Empty(Drafts.ClosedDrafts);
        Assert.False(compose.IsClosed);
        Assert.True(compose.HasNotice);
        Assert.Single(_harness.Failures);
    }

    [Fact]
    public async Task Text_still_being_typed_in_a_recipient_field_is_saved_when_closing()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        compose.Recipients.To.InputText = "alice@example.com";

        Assert.True(await compose.CloseAsync());

        Assert.Equal("alice@example.com", Assert.Single(Assert.Single(Drafts.Saves).Addresses.To).Address);
    }

    [Fact]
    public async Task A_draft_discarded_elsewhere_ends_the_view()
    {
        (ComposeViewModel compose, _) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));
        int closed = 0;
        compose.Closed += (_, _) => closed++;

        Drafts.Update(new DraftId(1), state => state with { State = DraftState.Discarded });
        Drafts.RaiseChanged(new DraftId(1), DraftChangeKinds.State);
        await EventuallyAsync(() => compose.IsClosed);

        Assert.Equal(1, closed);
    }

    [Fact]
    public async Task The_save_status_shows_the_local_time_and_the_server_state()
    {
        using UiCultureScope culture = new("en-US");
        (ComposeViewModel compose, _) = await _harness.OpenAsync(State(1, identity: WorkAccount.Id));

        Assert.StartsWith("Saved ", compose.LocalStatusText, StringComparison.Ordinal);
        Assert.Equal("Waiting to sync to the server", compose.ServerStatusText);

        Drafts.Update(new DraftId(1), state => state with { Server = new DraftServerStatus(DraftServerState.LocalOnly) });
        Drafts.RaiseChanged(new DraftId(1), DraftChangeKinds.Server);
        await EventuallyAsync(() => compose.ServerStatusText != "Waiting to sync to the server");

        Assert.Equal("Drafts for this account are saved only on this computer", compose.ServerStatusText);
    }

    private static ComposeEditorContentResult Content(string document) =>
        new(ComposeEditorStatus.Applied, new ComposeEditorContent(1, document, "<div></div>", string.Empty, string.Empty, 0));
}
