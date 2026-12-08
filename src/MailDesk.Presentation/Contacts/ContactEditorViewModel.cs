using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Contacts;

namespace MailDesk.Presentation.Contacts;

/// <summary>種類的一個選項（電子郵件、電話或地址的種類）。</summary>
/// <param name="Kind">種類的列舉成員名稱，例如 <c>Mobile</c>。</param>
/// <param name="Label">顯示的文字。</param>
public sealed record ContactKindChoice(string Kind, string Label)
{
    public override string ToString() => Label;
}

/// <summary>新增聯絡人時可以選擇的一本通訊錄。</summary>
/// <param name="Book">通訊錄。</param>
/// <param name="Name">顯示的名稱（「這台電腦」依介面語言）。</param>
public sealed record AddressBookChoice(AddressBook Book, string Name)
{
    public AddressBookId Id => Book.Id;

    public override string ToString() => Name;
}

/// <summary>表單中一個可以有多個值的欄位的一列（電子郵件、電話或網址）：值與種類，以及移除這一列。</summary>
public sealed class ContactValueRow : ObservableObject
{
    private readonly Action _changed;
    private string _value;
    private ContactKindChoice? _kind;

    internal ContactValueRow(string value, ContactKindChoice? kind, IReadOnlyList<ContactKindChoice> kinds, string name, Action changed, Action<ContactValueRow> remove)
    {
        _value = value;
        _kind = kind;
        Kinds = kinds;
        Name = name;
        _changed = changed;
        RemoveCommand = new RelayCommand(() => remove(this));
        RemoveName = ContactsStrings.Format("Editor.RemoveName", name);
        KindName = ContactsStrings.Format("Editor.KindName", name);
    }

    public string Value
    {
        get => _value;
        set
        {
            if (SetProperty(ref _value, value ?? string.Empty))
            {
                _changed();
            }
        }
    }

    /// <summary>可以選擇的種類；網址沒有種類時是空的。</summary>
    public IReadOnlyList<ContactKindChoice> Kinds { get; }

    public bool HasKinds => Kinds.Count > 0;

    public ContactKindChoice? Kind
    {
        get => _kind;
        set
        {
            if (value is not null && SetProperty(ref _kind, value))
            {
                _changed();
            }
        }
    }

    /// <summary>值的輔助名稱，例如「電子郵件」。</summary>
    public string Name { get; }

    public string KindName { get; }

    public string RemoveName { get; }

    public string RemoveLabel { get; } = ContactsStrings.Get("Editor.Remove");

    public IRelayCommand RemoveCommand { get; }
}

/// <summary>表單中的一個地址：街道、城市、州或省、郵遞區號、國家與種類。</summary>
public sealed class ContactPostalRow : ObservableObject
{
    private readonly Action _changed;
    private string _street;
    private string _city;
    private string _region;
    private string _postalCode;
    private string _country;
    private ContactKindChoice? _kind;

    internal ContactPostalRow(ContactPostalAddress address, IReadOnlyList<ContactKindChoice> kinds, Action changed, Action<ContactPostalRow> remove)
    {
        _street = address.Street.Replace("\n", Environment.NewLine, StringComparison.Ordinal);
        _city = address.City;
        _region = address.Region;
        _postalCode = address.PostalCode;
        _country = address.Country;
        Kinds = kinds;
        _kind = kinds.FirstOrDefault(choice => choice.Kind == address.Kind.ToString()) ?? kinds[0];
        _changed = changed;
        RemoveCommand = new RelayCommand(() => remove(this));
    }

    public string Street { get => _street; set => Change(ref _street, value); }

    public string City { get => _city; set => Change(ref _city, value); }

    public string Region { get => _region; set => Change(ref _region, value); }

    public string PostalCode { get => _postalCode; set => Change(ref _postalCode, value); }

    public string Country { get => _country; set => Change(ref _country, value); }

    public IReadOnlyList<ContactKindChoice> Kinds { get; }

    public ContactKindChoice? Kind
    {
        get => _kind;
        set
        {
            if (value is not null && SetProperty(ref _kind, value))
            {
                _changed();
            }
        }
    }

    public string StreetLabel { get; } = ContactsStrings.Get("Editor.Street");

    public string CityLabel { get; } = ContactsStrings.Get("Editor.City");

    public string RegionLabel { get; } = ContactsStrings.Get("Editor.Region");

    public string PostalCodeLabel { get; } = ContactsStrings.Get("Editor.PostalCode");

    public string CountryLabel { get; } = ContactsStrings.Get("Editor.Country");

    public string KindName { get; } = ContactsStrings.Format("Editor.KindName", ContactsStrings.Get("Detail.Address"));

    public string RemoveLabel { get; } = ContactsStrings.Get("Editor.Remove");

    public string RemoveName { get; } = ContactsStrings.Format("Editor.RemoveName", ContactsStrings.Get("Detail.Address"));

    public IRelayCommand RemoveCommand { get; }

    internal ContactPostalAddress ToAddress() => new()
    {
        Street = Street,
        City = City,
        Region = Region,
        PostalCode = PostalCode,
        Country = Country,
        Kind = Enum.Parse<ContactAddressKind>(Kind?.Kind ?? nameof(ContactAddressKind.Other)),
    };

    private void Change(ref string field, string value, [CallerMemberName] string? propertyName = null)
    {
        if (SetProperty(ref field, value ?? string.Empty, propertyName))
        {
            _changed();
        }
    }
}

/// <summary>
/// 新增或編輯聯絡人的表單：16 個欄位依通訊錄的能力描述提供（不支援的欄位不出現、達到數量上限時不能再新增一列）。
/// 儲存的欄位以開啟表單時的欄位為底，只換上表單提供的欄位，所以表單沒有的內容（例如相片）不會被當作刪除。
/// </summary>
/// <remarks>
/// 新增時可以選擇通訊錄（預設是上次使用的可寫入通訊錄）；換了通訊錄時依那一本的能力重新決定欄位與上限。
/// 與開啟表單時的欄位（保存的形式）不同時有未儲存的變更。
/// </remarks>
public sealed class ContactEditorViewModel : ObservableObject
{
    private readonly IReadOnlyList<ContactKindChoice> _emailKinds = Choices<ContactEmailKind>("EmailKind.");
    private readonly IReadOnlyList<ContactKindChoice> _phoneKinds = Choices<ContactPhoneKind>("PhoneKind.");
    private readonly IReadOnlyList<ContactKindChoice> _addressKinds = Choices<ContactAddressKind>("AddressKind.");
    private readonly ContactCard _original;
    private readonly ContactCard _normalizedOriginal;
    private readonly CultureInfo _culture;
    private AddressBookChoice _addressBook;
    private string _displayName;
    private string _prefix;
    private string _given;
    private string _middle;
    private string _family;
    private string _suffix;
    private string _nickname;
    private string _organization;
    private string _department;
    private string _jobTitle;
    private string _birthdayYear;
    private string _birthdayMonth;
    private string _birthdayDay;
    private string _note;
    private IReadOnlyList<string> _problems = [];

    internal ContactEditorViewModel(
        ContactId? contact,
        ContactCard original,
        AddressBookChoice addressBook,
        IReadOnlyList<AddressBookChoice> choices,
        IAsyncRelayCommand save,
        IAsyncRelayCommand cancel)
    {
        Contact = contact;
        _original = original;
        _normalizedOriginal = original.Normalize();
        _culture = CultureInfo.CurrentUICulture;
        _addressBook = addressBook;
        AddressBookChoices = choices;
        _displayName = original.DisplayName;
        _prefix = original.Name.Prefix;
        _given = original.Name.Given;
        _middle = original.Name.Middle;
        _family = original.Name.Family;
        _suffix = original.Name.Suffix;
        _nickname = original.Nickname;
        _organization = original.Organization;
        _department = original.Department;
        _jobTitle = original.JobTitle;
        _birthdayYear = original.Birthday?.Year?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        _birthdayMonth = original.Birthday?.Month.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        _birthdayDay = original.Birthday?.Day.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        _note = original.Note.Replace("\n", Environment.NewLine, StringComparison.Ordinal);
        foreach (ContactEmail email in original.Emails)
        {
            Emails.Add(EmailRow(email.Address, email.Kind.ToString()));
        }

        foreach (ContactPhone phone in original.Phones)
        {
            Phones.Add(PhoneRow(phone.Number, phone.Kind.ToString()));
        }

        foreach (ContactPostalAddress address in original.Addresses)
        {
            Addresses.Add(new ContactPostalRow(address, _addressKinds, Changed, RemoveAddress));
        }

        foreach (string url in original.Urls)
        {
            Urls.Add(UrlRow(url));
        }

        // 新的聯絡人先有一個空白的電子郵件列，不必先按「新增電子郵件」
        if (contact is null && Emails.Count == 0)
        {
            Emails.Add(EmailRow(string.Empty, nameof(ContactEmailKind.Other)));
        }

        SaveCommand = save;
        CancelCommand = cancel;
        AddEmailCommand = new RelayCommand(() => Add(Emails, EmailRow(string.Empty, nameof(ContactEmailKind.Other))), () => CanAdd(ContactCardFields.Emails, Emails.Count));
        AddPhoneCommand = new RelayCommand(() => Add(Phones, PhoneRow(string.Empty, nameof(ContactPhoneKind.Other))), () => CanAdd(ContactCardFields.Phones, Phones.Count));
        AddAddressCommand = new RelayCommand(
            () => Add(Addresses, new ContactPostalRow(new ContactPostalAddress(), _addressKinds, Changed, RemoveAddress)),
            () => CanAdd(ContactCardFields.Addresses, Addresses.Count));
        AddUrlCommand = new RelayCommand(() => Add(Urls, UrlRow(string.Empty)), () => CanAdd(ContactCardFields.Urls, Urls.Count));
        Heading = ContactsStrings.Get(contact is null ? "Editor.NewTitle" : "Editor.EditTitle");
    }

    /// <summary>編輯中的聯絡人；新增時為 <see langword="null"/>。</summary>
    public ContactId? Contact { get; }

    public bool IsNew => Contact is null;

    public string Heading { get; }

    /// <summary>新增時可以選擇的通訊錄（可寫入的）；編輯時只有聯絡人所在的那一本。</summary>
    public IReadOnlyList<AddressBookChoice> AddressBookChoices { get; }

    /// <summary>新增時可以選擇通訊錄（可寫入的不只一本）。</summary>
    public bool CanChooseAddressBook => IsNew && AddressBookChoices.Count > 1;

    /// <summary>聯絡人要存入（或所在）的通訊錄；新增時改變它會依那一本的能力重新決定欄位。</summary>
    public AddressBookChoice AddressBook
    {
        get => _addressBook;
        set
        {
            if (value is null || !IsNew || !SetProperty(ref _addressBook, value))
            {
                return;
            }

            OnPropertyChanged(nameof(SavesToThisComputer));
            OnPropertyChanged(nameof(DestinationNotice));
            foreach (string property in (string[])[nameof(ShowsName), nameof(ShowsNickname), nameof(ShowsEmails), nameof(ShowsPhones), nameof(ShowsAddresses), nameof(ShowsUrls),
                nameof(ShowsOrganization), nameof(ShowsDepartment), nameof(ShowsJobTitle), nameof(ShowsBirthday), nameof(ShowsNote)])
            {
                OnPropertyChanged(property);
            }

            NotifyLimits();
        }
    }

    /// <summary>存入「這台電腦」：至少要有一個合法的電子郵件位址。</summary>
    public bool SavesToThisComputer => _addressBook.Id.IsThisComputer;

    /// <summary>「只存在這台電腦」或「會寫回伺服器」的說明。</summary>
    public string DestinationNotice => ContactsStrings.Get(SavesToThisComputer ? "Editor.LocalNotice" : "Editor.SyncedNotice");

    private AddressBookCapabilities Capabilities => _addressBook.Book.Capabilities;

    public bool ShowsName => Supports(ContactCardFields.Name);

    public bool ShowsNickname => Supports(ContactCardFields.Nickname);

    public bool ShowsEmails => Supports(ContactCardFields.Emails);

    public bool ShowsPhones => Supports(ContactCardFields.Phones);

    public bool ShowsAddresses => Supports(ContactCardFields.Addresses);

    public bool ShowsUrls => Supports(ContactCardFields.Urls);

    public bool ShowsOrganization => Supports(ContactCardFields.Organization);

    public bool ShowsDepartment => Supports(ContactCardFields.Department);

    public bool ShowsJobTitle => Supports(ContactCardFields.JobTitle);

    public bool ShowsBirthday => Supports(ContactCardFields.Birthday);

    public bool ShowsNote => Supports(ContactCardFields.Note);

    public string DisplayName { get => _displayName; set => Change(ref _displayName, value); }

    public string Prefix { get => _prefix; set => Change(ref _prefix, value); }

    public string Given { get => _given; set => Change(ref _given, value); }

    public string Middle { get => _middle; set => Change(ref _middle, value); }

    public string Family { get => _family; set => Change(ref _family, value); }

    public string Suffix { get => _suffix; set => Change(ref _suffix, value); }

    public string Nickname { get => _nickname; set => Change(ref _nickname, value); }

    public string Organization { get => _organization; set => Change(ref _organization, value); }

    public string Department { get => _department; set => Change(ref _department, value); }

    public string JobTitle { get => _jobTitle; set => Change(ref _jobTitle, value); }

    /// <summary>生日的年份；可以空白（只知道月日）。</summary>
    public string BirthdayYear { get => _birthdayYear; set => Change(ref _birthdayYear, value); }

    public string BirthdayMonth { get => _birthdayMonth; set => Change(ref _birthdayMonth, value); }

    public string BirthdayDay { get => _birthdayDay; set => Change(ref _birthdayDay, value); }

    public string Note { get => _note; set => Change(ref _note, value); }

    public ObservableCollection<ContactValueRow> Emails { get; } = [];

    public ObservableCollection<ContactValueRow> Phones { get; } = [];

    public ObservableCollection<ContactPostalRow> Addresses { get; } = [];

    public ObservableCollection<ContactValueRow> Urls { get; } = [];

    public IRelayCommand AddEmailCommand { get; }

    public IRelayCommand AddPhoneCommand { get; }

    public IRelayCommand AddAddressCommand { get; }

    public IRelayCommand AddUrlCommand { get; }

    /// <summary>顯示名稱是空的時，清單與詳情顯示的名稱（由姓名、暱稱、公司或主要位址推導）；顯示名稱有值或推導不出名稱時為 <see langword="null"/>。</summary>
    public string? DerivedNameText
    {
        get
        {
            if (DisplayName.Trim().Length > 0)
            {
                return null;
            }

            string derived = Build(out _).ResolveDisplayName(_culture);
            return derived.Length == 0 ? null : ContactsStrings.Format("Editor.DerivedName", derived);
        }
    }

    /// <summary>目前輸入的欄位：開啟表單時的欄位換上表單提供的欄位；生日無法解讀時保留原本的生日。</summary>
    public ContactCard Card => Build(out _);

    /// <summary>與開啟表單時的欄位（保存的形式）不同；生日的輸入無法解讀時也算（原本的生日一定可以解讀）。</summary>
    public bool IsDirty => !Build(out bool birthdayValid).Normalize().Equals(_normalizedOriginal) || !birthdayValid;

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

    public string AddressBookLabel { get; } = ContactsStrings.Get("Editor.AddressBook");

    public string DisplayNameLabel { get; } = ContactsStrings.Get("Editor.DisplayName");

    public string NameTitle { get; } = ContactsStrings.Get("Editor.NameTitle");

    public string PrefixLabel { get; } = ContactsStrings.Get("Detail.Prefix");

    public string GivenLabel { get; } = ContactsStrings.Get("Detail.Given");

    public string MiddleLabel { get; } = ContactsStrings.Get("Detail.Middle");

    public string FamilyLabel { get; } = ContactsStrings.Get("Detail.Family");

    public string SuffixLabel { get; } = ContactsStrings.Get("Detail.Suffix");

    public string NicknameLabel { get; } = ContactsStrings.Get("Detail.Nickname");

    public string EmailsLabel { get; } = ContactsStrings.Get("Detail.Addresses");

    public string PhonesLabel { get; } = ContactsStrings.Get("Detail.Phones");

    public string AddressesLabel { get; } = ContactsStrings.Get("Detail.PostalAddresses");

    public string UrlsLabel { get; } = ContactsStrings.Get("Detail.Urls");

    public string AddEmailLabel { get; } = ContactsStrings.Get("Editor.AddEmail");

    public string AddPhoneLabel { get; } = ContactsStrings.Get("Editor.AddPhone");

    public string AddAddressLabel { get; } = ContactsStrings.Get("Editor.AddAddress");

    public string AddUrlLabel { get; } = ContactsStrings.Get("Editor.AddUrl");

    public string OrganizationLabel { get; } = ContactsStrings.Get("Detail.Company");

    public string DepartmentLabel { get; } = ContactsStrings.Get("Detail.Department");

    public string JobTitleLabel { get; } = ContactsStrings.Get("Detail.JobTitle");

    public string BirthdayTitle { get; } = ContactsStrings.Get("Detail.Birthday");

    public string BirthdayYearLabel { get; } = ContactsStrings.Get("Editor.BirthdayYear");

    public string BirthdayMonthLabel { get; } = ContactsStrings.Get("Editor.BirthdayMonth");

    public string BirthdayDayLabel { get; } = ContactsStrings.Get("Editor.BirthdayDay");

    public string NoteLabel { get; } = ContactsStrings.Get("Detail.Note");

    public string SaveLabel { get; } = ContactsStrings.Get("Editor.Save");

    public string CancelLabel { get; } = ContactsStrings.Get("Editor.Cancel");

    /// <summary>
    /// 檢查能不能保存：生日、能力描述的數量上限（含某一種類的上限），「這台電腦」另外檢查電子郵件位址。
    /// 不能保存時在表單上列出原因並傳回 <see langword="null"/>。
    /// </summary>
    internal ContactCard? Validate()
    {
        List<string> problems = [];
        ContactCard card = Build(out bool birthdayValid);
        if (!birthdayValid)
        {
            problems.Add(ContactsStrings.Get("Problem.Birthday"));
        }

        ContactCard normalized = card.Normalize();
        foreach (ContactFieldLimit limit in Capabilities.Limits)
        {
            int count = CountOf(normalized, limit);
            if (count > limit.Maximum)
            {
                string field = limit.Kind is { } kind ? KindLabel(limit.Field, kind) : FieldLabel(limit.Field);
                problems.Add(ContactsStrings.Format("Problem.Limit", field, limit.Maximum));
            }
        }

        if (SavesToThisComputer)
        {
            problems.AddRange(ContactValidation.Validate(normalized.ToFields()).Select(TextOf));
        }

        Problems = problems;
        return problems.Count == 0 ? card : null;
    }

    internal void ShowProblems(IEnumerable<ContactProblem> problems) => Problems = [.. problems.Select(TextOf)];

    internal void ShowProblem(string text) => Problems = [text];

    internal static string FieldLabel(ContactCardFields field) => ContactsStrings.Get("Field." + field);

    internal static string KindLabel(ContactCardFields field, string kind) => field switch
    {
        ContactCardFields.Phones => ContactsStrings.Format("Field.KindOf", ContactsStrings.Get("PhoneKind." + kind), FieldLabel(field)),
        ContactCardFields.Emails => ContactsStrings.Format("Field.KindOf", ContactsStrings.Get("EmailKind." + kind), FieldLabel(field)),
        ContactCardFields.Addresses => ContactsStrings.Format("Field.KindOf", ContactsStrings.Get("AddressKind." + kind), FieldLabel(field)),
        _ => FieldLabel(field),
    };

    private static string TextOf(ContactProblem problem) => problem.Kind == ContactProblemKind.NoAddress
        ? ContactsStrings.Get("Problem.NoAddress")
        : ContactsStrings.Format("Problem." + problem.Kind, problem.Address);

    private static int CountOf(ContactCard card, ContactFieldLimit limit) => limit.Field switch
    {
        ContactCardFields.Emails => card.Emails.Count(email => limit.Kind is null || email.Kind.ToString() == limit.Kind),
        ContactCardFields.Phones => card.Phones.Count(phone => limit.Kind is null || phone.Kind.ToString() == limit.Kind),
        ContactCardFields.Addresses => card.Addresses.Count(address => limit.Kind is null || address.Kind.ToString() == limit.Kind),
        ContactCardFields.Urls => card.Urls.Count,
        _ => 0,
    };

    private static IReadOnlyList<ContactKindChoice> Choices<T>(string prefix)
        where T : struct, Enum =>
        [.. Enum.GetNames<T>().Select(name => new ContactKindChoice(name, ContactsStrings.Get(prefix + name)))];

    private bool Supports(ContactCardFields field) => (Capabilities.Unsupported & field) == 0;

    private bool CanAdd(ContactCardFields field, int count) =>
        Supports(field) && Capabilities.Limits.Where(limit => limit.Field == field && limit.Kind is null).All(limit => count < limit.Maximum);

    private ContactValueRow EmailRow(string value, string kind) =>
        new(value, _emailKinds.FirstOrDefault(choice => choice.Kind == kind) ?? _emailKinds[0], _emailKinds, EmailsLabel, Changed, row => Remove(Emails, row));

    private ContactValueRow PhoneRow(string value, string kind) =>
        new(value, _phoneKinds.FirstOrDefault(choice => choice.Kind == kind) ?? _phoneKinds[0], _phoneKinds, PhonesLabel, Changed, row => Remove(Phones, row));

    private ContactValueRow UrlRow(string value) => new(value, null, [], UrlsLabel, Changed, row => Remove(Urls, row));

    private void Add<T>(ObservableCollection<T> rows, T row)
    {
        rows.Add(row);
        Changed();
    }

    private void Remove<T>(ObservableCollection<T> rows, T row)
    {
        rows.Remove(row);
        Changed();
    }

    private void RemoveAddress(ContactPostalRow row) => Remove(Addresses, row);

    private void Changed()
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(DerivedNameText));
        NotifyLimits();
    }

    private void NotifyLimits()
    {
        AddEmailCommand?.NotifyCanExecuteChanged();
        AddPhoneCommand?.NotifyCanExecuteChanged();
        AddAddressCommand?.NotifyCanExecuteChanged();
        AddUrlCommand?.NotifyCanExecuteChanged();
    }

    private void Change(ref string field, string value, [CallerMemberName] string? propertyName = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (SetProperty(ref field, value, propertyName))
        {
            Changed();
        }
    }

    /// <summary>以表單的值換上開啟表單時的欄位；不支援的欄位保留原本的值。生日無法解讀時保留原本的生日並回報。</summary>
    private ContactCard Build(out bool birthdayValid)
    {
        birthdayValid = TryParseBirthday(out ContactBirthday? birthday);
        ContactCard edited = _original with
        {
            DisplayName = DisplayName,
            Name = new ContactName { Prefix = Prefix, Given = Given, Middle = Middle, Family = Family, Suffix = Suffix },
            Nickname = Nickname,
            Emails = [.. Emails.Select(row => new ContactEmail(row.Value, Enum.Parse<ContactEmailKind>(row.Kind?.Kind ?? nameof(ContactEmailKind.Other))))],
            Phones = [.. Phones.Select(row => new ContactPhone(row.Value, Enum.Parse<ContactPhoneKind>(row.Kind?.Kind ?? nameof(ContactPhoneKind.Other))))],
            Addresses = [.. Addresses.Select(row => row.ToAddress())],
            Urls = [.. Urls.Select(row => row.Value)],
            Organization = Organization,
            Department = Department,
            JobTitle = JobTitle,
            Birthday = birthdayValid ? birthday : _original.Birthday,
            Note = Note.Replace("\r\n", "\n", StringComparison.Ordinal),
        };
        return _original.With(edited, ContactCardFields.All & ~Capabilities.Unsupported & ~ContactCardFields.Photo);
    }

    private bool TryParseBirthday(out ContactBirthday? birthday)
    {
        birthday = null;
        string year = BirthdayYear.Trim();
        string month = BirthdayMonth.Trim();
        string day = BirthdayDay.Trim();
        if (year.Length == 0 && month.Length == 0 && day.Length == 0)
        {
            return true;
        }

        if (!int.TryParse(month, NumberStyles.None, CultureInfo.InvariantCulture, out int m)
            || !int.TryParse(day, NumberStyles.None, CultureInfo.InvariantCulture, out int d))
        {
            return false;
        }

        int? y = null;
        if (year.Length > 0)
        {
            if (!int.TryParse(year, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed))
            {
                return false;
            }

            y = parsed;
        }

        if (!ContactBirthday.IsValid(y, m, d))
        {
            return false;
        }

        birthday = new ContactBirthday(y, m, d);
        return true;
    }
}
