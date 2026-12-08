using System.Globalization;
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

/// <summary>通訊錄與群組窗格的項目種類。</summary>
public enum ContactSourceKind
{
    /// <summary>所有通訊錄的聯絡人。</summary>
    All,

    /// <summary>往來擷取的位址（不屬於任何通訊錄）。</summary>
    Harvested,

    /// <summary>一本通訊錄。</summary>
    AddressBook,

    /// <summary>通訊錄中的一個群組。</summary>
    Group,
}

/// <summary>
/// 通訊錄與群組窗格的一個項目：「所有聯絡人」、「往來擷取」、一本通訊錄（它的同步狀態）或一個群組。
/// 同一個項目在重新讀取之間沿用，選取與鍵盤焦點不會因為更新而遺失。
/// </summary>
public sealed class ContactSourceViewModel : ObservableObject
{
    private string _title = string.Empty;
    private string? _caption;
    private string _automationName = string.Empty;

    internal ContactSourceViewModel(ContactSourceKind kind, AddressBookId? addressBook, ContactGroupId? group)
    {
        Kind = kind;
        AddressBookId = addressBook;
        GroupId = group;
    }

    public ContactSourceKind Kind { get; }

    /// <summary>通訊錄（通訊錄與群組的項目）；其他為 <see langword="null"/>。</summary>
    public AddressBookId? AddressBookId { get; }

    /// <summary>群組；其他為 <see langword="null"/>。</summary>
    public ContactGroupId? GroupId { get; }

    /// <summary>通訊錄或群組所屬的通訊錄的紀錄；「所有聯絡人」與「往來擷取」為 <see langword="null"/>。</summary>
    public AddressBook? Book { get; internal set; }

    /// <summary>群組的紀錄；其他為 <see langword="null"/>。</summary>
    public ContactGroup? Group { get; internal set; }

    /// <summary>群組縮排一層。</summary>
    public bool IsGroup => Kind == ContactSourceKind.Group;

    public string Title
    {
        get => _title;
        internal set => SetProperty(ref _title, value);
    }

    /// <summary>通訊錄的帳號與同步狀態、群組的成員數；沒有時為 <see langword="null"/>。</summary>
    public string? Caption
    {
        get => _caption;
        internal set => SetProperty(ref _caption, value);
    }

    public string AutomationName
    {
        get => _automationName;
        internal set => SetProperty(ref _automationName, value);
    }

    internal (ContactSourceKind, long, long) Identity => (Kind, AddressBookId?.Value ?? 0, GroupId?.Value ?? 0);

    internal void Describe(string title, string? caption)
    {
        Title = title;
        Caption = caption;
        AutomationName = caption is null ? title : ContactsStrings.Format("Source.Name", title, caption);
    }
}

/// <summary>聯絡人清單的一列：通訊錄中的聯絡人，或往來擷取的位址。同一個項目的列在重新讀取之間沿用。</summary>
public sealed class ContactRowViewModel : ObservableObject
{
    private string _title = string.Empty;
    private string _subtitle = string.Empty;
    private string? _badge;
    private string _automationName = string.Empty;

    internal ContactRowViewModel(ContactKey key)
    {
        Key = key;
    }

    /// <summary>通訊錄中的聯絡人以識別碼；往來擷取的位址以位址。</summary>
    public ContactKey Key { get; }

    /// <summary>是往來擷取的位址；否則是通訊錄中的聯絡人。</summary>
    public bool IsHarvested => !Key.IsManual;

    /// <summary>聯絡人（往來擷取的位址為 <see langword="null"/>）。</summary>
    public ContactEntry? Entry { get; private set; }

    /// <summary>往來擷取的列（聯絡人為 <see langword="null"/>）。</summary>
    public ContactSummary? Summary { get; private set; }

    /// <summary>顯示的名稱。</summary>
    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    /// <summary>主要的位址（有多個位址時加上其餘的數量）；沒有位址時是第一個電話。</summary>
    public string Subtitle
    {
        get => _subtitle;
        private set => SetProperty(ref _subtitle, value);
    }

    /// <summary>通訊錄的名稱（「所有聯絡人」中）、「尚未同步」、「無法解讀」或往來擷取的標示；沒有時為 <see langword="null"/>。</summary>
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

    internal void Update(ContactEntry entry, string? addressBookName)
    {
        Entry = entry;
        Title = ContactText.TitleOf(entry);
        string more = entry.Card.Emails.Count > 1 ? " +" + (entry.Card.Emails.Count - 1).ToString(CultureInfo.CurrentCulture) : string.Empty;
        Subtitle = entry.Card.Emails.Count > 0 ? entry.PrimaryAddress + more : entry.Card.Phones.Count > 0 ? entry.Card.Phones[0].Number : string.Empty;
        List<string> badges = [];
        if (addressBookName is not null)
        {
            badges.Add(addressBookName);
        }

        if (entry.ReadOnly is ContactReadOnlyReason.Unreadable)
        {
            badges.Add(ContactsStrings.Get("Row.Unreadable"));
        }

        if (entry.HasPendingChanges)
        {
            badges.Add(ContactsStrings.Get("Row.Pending"));
        }

        Badge = badges.Count == 0 ? null : string.Join(ContactsStrings.Get("Separator"), badges);
        Describe();
    }

    internal void Update(ContactSummary summary)
    {
        Summary = summary;
        Title = summary.Title;
        string more = summary.Addresses.Count > 1 ? " +" + (summary.Addresses.Count - 1).ToString(CultureInfo.CurrentCulture) : string.Empty;
        Subtitle = string.IsNullOrWhiteSpace(summary.DisplayName) ? more.TrimStart() : summary.PrimaryAddress + more;
        Badge = ContactsStrings.Get(summary.IsHidden ? "Row.Hidden" : "Row.Harvested");
        Describe();
    }

    private void Describe() =>
        AutomationName = string.Join(", ", new[] { Title, Subtitle, Badge }.Where(part => !string.IsNullOrWhiteSpace(part)));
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

    public override string ToString() => AutomationName;
}

/// <summary>詳情中的一個欄位：名稱與值（值可以有多行）。</summary>
/// <param name="Label">欄位的名稱，例如「電話（行動）」。</param>
/// <param name="Value">值。</param>
public sealed record ContactFieldRow(string Label, string Value)
{
    /// <summary>輔助名稱：名稱與值。</summary>
    public string AutomationName => ContactsStrings.Format("Detail.FieldName", Label, Value);

    public override string ToString() => AutomationName;
}

/// <summary>選取一個項目時的詳情：欄位、來源、唯讀與尚未同步的說明、群組、往來與近期往來的討論串。每次讀取建立新的實例。</summary>
public sealed class ContactDetailViewModel
{
    /// <summary>通訊錄中的聯絡人。</summary>
    internal ContactDetailViewModel(
        ContactEntry entry,
        AddressBook book,
        string addressBookName,
        string? accountName,
        IReadOnlyList<string> groups,
        ContactActivity activity,
        TimeZoneInfo zone,
        Action<ThreadId>? openThread)
    {
        Entry = entry;
        Book = book;
        Key = ContactKey.Manual(entry.Id);
        Title = ContactText.TitleOf(entry);
        SourceText = accountName is null
            ? ContactsStrings.Format("Detail.Source", addressBookName)
            : ContactsStrings.Format("Detail.SourceWithAccount", addressBookName, accountName);
        ReadOnlyNotice = entry.ReadOnly switch
        {
            ContactReadOnlyReason.Unreadable => ContactsStrings.Get("Detail.Unreadable"),
            ContactReadOnlyReason.UnsupportedVersion => ContactsStrings.Get("Detail.UnsupportedVersion"),
            _ when book.ReadOnly == AddressBookReadOnlyReason.AccountDisabled => ContactsStrings.Get("Detail.AccountDisabled"),
            _ when book.IsReadOnly => ContactsStrings.Get("Detail.ReadOnlyBook"),
            _ => null,
        };
        PendingNotice = entry.HasPendingChanges ? ContactsStrings.Get("Detail.Pending") : null;
        Addresses = [.. entry.Card.Emails.Select(email => email.Address).Where(address => address.Trim().Length > 0)];
        Fields = ContactText.FieldsOf(entry.Card);
        GroupsText = groups.Count == 0 ? null : string.Join(ContactsStrings.Get("Separator"), groups);
        Interactions = InteractionsOf(activity.Interactions, zone);
        Threads = [.. activity.RecentThreads.Select(thread => new ContactThreadViewModel(thread, zone, openThread))];
    }

    /// <summary>往來擷取的位址。</summary>
    internal ContactDetailViewModel(ContactDetails details, TimeZoneInfo zone, Action<ThreadId>? openThread)
    {
        Harvested = details.Summary;
        Key = details.Summary.Key;
        Title = details.Summary.Title;
        IsHidden = details.Summary.IsHidden;
        SourceText = ContactsStrings.Get("Detail.Harvested");
        HiddenNotice = IsHidden ? ContactsStrings.Get("Detail.HiddenNotice") : null;
        Addresses = details.Summary.Addresses;
        Fields = [.. Addresses.Select(address => new ContactFieldRow(ContactsStrings.Get("Detail.Addresses"), address))];
        Interactions = InteractionsOf(details.Interactions, zone);
        Threads = [.. details.RecentThreads.Select(thread => new ContactThreadViewModel(thread, zone, openThread))];
    }

    public ContactKey Key { get; }

    /// <summary>通訊錄中的聯絡人；往來擷取的位址為 <see langword="null"/>。</summary>
    public ContactEntry? Entry { get; }

    /// <summary>聯絡人所在的通訊錄；往來擷取的位址為 <see langword="null"/>。</summary>
    public AddressBook? Book { get; }

    /// <summary>往來擷取的那一列；聯絡人為 <see langword="null"/>。</summary>
    public ContactSummary? Harvested { get; }

    public bool IsHarvested => Harvested is not null;

    /// <summary>往來擷取的位址已被隱藏。</summary>
    public bool IsHidden { get; }

    public string Title { get; }

    /// <summary>來源：通訊錄與帳號，或「從往來的郵件擷取，唯讀」。</summary>
    public string SourceText { get; }

    /// <summary>不能修改的原因（唯讀的通訊錄、停用的帳號、無法解讀或 vCard 2.1）；可以修改時為 <see langword="null"/>。</summary>
    public string? ReadOnlyNotice { get; }

    /// <summary>有還沒送到伺服器的變更時的「尚未同步」；沒有時為 <see langword="null"/>。</summary>
    public string? PendingNotice { get; }

    /// <summary>隱藏的位址的說明；沒有隱藏時為 <see langword="null"/>。</summary>
    public string? HiddenNotice { get; }

    /// <summary>電子郵件位址（搜尋往來的郵件用）。</summary>
    public IReadOnlyList<string> Addresses { get; }

    /// <summary>有值的欄位，依欄位的順序。</summary>
    public IReadOnlyList<ContactFieldRow> Fields { get; }

    /// <summary>所屬的群組；沒有時為 <see langword="null"/>。</summary>
    public string? GroupsText { get; }

    /// <summary>每個帳號（與位址）的往來次數與最後往來的日期。</summary>
    public IReadOnlyList<string> Interactions { get; }

    public IReadOnlyList<ContactThreadViewModel> Threads { get; }

    public string FieldsTitle { get; } = ContactsStrings.Get("Detail.Fields");

    public string GroupsTitle { get; } = ContactsStrings.Get("Detail.Groups");

    public string InteractionsTitle { get; } = ContactsStrings.Get("Detail.Interactions");

    public string NoInteractionsText { get; } = ContactsStrings.Get("Detail.NoInteractions");

    public string ThreadsTitle { get; } = ContactsStrings.Get("Detail.Threads");

    public string NoThreadsText { get; } = ContactsStrings.Get("Detail.NoThreads");

    private static IReadOnlyList<string> InteractionsOf(IReadOnlyList<ContactInteraction> interactions, TimeZoneInfo zone)
    {
        bool severalAddresses = interactions.Select(interaction => interaction.Address).Distinct(StringComparer.Ordinal).Count() > 1;
        return [.. interactions.Select(interaction => ContactsStrings.Format(
            severalAddresses ? "Detail.InteractionWithAddress" : "Detail.Interaction",
            interaction.AccountName,
            interaction.SentCount,
            interaction.ReceivedCount,
            TimeZoneInfo.ConvertTime(interaction.LastSeenAt, zone).ToString("d", CultureInfo.CurrentCulture),
            interaction.Address))];
    }
}

/// <summary>聯絡人的顯示文字：名稱、欄位與種類。</summary>
internal static class ContactText
{
    /// <summary>顯示的名稱：顯示名稱或推導的名稱；都沒有時是「（沒有名稱）」。</summary>
    public static string TitleOf(ContactEntry entry)
    {
        string name = entry.Card.ResolveDisplayName(CultureInfo.CurrentUICulture);
        return name.Length > 0 ? name : ContactsStrings.Get("Row.NoName");
    }

    /// <summary>「這台電腦」依介面語言，其他是伺服器提供的名稱。</summary>
    public static string NameOf(AddressBook book) =>
        book.Id.IsThisComputer ? ContactsStrings.Get("Book.ThisComputer") : book.Name.Trim().Length > 0 ? book.Name : ContactsStrings.Get("Book.Unnamed");

    public static IReadOnlyList<ContactFieldRow> FieldsOf(ContactCard card)
    {
        List<ContactFieldRow> rows = [];
        void Add(string key, string value)
        {
            if (value.Trim().Length > 0)
            {
                rows.Add(new ContactFieldRow(ContactsStrings.Get(key), value.Trim()));
            }
        }

        Add("Detail.Prefix", card.Name.Prefix);
        Add("Detail.Given", card.Name.Given);
        Add("Detail.Middle", card.Name.Middle);
        Add("Detail.Family", card.Name.Family);
        Add("Detail.Suffix", card.Name.Suffix);
        Add("Detail.Nickname", card.Nickname);
        foreach (ContactEmail email in card.Emails.Where(email => email.Address.Trim().Length > 0))
        {
            rows.Add(new ContactFieldRow(WithKind("Detail.Addresses", email.Kind == ContactEmailKind.Other ? null : "EmailKind." + email.Kind), email.Address.Trim()));
        }

        foreach (ContactPhone phone in card.Phones.Where(phone => phone.Number.Trim().Length > 0))
        {
            rows.Add(new ContactFieldRow(WithKind("Detail.Phones", phone.Kind == ContactPhoneKind.Other ? null : "PhoneKind." + phone.Kind), phone.Number.Trim()));
        }

        foreach (ContactPostalAddress address in card.Addresses.Where(address => !address.IsEmpty))
        {
            string text = string.Join(
                "\n",
                new[] { address.Street, string.Join(' ', new[] { address.PostalCode, address.City, address.Region }.Where(part => part.Trim().Length > 0)), address.Country }
                    .Where(line => line.Trim().Length > 0));
            rows.Add(new ContactFieldRow(WithKind("Detail.Address", address.Kind == ContactAddressKind.Other ? null : "AddressKind." + address.Kind), text));
        }

        foreach (string url in card.Urls.Where(url => url.Trim().Length > 0))
        {
            Add("Detail.Url", url);
        }

        Add("Detail.Company", card.Organization);
        Add("Detail.Department", card.Department);
        Add("Detail.JobTitle", card.JobTitle);
        if (card.Birthday is { } birthday)
        {
            string value = birthday.Year is { } year
                ? new DateOnly(year, birthday.Month, birthday.Day).ToString("D", CultureInfo.CurrentCulture)
                : new DateOnly(2000, birthday.Month, birthday.Day).ToString(CultureInfo.CurrentCulture.DateTimeFormat.MonthDayPattern, CultureInfo.CurrentCulture);
            rows.Add(new ContactFieldRow(ContactsStrings.Get("Detail.Birthday"), value));
        }

        Add("Detail.Note", card.Note);
        return rows;
    }

    private static string WithKind(string fieldKey, string? kindKey) =>
        kindKey is null ? ContactsStrings.Get(fieldKey) : ContactsStrings.Format("Detail.WithKind", ContactsStrings.Get(fieldKey), ContactsStrings.Get(kindKey));
}
