using MailDesk.Core.Accounts;
using MailDesk.Core.Calendar;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Accounts.Settings;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Accounts;

/// <summary>
/// 帳號設定的「通訊錄」與「行事曆」區段：開啟、探索失敗與輸入網址、還原後的暫停、主機的確認、OAuth 帳號的同意說明與授權
/// （含取消，以及等待瀏覽器時複製授權網址）、關閉的確認、同步狀態與立即同步，以及 Microsoft 行事曆不支援。
/// </summary>
public sealed class AccountSyncSectionTests : IDisposable
{
    private readonly AccountsPageHarness _harness = new();

    [Fact]
    public async Task Turning_contacts_sync_on_succeeds_and_the_status_and_sync_now_follow()
    {
        ContactSyncSectionViewModel section = await ContactsOfAsync(AccountsWorld.Work);
        Assert.Equal(("通訊錄", "同步這個帳號的通訊錄"), (section.Heading, section.SwitchLabel));
        Assert.Null(section.ConsentNotice);
        Assert.False(section.Enabled);

        section.Enabled = true;
        await section.CurrentWork;

        Assert.True(section.Enabled);
        Assert.Equal(["Enable 1"], _harness.ContactSync.Calls);
        Assert.Equal("已開啟通訊錄同步，正在進行第一次同步。", section.Message);

        _harness.ContactSync.Publish(new ContactSyncStatus(AccountsWorld.Work, ContactSyncState.Failed) { Failure = ContactSyncFailure.Forbidden, NeedsAttention = true });
        Assert.Equal("無法同步：伺服器拒絕存取", section.StatusText);
        section.SyncNowCommand.Execute(null);
        Assert.Equal("SyncNow 1", _harness.ContactSync.Calls[^1]);
    }

    [Fact]
    public async Task A_service_that_cannot_be_found_stays_off_and_offers_an_https_address()
    {
        _harness.ContactSync.Enable = (_, request) => request.Url is null
            ? new ContactSyncEnableResult(ContactSyncEnableOutcome.Failed) { Failure = ContactSyncFailure.ServiceNotFound }
            : new ContactSyncEnableResult(ContactSyncEnableOutcome.Enabled);
        ContactSyncSectionViewModel section = await ContactsOfAsync(AccountsWorld.Work);

        section.Enabled = true;
        await section.CurrentWork;

        Assert.False(section.Enabled);
        Assert.Equal("無法開啟，維持關閉：找不到通訊錄服務。", section.Message);
        Assert.True(section.ShowsUrlEntry);

        section.UrlText = "http://dav.example.com/";
        await section.UseUrlCommand.ExecuteAsync(null);
        Assert.Equal("請輸入以 https:// 開頭的完整網址。", section.Message);
        Assert.Single(_harness.ContactSync.Calls);

        section.UrlText = "https://dav.example.com/";
        await section.UseUrlCommand.ExecuteAsync(null);
        Assert.True(section.Enabled);
        Assert.Equal("Enable 1 https://dav.example.com/", _harness.ContactSync.Calls[^1]);
        Assert.False(section.ShowsUrlEntry);
    }

    [Fact]
    public async Task Turning_contacts_sync_on_while_a_restored_profile_is_paused_says_so_and_stays_off()
    {
        _harness.ContactSync.Enable = (_, _) => new ContactSyncEnableResult(ContactSyncEnableOutcome.PausedAfterRestore);
        ContactSyncSectionViewModel section = await ContactsOfAsync(AccountsWorld.Work);

        section.Enabled = true;
        await section.CurrentWork;

        Assert.False(section.Enabled);
        Assert.Equal("無法開啟，維持關閉：還原後暫停同步中，解除暫停之後再開啟。", section.Message);
        Assert.False(section.ShowsUrlEntry);
        Assert.False(section.NeedsAuthorization);
    }

    [Fact]
    public async Task A_host_in_another_domain_is_confirmed_before_credentials_are_sent_and_cancelling_stays_off()
    {
        _harness.ContactSync.Enable = (_, request) => request.ConfirmedHost is null
            ? new ContactSyncEnableResult(ContactSyncEnableOutcome.HostConfirmationRequired) { Host = "dav.example.net" }
            : new ContactSyncEnableResult(ContactSyncEnableOutcome.Enabled);
        ContactSyncSectionViewModel section = await ContactsOfAsync(AccountsWorld.Work);

        section.Enabled = true;
        await section.CurrentWork;
        Assert.False(section.Enabled);
        Assert.Equal("dav.example.net", section.PendingHost);
        Assert.Equal("通訊錄服務在「dav.example.net」：這台主機與電子郵件不屬於同一個網域。確認是你的服務之後才會送出帳密。", section.HostConfirmationText);

        section.CancelHostCommand.Execute(null);
        Assert.Null(section.PendingHost);
        Assert.False(section.Enabled);
        Assert.Equal("沒有確認主機，維持關閉。", section.Message);

        section.Enabled = true;
        await section.CurrentWork;
        await section.ConfirmHostCommand.ExecuteAsync(null);
        Assert.True(section.Enabled);
        Assert.Equal(["Enable 1", "Enable 1", "Enable 1  dav.example.net"], _harness.ContactSync.Calls);
    }

    [Fact]
    public async Task An_oauth_account_explains_the_consent_asks_in_the_browser_and_a_cancelled_consent_stays_off()
    {
        _harness.ContactSync.Enable = (_, _) => _harness.Authorization.Requests.Count == 0 || _harness.Authorization.Outcome != SyncAuthorizationOutcome.Granted
            ? new ContactSyncEnableResult(ContactSyncEnableOutcome.Failed) { Failure = ContactSyncFailure.ScopeNotGranted }
            : new ContactSyncEnableResult(ContactSyncEnableOutcome.Enabled);
        ContactSyncSectionViewModel section = await ContactsOfAsync(AccountsWorld.Personal);
        Assert.Equal("開啟時會在瀏覽器中要求存取通訊錄的權限。", section.ConsentNotice);

        section.Enabled = true;
        await section.CurrentWork;
        Assert.False(section.Enabled);
        Assert.True(section.NeedsAuthorization);
        Assert.StartsWith("需要授權：", section.AuthorizationText, StringComparison.Ordinal);

        _harness.Authorization.Outcome = SyncAuthorizationOutcome.Cancelled;
        await section.AuthorizeCommand.ExecuteAsync(null);
        Assert.False(section.Enabled);
        Assert.Equal("授權已取消，維持關閉。", section.Message);
        Assert.Equal([(AccountsWorld.Personal, SyncAuthorizationScope.Contacts)], _harness.Authorization.Requests);

        _harness.Authorization.Outcome = SyncAuthorizationOutcome.NotSupported;
        await section.AuthorizeCommand.ExecuteAsync(null);
        Assert.Equal("無法為這個帳號取得授權（這個版本或供應者還不支援），維持關閉。", section.Message);

        _harness.Authorization.Outcome = SyncAuthorizationOutcome.WrongAccount;
        await section.AuthorizeCommand.ExecuteAsync(null);
        Assert.Equal("登入的帳號與這個帳號不同，沒有取得授權，維持關閉。", section.Message);

        _harness.Authorization.Outcome = SyncAuthorizationOutcome.Granted;
        await section.AuthorizeCommand.ExecuteAsync(null);
        Assert.True(section.Enabled);
        Assert.False(section.NeedsAuthorization);
    }

    [Fact]
    public async Task While_the_browser_authorizes_the_link_can_be_copied_and_the_waiting_ends_with_the_request()
    {
        _harness.ContactSync.Enable = (_, _) => _harness.Authorization.Requests.Count == 0
            ? new ContactSyncEnableResult(ContactSyncEnableOutcome.Failed) { Failure = ContactSyncFailure.ScopeNotGranted }
            : new ContactSyncEnableResult(ContactSyncEnableOutcome.Enabled);
        ContactSyncSectionViewModel section = await ContactsOfAsync(AccountsWorld.Personal);
        section.Enabled = true;
        await section.CurrentWork;
        Assert.True(section.NeedsAuthorization);
        Assert.False(section.IsAuthorizing);
        Assert.Null(section.AuthorizationWaitingText);

        _harness.Authorization.Pending = new TaskCompletionSource<SyncAuthorizationOutcome>();
        Task authorizing = section.AuthorizeCommand.ExecuteAsync(null);
        Assert.True(section.IsAuthorizing);
        Assert.Equal("正在準備授權…", section.AuthorizationWaitingText);
        Assert.False(section.CopyAuthorizationAddressCommand.CanExecute(null));

        var address = new Uri("https://accounts.example.com/authorize?state=fictional");
        _harness.Authorization.Start(address, browserOpened: false);
        Assert.Equal("瀏覽器沒有開啟。請複製授權網址，在瀏覽器中開啟並完成授權。", section.AuthorizationWaitingText);
        section.CopyAuthorizationAddressCommand.Execute(null);
        Assert.Equal([address.AbsoluteUri], _harness.Platform.Copied);
        Assert.Equal("已複製授權網址。", section.Message);

        _harness.Authorization.Pending.SetResult(SyncAuthorizationOutcome.Granted);
        await authorizing;
        Assert.True(section.Enabled);
        Assert.False(section.IsAuthorizing);
        Assert.Null(section.AuthorizationWaitingText);
        Assert.False(section.CopyAuthorizationAddressCommand.CanExecute(null));

        // 要求結束之後才送達的通知不再顯示等待
        _harness.Authorization.Start(address, browserOpened: true);
        Assert.False(section.IsAuthorizing);
        Assert.Null(section.AuthorizationWaitingText);
    }

    [Fact]
    public async Task The_calendar_section_also_says_when_the_browser_opened_for_the_authorization()
    {
        _harness.CalendarSync.Result = new CalendarEnableResult(CalendarEnableOutcome.AuthorizationRequired);
        CalendarSyncSectionViewModel section = await CalendarOfAsync(AccountsWorld.Personal);
        section.Enabled = true;
        await section.CurrentWork;
        Assert.True(section.NeedsAuthorization);

        _harness.Authorization.Pending = new TaskCompletionSource<SyncAuthorizationOutcome>();
        Task authorizing = section.AuthorizeCommand.ExecuteAsync(null);
        _harness.Authorization.Start(new Uri("https://accounts.example.com/authorize"), browserOpened: true);

        Assert.Equal("請在瀏覽器中完成授權。", section.AuthorizationWaitingText);
        Assert.True(section.CopyAuthorizationAddressCommand.CanExecute(null));
        Assert.Equal([(AccountsWorld.Personal, SyncAuthorizationScope.Calendar)], _harness.Authorization.Requests);

        _harness.Authorization.Pending.SetResult(SyncAuthorizationOutcome.Cancelled);
        await authorizing;
        Assert.False(section.IsAuthorizing);
        Assert.Equal("授權已取消，維持關閉。", section.Message);
    }

    [Fact]
    public async Task Turning_contacts_sync_off_asks_with_what_will_be_removed_and_cancelling_keeps_it_on()
    {
        _harness.ContactSync.Settings = ContactSyncSettings.Off with { Enabled = true };
        _harness.ContactSync.Impact = new ContactSyncDisableImpact(42, 3);
        ContactSyncSectionViewModel section = await ContactsOfAsync(AccountsWorld.Work);
        Assert.True(section.Enabled);

        section.Enabled = false;
        ConfirmationDialog dialog = await WaitForDialogAsync();
        Assert.Equal(("要關閉通訊錄同步嗎？", "關閉同步"), (dialog.Title, dialog.PrimaryText));
        Assert.Equal("這個帳號同步下來的 42 位聯絡人會從這台電腦移除，伺服器上的不受影響；還沒送出的 3 項修改會捨棄。", dialog.Message);
        Answer(ConfirmationChoice.Cancel);
        await section.CurrentWork;
        Assert.True(section.Enabled);
        Assert.DoesNotContain("Disable 1", _harness.ContactSync.Calls);

        section.Enabled = false;
        await WaitForDialogAsync(2);
        Answer(ConfirmationChoice.Primary);
        await section.CurrentWork;
        Assert.False(section.Enabled);
        Assert.Contains("Disable 1", _harness.ContactSync.Calls);
        Assert.Equal("已關閉通訊錄同步。", section.Message);
    }

    [Fact]
    public async Task Calendar_sync_follows_the_same_flow_and_microsoft_calendars_are_not_supported()
    {
        _harness.CalendarSync.Result = new CalendarEnableResult(CalendarEnableOutcome.Unreachable);
        CalendarSyncSectionViewModel section = await CalendarOfAsync(AccountsWorld.Work);
        Assert.Equal(("行事曆", "同步這個帳號的行事曆"), (section.Heading, section.SwitchLabel));
        Assert.True(section.IsSupported);

        section.Enabled = true;
        await section.CurrentWork;
        Assert.False(section.Enabled);
        Assert.Equal("無法開啟，維持關閉：無法連線到伺服器。", section.Message);

        _harness.CalendarSync.Result = new CalendarEnableResult(CalendarEnableOutcome.Enabled, 2);
        section.Enabled = true;
        await section.CurrentWork;
        Assert.True(section.Enabled);
        _harness.CalendarSync.Statuses.Add(new CalendarSyncStatus(AccountsWorld.Work, CalendarSyncState.Idle) { LastCompletedAt = FixedTimeProvider.Thursday });
        _harness.CalendarSync.RaiseStatusChanged();
        Assert.Equal("上次同步 2026/12/24 下午3:30", section.StatusText);

        _harness.Connection.Settings[AccountsWorld.Personal] = new AccountConnectionSettings(
            _harness.Connection.Settings[AccountsWorld.Personal].Incoming,
            _harness.Connection.Settings[AccountsWorld.Personal].Outgoing,
            new OAuthClientRegistration(OAuthProvider.Microsoft, "fictional-client.example.com", null, null));
        CalendarSyncSectionViewModel microsoft = await CalendarOfAsync(AccountsWorld.Personal);
        Assert.False(microsoft.IsSupported);
        Assert.Equal("目前不支援 Microsoft 行事曆。", microsoft.NotSupportedText);
    }

    [Fact]
    public async Task The_local_archive_has_no_sync_sections()
    {
        using AccountsSettingsPage page = await _harness.OpenAsync();
        page.Selected = page.Accounts.Single(row => row.Id == AccountsWorld.Archive);
        Assert.Null(page.Detail!.ContactSync);
        Assert.Null(page.Detail.CalendarSync);
    }

    public void Dispose() => _harness.Dispose();

    private async Task<ContactSyncSectionViewModel> ContactsOfAsync(AccountId account)
    {
        AccountsSettingsPage page = await _harness.OpenAsync();
        page.Selected = page.Accounts.Single(row => row.Id == account);
        ContactSyncSectionViewModel section = page.Detail!.ContactSync!;
        await section.CurrentWork;
        return section;
    }

    private async Task<CalendarSyncSectionViewModel> CalendarOfAsync(AccountId account)
    {
        AccountsSettingsPage page = await _harness.OpenAsync();
        page.Selected = page.Accounts.Single(row => row.Id == account);
        CalendarSyncSectionViewModel section = page.Detail!.CalendarSync!;
        await section.CurrentWork;
        return section;
    }

    private async Task<ConfirmationDialog> WaitForDialogAsync(int count = 1)
    {
        for (int attempt = 0; attempt < 100 && _harness.Dialogs.Shown.Count < count; attempt++)
        {
            await Task.Yield();
        }

        return _harness.Dialogs.Shown[count - 1].Dialog;
    }

    private void Answer(ConfirmationChoice choice) => _harness.Dialogs.Shown[^1].Result.SetResult(new ConfirmationResult(choice, false));
}

/// <summary>行事曆同步的替身：開啟的結果與狀態由測試指定，動作記在 <see cref="Calls"/>。</summary>
internal sealed class FakeCalendarSync : ICalendarSync
{
    public List<string> Calls { get; } = [];

    public List<CalendarSyncStatus> Statuses { get; } = [];

    public HashSet<AccountId> Enabled { get; } = [];

    public CalendarEnableResult Result { get; set; } = new(CalendarEnableOutcome.Enabled, 1);

    public CalendarDisableImpact Impact { get; set; } = new(0, 0, 0);

    public event EventHandler? StatusChanged;

    public void RaiseStatusChanged() => StatusChanged?.Invoke(this, EventArgs.Empty);

    public Task<bool> IsEnabledAsync(AccountId account, CancellationToken cancellationToken = default) => Task.FromResult(Enabled.Contains(account));

    public Task<CalendarEnableResult> EnableAsync(AccountId account, Uri? userUrl, string? confirmedHost, CancellationToken cancellationToken = default)
    {
        Calls.Add($"Enable {account.Value} {userUrl} {confirmedHost}".TrimEnd());
        if (Result.Outcome == CalendarEnableOutcome.Enabled)
        {
            Enabled.Add(account);
        }

        return Task.FromResult(Result);
    }

    public Task<CalendarDisableImpact> GetDisableImpactAsync(AccountId account, CancellationToken cancellationToken = default) => Task.FromResult(Impact);

    public Task DisableAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        Calls.Add($"Disable {account.Value}");
        Enabled.Remove(account);
        return Task.CompletedTask;
    }

    public void SyncNow(AccountId? account = null) => Calls.Add($"SyncNow {account?.Value}");

    public void ViewOpened() => Calls.Add("ViewOpened");

    public void CalendarMailArrived(AccountId account) => Calls.Add($"MailArrived {account.Value}");

    public void ConnectivityRestored() => Calls.Add("ConnectivityRestored");

    public IReadOnlyList<CalendarSyncStatus> GetStatuses() => [.. Statuses];
}

/// <summary>
/// 授權的替身：結果由測試指定，要求記在 <see cref="Requests"/>。設定 <see cref="Pending"/> 時要求等它完成才傳回，
/// 期間可以以 <see cref="Start"/> 回報授權網址產生了。
/// </summary>
internal sealed class FakeSyncAuthorization : ISyncAuthorization
{
    private Action<OAuthAuthorizationStarted>? _started;

    public SyncAuthorizationOutcome Outcome { get; set; } = SyncAuthorizationOutcome.Granted;

    public List<(AccountId Account, SyncAuthorizationScope Scope)> Requests { get; } = [];

    public TaskCompletionSource<SyncAuthorizationOutcome>? Pending { get; set; }

    /// <summary>回報授權網址產生了、瀏覽器是否開啟；最近一次要求的回呼，要求結束之後仍可以呼叫。</summary>
    public void Start(Uri address, bool browserOpened) => _started?.Invoke(new OAuthAuthorizationStarted(address, browserOpened));

    public Task<SyncAuthorizationOutcome> RequestAsync(
        AccountId account,
        SyncAuthorizationScope scope,
        Action<OAuthAuthorizationStarted>? authorizationStarted,
        CancellationToken cancellationToken)
    {
        Requests.Add((account, scope));
        _started = authorizationStarted;
        return Pending?.Task ?? Task.FromResult(Outcome);
    }
}
