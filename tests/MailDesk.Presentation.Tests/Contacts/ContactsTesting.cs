using System.Globalization;
using MailDesk.Core.Accounts;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Contacts;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Contacts;

/// <summary>
/// 記憶體中的往來擷取：往來擷取的位址與隱藏的位址，清單的隱藏與搜尋與真正的實作相同；手動聯絡人在
/// <see cref="FakeAddressBooks"/> 中，所以這裡只列出往來擷取的項目。每個寫入記在 <see cref="Calls"/>，之後引發變更的通知。
/// </summary>
internal sealed class FakeContactBook : IContactBook
{
    /// <summary>往來擷取的位址與名稱。</summary>
    public List<(string Address, string Name)> Harvested { get; } = [];

    public HashSet<string> Hidden { get; } = new(StringComparer.Ordinal);

    /// <summary>詳情中的近期往來的討論串，依項目。</summary>
    public Dictionary<ContactKey, IReadOnlyList<ThreadSummary>> Threads { get; } = [];

    public List<string> Calls { get; } = [];

    public int Lists { get; private set; }

    public IReadOnlyCollection<ContactKey>? ExportedKeys { get; private set; }

    public event EventHandler? Changed;

    public Task<IReadOnlyList<ContactSummary>> ListAsync(string search, bool includeHidden, CancellationToken cancellationToken = default)
    {
        Lists++;
        IReadOnlyList<ContactSummary> list = [.. Summaries()
            .Where(summary => (includeHidden || !summary.IsHidden) && ContactValidation.Matches(summary, search))
            .OrderBy(summary => summary.Title, StringComparer.OrdinalIgnoreCase)];
        return Task.FromResult(list);
    }

    public Task<ContactDetails?> GetDetailsAsync(ContactKey key, CancellationToken cancellationToken = default)
    {
        ContactSummary? summary = Summaries().FirstOrDefault(candidate => candidate.Key == key);
        return Task.FromResult(summary is null ? null : new ContactDetails(summary, null, [], Threads.GetValueOrDefault(key) ?? []));
    }

    public Task<Contact> CreateAsync(ContactFields fields, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<Contact> UpdateAsync(ContactId contact, ContactFields fields, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<bool> DeleteAsync(ContactId contact, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task HideAsync(string address, CancellationToken cancellationToken = default)
    {
        Calls.Add("Hide " + address);
        Hidden.Add(ContactAddresses.Normalize(address));
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    public Task UnhideAsync(string address, CancellationToken cancellationToken = default)
    {
        Calls.Add("Unhide " + address);
        Hidden.Remove(ContactAddresses.Normalize(address));
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    public Task<ContactImportResult> ImportVCardAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<ContactExport> ExportVCardAsync(IReadOnlyCollection<ContactKey>? keys, CancellationToken cancellationToken = default)
    {
        Calls.Add("Export");
        ExportedKeys = keys;
        int count = keys?.Count ?? 0;
        return Task.FromResult(new ContactExport([(byte)count], count));
    }

    private List<ContactSummary> Summaries() =>
        [.. Harvested.Select(harvested => new ContactSummary(ContactKey.Harvested(harvested.Address), harvested.Name, [harvested.Address], Hidden.Contains(harvested.Address)))];
}

/// <summary>
/// 記憶體中的通訊錄：通訊錄、群組與聯絡人，清單的篩選與排序、唯讀的拒絕、「這台電腦」的位址檢查與群組名稱的規則與真正的實作相同。
/// 每個寫入記在 <see cref="Calls"/>，之後引發變更的通知。
/// </summary>
internal sealed class FakeAddressBooks : IAddressBookContacts
{
    private long _nextContact = 100;
    private long _nextGroup = 500;

    public FakeAddressBooks()
    {
        Books.Add(new AddressBook(AddressBookId.ThisComputer, null, AddressBookSource.ThisComputer, string.Empty, string.Empty, AddressBookCapabilities.ThisComputer, null));
    }

    public List<AddressBook> Books { get; } = [];

    public List<ContactEntry> Contacts { get; } = [];

    public List<ContactGroup> Groups { get; } = [];

    public Dictionary<string, ContactActivity> Activity { get; } = new(StringComparer.Ordinal);

    public List<IReadOnlyList<ContactId>> Duplicates { get; } = [];

    public List<string> Calls { get; } = [];

    public ContactImportResult ImportResult { get; set; } = new(0, 0, 0, 0, 0);

    public (AddressBookId Book, byte[] Content)? Imported { get; private set; }

    public object? Exported { get; private set; }

    public event EventHandler? Changed;

    public AddressBook AddBook(long id, string name, AccountId account, AddressBookCapabilities? capabilities = null, AddressBookReadOnlyReason readOnly = AddressBookReadOnlyReason.None)
    {
        var book = new AddressBook(new AddressBookId(id), account, AddressBookSource.CardDav, name, string.Empty, capabilities ?? new AddressBookCapabilities { Groups = ContactGroupForm.VCardKind }, FixedTimeProvider.Thursday.AddHours(-1))
        {
            ReadOnly = readOnly,
        };
        Books.Add(book);
        return book;
    }

    public ContactEntry Add(string name, params string[] addresses) => AddTo(AddressBookId.ThisComputer, name, addresses);

    public ContactEntry AddTo(AddressBookId book, string name, params string[] addresses)
    {
        var entry = new ContactEntry(
            new ContactId(_nextContact++),
            book,
            new ContactCard { DisplayName = name, Emails = [.. addresses.Select(address => new ContactEmail(address))] },
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch);
        Contacts.Add(entry);
        return entry;
    }

    public ContactGroup AddGroup(AddressBookId book, string name)
    {
        var group = new ContactGroup(new ContactGroupId(_nextGroup++), book, name, 0);
        Groups.Add(group);
        return group;
    }

    public void Join(ContactGroup group, ContactEntry entry) => Replace(entry.Id, found => found with { Groups = [.. found.Groups, group.Id] });

    public Task<IReadOnlyList<AddressBook>> ListAddressBooksAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AddressBook>>([.. Books]);

    public Task<IReadOnlyList<ContactGroup>> ListGroupsAsync(AddressBookId? addressBook, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ContactGroup>>([.. Groups
            .Where(group => addressBook is null || group.AddressBook == addressBook)
            .Select(group => group with { MemberCount = Contacts.Count(entry => entry.Groups.Contains(group.Id)) })
            .OrderBy(group => Books.FindIndex(book => book.Id == group.AddressBook))
            .ThenBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase)]);

    public Task<IReadOnlyList<ContactEntry>> ListContactsAsync(ContactQuery query, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ContactEntry>>([.. Contacts
            .Where(entry => (query.AddressBook is null || entry.AddressBook == query.AddressBook)
                && (query.Group is null || entry.Groups.Contains(query.Group.Value))
                && ContactValidation.MatchesCard(entry.Card, entry.Card.ResolveDisplayName(CultureInfo.CurrentUICulture), query.Search))
            .OrderBy(entry => entry.Card.ResolveDisplayName(CultureInfo.CurrentUICulture), StringComparer.CurrentCultureIgnoreCase)]);

    public Task<ContactEntry?> GetContactAsync(ContactId contact, CancellationToken cancellationToken = default) =>
        Task.FromResult(Contacts.Find(entry => entry.Id == contact));

    public Task<ContactActivity> GetActivityAsync(IReadOnlyList<string> addresses, CancellationToken cancellationToken = default) =>
        Task.FromResult(addresses.Select(address => Activity.GetValueOrDefault(address)).FirstOrDefault(activity => activity is not null) ?? new ContactActivity([], []));

    public Task<ContactEntry> CreateContactAsync(AddressBookId addressBook, ContactCard card, CancellationToken cancellationToken = default)
    {
        Calls.Add($"Create {addressBook.Value} {card.DisplayName}");
        AddressBook book = Writable(addressBook);
        if (book.Id.IsThisComputer)
        {
            CheckThisComputer(card, except: null);
        }

        var entry = new ContactEntry(new ContactId(_nextContact++), addressBook, card.Normalize(), DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch)
        {
            HasPendingChanges = !book.Id.IsThisComputer,
        };
        Contacts.Add(entry);
        Raise();
        return Task.FromResult(entry);
    }

    public Task<ContactEntry> UpdateContactAsync(ContactId contact, ContactCard card, CancellationToken cancellationToken = default)
    {
        Calls.Add($"Update {contact.Value} {card.DisplayName}");
        ContactEntry entry = Contacts.Find(found => found.Id == contact) ?? throw new KeyNotFoundException();
        AddressBook book = Writable(entry.AddressBook);
        if (entry.ReadOnly != ContactReadOnlyReason.None)
        {
            throw new ContactWriteException(ContactWriteRejection.ContactReadOnly);
        }

        if (book.Id.IsThisComputer)
        {
            CheckThisComputer(card, except: contact);
        }

        ContactEntry updated = Replace(contact, found => found with { Card = card.Normalize(), HasPendingChanges = !book.Id.IsThisComputer });
        Raise();
        return Task.FromResult(updated);
    }

    public Task<bool> DeleteContactAsync(ContactId contact, CancellationToken cancellationToken = default)
    {
        Calls.Add($"Delete {contact.Value}");
        if (Contacts.Find(found => found.Id == contact) is not { } entry)
        {
            return Task.FromResult(false);
        }

        Writable(entry.AddressBook);
        Contacts.Remove(entry);
        Raise();
        return Task.FromResult(true);
    }

    public Task<ContactGroup> CreateGroupAsync(AddressBookId addressBook, string name, CancellationToken cancellationToken = default)
    {
        Calls.Add($"CreateGroup {addressBook.Value} {name}");
        AddressBook book = Writable(addressBook);
        CheckGroupName(book, name, except: null);
        ContactGroup group = AddGroup(addressBook, name.Trim());
        Raise();
        return Task.FromResult(group);
    }

    public Task<ContactGroup> RenameGroupAsync(ContactGroupId group, string name, CancellationToken cancellationToken = default)
    {
        Calls.Add($"RenameGroup {group.Value} {name}");
        int index = Groups.FindIndex(found => found.Id == group);
        if (index < 0)
        {
            throw new KeyNotFoundException();
        }

        AddressBook book = Writable(Groups[index].AddressBook);
        CheckGroupName(book, name, except: group);
        Groups[index] = Groups[index] with { Name = name.Trim() };
        Raise();
        return Task.FromResult(Groups[index]);
    }

    public Task<bool> DeleteGroupAsync(ContactGroupId group, CancellationToken cancellationToken = default)
    {
        Calls.Add($"DeleteGroup {group.Value}");
        bool removed = Groups.RemoveAll(found => found.Id == group) > 0;
        Raise();
        return Task.FromResult(removed);
    }

    public Task AddToGroupAsync(ContactGroupId group, IReadOnlyCollection<ContactId> contacts, CancellationToken cancellationToken = default)
    {
        Calls.Add($"AddToGroup {group.Value} {string.Join(',', contacts.Select(id => id.Value))}");
        foreach (ContactId id in contacts)
        {
            Replace(id, found => found.Groups.Contains(group) ? found : found with { Groups = [.. found.Groups, group] });
        }

        Raise();
        return Task.CompletedTask;
    }

    public Task RemoveFromGroupAsync(ContactGroupId group, IReadOnlyCollection<ContactId> contacts, CancellationToken cancellationToken = default)
    {
        Calls.Add($"RemoveFromGroup {group.Value} {string.Join(',', contacts.Select(id => id.Value))}");
        foreach (ContactId id in contacts)
        {
            Replace(id, found => found with { Groups = [.. found.Groups.Where(member => member != group)] });
        }

        Raise();
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<IReadOnlyList<ContactId>>> FindDuplicatesAsync(AddressBookId addressBook, CancellationToken cancellationToken = default)
    {
        Calls.Add($"FindDuplicates {addressBook.Value}");
        return Task.FromResult<IReadOnlyList<IReadOnlyList<ContactId>>>([.. Duplicates]);
    }

    public Task<ContactEntry> MergeContactsAsync(ContactId keep, IReadOnlyCollection<ContactId> others, CancellationToken cancellationToken = default)
    {
        Calls.Add($"Merge {keep.Value} {string.Join(',', others.Select(id => id.Value))}");
        Contacts.RemoveAll(entry => others.Contains(entry.Id));
        Raise();
        return Task.FromResult(Contacts.Single(entry => entry.Id == keep));
    }

    public Task<ContactImportResult> ImportAsync(AddressBookId addressBook, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
    {
        Calls.Add($"Import {addressBook.Value}");
        Imported = (addressBook, content.ToArray());
        Raise();
        return Task.FromResult(ImportResult);
    }

    public Task<ContactExport> ExportAsync(IReadOnlyCollection<ContactId> contacts, CancellationToken cancellationToken = default)
    {
        Calls.Add("Export " + string.Join(',', contacts.Select(id => id.Value)));
        Exported = contacts;
        return Task.FromResult(new ContactExport([(byte)contacts.Count], contacts.Count));
    }

    public Task<ContactExport> ExportAsync(AddressBookId? addressBook, CancellationToken cancellationToken = default)
    {
        Calls.Add("Export book " + (addressBook?.Value.ToString(CultureInfo.InvariantCulture) ?? "all"));
        Exported = addressBook;
        int count = Contacts.Count(entry => addressBook is null || entry.AddressBook == addressBook);
        return Task.FromResult(new ContactExport([(byte)count], count));
    }

    public Task<ContactEntry> CopyToThisComputerAsync(ContactId contact, CancellationToken cancellationToken = default)
    {
        Calls.Add($"Copy {contact.Value}");
        ContactEntry entry = Contacts.Find(found => found.Id == contact) ?? throw new KeyNotFoundException();
        if (entry.Card.Emails.Count == 0)
        {
            throw new ContactValidationException([new ContactProblem(ContactProblemKind.NoAddress)]);
        }

        ContactEntry copy = AddTo(AddressBookId.ThisComputer, entry.Card.DisplayName, [.. entry.Card.Emails.Select(email => email.Address)]);
        Raise();
        return Task.FromResult(copy);
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);

    private ContactEntry Replace(ContactId id, Func<ContactEntry, ContactEntry> change)
    {
        int index = Contacts.FindIndex(entry => entry.Id == id);
        Contacts[index] = change(Contacts[index]);
        return Contacts[index];
    }

    private AddressBook Writable(AddressBookId id)
    {
        AddressBook book = Books.Find(found => found.Id == id) ?? throw new KeyNotFoundException();
        return book.ReadOnly switch
        {
            AddressBookReadOnlyReason.ServerReadOnly => throw new ContactWriteException(ContactWriteRejection.AddressBookReadOnly),
            AddressBookReadOnlyReason.AccountDisabled => throw new ContactWriteException(ContactWriteRejection.AccountDisabled),
            _ => book,
        };
    }

    private void CheckThisComputer(ContactCard card, ContactId? except)
    {
        IReadOnlyList<ContactProblem> problems = ContactValidation.Validate(card.Normalize().ToFields());
        if (problems.Count > 0)
        {
            throw new ContactValidationException(problems);
        }

        foreach (ContactEmail email in card.Emails)
        {
            if (Contacts.Find(entry => entry.AddressBook.IsThisComputer && entry.Id != except
                && entry.Card.Emails.Any(owned => ContactAddresses.Normalize(owned.Address) == ContactAddresses.Normalize(email.Address))) is { } owner)
            {
                throw new ContactValidationException([new ContactProblem(ContactProblemKind.AddressInUse, email.Address, owner.Id)]);
            }
        }
    }

    private void CheckGroupName(AddressBook book, string name, ContactGroupId? except)
    {
        if (book.Capabilities.Groups == ContactGroupForm.None)
        {
            throw new ContactWriteException(ContactWriteRejection.GroupsNotSupported);
        }

        if (name.Trim().Length == 0)
        {
            throw new ContactWriteException(ContactWriteRejection.GroupNameEmpty);
        }

        if (Groups.Any(group => group.AddressBook == book.Id && group.Id != except && string.Equals(group.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            throw new ContactWriteException(ContactWriteRejection.GroupNameInUse);
        }
    }
}

/// <summary>通訊錄同步的替身：狀態由測試指定，「立即同步」與開啟檢視記在 <see cref="Calls"/>。</summary>
internal sealed class FakeContactSync : IContactSync
{
    private readonly List<Action<ContactSyncStatus>> _handlers = [];

    public Dictionary<AccountId, ContactSyncStatus> States { get; } = [];

    public List<string> Calls { get; } = [];

    public IReadOnlyList<ContactSyncStatus> Statuses => [.. States.Values];

    public event EventHandler? ProblemsChanged;

    public List<ContactChangeProblem> Problems { get; } = [];

    public ContactSyncStatus? StatusOf(AccountId account) => States.GetValueOrDefault(account);

    public IDisposable Subscribe(Action<ContactSyncStatus> handler)
    {
        _handlers.Add(handler);
        return new Unsubscribe(() => _handlers.Remove(handler));
    }

    /// <summary>發布一個狀態。</summary>
    public void Publish(ContactSyncStatus status)
    {
        States[status.Account] = status;
        foreach (Action<ContactSyncStatus> handler in _handlers.ToList())
        {
            handler(status);
        }
    }

    public void RaiseProblemsChanged() => ProblemsChanged?.Invoke(this, EventArgs.Empty);

    public Func<AccountId, ContactSyncEnableRequest, ContactSyncEnableResult> Enable { get; set; } = (_, _) => new ContactSyncEnableResult(ContactSyncEnableOutcome.Enabled);

    public ContactSyncSettings Settings { get; set; } = ContactSyncSettings.Off;

    public ContactSyncDisableImpact Impact { get; set; } = new(0, 0);

    public Task<ContactSyncSettings?> GetSettingsAsync(AccountId account, CancellationToken cancellationToken = default) => Task.FromResult<ContactSyncSettings?>(Settings);

    public Task<ContactSyncEnableResult> EnableAsync(AccountId account, ContactSyncEnableRequest request, CancellationToken cancellationToken = default)
    {
        Calls.Add($"Enable {account.Value} {request.Url} {request.ConfirmedHost}".TrimEnd());
        ContactSyncEnableResult result = Enable(account, request);
        if (result.Outcome == ContactSyncEnableOutcome.Enabled)
        {
            Settings = Settings with { Enabled = true };
        }

        return Task.FromResult(result);
    }

    public Task<ContactSyncDisableImpact> GetDisableImpactAsync(AccountId account, CancellationToken cancellationToken = default) => Task.FromResult(Impact);

    public Task DisableAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        Calls.Add($"Disable {account.Value}");
        Settings = Settings with { Enabled = false };
        return Task.CompletedTask;
    }

    public void SyncNow(AccountId account) => Calls.Add($"SyncNow {account.Value}");

    public void ContactsViewOpened() => Calls.Add("ViewOpened");

    public void SystemResumed() => Calls.Add("Resumed");

    public void AcknowledgeRemovedAddressBooks(AccountId account) => Calls.Add($"Acknowledge {account.Value}");

    public Task<IReadOnlyList<ContactChangeProblem>> GetProblemsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ContactChangeProblem>>([.. Problems]);

    public Task<bool> RetryAsync(ContactChangeId change, CancellationToken cancellationToken = default)
    {
        Calls.Add($"Retry {change.Value}");
        return Task.FromResult(Problems.RemoveAll(problem => problem.Id == change) > 0);
    }

    public Task<bool> DiscardAsync(ContactChangeId change, CancellationToken cancellationToken = default)
    {
        Calls.Add($"Discard {change.Value}");
        return Task.FromResult(Problems.RemoveAll(problem => problem.Id == change) > 0);
    }

    public Task<ContactId?> RecreateOnThisComputerAsync(ContactChangeId change, CancellationToken cancellationToken = default)
    {
        Calls.Add($"Recreate {change.Value}");
        return Task.FromResult<ContactId?>(Problems.RemoveAll(problem => problem.Id == change) > 0 ? new ContactId(9) : null);
    }

    private sealed class Unsubscribe(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}

/// <summary>帳號的名稱。</summary>
internal sealed class FakeAccountProfiles : IAccountProfiles
{
    public List<AccountProfile> Profiles { get; } = [];

    public Task<IReadOnlyList<AccountProfile>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AccountProfile>>([.. Profiles]);
}

/// <summary>檔案對話框與讀寫的替身：選擇的結果、讀到的內容與失敗都由測試指定，寫入的內容記下來。</summary>
internal sealed class FakeContactFiles : IContactFiles
{
    public string? ImportPath { get; set; } = @"C:\Users\Test\Downloads\contacts.vcf";

    public string? ExportPath { get; set; } = @"C:\Users\Test\Documents\聯絡人.vcf";

    public byte[] Content { get; set; } = [1, 2, 3];

    public Exception? ReadFailure { get; set; }

    public Exception? WriteFailure { get; set; }

    public List<string> SuggestedNames { get; } = [];

    public Dictionary<string, byte[]> Written { get; } = [];

    public int ImportDialogs { get; private set; }

    public string? ChooseImportFile()
    {
        ImportDialogs++;
        return ImportPath;
    }

    public string? ChooseExportFile(string suggestedName)
    {
        SuggestedNames.Add(suggestedName);
        return ExportPath;
    }

    public Task<byte[]> ReadAsync(string path, CancellationToken cancellationToken) =>
        ReadFailure is { } failure ? Task.FromException<byte[]>(failure) : Task.FromResult(Content);

    public Task WriteAsync(string path, byte[] content, CancellationToken cancellationToken)
    {
        if (WriteFailure is { } failure)
        {
            return Task.FromException(failure);
        }

        Written[path] = content;
        return Task.CompletedTask;
    }
}

/// <summary>聯絡人的測試環境：所有服務都是可以觀察的替身，介面執行緒的通知立即執行，介面文字是台灣繁體中文。</summary>
internal sealed class ContactsHarness : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();

    public ContactsHarness()
    {
        Toasts = FeedbackTest.Create(() => new ToastService(new FakeTime(), new RecordingAnnouncer()));
        Confirmations = new ConfirmationService(Dialogs);
        Contacts = new ContactsViewModel(new ContactsServices(
            AddressBooks,
            Book,
            Files,
            Workspace,
            Confirmations,
            Toasts,
            new FixedTimeProvider(FixedTimeProvider.Thursday),
            new InlineSynchronizationContext())
        {
            ReportFailure = Failures.Add,
            OpenThread = Opened.Add,
            Sync = Sync,
            Accounts = Accounts,
        });
    }

    public FakeAddressBooks AddressBooks { get; } = new();

    public FakeContactBook Book { get; } = new();

    public FakeContactSync Sync { get; } = new();

    public FakeAccountProfiles Accounts { get; } = new();

    public FakeContactFiles Files { get; } = new();

    public WorkspaceContext Workspace { get; } = new(new MailboxView(MailboxViewKind.UnifiedInbox));

    public RecordingConfirmationPresenter Dialogs { get; } = new();

    public ConfirmationService Confirmations { get; }

    public ToastService Toasts { get; }

    public List<Exception> Failures { get; } = [];

    public List<ThreadId> Opened { get; } = [];

    public ContactsViewModel Contacts { get; }

    public string? Toast => Toasts.CurrentToast?.Message;

    /// <summary>開始追蹤並開啟聯絡人，等清單讀完。</summary>
    public async Task OpenAsync()
    {
        await Contacts.ActivateAsync(TestContext.Current.CancellationToken);
        Contacts.Open();
        await SettleAsync();
    }

    /// <summary>等清單與詳情讀完。</summary>
    public async Task SettleAsync()
    {
        await Contacts.CurrentAction;
        await Contacts.CurrentLoad;
        await Contacts.CurrentDetailLoad;
    }

    /// <summary>改選通訊錄與群組窗格中標題是 <paramref name="title"/> 的項目，等清單讀完。</summary>
    public async Task ShowSourceAsync(string title)
    {
        Assert.True(await Contacts.ChangeSourceAsync(Contacts.Sources.Single(source => source.Title == title)));
        await SettleAsync();
    }

    /// <summary>選取標題是 <paramref name="title"/> 的列，等詳情讀完。</summary>
    public async Task<ContactDetailViewModel> SelectAsync(string title)
    {
        Assert.True(await Contacts.ChangeSelectionAsync(Row(title)));
        await Contacts.CurrentDetailLoad;
        return Contacts.Detail ?? throw new InvalidOperationException("The detail is missing.");
    }

    /// <summary>執行一個動作並等它（與之後的讀取）完成；動作會顯示對話框時改用 <see cref="Start"/>。</summary>
    public async Task RunAsync(ContactsAction action)
    {
        await Contacts.ExecuteAsync(action);
        await SettleAsync();
    }

    /// <summary>開始一個動作而不等它（它在等待對話框的回答）。</summary>
    public Task Start(ContactsAction action) => Contacts.ExecuteAsync(action);

    public ContactRowViewModel Row(string title) => Contacts.Rows.Single(row => row.Title == title);

    /// <summary>回答最後一個顯示的對話框。</summary>
    public void Answer(ConfirmationChoice choice) => Dialogs.Shown[^1].Result.SetResult(new ConfirmationResult(choice, false));

    public void Dispose()
    {
        Contacts.Dispose();
        _culture.Dispose();
    }
}
