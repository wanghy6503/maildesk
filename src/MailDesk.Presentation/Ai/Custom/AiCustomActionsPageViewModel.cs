using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Custom;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Ai.Custom;

/// <summary>清單的一列：自訂動作的名稱、適用範圍與輸出類型。</summary>
public sealed class AiCustomActionRowViewModel : ObservableObject
{
    private string _name = string.Empty;
    private string _detail = string.Empty;

    internal AiCustomActionRowViewModel(AiCustomAction action)
    {
        Id = action.Id;
        Update(action);
    }

    public AiCustomActionId Id { get; }

    public string Name
    {
        get => _name;
        private set => SetProperty(ref _name, value);
    }

    /// <summary>適用範圍與輸出類型，例如「單封郵件、整串 · 文字」。</summary>
    public string Detail
    {
        get => _detail;
        private set => SetProperty(ref _detail, value);
    }

    /// <summary>輔助技術的名稱：名稱與說明。</summary>
    public string AutomationName => AiCustomActionStrings.Format("Row.AutomationName", Name, Detail);

    internal void Update(AiCustomAction action)
    {
        Name = action.Name;
        Detail = AiCustomActionStrings.Format("Row.Detail", AiCustomActionText.Scopes(action.Scopes), AiCustomActionText.Output(action.Output));
        OnPropertyChanged(nameof(AutomationName));
    }
}

/// <summary>
/// AI 管理視窗的「自訂動作」分頁：左側是自訂動作的清單（新增、刪除、上移與下移，順序就是助手的動作清單中的順序），
/// 右側是選取的或新增中的自訂動作的編輯器（名稱、指示、適用範圍、輸出類型、模型與「預覽將送出的內容」）。
/// </summary>
/// <remarks>
/// <para>編輯器有未儲存的變更時，改選、新增與關閉視窗都先詢問（儲存、不要儲存、取消）。設定在別處改變時清單與編輯器自動更新，未儲存的欄位保留。</para>
/// <para>這個分頁只讀寫 AI 設定中的自訂動作，預覽只建構範本，不執行任何 AI；自訂動作不能取得工具或改變任何權限。</para>
/// </remarks>
public sealed class AiCustomActionsPageViewModel : AiSettingsPage
{
    private readonly IAiCustomActionService? _actions;
    private readonly Dictionary<AiCustomActionId, AiCustomActionRowViewModel> _rows = [];
    private AiCustomActionRowViewModel? _selected;
    private AiCustomActionEditorViewModel? _editor;

    // 正在同步清單：清單控制項在集合改變時可能暫時清除選取並寫回，這段期間忽略
    private bool _syncing;

    /// <param name="services">AI 設定的服務。</param>
    /// <param name="actions">自訂動作的服務（編輯器的預覽）；沒有時不能預覽。</param>
    /// <param name="context">分頁的環境。</param>
    public AiCustomActionsPageViewModel(AiSettingsServices services, IAiCustomActionService? actions, AiSettingsPageContext context)
        : base(services, context)
    {
        _actions = actions;
        NewCommand = new AsyncRelayCommand(NewAsync);
        SaveCommand = new RelayCommand(() => Save(), () => _editor is { IsValid: true, IsDirty: true });
        RevertCommand = new AsyncRelayCommand(RevertAsync, () => _editor is { IsDirty: true });
        DeleteCommand = new AsyncRelayCommand(DeleteAsync, () => _selected is not null);
        MoveUpCommand = new RelayCommand(() => Move(-1), () => _selected is { } row && Actions.IndexOf(row) > 0);
        MoveDownCommand = new RelayCommand(() => Move(1), () => _selected is { } row && Actions.IndexOf(row) is >= 0 and var index && index < Actions.Count - 1);
    }

    public override string Id => AiSettingsPageIds.CustomActions;

    public override string Title { get; } = AiCustomActionStrings.Get("Page.Title");

    /// <summary>自訂動作是什麼、出現在哪裡，以及它沒有任何工具。</summary>
    public string Intro { get; } = AiCustomActionStrings.Get("Page.Intro");

    public string ListName { get; } = AiCustomActionStrings.Get("List.Name");

    public string AddLabel { get; } = AiCustomActionStrings.Get("List.Add");

    public string DeleteLabel { get; } = AiCustomActionStrings.Get("List.Delete");

    public string MoveUpLabel { get; } = AiCustomActionStrings.Get("List.MoveUp");

    public string MoveDownLabel { get; } = AiCustomActionStrings.Get("List.MoveDown");

    public string NoSelectionText { get; } = AiCustomActionStrings.Get("NoSelection");

    public string SaveLabel { get; } = AiStrings.Get("Command.Save");

    public string RevertLabel { get; } = AiStrings.Get("Command.Revert");

    /// <summary>自訂動作，依保存的順序（助手的動作清單也依這個順序）。</summary>
    public ObservableCollection<AiCustomActionRowViewModel> Actions { get; } = [];

    /// <summary>沒有任何自訂動作時的說明；否則為 <see langword="null"/>。</summary>
    public string? EmptyText => Actions.Count == 0 && _editor is null ? AiCustomActionStrings.Get("List.Empty") : null;

    /// <summary>選取的自訂動作。改選時編輯器有未儲存的變更先詢問；取消時選取不變。</summary>
    public AiCustomActionRowViewModel? SelectedAction
    {
        get => _selected;
        set
        {
            if (!_syncing && !ReferenceEquals(value, _selected))
            {
                _ = ChangeSelectionAsync(value);
            }
        }
    }

    /// <summary>編輯器：選取的或新增中的自訂動作；兩者都沒有時為 <see langword="null"/>。</summary>
    public AiCustomActionEditorViewModel? Editor
    {
        get => _editor;
        private set
        {
            AiCustomActionEditorViewModel? previous = _editor;
            if (SetProperty(ref _editor, value))
            {
                if (previous is not null)
                {
                    previous.PropertyChanged -= OnEditorChanged;
                }

                if (value is not null)
                {
                    value.PropertyChanged += OnEditorChanged;
                }

                OnPropertyChanged(nameof(IsEditing));
                OnPropertyChanged(nameof(EmptyText));
                NotifyCommands();
            }
        }
    }

    public bool IsEditing => _editor is not null;

    public IAsyncRelayCommand NewCommand { get; }

    public IRelayCommand SaveCommand { get; }

    public IAsyncRelayCommand RevertCommand { get; }

    public IAsyncRelayCommand DeleteCommand { get; }

    public IRelayCommand MoveUpCommand { get; }

    public IRelayCommand MoveDownCommand { get; }

    public override Task LoadAsync()
    {
        Refresh(Current);
        if (_selected is null && _editor is null && Actions.Count > 0)
        {
            Select(Actions[0]);
        }

        return Task.CompletedTask;
    }

    public override Task<bool> ConfirmLeaveAsync() => LeaveEditorAsync();

    /// <summary>改選一個自訂動作；編輯器有未儲存的變更時先詢問，使用者取消時選取不變。</summary>
    /// <returns>選取已經改變（或本來就是它）。</returns>
    public async Task<bool> ChangeSelectionAsync(AiCustomActionRowViewModel? row)
    {
        if (ReferenceEquals(row, _selected) && _editor?.Action == row?.Id)
        {
            return true;
        }

        if (!await LeaveEditorAsync())
        {
            OnPropertyChanged(nameof(SelectedAction));
            return false;
        }

        Select(row);
        return true;
    }

    /// <summary>開啟新自訂動作的編輯器；有未儲存的變更時先詢問。</summary>
    public Task NewAsync() => RunAsync(async () =>
    {
        if (!await LeaveEditorAsync())
        {
            return;
        }

        Select(null);
        Editor = new AiCustomActionEditorViewModel(Services, _actions, null);
    });

    /// <summary>儲存編輯器：新增的自訂動作加在清單最後並選取它。內容有問題時不儲存。</summary>
    /// <returns>已儲存；不能儲存或失敗時為 <see langword="false"/>（編輯器保持原狀）。</returns>
    public bool Save()
    {
        if (_editor is not { } editor)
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
            AiCustomAction saved = editor.Save();
            Refresh(Current);
            SetProperty(ref _selected, _rows.GetValueOrDefault(saved.Id), nameof(SelectedAction));
            Editor = new AiCustomActionEditorViewModel(Services, _actions, Current.FindCustomAction(saved.Id) ?? saved);
            NotifyCommands();
            return true;
        }
        catch (KeyNotFoundException)
        {
            Editor = null;
            Message = AiStrings.Get("Gone");
            Refresh(Current);
            return false;
        }
        catch (ArgumentException)
        {
            editor.ShowSaveError();
            return false;
        }
#pragma warning disable CA1031 // 保存失敗（設定檔無法寫入）不得讓應用程式結束；設定維持原狀，記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Fail(exception);
            return false;
        }
    }

    /// <summary>捨棄編輯器的變更（先確認）：已保存的自訂動作回到保存的內容，新增中的關閉編輯器。</summary>
    public Task RevertAsync() => RunAsync(async () =>
    {
        if (_editor is not { IsDirty: true } editor
            || !await ConfirmAsync(AiStrings.Get("Discard.Title"), AiStrings.Get("Discard.Message"), AiStrings.Get("Discard.Primary"), destructive: true))
        {
            return;
        }

        Editor = editor.Action is { } id && Current.FindCustomAction(id) is { } saved ? new AiCustomActionEditorViewModel(Services, _actions, saved) : null;
    });

    /// <summary>刪除選取的自訂動作（先確認，預設按鈕是取消）。</summary>
    public Task DeleteAsync() => RunAsync(async () =>
    {
        if (_selected is not { } row
            || !await ConfirmAsync(AiCustomActionStrings.Format("Delete.Title", row.Name), AiCustomActionStrings.Get("Delete.Message"), AiCustomActionStrings.Get("Delete.Primary"), destructive: true))
        {
            return;
        }

        int index = Actions.IndexOf(row);

        // 先關閉被刪除的自訂動作的編輯器：重新整理時才不會把自己的刪除當成在別處被刪除；刪除失敗時放回原來的編輯器
        AiCustomActionEditorViewModel? editor = _editor;
        Editor = null;
        Run(() => Services.Settings.RemoveCustomAction(row.Id));
        Refresh(Current);
        if (Current.FindCustomAction(row.Id) is null)
        {
            Select(Actions.Count == 0 ? null : Actions[Math.Clamp(index, 0, Actions.Count - 1)]);
        }
        else
        {
            Editor = editor;
        }
    });

    protected override void Refresh(AiSettings settings)
    {
        SyncRows(settings);
        if (_editor is { } editor)
        {
            if (editor.Action is { } id)
            {
                if (settings.FindCustomAction(id) is { } saved)
                {
                    editor.Sync(settings, saved);
                }
                else
                {
                    // 編輯中的自訂動作在別處被刪除了
                    Select(null);
                    Message = AiStrings.Get("Gone");
                }
            }
            else
            {
                editor.Sync(settings, null);
            }
        }

        OnPropertyChanged(nameof(EmptyText));
        NotifyCommands();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Editor = null;
        }

        base.Dispose(disposing);
    }

    private void Select(AiCustomActionRowViewModel? row)
    {
        SetProperty(ref _selected, row, nameof(SelectedAction));
        Editor = row is not null && Current.FindCustomAction(row.Id) is { } action ? new AiCustomActionEditorViewModel(Services, _actions, action) : null;
        NotifyCommands();
    }

    /// <summary>把選取的自訂動作上移或下移一個位置；順序就是助手的動作清單中的順序。</summary>
    private void Move(int offset)
    {
        if (_selected is not { } row)
        {
            return;
        }

        int index = Actions.IndexOf(row);
        if (index < 0 || index + offset < 0 || index + offset >= Actions.Count)
        {
            return;
        }

        Run(() => Services.Settings.MoveCustomAction(row.Id, index + offset));
        Refresh(Current);
    }

    /// <summary>以移動與插入同步清單，選取的列的容器因此保留（清單控制項的選取與焦點不會跳掉）。</summary>
    private void SyncRows(AiSettings settings)
    {
        var desired = new List<AiCustomActionRowViewModel>(settings.CustomActions.Count);
        foreach (AiCustomAction action in settings.CustomActions)
        {
            if (_rows.TryGetValue(action.Id, out AiCustomActionRowViewModel? row))
            {
                row.Update(action);
            }
            else
            {
                row = new AiCustomActionRowViewModel(action);
                _rows[action.Id] = row;
            }

            desired.Add(row);
        }

        foreach (AiCustomActionId gone in _rows.Keys.Where(id => settings.FindCustomAction(id) is null).ToList())
        {
            _rows.Remove(gone);
        }

        _syncing = true;
        try
        {
            for (int index = 0; index < desired.Count; index++)
            {
                int existing = Actions.IndexOf(desired[index]);
                if (existing == index)
                {
                    continue;
                }

                if (existing >= 0)
                {
                    Actions.Move(existing, index);
                }
                else
                {
                    Actions.Insert(index, desired[index]);
                }
            }

            while (Actions.Count > desired.Count)
            {
                Actions.RemoveAt(Actions.Count - 1);
            }
        }
        finally
        {
            _syncing = false;
        }

        OnPropertyChanged(nameof(SelectedAction));
    }

    /// <summary>離開編輯器之前的詢問：沒有未儲存的變更時直接可以離開；否則詢問儲存、不要儲存或取消。</summary>
    /// <returns>可以離開（已儲存，或使用者選擇不要儲存）。</returns>
    private async Task<bool> LeaveEditorAsync()
    {
        if (_editor is not { IsDirty: true } || Context.Confirmations is not { } confirmations)
        {
            return true;
        }

        ConfirmationResult result = await confirmations.ConfirmAsync(
            new ConfirmationRequest(AiStrings.Get("Unsaved.Title"), AiCustomActionStrings.Get("Unsaved.Message"), AiStrings.Get("Unsaved.Save"))
            {
                SecondaryText = AiStrings.Get("Unsaved.Discard"),
            });
        return result.Choice switch
        {
            ConfirmationChoice.Primary => Save(),
            ConfirmationChoice.Secondary => true,
            _ => false,
        };
    }

    private void NotifyCommands()
    {
        SaveCommand.NotifyCanExecuteChanged();
        RevertCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
    }

    private void OnEditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AiCustomActionEditorViewModel.IsValid) or nameof(AiCustomActionEditorViewModel.IsDirty) or null or "")
        {
            NotifyCommands();
        }
    }
}
