using MailDesk.Core.Accounts;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Presentation.Accounts;
using MailDesk.Presentation.Accounts.Settings;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Maintenance;
using MailDesk.Presentation.Notifications;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Tests.Ai.Triage;
using MailDesk.Presentation.Tests.Contacts;
using MailDesk.Presentation.Tests.Conversion;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Maintenance;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Tests.Tray;

namespace MailDesk.Presentation.Tests.Accounts;

/// <summary>
/// 記憶體中的帳號：設定資料（<see cref="IAccountProfiles"/>）、帳號目錄與帳號用例共用同一份清單，
/// 用例的寫入改變清單並像資料庫一樣通知帳號目錄；每個寫入都記錄下來，下一次寫入可以失敗。
/// </summary>
internal sealed class AccountsWorld : IAccountUseCases, IAccountProfiles
{
    public static readonly AccountId Work = new(1);
    public static readonly AccountId Personal = new(2);
    public static readonly AccountId Archive = new(3);
    public static readonly FolderId Inbox = new(11);
    public static readonly FolderId Sent = new(12);
    public static readonly FolderId Projects = new(13);
    public static readonly FolderId Imported = new(31);

    public List<AccountProfile> Profiles { get; } =
    [
        new(Work, "青嶼科技", "me@example.com", 1, IsLocalArchive: false, Enabled: true, SendingPaused: false),
        new(Personal, string.Empty, "me@example.org", 3, IsLocalArchive: false, Enabled: true, SendingPaused: false),
        new(Archive, "本機封存", string.Empty, 5, IsLocalArchive: true, Enabled: true, SendingPaused: false),
    ];

    public FakeDirectory Directory { get; } = new();

    public List<string> Calls { get; } = [];

    /// <summary>下一次寫入要丟出的例外；丟出之後清除。</summary>
    public Exception? NextFailure { get; set; }

    /// <summary>重新登入的回應；沒有指定時是成功。</summary>
    public Func<Action<OAuthAuthorizationStarted>?, CancellationToken, Task<ReauthorizationResult>>? Reauthorize { get; set; }

    public CertificateTrustResult TrustResult { get; set; } = new(CertificateTrustOutcome.Trusted);

    /// <summary>依目前的清單建立帳號目錄並通知（像資料庫提交之後）。</summary>
    public void Publish()
    {
        Directory.Change(new MailboxDirectory(
            [
                .. Profiles.Select(profile => new AccountFolders(
                    new Account(profile.Id, profile.DisplayName, profile.Address, profile.IdentityColor) { IsLocalArchive = profile.IsLocalArchive },
                    FoldersOf(profile.Id))),
            ],
            new Dictionary<MailboxViewKind, FolderCounts>()));
    }

    public Task<IReadOnlyList<AccountProfile>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AccountProfile>>([.. Profiles]);

    public Task<bool> RenameAsync(AccountId account, string displayName, CancellationToken cancellationToken = default) =>
        Write($"rename:{account.Value}:{displayName}", () => Change(account, profile => profile with { DisplayName = displayName.Trim() }));

    public Task<bool> SetIdentityColorAsync(AccountId account, int identityColor, CancellationToken cancellationToken = default) =>
        Write($"color:{account.Value}:{identityColor}", () => Change(account, profile => profile with { IdentityColor = identityColor }));

    public Task ReorderAsync(IReadOnlyList<AccountId> order, CancellationToken cancellationToken = default) =>
        Write($"order:{string.Join(',', order.Select(id => id.Value))}", () =>
        {
            List<AccountProfile> reordered = [.. order.Select(id => Profiles.Single(profile => profile.Id == id))];
            Profiles.Clear();
            Profiles.AddRange(reordered);
            return true;
        });

    public Task<bool> SetEnabledAsync(AccountId account, bool enabled, CancellationToken cancellationToken = default) =>
        Write($"enabled:{account.Value}:{enabled}", () => Change(account, profile => profile with { Enabled = enabled }));

    public Task<ReauthorizationResult> ReauthorizeWithPasswordAsync(AccountId account, string password, CancellationToken cancellationToken = default)
    {
        Calls.Add($"password:{account.Value}:{password}");
        return Reauthorize?.Invoke(null, cancellationToken) ?? Task.FromResult(new ReauthorizationResult(ReauthorizationOutcome.Reauthorized));
    }

    public Task<ReauthorizationResult> ReauthorizeWithOAuthAsync(AccountId account, Action<OAuthAuthorizationStarted>? authorizationStarted = null, CancellationToken cancellationToken = default)
    {
        Calls.Add($"oauth:{account.Value}");
        return Reauthorize?.Invoke(authorizationStarted, cancellationToken) ?? Task.FromResult(new ReauthorizationResult(ReauthorizationOutcome.Reauthorized));
    }

    public Task<CertificateTrustResult> TrustCertificateAsync(AccountId account, MailService service, string sha256, CancellationToken cancellationToken = default)
    {
        Calls.Add($"trust:{account.Value}:{service}:{sha256}");
        return Task.FromResult(TrustResult);
    }

    public Task<AccountSetupResult> AddPasswordAccountAsync(PasswordAccountRequest request, string password, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<AccountSetupResult> AddOAuthAccountAsync(OAuthAccountRequest request, Action<OAuthAuthorizationStarted>? authorizationStarted = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<AccountRemovalResult> RemoveAccountAsync(AccountId account) => throw new NotSupportedException();

    private static IReadOnlyList<MailFolder> FoldersOf(AccountId account)
    {
        if (account == Archive)
        {
            return [new MailFolder(Imported, "匯入", FolderRole.General, false, default, [])];
        }

        if (account != Work)
        {
            return [];
        }

        return
        [
            new MailFolder(Inbox, "收件匣", FolderRole.Inbox, false, default, []),
            new MailFolder(Sent, "Sent Items", FolderRole.Sent, false, default, []),
            new MailFolder(Projects, "Projects", FolderRole.General, false, default, []),
        ];
    }

    private bool Change(AccountId account, Func<AccountProfile, AccountProfile> change)
    {
        int index = Profiles.FindIndex(profile => profile.Id == account);
        if (index < 0)
        {
            return false;
        }

        Profiles[index] = change(Profiles[index]);
        return true;
    }

    private Task<bool> Write(string call, Func<bool> write)
    {
        Calls.Add(call);
        if (NextFailure is { } failure)
        {
            NextFailure = null;
            return Task.FromException<bool>(failure);
        }

        bool written = write();
        Publish();
        return Task.FromResult(written);
    }
}

/// <summary>帳號的連線設定：工作帳號以密碼登入，個人帳號以 OAuth；其他帳號沒有設定。</summary>
internal sealed class FakeConnectionSettings : IAccountSettingsStore
{
    private static readonly SecretId Secret = SecretId.New();

    public Dictionary<AccountId, AccountConnectionSettings> Settings { get; } = new()
    {
        [AccountsWorld.Work] = Password("me@example.com"),
        [AccountsWorld.Personal] = new AccountConnectionSettings(
            new ServerSettings("imap.example.net", 993, ConnectionSecurity.SslOnConnect, "me@example.org", AuthenticationMethod.OAuth2, Secret),
            new ServerSettings("smtp.example.net", 465, ConnectionSecurity.SslOnConnect, "me@example.org", AuthenticationMethod.OAuth2, Secret),
            new OAuthClientRegistration(OAuthProvider.Google, "fictional-client.example.com", SecretId.New(), null)),
    };

    public static AccountConnectionSettings Password(string address) => new(
        new ServerSettings("mail.example.com", 993, ConnectionSecurity.SslOnConnect, address, AuthenticationMethod.Password, Secret),
        new ServerSettings("mail.example.com", 587, ConnectionSecurity.StartTls, address, AuthenticationMethod.Password, Secret));

    public Task<AccountSettingsReadResult> ReadAsync(AccountId account, CancellationToken cancellationToken = default) =>
        Task.FromResult(Settings.TryGetValue(account, out AccountConnectionSettings? settings)
            ? AccountSettingsReadResult.Loaded(settings)
            : AccountSettingsReadResult.Unavailable(AccountSettingsStatus.NotConfigured));

    public Task<bool> WriteAsync(AccountId account, AccountConnectionSettings settings, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlySet<SecretId>> ListSecretsAsync(AccountId account, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

/// <summary>記下帳號頁要求的導覽。</summary>
internal sealed class RecordingAccountNavigation : IAccountSettingsNavigation
{
    public List<string> Calls { get; } = [];

    public void AddAccount() => Calls.Add("add");

    public Task ReconfigureAsync(AccountId account)
    {
        Calls.Add($"reconfigure:{account.Value}");
        return Task.CompletedTask;
    }

    public void OpenIdentities(AccountId account) => Calls.Add($"identities:{account.Value}");

    public void AssignFolderRole(AccountId account, FolderId folder) => Calls.Add($"role:{account.Value}:{folder.Value}");

    public void OpenSmartTriageSettings() => Calls.Add("smartTriage");
}

/// <summary>寄件暫停的寫入：記錄每次寫入，下一次可以失敗。其他寄送命令不在帳號頁使用。</summary>
internal sealed class PauseCommands : ISubmissionCommands
{
    public List<(AccountId Account, bool Paused)> Writes { get; } = [];

    public Exception? NextFailure { get; set; }

    public ValueTask<bool> SetSendingPausedAsync(AccountId account, bool paused, CancellationToken cancellationToken)
    {
        if (NextFailure is { } failure)
        {
            NextFailure = null;
            return ValueTask.FromException<bool>(failure);
        }

        Writes.Add((account, paused));
        return ValueTask.FromResult(true);
    }

    public ValueTask<SubmissionCommandResult> SendNowAsync(SubmissionId submission, CancellationToken cancellationToken) => throw new NotSupportedException();

    public ValueTask<SubmissionCommandResult> ReturnToDraftAsync(SubmissionId submission, CancellationToken cancellationToken) => throw new NotSupportedException();

    public ValueTask<SubmissionCommandResult> RescheduleAsync(SubmissionId submission, DateTimeOffset sendAt, CancellationToken cancellationToken) => throw new NotSupportedException();

    public ValueTask<SubmissionCommandResult> RetryAsync(SubmissionId submission, CancellationToken cancellationToken) => throw new NotSupportedException();

    public ValueTask<SubmissionCommandResult> DiscardAsync(SubmissionId submission, CancellationToken cancellationToken) => throw new NotSupportedException();

    public ValueTask<SubmissionCommandResult> ConfirmSentAsync(SubmissionId submission, CancellationToken cancellationToken) => throw new NotSupportedException();

    public ValueTask<SubmissionCommandResult> ResendAsync(SubmissionId submission, CancellationToken cancellationToken) => throw new NotSupportedException();
}

/// <summary>本機封存的改名：記錄每次改名，空白的名稱像真正的服務一樣被拒絕。其他功能不在帳號頁使用。</summary>
internal sealed class RenamingArchive : ILocalArchive
{
    public List<(AccountId Archive, string Name)> Renamed { get; } = [];

    public Task RenameAsync(AccountId archive, string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Renamed.Add((archive, name));
        return Task.CompletedTask;
    }

    public Task<ArchiveImportResult> ImportAsync(IReadOnlyList<ArchiveImportItem> items, FolderId? destination, LocalArchiveNames names, IProgress<int>? progress = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<FolderId> CreateFolderAsync(string name, LocalArchiveNames names, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task RenameFolderAsync(FolderId folder, string name, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task DeleteFolderAsync(FolderId folder, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

/// <summary>複製文字的原生能力。</summary>
internal sealed class CopyingPlatform : IAccountWizardPlatform
{
    public List<string> Copied { get; } = [];

    public Task<string?> PickClientFileAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

    public bool CopyText(string text)
    {
        Copied.Add(text);
        return true;
    }

    public bool OpenWebPage(Uri address) => throw new NotSupportedException();
}

/// <summary>以假的服務建立的帳號頁，以及驅動它的捷徑。通知立即在呼叫的執行緒上送達。</summary>
internal sealed class AccountsPageHarness : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();

    public AccountsPageHarness(InMemorySettingsStore? settings = null)
    {
        World.Publish();
        Notifications = new NotificationSettingsService(settings ?? new InMemorySettingsStore());
        Status = Mail.Sync(Sync);
        Link = new AccountSettingsLink(() => SettingsCenter, () => LinkUnavailable++);
        Confirmations = new ConfirmationService(Dialogs);
        Services = new AccountsSettingsServices
        {
            Accounts = World,
            Profiles = World,
            Directory = World.Directory,
            ConnectionSettings = Connection,
            Status = Status,
            Navigation = Navigation,
            Link = Link,
            Removal = new AccountRemovalFlow(Removal),
            Ui = new InlineSynchronizationContext(),
            Time = new FixedTimeProvider(FixedTimeProvider.Thursday),
            Conversion = Conversion,
            SmartTriage = Triage,
            Notifications = Notifications,
            Sending = Sending,
            LocalArchive = Archive,
            Platform = Platform,
            ContactSync = ContactSync,
            CalendarSync = CalendarSync,
            SyncAuthorization = Authorization,
            ReportFailure = Failures.Add,
        };
        Context = new SettingsCenterPageContext(() => Confirmations, (page, item) => ShownPages.Add((page, item)), CancellationToken.None);
    }

    public AccountsWorld World { get; } = new();

    public FakeConnectionSettings Connection { get; } = new();

    public FakeMailSyncService Sync { get; } = new();

    public SyncStatusViewModel Status { get; }

    public RecordingAccountNavigation Navigation { get; } = new();

    public RecordingSettingsCenter? SettingsCenter { get; set; } = new();

    public AccountSettingsLink Link { get; }

    public int LinkUnavailable { get; private set; }

    public FakeAccountRemoval Removal { get; } = new();

    public RecordingConfirmationPresenter Dialogs { get; } = new();

    public ConfirmationService Confirmations { get; }

    public FakeDisplaySettings Conversion { get; } = new();

    public FakeTriageSettings Triage { get; } = new();

    public NotificationSettingsService Notifications { get; }

    public PauseCommands Sending { get; } = new();

    public RenamingArchive Archive { get; } = new();

    public CopyingPlatform Platform { get; } = new();

    public List<Exception> Failures { get; } = [];

    public FakeContactSync ContactSync { get; } = new();

    public FakeCalendarSync CalendarSync { get; } = new();

    public FakeSyncAuthorization Authorization { get; } = new();

    public List<(string Page, string? Item)> ShownPages { get; } = [];

    public AccountsSettingsServices Services { get; }

    public SettingsCenterPageContext Context { get; }

    /// <summary>建立並載入頁面。</summary>
    public async Task<AccountsSettingsPage> OpenAsync()
    {
        var page = new AccountsSettingsPage(Services, Context);
        await page.LoadAsync();
        return page;
    }

    public void Dispose() => _culture.Dispose();
}
