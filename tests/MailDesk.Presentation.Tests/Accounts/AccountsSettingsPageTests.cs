using MailDesk.Core.Accounts;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Accounts.Settings;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Notifications;
using MailDesk.Presentation.Restore;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Tests.Attention;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Maintenance;
using MailDesk.Presentation.Tests.Shell;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Tests.Accounts;

/// <summary>
/// 設定中心的帳號頁：清單與排列順序（資料夾窗格跟著改變）、每個欄位經由擁有者服務寫入並即時反映、失敗時就地說明並回到原本的值、
/// 本機封存只有名稱與資料夾、重新登入與憑證、移除，以及深連結。
/// </summary>
public sealed class AccountsSettingsPageTests : IDisposable
{
    private readonly AccountsPageHarness _harness = new();

    private AccountsWorld World => _harness.World;

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void The_page_is_registered_as_accounts_first_in_accounts_and_identities()
    {
        Assert.Equal("accounts", AccountsSettingsPage.Descriptor.Id);
        Assert.Equal(SettingsCategory.AccountsAndIdentities, AccountsSettingsPage.Descriptor.Category);
        Assert.Equal(100, AccountsSettingsPage.Descriptor.Order);
        Assert.Equal("account-12", AccountsSettingsPage.ItemFor(new AccountId(12)));
        Assert.Contains(AccountsSettingsPage.Descriptor.SearchEntries(), entry => entry.ItemId == AccountsSettingsPage.RemoveItem && entry.Title == "移除帳號");
    }

    [Fact]
    public async Task Every_account_including_the_local_archive_is_listed_in_order_and_the_first_is_selected()
    {
        using AccountsSettingsPage page = await _harness.OpenAsync();

        Assert.Equal([AccountsWorld.Work, AccountsWorld.Personal, AccountsWorld.Archive], page.Accounts.Select(row => row.Id));
        Assert.Equal("me@example.org", page.Accounts[1].Name);
        Assert.Equal("本機封存", page.Accounts[2].StatusText);
        Assert.Equal("青嶼科技，me@example.com，等待連線", page.Accounts[0].AutomationName);
        Assert.Equal("account-1", page.Accounts[0].ItemId);
        Assert.Equal(AccountsWorld.Work, page.Detail?.Id);
        Assert.False(page.Accounts[0].MoveUpCommand.CanExecute(null));
        Assert.False(page.Accounts[2].MoveDownCommand.CanExecute(null));
    }

    [Fact]
    public async Task Moving_an_account_saves_the_order_and_the_folder_pane_follows()
    {
        using var tree = new FolderTreeViewModel(World.Directory, new WorkspaceContext(new MailboxView(MailboxViewKind.UnifiedInbox)), Mail.NoSync(), new InMemorySettingsStore(), new InlineSynchronizationContext());
        await tree.ActivateAsync(TestContext.Current.CancellationToken);
        using AccountsSettingsPage page = await _harness.OpenAsync();

        await page.Accounts[2].MoveUpCommand.ExecuteAsync(null);

        Assert.Equal("order:1,3,2", World.Calls.Single());
        Assert.Equal([AccountsWorld.Work, AccountsWorld.Archive, AccountsWorld.Personal], page.Accounts.Select(row => row.Id));
        await tree.CurrentLoad;
        Assert.Equal([AccountsWorld.Work, AccountsWorld.Archive, AccountsWorld.Personal], tree.Accounts.Select(node => node.Id));
    }

    [Fact]
    public async Task A_failed_reorder_explains_it_and_returns_to_the_stored_order()
    {
        using AccountsSettingsPage page = await _harness.OpenAsync();
        World.NextFailure = new IOException("disk");

        await page.Accounts[0].MoveDownCommand.ExecuteAsync(null);

        Assert.Equal([AccountsWorld.Work, AccountsWorld.Personal, AccountsWorld.Archive], page.Accounts.Select(row => row.Id));
        Assert.Equal("無法保存帳號的順序，已回到原本的順序。", page.Message);
        Assert.Single(_harness.Failures);
    }

    [Fact]
    public async Task Renaming_saves_through_the_use_case_and_a_failure_restores_the_name()
    {
        using AccountsSettingsPage page = await _harness.OpenAsync();
        AccountDetailViewModel detail = page.Detail!;

        detail.NameText = "  工作  ";
        await detail.SaveNameCommand.ExecuteAsync(null);

        Assert.Equal("rename:1:工作", World.Calls.Single());
        Assert.Equal("工作", page.Accounts[0].Name);
        Assert.Equal("工作", detail.Title);
        Assert.Equal("已重新命名。", detail.Message);

        World.NextFailure = new IOException("disk");
        detail.NameText = "其他";
        await detail.SaveNameCommand.ExecuteAsync(null);

        Assert.Equal("工作", detail.NameText);
        Assert.Equal("工作", detail.Title);
        Assert.Equal("無法保存這個變更，設定維持原本的值。", detail.Message);
    }

    [Fact]
    public async Task The_identity_color_saves_through_the_use_case_and_a_failure_restores_it()
    {
        using AccountsSettingsPage page = await _harness.OpenAsync();
        AccountDetailViewModel detail = page.Detail!;

        detail.SelectedColor = detail.ColorChoices[6];
        await detail.CurrentWork;

        Assert.Equal("color:1:7", World.Calls.Single());
        Assert.Equal(7, page.Accounts[0].IdentityColor);

        World.NextFailure = new IOException("disk");
        detail.SelectedColor = detail.ColorChoices[1];
        await detail.CurrentWork;

        Assert.Equal(7, detail.SelectedColor.Index);
        Assert.Equal("無法保存這個變更，設定維持原本的值。", detail.Message);
    }

    [Fact]
    public async Task The_notification_switch_writes_the_account_setting_and_follows_changes_made_elsewhere()
    {
        using AccountsSettingsPage page = await _harness.OpenAsync();
        AccountDetailViewModel detail = page.Detail!;
        var changed = new List<string?>();
        detail.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.True(detail.HasNotifications);
        Assert.True(detail.NotificationsEnabled);

        detail.NotificationsEnabled = false;

        Assert.False(_harness.Notifications.Current.IsEnabledFor(AccountsWorld.Work));
        Assert.True(_harness.Notifications.Current.IsEnabledFor(AccountsWorld.Personal));

        changed.Clear();
        _harness.Notifications.SetAccountEnabled(AccountsWorld.Work, true);

        Assert.True(detail.NotificationsEnabled);
        Assert.Contains(nameof(AccountDetailViewModel.NotificationsEnabled), changed);
    }

    [Fact]
    public async Task A_notification_switch_that_cannot_be_saved_is_explained_and_stays_as_it_was()
    {
        using var harness = new AccountsPageHarness();
        AccountsSettingsServices services = harness.Services;
        var failing = new NotificationSettingsService(new FailingSettingsStore());
        using var page = new AccountsSettingsPage(
            new AccountsSettingsServices
            {
                Accounts = services.Accounts,
                Profiles = services.Profiles,
                Directory = services.Directory,
                ConnectionSettings = services.ConnectionSettings,
                Status = services.Status,
                Navigation = services.Navigation,
                Link = services.Link,
                Removal = services.Removal,
                Ui = services.Ui,
                Time = services.Time,
                Notifications = failing,
                ReportFailure = harness.Failures.Add,
            },
            harness.Context);
        await page.LoadAsync();

        page.Detail!.NotificationsEnabled = false;

        Assert.True(page.Detail.NotificationsEnabled);
        Assert.Equal("無法保存這個變更，設定維持原本的值。", page.Detail.Message);
        Assert.Single(harness.Failures);
    }

    [Fact]
    public async Task The_chinese_display_override_goes_through_the_display_service_and_reflects_the_folder_pane_menu()
    {
        using AccountsSettingsPage page = await _harness.OpenAsync();
        AccountDetailViewModel detail = page.Detail!;
        Assert.Null(detail.SelectedChineseDisplay.Mode);
        Assert.Equal("沿用全域設定（目前：不轉換）", detail.SelectedChineseDisplay.Label);

        detail.SelectedChineseDisplay = detail.ChineseDisplayChoices.Single(choice => choice.Mode == ChineseConversionMode.TaiwanPhrases);
        await detail.CurrentWork;

        Assert.Equal(ChineseConversionMode.TaiwanPhrases, _harness.Conversion.Current.AccountModes[AccountsWorld.Work]);

        // 資料夾窗格的帳號右鍵選單經由同一個服務改回沿用全域
        await _harness.Conversion.SetAccountModeAsync(AccountsWorld.Work, null, CancellationToken.None);

        Assert.Null(detail.SelectedChineseDisplay.Mode);

        _harness.Conversion.WriteFailure = new IOException("disk");
        detail.SelectedChineseDisplay = detail.ChineseDisplayChoices.Single(choice => choice.Mode == ChineseConversionMode.Off);
        await detail.CurrentWork;

        Assert.Null(detail.SelectedChineseDisplay.Mode);
        Assert.Equal("無法保存這個變更，設定維持原本的值。", detail.Message);
    }

    [Fact]
    public async Task Smart_triage_turns_off_here_keeping_the_limits_and_turns_on_in_the_ai_settings()
    {
        _harness.Triage.Save(new SmartTriageAccountSettings(AccountsWorld.Work, Enabled: true, DailyMessageLimit: 50));
        using AccountsSettingsPage page = await _harness.OpenAsync();
        AccountDetailViewModel detail = page.Detail!;
        Assert.True(detail.SmartTriageEnabled);

        detail.SmartTriageEnabled = false;

        Assert.Equal(new SmartTriageAccountSettings(AccountsWorld.Work, Enabled: false, DailyMessageLimit: 50), _harness.Triage.Saved[^1]);
        Assert.False(detail.SmartTriageEnabled);

        detail.SmartTriageEnabled = true;

        Assert.Equal(["smartTriage"], _harness.Navigation.Calls);
        Assert.False(detail.SmartTriageEnabled);
        Assert.Equal("已開啟 AI 設定的「智慧整理」：在那裡確認資料外傳後就會啟用。", detail.Message);

        // 在 AI 管理視窗確認後啟用：這裡立即反映
        _harness.Triage.Save(_harness.Triage.ForAccount(AccountsWorld.Work) with { Enabled = true });
        Assert.True(detail.SmartTriageEnabled);

        _harness.Triage.NextFailure = new IOException("disk");
        detail.SmartTriageEnabled = false;

        Assert.True(detail.SmartTriageEnabled);
        Assert.Equal("無法保存這個變更，設定維持原本的值。", detail.Message);
    }

    [Fact]
    public async Task Pausing_sending_goes_through_the_submission_commands_and_a_failure_restores_it()
    {
        using AccountsSettingsPage page = await _harness.OpenAsync();
        AccountDetailViewModel detail = page.Detail!;

        detail.SendingPaused = true;
        await detail.CurrentWork;

        Assert.Equal([(AccountsWorld.Work, true)], _harness.Sending.Writes);
        Assert.True(detail.SendingPaused);

        _harness.Sending.NextFailure = new IOException("disk");
        detail.SendingPaused = false;
        await detail.CurrentWork;

        Assert.True(detail.SendingPaused);
        Assert.Equal("無法保存這個變更，設定維持原本的值。", detail.Message);
    }

    [Fact]
    public async Task Disabling_goes_through_the_use_case_and_a_failure_restores_the_switch()
    {
        using AccountsSettingsPage page = await _harness.OpenAsync();
        AccountDetailViewModel detail = page.Detail!;

        detail.Enabled = false;
        await detail.CurrentWork;

        Assert.Equal("enabled:1:False", World.Calls.Single());
        Assert.False(detail.Enabled);

        World.NextFailure = new IOException("disk");
        detail.Enabled = true;
        await detail.CurrentWork;

        Assert.False(detail.Enabled);
        Assert.Equal("無法保存這個變更，設定維持原本的值。", detail.Message);
    }

    [Fact]
    public async Task Folder_roles_are_listed_and_open_the_role_overlay_for_a_folder()
    {
        using AccountsSettingsPage page = await _harness.OpenAsync();
        AccountDetailViewModel detail = page.Detail!;

        FolderRoleRow sent = Assert.Single(detail.RoleFolders);
        Assert.Equal("寄件備份：Sent Items", sent.AutomationName);
        Assert.Equal(["Sent Items", "Projects"], detail.Folders.Select(folder => folder.Name));
        Assert.False(detail.AssignRoleCommand.CanExecute(null));

        sent.ChangeCommand.Execute(null);
        detail.SelectedFolder = detail.Folders[1];
        detail.AssignRoleCommand.Execute(null);

        Assert.Equal(["role:1:12", "role:1:13"], _harness.Navigation.Calls);
    }

    [Fact]
    public async Task The_identities_reconfigure_and_add_buttons_open_their_windows_for_the_account()
    {
        using AccountsSettingsPage page = await _harness.OpenAsync();

        page.Detail!.OpenIdentitiesCommand.Execute(null);
        await page.Detail.ReconfigureCommand.ExecuteAsync(null);
        page.AddAccountCommand.Execute(null);

        Assert.Equal(["identities:1", "reconfigure:1", "add"], _harness.Navigation.Calls);
    }

    [Fact]
    public async Task A_local_archive_offers_only_its_name_its_color_and_its_folders()
    {
        using AccountsSettingsPage page = await _harness.OpenAsync();
        page.Selected = page.Accounts[2];
        AccountDetailViewModel detail = page.Detail!;

        Assert.True(detail.IsLocalArchive);
        Assert.False(detail.IsServerAccount);
        Assert.False(detail.HasNotifications);
        Assert.False(detail.HasChineseDisplay);
        Assert.False(detail.HasSmartTriage);
        Assert.False(detail.HasSendingPause);
        Assert.Empty(detail.RoleFolders);
        Assert.Empty(detail.Folders);
        Assert.Equal(["匯入"], detail.ArchiveFolders);
        Assert.Equal("只在這台電腦上", detail.Address);

        Assert.False(detail.RemoveCommand.CanExecute(null));

        detail.Enabled = false;
        detail.Focus(AccountSettingsFocus.SignIn);

        Assert.True(detail.Enabled);
        Assert.Equal(5, detail.SelectedColor.Index);
        Assert.False(detail.IsSignInOpen);
        Assert.Empty(World.Calls);
    }

    [Fact]
    public async Task The_local_archive_changes_its_identity_color_like_any_other_account()
    {
        using AccountsSettingsPage page = await _harness.OpenAsync();
        page.Selected = page.Accounts[2];
        AccountDetailViewModel detail = page.Detail!;

        detail.SelectedColor = detail.ColorChoices[0];
        await detail.CurrentWork;

        Assert.Equal("color:3:1", World.Calls.Single());
        Assert.Equal(1, detail.SelectedColor.Index);
        Assert.Equal(1, page.Accounts[2].IdentityColor);
        Assert.Null(detail.Message);
    }

    [Fact]
    public async Task Renaming_the_local_archive_goes_through_the_local_archive_and_needs_a_name()
    {
        using AccountsSettingsPage page = await _harness.OpenAsync();
        page.Selected = page.Accounts[2];
        AccountDetailViewModel detail = page.Detail!;

        detail.NameText = " ";
        await detail.SaveNameCommand.ExecuteAsync(null);

        Assert.Equal("本機封存一定要有名稱。", detail.Message);
        Assert.Equal("本機封存", detail.NameText);
        Assert.Empty(_harness.Archive.Renamed);

        detail.NameText = "舊郵件";
        await detail.SaveNameCommand.ExecuteAsync(null);

        Assert.Equal([(AccountsWorld.Archive, "舊郵件")], _harness.Archive.Renamed);
        Assert.Empty(World.Calls);
    }

    [Fact]
    public async Task Removing_runs_the_removal_flow_with_the_settings_center_confirmation()
    {
        _harness.Removal.Impacts[AccountsWorld.Work] = FakeAccountRemoval.Server(AccountsWorld.Work);
        using AccountsSettingsPage page = await _harness.OpenAsync();

        Task removing = page.Detail!.RemoveCommand.ExecuteAsync(null);
        _harness.Dialogs.Shown.Single().Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await removing;

        Assert.Equal([AccountsWorld.Work], _harness.Removal.Removed);
        Assert.Equal("已移除帳號「青嶼科技」。", page.Message);
    }

    [Fact]
    public async Task Signing_in_again_with_a_password_uses_the_reauthorization_and_explains_a_failed_check()
    {
        using AccountsSettingsPage page = await _harness.OpenAsync();
        AccountDetailViewModel detail = page.Detail!;
        detail.IsSignInOpen = true;
        await detail.CurrentWork;
        AccountSignInViewModel signIn = detail.SignIn;
        Assert.Equal(AccountSignInMethod.Password, signIn.Method);
        Assert.False(signIn.SignInCommand.CanExecute(null));

        var input = new FakePasswordInput { Password = "fictional-password" };
        signIn.PasswordInput = input;
        signIn.HasPassword = true;
        World.Reauthorize = (_, _) => Task.FromResult(new ReauthorizationResult(ReauthorizationOutcome.SignInCheckFailed)
        {
            Check = new SignInCheckResult(new ServerSignInCheck(MailService.Incoming, new MailError(MailErrorReason.CredentialRejected)), new ServerSignInCheck(MailService.Outgoing, null)),
        });
        await signIn.SignInCommand.ExecuteAsync(null);

        Assert.Equal("password:1:fictional-password", World.Calls.Single());
        Assert.StartsWith("收信伺服器", signIn.Message, StringComparison.Ordinal);
        Assert.False(signIn.Succeeded);

        World.Reauthorize = null;
        await signIn.SignInCommand.ExecuteAsync(null);

        Assert.True(signIn.Succeeded);
        Assert.Equal("已重新登入，帳號正在重新連線。", signIn.Message);
    }

    [Fact]
    public async Task Signing_in_again_with_oauth_shows_the_waiting_state_and_can_copy_the_link()
    {
        using AccountsSettingsPage page = await _harness.OpenAsync();
        page.Selected = page.Accounts[1];
        AccountDetailViewModel detail = page.Detail!;
        detail.Focus(AccountSettingsFocus.SignIn);
        await detail.CurrentWork;
        AccountSignInViewModel signIn = detail.SignIn;
        Assert.Equal(AccountSignInMethod.OAuth, signIn.Method);

        var finish = new TaskCompletionSource<ReauthorizationResult>();
        World.Reauthorize = (started, _) =>
        {
            started!(new OAuthAuthorizationStarted(new Uri("https://accounts.example.com/authorize"), BrowserOpened: false));
            return finish.Task;
        };
        Task running = signIn.SignInCommand.ExecuteAsync(null);

        Assert.True(signIn.IsWaiting);
        Assert.Equal("瀏覽器沒有開啟。請複製登入網址，在瀏覽器中開啟並完成登入。", signIn.WaitingText);
        signIn.CopyAddressCommand.Execute(null);
        Assert.Equal(["https://accounts.example.com/authorize"], _harness.Platform.Copied);

        finish.SetResult(new ReauthorizationResult(ReauthorizationOutcome.OAuthSignInFailed) { OAuthSignIn = OAuthSignInResult.WrongAccount("other@example.org") });
        await running;

        Assert.False(signIn.IsWaiting);
        Assert.Equal("登入的是另一個帳號，沒有改變任何東西。請以這個帳號登入。", signIn.Message);
    }

    [Fact]
    public async Task An_account_without_usable_settings_cannot_sign_in_again_and_is_told_to_reconfigure()
    {
        _harness.Connection.Settings.Remove(AccountsWorld.Work);
        using AccountsSettingsPage page = await _harness.OpenAsync();
        page.Detail!.IsSignInOpen = true;
        await page.Detail.CurrentWork;

        Assert.Equal(AccountSignInMethod.Unavailable, page.Detail.SignIn.Method);
        Assert.False(page.Detail.SignIn.SignInCommand.CanExecute(null));
        Assert.Contains("修改連線設定", page.Detail.SignIn.Intro, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_untrusted_certificate_of_the_account_status_can_be_trusted_for_the_incoming_server()
    {
        var certificate = new ServerCertificateInfo("CN=mail.example.com", "CN=Example CA", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddYears(80), new string('a', 64), CertificateProblems.ChainInvalid);
        _harness.Sync.Publish(AccountsWorld.Work, AccountSyncState.NeedsAttention, new MailError(MailErrorReason.CertificateUntrusted) { Certificate = certificate });
        using AccountsSettingsPage page = await _harness.OpenAsync();
        AccountDetailViewModel detail = page.Detail!;

        Assert.True(detail.OpenCertificateCommand.CanExecute(null));
        Assert.Equal("CN=mail.example.com", detail.Certificate?.Certificate?.Subject);

        await detail.Certificate!.TrustCertificateCommand.ExecuteAsync(null);

        Assert.Equal($"trust:1:Incoming:{new string('a', 64)}", World.Calls.Single());
        Assert.Equal("已信任這個憑證，帳號正在重新連線。", detail.CertificateMessage);

        _harness.Sync.Publish(AccountsWorld.Work, AccountSyncState.Synced);
        Assert.Null(detail.Certificate);
    }

    [Fact]
    public async Task The_help_explains_the_status_and_what_to_do()
    {
        _harness.Sync.Publish(AccountsWorld.Work, AccountSyncState.NeedsAttention, new MailError(MailErrorReason.AppPasswordRequired));
        using AccountsSettingsPage page = await _harness.OpenAsync();

        page.Detail!.OpenHelpCommand.Execute(null);

        Assert.True(page.Detail.IsHelpOpen);
        Assert.Contains(page.Accounts[0].StatusText, page.Detail.HelpText, StringComparison.Ordinal);
        Assert.Contains(Environment.NewLine, page.Detail.HelpText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_restore_held_account_explains_it_and_links_to_the_restore_review()
    {
        _harness.Sync.Publish(AccountsWorld.Work, AccountSyncState.RestoreHeld);
        using AccountsSettingsPage page = await _harness.OpenAsync();
        AccountDetailViewModel detail = page.Detail!;

        Assert.True(detail.IsRestoreHeld);
        detail.OpenRestoreReviewCommand.Execute(null);

        Assert.Equal([(RestoreReviewPageViewModel.PageId, (string?)null)], _harness.ShownPages);
        Assert.True(detail.OpenSignInCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_deep_link_before_the_page_exists_selects_the_account_and_opens_the_requested_part()
    {
        _harness.Link.Show(AccountsWorld.Personal, AccountSettingsFocus.SignIn);

        using AccountsSettingsPage page = await _harness.OpenAsync();

        Assert.Equal([(AccountsSettingsPage.PageId, "account-2")], _harness.SettingsCenter!.Opened);
        Assert.Equal(AccountsWorld.Personal, page.Selected?.Id);
        Assert.True(page.Detail!.IsSignInOpen);
    }

    [Fact]
    public async Task A_deep_link_while_the_page_is_open_switches_the_account()
    {
        using AccountsSettingsPage page = await _harness.OpenAsync();

        _harness.Link.Show(AccountsWorld.Personal, AccountSettingsFocus.Help);

        Assert.Equal(AccountsWorld.Personal, page.Selected?.Id);
        Assert.True(page.Detail!.IsHelpOpen);
    }

    [Fact]
    public async Task Without_a_settings_center_the_deep_link_explains_it_and_leaves_nothing_pending()
    {
        _harness.SettingsCenter = null;
        _harness.Link.Show(AccountsWorld.Personal);

        using AccountsSettingsPage page = await _harness.OpenAsync();

        Assert.Equal(1, _harness.LinkUnavailable);
        Assert.Equal(AccountsWorld.Work, page.Selected?.Id);
    }

    [Fact]
    public async Task Changes_made_elsewhere_update_the_list_and_keep_an_unsaved_name()
    {
        using AccountsSettingsPage page = await _harness.OpenAsync();
        AccountDetailViewModel detail = page.Detail!;
        detail.NameText = "編輯中";

        World.Profiles[0] = World.Profiles[0] with { DisplayName = "新名稱", IdentityColor = 2 };
        World.Profiles.RemoveAt(1);
        World.Publish();
        await page.CurrentWork;

        Assert.Equal([AccountsWorld.Work, AccountsWorld.Archive], page.Accounts.Select(row => row.Id));
        Assert.Equal("新名稱", page.Accounts[0].Name);
        Assert.Same(detail, page.Detail);
        Assert.Equal(2, detail.SelectedColor.Index);
        Assert.Equal("編輯中", detail.NameText);
    }

    [Fact]
    public async Task After_the_page_is_closed_changes_no_longer_reach_it()
    {
        AccountsSettingsPage page = await _harness.OpenAsync();
        page.Dispose();

        World.Profiles.RemoveAt(0);
        World.Publish();

        Assert.Equal(3, page.Accounts.Count);
    }
}
