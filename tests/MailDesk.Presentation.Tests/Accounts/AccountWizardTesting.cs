using System.Collections;
using System.Globalization;
using System.Resources;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Accounts;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Accounts;

/// <summary>
/// 假的帳號用例：記下每次新增的請求、密碼與取消權杖，回應由測試以佇列指定；沒有指定時回傳 <see cref="AccountSetupOutcome.Added"/>。
/// </summary>
internal sealed class FakeAccountUseCases : IAccountUseCases
{
    private readonly Queue<Func<CancellationToken, Task<AccountSetupResult>>> _passwordResponses = new();
    private readonly Queue<Func<Action<OAuthAuthorizationStarted>?, CancellationToken, Task<AccountSetupResult>>> _oauthResponses = new();

    public static readonly AccountId NewAccount = new(42);

    public List<(PasswordAccountRequest Request, string Password, CancellationToken Token)> PasswordAdds { get; } = [];

    public List<(OAuthAccountRequest Request, CancellationToken Token)> OAuthAdds { get; } = [];

    public static AccountSetupResult Added(AccountSetupOutcome outcome = AccountSetupOutcome.Added, string? oauthAddress = null) => new(outcome)
    {
        Account = NewAccount,
        OAuthSignIn = oauthAddress is null ? null : OAuthSignInResult.Success(SecretId.New(), oauthAddress),
    };

    public static AccountSetupResult CheckFailed(MailError? incoming, MailError? outgoing) => new(AccountSetupOutcome.SignInCheckFailed)
    {
        Check = new SignInCheckResult(new ServerSignInCheck(MailService.Incoming, incoming), new ServerSignInCheck(MailService.Outgoing, outgoing)),
    };

    public void RespondToPassword(AccountSetupResult result) => _passwordResponses.Enqueue(_ => Task.FromResult(result));

    public void RespondToPassword(Func<CancellationToken, Task<AccountSetupResult>> respond) => _passwordResponses.Enqueue(respond);

    public void RespondToOAuth(AccountSetupResult result) => _oauthResponses.Enqueue((_, _) => Task.FromResult(result));

    public void RespondToOAuth(Func<Action<OAuthAuthorizationStarted>?, CancellationToken, Task<AccountSetupResult>> respond) => _oauthResponses.Enqueue(respond);

    public Task<AccountSetupResult> AddPasswordAccountAsync(PasswordAccountRequest request, string password, CancellationToken cancellationToken = default)
    {
        PasswordAdds.Add((request, password, cancellationToken));
        return _passwordResponses.TryDequeue(out var respond) ? respond(cancellationToken) : Task.FromResult(Added());
    }

    public Task<AccountSetupResult> AddOAuthAccountAsync(OAuthAccountRequest request, Action<OAuthAuthorizationStarted>? authorizationStarted = null, CancellationToken cancellationToken = default)
    {
        OAuthAdds.Add((request, cancellationToken));
        return _oauthResponses.TryDequeue(out var respond) ? respond(authorizationStarted, cancellationToken) : Task.FromResult(Added(oauthAddress: "someone@gmail.com"));
    }

    public Task<bool> SetEnabledAsync(AccountId account, bool enabled, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<AccountRemovalResult> RemoveAccountAsync(AccountId account) => throw new NotSupportedException();

    public Task<ReauthorizationResult> ReauthorizeWithPasswordAsync(AccountId account, string password, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<ReauthorizationResult> ReauthorizeWithOAuthAsync(AccountId account, Action<OAuthAuthorizationStarted>? authorizationStarted = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<CertificateTrustResult> TrustCertificateAsync(AccountId account, MailService service, string sha256, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<bool> RenameAsync(AccountId account, string displayName, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<bool> SetIdentityColorAsync(AccountId account, int identityColor, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task ReorderAsync(IReadOnlyList<AccountId> order, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

/// <summary>假的 OAuth 用戶端登錄：登錄的用戶端與匯入的結果由測試指定，記下每次匯入的內容。</summary>
internal sealed class FakeOAuthClientRegistry : IOAuthClientRegistry
{
    public Dictionary<OAuthProvider, OAuthClientRegistration> Registered { get; } = [];

    public OAuthClientImportResult? NextImport { get; set; }

    public List<string> GoogleImports { get; } = [];

    public List<(string ClientId, string? Tenant)> MicrosoftImports { get; } = [];

    public static OAuthClientRegistration Google { get; } = new(OAuthProvider.Google, "fictional-client.example.com", SecretId.New(), null);

    public static OAuthClientRegistration Microsoft { get; } = new(OAuthProvider.Microsoft, "00000000-0000-4000-8000-0000000000aa", null, null);

    public Task<OAuthClientRegistration?> GetAsync(OAuthProvider provider, CancellationToken cancellationToken = default) =>
        Task.FromResult(Registered.GetValueOrDefault(provider));

    public Task<OAuthClientImportResult> ImportGoogleAsync(string clientFileContent, CancellationToken cancellationToken = default)
    {
        GoogleImports.Add(clientFileContent);
        return Task.FromResult(NextImport ?? OAuthClientImportResult.Imported(Google));
    }

    public Task<OAuthClientImportResult> ImportMicrosoftAsync(string clientId, string? tenant, CancellationToken cancellationToken = default)
    {
        MicrosoftImports.Add((clientId, tenant));
        return Task.FromResult(NextImport ?? OAuthClientImportResult.Imported(Microsoft));
    }

    public Task<OAuthClientRegistration?> CopyForAccountAsync(OAuthProvider provider, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlySet<SecretId>> ListSecretsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

/// <summary>假的原生能力：檔案選擇的結果由測試指定，記下複製的文字與開啟的網頁。</summary>
internal sealed class FakeWizardPlatform : IAccountWizardPlatform
{
    public Func<string?> PickedFile { get; set; } = () => null;

    public List<string> Copied { get; } = [];

    public List<Uri> Opened { get; } = [];

    public Task<string?> PickClientFileAsync(CancellationToken cancellationToken) => Task.FromResult(PickedFile());

    public bool CopyText(string text)
    {
        Copied.Add(text);
        return true;
    }

    public bool OpenWebPage(Uri address)
    {
        Opened.Add(address);
        return true;
    }
}

internal sealed class FakePasswordInput : IPasswordInput
{
    public string Password { get; set; } = string.Empty;

    public int Reads { get; private set; }

    public string ReadPassword()
    {
        Reads++;
        return Password;
    }
}

/// <summary>以假的依賴建立的精靈，以及操作它的捷徑。</summary>
internal sealed class WizardHarness
{
    public const string Password = "correct horse battery staple";

    public WizardHarness()
    {
        Wizard = new AccountWizardViewModel(Accounts, Clients, Platform, new FixedTimeProvider(FixedTimeProvider.Thursday), Presenter);
        Wizard.AccountAdded += (_, e) => Added.Add(e);
        Wizard.Open();
        Wizard.PasswordInput = PasswordInput;
    }

    public FakeAccountUseCases Accounts { get; } = new();

    public FakeOAuthClientRegistry Clients { get; } = new();

    public FakeWizardPlatform Platform { get; } = new();

    public FakePasswordInput PasswordInput { get; } = new();

    public RecordingPresenter Presenter { get; } = new();

    public AccountWizardViewModel Wizard { get; }

    public List<AccountAddedEventArgs> Added { get; } = [];

    /// <summary>輸入位址並按下「繼續」。</summary>
    public async Task EnterAddressAsync(string address)
    {
        Wizard.EmailAddress = address;
        await Wizard.NextCommand.ExecuteAsync(null);
    }

    /// <summary>輸入密碼（像檢視一樣通知精靈密碼欄位有內容）。</summary>
    public void TypePassword(string password = Password)
    {
        PasswordInput.Password = password;
        Wizard.HasPassword = password.Length > 0;
    }

    /// <summary>以手動設定的位址走到檢查結果之前：輸入位址與密碼，按下「檢查並新增帳號」。</summary>
    public async Task SubmitManualAsync(string address = "someone@example.com")
    {
        await EnterAddressAsync(address);
        TypePassword();
        await Wizard.SubmitCommand.ExecuteAsync(null);
    }
}

internal static class WizardResources
{
    public const string BaseName = "MailDesk.Presentation.Accounts.AccountWizardStrings";

    private static readonly ResourceManager Resources = new(BaseName, typeof(AccountWizardViewModel).Assembly);

    /// <summary>資源檔中的文字，不往上層文化尋找；預設是中性（台灣繁體中文）的資源。</summary>
    public static string Text(string key, CultureInfo? culture = null) =>
        Resources.GetResourceSet(culture ?? CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false)!.GetString(key)
        ?? throw new KeyNotFoundException($"No resource '{key}'.");

    public static string Format(string key, params object[] arguments) => string.Format(CultureInfo.CurrentCulture, Text(key), arguments);

    public static SortedSet<string> Keys(CultureInfo culture) =>
        [.. Resources.GetResourceSet(culture, createIfNotExists: true, tryParents: false)!.Cast<DictionaryEntry>().Select(entry => (string)entry.Key)];
}
