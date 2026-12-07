using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Accounts.Settings;

/// <summary>重新登入的方式，取自帳號的連線設定。</summary>
public enum AccountSignInMethod
{
    /// <summary>還沒有讀取連線設定。</summary>
    Unknown,

    /// <summary>重新輸入密碼。</summary>
    Password,

    /// <summary>在系統瀏覽器重新完成 OAuth 登入。</summary>
    OAuth,

    /// <summary>連線設定無法使用：不能重新登入，要重新設定。</summary>
    Unavailable,
}

/// <summary>
/// 帳號詳細設定中的「重新登入」：密碼帳號重新輸入密碼，OAuth 帳號在系統瀏覽器重新登入（可以複製登入網址、取消），
/// 都經由帳號的重新授權用例；通過登入檢查後才取代原本的機密。還原後的暫停期間也可以重新登入（不會離開暫停）。
/// </summary>
/// <remarks>只能在介面執行緒上使用。密碼不存在這個物件中：檢視以 <see cref="PasswordInput"/> 提供密碼欄位，只在登入的當下讀取一次。</remarks>
public sealed class AccountSignInViewModel : ObservableObject, IDisposable
{
    private readonly AccountsSettingsServices _services;
    private readonly AccountId _account;
    private readonly CancellationToken _lifetime;
    private CancellationTokenSource? _signIn;
    private AccountSignInMethod _method;
    private bool _hasPassword;
    private bool _isBusy;
    private bool _isWaiting;
    private Uri? _authorizationAddress;
    private bool _browserOpened;
    private string? _message;
    private bool _succeeded;

    internal AccountSignInViewModel(AccountsSettingsServices services, AccountId account, CancellationToken lifetime)
    {
        _services = services;
        _account = account;
        _lifetime = lifetime;
        SignInCommand = new AsyncRelayCommand(SignInAsync, () => !_isBusy && (_method == AccountSignInMethod.OAuth || (_method == AccountSignInMethod.Password && _hasPassword)));
        CancelCommand = new RelayCommand(() => _signIn?.Cancel(), () => _isWaiting);
        CopyAddressCommand = new RelayCommand(CopyAddress, () => _authorizationAddress is not null && _services.Platform is not null);
    }

    /// <summary>重新登入的方式；讀取連線設定之前是 <see cref="AccountSignInMethod.Unknown"/>。</summary>
    public AccountSignInMethod Method
    {
        get => _method;
        private set
        {
            if (SetProperty(ref _method, value))
            {
                OnPropertyChanged(nameof(IsPassword));
                OnPropertyChanged(nameof(IsOAuth));
                OnPropertyChanged(nameof(Intro));
                SignInCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsPassword => _method == AccountSignInMethod.Password;

    public bool IsOAuth => _method == AccountSignInMethod.OAuth;

    /// <summary>重新登入的說明，依方式而不同。</summary>
    public string Intro => AccountsSettingsStrings.Get("SignIn.Intro." + _method);

    /// <summary>檢視的密碼欄位；檢視在繫結時設定，卸載時清為 <see langword="null"/>。</summary>
    public IPasswordInput? PasswordInput { get; set; }

    /// <summary>密碼欄位是否有內容，由檢視在密碼改變時設定。</summary>
    public bool HasPassword
    {
        get => _hasPassword;
        set
        {
            if (SetProperty(ref _hasPassword, value))
            {
                SignInCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>正在登入（等待瀏覽器或登入檢查）。</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                SignInCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>正在等待使用者在瀏覽器完成 OAuth 登入。</summary>
    public bool IsWaiting
    {
        get => _isWaiting;
        private set
        {
            if (SetProperty(ref _isWaiting, value))
            {
                CancelCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>等待中的說明：準備中、已在瀏覽器開啟，或瀏覽器沒有開啟而要複製網址。</summary>
    public string? WaitingText => !_isWaiting ? null
        : _authorizationAddress is null ? AccountsSettingsStrings.Get("SignIn.Waiting.Starting")
        : _browserOpened ? AccountsSettingsStrings.Get("SignIn.Waiting.Opened")
        : AccountsSettingsStrings.Get("SignIn.Waiting.NotOpened");

    /// <summary>結果的說明；沒有時為 <see langword="null"/>。</summary>
    public string? Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    /// <summary>最近一次重新登入成功。</summary>
    public bool Succeeded
    {
        get => _succeeded;
        private set => SetProperty(ref _succeeded, value);
    }

    /// <summary>以密碼或 OAuth 重新登入。</summary>
    public IAsyncRelayCommand SignInCommand { get; }

    /// <summary>取消等待中的 OAuth 登入；原本的機密不變。</summary>
    public IRelayCommand CancelCommand { get; }

    /// <summary>把登入網址複製到剪貼簿，讓使用者自行在瀏覽器開啟。</summary>
    public IRelayCommand CopyAddressCommand { get; }

    /// <summary>讀取帳號的連線設定，決定重新登入的方式。讀取失敗時視為無法使用。</summary>
    public async Task LoadAsync()
    {
        try
        {
            AccountSettingsReadResult read = await _services.ConnectionSettings.ReadAsync(_account, _lifetime);
            Method = !read.IsLoaded ? AccountSignInMethod.Unavailable
                : read.Settings.Incoming.Authentication == AuthenticationMethod.OAuth2 ? AccountSignInMethod.OAuth
                : AccountSignInMethod.Password;
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
#pragma warning disable CA1031 // 讀取失敗不得讓應用程式結束；記錄並視為無法重新登入
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            Method = AccountSignInMethod.Unavailable;
        }
    }

    public void Dispose() => _signIn?.Cancel();

    private async Task SignInAsync()
    {
        Message = null;
        Succeeded = false;
        IsBusy = true;
        using CancellationTokenSource signIn = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        _signIn = signIn;
        try
        {
            ReauthorizationResult result;
            if (_method == AccountSignInMethod.Password)
            {
                string password = PasswordInput?.ReadPassword() ?? string.Empty;
                if (password.Length == 0)
                {
                    return;
                }

                result = await _services.Accounts.ReauthorizeWithPasswordAsync(_account, password, signIn.Token);
            }
            else
            {
                SynchronizationContext? ui = SynchronizationContext.Current;
                SetWaiting(true, null, browserOpened: false);
                result = await _services.Accounts.ReauthorizeWithOAuthAsync(_account, started => OnStarted(ui, signIn, started), signIn.Token);
            }

            Show(result);
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
        catch (IOException)
        {
            // 新的機密無法寫入（磁碟錯誤）；原本的機密不變
            Message = AccountsSettingsStrings.Get("SignIn.LocalSaveFailed");
        }
#pragma warning disable CA1031 // 重新登入的非預期失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            Message = AccountsSettingsStrings.Get("SignIn.Failed");
        }
        finally
        {
            if (ReferenceEquals(_signIn, signIn))
            {
                _signIn = null;
            }

            SetWaiting(false, null, browserOpened: false);
            IsBusy = false;
        }
    }

    private void Show(ReauthorizationResult result)
    {
        Succeeded = result.Succeeded;
        Message = result.Outcome switch
        {
            ReauthorizationOutcome.Reauthorized => AccountsSettingsStrings.Get("SignIn.Done"),
            ReauthorizationOutcome.SignInCheckFailed => CheckFailure(result.Check),
            ReauthorizationOutcome.OAuthSignInFailed => result.OAuthSignIn switch
            {
                { Outcome: OAuthSignInOutcome.WrongAccount } => AccountsSettingsStrings.Get("SignIn.WrongAccount"),
                { Outcome: OAuthSignInOutcome.TimedOut } => AccountsSettingsStrings.Get("SignIn.TimedOut"),
                { Error: { } error } => AccountWizardText.ErrorReason(error.Reason) + " " + AccountWizardText.ErrorAdvice(error.Reason),
                _ => AccountsSettingsStrings.Get("SignIn.Failed"),
            },
            ReauthorizationOutcome.NotApplicable => AccountsSettingsStrings.Get("SignIn.NotApplicable"),
            ReauthorizationOutcome.AccountNotFound => AccountsSettingsStrings.Get("Account.NotFound"),
            _ => null,
        };
    }

    /// <summary>登入檢查失敗：說明第一個失敗的伺服器的原因與建議。</summary>
    private static string CheckFailure(SignInCheckResult? check)
    {
        ServerSignInCheck? failed = check is null ? null : check.Incoming.Succeeded ? check.Outgoing : check.Incoming;
        return failed?.Error is { } error
            ? AccountsSettingsStrings.Format(
                "SignIn.CheckFailed",
                AccountWizardText.Get(failed.Service == MailService.Incoming ? "IncomingServer" : "OutgoingServer"),
                AccountWizardText.ErrorReason(error.Reason),
                AccountWizardText.ErrorAdvice(error.Reason))
            : AccountsSettingsStrings.Get("SignIn.Failed");
    }

    /// <summary>授權網址產生、瀏覽器嘗試開啟之後：可能在介面執行緒以外的執行緒上被呼叫。</summary>
    private void OnStarted(SynchronizationContext? ui, CancellationTokenSource signIn, OAuthAuthorizationStarted started)
    {
        void Apply()
        {
            if (ReferenceEquals(_signIn, signIn))
            {
                SetWaiting(true, started.AuthorizationUri, started.BrowserOpened);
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

    private void SetWaiting(bool waiting, Uri? address, bool browserOpened)
    {
        IsWaiting = waiting;
        _authorizationAddress = address;
        _browserOpened = browserOpened;
        OnPropertyChanged(nameof(WaitingText));
        CopyAddressCommand.NotifyCanExecuteChanged();
    }

    private void CopyAddress()
    {
        if (_authorizationAddress is { } address && _services.Platform is { } platform)
        {
            Message = platform.CopyText(address.AbsoluteUri) ? AccountsSettingsStrings.Get("SignIn.AddressCopied") : null;
        }
    }
}
