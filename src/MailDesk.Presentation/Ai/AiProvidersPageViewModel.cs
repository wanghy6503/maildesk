using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Ai;

/// <summary>供應者清單的一列。</summary>
public sealed class AiProviderRowViewModel : ObservableObject
{
    private string _name = string.Empty;
    private string _detail = string.Empty;

    internal AiProviderRowViewModel(AiProviderSettings provider)
    {
        Id = provider.Id;
        Update(provider);
    }

    public AiProviderId Id { get; }

    public string Name
    {
        get => _name;
        private set => SetProperty(ref _name, value);
    }

    /// <summary>種類、主機、位置與金鑰的狀態，例如「OpenAI 相容 · 127.0.0.1 · 本機 · 沒有金鑰」。</summary>
    public string Detail
    {
        get => _detail;
        private set => SetProperty(ref _detail, value);
    }

    public string AutomationName => AiStrings.Format("Provider.Row.Name", Name, Detail);

    internal void Update(AiProviderSettings provider)
    {
        Name = provider.Name;
        string location = provider.Endpoint is { } endpoint
            ? AiStrings.Format("Provider.Row.Endpoint", endpoint.Host, AiText.Location(endpoint.IsLoopback))
            : AiStrings.Get("Provider.Row.InvalidAddress");
        Detail = AiStrings.Format("Provider.Row.Detail", AiText.Kind(provider.Kind), location, AiText.KeyState(provider.KeyState));
        OnPropertyChanged(nameof(AutomationName));
    }
}

/// <summary>一個供應者的模型設定檔清單的一列。</summary>
public sealed class AiModelRowViewModel : ObservableObject
{
    private string _name = string.Empty;
    private string _detail = string.Empty;

    internal AiModelRowViewModel(AiModelProfile profile, bool isDefault)
    {
        Id = profile.Id;
        Update(profile, isDefault);
    }

    public AiModelProfileId Id { get; }

    public string Name
    {
        get => _name;
        private set => SetProperty(ref _name, value);
    }

    /// <summary>模型識別碼、輸出上限、版本與是否為預設模型。</summary>
    public string Detail
    {
        get => _detail;
        private set => SetProperty(ref _detail, value);
    }

    public string AutomationName => AiStrings.Format("Model.Row.Name", Name, Detail);

    internal void Update(AiModelProfile profile, bool isDefault)
    {
        Name = profile.DisplayName;
        string detail = AiStrings.Format("Model.Row.Detail", profile.ModelId, AiText.Tokens(profile.MaxOutputTokens), profile.Version);
        Detail = isDefault ? AiStrings.Format("Model.Row.Default", detail) : detail;
        OnPropertyChanged(nameof(AutomationName));
    }
}

/// <summary>範本建議的模型：模型識別碼與用途。</summary>
/// <param name="ModelId">模型識別碼。</param>
/// <param name="Text">顯示的文字，例如「claude-haiku-5-5（大量與低延遲）」。</param>
public sealed record AiSuggestedModelOption(string ModelId, string Text)
{
    public override string ToString() => Text;
}

/// <summary>
/// 「供應者與模型」分頁：左側是供應者清單（從範本新增、刪除），右側是選取的供應者的編輯器（名稱、基底網址、金鑰、每次送出前確認）
/// 與它的模型設定檔（取得模型清單或手動填寫、建議的模型、設定檔的編輯器與連線測試）。
/// </summary>
/// <remarks>
/// <para>
/// 供應者或模型設定檔的編輯器有未儲存的變更時，改選、新增與關閉視窗都先詢問（儲存、不要儲存、取消）。
/// 設定在別處改變（閘道記住同意、資料外傳分頁撤回同意）時清單與編輯器的狀態自動更新，未儲存的欄位保留。
/// </para>
/// <para>新增第一個模型設定檔而還沒有預設模型時，它同時成為預設模型，AI 因此立即可以使用（以 <see cref="AiSettingsPage.Message"/> 說明）。</para>
/// </remarks>
public sealed class AiProvidersPageViewModel : AiSettingsPage
{
    private readonly Dictionary<AiProviderId, AiProviderRowViewModel> _providerRows = [];
    private readonly Dictionary<AiModelProfileId, AiModelRowViewModel> _modelRows = [];
    private AiProviderRowViewModel? _selectedProvider;
    private AiProviderEditorViewModel? _provider;
    private AiModelRowViewModel? _selectedModel;
    private AiModelEditorViewModel? _model;
    private string _newModelId = string.Empty;
    private string? _modelListText;
    private bool _isListingModels;

    // 正在同步清單：清單控制項在集合改變時可能暫時清除選取並寫回，這段期間忽略
    private bool _syncing;

    public AiProvidersPageViewModel(AiSettingsServices services, AiSettingsPageContext context)
        : base(services, context)
    {
        Templates = [.. services.Catalog.Templates.Select(AiTemplateOption.From)];
        NewProviderCommand = new AsyncRelayCommand<AiTemplateOption?>(template => template is null ? Task.CompletedTask : NewProviderAsync(template));
        DeleteProviderCommand = new AsyncRelayCommand(DeleteProviderAsync, () => _selectedProvider is not null);
        SaveProviderCommand = new RelayCommand(() => SaveProvider(), () => _provider is { IsValid: true, IsDirty: true });
        RevertProviderCommand = new AsyncRelayCommand(RevertProviderAsync, () => _provider is { IsDirty: true });
        ListModelsCommand = new AsyncRelayCommand(ListModelsAsync, () => _provider is { IsNew: false } && !_isListingModels);
        AddModelCommand = new AsyncRelayCommand(() => NewModelAsync(_newModelId), () => _provider is { IsNew: false } && !string.IsNullOrWhiteSpace(_newModelId));
        AddSuggestedModelCommand = new AsyncRelayCommand<AiSuggestedModelOption?>(suggestion => suggestion is null ? Task.CompletedTask : NewModelAsync(suggestion.ModelId));
        SaveModelCommand = new RelayCommand(() => SaveModel(), () => _model is { IsValid: true, IsDirty: true });
        RevertModelCommand = new AsyncRelayCommand(RevertModelAsync, () => _model is { IsDirty: true });
        DeleteModelCommand = new AsyncRelayCommand(DeleteModelAsync, () => _selectedModel is not null);
        MakeDefaultCommand = new RelayCommand(MakeDefault, () => _selectedModel is { } row && Current.DefaultModel != row.Id);
    }

    public override string Id => AiSettingsPageIds.Providers;

    public override string Title { get; } = AiStrings.Get("Page.Providers");

    public string ProvidersHeading { get; } = AiStrings.Get("Providers.Heading");

    public string ProviderListName { get; } = AiStrings.Get("Providers.ListName");

    public string AddProviderLabel { get; } = AiStrings.Get("Providers.Add");

    public string DeleteProviderLabel { get; } = AiStrings.Get("Providers.Delete");

    public string NoSelectionText { get; } = AiStrings.Get("Providers.NoSelection");

    public string SaveLabel { get; } = AiStrings.Get("Command.Save");

    public string RevertLabel { get; } = AiStrings.Get("Command.Revert");

    public string ModelsHeading { get; } = AiStrings.Get("Models.Heading");

    public string ModelListName { get; } = AiStrings.Get("Models.ListName");

    public string ListModelsLabel { get; } = AiStrings.Get("Models.List");

    public string NewModelIdLabel { get; } = AiStrings.Get("Models.NewModelId");

    public string AddModelLabel { get; } = AiStrings.Get("Models.Add");

    public string SuggestedHeading { get; } = AiStrings.Get("Models.Suggested.Heading");

    public string DeleteModelLabel { get; } = AiStrings.Get("Models.Delete");

    public string MakeDefaultLabel { get; } = AiStrings.Get("Models.MakeDefault");

    /// <summary>新增供應者的範本：Claude、OpenAI 相容、Ollama。</summary>
    public IReadOnlyList<AiTemplateOption> Templates { get; }

    /// <summary>供應者，依保存的順序。</summary>
    public ObservableCollection<AiProviderRowViewModel> Providers { get; } = [];

    /// <summary>沒有任何供應者時的說明；否則為 <see langword="null"/>。</summary>
    public string? EmptyText => Providers.Count == 0 && _provider is null ? AiStrings.Get("Providers.Empty") : null;

    /// <summary>
    /// 選取的供應者。改選時編輯器有未儲存的變更先詢問；取消時選取不變，清單控制項以這個屬性的變更通知選回原本的列。
    /// </summary>
    public AiProviderRowViewModel? SelectedProvider
    {
        get => _selectedProvider;
        set
        {
            if (!_syncing && !ReferenceEquals(value, _selectedProvider))
            {
                _ = ChangeProviderAsync(value);
            }
        }
    }

    /// <summary>供應者的編輯器：選取的或新增中的供應者；兩者都沒有時為 <see langword="null"/>。</summary>
    public AiProviderEditorViewModel? Provider
    {
        get => _provider;
        private set
        {
            AiProviderEditorViewModel? previous = _provider;
            if (SetProperty(ref _provider, value))
            {
                if (previous is not null)
                {
                    previous.PropertyChanged -= OnEditorChanged;
                }

                if (value is not null)
                {
                    value.PropertyChanged += OnEditorChanged;
                }

                OnPropertyChanged(nameof(IsEditingProvider));
                OnPropertyChanged(nameof(ShowsModels));
                OnPropertyChanged(nameof(EmptyText));
                NotifyCommands();
            }
        }
    }

    public bool IsEditingProvider => _provider is not null;

    /// <summary>模型的區段只對已保存的供應者顯示。</summary>
    public bool ShowsModels => _provider is { IsNew: false };

    /// <summary>選取的供應者的模型設定檔。</summary>
    public ObservableCollection<AiModelRowViewModel> Models { get; } = [];

    /// <summary>選取的模型設定檔；改選時編輯器有未儲存的變更先詢問。</summary>
    public AiModelRowViewModel? SelectedModel
    {
        get => _selectedModel;
        set
        {
            if (!_syncing && !ReferenceEquals(value, _selectedModel))
            {
                _ = ChangeModelAsync(value);
            }
        }
    }

    /// <summary>模型設定檔的編輯器：選取的或新增中的設定檔。</summary>
    public AiModelEditorViewModel? Model
    {
        get => _model;
        private set
        {
            AiModelEditorViewModel? previous = _model;
            if (SetProperty(ref _model, value))
            {
                if (previous is not null)
                {
                    previous.PropertyChanged -= OnEditorChanged;
                }

                if (value is not null)
                {
                    value.PropertyChanged += OnEditorChanged;
                }

                OnPropertyChanged(nameof(IsEditingModel));
                NotifyCommands();
            }
        }
    }

    public bool IsEditingModel => _model is not null;

    /// <summary>從端點取得的模型識別碼（「取得模型清單」之後）。</summary>
    public ObservableCollection<string> AvailableModels { get; } = [];

    /// <summary>要新增的模型識別碼：從清單選，或手動填寫。</summary>
    public string NewModelId
    {
        get => _newModelId;
        set
        {
            if (SetProperty(ref _newModelId, value ?? string.Empty))
            {
                AddModelCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>取得模型清單的狀態或結果（不支援時說明可以手動填寫）。</summary>
    public string? ModelListText
    {
        get => _modelListText;
        private set => SetProperty(ref _modelListText, value);
    }

    /// <summary>範本建議、而這個供應者還沒有的模型。</summary>
    public ObservableCollection<AiSuggestedModelOption> SuggestedModels { get; } = [];

    public IAsyncRelayCommand<AiTemplateOption?> NewProviderCommand { get; }

    public IAsyncRelayCommand DeleteProviderCommand { get; }

    public IRelayCommand SaveProviderCommand { get; }

    public IAsyncRelayCommand RevertProviderCommand { get; }

    public IAsyncRelayCommand ListModelsCommand { get; }

    public IAsyncRelayCommand AddModelCommand { get; }

    public IAsyncRelayCommand<AiSuggestedModelOption?> AddSuggestedModelCommand { get; }

    public IRelayCommand SaveModelCommand { get; }

    public IAsyncRelayCommand RevertModelCommand { get; }

    public IAsyncRelayCommand DeleteModelCommand { get; }

    public IRelayCommand MakeDefaultCommand { get; }

    public override Task LoadAsync()
    {
        Refresh(Current);
        if (_selectedProvider is null && Providers.Count > 0)
        {
            SelectProvider(Providers[0]);
        }

        return Task.CompletedTask;
    }

    public override Task<bool> ConfirmLeaveAsync() => LeaveEditorsAsync(includeProvider: true);

    /// <summary>改選一個供應者；編輯器有未儲存的變更時先詢問，使用者取消時選取不變。</summary>
    /// <returns>選取已經改變（或本來就是它）。</returns>
    public async Task<bool> ChangeProviderAsync(AiProviderRowViewModel? row)
    {
        if (ReferenceEquals(row, _selectedProvider) && _provider?.Provider == row?.Id)
        {
            return true;
        }

        if (!await LeaveEditorsAsync(includeProvider: true))
        {
            OnPropertyChanged(nameof(SelectedProvider));
            return false;
        }

        SelectProvider(row);
        return true;
    }

    /// <summary>改選一個模型設定檔；它的編輯器有未儲存的變更時先詢問。</summary>
    public async Task<bool> ChangeModelAsync(AiModelRowViewModel? row)
    {
        if (ReferenceEquals(row, _selectedModel) && _model?.Profile == row?.Id)
        {
            return true;
        }

        if (!await LeaveEditorsAsync(includeProvider: false))
        {
            OnPropertyChanged(nameof(SelectedModel));
            return false;
        }

        SelectModel(row);
        return true;
    }

    /// <summary>以範本開啟新供應者的編輯器（名稱、網址與是否需要金鑰都由範本帶入）；有未儲存的變更時先詢問。</summary>
    public Task NewProviderAsync(AiTemplateOption template) => RunAsync(async () =>
    {
        ArgumentNullException.ThrowIfNull(template);
        if (!await LeaveEditorsAsync(includeProvider: true))
        {
            return;
        }

        SelectProvider(null);
        Provider = new AiProviderEditorViewModel(Services, null, template, ConfirmRemoveKeyAsync);
    });

    /// <summary>
    /// 儲存供應者的編輯器：新增的供應者加在清單最後並選取它。內容有問題時不儲存，網址被拒絕時就地說明原因。
    /// </summary>
    /// <returns>已儲存；不能儲存或失敗時為 <see langword="false"/>（編輯器保持原狀）。</returns>
    public bool SaveProvider()
    {
        if (_provider is not { } editor)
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
            AiProviderSettings saved = editor.Save();
            Refresh(Current);
            AiProviderSettings current = Current.FindProvider(saved.Id) ?? saved;
            SetProperty(ref _selectedProvider, _providerRows.GetValueOrDefault(saved.Id), nameof(SelectedProvider));
            Provider = new AiProviderEditorViewModel(Services, current, null, ConfirmRemoveKeyAsync);
            if (editor.IsNew)
            {
                SelectModel(null);
                ResetModelList();
            }

            RefreshModels(Current);
            return true;
        }
        catch (AiEndpointAddressException exception)
        {
            editor.ShowAddressError(exception.Error);
            return false;
        }
        catch (KeyNotFoundException)
        {
            Provider = null;
            Message = AiStrings.Get("Gone");
            Refresh(Current);
            return false;
        }
#pragma warning disable CA1031 // 保存失敗（設定檔或機密儲存無法寫入）不得讓應用程式結束；設定維持原狀，記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Fail(exception);
            return false;
        }
    }

    /// <summary>捨棄供應者編輯器的變更（先確認）：已保存的供應者回到保存的內容，新增中的關閉編輯器。</summary>
    public Task RevertProviderAsync() => RunAsync(async () =>
    {
        if (_provider is not { IsDirty: true } editor || !await ConfirmDiscardAsync())
        {
            return;
        }

        Provider = editor.Saved is { } saved ? new AiProviderEditorViewModel(Services, saved, null, ConfirmRemoveKeyAsync) : null;
    });

    /// <summary>刪除選取的供應者（先確認，預設按鈕是取消）：它的模型設定檔、指向它們的設定與它的金鑰一併刪除。</summary>
    public Task DeleteProviderAsync() => RunAsync(async () =>
    {
        if (_selectedProvider is not { } row
            || !await ConfirmAsync(AiStrings.Format("Providers.Delete.Title", row.Name), AiStrings.Get("Providers.Delete.Message"), AiStrings.Get("Providers.Delete.Primary"), destructive: true))
        {
            return;
        }

        int index = Providers.IndexOf(row);
        Services.Settings.RemoveProvider(row.Id);
        Refresh(Current);
        SelectProvider(Providers.Count == 0 ? null : Providers[Math.Clamp(index, 0, Providers.Count - 1)]);
    });

    /// <summary>
    /// 列出供應者的模型（不送出任何郵件內容）。端點不支援或失敗時說明原因，模型識別碼一定可以手動填寫。
    /// </summary>
    public async Task ListModelsAsync()
    {
        if (_provider is not { IsNew: false, Provider: { } provider } || _isListingModels)
        {
            return;
        }

        SetListing(true);
        ModelListText = AiStrings.Get("Models.Listing");
        AvailableModels.Clear();
        try
        {
            AiModelListResult result = await Services.Gateway.ListModelsAsync(provider, Context.Lifetime);
            if (!result.Supported)
            {
                ModelListText = AiStrings.Get("Models.ListNotSupported");
            }
            else if (result.Models.Count == 0)
            {
                ModelListText = AiStrings.Get("Models.ListEmpty");
            }
            else
            {
                foreach (AiModelInfo model in result.Models.OrderBy(model => model.Id, StringComparer.OrdinalIgnoreCase))
                {
                    AvailableModels.Add(model.Id);
                }

                ModelListText = AiStrings.Format("Models.Listed", result.Models.Count);
            }
        }
        catch (AiGatewayException exception)
        {
            ModelListText = AiStrings.Format("Models.ListFailed", AiText.Failure(exception.Failure, Services.Time));
        }
        catch (OperationCanceledException)
        {
            // 視窗關閉中
        }
#pragma warning disable CA1031 // 列出模型的非預期失敗不得讓應用程式結束；記錄並說明可以手動填寫
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Services.ReportFailure?.Invoke(exception);
            ModelListText = AiStrings.Format("Models.ListFailed", AiStrings.Get("Failed"));
        }
        finally
        {
            SetListing(false);
        }
    }

    /// <summary>
    /// 以模型識別碼開啟新模型設定檔的編輯器：已知的模型帶入能力表的值，未知的模型使用保守的預設。
    /// 模型設定檔的編輯器有未儲存的變更時先詢問。
    /// </summary>
    public Task NewModelAsync(string? modelId) => RunAsync(async () =>
    {
        string id = modelId?.Trim() ?? string.Empty;
        if (id.Length == 0 || _provider?.Saved is not { } provider || !await LeaveEditorsAsync(includeProvider: false))
        {
            return;
        }

        SelectModel(null);
        AiModelProfileDraft draft = Services.Catalog.CreateDraft(provider.Id, provider.Kind, id);
        Model = new AiModelEditorViewModel(Services, provider, null, draft);
        NewModelId = string.Empty;
    });

    /// <summary>
    /// 儲存模型設定檔的編輯器。新增的設定檔在還沒有預設模型時同時成為預設模型；儲存之後選取它。
    /// </summary>
    /// <returns>已儲存；不能儲存或失敗時為 <see langword="false"/>。</returns>
    public bool SaveModel()
    {
        if (_model is not { } editor)
        {
            return true;
        }

        if (!editor.IsValid || _provider?.Saved is not { } provider)
        {
            return false;
        }

        Message = null;
        try
        {
            bool wasNew = editor.IsNew;
            AiModelProfile saved = editor.Save();
            if (wasNew && Current.DefaultModel is null)
            {
                Services.Settings.SetDefaultModel(saved.Id);
                Message = AiStrings.Format("Models.MadeDefault", saved.DisplayName);
            }

            Refresh(Current);
            AiModelProfile current = Current.FindModel(saved.Id) ?? saved;
            SetProperty(ref _selectedModel, _modelRows.GetValueOrDefault(saved.Id), nameof(SelectedModel));
            Model = new AiModelEditorViewModel(Services, Current.FindProvider(provider.Id) ?? provider, current, AiModelEditorViewModel.DraftOf(current));
            NotifyCommands();
            return true;
        }
        catch (KeyNotFoundException)
        {
            Model = null;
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

    /// <summary>捨棄模型設定檔編輯器的變更（先確認）。</summary>
    public Task RevertModelAsync() => RunAsync(async () =>
    {
        if (_model is not { IsDirty: true } editor || !await ConfirmDiscardAsync())
        {
            return;
        }

        Model = editor.Profile is { } id && Current.FindModel(id) is { } saved && _provider?.Saved is { } provider
            ? new AiModelEditorViewModel(Services, provider, saved, AiModelEditorViewModel.DraftOf(saved))
            : null;
    });

    /// <summary>刪除選取的模型設定檔（先確認）；指向它的預設與動作設定改回未指定。</summary>
    public Task DeleteModelAsync() => RunAsync(async () =>
    {
        if (_selectedModel is not { } row
            || !await ConfirmAsync(AiStrings.Format("Models.Delete.Title", row.Name), AiStrings.Get("Models.Delete.Message"), AiStrings.Get("Models.Delete.Primary"), destructive: true))
        {
            return;
        }

        Services.Settings.RemoveModel(row.Id);
        SelectModel(null);
        Refresh(Current);
    });

    protected override void Refresh(AiSettings settings)
    {
        SyncProviderRows(settings);
        if (_selectedProvider is { } row)
        {
            if (settings.FindProvider(row.Id) is { } provider)
            {
                if (_provider?.Provider == provider.Id)
                {
                    _provider.SyncSaved(provider);
                }

                RefreshModels(settings);
            }
            else
            {
                // 編輯中的供應者在別處被刪除了
                SelectProvider(null);
                Message = AiStrings.Get("Gone");
            }
        }

        OnPropertyChanged(nameof(EmptyText));
        NotifyCommands();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Provider = null;
            Model = null;
        }

        base.Dispose(disposing);
    }

    private void SelectProvider(AiProviderRowViewModel? row)
    {
        SetProperty(ref _selectedProvider, row, nameof(SelectedProvider));
        AiProviderSettings? provider = row is null ? null : Current.FindProvider(row.Id);
        Provider = provider is null ? null : new AiProviderEditorViewModel(Services, provider, null, ConfirmRemoveKeyAsync);
        SelectModel(null);
        ResetModelList();
        RefreshModels(Current);
        NotifyCommands();
    }

    private void SelectModel(AiModelRowViewModel? row)
    {
        SetProperty(ref _selectedModel, row, nameof(SelectedModel));
        Model = row is not null && Current.FindModel(row.Id) is { } profile && _provider?.Saved is { } provider
            ? new AiModelEditorViewModel(Services, provider, profile, AiModelEditorViewModel.DraftOf(profile))
            : null;
        NotifyCommands();
    }

    private void ResetModelList()
    {
        AvailableModels.Clear();
        ModelListText = null;
        NewModelId = string.Empty;
    }

    private void SyncProviderRows(AiSettings settings)
    {
        var desired = new List<AiProviderRowViewModel>(settings.Providers.Count);
        foreach (AiProviderSettings provider in settings.Providers)
        {
            if (_providerRows.TryGetValue(provider.Id, out AiProviderRowViewModel? row))
            {
                row.Update(provider);
            }
            else
            {
                row = new AiProviderRowViewModel(provider);
                _providerRows[provider.Id] = row;
            }

            desired.Add(row);
        }

        foreach (AiProviderId gone in _providerRows.Keys.Where(id => settings.FindProvider(id) is null).ToList())
        {
            _providerRows.Remove(gone);
        }

        Sync(Providers, desired);
        OnPropertyChanged(nameof(SelectedProvider));
    }

    /// <summary>選取的供應者的模型設定檔、建議的模型與模型編輯器的狀態。</summary>
    private void RefreshModels(AiSettings settings)
    {
        List<AiModelProfile> profiles = _provider?.Provider is { } providerId ? [.. settings.Models.Where(model => model.Provider == providerId)] : [];
        var desired = new List<AiModelRowViewModel>(profiles.Count);
        foreach (AiModelProfile profile in profiles)
        {
            bool isDefault = settings.DefaultModel == profile.Id;
            if (_modelRows.TryGetValue(profile.Id, out AiModelRowViewModel? row))
            {
                row.Update(profile, isDefault);
            }
            else
            {
                row = new AiModelRowViewModel(profile, isDefault);
                _modelRows[profile.Id] = row;
            }

            desired.Add(row);
        }

        foreach (AiModelProfileId gone in _modelRows.Keys.Where(id => profiles.All(profile => profile.Id != id)).ToList())
        {
            _modelRows.Remove(gone);
        }

        Sync(Models, desired);
        if (_selectedModel is { } selected && !_modelRows.ContainsKey(selected.Id))
        {
            if (_model?.Profile == selected.Id)
            {
                Message = AiStrings.Get("Gone");
            }

            SelectModel(null);
        }
        else if (_model?.Profile is { } editing && settings.FindModel(editing) is { } profile)
        {
            _model.SyncSaved(profile);
        }

        OnPropertyChanged(nameof(SelectedModel));
        RefreshSuggestions(settings, profiles);
    }

    /// <summary>範本建議的模型：範本與供應者是同一個端點（種類與正規化的網址相同）而供應者還沒有這個模型。</summary>
    private void RefreshSuggestions(AiSettings settings, List<AiModelProfile> profiles)
    {
        SuggestedModels.Clear();
        if (_provider?.Provider is not { } providerId || settings.FindProvider(providerId) is not { } provider)
        {
            return;
        }

        foreach (AiProviderTemplate template in Services.Catalog.Templates)
        {
            if (template.Kind != provider.Kind
                || !AiEndpointAddress.TryParse(template.BaseAddress, out AiEndpointAddress? address, out _)
                || !string.Equals(address.Normalized, provider.BaseAddress, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (AiSuggestedModel suggestion in template.SuggestedModels)
            {
                if (profiles.All(profile => !string.Equals(profile.ModelId, suggestion.ModelId, StringComparison.OrdinalIgnoreCase))
                    && SuggestedModels.All(existing => !string.Equals(existing.ModelId, suggestion.ModelId, StringComparison.OrdinalIgnoreCase)))
                {
                    SuggestedModels.Add(new AiSuggestedModelOption(
                        suggestion.ModelId,
                        AiStrings.Format("Models.Suggested", suggestion.ModelId, AiStrings.Get("Purpose." + suggestion.Purpose))));
                }
            }
        }
    }

    /// <summary>以移動與插入同步清單，選取的列的容器因此保留（清單控制項的選取與焦點不會跳掉）。</summary>
    private void Sync<T>(ObservableCollection<T> collection, List<T> desired)
    {
        _syncing = true;
        try
        {
            for (int index = 0; index < desired.Count; index++)
            {
                int existing = collection.IndexOf(desired[index]);
                if (existing == index)
                {
                    continue;
                }

                if (existing >= 0)
                {
                    collection.Move(existing, index);
                }
                else
                {
                    collection.Insert(index, desired[index]);
                }
            }

            while (collection.Count > desired.Count)
            {
                collection.RemoveAt(collection.Count - 1);
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    /// <summary>
    /// 離開編輯器之前的詢問：沒有未儲存的變更時直接可以離開；否則詢問儲存、不要儲存或取消。
    /// </summary>
    /// <param name="includeProvider">也檢查供應者的編輯器（改選供應者、新增供應者與關閉視窗）。</param>
    /// <returns>可以離開（已儲存，或使用者選擇不要儲存）。</returns>
    private async Task<bool> LeaveEditorsAsync(bool includeProvider)
    {
        bool providerDirty = includeProvider && _provider is { IsDirty: true };
        bool modelDirty = _model is { IsDirty: true };
        if ((!providerDirty && !modelDirty) || Context.Confirmations is not { } confirmations)
        {
            return true;
        }

        ConfirmationResult result = await confirmations.ConfirmAsync(
            new ConfirmationRequest(AiStrings.Get("Unsaved.Title"), AiStrings.Get("Unsaved.Message"), AiStrings.Get("Unsaved.Save"))
            {
                SecondaryText = AiStrings.Get("Unsaved.Discard"),
            });
        return result.Choice switch
        {
            ConfirmationChoice.Primary => (!providerDirty || SaveProvider()) && (!modelDirty || SaveModel()),
            ConfirmationChoice.Secondary => true,
            _ => false,
        };
    }

    private Task<bool> ConfirmDiscardAsync() =>
        ConfirmAsync(AiStrings.Get("Discard.Title"), AiStrings.Get("Discard.Message"), AiStrings.Get("Discard.Primary"), destructive: true);

    private Task<bool> ConfirmRemoveKeyAsync() =>
        ConfirmAsync(AiStrings.Get("Provider.Key.Remove.Title"), AiStrings.Get("Provider.Key.Remove.Message"), AiStrings.Get("Provider.Key.Remove.Primary"), destructive: true);

    private void MakeDefault()
    {
        if (_selectedModel is { } row)
        {
            Run(() =>
            {
                Services.Settings.SetDefaultModel(row.Id);
                Message = AiStrings.Format("Models.MadeDefault", row.Name);
            });
            Refresh(Current);
        }
    }

    private void SetListing(bool listing)
    {
        _isListingModels = listing;
        ListModelsCommand.NotifyCanExecuteChanged();
    }

    private void NotifyCommands()
    {
        DeleteProviderCommand.NotifyCanExecuteChanged();
        SaveProviderCommand.NotifyCanExecuteChanged();
        RevertProviderCommand.NotifyCanExecuteChanged();
        ListModelsCommand.NotifyCanExecuteChanged();
        AddModelCommand.NotifyCanExecuteChanged();
        SaveModelCommand.NotifyCanExecuteChanged();
        RevertModelCommand.NotifyCanExecuteChanged();
        DeleteModelCommand.NotifyCanExecuteChanged();
        MakeDefaultCommand.NotifyCanExecuteChanged();
    }

    private void OnEditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AiProviderEditorViewModel.IsValid) or nameof(AiProviderEditorViewModel.IsDirty) or null or "")
        {
            NotifyCommands();
        }
    }
}
