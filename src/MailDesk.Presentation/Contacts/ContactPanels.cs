using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Contacts;

namespace MailDesk.Presentation.Contacts;

/// <summary>
/// 詳情窗格中暫時取代詳情的面板（選擇匯入的通訊錄、選擇群組、群組的名稱、合併重複）。關閉時回到詳情。
/// </summary>
public abstract class ContactPanelViewModel : ObservableObject
{
    private string? _problem;

    protected ContactPanelViewModel(string heading, IRelayCommand close)
    {
        Heading = heading;
        CloseCommand = close;
    }

    public string Heading { get; }

    /// <summary>不能完成的原因（就地說明）；沒有時為 <see langword="null"/>。</summary>
    public string? Problem
    {
        get => _problem;
        internal set => SetProperty(ref _problem, value);
    }

    public IRelayCommand CloseCommand { get; }

    public string CloseLabel { get; } = ContactsStrings.Get("Panel.Cancel");
}

/// <summary>匯入 vCard：選擇目的地的通訊錄（可寫入的），再選擇檔案。</summary>
public sealed class ContactImportPanelViewModel : ContactPanelViewModel
{
    private AddressBookChoice? _selected;

    internal ContactImportPanelViewModel(IReadOnlyList<AddressBookChoice> choices, AddressBookChoice selected, Func<AddressBookChoice, Task> import, IRelayCommand close)
        : base(ContactsStrings.Get("Import.Heading"), close)
    {
        Choices = choices;
        _selected = selected;
        ChooseFileCommand = new AsyncRelayCommand(() => _selected is { } book ? import(book) : Task.CompletedTask, () => _selected is not null);
    }

    /// <summary>可以匯入的通訊錄。</summary>
    public IReadOnlyList<AddressBookChoice> Choices { get; }

    public AddressBookChoice? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                ChooseFileCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string ChoicesName { get; } = ContactsStrings.Get("Import.Destination");

    public string ChooseFileLabel { get; } = ContactsStrings.Get("Import.ChooseFile");

    public IAsyncRelayCommand ChooseFileCommand { get; }
}

/// <summary>加入群組：選擇同一本通訊錄中的一個群組。</summary>
public sealed class ContactGroupChoicePanelViewModel : ContactPanelViewModel
{
    private ContactGroup? _selected;

    internal ContactGroupChoicePanelViewModel(string heading, IReadOnlyList<ContactGroup> groups, Func<ContactGroup, Task> add, IRelayCommand close)
        : base(heading, close)
    {
        Groups = groups;
        _selected = groups.Count > 0 ? groups[0] : null;
        AddCommand = new AsyncRelayCommand(() => _selected is { } group ? add(group) : Task.CompletedTask, () => _selected is not null);
    }

    public IReadOnlyList<ContactGroup> Groups { get; }

    public ContactGroup? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                AddCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string GroupsName { get; } = ContactsStrings.Get("Group.ChoiceName");

    public string AddLabel { get; } = ContactsStrings.Get("Group.Add");

    public IAsyncRelayCommand AddCommand { get; }
}

/// <summary>新增群組或群組改名：名稱。名稱是空的或已被使用時就地說明。</summary>
public sealed class ContactGroupNamePanelViewModel : ContactPanelViewModel
{
    private string _name;

    internal ContactGroupNamePanelViewModel(string heading, string name, Func<string, Task> save, IRelayCommand close)
        : base(heading, close)
    {
        _name = name;
        SaveCommand = new AsyncRelayCommand(() => save(_name));
    }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value ?? string.Empty);
    }

    public string NameLabel { get; } = ContactsStrings.Get("Group.NameLabel");

    public string SaveLabel { get; } = ContactsStrings.Get("Editor.Save");

    public IAsyncRelayCommand SaveCommand { get; }
}

/// <summary>可能重複的一位聯絡人（合併時保留的候選）。</summary>
/// <param name="Id">聯絡人。</param>
/// <param name="Title">名稱。</param>
/// <param name="Detail">位址與電話。</param>
public sealed record DuplicateCandidate(ContactId Id, string Title, string Detail)
{
    public string AutomationName => Detail.Length == 0 ? Title : ContactsStrings.Format("Detail.ThreadName", Title, Detail);

    public override string ToString() => AutomationName;
}

/// <summary>一組可能重複的聯絡人：選擇保留哪一位，確認後合併。</summary>
public sealed class DuplicateSetViewModel : ObservableObject
{
    private DuplicateCandidate _keep;

    internal DuplicateSetViewModel(int number, IReadOnlyList<DuplicateCandidate> candidates, Func<DuplicateSetViewModel, Task> merge)
    {
        Candidates = candidates;
        _keep = candidates[0];
        Name = ContactsStrings.Format("Merge.SetName", number, candidates.Count);
        MergeCommand = new AsyncRelayCommand(() => merge(this));
    }

    public IReadOnlyList<DuplicateCandidate> Candidates { get; }

    /// <summary>保留的那一位；其他人的欄位併入它之後刪除。</summary>
    public DuplicateCandidate Keep
    {
        get => _keep;
        set
        {
            if (value is not null)
            {
                SetProperty(ref _keep, value);
            }
        }
    }

    /// <summary>輔助名稱：第幾組、幾位。</summary>
    public string Name { get; }

    public string MergeLabel { get; } = ContactsStrings.Get("Merge.Action");

    public IAsyncRelayCommand MergeCommand { get; }
}

/// <summary>合併重複：一本通訊錄中可能重複的組，每組選擇保留哪一位後合併。</summary>
public sealed class ContactMergePanelViewModel : ContactPanelViewModel
{
    internal ContactMergePanelViewModel(string bookName, IReadOnlyList<DuplicateSetViewModel> sets, IRelayCommand close)
        : base(ContactsStrings.Format("Merge.Heading", bookName), close)
    {
        Sets = [.. sets];
        Explanation = ContactsStrings.Get(sets.Count == 0 ? "Merge.None" : "Merge.Explanation");
    }

    public System.Collections.ObjectModel.ObservableCollection<DuplicateSetViewModel> Sets { get; }

    public string Explanation { get; }

    public string KeepName { get; } = ContactsStrings.Get("Merge.KeepName");
}
