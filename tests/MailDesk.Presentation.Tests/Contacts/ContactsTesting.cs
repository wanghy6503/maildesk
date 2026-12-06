using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Contacts;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Contacts;

/// <summary>
/// 記憶體中的本機聯絡人：手動聯絡人、往來擷取的位址與隱藏的位址，清單的去重、隱藏與搜尋與真正的實作相同；
/// 每個寫入記在 <see cref="Calls"/>，之後引發變更的通知。
/// </summary>
internal sealed class FakeContactBook : IContactBook
{
    private long _nextId = 1;

    public List<Contact> Contacts { get; } = [];

    /// <summary>往來擷取的位址與名稱。</summary>
    public List<(string Address, string Name)> Harvested { get; } = [];

    public HashSet<string> Hidden { get; } = new(StringComparer.Ordinal);

    /// <summary>詳情中的近期往來的討論串，依項目。</summary>
    public Dictionary<ContactKey, IReadOnlyList<ThreadSummary>> Threads { get; } = [];

    /// <summary>詳情中的往來紀錄，依項目。</summary>
    public Dictionary<ContactKey, IReadOnlyList<ContactInteraction>> Interactions { get; } = [];

    public List<string> Calls { get; } = [];

    public int Lists { get; private set; }

    public ContactImportResult ImportResult { get; set; } = new(0, 0, 0, 0, 0);

    public byte[]? Imported { get; private set; }

    public IReadOnlyCollection<ContactKey>? ExportedKeys { get; private set; }

    public event EventHandler? Changed;

    public Contact Add(string name, params string[] addresses)
    {
        var contact = new Contact(new ContactId(_nextId++), new ContactFields { DisplayName = name, EmailAddresses = addresses }.Normalize(), DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
        Contacts.Add(contact);
        return contact;
    }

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
        ContactDetails? details = summary is null
            ? null
            : new ContactDetails(
                summary,
                Contacts.Find(contact => ContactKey.Manual(contact.Id) == key),
                Interactions.GetValueOrDefault(key) ?? [],
                Threads.GetValueOrDefault(key) ?? []);
        return Task.FromResult(details);
    }

    public Task<Contact> CreateAsync(ContactFields fields, CancellationToken cancellationToken = default)
    {
        Calls.Add("Create " + fields.DisplayName);
        ThrowIfInUse(fields, except: null);
        Contact contact = Add(fields.DisplayName, [.. fields.EmailAddresses]);
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(contact);
    }

    public Task<Contact> UpdateAsync(ContactId contact, ContactFields fields, CancellationToken cancellationToken = default)
    {
        Calls.Add("Update " + contact.Value + " " + fields.DisplayName);
        int index = Contacts.FindIndex(existing => existing.Id == contact);
        if (index < 0)
        {
            throw new KeyNotFoundException();
        }

        ThrowIfInUse(fields, except: contact);
        Contacts[index] = Contacts[index] with { Fields = fields.Normalize() };
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(Contacts[index]);
    }

    public Task<bool> DeleteAsync(ContactId contact, CancellationToken cancellationToken = default)
    {
        Calls.Add("Delete " + contact.Value);
        bool removed = Contacts.RemoveAll(existing => existing.Id == contact) > 0;
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.FromResult(removed);
    }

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

    public Task<ContactImportResult> ImportVCardAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
    {
        Calls.Add("Import");
        Imported = content.ToArray();
        return Task.FromResult(ImportResult);
    }

    public Task<ContactExport> ExportVCardAsync(IReadOnlyCollection<ContactKey>? keys, CancellationToken cancellationToken = default)
    {
        Calls.Add("Export");
        ExportedKeys = keys;
        int count = keys?.Count ?? Summaries().Count(summary => !summary.IsHidden);
        return Task.FromResult(new ContactExport([(byte)count], count));
    }

    private List<ContactSummary> Summaries()
    {
        HashSet<string> owned = [.. Contacts.SelectMany(contact => contact.Fields.EmailAddresses).Select(ContactAddresses.Normalize)];
        return
        [
            .. Contacts.Select(contact => new ContactSummary(ContactKey.Manual(contact.Id), contact.Fields.DisplayName, contact.Fields.EmailAddresses, false)),
            .. Harvested.Where(harvested => !owned.Contains(harvested.Address))
                .Select(harvested => new ContactSummary(ContactKey.Harvested(harvested.Address), harvested.Name, [harvested.Address], Hidden.Contains(harvested.Address))),
        ];
    }

    private void ThrowIfInUse(ContactFields fields, ContactId? except)
    {
        foreach (string address in fields.EmailAddresses)
        {
            if (Contacts.Find(contact => contact.Id != except && contact.Fields.EmailAddresses.Any(owned => ContactAddresses.Normalize(owned) == ContactAddresses.Normalize(address))) is { } owner)
            {
                throw new ContactValidationException([new ContactProblem(ContactProblemKind.AddressInUse, address, owner.Id)]);
            }
        }
    }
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
        });
    }

    public FakeContactBook Book { get; } = new();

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
        await Contacts.CurrentLoad;
    }

    /// <summary>選取標題是 <paramref name="title"/> 的列，等詳情讀完。</summary>
    public async Task<ContactDetailViewModel> SelectAsync(string title)
    {
        Assert.True(await Contacts.ChangeSelectionAsync(Row(title)));
        await Contacts.CurrentDetailLoad;
        return Contacts.Detail ?? throw new InvalidOperationException("The detail is missing.");
    }

    public ContactRowViewModel Row(string title) => Contacts.Rows.Single(row => row.Title == title);

    /// <summary>回答最後一個顯示的對話框。</summary>
    public void Answer(ConfirmationChoice choice) => Dialogs.Shown[^1].Result.SetResult(new ConfirmationResult(choice, false));

    public void Dispose()
    {
        Contacts.Dispose();
        _culture.Dispose();
    }
}
