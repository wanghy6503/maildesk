using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Accounts;
using MailDesk.Core.Calendar;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Contacts;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Accounts.Settings;

/// <summary>要求哪一種授權範圍。</summary>
public enum SyncAuthorizationScope
{
    /// <summary>通訊錄。</summary>
    Contacts,

    /// <summary>行事曆。</summary>
    Calendar,
}

/// <summary>要求授權的結果（分類與漸進同意的結果相同）。</summary>
public enum SyncAuthorizationOutcome
{
    /// <summary>使用者同意，範圍已授予並保存。</summary>
    Granted,

    /// <summary>使用者在瀏覽器中取消了授權。</summary>
    Cancelled,

    /// <summary>等待瀏覽器完成授權逾時。</summary>
    TimedOut,

    /// <summary>登入的帳號與這個帳號不同。</summary>
    WrongAccount,

    /// <summary>帳號、供應者或這個版本不支援取得這個範圍。</summary>
    NotSupported,

    /// <summary>失敗（使用者拒絕、取消勾選了範圍、無法連線等）。</summary>
    Failed,
}

/// <summary>
/// 為 OAuth 帳號以漸進同意取得通訊錄或行事曆的授權範圍：在系統瀏覽器中要求，保留已授予的範圍。
/// 形狀與 Core 的漸進同意服務相同（帳號、範圍的種類、結果的分類），整合時以它的轉接取代。所有方法都在介面執行緒上呼叫。
/// </summary>
public interface ISyncAuthorization
{
    /// <summary>
    /// 為帳號要求授權範圍；使用者在瀏覽器中完成或取消之後才傳回。帳號的設定顯示已授予時仍可能在同步時回報未授予
    /// （使用者在供應者的網站撤銷），所以區段在同步回報未授予時一律重新要求，不先查狀態。
    /// </summary>
    /// <param name="account">帳號。</param>
    /// <param name="scope">要求的範圍。</param>
    /// <param name="authorizationStarted">
    /// 授權網址產生、嘗試開啟瀏覽器之後呼叫一次（可能在介面執行緒以外的執行緒上），讓介面顯示等待的說明並提供複製網址；
    /// 沒有開啟瀏覽器就結束的要求不呼叫。
    /// </param>
    /// <param name="cancellationToken">取消等待。</param>
    Task<SyncAuthorizationOutcome> RequestAsync(
        AccountId account,
        SyncAuthorizationScope scope,
        Action<OAuthAuthorizationStarted>? authorizationStarted,
        CancellationToken cancellationToken);
}

/// <summary>
/// 帳號設定中的同步區段（「通訊錄」與「行事曆」共用的流程）：開關、OAuth 帳號的同意說明與授權、探索失敗的原因、
/// 找不到服務時輸入 https 網址、DNS 服務紀錄指向其他網域的主機時的確認、同步狀態與「立即同步」，以及關閉前的確認。
/// </summary>
/// <remarks>
/// 開啟失敗、使用者取消授權或主機的確認時開關維持關閉；關閉時先確認會從這台電腦移除的資料，取消時開關回到開啟。
/// 只能在介面執行緒上使用。
/// </remarks>
public abstract class SyncSectionViewModel : ObservableObject, IDisposable
{
    private readonly ISyncAuthorization? _authorization;
    private readonly SyncAuthorizationScope _scope;
    private bool _enabled;
    private bool _isBusy;
    private bool _isOAuth;
    private bool _isLoaded;
    private string? _message;
    private string? _statusText;
    private string? _pendingHost;
    private Uri? _pendingUrl;
    private bool _needsAuthorization;
    private bool _showsUrlEntry;
    private string _urlText = string.Empty;
    private object? _authorizing;
    private Uri? _authorizationAddress;
    private bool _browserOpened;

    private protected SyncSectionViewModel(AccountsSettingsServices services, SettingsCenterPageContext context, AccountId account, SyncAuthorizationScope scope)
    {
        Services = services;
        Context = context;
        Account = account;
        _scope = scope;
        _authorization = services.SyncAuthorization;
        SyncNowCommand = new RelayCommand(SyncNow, () => _enabled && !_isBusy);
        ConfirmHostCommand = new AsyncRelayCommand(ConfirmHostAsync, () => _pendingHost is not null && !_isBusy);
        CancelHostCommand = new RelayCommand(CancelHost, () => _pendingHost is not null);
        AuthorizeCommand = new AsyncRelayCommand(AuthorizeAsync, () => _needsAuthorization && !_isBusy);
        UseUrlCommand = new AsyncRelayCommand(UseUrlAsync, () => !_isBusy);
        CopyAuthorizationAddressCommand = new RelayCommand(CopyAuthorizationAddress, () => _authorizationAddress is not null && Services.Platform is not null);
    }

    public AccountId Account { get; }

    /// <summary>介面自動化識別碼的開頭，例如 <c>MailDesk.Settings.Accounts.Contacts</c>。</summary>
    public string AutomationPrefix => "MailDesk.Settings.Accounts." + Prefix.TrimEnd('.');

    /// <summary>區段的標題（「通訊錄」或「行事曆」）。</summary>
    public string Heading => Text("Heading");

    /// <summary>開關的文字。</summary>
    public string SwitchLabel => Text("Switch");

    /// <summary>這種帳號支援同步；否時只顯示 <see cref="NotSupportedText"/>。</summary>
    public virtual bool IsSupported => true;

    /// <summary>不支援時的說明；支援時為 <see langword="null"/>。</summary>
    public virtual string? NotSupportedText => null;

    /// <summary>OAuth 帳號開啟時會在瀏覽器中要求授權的說明；密碼類帳號為 <see langword="null"/>。</summary>
    public string? ConsentNotice => _isOAuth ? Text("Consent") : null;

    /// <summary>同步開啟。設為是時探索並開啟；設為否時先確認再關閉。</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (value == _enabled || _isBusy || !_isLoaded)
            {
                OnPropertyChanged();
                return;
            }

            CurrentWork = value ? TurnOnAsync(UserUrl(), null) : TurnOffAsync();
        }
    }

    /// <summary>正在開啟、關閉或授權。</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                NotifyCommands();
            }
        }
    }

    /// <summary>上一個動作的結果或失敗的原因；沒有時為 <see langword="null"/>。</summary>
    public string? Message
    {
        get => _message;
        private protected set => SetProperty(ref _message, value);
    }

    /// <summary>同步的狀態（最近一次完成的時間、錯誤的原因）；沒有開啟或沒有狀態時為 <see langword="null"/>。</summary>
    public string? StatusText
    {
        get => _statusText;
        private protected set => SetProperty(ref _statusText, value);
    }

    /// <summary>等待使用者確認的主機；沒有時為 <see langword="null"/>。</summary>
    public string? PendingHost
    {
        get => _pendingHost;
        private set
        {
            if (SetProperty(ref _pendingHost, value))
            {
                OnPropertyChanged(nameof(HostConfirmationText));
                NotifyCommands();
            }
        }
    }

    /// <summary>主機確認的說明：主機名稱，以及確認後才會送出帳密。</summary>
    public string? HostConfirmationText => _pendingHost is { } host ? Text("HostConfirmation", host) : null;

    public string ConfirmHostLabel => Text("ConfirmHost");

    public string CancelHostLabel => Text("CancelHost");

    /// <summary>OAuth 帳號還沒有這個授權範圍：顯示說明與「在瀏覽器中授權」。</summary>
    public bool NeedsAuthorization
    {
        get => _needsAuthorization;
        private set
        {
            if (SetProperty(ref _needsAuthorization, value))
            {
                OnPropertyChanged(nameof(AuthorizationText));
                NotifyCommands();
            }
        }
    }

    public string? AuthorizationText => _needsAuthorization ? Text("AuthorizationNeeded") : null;

    public string AuthorizeLabel => Text("Authorize");

    /// <summary>正在等待使用者在瀏覽器中完成授權。</summary>
    public bool IsAuthorizing => _authorizing is not null;

    /// <summary>等待授權時的說明：準備中、已在瀏覽器開啟，或瀏覽器沒有開啟而要複製網址；沒有在等待時為 <see langword="null"/>。</summary>
    public string? AuthorizationWaitingText => _authorizing is null ? null
        : _authorizationAddress is null ? AccountsSettingsStrings.Get("Sync.Authorization.Waiting.Starting")
        : _browserOpened ? AccountsSettingsStrings.Get("Sync.Authorization.Waiting.Opened")
        : AccountsSettingsStrings.Get("Sync.Authorization.Waiting.NotOpened");

    public string CopyAuthorizationAddressLabel { get; } = AccountsSettingsStrings.Get("Sync.Authorization.Copy");

    /// <summary>把授權網址複製到剪貼簿，讓使用者自行在瀏覽器開啟。</summary>
    public IRelayCommand CopyAuthorizationAddressCommand { get; }

    /// <summary>找不到服務（密碼類帳號）：讓使用者輸入 https 網址。</summary>
    public bool ShowsUrlEntry
    {
        get => _showsUrlEntry;
        private set => SetProperty(ref _showsUrlEntry, value);
    }

    public string UrlText
    {
        get => _urlText;
        set => SetProperty(ref _urlText, value ?? string.Empty);
    }

    public string UrlLabel => Text("Url");

    public string UseUrlLabel => Text("UseUrl");

    public string SyncNowLabel { get; } = AccountsSettingsStrings.Get("Sync.SyncNow");

    public IRelayCommand SyncNowCommand { get; }

    public IAsyncRelayCommand ConfirmHostCommand { get; }

    public IRelayCommand CancelHostCommand { get; }

    public IAsyncRelayCommand AuthorizeCommand { get; }

    public IAsyncRelayCommand UseUrlCommand { get; }

    /// <summary>最近一次讀取或動作；供呼叫端等待，這個工作本身不會失敗。</summary>
    public Task CurrentWork { get; private set; } = Task.CompletedTask;

    private protected AccountsSettingsServices Services { get; }

    private protected SettingsCenterPageContext Context { get; }

    /// <summary>讀取帳號的種類（是否以 OAuth 登入、供應者）與目前是否開啟。</summary>
    public Task LoadAsync() => CurrentWork = Guard(async () =>
    {
        AccountSettingsReadResult read = await Services.ConnectionSettings.ReadAsync(Account, Context.Lifetime);
        OAuthProvider? provider = read.IsLoaded ? read.Settings.OAuthClient?.Provider : null;
        _isOAuth = provider is not null;
        OnLoaded(provider);
        OnPropertyChanged(nameof(ConsentNotice));
        OnPropertyChanged(nameof(IsSupported));
        OnPropertyChanged(nameof(NotSupportedText));
        _enabled = IsSupported && await IsEnabledAsync();
        _isLoaded = true;
        OnPropertyChanged(nameof(Enabled));
        RefreshStatus();
        NotifyCommands();
    });

    public void Dispose()
    {
        DisposeCore();
        GC.SuppressFinalize(this);
    }

    /// <summary>同步狀態改變了。</summary>
    internal void RefreshStatus() => StatusText = _enabled ? ReadStatus() : null;

    // ---- 各區段實作 ----

    private protected abstract string Prefix { get; }

    /// <summary>取消對同步狀態的訂閱。</summary>
    private protected abstract void DisposeCore();

    private protected virtual void OnLoaded(OAuthProvider? provider)
    {
    }

    private protected abstract Task<bool> IsEnabledAsync();

    private protected abstract Task<EnableResult> EnableCoreAsync(Uri? url, string? host);

    private protected abstract Task<string> DisableMessageAsync();

    private protected abstract Task DisableCoreAsync();

    private protected abstract void SyncNowCore();

    private protected abstract string? ReadStatus();

    private protected string Text(string key, params object?[] arguments) =>
        arguments.Length == 0 ? AccountsSettingsStrings.Get(Prefix + key) : AccountsSettingsStrings.Format(Prefix + key, arguments);

    private protected bool IsOAuth => _isOAuth;

    // ---- 流程 ----

    private Uri? UserUrl() => _showsUrlEntry && Uri.TryCreate(_urlText.Trim(), UriKind.Absolute, out Uri? url) && url.Scheme == Uri.UriSchemeHttps ? url : null;

    private async Task TurnOnAsync(Uri? url, string? host)
    {
        Message = null;
        PendingHost = null;
        NeedsAuthorization = false;
        IsBusy = true;
        try
        {
            EnableResult result = await EnableCoreAsync(url, host);
            switch (result.Kind)
            {
                case EnableKind.Enabled:
                    _enabled = true;
                    ShowsUrlEntry = false;
                    Message = Text("Enabled");
                    break;
                case EnableKind.HostConfirmation:
                    _pendingUrl = url;
                    PendingHost = result.Host;
                    break;
                case EnableKind.AuthorizationRequired:
                    NeedsAuthorization = true;
                    break;
                default:
                    Message = result.Reason;
                    ShowsUrlEntry |= result.OffersUrl && !_isOAuth;
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
#pragma warning disable CA1031 // 開啟的非預期失敗不得讓應用程式結束；維持關閉，記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Services.ReportFailure?.Invoke(exception);
            Message = AccountsSettingsStrings.Get("Save.Failed");
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(Enabled));
            RefreshStatus();
        }
    }

    private async Task TurnOffAsync()
    {
        Message = null;
        IsBusy = true;
        try
        {
            string message = await DisableMessageAsync();
            bool confirmed = Context.Confirmations is { } confirmations
                && (await confirmations.ConfirmAsync(new ConfirmationRequest(Text("DisableTitle"), message, Text("DisablePrimary")) { IsDestructive = true })).Choice
                    == ConfirmationChoice.Primary;
            if (confirmed)
            {
                await DisableCoreAsync();
                _enabled = false;
                Message = Text("Disabled");
            }
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
#pragma warning disable CA1031 // 關閉的非預期失敗不得讓應用程式結束；維持開啟，記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Services.ReportFailure?.Invoke(exception);
            Message = AccountsSettingsStrings.Get("Save.Failed");
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(Enabled));
            RefreshStatus();
        }
    }

    private Task ConfirmHostAsync() => CurrentWork = _pendingHost is { } host ? TurnOnAsync(_pendingUrl, host) : Task.CompletedTask;

    private void CancelHost()
    {
        PendingHost = null;
        Message = Text("HostCancelled");
    }

    private Task UseUrlAsync()
    {
        if (!Uri.TryCreate(_urlText.Trim(), UriKind.Absolute, out Uri? url) || url.Scheme != Uri.UriSchemeHttps)
        {
            Message = Text("UrlInvalid");
            return Task.CompletedTask;
        }

        return CurrentWork = TurnOnAsync(url, null);
    }

    private Task AuthorizeAsync() => CurrentWork = Guard(async () =>
    {
        if (_authorization is null)
        {
            Message = AccountsSettingsStrings.Get("Sync.Authorization." + SyncAuthorizationOutcome.NotSupported);
            return;
        }

        Message = null;
        IsBusy = true;
        var request = new object();
        SynchronizationContext? ui = SynchronizationContext.Current;
        SetAuthorizing(request, null, browserOpened: false);
        SyncAuthorizationOutcome outcome;
        try
        {
            outcome = await _authorization.RequestAsync(Account, _scope, started => OnAuthorizationStarted(ui, request, started), Context.Lifetime);
        }
        finally
        {
            SetAuthorizing(null, null, browserOpened: false);
            IsBusy = false;
        }

        if (outcome == SyncAuthorizationOutcome.Granted)
        {
            await TurnOnAsync(UserUrl(), null);
            return;
        }

        Message = AccountsSettingsStrings.Get("Sync.Authorization." + outcome);
    });

    /// <summary>授權網址產生、瀏覽器嘗試開啟之後：可能在介面執行緒以外的執行緒上被呼叫；要求已經結束時忽略。</summary>
    private void OnAuthorizationStarted(SynchronizationContext? ui, object request, OAuthAuthorizationStarted started)
    {
        void Apply()
        {
            if (ReferenceEquals(_authorizing, request))
            {
                SetAuthorizing(request, started.AuthorizationUri, started.BrowserOpened);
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

    private void SetAuthorizing(object? request, Uri? address, bool browserOpened)
    {
        _authorizing = request;
        _authorizationAddress = address;
        _browserOpened = browserOpened;
        OnPropertyChanged(nameof(IsAuthorizing));
        OnPropertyChanged(nameof(AuthorizationWaitingText));
        CopyAuthorizationAddressCommand.NotifyCanExecuteChanged();
    }

    private void CopyAuthorizationAddress()
    {
        if (_authorizationAddress is { } address && Services.Platform is { } platform)
        {
            Message = platform.CopyText(address.AbsoluteUri) ? AccountsSettingsStrings.Get("Sync.Authorization.AddressCopied") : null;
        }
    }

    private void SyncNow()
    {
        SyncNowCore();
        Message = AccountsSettingsStrings.Get("Sync.Started");
    }

    private void NotifyCommands()
    {
        SyncNowCommand.NotifyCanExecuteChanged();
        ConfirmHostCommand.NotifyCanExecuteChanged();
        CancelHostCommand.NotifyCanExecuteChanged();
        AuthorizeCommand.NotifyCanExecuteChanged();
        UseUrlCommand.NotifyCanExecuteChanged();
    }

    private async Task Guard(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
#pragma warning disable CA1031 // 讀取的非預期失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Services.ReportFailure?.Invoke(exception);
            Message = AccountsSettingsStrings.Get("Save.Failed");
        }
    }

    private protected enum EnableKind
    {
        Enabled,
        Failed,
        HostConfirmation,
        AuthorizationRequired,
    }

    /// <summary>開啟的結果：已開啟、失敗（原因與是否讓使用者輸入網址）、需要確認主機或需要授權。</summary>
    private protected sealed record EnableResult(EnableKind Kind, string? Reason = null, string? Host = null, bool OffersUrl = false);
}

/// <summary>帳號設定的「通訊錄」區段。</summary>
public sealed class ContactSyncSectionViewModel : SyncSectionViewModel
{
    private readonly IContactSync _sync;
    private readonly IDisposable _subscription;

    internal ContactSyncSectionViewModel(AccountsSettingsServices services, SettingsCenterPageContext context, AccountId account, IContactSync sync)
        : base(services, context, account, SyncAuthorizationScope.Contacts)
    {
        _sync = sync;
        _subscription = sync.Subscribe(status =>
        {
            if (status.Account == account)
            {
                services.Ui.Post(_ => RefreshStatus(), null);
            }
        });
    }

    private protected override string Prefix => "Contacts.";

    private protected override void DisposeCore() => _subscription.Dispose();

    private protected override async Task<bool> IsEnabledAsync() => (await _sync.GetSettingsAsync(Account, Context.Lifetime))?.Enabled == true;

    private protected override async Task<EnableResult> EnableCoreAsync(Uri? url, string? host)
    {
        ContactSyncEnableResult result = await _sync.EnableAsync(Account, new ContactSyncEnableRequest { Url = url, ConfirmedHost = host }, Context.Lifetime);
        return result.Outcome switch
        {
            ContactSyncEnableOutcome.Enabled => new EnableResult(EnableKind.Enabled),
            ContactSyncEnableOutcome.HostConfirmationRequired => new EnableResult(EnableKind.HostConfirmation, Host: result.Host),
            ContactSyncEnableOutcome.PausedAfterRestore => new EnableResult(
                EnableKind.Failed,
                AccountsSettingsStrings.Format("Sync.EnableFailed", AccountsSettingsStrings.Get("Contacts.Outcome.PausedAfterRestore"))),
            _ when result.Failure == ContactSyncFailure.ScopeNotGranted && IsOAuth => new EnableResult(EnableKind.AuthorizationRequired),
            _ => new EnableResult(
                EnableKind.Failed,
                AccountsSettingsStrings.Format("Sync.EnableFailed", ContactSyncText.Failure(result.Failure)),
                OffersUrl: result.Failure is ContactSyncFailure.ServiceNotFound or ContactSyncFailure.HttpsRequired),
        };
    }

    private protected override async Task<string> DisableMessageAsync()
    {
        ContactSyncDisableImpact impact = await _sync.GetDisableImpactAsync(Account, Context.Lifetime);
        return Text("DisableMessage", impact.Contacts, impact.PendingChanges);
    }

    private protected override Task DisableCoreAsync() => _sync.DisableAsync(Account, Context.Lifetime);

    private protected override void SyncNowCore() => _sync.SyncNow(Account);

    private protected override string? ReadStatus() => ContactSyncText.Status(_sync.StatusOf(Account), null, Services.Time.LocalTimeZone);
}

/// <summary>帳號設定的「行事曆」區段；Microsoft 帳號不支援。</summary>
public sealed class CalendarSyncSectionViewModel : SyncSectionViewModel
{
    private readonly ICalendarSync _sync;
    private bool _supported = true;

    internal CalendarSyncSectionViewModel(AccountsSettingsServices services, SettingsCenterPageContext context, AccountId account, ICalendarSync sync)
        : base(services, context, account, SyncAuthorizationScope.Calendar)
    {
        _sync = sync;
        _sync.StatusChanged += OnStatusChanged;
    }

    public override bool IsSupported => _supported;

    public override string? NotSupportedText => _supported ? null : Text("NotSupported");

    private protected override string Prefix => "Calendar.";

    private protected override void DisposeCore() => _sync.StatusChanged -= OnStatusChanged;

    private protected override void OnLoaded(OAuthProvider? provider) => _supported = provider != OAuthProvider.Microsoft;

    private protected override Task<bool> IsEnabledAsync() => _sync.IsEnabledAsync(Account, Context.Lifetime);

    private protected override async Task<EnableResult> EnableCoreAsync(Uri? url, string? host)
    {
        CalendarEnableResult result = await _sync.EnableAsync(Account, url, host, Context.Lifetime);
        return result.Outcome switch
        {
            CalendarEnableOutcome.Enabled or CalendarEnableOutcome.AlreadyEnabled => new EnableResult(EnableKind.Enabled),
            CalendarEnableOutcome.HostConfirmationRequired => new EnableResult(EnableKind.HostConfirmation, Host: result.Host),
            CalendarEnableOutcome.AuthorizationRequired when IsOAuth => new EnableResult(EnableKind.AuthorizationRequired),
            _ => new EnableResult(
                EnableKind.Failed,
                AccountsSettingsStrings.Format("Sync.EnableFailed", AccountsSettingsStrings.Get("Calendar.Outcome." + result.Outcome)),
                OffersUrl: result.Outcome is CalendarEnableOutcome.ServiceNotFound or CalendarEnableOutcome.HttpsRequired),
        };
    }

    private protected override async Task<string> DisableMessageAsync()
    {
        CalendarDisableImpact impact = await _sync.GetDisableImpactAsync(Account, Context.Lifetime);
        return Text("DisableMessage", impact.Calendars, impact.Events, impact.PendingChanges);
    }

    private protected override Task DisableCoreAsync() => _sync.DisableAsync(Account, Context.Lifetime);

    private protected override void SyncNowCore() => _sync.SyncNow(Account);

    private protected override string? ReadStatus()
    {
        if (_sync.GetStatuses().FirstOrDefault(status => status.Account == Account) is not { } status)
        {
            return null;
        }

        string? last = status.LastCompletedAt is { } at
            ? AccountsSettingsStrings.Format("Sync.Last", TimeZoneInfo.ConvertTime(at, Services.Time.LocalTimeZone).ToString("g", CultureInfo.CurrentCulture))
            : null;
        string? error = status.Error is { } failure ? AccountWizardText.ErrorReason(failure.Reason) : null;
        return status.State switch
        {
            CalendarSyncState.Syncing => AccountsSettingsStrings.Get("Sync.Syncing"),
            CalendarSyncState.PausedAfterRestore => AccountsSettingsStrings.Get("Sync.RestoreHeld"),
            CalendarSyncState.NeedsSignIn => AccountsSettingsStrings.Get("Sync.NeedsSignIn"),
            _ when status.NeedsAttention => AccountsSettingsStrings.Format("Calendar.Failed", error ?? string.Empty).TrimEnd(),
            CalendarSyncState.Waiting => AccountsSettingsStrings.Get("Sync.Retrying"),
            _ => last,
        };
    }

    private void OnStatusChanged(object? sender, EventArgs e) => Services.Ui.Post(_ => RefreshStatus(), null);
}
