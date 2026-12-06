using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai;

namespace MailDesk.Presentation.Ai;

/// <summary>
/// 金鑰的輸入欄位，由檢視實作（例如 WPF 的 <c>PasswordBox</c>）。編輯器不把金鑰存在自己的屬性或欄位中：
/// 只在保存的當下讀取一次交給 <see cref="IAiSettingsService"/>（它存進機密儲存，設定只存參照），隨即清除欄位。
/// </summary>
public interface IAiKeyInput
{
    /// <summary>目前輸入的金鑰；沒有輸入時是空字串。</summary>
    string ReadKey();

    /// <summary>清除輸入。</summary>
    void Clear();
}

/// <summary>供應者的範本選項。</summary>
/// <param name="Template">範本。</param>
/// <param name="Text">在地化的名稱。</param>
/// <param name="Description">在地化的說明。</param>
public sealed record AiTemplateOption(AiProviderTemplate Template, string Text, string Description)
{
    public override string ToString() => Text;

    /// <summary>範本的選項：內建的範本（Claude、OpenAI 相容、Ollama）使用在地化的名稱與說明，其他範本使用資料檔中的名稱。</summary>
    public static AiTemplateOption From(AiProviderTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        return template.Id switch
        {
            "claude" or "openai-compatible" or "ollama" => new(template, AiStrings.Get($"Template.{template.Id}.Name"), AiStrings.Get($"Template.{template.Id}.Description")),
            _ => new(template, template.Name, AiText.Kind(template.Kind)),
        };
    }
}

/// <summary>
/// 一個供應者的編輯器：名稱、端點的基底網址與「每次送出前確認」，以及金鑰的設定、更換、移除與確認沿用。
/// 金鑰的動作立即寫入；名稱、網址與確認的變更以「儲存」寫入。
/// </summary>
/// <remarks>
/// <para>介面不回顯金鑰：已保存的供應者只顯示金鑰的狀態（已設定、需要確認、沒有金鑰）與「更換金鑰」；新的金鑰由 <see cref="KeyInput"/> 在保存時讀取一次。</para>
/// <para>修改基底網址使端點的來源改變時，<see cref="OriginChangeNotice"/> 說明儲存之後同意失效、原本的金鑰不再送出；
/// 儲存之後 <see cref="KeyConfirmationNotice"/> 要求重新輸入金鑰或明確確認沿用。</para>
/// </remarks>
public sealed class AiProviderEditorViewModel : ObservableObject
{
    private readonly AiSettingsServices _services;
    private readonly Func<Task<bool>> _confirmRemoveKey;
    private readonly AiProviderTemplate? _template;
    private readonly bool _alwaysDirty;
    private AiProviderSettings? _saved;
    private string _initialName;
    private string _initialAddress;
    private bool _initialConfirmEachSend;
    private string _name;
    private string _baseAddress;
    private bool _confirmEachSend;
    private bool _isEnteringKey;
    private bool _hasKeyText;
    private string? _keyMessage;
    private string? _saveError;

    /// <param name="services">設定服務。</param>
    /// <param name="saved">已保存的供應者；新增時為 <see langword="null"/>。</param>
    /// <param name="template">新增時的範本。</param>
    /// <param name="confirmRemoveKey">移除金鑰之前的確認。</param>
    internal AiProviderEditorViewModel(AiSettingsServices services, AiProviderSettings? saved, AiTemplateOption? template, Func<Task<bool>> confirmRemoveKey)
    {
        if (saved is null && template is null)
        {
            throw new ArgumentException("A new provider needs a template.", nameof(template));
        }

        _services = services;
        _saved = saved;
        _template = template?.Template;
        _confirmRemoveKey = confirmRemoveKey;
        _alwaysDirty = saved is null;
        Kind = saved?.Kind ?? template!.Template.Kind;
        TemplateText = template?.Text;
        TemplateDescription = template?.Description;
        _initialName = saved?.Name ?? template!.Text;
        _initialAddress = saved?.BaseAddress ?? template!.Template.BaseAddress ?? string.Empty;
        _initialConfirmEachSend = saved?.ConfirmEachSend ?? false;
        _name = _initialName;
        _baseAddress = _initialAddress;
        _confirmEachSend = _initialConfirmEachSend;

        StartKeyEntryCommand = new RelayCommand(() => IsEnteringKey = true, () => !IsNew && !IsEnteringKey);
        SaveKeyCommand = new RelayCommand(SaveKey, () => !IsNew && HasKeyText);
        CancelKeyEntryCommand = new RelayCommand(CancelKeyEntry, () => IsEnteringKey);
        RemoveKeyCommand = new AsyncRelayCommand(RemoveKeyAsync, () => _saved?.ApiKey is not null);
        ConfirmKeyCommand = new RelayCommand(ConfirmKey, () => _saved?.KeyState == AiKeyState.NeedsConfirmation);
    }

    /// <summary>還沒有保存的新供應者。</summary>
    public bool IsNew => _saved is null;

    /// <summary>已保存的供應者的識別碼；新增時為 <see langword="null"/>。</summary>
    public AiProviderId? Provider => _saved?.Id;

    /// <summary>最近一次保存的內容。</summary>
    public AiProviderSettings? Saved => _saved;

    public AiProviderKind Kind { get; }

    public string KindText => AiText.Kind(Kind);

    /// <summary>新增時的範本名稱。</summary>
    public string? TemplateText { get; }

    /// <summary>新增時的範本說明。</summary>
    public string? TemplateDescription { get; }

    /// <summary>編輯器的標題：新增時是「新增供應者：範本」，否則是保存的名稱。</summary>
    public string Heading => _saved is { } saved ? saved.Name : AiStrings.Format("Provider.NewHeading", TemplateText);

    public string NameLabel { get; } = AiStrings.Get("Provider.Name");

    public string AddressLabel { get; } = AiStrings.Get("Provider.Address");

    public string ConfirmEachSendLabel { get; } = AiStrings.Get("Provider.ConfirmEachSend");

    public string ConfirmEachSendDescription { get; } = AiStrings.Get("Provider.ConfirmEachSend.Description");

    public string KeyLabel { get; } = AiStrings.Get("Provider.Key");

    public string SaveKeyLabel { get; } = AiStrings.Get("Provider.Key.Save");

    public string CancelKeyLabel { get; } = AiStrings.Get("Provider.Key.Cancel");

    public string RemoveKeyLabel { get; } = AiStrings.Get("Provider.Key.Remove");

    public string ConfirmKeyLabel { get; } = AiStrings.Get("Provider.Key.Confirm");

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value ?? string.Empty))
            {
                _saveError = null;
                Changed();
            }
        }
    }

    /// <summary>名稱的問題；沒有問題時為 <see langword="null"/>。</summary>
    public string? NameError => string.IsNullOrWhiteSpace(_name) ? AiStrings.Get("Provider.NameRequired") : null;

    public string BaseAddress
    {
        get => _baseAddress;
        set
        {
            if (SetProperty(ref _baseAddress, value ?? string.Empty))
            {
                _saveError = null;
                Changed();
            }
        }
    }

    /// <summary>基底網址的問題與怎麼修正；網址被接受時為 <see langword="null"/>。</summary>
    public string? AddressError => _saveError ?? (AiEndpointAddress.TryParse(_baseAddress, out _, out AiEndpointAddressError error) ? null : AiText.AddressError(error));

    /// <summary>網址被接受時說明實際保存的形式與位置，例如「會保存為 https://api.example.com/v1（遠端）」。</summary>
    public string? AddressPreview => Parsed is { } address ? AiStrings.Format("Provider.AddressPreview", address.Normalized, AiText.Location(address.IsLoopback)) : null;

    /// <summary>
    /// 編輯中的網址使端點的來源改變、而供應者有金鑰或同意時的說明：儲存之後同意失效，原本的金鑰不再送出，需要重新輸入或確認沿用。
    /// </summary>
    public string? OriginChangeNotice =>
        _saved is { } saved && saved.Endpoint is { } current && Parsed is { } edited
        && !string.Equals(current.Origin, edited.Origin, StringComparison.Ordinal)
        && (saved.ApiKey is not null || saved.Consent is not null)
            ? AiStrings.Format("Provider.OriginChange", current.Origin, edited.Origin)
            : null;

    public bool ConfirmEachSend
    {
        get => _confirmEachSend;
        set
        {
            if (SetProperty(ref _confirmEachSend, value))
            {
                Changed();
            }
        }
    }

    /// <summary>金鑰的狀態（已設定、需要確認、沒有金鑰）；新增時為 <see langword="null"/>。介面不顯示金鑰本身。</summary>
    public string? KeyStatusText => _saved is { } saved ? AiText.KeyState(saved.KeyState) : null;

    /// <summary>新增時的金鑰說明：範本需要金鑰，或本機端點可以不需要。</summary>
    public string? KeyHint => IsNew
        ? AiStrings.Get(_template?.RequiresApiKey == true ? "Provider.Key.Required" : "Provider.Key.Optional")
        : null;

    /// <summary>「更換金鑰」或（沒有金鑰時）「設定金鑰」。</summary>
    public string StartKeyEntryLabel => AiStrings.Get(_saved?.ApiKey is null ? "Provider.Key.Set" : "Provider.Key.Replace");

    /// <summary>顯示金鑰的輸入欄位：新增時，或使用者選擇了更換金鑰。</summary>
    public bool ShowsKeyEntry => IsNew || _isEnteringKey;

    /// <summary>正在輸入新的金鑰（已保存的供應者）。</summary>
    public bool IsEnteringKey
    {
        get => _isEnteringKey;
        private set
        {
            if (SetProperty(ref _isEnteringKey, value))
            {
                OnPropertyChanged(nameof(ShowsKeyEntry));
                NotifyKeyCommands();
            }
        }
    }

    /// <summary>金鑰欄位中有文字（由檢視在輸入改變時設定）；只表示有沒有，不含內容。</summary>
    public bool HasKeyText
    {
        get => _hasKeyText;
        set
        {
            if (SetProperty(ref _hasKeyText, value))
            {
                NotifyKeyCommands();
                if (IsNew)
                {
                    Changed();
                }
            }
        }
    }

    /// <summary>金鑰的輸入欄位；由檢視設定。</summary>
    public IAiKeyInput? KeyInput { get; set; }

    /// <summary>
    /// 端點的來源在保存金鑰之後改變了：金鑰不再送出，說明要重新輸入金鑰或確認在新的來源沿用；其他情形為 <see langword="null"/>。
    /// </summary>
    public string? KeyConfirmationNotice => _saved is { KeyState: AiKeyState.NeedsConfirmation, Endpoint: { } endpoint }
        ? AiStrings.Format("Provider.KeyNeedsConfirmation", endpoint.Origin)
        : null;

    /// <summary>金鑰動作的結果或失敗；下一個動作時清除。</summary>
    public string? KeyMessage
    {
        get => _keyMessage;
        private set => SetProperty(ref _keyMessage, value);
    }

    /// <summary>有未儲存的變更（新增中的供應者一律是）。</summary>
    public bool IsDirty => _alwaysDirty
        || !string.Equals(_name, _initialName, StringComparison.Ordinal)
        || !string.Equals(_baseAddress, _initialAddress, StringComparison.Ordinal)
        || _confirmEachSend != _initialConfirmEachSend;

    /// <summary>內容可以儲存：名稱不是空白、網址被接受。</summary>
    public bool IsValid => NameError is null && AddressError is null;

    public IRelayCommand StartKeyEntryCommand { get; }

    public IRelayCommand SaveKeyCommand { get; }

    public IRelayCommand CancelKeyEntryCommand { get; }

    public IAsyncRelayCommand RemoveKeyCommand { get; }

    public IRelayCommand ConfirmKeyCommand { get; }

    private AiEndpointAddress? Parsed => AiEndpointAddress.TryParse(_baseAddress, out AiEndpointAddress? address, out _) ? address : null;

    /// <summary>
    /// 保存：新增時連同金鑰（從 <see cref="KeyInput"/> 讀取一次，保存之後清除欄位）建立供應者；否則修改名稱、網址與確認。
    /// </summary>
    /// <returns>保存之後的供應者。</returns>
    /// <exception cref="AiEndpointAddressException">網址不被接受。</exception>
    /// <exception cref="ArgumentException">名稱是空白。</exception>
    /// <exception cref="KeyNotFoundException">供應者已被刪除。</exception>
    internal AiProviderSettings Save()
    {
        if (_saved is { } saved)
        {
            return _services.Settings.UpdateProvider(saved.Id, _name, _baseAddress, _confirmEachSend);
        }

        string key = KeyInput?.ReadKey() ?? string.Empty;
        AiProviderSettings added = _services.Settings.AddProvider(Kind, _name, _baseAddress, string.IsNullOrWhiteSpace(key) ? null : key);
        ClearKeyInput();
        return _confirmEachSend ? _services.Settings.UpdateProvider(added.Id, added.Name, added.BaseAddress, confirmEachSend: true) : added;
    }

    /// <summary>保存被拒絕時就地說明網址的原因。</summary>
    internal void ShowAddressError(AiEndpointAddressError error)
    {
        _saveError = AiText.AddressError(error);
        OnPropertyChanged(nameof(AddressError));
        OnPropertyChanged(nameof(IsValid));
    }

    /// <summary>
    /// 設定在別處改變（金鑰、同意、網址）：更新保存的內容與狀態的說明；沒有未儲存的變更時欄位一併回到保存的值。
    /// </summary>
    internal void SyncSaved(AiProviderSettings provider)
    {
        bool dirty = IsDirty;
        _saved = provider;
        _initialName = provider.Name;
        _initialAddress = provider.BaseAddress;
        _initialConfirmEachSend = provider.ConfirmEachSend;
        if (!dirty)
        {
            _name = provider.Name;
            _baseAddress = provider.BaseAddress;
            _confirmEachSend = provider.ConfirmEachSend;
        }

        OnPropertyChanged(string.Empty);
        NotifyKeyCommands();
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(NameError));
        OnPropertyChanged(nameof(AddressError));
        OnPropertyChanged(nameof(AddressPreview));
        OnPropertyChanged(nameof(OriginChangeNotice));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(IsValid));
    }

    private void NotifyKeyCommands()
    {
        StartKeyEntryCommand.NotifyCanExecuteChanged();
        SaveKeyCommand.NotifyCanExecuteChanged();
        CancelKeyEntryCommand.NotifyCanExecuteChanged();
        RemoveKeyCommand.NotifyCanExecuteChanged();
        ConfirmKeyCommand.NotifyCanExecuteChanged();
    }

    private void SaveKey()
    {
        if (_saved is not { } saved)
        {
            return;
        }

        string key = KeyInput?.ReadKey() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        RunKeyAction(() => _services.Settings.SetApiKey(saved.Id, key), "Provider.Key.Saved");
        ClearKeyInput();
        IsEnteringKey = false;
    }

    private void CancelKeyEntry()
    {
        ClearKeyInput();
        IsEnteringKey = false;
        KeyMessage = null;
    }

    private async Task RemoveKeyAsync()
    {
        if (_saved is not { } saved || !await _confirmRemoveKey())
        {
            return;
        }

        RunKeyAction(() => _services.Settings.RemoveApiKey(saved.Id), "Provider.Key.Removed");
    }

    private void ConfirmKey()
    {
        if (_saved is { } saved)
        {
            RunKeyAction(() => _services.Settings.ConfirmKeyForEndpoint(saved.Id), "Provider.Key.Confirmed");
        }
    }

    private void RunKeyAction(Action action, string doneKey)
    {
        KeyMessage = null;
        try
        {
            action();
            KeyMessage = AiStrings.Get(doneKey);
        }
        catch (KeyNotFoundException)
        {
            KeyMessage = AiStrings.Get("Gone");
        }
#pragma warning disable CA1031 // 金鑰的保存失敗（機密儲存或設定檔無法寫入）不得讓應用程式結束；設定維持原狀，記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            KeyMessage = AiStrings.Get("Provider.Key.Failed");
        }
    }

    private void ClearKeyInput()
    {
        KeyInput?.Clear();
        HasKeyText = false;
    }
}
