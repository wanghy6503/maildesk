using System.Reflection;
using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;
using MailDesk.Presentation.Accounts;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Accounts;

public sealed class AccountWizardViewModelTests : IDisposable
{
    private const string Sha256 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly WizardHarness _harness = new();

    private AccountWizardViewModel Wizard => _harness.Wizard;

    public void Dispose() => _culture.Dispose();

    private static ServerCertificateInfo Certificate(CertificateProblems problems = CertificateProblems.ChainInvalid | CertificateProblems.NameMismatch) => new(
        "CN=mail.example.net",
        "CN=Example Test Root",
        new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2027, 6, 30, 23, 0, 0, TimeSpan.Zero),
        Sha256,
        problems);

    private static MailError Untrusted() => new(MailErrorReason.CertificateUntrusted) { Certificate = Certificate() };

    [Fact]
    public void Opening_starts_at_an_empty_address_and_the_add_account_command_opens_the_wizard()
    {
        var registry = new CommandRegistry(WorkspaceCommands.Create());
        var harness = new WizardHarness();
        harness.Wizard.Close();
        harness.Wizard.BindCommand(registry);
        var dispatcher = new CommandDispatcher(registry, new Commands.FakeCommandContext { AccountState = MailAccountState.NoAccounts });

        CommandAvailability result = dispatcher.Execute(CommandIds.AddAccount);

        Assert.True(result.IsAvailable);
        Assert.True(harness.Wizard.IsOpen);
        Assert.Equal(AccountWizardStep.Address, harness.Wizard.Step);
        Assert.Equal(string.Empty, harness.Wizard.EmailAddress);
        Assert.Equal(WizardResources.Text("Step_Address"), harness.Wizard.StepTitle);
        Assert.Contains(harness.Wizard, harness.Presenter.Shown);
    }

    [Fact]
    public void Continue_needs_an_address()
    {
        Assert.False(Wizard.NextCommand.CanExecute(null));

        Wizard.EmailAddress = "someone@example.com";

        Assert.True(Wizard.NextCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("someone")]
    [InlineData("someone@")]
    [InlineData("@example.com")]
    [InlineData("some@one@example.com")]
    [InlineData("some one@example.com")]
    [InlineData("someone@example")]
    [InlineData("someone@exa_mple.com")]
    [InlineData("someone@example.com.")]
    public async Task An_address_with_an_invalid_format_does_not_continue_and_explains_why(string address)
    {
        await _harness.EnterAddressAsync(address);

        Assert.Equal(AccountWizardStep.Address, Wizard.Step);
        Assert.Equal(WizardResources.Text("AddressInvalid"), Wizard.ErrorText);
        Assert.Empty(_harness.Accounts.PasswordAdds);
    }

    [Fact]
    public async Task Editing_the_address_clears_the_format_error()
    {
        await _harness.EnterAddressAsync("someone@");

        Wizard.EmailAddress = "someone@example.com";

        Assert.Null(Wizard.ErrorText);
    }

    [Fact]
    public async Task A_Google_address_signs_in_with_OAuth_once_a_client_is_imported()
    {
        _harness.Clients.Registered[OAuthProvider.Google] = FakeOAuthClientRegistry.Google;

        await _harness.EnterAddressAsync("Someone@Gmail.com");

        Assert.Equal(AccountWizardFlow.OAuth, Wizard.Flow);
        Assert.Equal(AccountWizardStep.OAuthSignIn, Wizard.Step);
        Assert.Equal("Google", Wizard.ProviderName);
        Assert.Equal(WizardResources.Format("SignInIntro", "Google"), Wizard.SignInIntro);
        Assert.Equal(WizardResources.Text("ProviderSetupHelp_google"), Wizard.ProviderHelp);
    }

    [Fact]
    public async Task A_provider_that_needs_an_app_password_explains_where_to_create_one()
    {
        await _harness.EnterAddressAsync("someone@yahoo.com.tw");

        Assert.Equal(AccountWizardFlow.ProviderPassword, Wizard.Flow);
        Assert.Equal(AccountWizardStep.AppPassword, Wizard.Step);
        Assert.Equal(WizardResources.Format("AppPasswordIntro", "Yahoo"), Wizard.PasswordIntro);
        Assert.Equal(WizardResources.Text("AppPasswordLabel"), Wizard.PasswordLabel);
        Assert.Equal(WizardResources.Text(MailProviders.Yahoo.SetupHelpResourceKey), Wizard.ProviderHelp);
    }

    [Fact]
    public async Task An_app_password_is_checked_with_the_provider_servers_and_read_only_when_submitting()
    {
        await _harness.EnterAddressAsync("someone@icloud.com");
        _harness.TypePassword();
        Assert.Equal(0, _harness.PasswordInput.Reads);

        await Wizard.SubmitCommand.ExecuteAsync(null);

        (PasswordAccountRequest request, string password, _) = Assert.Single(_harness.Accounts.PasswordAdds);
        Assert.Equal(WizardHarness.Password, password);
        Assert.Equal(1, _harness.PasswordInput.Reads);
        Assert.Same(MailProviders.ICloud, request.Servers.Provider);
        Assert.Equal("imap.mail.me.com", request.Servers.Incoming.Host);
        Assert.Equal("smtp.mail.me.com", request.Servers.Outgoing.Host);
        Assert.Equal("someone@icloud.com", request.Servers.Incoming.UserName);
    }

    [Fact]
    public async Task Another_domain_is_set_up_manually_starting_from_the_guessed_servers()
    {
        Wizard.DisplayName = "  王小明  ";
        await _harness.EnterAddressAsync("someone@example.com");

        Assert.Equal(AccountWizardFlow.Manual, Wizard.Flow);
        Assert.Equal(AccountWizardStep.ManualSettings, Wizard.Step);
        Assert.Equal("imap.example.com", Wizard.Incoming.Host);
        Assert.Equal("993", Wizard.Incoming.PortText);
        Assert.Equal(ConnectionSecurity.SslOnConnect, Wizard.Incoming.Security);
        Assert.Equal("someone@example.com", Wizard.Incoming.UserName);
        Assert.Equal("smtp.example.com", Wizard.Outgoing.Host);
        Assert.Equal("465", Wizard.Outgoing.PortText);
        Assert.Equal(WizardResources.Text("PasswordLabel"), Wizard.PasswordLabel);

        Wizard.Incoming.Host = "mail.example.net";
        Wizard.Outgoing.PortText = "587";
        _harness.TypePassword();
        await Wizard.SubmitCommand.ExecuteAsync(null);

        PasswordAccountRequest request = Assert.Single(_harness.Accounts.PasswordAdds).Request;
        Assert.Equal("王小明", request.DisplayName);
        Assert.Equal("mail.example.net", request.Servers.Incoming.Host);
        Assert.Equal(587, request.Servers.Outgoing.Port);
        Assert.Equal(ConnectionSecurity.StartTls, request.Servers.Outgoing.Security);
        Assert.Null(request.IncomingPinnedCertificate);
    }

    [Fact]
    public async Task A_custom_domain_can_be_added_as_a_Google_account_by_choosing_the_service()
    {
        Wizard.SelectedProvider = Wizard.ProviderOptions.Single(option => option.Provider == MailProviders.Google);

        await _harness.EnterAddressAsync("someone@example.com");

        Assert.Equal(AccountWizardFlow.OAuth, Wizard.Flow);
        Assert.Equal(AccountWizardStep.OAuthClientImport, Wizard.Step);
    }

    [Theory]
    [InlineData("143", ConnectionSecurity.StartTls)]
    [InlineData("587", ConnectionSecurity.StartTls)]
    [InlineData("25", ConnectionSecurity.StartTls)]
    [InlineData("993", ConnectionSecurity.SslOnConnect)]
    [InlineData("465", ConnectionSecurity.SslOnConnect)]
    public async Task Known_ports_bring_their_usual_encryption(string port, ConnectionSecurity expected)
    {
        await _harness.EnterAddressAsync("someone@example.com");
        Wizard.Incoming.PortText = "10993";
        Wizard.Incoming.Security = ConnectionSecurity.None;

        Wizard.Incoming.PortText = port;

        Assert.Equal(expected, Wizard.Incoming.Security);
    }

    [Fact]
    public async Task Choosing_no_encryption_is_explicit_and_shows_a_warning()
    {
        await _harness.EnterAddressAsync("someone@example.com");
        Assert.False(Wizard.Incoming.IsUnencrypted);

        Wizard.Incoming.PortText = "31143";
        Assert.Equal(ConnectionSecurity.SslOnConnect, Wizard.Incoming.Security);
        Wizard.Incoming.SelectedSecurityOption = Wizard.Incoming.SecurityOptions.Single(option => option.Value == ConnectionSecurity.None);

        Assert.True(Wizard.Incoming.IsUnencrypted);
        Assert.Equal(
            [WizardResources.Text("Security_SslOnConnect"), WizardResources.Text("Security_StartTls"), WizardResources.Text("Security_None")],
            Wizard.Incoming.SecurityOptions.Select(option => option.Label));
    }

    [Fact]
    public async Task Invalid_server_fields_are_explained_and_nothing_is_checked()
    {
        await _harness.EnterAddressAsync("someone@example.com");
        Wizard.Incoming.Host = string.Empty;
        Wizard.Incoming.PortText = "70000";
        Wizard.Outgoing.UserName = string.Empty;
        _harness.TypePassword();

        await Wizard.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(AccountWizardStep.ManualSettings, Wizard.Step);
        Assert.Equal(WizardResources.Text("HostRequired"), Wizard.Incoming.HostError);
        Assert.Equal(WizardResources.Text("PortInvalid"), Wizard.Incoming.PortError);
        Assert.Equal(WizardResources.Text("UserNameRequired"), Wizard.Outgoing.UserNameError);
        Assert.Empty(_harness.Accounts.PasswordAdds);
    }

    [Fact]
    public async Task Submitting_needs_a_password()
    {
        await _harness.EnterAddressAsync("someone@example.com");
        Assert.False(Wizard.SubmitCommand.CanExecute(null));

        _harness.TypePassword();

        Assert.True(Wizard.SubmitCommand.CanExecute(null));
    }

    [Fact]
    public async Task While_checking_both_servers_show_that_they_are_being_checked()
    {
        var reply = new TaskCompletionSource<AccountSetupResult>();
        _harness.Accounts.RespondToPassword(_ => reply.Task);

        await _harness.EnterAddressAsync("someone@example.com");
        _harness.TypePassword();
        Task submitting = Wizard.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(AccountWizardStep.Checking, Wizard.Step);
        Assert.True(Wizard.IsBusy);
        Assert.Equal(ServerCheckStatus.Checking, Wizard.IncomingCheck.Status);
        Assert.Equal(WizardResources.Text("ServerStatus_Checking"), Wizard.OutgoingCheck.StatusText);
        Assert.False(Wizard.BackCommand.CanExecute(null));

        reply.SetResult(FakeAccountUseCases.Added());
        await submitting;
        Assert.False(Wizard.IsBusy);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Each_server_reports_its_own_result_with_the_reason_and_advice(bool incomingFails)
    {
        var rejected = new MailError(MailErrorReason.CredentialRejected, "AUTHENTICATIONFAILED");
        _harness.Accounts.RespondToPassword(FakeAccountUseCases.CheckFailed(incomingFails ? rejected : null, incomingFails ? null : rejected));

        await _harness.SubmitManualAsync();

        Assert.Equal(AccountWizardStep.CheckResult, Wizard.Step);
        ServerCheckViewModel failed = incomingFails ? Wizard.IncomingCheck : Wizard.OutgoingCheck;
        ServerCheckViewModel passed = incomingFails ? Wizard.OutgoingCheck : Wizard.IncomingCheck;
        Assert.Equal(ServerCheckStatus.Failed, failed.Status);
        Assert.Equal(WizardResources.Text("ErrorReason_CredentialRejected"), failed.ReasonText);
        Assert.Equal(WizardResources.Text("ErrorAdvice_CredentialRejected"), failed.AdviceText);
        Assert.Null(failed.Certificate);
        Assert.Equal(ServerCheckStatus.Succeeded, passed.Status);
        Assert.Equal(WizardResources.Text("ServerStatus_Succeeded"), passed.StatusText);
        Assert.Null(passed.ReasonText);
        Assert.Equal(WizardResources.Format("ServerStatusAutomation", WizardResources.Text("IncomingServer"), Wizard.IncomingCheck.StatusText), Wizard.IncomingCheck.AutomationName);
        Assert.Empty(_harness.Added);
        Assert.True(Wizard.IsOpen);
    }

    [Fact]
    public async Task Both_servers_can_fail_for_different_reasons()
    {
        _harness.Accounts.RespondToPassword(FakeAccountUseCases.CheckFailed(
            new MailError(MailErrorReason.FolderMissing, "inbox"),
            new MailError(MailErrorReason.Unreachable)));

        await _harness.SubmitManualAsync();

        Assert.Equal(WizardResources.Text("ErrorReason_FolderMissing"), Wizard.IncomingCheck.ReasonText);
        Assert.Equal(WizardResources.Text("ErrorReason_Unreachable"), Wizard.OutgoingCheck.ReasonText);
        Assert.Equal(WizardResources.Text("ErrorAdvice_Unreachable"), Wizard.OutgoingCheck.AdviceText);
    }

    [Fact]
    public async Task An_untrusted_certificate_shows_its_subject_issuer_validity_and_fingerprint()
    {
        _harness.Accounts.RespondToPassword(FakeAccountUseCases.CheckFailed(Untrusted(), null));

        await _harness.SubmitManualAsync();

        CertificateDetails certificate = Assert.IsType<CertificateDetails>(Wizard.IncomingCheck.Certificate);
        Assert.Equal("CN=mail.example.net", certificate.Subject);
        Assert.Equal("CN=Example Test Root", certificate.Issuer);
        Assert.Equal(WizardResources.Format("CertificateValidityRange", "2026/1/1", "2027/7/1"), certificate.Validity);
        Assert.Equal("01:23:45:67:89:AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89:AB:CD:EF", certificate.Fingerprint);
        Assert.Equal(Sha256, certificate.Sha256);
        Assert.Equal(
            WizardResources.Text("CertificateProblem_NameMismatch") + WizardResources.Text("ListSeparator") + WizardResources.Text("CertificateProblem_ChainInvalid"),
            certificate.Problems);
        Assert.Equal(WizardResources.Text("ErrorReason_CertificateUntrusted"), Wizard.IncomingCheck.ReasonText);
        Assert.True(Wizard.IncomingCheck.TrustCertificateCommand.CanExecute(null));
        Assert.False(Wizard.OutgoingCheck.TrustCertificateCommand.CanExecute(null));
    }

    [Fact]
    public async Task Trusting_the_certificate_adds_the_account_again_with_its_fingerprint()
    {
        _harness.Accounts.RespondToPassword(FakeAccountUseCases.CheckFailed(Untrusted(), Untrusted()));
        _harness.Accounts.RespondToPassword(FakeAccountUseCases.CheckFailed(null, Untrusted()));
        await _harness.SubmitManualAsync();

        await Wizard.IncomingCheck.TrustCertificateCommand.ExecuteAsync(null);

        Assert.Equal(2, _harness.Accounts.PasswordAdds.Count);
        PasswordAccountRequest second = _harness.Accounts.PasswordAdds[1].Request;
        Assert.Equal(Sha256, second.IncomingPinnedCertificate);
        Assert.Null(second.OutgoingPinnedCertificate);
        Assert.Equal(WizardHarness.Password, _harness.Accounts.PasswordAdds[1].Password);
        Assert.Equal(ServerCheckStatus.Succeeded, Wizard.IncomingCheck.Status);

        await Wizard.OutgoingCheck.TrustCertificateCommand.ExecuteAsync(null);

        PasswordAccountRequest third = _harness.Accounts.PasswordAdds[2].Request;
        Assert.Equal(Sha256, third.IncomingPinnedCertificate);
        Assert.Equal(Sha256, third.OutgoingPinnedCertificate);
        Assert.False(Wizard.IsOpen);
        Assert.Single(_harness.Added);
    }

    [Fact]
    public async Task Changing_a_server_after_trusting_its_certificate_drops_the_fingerprint()
    {
        _harness.Accounts.RespondToPassword(FakeAccountUseCases.CheckFailed(Untrusted(), null));
        _harness.Accounts.RespondToPassword(FakeAccountUseCases.CheckFailed(null, new MailError(MailErrorReason.CredentialRejected)));
        await _harness.SubmitManualAsync();
        await Wizard.IncomingCheck.TrustCertificateCommand.ExecuteAsync(null);

        Wizard.EditSettingsCommand.Execute(null);
        Wizard.Incoming.Host = "imap.example.net";
        await Wizard.SubmitCommand.ExecuteAsync(null);

        PasswordAccountRequest last = _harness.Accounts.PasswordAdds[^1].Request;
        Assert.Equal("imap.example.net", last.Servers.Incoming.Host);
        Assert.Null(last.IncomingPinnedCertificate);
    }

    [Fact]
    public async Task After_a_failed_check_the_settings_can_be_changed_and_checked_again()
    {
        _harness.Accounts.RespondToPassword(FakeAccountUseCases.CheckFailed(new MailError(MailErrorReason.Unreachable), null));
        await _harness.SubmitManualAsync();

        Wizard.EditSettingsCommand.Execute(null);
        Assert.Equal(AccountWizardStep.ManualSettings, Wizard.Step);
        Assert.Equal("imap.example.com", Wizard.Incoming.Host);
        Wizard.Incoming.Host = "mail.example.org";
        Wizard.Incoming.PortText = "143";
        await Wizard.SubmitCommand.ExecuteAsync(null);

        PasswordAccountRequest retried = _harness.Accounts.PasswordAdds[1].Request;
        Assert.Equal("mail.example.org", retried.Servers.Incoming.Host);
        Assert.Equal(143, retried.Servers.Incoming.Port);
        Assert.Equal(ConnectionSecurity.StartTls, retried.Servers.Incoming.Security);
        Assert.False(Wizard.IsOpen);
    }

    [Fact]
    public async Task Check_again_repeats_the_check_with_the_same_settings_and_reads_the_password_again()
    {
        _harness.Accounts.RespondToPassword(FakeAccountUseCases.CheckFailed(null, new MailError(MailErrorReason.ServerUnavailable)));
        await _harness.SubmitManualAsync();
        Assert.Equal(WizardResources.Text("Retry"), Wizard.RetryText);

        await Wizard.RetryCommand.ExecuteAsync(null);

        Assert.Equal(2, _harness.Accounts.PasswordAdds.Count);
        Assert.Equal(_harness.Accounts.PasswordAdds[0].Request.Servers, _harness.Accounts.PasswordAdds[1].Request.Servers);
        Assert.Equal(2, _harness.PasswordInput.Reads);
    }

    [Fact]
    public async Task Going_back_to_the_address_keeps_the_edited_servers_until_the_address_changes()
    {
        await _harness.EnterAddressAsync("someone@example.com");
        Wizard.Incoming.Host = "mail.example.net";

        Wizard.BackCommand.Execute(null);
        Assert.Equal(AccountWizardStep.Address, Wizard.Step);
        await Wizard.NextCommand.ExecuteAsync(null);
        Assert.Equal("mail.example.net", Wizard.Incoming.Host);

        Wizard.BackCommand.Execute(null);
        await _harness.EnterAddressAsync("other@example.org");
        Assert.Equal("imap.example.org", Wizard.Incoming.Host);
    }

    [Theory]
    [InlineData(AccountSetupOutcome.Added, "CompletedAdded")]
    [InlineData(AccountSetupOutcome.Reconnected, "CompletedReconnected")]
    public async Task Adding_or_reconnecting_closes_the_wizard_and_reports_the_account(AccountSetupOutcome outcome, string messageKey)
    {
        _harness.Accounts.RespondToPassword(FakeAccountUseCases.Added(outcome));

        await _harness.SubmitManualAsync();

        Assert.False(Wizard.IsOpen);
        AccountAddedEventArgs added = Assert.Single(_harness.Added);
        Assert.Equal(FakeAccountUseCases.NewAccount, added.Account);
        Assert.Equal(outcome, added.Outcome);
        Assert.Equal(WizardResources.Format(messageKey, "someone@example.com"), added.Message);
        Assert.Null(Wizard.PasswordInput);
    }

    [Fact]
    public async Task Closing_while_checking_cancels_the_check_and_leaves_nothing_behind()
    {
        _harness.Accounts.RespondToPassword(async token =>
        {
            await Task.Delay(Timeout.Infinite, token).ContinueWith(_ => { }, TaskScheduler.Default);
            return new AccountSetupResult(AccountSetupOutcome.Cancelled);
        });
        await _harness.EnterAddressAsync("someone@example.com");
        _harness.TypePassword();
        Task submitting = Wizard.SubmitCommand.ExecuteAsync(null);

        Wizard.CloseCommand.Execute(null);
        await submitting;

        Assert.True(_harness.Accounts.PasswordAdds[0].Token.IsCancellationRequested);
        Assert.Empty(_harness.Added);
        Assert.False(Wizard.HasPassword);
    }

    [Fact]
    public async Task A_check_that_completes_after_closing_still_reports_the_added_account()
    {
        var reply = new TaskCompletionSource<AccountSetupResult>();
        _harness.Accounts.RespondToPassword(_ => reply.Task);
        await _harness.EnterAddressAsync("someone@example.com");
        _harness.TypePassword();
        Task submitting = Wizard.SubmitCommand.ExecuteAsync(null);

        Wizard.Close();
        reply.SetResult(FakeAccountUseCases.Added());
        await submitting;

        Assert.Single(_harness.Added);
    }

    [Fact]
    public async Task Reopening_starts_a_new_session()
    {
        await _harness.EnterAddressAsync("someone@example.com");
        Wizard.Close();

        Wizard.Open();

        Assert.Equal(AccountWizardStep.Address, Wizard.Step);
        Assert.Equal(string.Empty, Wizard.EmailAddress);
        Assert.Null(Wizard.ProviderOptions[0].Provider);
        Assert.Same(Wizard.ProviderOptions[0], Wizard.SelectedProvider);
    }

    [Fact]
    public async Task A_local_failure_to_save_the_password_is_explained_on_the_settings_step()
    {
        _harness.Accounts.RespondToPassword(_ => Task.FromException<AccountSetupResult>(new IOException("disk full")));

        await _harness.SubmitManualAsync();

        Assert.Equal(AccountWizardStep.ManualSettings, Wizard.Step);
        Assert.Equal(WizardResources.Text("LocalSaveFailed"), Wizard.ErrorText);
        Assert.Equal(WizardResources.Text("LocalSaveFailedAdvice"), Wizard.ErrorAdvice);
    }

    [Fact]
    public async Task The_password_is_not_kept_in_any_property_of_the_wizard()
    {
        _harness.Accounts.RespondToPassword(FakeAccountUseCases.CheckFailed(new MailError(MailErrorReason.CredentialRejected), null));

        await _harness.SubmitManualAsync();

        object[] owners = [Wizard, Wizard.Incoming, Wizard.Outgoing, Wizard.IncomingCheck, Wizard.OutgoingCheck];
        foreach (object owner in owners)
        {
            foreach (PropertyInfo property in owner.GetType().GetProperties().Where(property => property.PropertyType == typeof(string) && property.GetIndexParameters().Length == 0))
            {
                Assert.NotEqual(WizardHarness.Password, property.GetValue(owner) as string);
            }
        }

        Assert.DoesNotContain(
            typeof(AccountWizardViewModel).GetFields(BindingFlags.Instance | BindingFlags.NonPublic),
            field => field.Name.Contains("password", StringComparison.OrdinalIgnoreCase) && field.FieldType == typeof(string));
    }
}
