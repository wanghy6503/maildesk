using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Contacts;

/// <summary>聯絡人需要的服務。</summary>
/// <param name="Book">本機聯絡人：清單、詳情、寫入、匯入與匯出都只經由它。</param>
/// <param name="Files">匯入與匯出的檔案對話框與讀寫。</param>
/// <param name="Workspace">工作脈絡：聯絡人取代清單與閱讀區的顯示、搜尋往來的郵件。</param>
/// <param name="Confirmations">未儲存的變更、捨棄與刪除的確認對話框。</param>
/// <param name="Toasts">動作結果的短暫通知。</param>
/// <param name="Time">本機時區：往來與討論串的日期。</param>
/// <param name="Ui">介面執行緒的同步內容；聯絡人的變更通知轉到這裡。</param>
public sealed record ContactsServices(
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
}

/// <summary>
/// 聯絡人：工作區的一種模式（導覽軌的「聯絡人」，取代清單與閱讀區）。左側是可以搜尋的清單（手動聯絡人與往來擷取的位址，
/// 以位址去重），右側是選取的那一位的詳情或新增、編輯的表單；另有匯入與匯出 vCard。
/// </summary>
/// <remarks>
/// <para>
/// 清單在每次進入聯絡人時重新讀取（往來擷取隨收信改變），聯絡人改變時也重新讀取；讀取進行中的要求合併成讀取結束後的再一次。
/// 表單有未儲存的變更時，改選其他聯絡人、新增與匯入都先詢問（儲存、不要儲存、取消），取消表單時詢問是否捨棄；
/// 離開聯絡人模式（前往任何檢視或搜尋）不詢問也不捨棄，回來時表單仍在。
/// </para>
/// <para>只能在介面執行緒上使用。</para>
/// </remarks>
public sealed class ContactsViewModel : ObservableObject, IDisposable
{
    private readonly ContactsServices _services;
    private readonly Dictionary<ContactKey, ContactRowViewModel> _rowsByKey = [];
    private CancellationToken _cancellation = CancellationToken.None;
    private string _searchText = string.Empty;
    private bool _showHidden;
    private ContactRowViewModel? _selectedRow;
    private IReadOnlyList<ContactKey> _selection = [];
    private ContactDetailViewModel? _detail;
    private ContactEditorViewModel? _editor;
    private ContactKey? _pendingSelection;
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
        NewCommand = new AsyncRelayCommand(NewAsync);
        EditCommand = new AsyncRelayCommand(EditAsync, () => Detail is { IsManual: true });
        DeleteCommand = new AsyncRelayCommand(DeleteAsync, () => Detail is { IsManual: true });
        HideCommand = new AsyncRelayCommand(HideAsync, () => Detail is { IsManual: false, IsHidden: false });
        UnhideCommand = new AsyncRelayCommand(UnhideAsync, () => Detail is { IsManual: false, IsHidden: true });
        ShowAllMailCommand = new RelayCommand(ShowAllMail, () => Detail is not null);
        ImportCommand = new AsyncRelayCommand(ImportAsync);
        ExportAllCommand = new AsyncRelayCommand(() => ExportAsync(selectedOnly: false));
        ExportSelectedCommand = new AsyncRelayCommand(() => ExportAsync(selectedOnly: true), () => _selection.Count > 0);
        SaveCommand = new AsyncRelayCommand(async () => await SaveAsync());
        CancelEditCommand = new AsyncRelayCommand(CancelEditAsync);
    }

    /// <summary>「聯絡人」。</summary>
    public string Title { get; } = ContactsStrings.Get("Title");

    /// <summary>聯絡人只存在這台電腦、不與其他通訊錄同步的說明。</summary>
    public string LocalOnlyNotice { get; } = ContactsStrings.Get("LocalOnly");

    public string SearchName { get; } = ContactsStrings.Get("Search.Name");

    public string SearchPlaceholder { get; } = ContactsStrings.Get("Search.Placeholder");

    public string ShowHiddenLabel { get; } = ContactsStrings.Get("ShowHidden");

    public string ListName { get; } = ContactsStrings.Get("List.Name");

    public string DetailName { get; } = ContactsStrings.Get("Detail.Name");

    public string NoSelectionText { get; } = ContactsStrings.Get("NoSelection");

    public string NewLabel { get; } = ContactsStrings.Get("Action.New");

    public string ImportLabel { get; } = ContactsStrings.Get("Action.Import");

    public string ExportAllLabel { get; } = ContactsStrings.Get("Action.ExportAll");

    public string ExportSelectedLabel { get; } = ContactsStrings.Get("Action.ExportSelected");

    public string EditLabel { get; } = ContactsStrings.Get("Action.Edit");

    public string DeleteLabel { get; } = ContactsStrings.Get("Action.Delete");

    public string HideLabel { get; } = ContactsStrings.Get("Action.Hide");

    public string UnhideLabel { get; } = ContactsStrings.Get("Action.Unhide");

    public string ShowAllMailLabel { get; } = ContactsStrings.Get("Action.ShowAllMail");

    /// <summary>聯絡人正顯示在工作區中：導覽軌的項目是目前所在的項目。</summary>
    public bool IsCurrent => _services.Workspace.IsContactsShown;

    /// <summary>搜尋文字（名稱與位址的子字串）；改變時重新讀取清單。</summary>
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

    /// <summary>也列出隱藏的往來擷取位址（供取消隱藏）；改變時重新讀取清單。</summary>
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

    /// <summary>清單的列，依名稱排列。</summary>
    public ObservableCollection<ContactRowViewModel> Rows { get; } = [];

    /// <summary>清單是空的時的說明：沒有任何聯絡人，或沒有符合搜尋的聯絡人；清單有列時為 <see langword="null"/>。</summary>
    public string? EmptyText => _hasRows ? null : ContactsStrings.Get(SearchText.Trim().Length > 0 || ShowHidden ? "NoMatch" : "Empty");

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

    /// <summary>選取了不只一位聯絡人（例如為了匯出）：詳情改為說明選取的數量。</summary>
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
                EditCommand.NotifyCanExecuteChanged();
                DeleteCommand.NotifyCanExecuteChanged();
                HideCommand.NotifyCanExecuteChanged();
                UnhideCommand.NotifyCanExecuteChanged();
                ShowAllMailCommand.NotifyCanExecuteChanged();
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
            }
        }
    }

    public bool IsEditing => Editor is not null;

    public IAsyncRelayCommand NewCommand { get; }

    public IAsyncRelayCommand EditCommand { get; }

    public IAsyncRelayCommand DeleteCommand { get; }

    public IAsyncRelayCommand HideCommand { get; }

    public IAsyncRelayCommand UnhideCommand { get; }

    public IRelayCommand ShowAllMailCommand { get; }

    public IAsyncRelayCommand ImportCommand { get; }

    public IAsyncRelayCommand ExportAllCommand { get; }

    public IAsyncRelayCommand ExportSelectedCommand { get; }

    public IAsyncRelayCommand SaveCommand { get; }

    public IAsyncRelayCommand CancelEditCommand { get; }

    /// <summary>最近一次清單的讀取；供呼叫端等待。失敗交給 <see cref="ContactsServices.ReportFailure"/>，這個工作本身不會失敗。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    /// <summary>最近一次詳情的讀取；供呼叫端等待，這個工作本身不會失敗。</summary>
    public Task CurrentDetailLoad { get; private set; } = Task.CompletedTask;

    /// <summary>開始追蹤工作區的模式與聯絡人的改變；聯絡人已在顯示時立即讀取。只呼叫一次。</summary>
    public Task ActivateAsync(CancellationToken cancellationToken)
    {
        if (_activated)
        {
            return CurrentLoad;
        }

        _activated = true;
        _cancellation = cancellationToken;
        _services.Workspace.PropertyChanged += OnWorkspaceChanged;
        _services.Book.Changed += OnBookChanged;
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

    /// <summary>清單控制項回報目前選取的所有列（依清單順序）；匯出選取的項目以它為準。</summary>
    public void SetSelection(IReadOnlyList<ContactRowViewModel> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        _selection = [.. rows.Select(row => row.Key)];
        OnPropertyChanged(nameof(IsMultipleSelection));
        OnPropertyChanged(nameof(MultipleSelectionText));
        ExportSelectedCommand.NotifyCanExecuteChanged();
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
        Select(row);
        return true;
    }

    /// <summary>開啟新增的表單；正在編輯而有未儲存的變更時先詢問。</summary>
    public async Task NewAsync()
    {
        if (await LeaveEditorAsync())
        {
            Editor = CreateEditor(null, new ContactFields());
        }
    }

    /// <summary>以選取的手動聯絡人開啟編輯的表單；往來擷取的位址不能編輯。</summary>
    public async Task EditAsync()
    {
        if (Detail?.Details.Contact is not { } contact || !await LeaveEditorAsync())
        {
            return;
        }

        Editor = CreateEditor(contact.Id, contact.Fields);
    }

    /// <summary>
    /// 儲存表單：先以 <see cref="ContactValidation.Validate"/> 檢查，不能保存時在表單上列出原因；位址已屬於另一位聯絡人時同樣列出。
    /// 成功時關閉表單、選取儲存的聯絡人並以短暫通知說明。
    /// </summary>
    /// <returns>已儲存；不能保存或失敗時為 <see langword="false"/>（表單保持開啟）。</returns>
    public async Task<bool> SaveAsync()
    {
        if (Editor is not { } editor)
        {
            return true;
        }

        ContactFields fields = editor.Fields;
        IReadOnlyList<ContactProblem> problems = ContactValidation.Validate(fields);
        if (problems.Count > 0)
        {
            editor.ShowProblems(problems);
            return false;
        }

        try
        {
            Contact saved = editor.Contact is { } id
                ? await _services.Book.UpdateAsync(id, fields, _cancellation)
                : await _services.Book.CreateAsync(fields, _cancellation);
            Editor = null;
            _pendingSelection = ContactKey.Manual(saved.Id);
            ShowToast(ContactsStrings.Format("Done.Saved", NameOf(saved.Fields)));
            Refresh();
            return true;
        }
        catch (ContactValidationException exception)
        {
            editor.ShowProblems(exception.Problems);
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

    /// <summary>刪除選取的手動聯絡人（先確認）。</summary>
    public Task DeleteAsync() => RunAsync(async () =>
    {
        if (Detail?.Details.Contact is not { } contact
            || !await ConfirmAsync("Delete.Title", ContactsStrings.Format("Delete.Message", Detail.Title), "Delete.Primary", destructive: true))
        {
            return;
        }

        bool deleted = await _services.Book.DeleteAsync(contact.Id, _cancellation);
        ShowToast(deleted ? ContactsStrings.Format("Done.Deleted", NameOf(contact.Fields)) : ContactsStrings.Get("Gone"));
        Refresh();
    });

    /// <summary>隱藏選取的往來擷取位址；短暫通知提供「復原」。</summary>
    public Task HideAsync() => RunAsync(async () =>
    {
        if (Detail is not { IsManual: false, IsHidden: false } detail || detail.Key.Address is not { } address)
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
    public Task UnhideAsync() => RunAsync(async () =>
    {
        if (Detail is not { IsManual: false, IsHidden: true } detail || detail.Key.Address is not { } address)
        {
            return;
        }

        await _services.Book.UnhideAsync(address, _cancellation);
        ShowToast(ContactsStrings.Format("Done.Unhidden", address));
        Refresh();
    });

    /// <summary>
    /// 匯入 vCard：選擇檔案、讀取、匯入，結果以短暫通知說明（讀到的卡片數、新增、更新、沒有變更與略過的數量）。
    /// 正在編輯而有未儲存的變更時先詢問。
    /// </summary>
    public Task ImportAsync() => RunAsync(async () =>
    {
        if (!await LeaveEditorAsync() || _services.Files.ChooseImportFile() is not { } path)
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

        ContactImportResult result = await _services.Book.ImportVCardAsync(content, _cancellation);
        ShowToast(ImportText(result));
        Refresh();
    });

    /// <summary>
    /// 匯出 vCard：全部（清單中不含隱藏的位址）或選取的項目；沒有可以匯出的項目時說明而不開啟對話框。結果以短暫通知說明。
    /// </summary>
    public Task ExportAsync(bool selectedOnly) => RunAsync(async () =>
    {
        IReadOnlyCollection<ContactKey>? keys = selectedOnly ? _selection : null;
        if (keys is { Count: 0 })
        {
            return;
        }

        ContactExport export = await _services.Book.ExportVCardAsync(keys, _cancellation);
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

    /// <summary>
    /// 以所有郵件為範圍搜尋寄件者或收件者是選取的那一位的任何位址的郵件；工作區因此回到清單（搜尋結果）。
    /// </summary>
    public void ShowAllMail()
    {
        if (Detail is not { } detail)
        {
            return;
        }

        SearchNode query = SearchOr.Combine(detail.Details.Summary.Addresses.SelectMany(address => (SearchNode[])
        [
            new SearchTerm(SearchField.From, address, isPhrase: true),
            new SearchTerm(SearchField.To, address, isPhrase: true),
        ]))!;
        _services.Workspace.Search(new MailboxView(MailboxViewKind.AllMail) { SearchText = query.ToQueryText() });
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
            _services.Book.Changed -= OnBookChanged;
        }
    }

    internal static string ImportText(ContactImportResult result)
    {
        if (result.Cards == 0)
        {
            return ContactsStrings.Get("Import.Empty");
        }

        string text = ContactsStrings.Format("Import.Done", result.Cards, result.Created, result.Updated, result.Unchanged);
        return result.Skipped == 0 ? text : text + " " + ContactsStrings.Format("Import.Skipped", result.Skipped);
    }

    private static string NameOf(ContactFields fields) =>
        fields.DisplayName.Trim().Length > 0 ? fields.DisplayName.Trim() : fields.EmailAddresses.Count > 0 ? fields.EmailAddresses[0].Trim() : string.Empty;

    private ContactEditorViewModel CreateEditor(ContactId? contact, ContactFields fields) => new(contact, fields, SaveCommand, CancelEditCommand);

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
            Refresh();
        }
    }

    private void OnBookChanged(object? sender, EventArgs e) => _services.Ui.Post(_ => Refresh(), null);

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
                IReadOnlyList<ContactSummary> summaries = await _services.Book.ListAsync(SearchText, ShowHidden, _cancellation);
                if (!_disposed)
                {
                    Apply(summaries);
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

    private void Apply(IReadOnlyList<ContactSummary> summaries)
    {
        var desired = new List<ContactRowViewModel>(summaries.Count);
        var seen = new HashSet<ContactKey>();
        foreach (ContactSummary summary in summaries)
        {
            if (!_rowsByKey.TryGetValue(summary.Key, out ContactRowViewModel? row))
            {
                row = new ContactRowViewModel(summary);
                _rowsByKey[summary.Key] = row;
            }
            else
            {
                row.Update(summary);
            }

            seen.Add(summary.Key);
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
        _selection = [.. _selection.Where(_rowsByKey.ContainsKey)];
        OnPropertyChanged(nameof(IsMultipleSelection));
        OnPropertyChanged(nameof(MultipleSelectionText));
        ExportSelectedCommand.NotifyCanExecuteChanged();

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
            return;
        }

        if (Detail is { } shown && shown.Key != row.Key)
        {
            Detail = null;
        }

        CurrentDetailLoad = LoadDetailAsync(row.Key);
    }

    private async Task LoadDetailAsync(ContactKey key)
    {
        int version = ++_detailVersion;
        try
        {
            ContactDetails? details = await _services.Book.GetDetailsAsync(key, _cancellation);
            if (version == _detailVersion && !_disposed)
            {
                Detail = details is null ? null : new ContactDetailViewModel(details, _services.Time.LocalTimeZone, _services.OpenThread);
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
