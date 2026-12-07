using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Accounts.Settings;
using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Accounts;

/// <summary>
/// 帳號新增精靈：輸入位址 → 依供應者以 OAuth、應用程式專用密碼或手動設定 → 登入檢查（收信與寄信分別回報）→ 完成。
/// 以強制回應的覆蓋介面呈現（<see cref="OverlayViewModel.Open"/>，每次開啟都從空白的位址開始），關閉即取消進行中的工作。
/// </summary>
/// <remarks>
/// <para>
/// 只使用 Core 的介面：帳號與機密由 <see cref="IAccountUseCases"/> 寫入，精靈本身不保存任何設定；OAuth 用戶端的匯入經由
/// <see cref="IOAuthClientRegistry"/>；伺服器的建議值來自 <see cref="ProviderAutofill"/>（只查本機的描述表）。
/// 使用者信任不受信任的憑證時，以該憑證的指紋重新新增（伺服器出示的確實是這個憑證時才會保存）。
/// </para>
/// <para>
/// 密碼不存在這個物件中：檢視以 <see cref="PasswordInput"/> 提供密碼欄位，只在呼叫新增的當下讀取一次。
/// 帳號加入後先關閉精靈，再引發 <see cref="AccountAdded"/>；呼叫端據此選取新帳號的收件匣並告知使用者。
/// </para>
/// <para>只能在介面執行緒上使用；非同步的命令在介面執行緒的同步內容上接續。</para>
/// </remarks>
public sealed class AccountWizardViewModel : OverlayViewModel, IDisposable
{
    // 使用者建立 OAuth 用戶端的地方：Google Cloud 主控台的憑證頁面與 Microsoft Entra 的應用程式註冊頁面
    private static readonly Uri GoogleConsole = new("https://console.cloud.google.com/apis/credentials");
    private static readonly Uri MicrosoftConsole = new("https://entra.microsoft.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade");

    private readonly IAccountUseCases _accounts;
    private readonly IOAuthClientRegistry _clients;
    private readonly IAccountWizardPlatform _platform;
    private readonly List<IRelayCommand> _commands = [];

    // 每次開啟是一個工作階段；關閉時取消。進行中的工作只在自己的工作階段仍是目前的工作階段時改變畫面
    private CancellationTokenSource _session = new();
    private CancellationTokenSource? _signIn;
    private AccountWizardStep _step;
    private AccountWizardFlow _flow;
    private string _emailAddress = string.Empty;
    private string _displayName = string.Empty;
    private ProviderOption _selectedProvider;
    private ConnectionSuggestion? _suggestion;
    private string? _preparedFor;
    private string? _incomingPin;
    private string? _outgoingPin;
    private string? _errorText;
    private string? _errorAdvice;
    private string _microsoftClientId = string.Empty;
    private string _microsoftTenant = string.Empty;
    private Uri? _authorizationAddress;
    private bool _browserOpened;
    private string? _copyStatus;
    private bool _hasPassword;
    private bool _isBusy;
    private AccountId? _reconfiguring;

    /// <param name="accounts">帳號的用例。</param>
    /// <param name="clients">OAuth 用戶端登錄。</param>
    /// <param name="platform">檔案選擇、剪貼簿與瀏覽器。</param>
    /// <param name="time">憑證的有效期間以它的本地時區呈現。</param>
    /// <param name="presenter">把精靈放到畫面上的外殼。</param>
    public AccountWizardViewModel(
        IAccountUseCases accounts,
        IOAuthClientRegistry clients,
        IAccountWizardPlatform platform,
        TimeProvider time,
        IOverlayPresenter presenter)
        : base(presenter)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(time);
        _accounts = accounts;
        _clients = clients;
        _platform = platform;

        ProviderOptions =
        [
            new ProviderOption(AccountWizardText.Get("ProviderAutomatic"), null),
            .. MailProviders.All.Select(provider => new ProviderOption(provider.DisplayName, provider)),
        ];
        _selectedProvider = ProviderOptions[0];

        Incoming = new ServerSettingsViewModel(AccountWizardText.Get("IncomingServer"));
        Outgoing = new ServerSettingsViewModel(AccountWizardText.Get("OutgoingServer"));
        Incoming.EndpointChanged += (_, _) => _incomingPin = null;
        Outgoing.EndpointChanged += (_, _) => _outgoingPin = null;
        IncomingCheck = new ServerCheckViewModel(MailService.Incoming, Incoming.Title, time.LocalTimeZone, TrustAsync, () => !IsBusy);
        OutgoingCheck = new ServerCheckViewModel(MailService.Outgoing, Outgoing.Title, time.LocalTimeZone, TrustAsync, () => !IsBusy);

        NextCommand = Track(new AsyncRelayCommand(NextAsync, () => !IsBusy && _emailAddress.Trim().Length > 0));
        BackCommand = Track(new RelayCommand(Back, () => !IsBusy && _step is not (AccountWizardStep.Address or AccountWizardStep.OAuthWaiting or AccountWizardStep.Checking) && !(IsReconfiguring && _step is AccountWizardStep.OAuthClientImport or AccountWizardStep.OAuthSignIn or AccountWizardStep.AppPassword or AccountWizardStep.ManualSettings)));
        ImportClientFileCommand = Track(new AsyncRelayCommand(ImportClientFileAsync, () => !IsBusy));
        ImportMicrosoftClientCommand = Track(new AsyncRelayCommand(ImportMicrosoftClientAsync, () => !IsBusy && _microsoftClientId.Trim().Length > 0));
        OpenConsoleCommand = Track(new RelayCommand(OpenConsole));
        ChangeClientCommand = Track(new RelayCommand(() => GoTo(AccountWizardStep.OAuthClientImport), () => !IsBusy));
        SignInCommand = Track(new AsyncRelayCommand(SignInAsync, () => !IsBusy));
        CancelSignInCommand = Track(new RelayCommand(() => _signIn?.Cancel(), () => _step == AccountWizardStep.OAuthWaiting));
        CopySignInAddressCommand = Track(new RelayCommand(CopySignInAddress, () => _authorizationAddress is not null));
        SubmitCommand = Track(new AsyncRelayCommand(SubmitAsync, () => !IsBusy && _hasPassword));
        RetryCommand = Track(new AsyncRelayCommand(RetryAsync, () => !IsBusy));
        EditSettingsCommand = Track(new RelayCommand(() => GoTo(SettingsStep), () => !IsBusy));
    }

    /// <summary>帳號已新增或重新連線；引發時精靈已經關閉。即使使用者在寫入開始之後才關閉精靈，帳號加入時仍會引發。</summary>
    public event EventHandler<AccountAddedEventArgs>? AccountAdded;

    public AccountWizardStep Step
    {
        get => _step;
        private set
        {
            if (SetProperty(ref _step, value))
            {
                OnPropertyChanged(nameof(StepTitle));
                RefreshCommands();
            }
        }
    }

    /// <summary>
    /// 精靈正在重新設定一個既有的帳號（<see cref="OpenForReconfigure"/>）：位址不能改變，設定與匯入用戶端的步驟不能回到位址步驟，
    /// 完成時取代那個帳號的設定。
    /// </summary>
    public bool IsReconfiguring => _reconfiguring is not null;

    /// <summary>目前步驟的標題；也是輔助技術讀出的步驟名稱。</summary>
    public string StepTitle => AccountWizardText.Get("Step_" + _step);

    /// <summary>依位址或選擇的郵件服務決定的新增方式；位址步驟之後才有意義。</summary>
    public AccountWizardFlow Flow
    {
        get => _flow;
        private set => SetProperty(ref _flow, value);
    }

    /// <summary>使用者輸入的電子郵件位址；按下「繼續」時才驗證格式，修改時清除先前的錯誤。</summary>
    public string EmailAddress
    {
        get => _emailAddress;
        set
        {
            if (SetProperty(ref _emailAddress, value ?? string.Empty))
            {
                ClearError();
                NextCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>帳號的顯示名稱；選填。</summary>
    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value ?? string.Empty);
    }

    /// <summary>「郵件服務」的選項：依位址判斷，以及每個內建的供應者（自訂網域託管在 Google 或 Microsoft 時由使用者選擇）。</summary>
    public IReadOnlyList<ProviderOption> ProviderOptions { get; }

    public ProviderOption SelectedProvider
    {
        get => _selectedProvider;
        set
        {
            if (value is not null && SetProperty(ref _selectedProvider, value))
            {
                ClearError();
            }
        }
    }

    /// <summary>供應者的品牌名稱；手動設定時是位址的網域。</summary>
    public string ProviderName => _suggestion?.Provider?.DisplayName ?? Domain(_suggestion?.Address);

    /// <summary>供應者的設定說明（應用程式專用密碼的取得方式、需要啟用的設定）；手動設定時為 <see langword="null"/>。</summary>
    public string? ProviderHelp => _suggestion?.Provider is { } provider ? AccountWizardText.ProviderHelp(provider) : null;

    /// <summary>密碼步驟的說明。</summary>
    public string PasswordIntro => _suggestion?.Provider is { RequiresAppPassword: true }
        ? AccountWizardText.Format("AppPasswordIntro", ProviderName)
        : AccountWizardText.Format("ProviderPasswordIntro", ProviderName);

    /// <summary>密碼欄位的標籤：供應者要求應用程式專用密碼時明確標示。</summary>
    public string PasswordLabel => AccountWizardText.Get(_suggestion?.Provider is { RequiresAppPassword: true } ? "AppPasswordLabel" : "PasswordLabel");

    /// <summary>手動設定的收信伺服器。</summary>
    public ServerSettingsViewModel Incoming { get; }

    /// <summary>手動設定的寄信伺服器。</summary>
    public ServerSettingsViewModel Outgoing { get; }

    /// <summary>
    /// 檢視的密碼欄位；檢視在繫結時設定。精靈關閉時清為 <see langword="null"/>，不保留對已移除檢視的參照。
    /// </summary>
    public IPasswordInput? PasswordInput { get; set; }

    /// <summary>密碼欄位是否有內容，由檢視在密碼改變時設定；決定「檢查並新增帳號」能否按下。</summary>
    public bool HasPassword
    {
        get => _hasPassword;
        set
        {
            if (SetProperty(ref _hasPassword, value))
            {
                SubmitCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>以 OAuth 登入的供應者是 Google：匯入用戶端設定檔。</summary>
    public bool IsGoogleImport => _suggestion?.OAuthProvider == OAuthProvider.Google;

    /// <summary>以 OAuth 登入的供應者是 Microsoft：輸入應用程式識別碼與租用戶。</summary>
    public bool IsMicrosoftImport => _suggestion?.OAuthProvider == OAuthProvider.Microsoft;

    /// <summary>匯入步驟的說明：為什麼需要自己的 OAuth 用戶端。</summary>
    public string? ImportIntro => OAuthText("ImportIntro_");

    /// <summary>匯入步驟的指引：建立用戶端的步驟。</summary>
    public string? ImportSteps => OAuthText("ImportSteps_");

    /// <summary>開啟建立用戶端的網站的按鈕文字。</summary>
    public string? OpenConsoleText => OAuthText("OpenConsole_");

    /// <summary>Microsoft 的應用程式（用戶端）識別碼。</summary>
    public string MicrosoftClientId
    {
        get => _microsoftClientId;
        set
        {
            if (SetProperty(ref _microsoftClientId, value ?? string.Empty))
            {
                ClearError();
                ImportMicrosoftClientCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>Microsoft 的租用戶；空白時使用 <c>common</c>。</summary>
    public string MicrosoftTenant
    {
        get => _microsoftTenant;
        set
        {
            if (SetProperty(ref _microsoftTenant, value ?? string.Empty))
            {
                ClearError();
            }
        }
    }

    /// <summary>登入步驟的說明。</summary>
    public string SignInIntro => AccountWizardText.Format("SignInIntro", ProviderName);

    /// <summary>等待登入時的說明：準備中、已在瀏覽器開啟，或瀏覽器沒有開啟而要複製網址。</summary>
    public string WaitingText => _authorizationAddress is null ? AccountWizardText.Get("WaitingStarting")
        : _browserOpened ? AccountWizardText.Format("WaitingBrowserOpened", ProviderName)
        : AccountWizardText.Get("WaitingBrowserNotOpened");

    /// <summary>瀏覽器沒有開啟：檢視把「複製登入網址」顯示為主要動作。</summary>
    public bool BrowserFailedToOpen => _authorizationAddress is not null && !_browserOpened;

    /// <summary>複製登入網址之後的確認文字；沒有複製時為 <see langword="null"/>。</summary>
    public string? CopyStatus
    {
        get => _copyStatus;
        private set => SetProperty(ref _copyStatus, value);
    }

    /// <summary>收信伺服器的檢查結果。</summary>
    public ServerCheckViewModel IncomingCheck { get; }

    /// <summary>寄信伺服器的檢查結果。</summary>
    public ServerCheckViewModel OutgoingCheck { get; }

    /// <summary>檢查結果步驟中重新檢查的按鈕文字：OAuth 要再登入一次。</summary>
    public string RetryText => AccountWizardText.Get(_flow == AccountWizardFlow.OAuth ? "RetrySignIn" : "Retry");

    /// <summary>目前步驟的錯誤：發生了什麼。沒有錯誤時為 <see langword="null"/>。</summary>
    public string? ErrorText
    {
        get => _errorText;
        private set => SetProperty(ref _errorText, value);
    }

    /// <summary>目前步驟的錯誤：使用者可以怎麼做。可能沒有。</summary>
    public string? ErrorAdvice
    {
        get => _errorAdvice;
        private set => SetProperty(ref _errorAdvice, value);
    }

    /// <summary>有工作進行中（讀取登錄、匯入、新增）；除了取消之外的命令都停用。</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RefreshCommands();
            }
        }
    }

    /// <summary>位址步驟的「繼續」：驗證位址並依供應者前往下一步。</summary>
    public IAsyncRelayCommand NextCommand { get; }

    /// <summary>回到上一步：設定步驟回到位址，檢查結果回到設定。</summary>
    public IRelayCommand BackCommand { get; }

    /// <summary>選擇並匯入 Google 的用戶端設定檔。</summary>
    public IAsyncRelayCommand ImportClientFileCommand { get; }

    /// <summary>匯入 Microsoft 的應用程式識別碼與租用戶。</summary>
    public IAsyncRelayCommand ImportMicrosoftClientCommand { get; }

    /// <summary>以系統瀏覽器開啟建立 OAuth 用戶端的網站。</summary>
    public IRelayCommand OpenConsoleCommand { get; }

    /// <summary>從登入步驟回到匯入步驟，換成另一個用戶端。</summary>
    public IRelayCommand ChangeClientCommand { get; }

    /// <summary>開始 OAuth 登入並在完成後做登入檢查。</summary>
    public IAsyncRelayCommand SignInCommand { get; }

    /// <summary>取消等待中的 OAuth 登入；回到登入步驟，不留下帳號或機密。</summary>
    public IRelayCommand CancelSignInCommand { get; }

    /// <summary>把授權網址複製到剪貼簿，讓使用者自行在瀏覽器開啟。</summary>
    public IRelayCommand CopySignInAddressCommand { get; }

    /// <summary>以密碼檢查並新增帳號。</summary>
    public IAsyncRelayCommand SubmitCommand { get; }

    /// <summary>以目前的設定再檢查一次（OAuth 會再登入一次）。</summary>
    public IAsyncRelayCommand RetryCommand { get; }

    /// <summary>從檢查結果回到設定步驟修改。</summary>
    public IRelayCommand EditSettingsCommand { get; }

    private AccountWizardStep SettingsStep => _flow switch
    {
        AccountWizardFlow.OAuth => AccountWizardStep.OAuthSignIn,
        AccountWizardFlow.ProviderPassword => AccountWizardStep.AppPassword,
        _ => AccountWizardStep.ManualSettings,
    };

    /// <summary>把 <c>account.add</c> 綁定到開啟精靈。</summary>
    public void BindCommand(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Bind(CommandIds.AddAccount, _ => Open());
    }

    /// <summary>
    /// 以重新設定既有帳號的方式開啟：新的工作階段，位址與顯示名稱取自帳號，伺服器以 <see cref="AccountReconfiguration.Suggestion"/> 帶入，
    /// 直接前往設定步驟（密碼帳號是手動設定，OAuth 帳號是登入）。完成時取代這個帳號的設定，結果是重新連線。
    /// </summary>
    public void OpenForReconfigure(AccountReconfiguration target)
    {
        ArgumentNullException.ThrowIfNull(target);
        Open();
        _reconfiguring = target.Account;
        _emailAddress = target.Address;
        _displayName = target.DisplayName;
        Prepare(target.Suggestion());
        OnPropertyChanged(nameof(EmailAddress));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(IsReconfiguring));
        GoTo(SettingsStep);
        RefreshCommands();
    }

    /// <summary>每次開啟都是新的工作階段：清空位址、設定、放行的指紋與錯誤，回到第一步。</summary>
    protected override void Refresh()
    {
        // 前一個工作階段的工作可能還在等待它的權杖，所以只取消、不處置；已取消而沒有計時器的來源不持有需要釋放的資源
        _session.Cancel();
        _session = new CancellationTokenSource();
        _signIn = null;
        _suggestion = null;
        _preparedFor = null;
        _incomingPin = null;
        _outgoingPin = null;
        _authorizationAddress = null;
        _browserOpened = false;
        _emailAddress = string.Empty;
        _displayName = string.Empty;
        _microsoftClientId = string.Empty;
        _microsoftTenant = string.Empty;
        _selectedProvider = ProviderOptions[0];
        _flow = AccountWizardFlow.Manual;
        _step = AccountWizardStep.Address;
        _errorText = null;
        _errorAdvice = null;
        _copyStatus = null;
        _isBusy = false;
        _reconfiguring = null;
        IncomingCheck.Reset();
        OutgoingCheck.Reset();
        OnPropertyChanged(string.Empty);
        RefreshCommands();
    }

    /// <summary>取消進行中的工作；應用程式結束時由相依注入容器呼叫。</summary>
    public void Dispose()
    {
        _session.Cancel();
        _session.Dispose();
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsOpen) && !IsOpen)
        {
            // 關閉（取消、Esc 或完成）即結束這個工作階段：進行中的登入與檢查被取消，不再保留檢視的密碼欄位
            _session.Cancel();
            PasswordInput = null;
            HasPassword = false;
        }
    }

    private static string Domain(string? address) =>
        address is null ? string.Empty : address[(address.LastIndexOf('@') + 1)..];

    private T Track<T>(T command)
        where T : IRelayCommand
    {
        _commands.Add(command);
        return command;
    }

    private void RefreshCommands()
    {
        foreach (IRelayCommand command in _commands)
        {
            command.NotifyCanExecuteChanged();
        }

        IncomingCheck.TrustCertificateCommand.NotifyCanExecuteChanged();
        OutgoingCheck.TrustCertificateCommand.NotifyCanExecuteChanged();
    }

    private string? OAuthText(string prefix) => _suggestion?.OAuthProvider is { } provider ? AccountWizardText.Get(prefix + provider) : null;

    private bool IsCurrent(CancellationTokenSource session) => ReferenceEquals(session, _session) && IsOpen;

    private void GoTo(AccountWizardStep step)
    {
        ClearError();
        CopyStatus = null;
        Step = step;
    }

    private void ShowError(string? text, string? advice)
    {
        ErrorText = text;
        ErrorAdvice = advice;
    }

    private void ClearError() => ShowError(null, null);

    /// <summary>
    /// 位址必須恰好有一個 @、不含空白與控制字元、網域有點；其餘規則（網域是合法的主機名稱）由自動帶入判斷。
    /// 使用者選擇了郵件服務時以該服務的描述產生建議值。
    /// </summary>
    private bool TryResolve(out ConnectionSuggestion? suggestion)
    {
        suggestion = null;
        string address = _emailAddress.Trim();
        int at = address.IndexOf('@', StringComparison.Ordinal);
        if (at < 0 || at != address.LastIndexOf('@') || address.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) || !address[(at + 1)..].Contains('.', StringComparison.Ordinal))
        {
            return false;
        }

        return _selectedProvider.Provider is { } chosen
            ? ProviderAutofill.TrySuggestFor(chosen, address, out suggestion)
            : ProviderAutofill.TrySuggest(address, out suggestion);
    }

    /// <summary>
    /// 以新的建議值準備後續的步驟。位址或郵件服務沒有改變時保留使用者在手動設定中的修改與放行的指紋；
    /// 改變時以建議值重新填入，先前的檢查結果與指紋都不再適用。
    /// </summary>
    private void Prepare(ConnectionSuggestion suggestion)
    {
        string key = suggestion.Address + "\n" + (suggestion.Provider?.Id ?? string.Empty);
        if (key != _preparedFor)
        {
            _preparedFor = key;
            Incoming.Load(suggestion.Incoming);
            Outgoing.Load(suggestion.Outgoing);
            _incomingPin = null;
            _outgoingPin = null;
            IncomingCheck.Reset();
            OutgoingCheck.Reset();
        }

        _suggestion = suggestion;
        Flow = suggestion.Provider switch
        {
            null => AccountWizardFlow.Manual,
            { OAuthProvider: not null } => AccountWizardFlow.OAuth,
            _ => AccountWizardFlow.ProviderPassword,
        };

        OnPropertyChanged(nameof(ProviderName));
        OnPropertyChanged(nameof(ProviderHelp));
        OnPropertyChanged(nameof(PasswordIntro));
        OnPropertyChanged(nameof(PasswordLabel));
        OnPropertyChanged(nameof(IsGoogleImport));
        OnPropertyChanged(nameof(IsMicrosoftImport));
        OnPropertyChanged(nameof(ImportIntro));
        OnPropertyChanged(nameof(ImportSteps));
        OnPropertyChanged(nameof(OpenConsoleText));
        OnPropertyChanged(nameof(SignInIntro));
        OnPropertyChanged(nameof(RetryText));
    }

    private async Task NextAsync()
    {
        if (!TryResolve(out ConnectionSuggestion? suggestion))
        {
            ShowError(AccountWizardText.Get("AddressInvalid"), null);
            return;
        }

        Prepare(suggestion!);
        if (_flow != AccountWizardFlow.OAuth)
        {
            GoTo(SettingsStep);
            return;
        }

        CancellationTokenSource session = _session;
        OAuthClientRegistration? registration;
        IsBusy = true;
        try
        {
            registration = await _clients.GetAsync(suggestion!.OAuthProvider!.Value, session.Token);
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            EndWork(session);
        }

        if (IsCurrent(session))
        {
            GoTo(registration is null ? AccountWizardStep.OAuthClientImport : AccountWizardStep.OAuthSignIn);
        }
    }

    private void Back()
    {
        switch (_step)
        {
            case AccountWizardStep.CheckResult:
                GoTo(SettingsStep);
                break;
            case AccountWizardStep.OAuthClientImport or AccountWizardStep.OAuthSignIn or AccountWizardStep.AppPassword or AccountWizardStep.ManualSettings when !IsReconfiguring:
                GoTo(AccountWizardStep.Address);
                break;
        }
    }

    private void OpenConsole()
    {
        if (_suggestion?.OAuthProvider is { } provider)
        {
            _platform.OpenWebPage(provider == OAuthProvider.Google ? GoogleConsole : MicrosoftConsole);
        }
    }

    private async Task ImportClientFileAsync()
    {
        CancellationTokenSource session = _session;
        ClearError();
        string? content;
        try
        {
            content = await _platform.PickClientFileAsync(session.Token);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowError(AccountWizardText.Get("ImportFileUnreadable"), null);
            return;
        }

        if (content is not null && IsCurrent(session))
        {
            await ImportAsync(session, token => _clients.ImportGoogleAsync(content, token));
        }
    }

    private Task ImportMicrosoftClientAsync()
    {
        string clientId = _microsoftClientId;
        string tenant = _microsoftTenant;
        return ImportAsync(_session, token => _clients.ImportMicrosoftAsync(clientId, tenant, token));
    }

    private async Task ImportAsync(CancellationTokenSource session, Func<CancellationToken, Task<OAuthClientImportResult>> import)
    {
        ClearError();
        OAuthClientImportResult result;
        IsBusy = true;
        try
        {
            result = await import(session.Token);
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            EndWork(session);
        }

        if (!IsCurrent(session))
        {
            return;
        }

        if (result.Problem is { } problem)
        {
            ShowError(AccountWizardText.ImportProblem(problem), null);
            return;
        }

        GoTo(AccountWizardStep.OAuthSignIn);
    }

    private async Task SignInAsync()
    {
        if (_suggestion?.Provider is not { OAuthProvider: not null } provider)
        {
            return;
        }

        string address = _suggestion.Address;
        CancellationTokenSource session = _session;
        using CancellationTokenSource signIn = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        SynchronizationContext? ui = SynchronizationContext.Current;
        _signIn = signIn;
        SetAuthorization(null, browserOpened: false);
        IncomingCheck.Reset();
        OutgoingCheck.Reset();
        GoTo(AccountWizardStep.OAuthWaiting);
        var request = new OAuthAccountRequest(provider, _displayName.Trim())
        {
            IncomingPinnedCertificate = _incomingPin,
            OutgoingPinnedCertificate = _outgoingPin,
            ReplacesAccount = _reconfiguring,
        };

        AccountSetupResult? result = null;
        bool accountGone = false;
        IsBusy = true;
        try
        {
            result = await _accounts.AddOAuthAccountAsync(request, started => OnAuthorizationStarted(session, ui, started), signIn.Token);
        }
        catch (IOException)
        {
            // 無法寫入新的機密（磁碟錯誤）；這時沒有建立任何東西
        }
        catch (InvalidOperationException) when (IsReconfiguring)
        {
            // 重新設定中的帳號在精靈開著的期間被移除了
            accountGone = true;
        }
        finally
        {
            if (ReferenceEquals(_signIn, signIn))
            {
                _signIn = null;
            }

            EndWork(session);
            if (ReferenceEquals(session, _session))
            {
                SetAuthorization(null, browserOpened: false);
            }
        }

        if (accountGone)
        {
            ShowAccountGone(session);
            return;
        }

        Handle(session, result, address);
    }

    /// <summary>授權網址產生、瀏覽器嘗試開啟之後：顯示等待的說明與複製網址的方式。可能在介面執行緒以外的執行緒上被呼叫。</summary>
    private void OnAuthorizationStarted(CancellationTokenSource session, SynchronizationContext? ui, OAuthAuthorizationStarted started)
    {
        void Apply()
        {
            if (ReferenceEquals(session, _session) && _step == AccountWizardStep.OAuthWaiting)
            {
                SetAuthorization(started.AuthorizationUri, started.BrowserOpened);
            }
        }

        if (ui is null || ui == SynchronizationContext.Current)
        {
            Apply();
        }
        else
        {
            ui.Post(_ => Apply(), null);
        }
    }

    private void SetAuthorization(Uri? address, bool browserOpened)
    {
        _authorizationAddress = address;
        _browserOpened = browserOpened;
        OnPropertyChanged(nameof(WaitingText));
        OnPropertyChanged(nameof(BrowserFailedToOpen));
        CopySignInAddressCommand.NotifyCanExecuteChanged();
    }

    private void CopySignInAddress()
    {
        if (_authorizationAddress is { } address && _platform.CopyText(address.AbsoluteUri))
        {
            CopyStatus = AccountWizardText.Get("SignInAddressCopied");
        }
    }

    private async Task SubmitAsync()
    {
        if (_flow == AccountWizardFlow.Manual && !(Incoming.IsValid && Outgoing.IsValid))
        {
            Incoming.ShowErrors();
            Outgoing.ShowErrors();
            return;
        }

        string password = PasswordInput?.ReadPassword() ?? string.Empty;
        if (password.Length > 0)
        {
            await AddWithPasswordAsync(password);
        }
    }

    private async Task AddWithPasswordAsync(string password)
    {
        if (_suggestion is not { } suggestion)
        {
            return;
        }

        ConnectionSuggestion servers = _flow == AccountWizardFlow.Manual
            ? suggestion with { Incoming = Incoming.ApplyTo(suggestion.Incoming), Outgoing = Outgoing.ApplyTo(suggestion.Outgoing) }
            : suggestion;
        var request = new PasswordAccountRequest(servers, _displayName.Trim())
        {
            IncomingPinnedCertificate = _incomingPin,
            OutgoingPinnedCertificate = _outgoingPin,
            ReplacesAccount = _reconfiguring,
        };

        CancellationTokenSource session = _session;
        IncomingCheck.SetChecking();
        OutgoingCheck.SetChecking();
        GoTo(AccountWizardStep.Checking);
        AccountSetupResult? result = null;
        IsBusy = true;
        try
        {
            result = await _accounts.AddPasswordAccountAsync(request, password, session.Token);
        }
        catch (IOException)
        {
            // 無法寫入密碼的機密（磁碟錯誤）；這時沒有建立任何東西
        }
        catch (InvalidOperationException) when (IsReconfiguring)
        {
            // 重新設定中的帳號在精靈開著的期間被移除了；剛建立的機密已由用例刪除
            EndWork(session);
            ShowAccountGone(session);
            return;
        }
        finally
        {
            EndWork(session);
        }

        Handle(session, result, servers.Address);
    }

    /// <summary>以目前的設定與放行的指紋再新增一次。密碼欄位已被清空時回到設定步驟讓使用者重新輸入。</summary>
    private Task RetryAsync()
    {
        if (_flow == AccountWizardFlow.OAuth)
        {
            return SignInAsync();
        }

        string password = PasswordInput?.ReadPassword() ?? string.Empty;
        if (password.Length == 0 || (_flow == AccountWizardFlow.Manual && !(Incoming.IsValid && Outgoing.IsValid)))
        {
            GoTo(SettingsStep);
            return Task.CompletedTask;
        }

        return AddWithPasswordAsync(password);
    }

    /// <summary>使用者信任了伺服器出示的憑證：記下它的指紋並重新新增。</summary>
    private Task TrustAsync(ServerCheckViewModel check)
    {
        if (check.Certificate is not { } certificate)
        {
            return Task.CompletedTask;
        }

        if (check.Service == MailService.Incoming)
        {
            _incomingPin = certificate.Sha256;
        }
        else
        {
            _outgoingPin = certificate.Sha256;
        }

        return RetryAsync();
    }

    private void EndWork(CancellationTokenSource session)
    {
        if (ReferenceEquals(session, _session))
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 依新增的結果前往下一步。帳號加入時關閉精靈並通知呼叫端，即使精靈在這之前已被關閉；
    /// 其他結果只在這個工作階段仍開啟時改變畫面。<paramref name="result"/> 為 <see langword="null"/> 表示本機無法保存資料。
    /// </summary>
    private void Handle(CancellationTokenSource session, AccountSetupResult? result, string address)
    {
        if (result is { Succeeded: true, Account: { } account })
        {
            string message = AccountWizardText.Format(
                result.Outcome == AccountSetupOutcome.Added ? "CompletedAdded" : "CompletedReconnected",
                result.OAuthSignIn?.Address ?? address);
            if (IsCurrent(session))
            {
                Close();
            }

            AccountAdded?.Invoke(this, new AccountAddedEventArgs(account, result.Outcome, message));
            return;
        }

        if (!IsCurrent(session))
        {
            return;
        }

        switch (result?.Outcome)
        {
            case null:
                GoTo(SettingsStep);
                ShowError(AccountWizardText.Get("LocalSaveFailed"), AccountWizardText.Get("LocalSaveFailedAdvice"));
                break;
            case AccountSetupOutcome.SignInCheckFailed:
                IncomingCheck.Apply(result.Check!.Incoming);
                OutgoingCheck.Apply(result.Check.Outgoing);
                GoTo(AccountWizardStep.CheckResult);
                break;
            case AccountSetupOutcome.OAuthSignInFailed:
                GoTo(AccountWizardStep.OAuthSignIn);
                ShowSignInFailure(result.OAuthSignIn!);
                break;
            case AccountSetupOutcome.OAuthClientUnavailable:
                GoTo(AccountWizardStep.OAuthClientImport);
                if (result.Error is not null)
                {
                    ShowError(AccountWizardText.Get("ClientUnavailable"), null);
                }

                break;
            default:
                // 取消：回到設定步驟，沒有留下任何東西，也沒有需要說明的錯誤
                IncomingCheck.Reset();
                OutgoingCheck.Reset();
                GoTo(SettingsStep);
                break;
        }
    }

    /// <summary>重新設定中的帳號已經不存在：回到設定步驟並說明，沒有寫入任何東西。</summary>
    private void ShowAccountGone(CancellationTokenSource session)
    {
        if (!IsCurrent(session))
        {
            return;
        }

        IncomingCheck.Reset();
        OutgoingCheck.Reset();
        GoTo(SettingsStep);
        ShowError(AccountsSettingsStrings.Get("Account.NotFound"), null);
    }

    private void ShowSignInFailure(OAuthSignInResult signIn)
    {
        switch (signIn)
        {
            case { Outcome: OAuthSignInOutcome.TimedOut, RejectedRedirects: > 0 }:
                ShowError(AccountWizardText.Get("SignInStaleResponse"), null);
                break;
            case { Outcome: OAuthSignInOutcome.WrongAccount }:
                ShowError(AccountsSettingsStrings.Format("Reconfigure.WrongAccount", _emailAddress), null);
                break;
            case { Outcome: OAuthSignInOutcome.TimedOut }:
                ShowError(AccountWizardText.Get("SignInTimedOut"), AccountWizardText.Get("SignInTimedOutAdvice"));
                break;
            case { Error: { } error }:
                ShowError(AccountWizardText.ErrorReason(error.Reason), AccountWizardText.ErrorAdvice(error.Reason));
                break;
            default:
                ShowError(AccountWizardText.Get("SignInFailed"), AccountWizardText.Get("SignInFailedAdvice"));
                break;
        }
    }
}
