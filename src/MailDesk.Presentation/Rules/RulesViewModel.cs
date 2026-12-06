using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Rules;

/// <summary>
/// 規則的管理介面（每個帳號一頁）：上方選擇帳號；左側是帳號的規則清單（名稱、啟用的開關、停用的原因），可以新增、複製、刪除與調整順序，
/// 下方是對資料夾重跑；右側是選取的規則的編輯器與模擬執行。說明規則只存在這台電腦、只套用於新到達的郵件。
/// </summary>
/// <remarks>
/// <para>
/// 以 <see cref="LoadAsync"/> 讀取帳號與規則；規則在別處改變（執行時的自動停用、另一個動作）或帳號與資料夾改變時自動重新讀取。
/// 編輯器有未儲存的變更時，改選其他規則、新增、複製與切換帳號都先詢問（儲存、不要儲存、取消）。
/// 任何寫入都讓帳號的規則版本加一（<see cref="Version"/> 是最近一次讀到的版本）。
/// </para>
/// <para>只能在介面執行緒上使用；不再使用時呼叫 <see cref="Dispose"/>（取消進行中的模擬與重跑、取消訂閱）。</para>
/// </remarks>
public sealed class RulesViewModel : ObservableObject, IDisposable
{
    private readonly RulesServices _services;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<RuleId, RuleRowViewModel> _rowsById = [];
    private RuleAccountOption? _account;
    private RuleRowViewModel? _selectedRow;
    private RuleEditorViewModel? _editor;
    private RuleId? _pendingSelection;
    private long _version;
    private string? _message;
    private bool _accountsLoaded;
    private bool _refreshing;
    private bool _refreshAgain;
    private bool _readingAccounts;
    private bool _readAccountsAgain;
    private bool _busy;

    // 正在同步帳號或規則的集合：清單與下拉選單在集合改變時可能暫時清除選取並寫回，這段期間忽略
    private bool _syncing;
    private bool _disposed;

    public RulesViewModel(RulesServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        Rerun = new RuleRerunViewModel(services, () => Confirmations, BeforeRerunAsync, _lifetime.Token);
        NewCommand = new AsyncRelayCommand(NewAsync, () => _account is not null);
        DuplicateCommand = new AsyncRelayCommand(DuplicateAsync, () => _selectedRow is not null);
        DeleteCommand = new AsyncRelayCommand(DeleteAsync, () => _selectedRow is not null);
        MoveUpCommand = new AsyncRelayCommand(() => MoveSelectedAsync(-1), () => SelectedIndex > 0);
        MoveDownCommand = new AsyncRelayCommand(() => MoveSelectedAsync(1), () => SelectedIndex >= 0 && SelectedIndex < Rows.Count - 1);
        SaveCommand = new AsyncRelayCommand(async () => await SaveAsync(), () => _editor is { IsValid: true, IsDirty: true });
        RevertCommand = new AsyncRelayCommand(RevertAsync, () => _editor is { IsDirty: true } or { IsNew: true });
        services.Rules.Changed += OnRulesChanged;
        services.Directory.Changed += OnDirectoryChanged;
    }

    public string Title { get; } = RuleStrings.Get("Title");

    /// <summary>規則只存在這台電腦、只套用於新到達的郵件的說明。</summary>
    public string LocalOnlyNotice { get; } = RuleStrings.Get("LocalOnly");

    public string AccountLabel { get; } = RuleStrings.Get("Account.Label");

    public string ListName { get; } = RuleStrings.Get("List.Name");

    public string NoSelectionText { get; } = RuleStrings.Get("Editor.NoSelection");

    public string NewLabel { get; } = RuleStrings.Get("Command.New");

    public string DuplicateLabel { get; } = RuleStrings.Get("Command.Duplicate");

    public string DeleteLabel { get; } = RuleStrings.Get("Command.Delete");

    public string MoveUpLabel { get; } = RuleStrings.Get("Command.MoveUp");

    public string MoveDownLabel { get; } = RuleStrings.Get("Command.MoveDown");

    public string SaveLabel { get; } = RuleStrings.Get("Command.Save");

    public string RevertLabel { get; } = RuleStrings.Get("Command.Revert");

    /// <summary>確認對話框（刪除、未儲存的變更、重跑）；由承載者設定為顯示在它所在視窗上的服務。</summary>
    public ConfirmationService? Confirmations { get; set; }

    /// <summary>帳號，依導覽的順序。</summary>
    public ObservableCollection<RuleAccountOption> Accounts { get; } = [];

    /// <summary>
    /// 顯示的帳號。改選時編輯器有未儲存的變更先詢問；詢問期間與取消時不變，下拉選單以這個屬性的變更通知選回原本的帳號。
    /// </summary>
    public RuleAccountOption? SelectedAccount
    {
        get => _account;
        set
        {
            if (!_syncing && !ReferenceEquals(value, _account))
            {
                _ = ChangeAccountAsync(value);
            }
        }
    }

    /// <summary>沒有任何帳號時的說明；有帳號（或還在讀取）時為 <see langword="null"/>。</summary>
    public string? NoAccountsText => _accountsLoaded && Accounts.Count == 0 ? RuleStrings.Get("NoAccounts") : null;

    /// <summary>帳號的規則，依順序。</summary>
    public ObservableCollection<RuleRowViewModel> Rows { get; } = [];

    /// <summary>帳號沒有規則時的說明；否則為 <see langword="null"/>。</summary>
    public string? EmptyText => _account is not null && Rows.Count == 0 ? RuleStrings.Get("List.Empty") : null;

    /// <summary>
    /// 選取的規則（清單控制項的目前項目），編輯器顯示它。改選時編輯器有未儲存的變更先詢問；取消時選取不變，
    /// 清單控制項以這個屬性的變更通知選回原本的列。
    /// </summary>
    public RuleRowViewModel? SelectedRow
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

    /// <summary>編輯器：選取的規則或新增中的規則；兩者都沒有時為 <see langword="null"/>。</summary>
    public RuleEditorViewModel? Editor
    {
        get => _editor;
        private set
        {
            RuleEditorViewModel? previous = _editor;
            if (SetProperty(ref _editor, value))
            {
                if (previous is not null)
                {
                    previous.PropertyChanged -= OnEditorChanged;
                    previous.Simulation.Stop();
                }

                if (value is not null)
                {
                    value.PropertyChanged += OnEditorChanged;
                }

                OnPropertyChanged(nameof(IsEditing));
                SaveCommand.NotifyCanExecuteChanged();
                RevertCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsEditing => _editor is not null;

    /// <summary>最近一次讀到的帳號的規則版本。</summary>
    public long Version
    {
        get => _version;
        private set => SetProperty(ref _version, value);
    }

    /// <summary>清單動作的就地說明（例如規則已不存在、無法啟用的原因）；下一個動作時清除。</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>對資料夾重跑（帳號層級）。</summary>
    public RuleRerunViewModel Rerun { get; }

    public IAsyncRelayCommand NewCommand { get; }

    public IAsyncRelayCommand DuplicateCommand { get; }

    public IAsyncRelayCommand DeleteCommand { get; }

    public IAsyncRelayCommand MoveUpCommand { get; }

    public IAsyncRelayCommand MoveDownCommand { get; }

    public IAsyncRelayCommand SaveCommand { get; }

    public IAsyncRelayCommand RevertCommand { get; }

    /// <summary>最近一次規則的讀取；供呼叫端等待，這個工作本身不會失敗（失敗交給 <see cref="RulesServices.ReportFailure"/>）。</summary>
    public Task CurrentLoad { get; private set; } = Task.CompletedTask;

    private int SelectedIndex => _selectedRow is null ? -1 : Rows.IndexOf(_selectedRow);

    private CancellationToken Lifetime => _lifetime.Token;

    /// <summary>讀取帳號與規則：顯示 <paramref name="account"/>（沒有指定或不存在時是第一個帳號），並選取 <paramref name="rule"/>。</summary>
    public async Task LoadAsync(AccountId? account = null, RuleId? rule = null)
    {
        await ReadAccountsAsync();
        await ShowAsync(account, rule);
    }

    /// <summary>
    /// 切到帳號並選取規則（停用通知的「開啟規則」）。切換時編輯器有未儲存的變更先詢問，取消時不切換；
    /// 規則已不存在時以 <see cref="Message"/> 說明。
    /// </summary>
    public async Task ShowAsync(AccountId? account, RuleId? rule)
    {
        if (account is { } id)
        {
            if (Accounts.FirstOrDefault(option => option.Id == id) is not { } option)
            {
                Message = RuleStrings.Get("AccountGone");
                return;
            }

            if (!await ChangeAccountAsync(option))
            {
                return;
            }
        }

        await RefreshRulesAsync();
        if (rule is not { } wanted)
        {
            return;
        }

        if (_rowsById.TryGetValue(wanted, out RuleRowViewModel? row))
        {
            await ChangeSelectionAsync(row);
        }
        else
        {
            Message = RuleStrings.Get("Gone");
        }
    }

    /// <summary>改為顯示另一個帳號；編輯器有未儲存的變更時先詢問。</summary>
    /// <returns>帳號已經改變（或本來就是它）。</returns>
    public async Task<bool> ChangeAccountAsync(RuleAccountOption? account)
    {
        if (account?.Id == _account?.Id)
        {
            SetProperty(ref _account, account, nameof(SelectedAccount));
            return true;
        }

        if (!await LeaveEditorAsync())
        {
            OnPropertyChanged(nameof(SelectedAccount));
            return false;
        }

        ShowAccount(account);
        await RefreshRulesAsync();
        return true;
    }

    /// <summary>改選一條規則；編輯器有未儲存的變更時先詢問，使用者取消時選取不變。</summary>
    /// <returns>選取已經改變（或本來就是它）。</returns>
    public async Task<bool> ChangeSelectionAsync(RuleRowViewModel? row)
    {
        if (ReferenceEquals(row, _selectedRow) && _editor?.Rule == row?.Id)
        {
            return true;
        }

        if (!await LeaveEditorAsync())
        {
            OnPropertyChanged(nameof(SelectedRow));
            return false;
        }

        _pendingSelection = null;
        Select(row);
        return true;
    }

    /// <summary>開啟新規則的編輯器（名稱待輸入、一個空白的條件、一個標為已讀的動作）；正在編輯而有未儲存的變更時先詢問。</summary>
    public Task NewAsync() => RunAsync(async () =>
    {
        if (_account is not { } account || !await LeaveEditorAsync())
        {
            return;
        }

        Select(null);
        Editor = CreateEditor(account, null, RuleEditorViewModel.NewDefinition, alwaysDirty: false);
    });

    /// <summary>以選取的規則（儲存的內容）開啟一條新規則的編輯器，名稱加上「（副本）」；儲存之後才建立，加在清單最後。</summary>
    public Task DuplicateAsync() => RunAsync(async () =>
    {
        if (_account is not { } account || _selectedRow is not { } row || !await LeaveEditorAsync())
        {
            return;
        }

        MailRule source = row.Rule;
        Select(null);
        Editor = CreateEditor(account, null, source.Definition with { Name = RuleStrings.Format("CopyName", source.Name) }, alwaysDirty: true);
    });

    /// <summary>刪除選取的規則（先確認，預設按鈕是取消）；之後選取同一個位置的規則。</summary>
    public Task DeleteAsync() => RunAsync(async () =>
    {
        if (_selectedRow is not { } row || Confirmations is not { } confirmations)
        {
            return;
        }

        ConfirmationResult answer = await confirmations.ConfirmAsync(new ConfirmationRequest(
            RuleStrings.Format("Delete.Title", row.Name),
            RuleStrings.Get("Delete.Message"),
            RuleStrings.Get("Delete.Primary"))
        {
            IsDestructive = true,
        });
        if (answer.Choice != ConfirmationChoice.Primary)
        {
            return;
        }

        int index = Rows.IndexOf(row);
        RuleRowViewModel? next = index + 1 < Rows.Count ? Rows[index + 1] : index > 0 ? Rows[index - 1] : null;
        await _services.Rules.DeleteAsync(row.Id, Lifetime);
        _pendingSelection = next?.Id;
        Select(null);
        await RefreshRulesAsync();
    });

    /// <summary>
    /// 把清單中位置 <paramref name="from"/> 的規則移到位置 <paramref name="to"/>（拖曳與鍵盤調整順序）；選取不變。
    /// 位置超出範圍或相同時不做任何事。
    /// </summary>
    public Task MoveAsync(int from, int to) => RunAsync(() => MoveCoreAsync(from, to));

    /// <summary>
    /// 儲存編輯器的內容：新增的規則加在清單最後並選取它。內容有問題時不儲存（<see cref="RuleEditorViewModel.Problems"/> 說明原因）；
    /// 儲存端拒絕時（例如目的地在這段期間被刪除）把它的原因加入編輯器。
    /// </summary>
    /// <returns>已儲存；不能儲存或失敗時為 <see langword="false"/>（編輯器保持原狀）。</returns>
    public async Task<bool> SaveAsync()
    {
        if (_editor is not { } editor || _account is not { } account)
        {
            return true;
        }

        if (!editor.IsValid)
        {
            return false;
        }

        Message = null;
        try
        {
            MailRule saved = editor.Rule is { } id
                ? await _services.Rules.UpdateAsync(id, editor.Definition, Lifetime)
                : await _services.Rules.CreateAsync(editor.Account, editor.Definition, Lifetime);
            if (saved.Account == account.Id)
            {
                Editor = CreateEditor(account, saved, saved.Definition, alwaysDirty: false);
                _pendingSelection = saved.Id;
            }

            await RefreshRulesAsync();
            return true;
        }
        catch (RuleValidationException exception)
        {
            editor.ShowProblems(exception.Problems);
            return false;
        }
        catch (KeyNotFoundException)
        {
            Editor = null;
            Message = RuleStrings.Get(editor.IsNew ? "AccountGone" : "Gone");
            await RefreshRulesAsync();
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
#pragma warning disable CA1031 // 儲存的非預期失敗不得讓應用程式結束；記錄並就地說明，編輯器保持原狀
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Fail(exception);
            return false;
        }
    }

    /// <summary>捨棄編輯器的變更（有變更時先確認）：已儲存的規則回到儲存的內容，新增中的規則關閉編輯器。</summary>
    public Task RevertAsync() => RunAsync(async () =>
    {
        if (_editor is not { } editor || _account is not { } account)
        {
            return;
        }

        if (editor.IsDirty && !await ConfirmAsync(RuleStrings.Get("Discard.Title"), RuleStrings.Get("Discard.Message"), RuleStrings.Get("Discard.Primary"), destructive: true))
        {
            return;
        }

        Editor = _selectedRow is { } row && editor.Rule == row.Id ? CreateEditor(account, row.Rule, row.Rule.Definition, alwaysDirty: false) : null;
    });

    /// <summary>
    /// 清單的開關：只改變規則的啟用狀態（其他內容維持儲存的值）。改為啟用時清除自動停用的原因；
    /// 內容已經不合法而不能啟用時（例如目的地已不存在），開關回到停用並以 <see cref="Message"/> 說明。
    /// </summary>
    public async Task SetEnabledAsync(RuleRowViewModel row, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(row);
        Message = null;
        try
        {
            await _services.Rules.UpdateAsync(row.Id, row.Rule.Definition with { Enabled = enabled }, Lifetime);
            await RefreshRulesAsync();
        }
        catch (RuleValidationException exception)
        {
            row.Restore();
            string reason = exception.Problems.Count > 0 ? RuleText.Problem(exception.Problems[0]) : RuleStrings.Get("Failed");
            Message = RuleStrings.Format("EnableFailed", row.Name, reason);
        }
        catch (KeyNotFoundException)
        {
            Message = RuleStrings.Get("Gone");
            await RefreshRulesAsync();
        }
        catch (OperationCanceledException)
        {
            // 視窗關閉中
        }
#pragma warning disable CA1031 // 寫入的非預期失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            row.Restore();
            Fail(exception);
        }
    }

    /// <summary>
    /// 關閉前的確認：重跑進行中時確認停止（已處理的不復原），編輯器有未儲存的變更時詢問儲存、不要儲存或取消。
    /// </summary>
    /// <returns>可以關閉。</returns>
    public async Task<bool> ConfirmCloseAsync()
    {
        if (Rerun.IsRunning)
        {
            if (!await ConfirmAsync(RuleStrings.Get("Close.Rerun.Title"), RuleStrings.Get("Close.Rerun.Message"), RuleStrings.Get("Close.Rerun.Primary"), destructive: true))
            {
                return false;
            }

            Rerun.Stop();
        }

        return await LeaveEditorAsync();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _services.Rules.Changed -= OnRulesChanged;
        _services.Directory.Changed -= OnDirectoryChanged;
        Editor = null;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private static bool SameOption(RuleAccountOption left, RuleAccountOption right) =>
        left.Id == right.Id
        && left.Text == right.Text
        && left.UsesLabels == right.UsesLabels
        && left.Folders.SequenceEqual(right.Folders)
        && left.Destinations.SequenceEqual(right.Destinations);

    private RuleEditorViewModel CreateEditor(RuleAccountOption account, MailRule? rule, RuleDefinition definition, bool alwaysDirty) =>
        new(_services, account, rule, definition, alwaysDirty, Lifetime);

    /// <summary>重跑使用已儲存的規則：編輯器有未儲存的變更時詢問先儲存、不儲存繼續或取消。</summary>
    private async Task<bool> BeforeRerunAsync()
    {
        if (_editor is not { IsDirty: true } || Confirmations is not { } confirmations)
        {
            return true;
        }

        ConfirmationResult result = await confirmations.ConfirmAsync(
            new ConfirmationRequest(RuleStrings.Get("Rerun.SaveFirst.Title"), RuleStrings.Get("Rerun.SaveFirst.Message"), RuleStrings.Get("Rerun.SaveFirst.Save"))
            {
                SecondaryText = RuleStrings.Get("Rerun.SaveFirst.Skip"),
            });
        return result.Choice switch
        {
            ConfirmationChoice.Primary => await SaveAsync(),
            ConfirmationChoice.Secondary => true,
            _ => false,
        };
    }

    /// <summary>
    /// 離開編輯器之前的詢問：沒有編輯器或沒有未儲存的變更時直接可以離開；否則詢問儲存、不要儲存或取消。
    /// </summary>
    /// <returns>可以離開（已儲存，或使用者選擇不要儲存）。</returns>
    private async Task<bool> LeaveEditorAsync()
    {
        if (_editor is not { IsDirty: true } || Confirmations is not { } confirmations)
        {
            return true;
        }

        ConfirmationResult result = await confirmations.ConfirmAsync(
            new ConfirmationRequest(RuleStrings.Get("Unsaved.Title"), RuleStrings.Get("Unsaved.Message"), RuleStrings.Get("Unsaved.Save"))
            {
                SecondaryText = RuleStrings.Get("Unsaved.Discard"),
            });
        return result.Choice switch
        {
            ConfirmationChoice.Primary => await SaveAsync(),
            ConfirmationChoice.Secondary => true,
            _ => false,
        };
    }

    private async Task<bool> ConfirmAsync(string title, string message, string primary, bool destructive)
    {
        if (Confirmations is not { } confirmations)
        {
            return false;
        }

        ConfirmationResult result = await confirmations.ConfirmAsync(new ConfirmationRequest(title, message, primary) { IsDestructive = destructive });
        return result.Choice == ConfirmationChoice.Primary;
    }

    private async Task MoveSelectedAsync(int offset)
    {
        int index = SelectedIndex;
        if (index >= 0)
        {
            await RunAsync(() => MoveCoreAsync(index, index + offset));
        }
    }

    private async Task MoveCoreAsync(int from, int to)
    {
        if (_account is not { } account || from == to || from < 0 || to < 0 || from >= Rows.Count || to >= Rows.Count)
        {
            return;
        }

        List<RuleId> order = [.. Rows.Select(row => row.Id)];
        RuleId moved = order[from];
        order.RemoveAt(from);
        order.Insert(to, moved);
        Message = null;
        try
        {
            await _services.Rules.ReorderAsync(account.Id, order, Lifetime);
        }
        catch (ArgumentException)
        {
            // 規則在別處新增或刪除了：清單重新讀取之後再調整
        }

        await RefreshRulesAsync();
    }

    /// <summary>一次只執行一個清單動作，執行中再要求的動作被忽略；非預期的失敗記錄並就地說明。</summary>
    private async Task RunAsync(Func<Task> action)
    {
        if (_busy || _disposed)
        {
            return;
        }

        _busy = true;
        try
        {
            Message = null;
            await action();
        }
        catch (KeyNotFoundException)
        {
            Message = RuleStrings.Get("Gone");
            await RefreshRulesAsync();
        }
        catch (OperationCanceledException)
        {
            // 視窗關閉中
        }
#pragma warning disable CA1031 // 動作的非預期失敗不得讓應用程式結束；記錄並就地說明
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
        Message = RuleStrings.Get("Failed");
    }

    private void ShowAccount(RuleAccountOption? account)
    {
        SetProperty(ref _account, account, nameof(SelectedAccount));
        Editor = null;
        Select(null);
        _rowsById.Clear();
        _syncing = true;
        try
        {
            Rows.Clear();
        }
        finally
        {
            _syncing = false;
        }

        Version = 0;
        OnPropertyChanged(nameof(EmptyText));
        Rerun.SetAccount(account, 0);
        NewCommand.NotifyCanExecuteChanged();
    }

    /// <summary>選取一列並以它的儲存內容開啟編輯器（編輯器已經是這條規則時保留）；沒有選取時關閉已儲存規則的編輯器。</summary>
    private void Select(RuleRowViewModel? row)
    {
        SetProperty(ref _selectedRow, row, nameof(SelectedRow));
        if (_editor?.Rule != row?.Id)
        {
            Editor = row is null || _account is not { } account ? null : CreateEditor(account, row.Rule, row.Rule.Definition, alwaysDirty: false);
        }

        DuplicateCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
    }

    /// <summary>讀取顯示中的帳號的規則；已經在讀取時只記下要再讀一次，要求因此合併。傳回的工作在最後一次讀取完成時完成。</summary>
    private Task RefreshRulesAsync()
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        if (_refreshing)
        {
            _refreshAgain = true;
            return CurrentLoad;
        }

        _refreshing = true;
        CurrentLoad = RefreshLoopAsync();
        return CurrentLoad;
    }

    private async Task RefreshLoopAsync()
    {
        try
        {
            do
            {
                _refreshAgain = false;
                if (_account is not { } account)
                {
                    continue;
                }

                RuleSet set = await _services.Rules.GetRulesAsync(account.Id, Lifetime);
                if (_disposed)
                {
                    return;
                }

                if (_account?.Id == account.Id)
                {
                    Apply(set);
                }
            }
            while (_refreshAgain && !_disposed);
        }
        catch (OperationCanceledException)
        {
            // 視窗關閉中
        }
#pragma warning disable CA1031 // 讀取失敗不得成為未觀察的例外；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Fail(exception);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void Apply(RuleSet set)
    {
        Version = set.Version;
        var desired = new List<RuleRowViewModel>(set.Rules.Count);
        foreach (MailRule rule in set.Rules)
        {
            if (_rowsById.TryGetValue(rule.Id, out RuleRowViewModel? row))
            {
                row.Update(rule);
            }
            else
            {
                row = new RuleRowViewModel(rule, SetEnabledAsync);
                _rowsById[rule.Id] = row;
            }

            desired.Add(row);
        }

        foreach (RuleId gone in _rowsById.Keys.Where(id => set.Rules.All(rule => rule.Id != id)).ToList())
        {
            _rowsById.Remove(gone);
        }

        // 以移動與插入同步清單，選取的列的容器因此保留（清單控制項的選取與焦點不會跳掉）
        _syncing = true;
        try
        {
            for (int index = 0; index < desired.Count; index++)
            {
                int existing = Rows.IndexOf(desired[index]);
                if (existing == index)
                {
                    continue;
                }

                if (existing >= 0)
                {
                    Rows.Move(existing, index);
                }
                else
                {
                    Rows.Insert(index, desired[index]);
                }
            }

            while (Rows.Count > desired.Count)
            {
                Rows.RemoveAt(Rows.Count - 1);
            }
        }
        finally
        {
            _syncing = false;
        }

        OnPropertyChanged(nameof(EmptyText));
        Rerun.SetAccount(_account, set.Rules.Count(rule => rule.Enabled));

        RuleRowViewModel? target = _pendingSelection is { } pending
            ? _rowsById.GetValueOrDefault(pending)
            : _selectedRow is { } current ? _rowsById.GetValueOrDefault(current.Id) : null;
        _pendingSelection = null;
        if (_selectedRow is not null && target is null && _editor?.Rule == _selectedRow.Id)
        {
            // 編輯中的規則在別處被刪除了
            Message = RuleStrings.Get("Gone");
        }

        Select(target);
        if (target is not null && _editor is { } editor && editor.Rule == target.Id && editor.StoredModifiedAt != target.Rule.ModifiedAt
            && _account is { } account)
        {
            // 規則在別處改變（清單的開關、執行時的自動停用）：沒有未儲存的變更時直接顯示新的內容，有時只同步啟用狀態
            if (editor.IsDirty)
            {
                editor.SyncEnabled(target.Rule);
            }
            else
            {
                Editor = CreateEditor(account, target.Rule, target.Rule.Definition, alwaysDirty: false);
            }
        }

        // 清單控制項在集合改變時可能清除了選取；再通知一次讓它選回來
        OnPropertyChanged(nameof(SelectedRow));
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
    }

    private async Task ReadAccountsAsync()
    {
        if (_readingAccounts)
        {
            _readAccountsAgain = true;
            return;
        }

        _readingAccounts = true;
        try
        {
            do
            {
                _readAccountsAgain = false;
                MailboxDirectory directory = await _services.Directory.GetAsync(Lifetime);
                if (_disposed)
                {
                    return;
                }

                ApplyAccounts([.. directory.Accounts.Select(RuleAccountOption.From)]);
            }
            while (_readAccountsAgain && !_disposed);
        }
        finally
        {
            _readingAccounts = false;
        }
    }

    private void ApplyAccounts(IReadOnlyList<RuleAccountOption> options)
    {
        // 內容沒有改變的帳號保留原本的物件（目錄常因計數而改變），編輯器與下拉選單因此不受影響
        var merged = options.Select(option => Accounts.FirstOrDefault(existing => SameOption(existing, option)) ?? option).ToList();
        if (!Accounts.SequenceEqual(merged))
        {
            _syncing = true;
            try
            {
                Accounts.Clear();
                foreach (RuleAccountOption option in merged)
                {
                    Accounts.Add(option);
                }
            }
            finally
            {
                _syncing = false;
            }

            // 下拉選單在清除集合時清除了選取；再通知一次讓它選回顯示中的帳號
            OnPropertyChanged(nameof(SelectedAccount));
        }

        _accountsLoaded = true;
        OnPropertyChanged(nameof(NoAccountsText));
        if (_account is null)
        {
            if (merged.Count > 0)
            {
                ShowAccount(merged[0]);
            }

            return;
        }

        if (merged.FirstOrDefault(option => option.Id == _account.Id) is not { } same)
        {
            // 顯示中的帳號被移除了：改為顯示第一個帳號，未儲存的變更無法保留
            Message = RuleStrings.Get("AccountGone");
            ShowAccount(merged.Count > 0 ? merged[0] : null);
            _ = RefreshRulesAsync();
            return;
        }

        if (!ReferenceEquals(same, _account))
        {
            // 資料夾改變了：模擬與重跑的資料夾、目的地跟著更新；沒有未儲存的變更時編輯器以新的目的地重建
            SetProperty(ref _account, same, nameof(SelectedAccount));
            Rerun.SetAccount(same, Rows.Count(row => row.Rule.Enabled));
            if (_editor is { IsDirty: false } editor)
            {
                Editor = editor.Rule is not null && _selectedRow is { } row
                    ? CreateEditor(same, row.Rule, row.Rule.Definition, alwaysDirty: false)
                    : editor.IsNew ? CreateEditor(same, null, editor.Definition, alwaysDirty: false) : null;
            }
        }
    }

    private void OnEditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RuleEditorViewModel.IsValid) or nameof(RuleEditorViewModel.IsDirty) or null or "")
        {
            SaveCommand.NotifyCanExecuteChanged();
            RevertCommand.NotifyCanExecuteChanged();
        }
    }

    private void OnRulesChanged(object? sender, RulesChangedEventArgs e) => _services.Ui.Post(
        _ =>
        {
            if (!_disposed && e.Account == _account?.Id)
            {
                _ = RefreshRulesAsync();
            }
        },
        null);

    private void OnDirectoryChanged(object? sender, EventArgs e) => _services.Ui.Post(_ => _ = ObserveAccountsAsync(), null);

    private async Task ObserveAccountsAsync()
    {
        if (_disposed || !_accountsLoaded)
        {
            return;
        }

        try
        {
            await ReadAccountsAsync();
        }
        catch (OperationCanceledException)
        {
            // 視窗關閉中
        }
#pragma warning disable CA1031 // 讀取失敗不得成為未觀察的例外；記錄後繼續使用原本的帳號清單
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
        }
    }
}
