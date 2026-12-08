using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Accounts;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Contacts;

/// <summary>聯絡人需要的服務。</summary>
/// <param name="AddressBooks">通訊錄、群組與聯絡人：清單、詳情、寫入、合併、匯入與匯出。</param>
/// <param name="Book">往來擷取的位址：清單、詳情、隱藏與匯出（「往來擷取」項目）。</param>
/// <param name="Files">匯入與匯出的檔案對話框與讀寫。</param>
/// <param name="Workspace">工作脈絡：聯絡人取代清單與閱讀區的顯示、搜尋往來的郵件。</param>
/// <param name="Confirmations">未儲存的變更、捨棄、刪除與合併的確認對話框。</param>
/// <param name="Toasts">動作結果的短暫通知。</param>
/// <param name="Time">本機時區：往來、討論串與同步的時間。</param>
/// <param name="Ui">介面執行緒的同步內容；聯絡人與同步狀態的變更通知轉到這裡。</param>
public sealed record ContactsServices(
    IAddressBookContacts AddressBooks,
    IContactBook Book,
    IContactFiles Files,
    WorkspaceContext Workspace,
    ConfirmationService Confirmations,
    ToastService Toasts,
    TimeProvider Time,
    SynchronizationContext Ui)
{
    /// <summary>讀取或動作的非預期失敗（記錄用）；預設忽略。使用者看到的是「無法完成這個動作」的短暫通知。</summary>
    public Action<Exception>? ReportFailure { get; init; }

    /// <summary>開啟近期往來的一個討論串（例如在獨立的閱讀視窗）；沒有時討論串的列不能開啟。</summary>
    public Action<ThreadId>? OpenThread { get; init; }

    /// <summary>通訊錄的同步：狀態、立即同步與開啟檢視時的同步；沒有時沒有同步的狀態與「立即同步」。</summary>
    public IContactSync? Sync { get; init; }

    /// <summary>帳號的名稱（通訊錄的帳號）；沒有時不顯示帳號。</summary>
    public IAccountProfiles? Accounts { get; init; }
}

/// <summary>
/// 聯絡人：工作區的一種模式（導覽軌的「聯絡人」，取代清單與閱讀區），三欄：通訊錄與群組窗格（「所有聯絡人」、「往來擷取」、
/// 每本通訊錄與它的群組與同步狀態）、清單（依顯示的名稱，可以搜尋與多選）、詳情（欄位、來源、往來）或新增與編輯的表單。
/// 動作依通訊錄的能力描述提供：唯讀的通訊錄沒有新增、編輯、刪除、群組與合併的入口。
/// </summary>
/// <remarks>
/// <para>
/// 清單在每次進入聯絡人時重新讀取，聯絡人或同步改變時也重新讀取；讀取進行中的要求合併成讀取結束後的再一次。
/// 表單有未儲存的變更時，改選其他聯絡人或其他項目、新增與匯入都先詢問（儲存、不要儲存、取消），取消表單時詢問是否捨棄；
/// 離開聯絡人模式不詢問也不捨棄，回來時表單仍在。
/// </para>
/// <para>只能在介面執行緒上使用。</para>
/// </remarks>
public sealed class ContactsViewModel : ObservableObject, IDisposable
{
    private readonly ContactsServices _services;
    private readonly Dictionary<(ContactSourceKind, long, long), ContactSourceViewModel> _sourcesByIdentity = [];
    private readonly Dictionary<ContactKey, ContactRowViewModel> _rowsByKey = [];
    private readonly Dictionary<ContactsAction, ContactsActionViewModel> _actions = [];
    private CancellationToken _cancellation = CancellationToken.None;
    private IReadOnlyList<AddressBook> _books = [];
    private IReadOnlyList<ContactGroup> _groups = [];
    private Dictionary<AccountId, string> _accountNames = [];
    private string _searchText = string.Empty;
    private bool _showHidden;
    private ContactSourceViewModel? _selectedSource;
    private ContactRowViewModel? _selectedRow;
    private IReadOnlyList<ContactRowViewModel> _selection = [];
    private ContactDetailViewModel? _detail;
    private ContactEditorViewModel? _editor;
    private ContactPanelViewModel? _panel;
    private ContactKey? _pendingSelection;
    private (ContactSourceKind, long, long)? _pendingSource;
    private AddressBookId _lastAddressBook = AddressBookId.ThisComputer;
    private IDisposable? _syncSubscription;
    private int _detailVersion;
    private bool _hasRows;
    private bool _syncing;
    private bool _activated;
    private bool _running;
    private bool _again;
    private bool _busy;
    private bool _disposed;

    public ContactsViewModel(ContactsServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        Define(ContactsAction.New, "Action.New", NewAsync);
        Define(ContactsAction.Edit, "Action.Edit", EditAsync);
        Define(ContactsAction.Delete, "Action.Delete", DeleteAsync);
        Define(ContactsAction.AddToGroup, "Action.AddToGroup", AddToGroupAsync);
        Define(ContactsAction.RemoveFromGroup, "Action.RemoveFromGroup", RemoveFromGroupAsync);
        Define(ContactsAction.NewGroup, "Action.NewGroup", NewGroupAsync);
        Define(ContactsAction.RenameGroup, "Action.RenameGroup", RenameGroupAsync);
        Define(ContactsAction.DeleteGroup, "Action.DeleteGroup", DeleteGroupAsync);
        Define(ContactsAction.MergeDuplicates, "Action.MergeDuplicates", MergeDuplicatesAsync);
        Define(ContactsAction.Import, "Action.Import", ImportAsync);
        Define(ContactsAction.ExportAll, "Action.ExportAll", () => ExportAsync(selectedOnly: false));
        Define(ContactsAction.ExportSelected, "Action.ExportSelected", () => ExportAsync(selectedOnly: true));
        Define(ContactsAction.SyncNow, "Action.SyncNow", () =>
        {
            SyncNow();
            return Task.CompletedTask;
        });
        Define(ContactsAction.CopyToThisComputer, "Action.CopyToThisComputer", CopyToThisComputerAsync);
        Define(ContactsAction.AddToContacts, "Action.AddToContacts", AddToContactsAsync);
        Define(ContactsAction.Hide, "Action.Hide", HideAsync);
        Define(ContactsAction.Unhide, "Action.Unhide", UnhideAsync);
        Define(ContactsAction.ShowAllMail, "Action.ShowAllMail", () =>
        {
            ShowAllMail();
            return Task.CompletedTask;
        });
        SaveCommand = new AsyncRelayCommand(async () => await SaveAsync());
        CancelEditCommand = new AsyncRelayCommand(CancelEditAsync);
        ClosePanelCommand = new RelayCommand(() => Panel = null);
        ToolbarActions = Pick(ContactsAction.New, ContactsAction.Import, ContactsAction.ExportAll, ContactsAction.ExportSelected, ContactsAction.SyncNow,
            ContactsAction.MergeDuplicates, ContactsAction.NewGroup, ContactsAction.RenameGroup, ContactsAction.DeleteGroup);
        ContactActions = Pick(ContactsAction.Edit, ContactsAction.Delete, ContactsAction.AddToGroup, ContactsAction.RemoveFromGroup, ContactsAction.CopyToThisComputer,
            ContactsAction.AddToContacts, ContactsAction.Hide, ContactsAction.Unhide, ContactsAction.ShowAllMail);
        RowMenuActions = Pick(ContactsAction.Edit, ContactsAction.Delete, ContactsAction.AddToGroup, ContactsAction.RemoveFromGroup, ContactsAction.CopyToThisComputer,
            ContactsAction.AddToContacts, ContactsAction.Hide, ContactsAction.Unhide, ContactsAction.ShowAllMail, ContactsAction.ExportSelected);
        SourceMenuActions = Pick(ContactsAction.New, ContactsAction.NewGroup, ContactsAction.RenameGroup, ContactsAction.DeleteGroup, ContactsAction.MergeDuplicates,
            ContactsAction.Import, ContactsAction.ExportAll, ContactsAction.SyncNow);
        UpdateActions();
    }

    /// <summary>「聯絡人」。</summary>
    public string Title { get; } = ContactsStrings.Get("Title");

    public string SourcesName { get; } = ContactsStrings.Get("Sources.Name");

    public string SearchName { get; } = ContactsStrings.Get("Search.Name");

    public string SearchPlaceholder { get; } = ContactsStrings.Get("Search.Placeholder");

    public string ShowHiddenLabel { get; } = ContactsStrings.Get("ShowHidden");

    public string ListName { get; } = ContactsStrings.Get("List.Name");

    public string DetailName { get; } = ContactsStrings.Get("Detail.Name");

    public string NoSelectionText { get; } = ContactsStrings.Get("NoSelection");

    public string ToolbarName { get; } = ContactsStrings.Get("Toolbar.Name");

    public string ContactActionsName { get; } = ContactsStrings.Get("ContactActions.Name");

    /// <summary>聯絡人正顯示在工作區中：導覽軌的項目是目前所在的項目。</summary>
    public bool IsCurrent => _services.Workspace.IsContactsShown;

    /// <summary>通訊錄與群組窗格：「所有聯絡人」、「往來擷取」，再依通訊錄的排列列出每本通訊錄與它的群組。</summary>
    public ObservableCollection<ContactSourceViewModel> Sources { get; } = [];

    /// <summary>選取的項目；清單列出它的聯絡人。表單有未儲存的變更時，改選先詢問，取消時選取不變。</summary>
    public ContactSourceViewModel? SelectedSource
    {
        get => _selectedSource;
        set
        {
            if (!_syncing && value is not null && !ReferenceEquals(value, _selectedSource))
            {
                _ = ChangeSourceAsync(value);
            }
        }
    }

    /// <summary>選取的項目的說明：只存在這台電腦、會寫回伺服器，或往來擷取是唯讀的。</summary>
    public string? SourceNotice => _selectedSource?.Kind switch
    {
        ContactSourceKind.Harvested => ContactsStrings.Get("Notice.Harvested"),
        ContactSourceKind.AddressBook or ContactSourceKind.Group when _selectedSource.Book is { } book => book.Id.IsThisComputer
            ? ContactsStrings.Get("Notice.ThisComputer")
            : book.IsReadOnly ? ContactsStrings.Get(book.ReadOnly == AddressBookReadOnlyReason.AccountDisabled ? "Detail.AccountDisabled" : "Detail.ReadOnlyBook")
            : ContactsStrings.Get("Notice.Synced"),
        _ => ContactsStrings.Get("Notice.All"),
    };

    /// <summary>「往來擷取」選取中：可以顯示隱藏的位址。</summary>
    public bool IsHarvestedSource => _selectedSource?.Kind == ContactSourceKind.Harvested;

    /// <summary>搜尋文字（名稱、位址、電話、公司的子字串）；改變時重新讀取清單。</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (SetProperty(ref _searchText, value))
            {
                Refresh();
            }
        }
    }

    /// <summary>「往來擷取」也列出隱藏的位址（供取消隱藏）；改變時重新讀取清單。</summary>
    public bool ShowHidden
    {
        get => _showHidden;
        set
        {
            if (SetProperty(ref _showHidden, value))
            {
                Refresh();
            }
        }
    }

    /// <summary>清單的列，依顯示的名稱。</summary>
    public ObservableCollection<ContactRowViewModel> Rows { get; } = [];

    /// <summary>清單是空的時的說明；清單有列時為 <see langword="null"/>。</summary>
    public string? EmptyText => _hasRows ? null : ContactsStrings.Get(SearchText.Trim().Length > 0 || ShowHidden ? "NoMatch" : IsHarvestedSource ? "EmptyHarvested" : "Empty");

    /// <summary>
    /// 選取的列（清單控制項的目前項目）。表單有未儲存的變更時，改選先詢問；詢問期間與取消時選取不變，
    /// 清單控制項以這個屬性的變更通知選回原本的列。
    /// </summary>
    public ContactRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (!_syncing && !ReferenceEquals(value, _selectedRow))
            {
                _ = ChangeSelectionAsync(value);
            }
        }
    }

    /// <summary>選取的所有列（依清單順序）。</summary>
    public IReadOnlyList<ContactRowViewModel> Selection => _selection;

    /// <summary>選取了不只一位聯絡人：詳情改為說明選取的數量。</summary>
    public bool IsMultipleSelection => _selection.Count > 1;

    /// <summary>選取了不只一位時的說明；否則為 <see langword="null"/>。</summary>
    public string? MultipleSelectionText => IsMultipleSelection ? ContactsStrings.Format("MultipleSelection", _selection.Count) : null;

    /// <summary>選取的那一位的詳情；沒有選取、選取不只一位或還在讀取時為 <see langword="null"/>。</summary>
    public ContactDetailViewModel? Detail
    {
        get => _detail;
        private set
        {
            if (SetProperty(ref _detail, value))
            {
                UpdateActions();
            }
        }
    }

    /// <summary>新增或編輯的表單；沒有在編輯時為 <see langword="null"/>。表單開啟時取代詳情。</summary>
    public ContactEditorViewModel? Editor
    {
        get => _editor;
        private set
        {
            if (SetProperty(ref _editor, value))
            {
                OnPropertyChanged(nameof(IsEditing));
                UpdateActions();
            }
        }
    }

    public bool IsEditing => Editor is not null;

    /// <summary>暫時取代詳情的面板（匯入的目的地、加入群組、群組的名稱、合併重複）；沒有時為 <see langword="null"/>。</summary>
    public ContactPanelViewModel? Panel
    {
        get => _panel;
        private set => SetProperty(ref _panel, value);
    }

    /// <summary>命令列：新增、匯入、匯出、立即同步、合併重複與群組。</summary>
    public IReadOnlyList<ContactsActionViewModel> ToolbarActions { get; }

    /// <summary>詳情上方作用於選取的聯絡人的動作。</summary>
    public IReadOnlyList<ContactsActionViewModel> ContactActions { get; }

    /// <summary>清單的右鍵選單。</summary>
    public IReadOnlyList<ContactsActionViewModel> RowMenuActions { get; }

    /// <summary>通訊錄與群組窗格的右鍵選單。</summary>
    public IReadOnlyList<ContactsActionViewModel> SourceMenuActions { get; }

    public IAsyncRelayCommand NewCommand => _actions[ContactsAction.New].Command;

    public IAsyncRelayCommand EditCommand => _actions[ContactsAction.Edit].Command;

    public IAsyncRelayCommand DeleteCommand => _actions[ContactsAction.Delete].Command;

    public IAsyncRelayCommand ImportCommand => _actions[ContactsAction.Import].Command;

    public IAsyncRelayCommand ExportAllCommand => _actions[ContactsAction.ExportAll].Command;

    public IAsyncRelayCommand ExportSelectedCommand => _actions[ContactsAction.ExportSelected].Command;

    public IAsyncRelayCommand SaveCommand { get; }

    public IAsyncRelayCommand CancelEditCommand { get; }

    public IRelayCommand ClosePanelCommand { get; }

    /// <summary>最近一次清單的讀取；供呼叫端等待。失敗交給 <see cref="ContactsServices.ReportFailure"/>，這個工作本身不會失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>最近一次詳情的讀取；供呼叫端等待，這個工作本身不會失敗。</summary>
    public Task CurrentDetailLoad { get; private set; } = Task.CompletedTask;

    /// <summary>最近一次動作；供呼叫端等待，這個工作本身不會失敗。</summary>
    public Task CurrentAction { get; private set; } = Task.CompletedTask;

    /// <summary>一個動作的狀態。</summary>
    public ContactsActionViewModel ActionOf(ContactsAction action) => _actions[action];

    /// <summary>動作不能執行的原因（命令面板用）；可以執行時為 <see langword="null"/>。</summary>
    public string? UnavailableReason(ContactsAction action) =>
        IsCurrent ? _actions[action].Reason : ContactsStrings.Get("Reason.NotShown");

    /// <summary>執行一個動作（命令面板與快捷鍵）；不能執行時不做任何事。</summary>
    public Task ExecuteAsync(ContactsAction action)
    {
        if (UnavailableReason(action) is not null)
        {
            return Task.CompletedTask;
        }

        return _actions[action].Command.ExecuteAsync(null);
    }

    /// <summary>開始追蹤工作區的模式、聯絡人與同步狀態的改變；聯絡人已在顯示時立即讀取。只呼叫一次。</summary>
    public Task ActivateAsync(CancellationToken cancellationToken)
    {
        if (_activated)
        {
            return CurrentLoad;
        }

        _activated = true;
        _cancellation = cancellationToken;
        _services.Workspace.PropertyChanged += OnWorkspaceChanged;
        _services.Book.Changed += OnContactsChanged;
        _services.AddressBooks.Changed += OnContactsChanged;
        _syncSubscription = _services.Sync?.Subscribe(_ => _services.Ui.Post(_ => OnSyncStatusChanged(), null));
        if (_services.Workspace.IsContactsShown)
        {
            _services.Sync?.ContactsViewOpened();
        }

        Refresh();
        return CurrentLoad;
    }

    /// <summary>以聯絡人取代清單與閱讀區並重新讀取清單（導覽軌的「聯絡人」與「前往聯絡人」命令）。</summary>
    public void Open()
    {
        if (_services.Workspace.IsContactsShown)
        {
            Refresh();
            return;
        }

        _services.Workspace.ShowContacts();
    }

    /// <summary>清單控制項回報目前選取的所有列（依清單順序）；匯出、加入與移出群組以它為準。</summary>
    public void SetSelection(IReadOnlyList<ContactRowViewModel> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        _selection = [.. rows];
        OnPropertyChanged(nameof(Selection));
        OnPropertyChanged(nameof(IsMultipleSelection));
        OnPropertyChanged(nameof(MultipleSelectionText));
        UpdateActions();
    }

    /// <summary>改選通訊錄與群組窗格的項目；表單有未儲存的變更時先詢問，使用者取消時選取不變。</summary>
    /// <returns>選取已經改變（或本來就是它）。</returns>
    public async Task<bool> ChangeSourceAsync(ContactSourceViewModel source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (ReferenceEquals(source, _selectedSource))
        {
            return true;
        }

        if (!await LeaveEditorAsync())
        {
            OnPropertyChanged(nameof(SelectedSource));
            return false;
        }

        SelectSource(source);
        Refresh();
        return true;
    }

    /// <summary>改選一列；表單有未儲存的變更時先詢問，使用者取消時選取不變。</summary>
    /// <returns>選取已經改變（或本來就是它）。</returns>
    public async Task<bool> ChangeSelectionAsync(ContactRowViewModel? row)
    {
        if (ReferenceEquals(row, _selectedRow) && Editor is null)
        {
            return true;
        }

        if (!await LeaveEditorAsync())
        {
            // 清單控制項已經選了另一列；再通知一次讓它選回原本的列
            OnPropertyChanged(nameof(SelectedRow));
            return false;
        }

        _pendingSelection = null;
        Panel = null;
        Select(row);
        return true;
    }

    /// <summary>
    /// 儲存表單：先在表單上檢查（數量上限、生日，「這台電腦」另外檢查電子郵件位址），不能保存時在表單上列出原因；
    /// 成功時關閉表單、選取儲存的聯絡人並以短暫通知說明。
    /// </summary>
    /// <returns>已儲存；不能保存或失敗時為 <see langword="false"/>（表單保持開啟）。</returns>
    public async Task<bool> SaveAsync()
    {
        if (Editor is not { } editor)
        {
            return true;
        }

        if (editor.Validate() is not { } card)
        {
            return false;
        }

        try
        {
            AddressBookId book = editor.AddressBook.Id;
            ContactEntry saved = editor.Contact is { } id
                ? await _services.AddressBooks.UpdateContactAsync(id, card, _cancellation)
                : await _services.AddressBooks.CreateContactAsync(book, card, _cancellation);
            Editor = null;
            _lastAddressBook = book;
            _pendingSelection = ContactKey.Manual(saved.Id);
            if (!Shows(book))
            {
                _pendingSource = (ContactSourceKind.AddressBook, book.Value, 0);
            }

            ShowToast(ContactsStrings.Format("Done.Saved", ContactText.TitleOf(saved)));
            Refresh();
            return true;
        }
        catch (ContactValidationException exception)
        {
            editor.ShowProblems(exception.Problems);
            return false;
        }
        catch (ContactWriteException exception)
        {
            editor.ShowProblem(RejectionText(exception.Reason));
            return false;
        }
        catch (KeyNotFoundException)
        {
            Editor = null;
            ShowToast(ContactsStrings.Get("Gone"));
            Refresh();
            return false;
        }
        catch (OperationCanceledException)
        {
            // 應用程式關閉中
            return false;
        }
#pragma warning disable CA1031 // 儲存的非預期失敗不得讓應用程式結束；記錄並以短暫通知告知，表單保持開啟
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Fail(exception);
            return false;
        }
    }

    /// <summary>關閉表單；有未儲存的變更時先確認捨棄。</summary>
    public async Task CancelEditAsync()
    {
        if (Editor is not { } editor)
        {
            return;
        }

        if (editor.IsDirty && !await ConfirmAsync("Discard.Title", ContactsStrings.Get("Discard.Message"), "Discard.Primary", destructive: true))
        {
            return;
        }

        Editor = null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_activated)
        {
            _services.Workspace.PropertyChanged -= OnWorkspaceChanged;
            _services.Book.Changed -= OnContactsChanged;
            _services.AddressBooks.Changed -= OnContactsChanged;
            _syncSubscription?.Dispose();
        }
    }

    internal static string ImportText(ContactImportResult result)
    {
        if (result.Cards == 0)
        {
            return ContactsStrings.Get("Import.Empty");
        }

        string text = ContactsStrings.Format("Import.Done", result.Cards, result.Created, result.Updated, result.Unchanged);
        if (result.Skipped > 0)
        {
            text += " " + ContactsStrings.Format("Import.Skipped", result.Skipped);
        }

        if (result.DroppedValues > 0)
        {
            text += " " + ContactsStrings.Format("Import.Dropped", result.DroppedValues);
        }

        return text;
    }

    internal static string RejectionText(ContactWriteRejection reason) => ContactsStrings.Get("Rejected." + reason);

    // ---- 動作 ----

    private Task NewAsync() => RunAsync(async () =>
    {
        if (!await LeaveEditorAsync())
        {
            return;
        }

        List<AddressBookChoice> choices = WritableChoices();
        AddressBookId preferred = _selectedSource?.Book is { IsReadOnly: false } selected ? selected.Id : _lastAddressBook;
        AddressBookChoice book = choices.FirstOrDefault(choice => choice.Id == preferred) ?? choices[0];
        Panel = null;
        Editor = new ContactEditorViewModel(null, ContactCard.Empty, book, choices, SaveCommand, CancelEditCommand);
    });

    /// <summary>往來擷取的位址加入聯絡人：預設加入「這台電腦」，有可寫入的同步通訊錄時可以選擇。</summary>
    private Task AddToContactsAsync() => RunAsync(async () =>
    {
        if (Detail?.Harvested is not { } summary || !await LeaveEditorAsync())
        {
            return;
        }

        List<AddressBookChoice> choices = WritableChoices();
        AddressBookChoice book = choices.FirstOrDefault(choice => choice.Id.IsThisComputer) ?? choices[0];
        var card = new ContactCard { DisplayName = summary.DisplayName, Emails = [.. summary.Addresses.Select(address => new ContactEmail(address))] };
        Panel = null;
        Editor = new ContactEditorViewModel(null, card, book, choices, SaveCommand, CancelEditCommand);
    });

    private Task EditAsync() => RunAsync(async () =>
    {
        if (Detail is not { Entry: { } entry, Book: { } book } || !await LeaveEditorAsync())
        {
            return;
        }

        var choice = new AddressBookChoice(book, ContactText.NameOf(book));
        Panel = null;
        Editor = new ContactEditorViewModel(entry.Id, entry.Card, choice, [choice], SaveCommand, CancelEditCommand);
    });

    /// <summary>刪除選取的聯絡人（先確認；同步的通訊錄也會刪除伺服器上的）。</summary>
    private Task DeleteAsync() => RunAsync(async () =>
    {
        if (Detail is not { Entry: { } entry, Book: { } book } detail)
        {
            return;
        }

        string message = book.Id.IsThisComputer
            ? ContactsStrings.Format("Delete.Message", detail.Title)
            : ContactsStrings.Format("Delete.SyncedMessage", detail.Title, ContactText.NameOf(book));
        if (!await ConfirmAsync("Delete.Title", message, "Delete.Primary", destructive: true))
        {
            return;
        }

        try
        {
            bool deleted = await _services.AddressBooks.DeleteContactAsync(entry.Id, _cancellation);
            ShowToast(deleted ? ContactsStrings.Format("Done.Deleted", detail.Title) : ContactsStrings.Get("Gone"));
        }
        catch (ContactWriteException exception)
        {
            ShowToast(RejectionText(exception.Reason));
        }

        Refresh();
    });

    private Task AddToGroupAsync() => RunAsync(async () =>
    {
        if (SelectedEntries() is not { Count: > 0 } entries || BookOf(entries[0].AddressBook) is not { } book || !await LeaveEditorAsync())
        {
            return;
        }

        IReadOnlyList<ContactGroup> groups = [.. _groups.Where(group => group.AddressBook == book.Id && group.Id != _selectedSource?.GroupId)];
        Panel = new ContactGroupChoicePanelViewModel(
            ContactsStrings.Format("Group.AddHeading", entries.Count),
            groups,
            group => RunAsync(async () =>
            {
                try
                {
                    await _services.AddressBooks.AddToGroupAsync(group.Id, [.. entries.Select(entry => entry.Id)], _cancellation);
                    Panel = null;
                    ShowToast(ContactsStrings.Format("Done.AddedToGroup", entries.Count, group.Name));
                }
                catch (ContactWriteException exception)
                {
                    if (Panel is { } panel)
                    {
                        panel.Problem = RejectionText(exception.Reason);
                    }
                }
                catch (KeyNotFoundException)
                {
                    Panel = null;
                    ShowToast(ContactsStrings.Get("Gone"));
                }

                Refresh();
            }),
            ClosePanelCommand);
    });

    private Task RemoveFromGroupAsync() => RunAsync(async () =>
    {
        if (_selectedSource?.Group is not { } group || SelectedEntries() is not { Count: > 0 } entries)
        {
            return;
        }

        try
        {
            await _services.AddressBooks.RemoveFromGroupAsync(group.Id, [.. entries.Select(entry => entry.Id)], _cancellation);
            ShowToast(ContactsStrings.Format("Done.RemovedFromGroup", entries.Count, group.Name));
        }
        catch (ContactWriteException exception)
        {
            ShowToast(RejectionText(exception.Reason));
        }
        catch (KeyNotFoundException)
        {
            ShowToast(ContactsStrings.Get("Gone"));
        }

        Refresh();
    });

    private Task NewGroupAsync() => RunAsync(async () =>
    {
        if (_selectedSource?.Book is not { } book || !await LeaveEditorAsync())
        {
            return;
        }

        Panel = new ContactGroupNamePanelViewModel(
            ContactsStrings.Format("Group.NewHeading", ContactText.NameOf(book)),
            string.Empty,
            name => SaveGroupAsync(() => _services.AddressBooks.CreateGroupAsync(book.Id, name, _cancellation), "Done.GroupCreated"),
            ClosePanelCommand);
    });

    private Task RenameGroupAsync() => RunAsync(async () =>
    {
        if (_selectedSource?.Group is not { } group || !await LeaveEditorAsync())
        {
            return;
        }

        Panel = new ContactGroupNamePanelViewModel(
            ContactsStrings.Format("Group.RenameHeading", group.Name),
            group.Name,
            name => SaveGroupAsync(() => _services.AddressBooks.RenameGroupAsync(group.Id, name, _cancellation), "Done.GroupRenamed"),
            ClosePanelCommand);
    });

    private Task SaveGroupAsync(Func<Task<ContactGroup>> save, string doneKey) => RunAsync(async () =>
    {
        try
        {
            ContactGroup saved = await save();
            Panel = null;
            _pendingSource = (ContactSourceKind.Group, saved.AddressBook.Value, saved.Id.Value);
            ShowToast(ContactsStrings.Format(doneKey, saved.Name));
        }
        catch (ContactWriteException exception)
        {
            if (Panel is { } panel)
            {
                panel.Problem = RejectionText(exception.Reason);
            }
        }
        catch (KeyNotFoundException)
        {
            Panel = null;
            ShowToast(ContactsStrings.Get("Gone"));
        }

        Refresh();
    });

    private Task DeleteGroupAsync() => RunAsync(async () =>
    {
        if (_selectedSource?.Group is not { } group
            || !await ConfirmAsync("DeleteGroup.Title", ContactsStrings.Format("DeleteGroup.Message", group.Name), "DeleteGroup.Primary", destructive: true))
        {
            return;
        }

        try
        {
            bool deleted = await _services.AddressBooks.DeleteGroupAsync(group.Id, _cancellation);
            ShowToast(deleted ? ContactsStrings.Format("Done.GroupDeleted", group.Name) : ContactsStrings.Get("GroupGone"));
            _pendingSource = (ContactSourceKind.AddressBook, group.AddressBook.Value, 0);
        }
        catch (ContactWriteException exception)
        {
            ShowToast(RejectionText(exception.Reason));
        }

        Refresh();
    });

    /// <summary>合併重複：列出選取的通訊錄中可能重複的組，每組選擇保留哪一位，確認後合併。</summary>
    private Task MergeDuplicatesAsync() => RunAsync(async () =>
    {
        if (_selectedSource?.Book is not { } book || !await LeaveEditorAsync())
        {
            return;
        }

        IReadOnlyList<IReadOnlyList<ContactId>> found = await _services.AddressBooks.FindDuplicatesAsync(book.Id, _cancellation);
        List<DuplicateSetViewModel> sets = [];
        foreach (IReadOnlyList<ContactId> ids in found)
        {
            List<DuplicateCandidate> candidates = [];
            foreach (ContactId id in ids)
            {
                if (await _services.AddressBooks.GetContactAsync(id, _cancellation) is { } entry)
                {
                    string detail = string.Join(
                        ContactsStrings.Get("Separator"),
                        entry.Card.Emails.Select(email => email.Address).Concat(entry.Card.Phones.Select(phone => phone.Number)).Where(value => value.Trim().Length > 0));
                    candidates.Add(new DuplicateCandidate(entry.Id, ContactText.TitleOf(entry), detail));
                }
            }

            if (candidates.Count > 1)
            {
                sets.Add(new DuplicateSetViewModel(sets.Count + 1, candidates, MergeAsync));
            }
        }

        Panel = new ContactMergePanelViewModel(ContactText.NameOf(book), sets, ClosePanelCommand);
    });

    private Task MergeAsync(DuplicateSetViewModel set) => RunAsync(async () =>
    {
        DuplicateCandidate keep = set.Keep;
        ContactId[] others = [.. set.Candidates.Where(candidate => candidate.Id != keep.Id).Select(candidate => candidate.Id)];
        if (!await ConfirmAsync("Merge.Title", ContactsStrings.Format("Merge.Message", set.Candidates.Count, keep.Title), "Merge.Primary", destructive: true))
        {
            return;
        }

        try
        {
            ContactEntry merged = await _services.AddressBooks.MergeContactsAsync(keep.Id, others, _cancellation);
            if (Panel is ContactMergePanelViewModel panel)
            {
                panel.Sets.Remove(set);
            }

            ShowToast(ContactsStrings.Format("Done.Merged", set.Candidates.Count, ContactText.TitleOf(merged)));
        }
        catch (ContactWriteException exception)
        {
            if (Panel is { } panel)
            {
                panel.Problem = RejectionText(exception.Reason);
            }
        }
        catch (KeyNotFoundException)
        {
            if (Panel is { } panel)
            {
                panel.Problem = ContactsStrings.Get("Gone");
            }
        }

        Refresh();
    });

    /// <summary>
    /// 匯入 vCard：可寫入的通訊錄不只一本時先選擇目的地（預設是選取的或上次使用的），再選擇檔案；結果以短暫通知說明。
    /// 正在編輯而有未儲存的變更時先詢問。
    /// </summary>
    private Task ImportAsync() => RunAsync(async () =>
    {
        if (!await LeaveEditorAsync())
        {
            return;
        }

        List<AddressBookChoice> choices = WritableChoices();
        if (choices.Count == 1)
        {
            await ImportIntoAsync(choices[0]);
            return;
        }

        AddressBookId preferred = _selectedSource?.Book is { IsReadOnly: false } selected ? selected.Id : _lastAddressBook;
        Panel = new ContactImportPanelViewModel(
            choices,
            choices.FirstOrDefault(choice => choice.Id == preferred) ?? choices[0],
            book => RunAsync(() => ImportIntoAsync(book)),
            ClosePanelCommand);
    });

    private async Task ImportIntoAsync(AddressBookChoice book)
    {
        if (_services.Files.ChooseImportFile() is not { } path)
        {
            return;
        }

        byte[] content;
        try
        {
            content = await _services.Files.ReadAsync(path, _cancellation);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowToast(ContactsStrings.Format("Import.ReadFailed", Path.GetFileName(path)));
            return;
        }

        try
        {
            ContactImportResult result = await _services.AddressBooks.ImportAsync(book.Id, content, _cancellation);
            Panel = null;
            _lastAddressBook = book.Id;
            ShowToast(ImportText(result));
        }
        catch (ContactWriteException exception)
        {
            ShowToast(RejectionText(exception.Reason));
        }

        Refresh();
    }

    /// <summary>
    /// 匯出 vCard：清單中的全部（一本通訊錄、群組、所有通訊錄或往來擷取）或選取的項目；沒有可以匯出的項目時說明而不開啟對話框。
    /// </summary>
    private Task ExportAsync(bool selectedOnly) => RunAsync(async () =>
    {
        ContactExport export;
        if (IsHarvestedSource)
        {
            IReadOnlyCollection<ContactKey> keys = [.. (selectedOnly ? _selection : Rows).Select(row => row.Key)];
            if (selectedOnly && keys.Count == 0)
            {
                return;
            }

            export = await _services.Book.ExportVCardAsync(keys, _cancellation);
        }
        else if (selectedOnly || _selectedSource?.Kind == ContactSourceKind.Group)
        {
            ContactId[] ids = [.. (selectedOnly ? _selection : Rows).Where(row => row.Key.Contact is not null).Select(row => row.Key.Contact!.Value)];
            if (selectedOnly && ids.Length == 0)
            {
                return;
            }

            export = await _services.AddressBooks.ExportAsync(ids, _cancellation);
        }
        else
        {
            export = await _services.AddressBooks.ExportAsync(_selectedSource?.AddressBookId, _cancellation);
        }

        if (export.Count == 0)
        {
            ShowToast(ContactsStrings.Get("Export.Nothing"));
            return;
        }

        if (_services.Files.ChooseExportFile(ContactsStrings.Get("Export.FileName")) is not { } path)
        {
            return;
        }

        try
        {
            await _services.Files.WriteAsync(path, export.Content, _cancellation);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowToast(ContactsStrings.Format("Export.WriteFailed", Path.GetFileName(path)));
            return;
        }

        ShowToast(ContactsStrings.Format("Export.Done", export.Count, Path.GetFileName(path)));
    });

    /// <summary>立即同步選取的通訊錄的帳號；「所有聯絡人」時是所有開啟同步的帳號。</summary>
    private void SyncNow()
    {
        if (_services.Sync is not { } sync)
        {
            return;
        }

        AccountId[] accounts = _selectedSource?.Book?.Account is { } account
            ? [account]
            : [.. _books.Where(book => book.Account is not null).Select(book => book.Account!.Value).Distinct()];
        foreach (AccountId id in accounts)
        {
            sync.SyncNow(id);
        }

        ShowToast(ContactsStrings.Get("Done.SyncStarted"));
    }

    private Task CopyToThisComputerAsync() => RunAsync(async () =>
    {
        if (Detail is not { Entry: { } entry })
        {
            return;
        }

        try
        {
            ContactEntry copy = await _services.AddressBooks.CopyToThisComputerAsync(entry.Id, _cancellation);
            ShowToast(ContactsStrings.Format("Done.Copied", ContactText.TitleOf(copy)));
        }
        catch (ContactValidationException)
        {
            ShowToast(ContactsStrings.Get("Copy.NoAddress"));
        }
        catch (KeyNotFoundException)
        {
            ShowToast(ContactsStrings.Get("Gone"));
        }

        Refresh();
    });

    /// <summary>隱藏選取的往來擷取位址；短暫通知提供「復原」。</summary>
    private Task HideAsync() => RunAsync(async () =>
    {
        if (Detail is not { IsHarvested: true, IsHidden: false } detail || detail.Key.Address is not { } address)
        {
            return;
        }

        await _services.Book.HideAsync(address, _cancellation);
        _services.Toasts.Show(new Toast(
            ContactsStrings.Format("Done.Hidden", address),
            new FeedbackAction(ContactsStrings.Get("Undo"), () => _services.Book.UnhideAsync(address, _cancellation), Fail)));
        Refresh();
    });

    /// <summary>取消隱藏選取的往來擷取位址。</summary>
    private Task UnhideAsync() => RunAsync(async () =>
    {
        if (Detail is not { IsHarvested: true, IsHidden: true } detail || detail.Key.Address is not { } address)
        {
            return;
        }

        await _services.Book.UnhideAsync(address, _cancellation);
        ShowToast(ContactsStrings.Format("Done.Unhidden", address));
        Refresh();
    });

    /// <summary>
    /// 以所有郵件為範圍搜尋寄件者或收件者是選取的那一位的任何位址的郵件；工作區因此回到清單（搜尋結果）。
    /// </summary>
    private void ShowAllMail()
    {
        if (Detail is not { Addresses.Count: > 0 } detail)
        {
            return;
        }

        SearchNode query = SearchOr.Combine(detail.Addresses.SelectMany(address => (SearchNode[])
        [
            new SearchTerm(SearchField.From, address, isPhrase: true),
            new SearchTerm(SearchField.To, address, isPhrase: true),
        ]))!;
        _services.Workspace.Search(new MailboxView(MailboxViewKind.AllMail) { SearchText = query.ToQueryText() });
    }

    // ---- 可用性 ----

    private void Define(ContactsAction action, string labelKey, Func<Task> execute) =>
        _actions[action] = new ContactsActionViewModel(action, ContactsStrings.Get(labelKey), () => CurrentAction = execute());

    private IReadOnlyList<ContactsActionViewModel> Pick(params ContactsAction[] actions) => [.. actions.Select(action => _actions[action])];

    /// <summary>依選取的項目、選取的聯絡人、詳情與表單重新決定每個動作是否提供與能否執行。</summary>
    private void UpdateActions()
    {
        foreach (ContactsActionViewModel action in _actions.Values)
        {
            (bool offered, string? reason) = Evaluate(action.Action);
            action.Update(offered, reason);
        }

        _actions[ContactsAction.ExportAll].Label = ContactsStrings.Get(_selectedSource?.Kind switch
        {
            ContactSourceKind.AddressBook => "Action.ExportAddressBook",
            ContactSourceKind.Group => "Action.ExportGroup",
            _ => "Action.ExportAll",
        });
    }

    private (bool Offered, string? Reason) Evaluate(ContactsAction action)
    {
        ContactSourceViewModel? source = _selectedSource;
        AddressBook? sourceBook = source?.Book;
        ContactDetailViewModel? detail = IsMultipleSelection ? null : Detail;
        string selectContact = ContactsStrings.Get("Reason.SelectContact");
        switch (action)
        {
            case ContactsAction.New:
                return (true, null);
            case ContactsAction.Import:
                return (true, null);
            case ContactsAction.Edit:
            case ContactsAction.Delete:
                if (detail is null || detail.IsHarvested)
                {
                    return (detail is null, selectContact);
                }

                if (detail.Book!.IsReadOnly)
                {
                    return (false, ContactsStrings.Get("Detail.ReadOnlyBook"));
                }

                return action == ContactsAction.Edit && detail.Entry!.ReadOnly != ContactReadOnlyReason.None
                    ? (false, detail.ReadOnlyNotice)
                    : (true, null);
            case ContactsAction.AddToGroup:
                {
                    IReadOnlyList<ContactEntry> entries = SelectedEntries();
                    if (entries.Count == 0)
                    {
                        return (!IsHarvestedSource, selectContact);
                    }

                    if (entries.Select(entry => entry.AddressBook).Distinct().Count() > 1)
                    {
                        return (true, ContactsStrings.Get("Reason.DifferentBooks"));
                    }

                    AddressBook? book = BookOf(entries[0].AddressBook);
                    if (book is null || book.IsReadOnly)
                    {
                        return (false, ContactsStrings.Get("Detail.ReadOnlyBook"));
                    }

                    if (book.Capabilities.Groups == ContactGroupForm.None)
                    {
                        return (false, ContactsStrings.Get("Reason.NoGroups"));
                    }

                    return _groups.Any(group => group.AddressBook == book.Id && group.Id != source?.GroupId)
                        ? (true, null)
                        : (true, ContactsStrings.Get("Reason.NoGroupYet"));
                }

            case ContactsAction.RemoveFromGroup:
                if (source?.Group is null)
                {
                    return (false, ContactsStrings.Get("Reason.SelectGroup"));
                }

                if (sourceBook!.IsReadOnly)
                {
                    return (false, ContactsStrings.Get("Detail.ReadOnlyBook"));
                }

                return SelectedEntries().Count == 0 ? (true, selectContact) : (true, null);
            case ContactsAction.NewGroup:
            case ContactsAction.MergeDuplicates:
                if (sourceBook is null)
                {
                    return (false, ContactsStrings.Get("Reason.SelectAddressBook"));
                }

                if (sourceBook.IsReadOnly)
                {
                    return (false, ContactsStrings.Get("Detail.ReadOnlyBook"));
                }

                return action == ContactsAction.NewGroup && sourceBook.Capabilities.Groups == ContactGroupForm.None
                    ? (false, ContactsStrings.Get("Reason.NoGroups"))
                    : (true, null);
            case ContactsAction.RenameGroup:
            case ContactsAction.DeleteGroup:
                if (source?.Group is null)
                {
                    return (false, ContactsStrings.Get("Reason.SelectGroup"));
                }

                return sourceBook!.IsReadOnly ? (false, ContactsStrings.Get("Detail.ReadOnlyBook")) : (true, null);
            case ContactsAction.ExportAll:
                return (true, null);
            case ContactsAction.ExportSelected:
                return _selection.Count == 0 ? (true, selectContact) : (true, null);
            case ContactsAction.SyncNow:
                if (_services.Sync is null || IsHarvestedSource)
                {
                    return (false, ContactsStrings.Get("Reason.NoSync"));
                }

                if (sourceBook is not null)
                {
                    return sourceBook.Account is null ? (false, ContactsStrings.Get("Reason.ThisComputerDoesNotSync")) : (true, null);
                }

                return _books.Any(book => book.Account is not null) ? (true, null) : (false, ContactsStrings.Get("Reason.NoSync"));
            case ContactsAction.CopyToThisComputer:
                if (detail is null || detail.IsHarvested)
                {
                    return (false, selectContact);
                }

                return detail.Book!.Id.IsThisComputer ? (false, ContactsStrings.Get("Reason.AlreadyThisComputer")) : (true, null);
            case ContactsAction.AddToContacts:
            case ContactsAction.Hide:
                return detail is { IsHarvested: true, IsHidden: false } ? (true, null) : (false, ContactsStrings.Get("Reason.SelectHarvested"));
            case ContactsAction.Unhide:
                return detail is { IsHarvested: true, IsHidden: true } ? (true, null) : (false, ContactsStrings.Get("Reason.SelectHidden"));
            case ContactsAction.ShowAllMail:
                return detail is { Addresses.Count: > 0 } ? (true, null) : (detail is null, selectContact);
            default:
                return (false, null);
        }
    }

    // ---- 讀取 ----

    private List<AddressBookChoice> WritableChoices()
    {
        List<AddressBookChoice> choices = [.. _books.Where(book => !book.IsReadOnly).Select(book => new AddressBookChoice(book, ChoiceName(book)))];
        if (choices.Count == 0)
        {
            // 通訊錄還沒讀到：「這台電腦」一定存在而且可以寫入
            var thisComputer = new AddressBook(AddressBookId.ThisComputer, null, AddressBookSource.ThisComputer, string.Empty, string.Empty, AddressBookCapabilities.ThisComputer, null);
            choices.Add(new AddressBookChoice(thisComputer, ContactText.NameOf(thisComputer)));
        }

        return choices;
    }

    private string ChoiceName(AddressBook book) =>
        book.Account is { } account && _accountNames.TryGetValue(account, out string? name)
            ? ContactsStrings.Format("Book.WithAccount", ContactText.NameOf(book), name)
            : ContactText.NameOf(book);

    private AddressBook? BookOf(AddressBookId id) => _books.FirstOrDefault(book => book.Id == id);

    private IReadOnlyList<ContactEntry> SelectedEntries()
    {
        IEnumerable<ContactRowViewModel> rows = _selection.Count > 0 ? _selection : _selectedRow is { } row ? [row] : [];
        return [.. rows.Select(selected => selected.Entry).OfType<ContactEntry>()];
    }

    /// <summary>目前的項目會列出這本通訊錄的聯絡人。</summary>
    private bool Shows(AddressBookId book) => _selectedSource?.Kind switch
    {
        ContactSourceKind.All => true,
        ContactSourceKind.AddressBook => _selectedSource.AddressBookId == book,
        _ => false,
    };

    private void SelectSource(ContactSourceViewModel source)
    {
        _selectedSource = source;
        OnPropertyChanged(nameof(SelectedSource));
        OnPropertyChanged(nameof(SourceNotice));
        OnPropertyChanged(nameof(IsHarvestedSource));
        Panel = null;
        _selection = [];
        OnPropertyChanged(nameof(Selection));
        OnPropertyChanged(nameof(IsMultipleSelection));
        OnPropertyChanged(nameof(MultipleSelectionText));
        Select(null);
        UpdateActions();
    }

    /// <summary>
    /// 離開表單之前的詢問：沒有表單或沒有未儲存的變更時直接關閉表單；否則詢問儲存、不要儲存或取消。
    /// </summary>
    /// <returns>可以離開（表單已儲存或捨棄）。</returns>
    private async Task<bool> LeaveEditorAsync()
    {
        if (Editor is not { } editor)
        {
            return true;
        }

        if (!editor.IsDirty)
        {
            Editor = null;
            return true;
        }

        ConfirmationResult result = await _services.Confirmations.ConfirmAsync(
            new ConfirmationRequest(ContactsStrings.Get("Unsaved.Title"), ContactsStrings.Get("Unsaved.Message"), ContactsStrings.Get("Unsaved.Save"))
            {
                SecondaryText = ContactsStrings.Get("Unsaved.Discard"),
            });
        switch (result.Choice)
        {
            case ConfirmationChoice.Primary:
                return await SaveAsync();
            case ConfirmationChoice.Secondary:
                Editor = null;
                return true;
            default:
                return false;
        }
    }

    private async Task<bool> ConfirmAsync(string title, string message, string primary, bool destructive)
    {
        ConfirmationResult result = await _services.Confirmations.ConfirmAsync(
            new ConfirmationRequest(ContactsStrings.Get(title), message, ContactsStrings.Get(primary)) { IsDestructive = destructive });
        return result.Choice == ConfirmationChoice.Primary;
    }

    /// <summary>一次只執行一個動作，執行中再要求的動作被忽略；非預期的失敗記錄並以短暫通知說明。</summary>
    private async Task RunAsync(Func<Task> action)
    {
        if (_busy || _disposed)
        {
            return;
        }

        _busy = true;
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            // 應用程式關閉中
        }
#pragma warning disable CA1031 // 動作的非預期失敗不得讓應用程式結束；記錄並以短暫通知告知
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Fail(exception);
        }
        finally
        {
            _busy = false;
        }
    }

    private void Fail(Exception exception)
    {
        _services.ReportFailure?.Invoke(exception);
        ShowToast(ContactsStrings.Get("Failed"));
    }

    private void ShowToast(string text) => _services.Toasts.Show(new Toast(text));

    private void OnWorkspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(WorkspaceContext.IsContactsShown))
        {
            return;
        }

        OnPropertyChanged(nameof(IsCurrent));
        if (_services.Workspace.IsContactsShown)
        {
            _services.Sync?.ContactsViewOpened();
            Refresh();
        }
    }

    private void OnContactsChanged(object? sender, EventArgs e) => _services.Ui.Post(_ => Refresh(), null);

    private void OnSyncStatusChanged()
    {
        if (!_disposed)
        {
            DescribeSources();
        }
    }

    /// <summary>聯絡人顯示中時重新讀取一次；已經在讀取時只記下要再讀一次，要求因此合併。</summary>
    private void Refresh()
    {
        if (_disposed || !_activated || !_services.Workspace.IsContactsShown)
        {
            return;
        }

        if (_running)
        {
            _again = true;
            return;
        }

        _running = true;
        CurrentLoad = LoadLoopAsync();
    }

    private async Task LoadLoopAsync()
    {
        try
        {
            do
            {
                _again = false;
                IReadOnlyList<AddressBook> books = await _services.AddressBooks.ListAddressBooksAsync(_cancellation);
                IReadOnlyList<ContactGroup> groups = await _services.AddressBooks.ListGroupsAsync(null, _cancellation);
                if (_services.Accounts is { } accounts)
                {
                    IReadOnlyList<AccountProfile> profiles = await accounts.ListAsync(_cancellation);
                    _accountNames = profiles.ToDictionary(profile => profile.Id, profile => string.IsNullOrWhiteSpace(profile.DisplayName) ? profile.Address : profile.DisplayName);
                }

                if (_disposed)
                {
                    return;
                }

                ApplySources(books, groups);
                ContactSourceViewModel source = _selectedSource!;
                if (source.Kind == ContactSourceKind.Harvested)
                {
                    IReadOnlyList<ContactSummary> summaries = await _services.Book.ListAsync(SearchText, ShowHidden, _cancellation);
                    if (!_disposed && ReferenceEquals(source, _selectedSource))
                    {
                        ApplyRows([.. summaries.Where(summary => !summary.Key.IsManual).Select(summary => (summary.Key, (Action<ContactRowViewModel>)(row => row.Update(summary))))]);
                    }
                }
                else
                {
                    var query = new ContactQuery { AddressBook = source.AddressBookId, Group = source.GroupId, Search = SearchText };
                    IReadOnlyList<ContactEntry> entries = await _services.AddressBooks.ListContactsAsync(query, _cancellation);
                    bool all = source.Kind == ContactSourceKind.All;
                    if (!_disposed && ReferenceEquals(source, _selectedSource))
                    {
                        ApplyRows([.. entries.Select(entry => (ContactKey.Manual(entry.Id), (Action<ContactRowViewModel>)(row => row.Update(entry, all ? BookName(entry.AddressBook) : null))))]);
                    }
                }
            }
            while (_again && !_disposed);
        }
        catch (OperationCanceledException)
        {
            // 應用程式關閉中
        }
#pragma warning disable CA1031 // 讀取失敗的回報方式由呼叫端決定；不讓它成為未觀察的例外
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
        }
        finally
        {
            _running = false;
        }
    }

    private string? BookName(AddressBookId id) => BookOf(id) is { } book ? ContactText.NameOf(book) : null;

    private void ApplySources(IReadOnlyList<AddressBook> books, IReadOnlyList<ContactGroup> groups)
    {
        _books = books;
        _groups = groups;
        List<ContactSourceViewModel> desired = [Source(ContactSourceKind.All, null, null), Source(ContactSourceKind.Harvested, null, null)];
        foreach (AddressBook book in books)
        {
            ContactSourceViewModel node = Source(ContactSourceKind.AddressBook, book.Id, null);
            node.Book = book;
            desired.Add(node);
            foreach (ContactGroup group in groups.Where(group => group.AddressBook == book.Id))
            {
                ContactSourceViewModel child = Source(ContactSourceKind.Group, book.Id, group.Id);
                child.Book = book;
                child.Group = group;
                desired.Add(child);
            }
        }

        HashSet<(ContactSourceKind, long, long)> seen = [.. desired.Select(source => source.Identity)];
        foreach ((ContactSourceKind, long, long) gone in _sourcesByIdentity.Keys.Where(identity => !seen.Contains(identity)).ToList())
        {
            _sourcesByIdentity.Remove(gone);
        }

        if (!Sources.SequenceEqual(desired))
        {
            _syncing = true;
            try
            {
                Sources.Clear();
                foreach (ContactSourceViewModel source in desired)
                {
                    Sources.Add(source);
                }
            }
            finally
            {
                _syncing = false;
            }
        }

        DescribeSources();
        ContactSourceViewModel selected =
            _pendingSource is { } pending && _sourcesByIdentity.TryGetValue(pending, out ContactSourceViewModel? wanted) ? wanted
            : _selectedSource is { } current && _sourcesByIdentity.TryGetValue(current.Identity, out ContactSourceViewModel? kept) ? kept
            : desired[0];
        _pendingSource = null;
        if (!ReferenceEquals(selected, _selectedSource))
        {
            SelectSource(selected);
        }
        else
        {
            // 通訊錄的能力或群組可能已經改變
            OnPropertyChanged(nameof(SelectedSource));
            OnPropertyChanged(nameof(SourceNotice));
            UpdateActions();
        }
    }

    private ContactSourceViewModel Source(ContactSourceKind kind, AddressBookId? book, ContactGroupId? group)
    {
        var identity = (kind, book?.Value ?? 0, group?.Value ?? 0);
        if (!_sourcesByIdentity.TryGetValue(identity, out ContactSourceViewModel? source))
        {
            source = new ContactSourceViewModel(kind, book, group);
            _sourcesByIdentity[identity] = source;
        }

        return source;
    }

    /// <summary>每個項目的名稱與說明：通訊錄的帳號與同步狀態（或唯讀）、群組的成員數。</summary>
    private void DescribeSources()
    {
        TimeZoneInfo zone = _services.Time.LocalTimeZone;
        foreach (ContactSourceViewModel source in Sources)
        {
            switch (source.Kind)
            {
                case ContactSourceKind.All:
                    source.Describe(ContactsStrings.Get("Source.All"), null);
                    break;
                case ContactSourceKind.Harvested:
                    source.Describe(ContactsStrings.Get("Source.Harvested"), null);
                    break;
                case ContactSourceKind.AddressBook when source.Book is { } book:
                    List<string> parts = [];
                    if (book.Account is { } account)
                    {
                        if (_accountNames.TryGetValue(account, out string? name))
                        {
                            parts.Add(name);
                        }

                        if (ContactSyncText.Status(_services.Sync?.StatusOf(account), book.LastSyncedAt, zone) is { } status)
                        {
                            parts.Add(status);
                        }
                    }
                    else
                    {
                        parts.Add(ContactsStrings.Get("Source.LocalOnly"));
                    }

                    if (book.IsReadOnly)
                    {
                        parts.Add(ContactsStrings.Get("Source.ReadOnly"));
                    }

                    source.Describe(ContactText.NameOf(book), string.Join(ContactsStrings.Get("Separator"), parts));
                    break;
                case ContactSourceKind.Group when source.Group is { } group:
                    string members = ContactsStrings.Format("Source.Members", group.MemberCount);
                    source.Describe(group.Name, group.HasPendingChanges ? members + ContactsStrings.Get("Separator") + ContactsStrings.Get("Row.Pending") : members);
                    break;
            }
        }
    }

    private void ApplyRows(IReadOnlyList<(ContactKey Key, Action<ContactRowViewModel> Update)> items)
    {
        var desired = new List<ContactRowViewModel>(items.Count);
        var seen = new HashSet<ContactKey>();
        foreach ((ContactKey key, Action<ContactRowViewModel> update) in items)
        {
            if (!seen.Add(key))
            {
                continue;
            }

            if (!_rowsByKey.TryGetValue(key, out ContactRowViewModel? row))
            {
                row = new ContactRowViewModel(key);
                _rowsByKey[key] = row;
            }

            update(row);
            desired.Add(row);
        }

        foreach (ContactKey gone in _rowsByKey.Keys.Where(key => !seen.Contains(key)).ToList())
        {
            _rowsByKey.Remove(gone);
        }

        bool rebuilt = !Rows.SequenceEqual(desired);
        if (rebuilt)
        {
            _syncing = true;
            try
            {
                Rows.Clear();
                foreach (ContactRowViewModel row in desired)
                {
                    Rows.Add(row);
                }
            }
            finally
            {
                _syncing = false;
            }
        }

        _hasRows = Rows.Count > 0;
        OnPropertyChanged(nameof(EmptyText));

        // 儲存之後要選取的聯絡人可能還不在這次讀到的清單中（讀取在儲存之前就開始了），那時保留到下一次讀取
        ContactRowViewModel? selection = _pendingSelection is { } pending && _rowsByKey.TryGetValue(pending, out ContactRowViewModel? saved)
            ? saved
            : _selectedRow is { } current ? _rowsByKey.GetValueOrDefault(current.Key) : null;
        if (selection is not null && selection.Key == _pendingSelection)
        {
            _pendingSelection = null;
        }

        _selection = [.. _selection.Where(row => _rowsByKey.ContainsKey(row.Key)).Select(row => _rowsByKey[row.Key])];
        OnPropertyChanged(nameof(Selection));
        OnPropertyChanged(nameof(IsMultipleSelection));
        OnPropertyChanged(nameof(MultipleSelectionText));

        // 同一列也重新讀取詳情：聯絡人的欄位、往來與討論串可能已經改變
        Select(selection);
        if (rebuilt)
        {
            // 清單控制項在重新排列時清除了選取；再通知一次讓它選回來
            OnPropertyChanged(nameof(SelectedRow));
        }
    }

    /// <summary>選取一列並讀取它的詳情；沒有選取時清除詳情。</summary>
    private void Select(ContactRowViewModel? row)
    {
        SetProperty(ref _selectedRow, row, nameof(SelectedRow));
        if (row is null)
        {
            _detailVersion++;
            Detail = null;
            CurrentDetailLoad = Task.CompletedTask;
            UpdateActions();
            return;
        }

        if (Detail is { } shown && shown.Key != row.Key)
        {
            Detail = null;
        }

        UpdateActions();
        CurrentDetailLoad = LoadDetailAsync(row.Key);
    }

    private async Task LoadDetailAsync(ContactKey key)
    {
        int version = ++_detailVersion;
        try
        {
            ContactDetailViewModel? detail = null;
            TimeZoneInfo zone = _services.Time.LocalTimeZone;
            if (key.Contact is { } id)
            {
                if (await _services.AddressBooks.GetContactAsync(id, _cancellation) is { } entry && BookOf(entry.AddressBook) is { } book)
                {
                    IReadOnlyList<string> addresses = [.. entry.Card.Emails.Select(email => email.Address).Where(address => address.Trim().Length > 0)];
                    ContactActivity activity = addresses.Count == 0 ? new ContactActivity([], []) : await _services.AddressBooks.GetActivityAsync(addresses, _cancellation);
                    string? account = book.Account is { } accountId && _accountNames.TryGetValue(accountId, out string? name) ? name : null;
                    IReadOnlyList<string> groups = [.. _groups.Where(group => entry.Groups.Contains(group.Id)).Select(group => group.Name)];
                    detail = new ContactDetailViewModel(entry, book, ContactText.NameOf(book), account, groups, activity, zone, _services.OpenThread);
                }
            }
            else if (await _services.Book.GetDetailsAsync(key, _cancellation) is { } details)
            {
                detail = new ContactDetailViewModel(details, zone, _services.OpenThread);
            }

            if (version == _detailVersion && !_disposed)
            {
                Detail = detail;
            }
        }
        catch (OperationCanceledException)
        {
            // 應用程式關閉中
        }
#pragma warning disable CA1031 // 讀取失敗的回報方式由呼叫端決定；不讓它成為未觀察的例外
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
        }
    }
}
