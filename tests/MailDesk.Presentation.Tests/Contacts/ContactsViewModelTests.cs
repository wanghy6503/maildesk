using MailDesk.Core.Accounts;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Contacts;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Contacts;

/// <summary>
/// 聯絡人的 ViewModel：三欄（通訊錄與群組、清單、詳情）、模式的進入與離開、清單與搜尋、詳情、新增與編輯（未儲存的詢問與表單上的原因）、
/// 刪除的確認、往來擷取的隱藏，以及匯入與匯出的結果說明。
/// </summary>
public sealed class ContactsViewModelTests : IDisposable
{
    private static readonly AccountId Work = new(1);

    private readonly ContactsHarness _harness = new();

    private ContactsViewModel Contacts => _harness.Contacts;

    private FakeAddressBooks Books => _harness.AddressBooks;

    private FakeContactBook Book => _harness.Book;

    [Fact]
    public async Task The_sources_list_every_address_book_with_its_groups_account_and_sync_state()
    {
        _harness.Accounts.Profiles.Add(new AccountProfile(Work, "工作", "me@example.com", 1, false, true, false));
        AddressBook team = Books.AddBook(2, "Team", Work);
        Books.AddBook(3, "Shared", Work, readOnly: AddressBookReadOnlyReason.ServerReadOnly);
        ContactGroup friends = Books.AddGroup(AddressBookId.ThisComputer, "朋友");
        Books.Join(friends, Books.Add("Amy", "amy@example.com"));
        _harness.Sync.States[Work] = new ContactSyncStatus(Work, ContactSyncState.Failed) { Failure = ContactSyncFailure.CredentialRejected, NeedsAttention = true };

        await _harness.OpenAsync();

        Assert.Equal(
            ["所有聯絡人", "往來擷取", "這台電腦", "朋友", "Team", "Shared"],
            Contacts.Sources.Select(source => source.Title));
        Assert.Equal(
            [null, null, "只存在這台電腦", "1 位成員", "工作 · 無法同步：伺服器拒絕了帳密", "工作 · 無法同步：伺服器拒絕了帳密 · 唯讀"],
            Contacts.Sources.Select(source => source.Caption));
        Assert.True(Contacts.Sources[3].IsGroup);
        Assert.Equal(["ViewOpened"], _harness.Sync.Calls);
        Assert.Equal("所有聯絡人", Contacts.SelectedSource?.Title);

        // 狀態改變時只更新說明
        _harness.Sync.Publish(new ContactSyncStatus(Work, ContactSyncState.Synced) { LastCompletedAt = FixedTimeProvider.Thursday });
        Assert.Equal("工作 · 上次同步 2026/12/24 下午3:30", Contacts.Sources.Single(source => source.Book == team).Caption);
    }

    [Fact]
    public async Task All_contacts_lists_every_address_book_and_names_the_book_of_each_contact()
    {
        AddressBook team = Books.AddBook(2, "Team", Work);
        Books.Add("Amy", "amy@example.com");
        ContactEntry bob = Books.AddTo(team.Id, "Bob", "bob@example.com", "bob@example.org");
        Books.Contacts[Books.Contacts.IndexOf(bob)] = bob with { HasPendingChanges = true };
        Book.Harvested.Add(("carol@example.com", "Carol"));

        await _harness.OpenAsync();

        Assert.Equal(["Amy", "Bob"], Contacts.Rows.Select(row => row.Title));
        Assert.Equal(("amy@example.com", "這台電腦"), (Contacts.Rows[0].Subtitle, Contacts.Rows[0].Badge));
        Assert.Equal(("bob@example.com +1", "Team · 尚未同步"), (Contacts.Rows[1].Subtitle, Contacts.Rows[1].Badge));

        await _harness.ShowSourceAsync("Team");
        Assert.Equal(["Bob"], Contacts.Rows.Select(row => row.Title));
        Assert.Equal("尚未同步", Contacts.Rows[0].Badge);
        Assert.Equal("這本通訊錄與伺服器同步：你的修改會寫回伺服器。", Contacts.SourceNotice);

        await _harness.ShowSourceAsync("往來擷取");
        ContactRowViewModel carol = Assert.Single(Contacts.Rows);
        Assert.Equal(("Carol", "往來擷取"), (carol.Title, carol.Badge));
        Assert.True(Contacts.IsHarvestedSource);
    }

    [Fact]
    public async Task Searching_reads_the_list_again_and_explains_an_empty_one()
    {
        await _harness.OpenAsync();
        Assert.Equal("這裡還沒有聯絡人。可以新增或匯入聯絡人。", Contacts.EmptyText);

        Books.Add("王小明", "ming@example.com");
        ContactEntry amy = Books.Add("Amy", "amy@example.org");
        Books.Contacts[Books.Contacts.IndexOf(amy)] = amy with { Card = amy.Card with { Phones = [new ContactPhone("0912-345-678")], Organization = "Contoso" } };
        Contacts.SearchText = "contoso";
        await _harness.SettleAsync();
        Assert.Equal(["Amy"], Contacts.Rows.Select(row => row.Title));

        Contacts.SearchText = "nobody";
        await _harness.SettleAsync();
        Assert.Equal("沒有符合的聯絡人。", Contacts.EmptyText);

        Contacts.SearchText = "小明";
        await _harness.SettleAsync();
        Assert.Equal(["王小明"], Contacts.Rows.Select(row => row.Title));
    }

    [Fact]
    public async Task Selecting_a_contact_shows_its_fields_source_groups_and_recent_threads()
    {
        _harness.Accounts.Profiles.Add(new AccountProfile(Work, "工作", "me@example.com", 1, false, true, false));
        AddressBook team = Books.AddBook(2, "Team", Work);
        ContactEntry amy = Books.AddTo(team.Id, string.Empty);
        Books.Contacts[0] = amy with
        {
            Card = new ContactCard
            {
                Name = new ContactName { Given = "小明", Family = "王" },
                Emails = [new ContactEmail("ming@example.com", ContactEmailKind.Work)],
                Phones = [new ContactPhone("0912-345-678", ContactPhoneKind.Mobile)],
                Birthday = new ContactBirthday(null, 2, 29),
            },
            HasPendingChanges = true,
        };
        Books.Join(Books.AddGroup(team.Id, "專案"), Books.Contacts[0]);
        Books.Activity["ming@example.com"] = new ContactActivity(
            [new ContactInteraction(Work, "工作", "ming@example.com", 3, 5, FixedTimeProvider.Thursday.AddDays(-1))],
            [Thread(7, "季度報告", FixedTimeProvider.Thursday)]);
        await _harness.OpenAsync();

        ContactDetailViewModel detail = await _harness.SelectAsync("王小明");

        Assert.Equal("通訊錄：Team（工作）", detail.SourceText);
        Assert.Equal("尚未同步：你的修改還沒有送到伺服器。", detail.PendingNotice);
        Assert.Null(detail.ReadOnlyNotice);
        Assert.Equal(
            [("名", "小明"), ("姓", "王"), ("電子郵件（公司）", "ming@example.com"), ("電話（行動）", "0912-345-678"), ("生日", "2月29日")],
            detail.Fields.Select(field => (field.Label, field.Value)));
        Assert.Equal("專案", detail.GroupsText);
        Assert.Equal(["工作：寄出 3 封、收到 5 封，最後往來 2026/12/23"], detail.Interactions);
        detail.Threads[0].OpenCommand.Execute(null);
        Assert.Equal([new ThreadId(7)], _harness.Opened);
        Assert.True(Contacts.ActionOf(ContactsAction.Edit).IsOffered);
        Assert.True(Contacts.EditCommand.CanExecute(null));
        Assert.True(Contacts.ActionOf(ContactsAction.CopyToThisComputer).Command.CanExecute(null));
        Assert.False(Contacts.ActionOf(ContactsAction.Hide).IsOffered);
    }

    [Fact]
    public async Task A_read_only_address_book_has_no_editing_entries_and_says_why()
    {
        AddressBook shared = Books.AddBook(3, "Shared", Work, readOnly: AddressBookReadOnlyReason.ServerReadOnly);
        Books.AddTo(shared.Id, "Amy", "amy@example.com");
        await _harness.OpenAsync();
        await _harness.ShowSourceAsync("Shared");

        ContactDetailViewModel detail = await _harness.SelectAsync("Amy");

        Assert.Equal("這本通訊錄是唯讀的。", detail.ReadOnlyNotice);
        Assert.Equal("這本通訊錄是唯讀的。", Contacts.SourceNotice);
        foreach (ContactsAction action in (ContactsAction[])[ContactsAction.Edit, ContactsAction.Delete, ContactsAction.AddToGroup, ContactsAction.NewGroup, ContactsAction.MergeDuplicates])
        {
            Assert.False(Contacts.ActionOf(action).IsOffered, action.ToString());
            Assert.Equal("這本通訊錄是唯讀的。", Contacts.UnavailableReason(action));
        }

        // 唯讀的通訊錄仍然可以複製到「這台電腦」
        await _harness.RunAsync(ContactsAction.CopyToThisComputer);
        Assert.Equal([$"Copy {detail.Entry!.Id.Value}"], Books.Calls);
        Assert.Equal("已把「Amy」複製到「這台電腦」。", _harness.Toast);
    }

    [Fact]
    public async Task Unreadable_and_vcard_2_1_contacts_can_only_be_deleted()
    {
        AddressBook team = Books.AddBook(2, "Team", Work);
        ContactEntry old = Books.AddTo(team.Id, "Old", "old@example.com");
        Books.Contacts[0] = old with { ReadOnly = ContactReadOnlyReason.UnsupportedVersion };
        await _harness.OpenAsync();

        ContactDetailViewModel detail = await _harness.SelectAsync("Old");

        Assert.Equal("這位聯絡人以舊的 vCard 2.1 格式保存，可以讀取但不能修改；可以刪除。", detail.ReadOnlyNotice);
        Assert.False(Contacts.ActionOf(ContactsAction.Edit).IsOffered);
        Assert.True(Contacts.DeleteCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_form_offers_only_the_supported_fields_and_stops_at_the_limits()
    {
        var capabilities = new AddressBookCapabilities
        {
            Groups = ContactGroupForm.None,
            Unsupported = ContactCardFields.Nickname | ContactCardFields.Urls,
            Limits = [new ContactFieldLimit(ContactCardFields.Emails, 2), new ContactFieldLimit(ContactCardFields.Phones, 1) { Kind = nameof(ContactPhoneKind.Mobile) }],
        };
        AddressBook outlook = Books.AddBook(4, "Outlook", Work, capabilities);
        await _harness.OpenAsync();
        await _harness.ShowSourceAsync("Outlook");

        await _harness.RunAsync(ContactsAction.New);
        ContactEditorViewModel editor = Contacts.Editor!;

        Assert.Equal(outlook.Id, editor.AddressBook.Id);
        Assert.Equal(["這台電腦", "Outlook"], editor.AddressBookChoices.Select(choice => choice.Name));
        Assert.False(editor.ShowsNickname);
        Assert.False(editor.ShowsUrls);
        Assert.True(editor.ShowsAddresses);
        Assert.Equal("存入同步的通訊錄：儲存後會寫回伺服器。", editor.DestinationNotice);
        Assert.Single(editor.Emails);
        editor.AddEmailCommand.Execute(null);
        Assert.False(editor.AddEmailCommand.CanExecute(null));

        editor.Emails[0].Value = "amy@example.com";
        editor.AddPhoneCommand.Execute(null);
        editor.AddPhoneCommand.Execute(null);
        editor.Phones[0].Value = "0912-345-678";
        editor.Phones[1].Value = "0987-654-321";
        editor.Phones[0].Kind = editor.Phones[0].Kinds.Single(kind => kind.Kind == nameof(ContactPhoneKind.Mobile));
        editor.Phones[1].Kind = editor.Phones[1].Kinds.Single(kind => kind.Kind == nameof(ContactPhoneKind.Mobile));
        Assert.False(await Contacts.SaveAsync());
        Assert.Equal(["這本通訊錄的行動電話最多 1 個。"], editor.Problems);
        Assert.Empty(Books.Calls);

        editor.Phones[1].RemoveCommand.Execute(null);
        Assert.True(await Contacts.SaveAsync());
        await _harness.SettleAsync();
        Assert.Equal(["Create 4 "], Books.Calls);
        ContactEntry saved = Books.Contacts.Single();
        Assert.Equal(["amy@example.com"], saved.Card.Emails.Select(email => email.Address));
        Assert.Equal(ContactPhoneKind.Mobile, saved.Card.Phones.Single().Kind);
    }

    [Fact]
    public async Task The_form_explains_the_derived_name_and_keeps_fields_it_does_not_show()
    {
        AddressBook team = Books.AddBook(2, "Team", Work);
        ContactEntry entry = Books.AddTo(team.Id, string.Empty, "ming@example.com");
        Books.Contacts[0] = entry with { Card = entry.Card with { HasPhoto = true, Name = new ContactName { Given = "小明", Family = "王" } } };
        await _harness.OpenAsync();
        await _harness.SelectAsync("王小明");

        await _harness.RunAsync(ContactsAction.Edit);
        ContactEditorViewModel editor = Contacts.Editor!;
        Assert.Equal("沒有顯示名稱時顯示為「王小明」。", editor.DerivedNameText);
        editor.Family = string.Empty;
        Assert.Equal("沒有顯示名稱時顯示為「小明」。", editor.DerivedNameText);
        editor.DisplayName = "小明";
        Assert.Null(editor.DerivedNameText);

        // 同步的通訊錄不要求電子郵件位址；表單沒有的相片保留
        editor.Emails[0].RemoveCommand.Execute(null);
        Assert.True(await Contacts.SaveAsync());
        ContactEntry saved = Books.Contacts.Single();
        Assert.True(saved.Card.HasPhoto);
        Assert.Empty(saved.Card.Emails);
        Assert.Equal("小明", saved.Card.DisplayName);
    }

    [Fact]
    public async Task A_contact_on_this_computer_needs_a_valid_address_that_no_one_else_has()
    {
        Books.Add("Bob", "bob@example.com");
        await _harness.OpenAsync();
        await _harness.RunAsync(ContactsAction.New);
        ContactEditorViewModel editor = Contacts.Editor!;
        Assert.Equal("這台電腦", editor.AddressBook.Name);
        Assert.False(editor.CanChooseAddressBook);

        editor.DisplayName = "Amy";
        editor.Emails[0].Value = "not an address";
        Assert.False(await Contacts.SaveAsync());
        Assert.Equal(["「not an address」不是有效的電子郵件位址。"], editor.Problems);

        editor.Emails[0].Value = "BOB@example.com";
        Assert.False(await Contacts.SaveAsync());
        Assert.Equal("「BOB@example.com」已屬於另一位聯絡人。", editor.ProblemText);

        editor.Emails[0].Value = "amy@example.com";
        Assert.True(await Contacts.SaveAsync());
        await _harness.SettleAsync();
        Assert.Null(Contacts.Editor);
        Assert.Equal("已儲存「Amy」。", _harness.Toast);
        Assert.Equal("Amy", Contacts.SelectedRow?.Title);
        Assert.Equal(["amy@example.com"], Contacts.Detail?.Addresses);
    }

    [Fact]
    public async Task Choosing_another_contact_with_unsaved_changes_asks_and_cancelling_keeps_the_form()
    {
        Books.Add("Amy", "amy@example.com");
        Books.Add("Bob", "bob@example.com");
        await _harness.OpenAsync();
        await _harness.SelectAsync("Amy");
        await _harness.RunAsync(ContactsAction.Edit);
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

        // 改選其他通訊錄也先詢問；不要儲存時捨棄並離開
        Task<bool> source = Contacts.ChangeSourceAsync(Contacts.Sources.Single(item => item.Title == "往來擷取"));
        _harness.Answer(ConfirmationChoice.Secondary);
        Assert.True(await source);
        Assert.Null(Contacts.Editor);
        Assert.Empty(Books.Calls);
    }

    [Fact]
    public async Task Saving_from_the_question_saves_and_still_moves_to_the_other_contact()
    {
        ContactEntry amy = Books.Add("Amy", "amy@example.com");
        Books.Add("Bob", "bob@example.com");
        await _harness.OpenAsync();
        await _harness.SelectAsync("Amy");
        await _harness.RunAsync(ContactsAction.Edit);
        Contacts.Editor!.DisplayName = "Amy Chen";

        Task<bool> change = Contacts.ChangeSelectionAsync(_harness.Row("Bob"));
        _harness.Answer(ConfirmationChoice.Primary);

        Assert.True(await change);
        await _harness.SettleAsync();
        Assert.Equal([$"Update {amy.Id.Value} Amy Chen"], Books.Calls);
        Assert.Null(Contacts.Editor);
        Assert.Equal("Bob", Contacts.SelectedRow?.Title);
        Assert.Equal(["Amy Chen", "Bob"], Contacts.Rows.Select(row => row.Title));
    }

    [Fact]
    public async Task Cancelling_the_form_confirms_only_when_there_are_changes()
    {
        Books.Add("Amy", "amy@example.com");
        await _harness.OpenAsync();
        await _harness.SelectAsync("Amy");
        await _harness.RunAsync(ContactsAction.Edit);

        await Contacts.CancelEditAsync();
        Assert.Null(Contacts.Editor);
        Assert.Empty(_harness.Dialogs.Shown);

        await _harness.RunAsync(ContactsAction.Edit);
        Contacts.Editor!.Organization = "Contoso";
        Task cancel = Contacts.CancelEditAsync();
        ConfirmationDialog dialog = _harness.Dialogs.Shown.Single().Dialog;
        Assert.Equal(("要捨棄變更嗎？", "捨棄變更", ConfirmationChoice.Cancel), (dialog.Title, dialog.PrimaryText, dialog.DefaultChoice));
        _harness.Answer(ConfirmationChoice.Primary);
        await cancel;
        Assert.Null(Contacts.Editor);
        Assert.Equal("Amy", Contacts.Detail?.Title);
    }

    [Fact]
    public async Task Leaving_contacts_while_editing_keeps_the_unsaved_form_for_the_return()
    {
        await _harness.OpenAsync();
        await _harness.RunAsync(ContactsAction.New);
        Contacts.Editor!.DisplayName = "Half done";
        ContactEditorViewModel editor = Contacts.Editor;

        _harness.Workspace.NavigateTo(new MailboxView(MailboxViewKind.Sent));
        Assert.Empty(_harness.Dialogs.Shown);
        Assert.Equal("先前往聯絡人。", Contacts.UnavailableReason(ContactsAction.New));

        Contacts.Open();
        await _harness.SettleAsync();
        Assert.Same(editor, Contacts.Editor);
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public async Task Deleting_a_synced_contact_needs_confirmation_that_names_the_server()
    {
        AddressBook team = Books.AddBook(2, "Team", Work);
        ContactEntry amy = Books.AddTo(team.Id, "Amy", "amy@example.com");
        await _harness.OpenAsync();
        await _harness.SelectAsync("Amy");

        Task delete = _harness.Start(ContactsAction.Delete);
        ConfirmationDialog dialog = _harness.Dialogs.Shown.Single().Dialog;
        Assert.Equal(("要刪除聯絡人嗎？", "刪除聯絡人", ConfirmationChoice.Cancel), (dialog.Title, dialog.PrimaryText, dialog.DefaultChoice));
        Assert.Equal("「Amy」會從「Team」刪除，伺服器上的也會刪除。", dialog.Message);
        _harness.Answer(ConfirmationChoice.Cancel);
        await delete;
        Assert.Empty(Books.Calls);

        delete = _harness.Start(ContactsAction.Delete);
        _harness.Answer(ConfirmationChoice.Primary);
        await delete;
        await _harness.SettleAsync();
        Assert.Equal([$"Delete {amy.Id.Value}"], Books.Calls);
        Assert.Equal("已刪除「Amy」。", _harness.Toast);
        Assert.Empty(Contacts.Rows);
        Assert.Null(Contacts.Detail);
    }

    [Fact]
    public async Task Groups_are_created_renamed_filled_emptied_and_deleted_with_confirmation()
    {
        ContactEntry amy = Books.Add("Amy", "amy@example.com");
        ContactEntry bob = Books.Add("Bob", "bob@example.com");
        Books.AddGroup(AddressBookId.ThisComputer, "家人");
        await _harness.OpenAsync();
        await _harness.ShowSourceAsync("這台電腦");

        await _harness.RunAsync(ContactsAction.NewGroup);
        var name = Assert.IsType<ContactGroupNamePanelViewModel>(Contacts.Panel);
        Assert.Equal("在「這台電腦」新增群組", name.Heading);
        name.Name = "家人";
        await name.SaveCommand.ExecuteAsync(null);
        Assert.Equal("這本通訊錄已有同名的群組。", name.Problem);
        name.Name = "朋友";
        await name.SaveCommand.ExecuteAsync(null);
        await _harness.SettleAsync();
        Assert.Null(Contacts.Panel);
        Assert.Equal("朋友", Contacts.SelectedSource?.Title);
        Assert.Equal("已新增群組「朋友」。", _harness.Toast);

        // 加入群組：在通訊錄中選取兩位
        await _harness.ShowSourceAsync("這台電腦");
        Contacts.SetSelection([_harness.Row("Amy"), _harness.Row("Bob")]);
        await _harness.RunAsync(ContactsAction.AddToGroup);
        var choice = Assert.IsType<ContactGroupChoicePanelViewModel>(Contacts.Panel);
        Assert.Equal(["家人", "朋友"], choice.Groups.Select(group => group.Name).Order(StringComparer.Ordinal));
        choice.Selected = choice.Groups.Single(group => group.Name == "朋友");
        await choice.AddCommand.ExecuteAsync(null);
        await _harness.SettleAsync();
        ContactGroup friends = Books.Groups.Single(group => group.Name == "朋友");
        Assert.Contains($"AddToGroup {friends.Id.Value} {amy.Id.Value},{bob.Id.Value}", Books.Calls);
        Assert.Equal("已把 2 位聯絡人加入「朋友」。", _harness.Toast);

        await _harness.ShowSourceAsync("朋友");
        Assert.Equal(["Amy", "Bob"], Contacts.Rows.Select(row => row.Title));
        await _harness.SelectAsync("Bob");
        await _harness.RunAsync(ContactsAction.RemoveFromGroup);
        Assert.Equal(["Amy"], Contacts.Rows.Select(row => row.Title));

        await _harness.RunAsync(ContactsAction.RenameGroup);
        name = Assert.IsType<ContactGroupNamePanelViewModel>(Contacts.Panel);
        Assert.Equal("朋友", name.Name);
        name.Name = "好友";
        await name.SaveCommand.ExecuteAsync(null);
        await _harness.SettleAsync();
        Assert.Equal("好友", Contacts.SelectedSource?.Title);

        Task delete = _harness.Start(ContactsAction.DeleteGroup);
        ConfirmationDialog dialog = _harness.Dialogs.Shown.Single().Dialog;
        Assert.Equal("群組「好友」會刪除；它的成員不會刪除。", dialog.Message);
        _harness.Answer(ConfirmationChoice.Primary);
        await delete;
        await _harness.SettleAsync();
        Assert.Equal("這台電腦", Contacts.SelectedSource?.Title);
        Assert.DoesNotContain(Contacts.Sources, source => source.Title == "好友");
        Assert.Equal(2, Books.Contacts.Count);
    }

    [Fact]
    public async Task Group_commands_follow_the_capabilities_and_the_selection()
    {
        Books.AddBook(4, "Outlook", Work, new AddressBookCapabilities { Groups = ContactGroupForm.None });
        Books.Add("Amy", "amy@example.com");
        await _harness.OpenAsync();

        Assert.Equal("先選取一本通訊錄。", Contacts.UnavailableReason(ContactsAction.NewGroup));
        Assert.Equal("先選取一個群組。", Contacts.UnavailableReason(ContactsAction.RemoveFromGroup));
        Assert.Equal("先選取一位聯絡人。", Contacts.UnavailableReason(ContactsAction.AddToGroup));
        await _harness.SelectAsync("Amy");
        Assert.Equal("這本通訊錄還沒有群組；先新增一個群組。", Contacts.UnavailableReason(ContactsAction.AddToGroup));

        await _harness.ShowSourceAsync("Outlook");
        Assert.False(Contacts.ActionOf(ContactsAction.NewGroup).IsOffered);
        Assert.Equal("這本通訊錄沒有群組。", Contacts.UnavailableReason(ContactsAction.NewGroup));
        Assert.True(Contacts.ActionOf(ContactsAction.MergeDuplicates).Command.CanExecute(null));
        Assert.Equal("「這台電腦」不同步。", (await SyncReasonOfThisComputerAsync()));
    }

    [Fact]
    public async Task Merging_duplicates_lists_the_sets_keeps_the_chosen_contact_after_confirmation()
    {
        ContactEntry first = Books.Add("Amy", "amy@example.com");
        ContactEntry second = Books.Add("Amy Chen", "amy@example.org");
        Books.Duplicates.Add([first.Id, second.Id]);
        await _harness.OpenAsync();
        await _harness.ShowSourceAsync("這台電腦");

        await _harness.RunAsync(ContactsAction.MergeDuplicates);
        var panel = Assert.IsType<ContactMergePanelViewModel>(Contacts.Panel);
        DuplicateSetViewModel set = Assert.Single(panel.Sets);
        Assert.Equal(["Amy", "Amy Chen"], set.Candidates.Select(candidate => candidate.Title));
        set.Keep = set.Candidates[1];

        Task merge = set.MergeCommand.ExecuteAsync(null);
        ConfirmationDialog dialog = _harness.Dialogs.Shown.Single().Dialog;
        Assert.Equal("這 2 位聯絡人會合併為「Amy Chen」，其他人在合併後刪除，無法復原。", dialog.Message);
        _harness.Answer(ConfirmationChoice.Primary);
        await merge;
        await _harness.SettleAsync();

        Assert.Equal(["FindDuplicates 1", $"Merge {second.Id.Value} {first.Id.Value}"], Books.Calls);
        Assert.Empty(panel.Sets);
        Assert.Equal("已把 2 位聯絡人合併為「Amy Chen」。", _harness.Toast);
        Assert.Equal(["Amy Chen"], Contacts.Rows.Select(row => row.Title));
    }

    [Fact]
    public async Task Importing_into_a_chosen_address_book_reports_what_was_read()
    {
        Books.AddBook(2, "Team", Work);
        Books.AddBook(3, "Shared", Work, readOnly: AddressBookReadOnlyReason.ServerReadOnly);
        Books.ImportResult = new ContactImportResult(Cards: 5, Created: 2, Updated: 1, Unchanged: 1, Skipped: 1) { DroppedValues = 2 };
        await _harness.OpenAsync();

        await _harness.RunAsync(ContactsAction.Import);
        var panel = Assert.IsType<ContactImportPanelViewModel>(Contacts.Panel);
        Assert.Equal(["這台電腦", "Team"], panel.Choices.Select(choice => choice.Name));
        Assert.Equal("這台電腦", panel.Selected?.Name);
        Assert.Equal(0, _harness.Files.ImportDialogs);

        panel.Selected = panel.Choices[1];
        await panel.ChooseFileCommand.ExecuteAsync(null);
        await _harness.SettleAsync();

        Assert.Equal(["Import 2"], Books.Calls);
        Assert.Equal(_harness.Files.Content, Books.Imported?.Content);
        Assert.Null(Contacts.Panel);
        Assert.Equal(
            "已讀取 5 張卡片：新增 2 位、更新 1 位、1 位已存在而沒有變更。 略過 1 張沒有電子郵件位址的卡片。 2 個值超過這本通訊錄的上限或不支援，已略過。",
            _harness.Toast);

        // 上次使用的通訊錄成為預設
        await _harness.RunAsync(ContactsAction.Import);
        Assert.Equal("Team", Assert.IsType<ContactImportPanelViewModel>(Contacts.Panel).Selected?.Name);
    }

    [Fact]
    public async Task With_only_this_computer_importing_goes_straight_to_the_file_and_a_failed_read_imports_nothing()
    {
        await _harness.OpenAsync();
        _harness.Files.ImportPath = null;
        await _harness.RunAsync(ContactsAction.Import);
        Assert.Equal(1, _harness.Files.ImportDialogs);

        _harness.Files.ImportPath = @"C:\Users\Test\locked.vcf";
        _harness.Files.ReadFailure = new IOException("locked");
        await _harness.RunAsync(ContactsAction.Import);
        Assert.Empty(Books.Calls);
        Assert.Equal("無法讀取「locked.vcf」。", _harness.Toast);
        Assert.Empty(_harness.Failures);
    }

    [Fact]
    public async Task Starting_a_new_contact_or_an_import_with_unsaved_changes_asks_first()
    {
        await _harness.OpenAsync();
        await _harness.RunAsync(ContactsAction.New);
        Contacts.Editor!.DisplayName = "Draft";

        Task import = _harness.Start(ContactsAction.Import);
        _harness.Answer(ConfirmationChoice.Cancel);
        await import;
        Assert.Equal(0, _harness.Files.ImportDialogs);
        Assert.NotNull(Contacts.Editor);

        Task newer = _harness.Start(ContactsAction.New);
        _harness.Answer(ConfirmationChoice.Secondary);
        await newer;
        Assert.Equal(string.Empty, Contacts.Editor!.DisplayName);
        Assert.Equal(2, _harness.Dialogs.Shown.Count);
    }

    [Fact]
    public async Task Exporting_the_address_book_or_the_selection_writes_the_file_and_reports_the_count()
    {
        ContactEntry amy = Books.Add("Amy", "amy@example.com");
        Books.Add("Bob", "bob@example.com");
        await _harness.OpenAsync();
        Assert.False(Contacts.ExportSelectedCommand.CanExecute(null));
        Assert.Equal("匯出全部…", Contacts.ActionOf(ContactsAction.ExportAll).Label);

        await _harness.RunAsync(ContactsAction.ExportAll);
        Assert.Equal(["Export book all"], Books.Calls);
        Assert.Equal(["聯絡人.vcf"], _harness.Files.SuggestedNames);
        Assert.Equal("已匯出 2 位聯絡人到「聯絡人.vcf」。", _harness.Toast);

        await _harness.ShowSourceAsync("這台電腦");
        Assert.Equal("匯出這本通訊錄…", Contacts.ActionOf(ContactsAction.ExportAll).Label);
        Contacts.SetSelection([_harness.Row("Amy")]);
        await _harness.RunAsync(ContactsAction.ExportSelected);
        Assert.Equal($"Export {amy.Id.Value}", Books.Calls[^1]);

        _harness.Files.WriteFailure = new UnauthorizedAccessException();
        await _harness.RunAsync(ContactsAction.ExportAll);
        Assert.Equal("Export book 1", Books.Calls[^1]);
        Assert.Equal("無法寫入「聯絡人.vcf」。", _harness.Toast);
    }

    [Fact]
    public async Task A_harvested_address_can_be_hidden_with_undo_unhidden_and_added_to_contacts()
    {
        Book.Harvested.Add(("bob@example.com", "Bob"));
        await _harness.OpenAsync();
        await _harness.ShowSourceAsync("往來擷取");
        ContactDetailViewModel detail = await _harness.SelectAsync("Bob");
        Assert.Equal("從往來的郵件擷取，唯讀", detail.SourceText);
        Assert.False(Contacts.ActionOf(ContactsAction.Edit).IsOffered);
        Assert.False(Contacts.ActionOf(ContactsAction.Delete).IsOffered);

        await _harness.RunAsync(ContactsAction.Hide);
        Assert.Equal(["Hide bob@example.com"], Book.Calls);
        Assert.Equal("已隱藏 bob@example.com。", _harness.Toast);
        Assert.Empty(Contacts.Rows);
        Assert.Equal("復原", _harness.Toasts.CurrentToast!.Action!.Label);
        await _harness.Toasts.InvokeActionAsync();
        await _harness.SettleAsync();
        Assert.Equal(["Bob"], Contacts.Rows.Select(row => row.Title));

        Book.Hidden.Add("bob@example.com");
        Contacts.ShowHidden = true;
        await _harness.SettleAsync();
        detail = await _harness.SelectAsync("Bob");
        Assert.Equal("這個位址已隱藏，不會出現在聯絡人清單與收件者的建議中。", detail.HiddenNotice);
        await _harness.RunAsync(ContactsAction.Unhide);
        Assert.Equal("已取消隱藏 bob@example.com。", _harness.Toast);

        // 加入聯絡人：預設加入「這台電腦」，帶入名稱與位址
        await _harness.SelectAsync("Bob");
        await _harness.RunAsync(ContactsAction.AddToContacts);
        ContactEditorViewModel editor = Contacts.Editor!;
        Assert.Equal(("Bob", "bob@example.com", "這台電腦"), (editor.DisplayName, editor.Emails.Single().Value, editor.AddressBook.Name));
        Assert.True(await Contacts.SaveAsync());
        await _harness.SettleAsync();
        Assert.Equal("這台電腦", Contacts.SelectedSource?.Title);
        Assert.Equal("Bob", Contacts.SelectedRow?.Title);
    }

    [Fact]
    public async Task Sync_now_syncs_the_account_of_the_selected_address_book_or_every_synced_account()
    {
        Books.AddBook(2, "Team", Work);
        Books.AddBook(3, "Home", new AccountId(2));
        await _harness.OpenAsync();

        await _harness.RunAsync(ContactsAction.SyncNow);
        Assert.Equal(["ViewOpened", "SyncNow 1", "SyncNow 2"], _harness.Sync.Calls);
        Assert.Equal("已開始同步通訊錄。", _harness.Toast);

        await _harness.ShowSourceAsync("Home");
        await _harness.RunAsync(ContactsAction.SyncNow);
        Assert.Equal("SyncNow 2", _harness.Sync.Calls[^1]);
    }

    [Fact]
    public async Task Searching_mail_with_a_contact_leaves_contacts_for_a_search_of_all_mail()
    {
        Books.Add("Amy", "amy@example.com", "amy@example.org");
        await _harness.OpenAsync();
        await _harness.SelectAsync("Amy");

        await _harness.RunAsync(ContactsAction.ShowAllMail);

        Assert.False(_harness.Workspace.IsContactsShown);
        Assert.Equal(MailboxViewKind.AllMail, _harness.Workspace.CurrentView.Kind);
        Assert.Equal(
            "from:\"amy@example.com\" OR to:\"amy@example.com\" OR from:\"amy@example.org\" OR to:\"amy@example.org\"",
            _harness.Workspace.CurrentView.SearchText);
    }

    [Fact]
    public async Task A_change_to_the_contacts_reads_the_list_again_while_contacts_are_shown()
    {
        await _harness.OpenAsync();

        await Books.CreateContactAsync(AddressBookId.ThisComputer, new ContactCard { DisplayName = "Amy", Emails = [new ContactEmail("amy@example.com")] }, TestContext.Current.CancellationToken);
        await _harness.SettleAsync();
        Assert.Equal(["Amy"], Contacts.Rows.Select(row => row.Title));

        _harness.Workspace.NavigateTo(new MailboxView(MailboxViewKind.Starred));
        int lists = Book.Lists;
        await Books.CreateContactAsync(AddressBookId.ThisComputer, new ContactCard { DisplayName = "Bob", Emails = [new ContactEmail("bob@example.com")] }, TestContext.Current.CancellationToken);
        Assert.Equal(["Amy"], Contacts.Rows.Select(row => row.Title));
        Assert.Equal(lists, Book.Lists);
    }

    [Fact]
    public async Task The_contacts_commands_run_from_the_palette_and_explain_why_they_are_unavailable()
    {
        var registry = new CommandRegistry(WorkspaceCommands.Create());
        var dispatcher = new CommandDispatcher(registry, new ContactsCommandContext(Contacts));
        ContactsCommands.Bind(registry, Contacts, reason => throw new InvalidOperationException(reason));
        await Contacts.ActivateAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(registry.FindIncompleteCommands(), command => command.Id.StartsWith("contacts.", StringComparison.Ordinal));

        Assert.Equal("先前往聯絡人。", dispatcher.GetAvailability(CommandIds.ContactsNew).Reason);
        Assert.True(dispatcher.Execute(CommandIds.GoToContacts).IsAvailable);
        await _harness.SettleAsync();
        Assert.True(dispatcher.Execute(CommandIds.ContactsNew).IsAvailable);
        await _harness.SettleAsync();
        Assert.NotNull(Contacts.Editor);
        Assert.Equal("先選取一個群組。", dispatcher.GetAvailability(CommandIds.ContactsRenameGroup).Reason);

        var reasons = new List<string>();
        ContactsCommands.Bind(registry, null, reasons.Add);
        dispatcher.Execute(CommandIds.GoToContacts);
        Assert.Equal(["以範例資料啟動時沒有聯絡人。"], reasons);
        Assert.Equal("以範例資料啟動時沒有聯絡人。", ContactsCommands.FindUnavailableReason(null, CommandIds.ContactsImport));
        Assert.Null(ContactsCommands.FindUnavailableReason(null, CommandIds.Archive));
    }

    public void Dispose() => _harness.Dispose();

    private async Task<string?> SyncReasonOfThisComputerAsync()
    {
        await _harness.ShowSourceAsync("這台電腦");
        return Contacts.UnavailableReason(ContactsAction.SyncNow);
    }

    private static ThreadSummary Thread(long id, string subject, DateTimeOffset at) =>
        new(new ThreadId(id), new AccountId(1), [], [], subject, null, at, 1, false, false, false, false, false, false);

    /// <summary>命令的工作脈絡：帳號與作用對象與 <see cref="FakeCommandContext"/> 相同，其他原因只有聯絡人的命令的原因。</summary>
    private sealed class ContactsCommandContext(ContactsViewModel contacts) : ICommandContext
    {
        private readonly FakeCommandContext _inner = new();

        public MailAccountState AccountState => _inner.AccountState;

        public CommandTarget? GetTarget(CommandTargetKind kind) => _inner.GetTarget(kind);

        public string? FindUnavailableReason(string commandId, CommandTarget? target) =>
            ContactsCommands.FindUnavailableReason(contacts, commandId);
    }
}
