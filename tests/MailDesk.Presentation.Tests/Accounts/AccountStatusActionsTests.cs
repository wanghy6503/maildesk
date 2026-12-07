using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Accounts.Settings;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Mailbox;
using MailDesk.Presentation.Tests.Tray;

namespace MailDesk.Presentation.Tests.Accounts;

/// <summary>
/// 帳號狀態的四個動作（重新設定、重新登入、檢視憑證、說明）：從資料夾窗格的狀態圖示經由命令導向精靈與設定中心的帳號頁，
/// 不再說明「還不能在這裡完成」；沒有帳號頁的服務時（範例資料）仍然說明。
/// </summary>
public sealed class AccountStatusActionsTests : IDisposable
{
    private static readonly AccountId Work = new(1);

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly FakeMailSyncService _sync = new();
    private readonly RecordingAccountNavigation _navigation = new();
    private readonly RecordingSettingsCenter _settingsCenter = new();
    private readonly ToastService _toasts = FeedbackTest.Create(() => new ToastService(new FakeTime(), new RecordingAnnouncer()));
    private readonly SyncStatusViewModel _status;
    private readonly CommandRegistry _registry = new(WorkspaceCommands.Create());
    private readonly CommandDispatcher _dispatcher;

    public AccountStatusActionsTests()
    {
        _status = Mail.Sync(_sync);
        _dispatcher = new CommandDispatcher(_registry, new Commands.FakeCommandContext());
        _status.CommandRequested += (_, command) => _dispatcher.Execute(command);
    }

    public void Dispose() => _culture.Dispose();

    [Theory]
    [InlineData(AccountAction.SignInAgain, AccountSettingsFocus.SignIn)]
    [InlineData(AccountAction.ViewCertificate, AccountSettingsFocus.Certificate)]
    [InlineData(AccountAction.ShowHelp, AccountSettingsFocus.Help)]
    public async Task The_account_page_actions_open_the_accounts_page_at_the_account(AccountAction action, AccountSettingsFocus focus)
    {
        var link = new AccountSettingsLink(() => _settingsCenter, () => throw new InvalidOperationException("The settings center is there."));
        var actions = new AccountStatusActions(_navigation, link);
        new AccountCommands(_status, new AccountsWorld(), _toasts, actions: () => actions).Bind(_registry);

        _status.Execute(Work, action);

        Assert.Equal([(AccountsSettingsPage.PageId, "account-1")], _settingsCenter.Opened);
        Assert.Null(_toasts.CurrentToast);

        // 頁面在設定中心開啟時建立，取走這個要求並展開對應的部分
        using var harness = new AccountsPageHarness();
        using var page = new AccountsSettingsPage(
            new AccountsSettingsServices
            {
                Accounts = harness.World,
                Profiles = harness.World,
                Directory = harness.World.Directory,
                ConnectionSettings = harness.Connection,
                Status = harness.Status,
                Navigation = harness.Navigation,
                Link = link,
                Removal = harness.Services.Removal,
                Ui = harness.Services.Ui,
                Time = harness.Services.Time,
            },
            harness.Context);
        await page.LoadAsync();

        Assert.Equal(Work, page.Selected?.Id);
        Assert.Equal(focus == AccountSettingsFocus.SignIn, page.Detail!.IsSignInOpen);
        Assert.Equal(focus == AccountSettingsFocus.Certificate, page.Detail.IsCertificateOpen);
        Assert.Equal(focus == AccountSettingsFocus.Help, page.Detail.IsHelpOpen);
    }

    [Fact]
    public async Task Reconfiguring_opens_the_wizard_for_the_account()
    {
        var actions = new AccountStatusActions(_navigation, new AccountSettingsLink(() => _settingsCenter, () => { }));
        new AccountCommands(_status, new AccountsWorld(), _toasts, actions: () => actions).Bind(_registry);

        _status.Execute(Work, AccountAction.Reconfigure);
        await actions.CurrentWork;

        Assert.Equal(["reconfigure:1"], _navigation.Calls);
        Assert.Empty(_settingsCenter.Opened);
        Assert.Null(_toasts.CurrentToast);
    }

    [Theory]
    [InlineData(AccountAction.Reconfigure)]
    [InlineData(AccountAction.SignInAgain)]
    [InlineData(AccountAction.ViewCertificate)]
    [InlineData(AccountAction.ShowHelp)]
    public void Without_the_accounts_page_the_actions_explain_they_cannot_be_done_here(AccountAction action)
    {
        new AccountCommands(_status, new AccountsWorld(), _toasts).Bind(_registry);

        _status.Execute(Work, action);

        Assert.Equal("這個動作還不能在這裡完成。", _toasts.CurrentToast?.Message);
    }

    [Fact]
    public void Only_the_four_account_page_actions_are_handled_here()
    {
        Assert.True(AccountStatusActions.Handles(AccountAction.Reconfigure));
        Assert.True(AccountStatusActions.Handles(AccountAction.ShowHelp));
        Assert.False(AccountStatusActions.Handles(AccountAction.Enable));
        Assert.False(AccountStatusActions.Handles(AccountAction.Retry));
        var actions = new AccountStatusActions(_navigation, new AccountSettingsLink(() => _settingsCenter, () => { }));
        Assert.Throws<ArgumentOutOfRangeException>(() => actions.Run(Work, AccountAction.SyncNow));
    }
}
