using System.Globalization;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Contacts;

/// <summary>
/// 匯入與匯出的檔案：選擇檔案的對話框與檔案的讀寫，由外觀層實作。所有方法都在介面執行緒上呼叫。
/// </summary>
public interface IContactFiles
{
    /// <summary>讓使用者選擇要匯入的 vCard 檔案；取消時為 <see langword="null"/>。</summary>
    string? ChooseImportFile();

    /// <summary>讓使用者選擇匯出的位置（同名時由對話框詢問是否取代）；取消時為 <see langword="null"/>。</summary>
    /// <param name="suggestedName">建議的檔名。</param>
    string? ChooseExportFile(string suggestedName);

    /// <summary>讀出整個檔案。</summary>
    /// <exception cref="IOException">無法讀取。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限。</exception>
    Task<byte[]> ReadAsync(string path, CancellationToken cancellationToken);

    /// <summary>以內容取代檔案；失敗時不留下寫到一半的檔案。</summary>
    /// <exception cref="IOException">無法寫入。</exception>
    /// <exception cref="UnauthorizedAccessException">沒有權限。</exception>
    Task WriteAsync(string path, byte[] content, CancellationToken cancellationToken);
}

/// <summary>聯絡人清單的一列。同一個項目的列在重新讀取之間沿用，選取與鍵盤焦點不會因為清單更新而遺失。</summary>
public sealed class ContactRowViewModel : ObservableObject
{
    private string _title = string.Empty;
    private string _subtitle = string.Empty;
    private string? _badge;
    private string _automationName = string.Empty;

    internal ContactRowViewModel(ContactSummary summary)
    {
        Key = summary.Key;
        Update(summary);
    }

    public ContactKey Key { get; }

    /// <summary>是手動建立的聯絡人；否則是往來擷取的位址。</summary>
    public bool IsManual => Key.IsManual;

    /// <summary>顯示名稱，沒有時是主要的位址。</summary>
    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    /// <summary>有名稱時是主要的位址（有多個位址時加上其餘的數量）；沒有名稱時是空的。</summary>
    public string Subtitle
    {
        get => _subtitle;
        private set => SetProperty(ref _subtitle, value);
    }

    /// <summary>往來擷取的位址標示「往來擷取」，被隱藏時是「已隱藏」；手動聯絡人沒有標示。</summary>
    public string? Badge
    {
        get => _badge;
        private set => SetProperty(ref _badge, value);
    }

    /// <summary>輔助名稱：名稱、位址與標示。</summary>
    public string AutomationName
    {
        get => _automationName;
        private set => SetProperty(ref _automationName, value);
    }

    internal void Update(ContactSummary summary)
    {
        Title = summary.Title;
        string more = summary.Addresses.Count > 1 ? " +" + (summary.Addresses.Count - 1).ToString(CultureInfo.CurrentCulture) : string.Empty;
        Subtitle = string.IsNullOrWhiteSpace(summary.DisplayName) ? more.TrimStart() : summary.PrimaryAddress + more;
        Badge = summary.IsHidden ? ContactsStrings.Get("Row.Hidden") : summary.Key.IsManual ? null : ContactsStrings.Get("Row.Harvested");
        AutomationName = string.Join(", ", new[] { Title, Subtitle, Badge }.Where(part => !string.IsNullOrWhiteSpace(part)));
    }
}

/// <summary>近期往來的一個討論串。</summary>
public sealed class ContactThreadViewModel
{
    internal ContactThreadViewModel(ThreadSummary thread, TimeZoneInfo zone, Action<ThreadId>? open)
    {
        Id = thread.Id;
        Subject = string.IsNullOrWhiteSpace(thread.Subject) ? ContactsStrings.Get("Detail.NoSubject") : thread.Subject;
        Time = TimeZoneInfo.ConvertTime(thread.LastActivity, zone).ToString("d", CultureInfo.CurrentCulture);
        AutomationName = ContactsStrings.Format("Detail.ThreadName", Subject, Time);
        OpenCommand = new RelayCommand(() => open?.Invoke(Id), () => open is not null);
    }

    public ThreadId Id { get; }

    public string Subject { get; }

    /// <summary>最後一封郵件的日期（本機時區）。</summary>
    public string Time { get; }

    public string AutomationName { get; }

    /// <summary>開啟這個討論串；外殼沒有提供開啟的方式時不可用。</summary>
    public IRelayCommand OpenCommand { get; }
}

/// <summary>選取一位聯絡人時的詳情：欄位、往來的帳號與次數、近期往來的討論串。每次讀取建立新的實例。</summary>
public sealed class ContactDetailViewModel
{
    internal ContactDetailViewModel(ContactDetails details, TimeZoneInfo zone, Action<ThreadId>? openThread)
    {
        Details = details;
        ContactSummary summary = details.Summary;
        Title = summary.Title;
        IsManual = summary.Key.IsManual;
        IsHidden = summary.IsHidden;
        SourceText = ContactsStrings.Get(IsManual ? "Detail.Manual" : "Detail.Harvested");
        HiddenNotice = IsHidden ? ContactsStrings.Get("Detail.HiddenNotice") : null;
        Addresses = summary.Addresses;
        ContactFields? fields = details.Contact?.Fields;
        Phones = fields?.PhoneNumbers ?? [];
        Company = NullIfEmpty(fields?.Company);
        JobTitle = NullIfEmpty(fields?.JobTitle);
        Note = NullIfEmpty(fields?.Note);
        bool severalAddresses = details.Interactions.Select(interaction => interaction.Address).Distinct(StringComparer.Ordinal).Count() > 1;
        Interactions = [.. details.Interactions.Select(interaction => ContactsStrings.Format(
            severalAddresses ? "Detail.InteractionWithAddress" : "Detail.Interaction",
            interaction.AccountName,
            interaction.SentCount,
            interaction.ReceivedCount,
            TimeZoneInfo.ConvertTime(interaction.LastSeenAt, zone).ToString("d", CultureInfo.CurrentCulture),
            interaction.Address))];
        Threads = [.. details.RecentThreads.Select(thread => new ContactThreadViewModel(thread, zone, openThread))];
    }

    /// <summary>讀到的詳情。</summary>
    public ContactDetails Details { get; }

    public ContactKey Key => Details.Summary.Key;

    public string Title { get; }

    /// <summary>手動建立的聯絡人：可以編輯與刪除。</summary>
    public bool IsManual { get; }

    /// <summary>往來擷取的位址已被隱藏。</summary>
    public bool IsHidden { get; }

    /// <summary>往來擷取而且沒有被隱藏的位址：可以隱藏。</summary>
    public bool CanHide => !IsManual && !IsHidden;

    /// <summary>「手動建立的聯絡人」或「從往來的郵件擷取，唯讀」。</summary>
    public string SourceText { get; }

    /// <summary>隱藏的位址的說明；沒有隱藏時為 <see langword="null"/>。</summary>
    public string? HiddenNotice { get; }

    public IReadOnlyList<string> Addresses { get; }

    public IReadOnlyList<string> Phones { get; }

    public string? Company { get; }

    public string? JobTitle { get; }

    public string? Note { get; }

    /// <summary>每個帳號（與位址）的往來次數與最後往來的日期。</summary>
    public IReadOnlyList<string> Interactions { get; }

    public IReadOnlyList<ContactThreadViewModel> Threads { get; }

    public string AddressesTitle { get; } = ContactsStrings.Get("Detail.Addresses");

    public string PhonesTitle { get; } = ContactsStrings.Get("Detail.Phones");

    public string CompanyTitle { get; } = ContactsStrings.Get("Detail.Company");

    public string JobTitleTitle { get; } = ContactsStrings.Get("Detail.JobTitle");

    public string NoteTitle { get; } = ContactsStrings.Get("Detail.Note");

    public string InteractionsTitle { get; } = ContactsStrings.Get("Detail.Interactions");

    public string NoInteractionsText { get; } = ContactsStrings.Get("Detail.NoInteractions");

    public string ThreadsTitle { get; } = ContactsStrings.Get("Detail.Threads");

    public string NoThreadsText { get; } = ContactsStrings.Get("Detail.NoThreads");

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

/// <summary>
/// 新增或編輯手動聯絡人的表單。位址與電話各是一段多行的文字（位址也可以用逗號或分號分隔），儲存時轉成清單；
/// 與開啟表單時的欄位（保存的形式）不同時有未儲存的變更。
/// </summary>
public sealed class ContactEditorViewModel : ObservableObject
{
    private static readonly char[] AddressSeparators = ['\n', ',', ';'];

    private readonly ContactFields _original;
    private string _displayName;
    private string _emailAddresses;
    private string _phoneNumbers;
    private string _company;
    private string _jobTitle;
    private string _note;
    private IReadOnlyList<string> _problems = [];

    internal ContactEditorViewModel(ContactId? contact, ContactFields original, IAsyncRelayCommand save, IAsyncRelayCommand cancel)
    {
        Contact = contact;
        _original = original.Normalize();
        _displayName = original.DisplayName;
        _emailAddresses = string.Join(Environment.NewLine, original.EmailAddresses);
        _phoneNumbers = string.Join(Environment.NewLine, original.PhoneNumbers);
        _company = original.Company;
        _jobTitle = original.JobTitle;
        _note = original.Note.Replace("\n", Environment.NewLine, StringComparison.Ordinal);
        SaveCommand = save;
        CancelCommand = cancel;
        Heading = ContactsStrings.Get(contact is null ? "Editor.NewTitle" : "Editor.EditTitle");
    }

    /// <summary>編輯中的聯絡人；新增時為 <see langword="null"/>。</summary>
    public ContactId? Contact { get; }

    public bool IsNew => Contact is null;

    public string Heading { get; }

    public string DisplayName
    {
        get => _displayName;
        set => Change(ref _displayName, value);
    }

    /// <summary>電子郵件位址，每行一個（也接受逗號與分號），第一個是主要的。</summary>
    public string EmailAddresses
    {
        get => _emailAddresses;
        set => Change(ref _emailAddresses, value);
    }

    /// <summary>電話，每行一個。</summary>
    public string PhoneNumbers
    {
        get => _phoneNumbers;
        set => Change(ref _phoneNumbers, value);
    }

    public string Company
    {
        get => _company;
        set => Change(ref _company, value);
    }

    public string JobTitle
    {
        get => _jobTitle;
        set => Change(ref _jobTitle, value);
    }

    public string Note
    {
        get => _note;
        set => Change(ref _note, value);
    }

    /// <summary>目前輸入的欄位。</summary>
    public ContactFields Fields => new()
    {
        DisplayName = DisplayName,
        EmailAddresses = Split(EmailAddresses, AddressSeparators),
        PhoneNumbers = Split(PhoneNumbers, ['\n']),
        Company = Company,
        JobTitle = JobTitle,
        Note = Note,
    };

    /// <summary>與開啟表單時的欄位（保存的形式）不同。</summary>
    public bool IsDirty => !Fields.Normalize().Equals(_original);

    /// <summary>上一次儲存時不能保存的原因（在地化的文字）；沒有時是空的。</summary>
    public IReadOnlyList<string> Problems
    {
        get => _problems;
        private set
        {
            if (SetProperty(ref _problems, value))
            {
                OnPropertyChanged(nameof(ProblemText));
            }
        }
    }

    /// <summary>不能保存的原因，每個一行；沒有時為 <see langword="null"/>。</summary>
    public string? ProblemText => Problems.Count == 0 ? null : string.Join(Environment.NewLine, Problems);

    public IAsyncRelayCommand SaveCommand { get; }

    public IAsyncRelayCommand CancelCommand { get; }

    public string DisplayNameLabel { get; } = ContactsStrings.Get("Editor.DisplayName");

    public string AddressesLabel { get; } = ContactsStrings.Get("Editor.Addresses");

    public string PhonesLabel { get; } = ContactsStrings.Get("Editor.Phones");

    public string CompanyLabel { get; } = ContactsStrings.Get("Editor.Company");

    public string JobTitleLabel { get; } = ContactsStrings.Get("Editor.JobTitle");

    public string NoteLabel { get; } = ContactsStrings.Get("Editor.Note");

    public string SaveLabel { get; } = ContactsStrings.Get("Editor.Save");

    public string CancelLabel { get; } = ContactsStrings.Get("Editor.Cancel");

    internal void ShowProblems(IEnumerable<ContactProblem> problems) =>
        Problems = [.. problems.Select(problem => problem.Kind == ContactProblemKind.NoAddress
            ? ContactsStrings.Get("Problem.NoAddress")
            : ContactsStrings.Format("Problem." + problem.Kind, problem.Address))];

    private static string[] Split(string text, char[] separators) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split(separators, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private void Change(ref string field, string value, [CallerMemberName] string? propertyName = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (SetProperty(ref field, value, propertyName))
        {
            OnPropertyChanged(nameof(IsDirty));
        }
    }
}
