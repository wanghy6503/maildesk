using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Contacts;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Contacts;

/// <summary>
/// 聯絡人的 ViewModel：模式的進入與離開、清單與搜尋、詳情、新增與編輯（未儲存的詢問與表單上的原因）、刪除的確認、
/// 隱藏與取消隱藏，以及匯入與匯出的結果說明。
/// </summary>
public sealed class ContactsViewModelTests : IDisposable
{
    private readonly ContactsHarness _harness = new();

    private ContactsViewModel Contacts => _harness.Contacts;

    private FakeContactBook Book => _harness.Book;

    [Fact]
    public async Task The_list_is_read_only_when_contacts_are_opened_and_again_on_every_return()
    {
        Book.Add("Amy Chen", "amy@example.com");
        Book.Harvested.Add(("bob@example.com", ""));
        await Contacts.ActivateAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, Book.Lists);
        Assert.False(Contacts.IsCurrent);

        Contacts.Open();
        await Contacts.CurrentLoad;

        Assert.True(_harness.Workspace.IsContactsShown);
        Assert.True(Contacts.IsCurrent);
        Assert.Equal(["Amy Chen", "bob@example.com"], Contacts.Rows.Select(row => row.Title));
        Assert.Equal(("amy@example.com", (string?)null), (Contacts.Rows[0].Subtitle, Contacts.Rows[0].Badge));
        Assert.Equal(("", "往來擷取"), (Contacts.Rows[1].Subtitle, Contacts.Rows[1].Badge));

        _harness.Workspace.NavigateTo(new MailboxView(MailboxViewKind.Starred));
        Assert.False(Contacts.IsCurrent);
        Book.Harvested.Add(("carol@example.com", "Carol"));
        Contacts.Open();
        await Contacts.CurrentLoad;

        Assert.Equal(2, Book.Lists);
        Assert.Equal(["Amy Chen", "bob@example.com", "Carol"], Contacts.Rows.Select(row => row.Title));
    }

    [Fact]
    public async Task Searching_and_showing_hidden_addresses_read_the_list_again_and_explain_an_empty_one()
    {
        await _harness.OpenAsync();
        Assert.Equal("還沒有聯絡人。往來過的位址會自動出現在這裡，也可以新增或匯入聯絡人。", Contacts.EmptyText);

        Book.Add("王小明", "ming@example.com");
        Book.Harvested.Add(("amy@example.org", "Amy"));
        Book.Hidden.Add("amy@example.org");
        Contacts.SearchText = "amy";
        await Contacts.CurrentLoad;
        Assert.Empty(Contacts.Rows);
        Assert.Equal("沒有符合的聯絡人。", Contacts.EmptyText);

        Contacts.ShowHidden = true;
        await Contacts.CurrentLoad;
        ContactRowViewModel amy = Assert.Single(Contacts.Rows);
        Assert.Equal(("Amy", "amy@example.org", "已隱藏"), (amy.Title, amy.Subtitle, amy.Badge));
        Assert.Null(Contacts.EmptyText);

        Contacts.SearchText = "小明";
        await Contacts.CurrentLoad;
        Assert.Equal(["王小明"], Contacts.Rows.Select(row => row.Title));
    }

    [Fact]
    public async Task Selecting_a_contact_shows_its_fields_interactions_and_recent_threads_that_can_be_opened()
    {
        Contact amy = Book.Add("Amy Chen", "amy@example.com", "amy@example.org");
        ContactKey key = ContactKey.Manual(amy.Id);
        Book.Interactions[key] =
        [
            new ContactInteraction(new AccountId(1), "工作", "amy@example.com", 3, 5, FixedTimeProvider.Thursday.AddDays(-1)),
            new ContactInteraction(new AccountId(2), "個人", "amy@example.org", 0, 1, FixedTimeProvider.Thursday.AddDays(-2)),
        ];
        Book.Threads[key] = [Thread(7, "季度報告", FixedTimeProvider.Thursday), Thread(8, "", FixedTimeProvider.Thursday.AddDays(-3))];
        await _harness.OpenAsync();

        ContactDetailViewModel detail = await _harness.SelectAsync("Amy Chen");

        Assert.True(detail.IsManual);
        Assert.Equal("手動建立的聯絡人", detail.SourceText);
        Assert.Equal(["amy@example.com", "amy@example.org"], detail.Addresses);
        Assert.Equal(
            ["工作（amy@example.com）：寄出 3 封、收到 5 封，最後往來 2026/12/23", "個人（amy@example.org）：寄出 0 封、收到 1 封，最後往來 2026/12/22"],
            detail.Interactions);
        Assert.Equal(["季度報告", "（沒有主旨）"], detail.Threads.Select(thread => thread.Subject));
        Assert.Equal("2026/12/24", detail.Threads[0].Time);
        Assert.True(Contacts.EditCommand.CanExecute(null));
        Assert.False(Contacts.HideCommand.CanExecute(null));

        detail.Threads[1].OpenCommand.Execute(null);
        Assert.Equal([new ThreadId(8)], _harness.Opened);
    }

    [Fact]
    public async Task A_harvested_address_is_read_only_and_can_be_hidden_with_undo_and_unhidden()
    {
        Book.Harvested.Add(("bob@example.com", "Bob"));
        await _harness.OpenAsync();
        ContactDetailViewModel detail = await _harness.SelectAsync("Bob");
        Assert.Equal("從往來的郵件擷取，唯讀", detail.SourceText);
        Assert.False(Contacts.EditCommand.CanExecute(null));
        Assert.False(Contacts.DeleteCommand.CanExecute(null));

        await Contacts.HideAsync();

        Assert.Equal(["Hide bob@example.com"], Book.Calls);
        Assert.Equal("已隱藏 bob@example.com。", _harness.Toast);
        Assert.Empty(Contacts.Rows);
        Assert.Null(Contacts.Detail);
        Assert.Equal("復原", _harness.Toasts.CurrentToast!.Action!.Label);
        await _harness.Toasts.InvokeActionAsync();
        await Contacts.CurrentLoad;
        Assert.Equal(["Hide bob@example.com", "Unhide bob@example.com"], Book.Calls);
        Assert.Equal(["Bob"], Contacts.Rows.Select(row => row.Title));

        Book.Hidden.Add("bob@example.com");
        Contacts.ShowHidden = true;
        await Contacts.CurrentLoad;
        detail = await _harness.SelectAsync("Bob");
        Assert.Equal("這個位址已隱藏，不會出現在聯絡人清單與收件者的建議中。", detail.HiddenNotice);
        Assert.True(Contacts.UnhideCommand.CanExecute(null));
        await Contacts.UnhideAsync();
        Assert.Equal("已取消隱藏 bob@example.com。", _harness.Toast);
    }

    [Fact]
    public async Task A_new_contact_is_checked_on_the_form_before_saving_and_selected_after_saving()
    {
        await _harness.OpenAsync();

        await Contacts.NewAsync();
        ContactEditorViewModel editor = Contacts.Editor!;
        Assert.True(editor.IsNew);
        Assert.Equal("新增聯絡人", editor.Heading);
        editor.DisplayName = "Amy";
        editor.EmailAddresses = "not an address\r\namy@example.com, AMY@example.com";
        Assert.False(await Contacts.SaveAsync());
        Assert.Empty(Book.Calls);
        Assert.Equal(["「not an address」不是有效的電子郵件位址。", "「AMY@example.com」重複了。"], editor.Problems);

        editor.EmailAddresses = "amy@example.com\nAmy.Chen@example.org";
        editor.PhoneNumbers = "0912 345 678\r\n\r\n02-2345-6789";
        Assert.True(await Contacts.SaveAsync());
        await Contacts.CurrentLoad;
        await Contacts.CurrentDetailLoad;

        Assert.Equal(["Create Amy"], Book.Calls);
        Assert.Null(Contacts.Editor);
        Assert.Equal("已儲存「Amy」。", _harness.Toast);
        Assert.Equal("Amy", Contacts.SelectedRow?.Title);
        Assert.Equal(["amy@example.com", "Amy.Chen@example.org"], Contacts.Detail?.Addresses);
    }

    [Fact]
    public async Task An_address_that_belongs_to_another_contact_is_explained_on_the_form()
    {
        Book.Add("Bob", "bob@example.com");
        await _harness.OpenAsync();
        await Contacts.NewAsync();
        Contacts.Editor!.EmailAddresses = "BOB@example.com";

        Assert.False(await Contacts.SaveAsync());

        Assert.Equal("「BOB@example.com」已屬於另一位聯絡人。", Contacts.Editor!.ProblemText);
    }

    [Fact]
    public async Task Choosing_another_contact_with_unsaved_changes_asks_and_cancelling_keeps_the_form()
    {
        Book.Add("Amy", "amy@example.com");
        Book.Add("Bob", "bob@example.com");
        await _harness.OpenAsync();
        await _harness.SelectAsync("Amy");
        await Contacts.EditAsync();
        ContactEditorViewModel editor = Contacts.Editor!;
        Assert.Equal("編輯聯絡人", editor.Heading);
        Assert.False(editor.IsDirty);
        editor.DisplayName = "Amy Chen";
        Assert.True(editor.IsDirty);

        Task<bool> change = Contacts.ChangeSelectionAsync(_harness.Row("Bob"));
        ConfirmationDialog dialog = _harness.Dialogs.Shown.Single().Dialog;
        Assert.Equal(("要儲存聯絡人的變更嗎？", "儲存", "不要儲存"), (dialog.Title, dialog.PrimaryText, dialog.SecondaryText));
        _harness.Answer(ConfirmationChoice.Cancel);

        Assert.False(await change);
        Assert.Same(editor, Contacts.Editor);
        Assert.Equal("Amy", Contacts.SelectedRow?.Title);
        Assert.Empty(Book.Calls);
    }

    [Fact]
    public async Task Not_saving_discards_the_changes_and_moves_to_the_other_contact()
    {
        Book.Add("Amy", "amy@example.com");
        Book.Add("Bob", "bob@example.com");
        await _harness.OpenAsync();
        await _harness.SelectAsync("Amy");
        await Contacts.EditAsync();
        Contacts.Editor!.Note = "changed";

        Task<bool> change = Contacts.ChangeSelectionAsync(_harness.Row("Bob"));
        _harness.Answer(ConfirmationChoice.Secondary);

        Assert.True(await change);
        Assert.Null(Contacts.Editor);
        Assert.Equal("Bob", Contacts.SelectedRow?.Title);
        Assert.Empty(Book.Calls);
    }

    [Fact]
    public async Task Saving_from_the_question_saves_and_still_moves_to_the_other_contact()
    {
        Contact amy = Book.Add("Amy", "amy@example.com");
        Book.Add("Bob", "bob@example.com");
        await _harness.OpenAsync();
        await _harness.SelectAsync("Amy");
        await Contacts.EditAsync();
        Contacts.Editor!.DisplayName = "Amy Chen";

        Task<bool> change = Contacts.ChangeSelectionAsync(_harness.Row("Bob"));
        _harness.Answer(ConfirmationChoice.Primary);

        Assert.True(await change);
        await Contacts.CurrentLoad;
        Assert.Equal([$"Update {amy.Id.Value} Amy Chen"], Book.Calls);
        Assert.Null(Contacts.Editor);
        Assert.Equal("Bob", Contacts.SelectedRow?.Title);
        Assert.Equal(["Amy Chen", "Bob"], Contacts.Rows.Select(row => row.Title));
    }

    [Fact]
    public async Task Starting_a_new_contact_or_an_import_with_unsaved_changes_asks_first()
    {
        await _harness.OpenAsync();
        await Contacts.NewAsync();
        Contacts.Editor!.DisplayName = "Draft";

        Task import = Contacts.ImportAsync();
        _harness.Answer(ConfirmationChoice.Cancel);
        await import;
        Assert.Equal(0, _harness.Files.ImportDialogs);
        Assert.NotNull(Contacts.Editor);

        Task newer = Contacts.NewAsync();
        _harness.Answer(ConfirmationChoice.Secondary);
        await newer;
        Assert.Equal(string.Empty, Contacts.Editor!.DisplayName);
        Assert.Equal(2, _harness.Dialogs.Shown.Count);
    }

    [Fact]
    public async Task Cancelling_the_form_confirms_only_when_there_are_changes()
    {
        Book.Add("Amy", "amy@example.com");
        await _harness.OpenAsync();
        await _harness.SelectAsync("Amy");
        await Contacts.EditAsync();

        await Contacts.CancelEditAsync();
        Assert.Null(Contacts.Editor);
        Assert.Empty(_harness.Dialogs.Shown);

        await Contacts.EditAsync();
        Contacts.Editor!.Company = "Contoso";
        Task cancel = Contacts.CancelEditAsync();
        ConfirmationDialog dialog = _harness.Dialogs.Shown.Single().Dialog;
        Assert.Equal(("要捨棄變更嗎？", "捨棄變更", ConfirmationChoice.Cancel), (dialog.Title, dialog.PrimaryText, dialog.DefaultChoice));
        _harness.Answer(ConfirmationChoice.Cancel);
        await cancel;
        Assert.NotNull(Contacts.Editor);

        cancel = Contacts.CancelEditAsync();
        _harness.Answer(ConfirmationChoice.Primary);
        await cancel;
        Assert.Null(Contacts.Editor);
        Assert.Equal("Amy", Contacts.Detail?.Title);
    }

    [Fact]
    public async Task Deleting_a_contact_needs_confirmation_and_reports_the_result()
    {
        Contact amy = Book.Add("Amy", "amy@example.com");
        await _harness.OpenAsync();
        await _harness.SelectAsync("Amy");

        Task delete = Contacts.DeleteAsync();
        ConfirmationDialog dialog = _harness.Dialogs.Shown.Single().Dialog;
        Assert.Equal(("要刪除聯絡人嗎？", "刪除聯絡人", ConfirmationChoice.Cancel), (dialog.Title, dialog.PrimaryText, dialog.DefaultChoice));
        Assert.StartsWith("「Amy」會從這台電腦的聯絡人中刪除，無法復原。", dialog.Message, StringComparison.Ordinal);
        _harness.Answer(ConfirmationChoice.Cancel);
        await delete;
        Assert.Empty(Book.Calls);

        delete = Contacts.DeleteAsync();
        _harness.Answer(ConfirmationChoice.Primary);
        await delete;
        await Contacts.CurrentLoad;

        Assert.Equal([$"Delete {amy.Id.Value}"], Book.Calls);
        Assert.Equal("已刪除「Amy」。", _harness.Toast);
        Assert.Empty(Contacts.Rows);
        Assert.Null(Contacts.Detail);
    }

    [Fact]
    public async Task Importing_reports_what_was_read_added_updated_and_skipped()
    {
        await _harness.OpenAsync();
        Book.ImportResult = new ContactImportResult(Cards: 5, Created: 2, Updated: 1, Unchanged: 1, Skipped: 1);

        await Contacts.ImportAsync();

        Assert.Equal(["Import"], Book.Calls);
        Assert.Equal(_harness.Files.Content, Book.Imported);
        Assert.Equal("已讀取 5 張卡片：新增 2 位、更新 1 位、1 位已存在而沒有變更。 略過 1 張沒有電子郵件位址的卡片。", _harness.Toast);

        Book.ImportResult = new ContactImportResult(0, 0, 0, 0, 0);
        await Contacts.ImportAsync();
        Assert.Equal("檔案中沒有 vCard 聯絡人。", _harness.Toast);
    }

    [Fact]
    public async Task An_import_that_is_cancelled_or_cannot_read_the_file_does_not_import()
    {
        await _harness.OpenAsync();
        _harness.Files.ImportPath = null;
        await Contacts.ImportAsync();

        _harness.Files.ImportPath = @"C:\Users\Test\locked.vcf";
        _harness.Files.ReadFailure = new IOException("locked");
        await Contacts.ImportAsync();

        Assert.Empty(Book.Calls);
        Assert.Equal("無法讀取「locked.vcf」。", _harness.Toast);
        Assert.Empty(_harness.Failures);
    }

    [Fact]
    public async Task Exporting_everything_or_the_selection_writes_the_file_and_reports_the_count()
    {
        Book.Add("Amy", "amy@example.com");
        Book.Add("Bob", "bob@example.com");
        Book.Harvested.Add(("carol@example.com", "Carol"));
        await _harness.OpenAsync();
        Assert.False(Contacts.ExportSelectedCommand.CanExecute(null));

        await Contacts.ExportAsync(selectedOnly: false);
        Assert.Null(Book.ExportedKeys);
        Assert.Equal(["聯絡人.vcf"], _harness.Files.SuggestedNames);
        Assert.Equal([(byte)3], _harness.Files.Written[_harness.Files.ExportPath!]);
        Assert.Equal("已匯出 3 位聯絡人到「聯絡人.vcf」。", _harness.Toast);

        Contacts.SetSelection([_harness.Row("Amy"), _harness.Row("Carol")]);
        Assert.True(Contacts.IsMultipleSelection);
        Assert.Equal("已選取 2 位聯絡人。", Contacts.MultipleSelectionText);
        Assert.True(Contacts.ExportSelectedCommand.CanExecute(null));
        await Contacts.ExportAsync(selectedOnly: true);
        Assert.Equal([_harness.Row("Amy").Key, _harness.Row("Carol").Key], Book.ExportedKeys);
        Assert.Equal("已匯出 2 位聯絡人到「聯絡人.vcf」。", _harness.Toast);
    }

    [Fact]
    public async Task Nothing_to_export_or_a_failed_write_is_explained()
    {
        await _harness.OpenAsync();
        await Contacts.ExportAsync(selectedOnly: false);
        Assert.Equal("沒有可以匯出的聯絡人。", _harness.Toast);
        Assert.Empty(_harness.Files.SuggestedNames);

        Book.Add("Amy", "amy@example.com");
        _harness.Files.WriteFailure = new UnauthorizedAccessException();
        await Contacts.ExportAsync(selectedOnly: false);
        Assert.Equal("無法寫入「聯絡人.vcf」。", _harness.Toast);
        Assert.Empty(_harness.Files.Written);
    }

    [Fact]
    public async Task Leaving_contacts_while_editing_keeps_the_unsaved_form_for_the_return()
    {
        await _harness.OpenAsync();
        await Contacts.NewAsync();
        Contacts.Editor!.DisplayName = "Half done";
        ContactEditorViewModel editor = Contacts.Editor;

        _harness.Workspace.NavigateTo(new MailboxView(MailboxViewKind.Sent));
        Assert.False(_harness.Workspace.IsContactsShown);
        Assert.Empty(_harness.Dialogs.Shown);

        Contacts.Open();
        await Contacts.CurrentLoad;
        Assert.Same(editor, Contacts.Editor);
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public async Task Searching_mail_with_a_contact_leaves_contacts_for_a_search_of_all_mail()
    {
        Book.Add("Amy", "amy@example.com", "amy@example.org");
        await _harness.OpenAsync();
        await _harness.SelectAsync("Amy");

        Contacts.ShowAllMailCommand.Execute(null);

        Assert.False(_harness.Workspace.IsContactsShown);
        Assert.Equal(MailboxViewKind.AllMail, _harness.Workspace.CurrentView.Kind);
        Assert.Null(_harness.Workspace.CurrentView.Account);
        Assert.Equal(
            "from:\"amy@example.com\" OR to:\"amy@example.com\" OR from:\"amy@example.org\" OR to:\"amy@example.org\"",
            _harness.Workspace.CurrentView.SearchText);
    }

    [Fact]
    public async Task A_change_to_the_contacts_reads_the_list_again_while_contacts_are_shown()
    {
        await _harness.OpenAsync();
        int lists = Book.Lists;

        await Book.CreateAsync(new ContactFields { DisplayName = "Amy", EmailAddresses = ["amy@example.com"] }, TestContext.Current.CancellationToken);
        await Contacts.CurrentLoad;
        Assert.Equal(["Amy"], Contacts.Rows.Select(row => row.Title));

        _harness.Workspace.NavigateTo(new MailboxView(MailboxViewKind.Starred));
        await Book.CreateAsync(new ContactFields { DisplayName = "Bob", EmailAddresses = ["bob@example.com"] }, TestContext.Current.CancellationToken);
        Assert.Equal(lists + 1, Book.Lists);
    }

    [Fact]
    public async Task The_go_to_contacts_command_opens_contacts_or_explains_why_there_are_none()
    {
        var registry = new CommandRegistry(WorkspaceCommands.Create());
        var dispatcher = new CommandDispatcher(registry, new FakeCommandContext());
        ContactsCommands.Bind(registry, Contacts, reason => throw new InvalidOperationException(reason));
        await Contacts.ActivateAsync(TestContext.Current.CancellationToken);

        Assert.True(dispatcher.Execute(CommandIds.GoToContacts).IsAvailable);
        Assert.True(_harness.Workspace.IsContactsShown);

        var reasons = new List<string>();
        ContactsCommands.Bind(registry, null, reasons.Add);
        dispatcher.Execute(CommandIds.GoToContacts);
        Assert.Equal(["以範例資料啟動時沒有聯絡人。"], reasons);
    }

    public void Dispose() => _harness.Dispose();

    private static ThreadSummary Thread(long id, string subject, DateTimeOffset at) =>
        new(new ThreadId(id), new AccountId(1), [], [], subject, null, at, 1, false, false, false, false, false, false);
}
