using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Accounts;
using MailDesk.Presentation.Accounts.Settings;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Accounts;

/// <summary>
/// 以精靈重新設定既有的帳號：直接前往設定步驟並帶入現有的設定（密碼帳號是手動設定，OAuth 帳號是登入），位址不能改變，
/// 完成時以「取代這個帳號」的請求呼叫新增的用例。
/// </summary>
public sealed class AccountWizardReconfigureTests : IDisposable
{
    private static readonly AccountId Work = new(7);

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly WizardHarness _harness = new();

    public void Dispose() => _culture.Dispose();

    [Fact]
    public async Task A_password_account_opens_the_manual_step_with_its_current_servers_and_replaces_that_account()
    {
        _harness.Wizard.OpenForReconfigure(new AccountReconfiguration(Work, "me@example.com", "工作", FakeConnectionSettings.Password("me@example.com")));

        Assert.True(_harness.Wizard.IsReconfiguring);
        Assert.Equal(AccountWizardStep.ManualSettings, _harness.Wizard.Step);
        Assert.Equal("me@example.com", _harness.Wizard.EmailAddress);
        Assert.Equal(("mail.example.com", "993"), (_harness.Wizard.Incoming.Host, _harness.Wizard.Incoming.PortText));
        Assert.Equal(("mail.example.com", "587"), (_harness.Wizard.Outgoing.Host, _harness.Wizard.Outgoing.PortText));
        Assert.False(_harness.Wizard.BackCommand.CanExecute(null));

        _harness.Wizard.Incoming.Host = "imap.example.net";
        _harness.TypePassword();
        await _harness.Wizard.SubmitCommand.ExecuteAsync(null);

        (PasswordAccountRequest request, string password, _) = Assert.Single(_harness.Accounts.PasswordAdds);
        Assert.Equal(Work, request.ReplacesAccount);
        Assert.Equal("imap.example.net", request.Servers.Incoming.Host);
        Assert.Equal("me@example.com", request.Servers.Address);
        Assert.Equal(WizardHarness.Password, password);
    }

    [Fact]
    public async Task An_oauth_account_opens_the_sign_in_step_of_its_provider_and_replaces_that_account()
    {
        var settings = new AccountConnectionSettings(
            new ServerSettings("imap.example.net", 993, ConnectionSecurity.SslOnConnect, "me@example.org", AuthenticationMethod.OAuth2, SecretId.New()),
            new ServerSettings("smtp.example.net", 465, ConnectionSecurity.SslOnConnect, "me@example.org", AuthenticationMethod.OAuth2, SecretId.New()),
            FakeOAuthClientRegistry.Google);

        _harness.Wizard.OpenForReconfigure(new AccountReconfiguration(Work, "me@example.org", string.Empty, settings));

        Assert.Equal(AccountWizardStep.OAuthSignIn, _harness.Wizard.Step);
        Assert.Equal(AccountWizardFlow.OAuth, _harness.Wizard.Flow);

        await _harness.Wizard.SignInCommand.ExecuteAsync(null);

        (OAuthAccountRequest request, _) = Assert.Single(_harness.Accounts.OAuthAdds);
        Assert.Equal(Work, request.ReplacesAccount);
        Assert.Equal(MailProviders.Google.Id, request.Provider.Id);
    }

    [Fact]
    public void Unusable_settings_open_the_manual_step_with_the_suggestion_for_the_address()
    {
        _harness.Wizard.OpenForReconfigure(new AccountReconfiguration(Work, "me@example.com", "工作", Current: null));

        Assert.Equal(AccountWizardStep.ManualSettings, _harness.Wizard.Step);
        Assert.Equal("imap.example.com", _harness.Wizard.Incoming.Host);
    }

    [Fact]
    public async Task Signing_in_to_another_account_while_reconfiguring_is_explained()
    {
        var settings = new AccountConnectionSettings(
            new ServerSettings("imap.example.net", 993, ConnectionSecurity.SslOnConnect, "me@example.org", AuthenticationMethod.OAuth2, SecretId.New()),
            new ServerSettings("smtp.example.net", 465, ConnectionSecurity.SslOnConnect, "me@example.org", AuthenticationMethod.OAuth2, SecretId.New()),
            FakeOAuthClientRegistry.Google);
        _harness.Accounts.RespondToOAuth(new AccountSetupResult(AccountSetupOutcome.OAuthSignInFailed) { OAuthSignIn = OAuthSignInResult.WrongAccount("other@example.org") });
        _harness.Wizard.OpenForReconfigure(new AccountReconfiguration(Work, "me@example.org", string.Empty, settings));

        await _harness.Wizard.SignInCommand.ExecuteAsync(null);

        Assert.Equal(AccountWizardStep.OAuthSignIn, _harness.Wizard.Step);
        Assert.Equal("登入的是另一個帳號。請以 me@example.org 登入。", _harness.Wizard.ErrorText);
    }

    [Fact]
    public async Task Importing_another_client_while_reconfiguring_cannot_go_back_to_the_address()
    {
        var settings = new AccountConnectionSettings(
            new ServerSettings("imap.example.net", 993, ConnectionSecurity.SslOnConnect, "me@example.org", AuthenticationMethod.OAuth2, SecretId.New()),
            new ServerSettings("smtp.example.net", 465, ConnectionSecurity.SslOnConnect, "me@example.org", AuthenticationMethod.OAuth2, SecretId.New()),
            FakeOAuthClientRegistry.Google);
        _harness.Accounts.RespondToOAuth(new AccountSetupResult(AccountSetupOutcome.OAuthClientUnavailable));
        _harness.Wizard.OpenForReconfigure(new AccountReconfiguration(Work, "me@example.org", string.Empty, settings));

        _harness.Wizard.ChangeClientCommand.Execute(null);
        Assert.Equal(AccountWizardStep.OAuthClientImport, _harness.Wizard.Step);
        Assert.False(_harness.Wizard.BackCommand.CanExecute(null));

        await _harness.Wizard.ImportClientFileCommand.ExecuteAsync(null);
        await _harness.Wizard.SignInCommand.ExecuteAsync(null);

        Assert.Equal(AccountWizardStep.OAuthClientImport, _harness.Wizard.Step);
        Assert.False(_harness.Wizard.BackCommand.CanExecute(null));
        _harness.Wizard.BackCommand.Execute(null);
        Assert.Equal(AccountWizardStep.OAuthClientImport, _harness.Wizard.Step);
        Assert.Equal("me@example.org", _harness.Wizard.EmailAddress);
    }

    [Fact]
    public async Task An_account_removed_while_it_is_being_reconfigured_is_explained()
    {
        _harness.Accounts.RespondToPassword(_ => Task.FromException<AccountSetupResult>(new InvalidOperationException("The account to reconfigure does not exist.")));
        _harness.Wizard.OpenForReconfigure(new AccountReconfiguration(Work, "me@example.com", "工作", FakeConnectionSettings.Password("me@example.com")));
        _harness.TypePassword();

        await _harness.Wizard.SubmitCommand.ExecuteAsync(null);

        Assert.True(_harness.Wizard.IsOpen);
        Assert.Equal(AccountWizardStep.ManualSettings, _harness.Wizard.Step);
        Assert.Equal("這個帳號已經不存在。", _harness.Wizard.ErrorText);
        Assert.False(_harness.Wizard.IsBusy);
        Assert.Empty(_harness.Added);
    }

    [Fact]
    public void Opening_the_wizard_normally_afterwards_is_not_a_reconfiguration()
    {
        _harness.Wizard.OpenForReconfigure(new AccountReconfiguration(Work, "me@example.com", "工作", Current: null));
        _harness.Wizard.Close();

        _harness.Wizard.Open();

        Assert.False(_harness.Wizard.IsReconfiguring);
        Assert.Equal(AccountWizardStep.Address, _harness.Wizard.Step);
        Assert.Equal(string.Empty, _harness.Wizard.EmailAddress);
    }
}
