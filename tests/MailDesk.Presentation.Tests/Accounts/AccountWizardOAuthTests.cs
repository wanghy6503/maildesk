using MailDesk.Core.Accounts;
using MailDesk.Core.Accounts.Providers;
using MailDesk.Presentation.Accounts;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Accounts;

public sealed class AccountWizardOAuthTests : IDisposable
{
    private const string Sha256 = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";

    private static readonly Uri AuthorizationUri = new("https://accounts.google.com/o/oauth2/v2/auth?client_id=fictional-client.example.com&state=abc");

    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly WizardHarness _harness = new();

    private AccountWizardViewModel Wizard => _harness.Wizard;

    public void Dispose() => _culture.Dispose();

    private async Task ReachSignInAsync(string address = "someone@gmail.com")
    {
        _harness.Clients.Registered[OAuthProvider.Google] = FakeOAuthClientRegistry.Google;
        _harness.Clients.Registered[OAuthProvider.Microsoft] = FakeOAuthClientRegistry.Microsoft;
        await _harness.EnterAddressAsync(address);
        Assert.Equal(AccountWizardStep.OAuthSignIn, Wizard.Step);
    }

    /// <summary>回應會先回報授權已開始，再等到被取消才結束，像使用者一直沒有在瀏覽器完成登入。</summary>
    private void WaitForCancellation(bool browserOpened, TaskCompletionSource? started = null) =>
        _harness.Accounts.RespondToOAuth(async (authorizationStarted, token) =>
        {
            authorizationStarted?.Invoke(new OAuthAuthorizationStarted(AuthorizationUri, browserOpened));
            started?.SetResult();
            await Task.Delay(Timeout.Infinite, token).ContinueWith(_ => { }, TaskScheduler.Default);
            return new AccountSetupResult(AccountSetupOutcome.Cancelled) { OAuthSignIn = OAuthSignInResult.Cancelled() };
        });

    [Fact]
    public async Task Without_an_imported_client_the_import_guidance_is_shown_for_Google()
    {
        await _harness.EnterAddressAsync("someone@gmail.com");

        Assert.Equal(AccountWizardStep.OAuthClientImport, Wizard.Step);
        Assert.True(Wizard.IsGoogleImport);
        Assert.False(Wizard.IsMicrosoftImport);
        Assert.Equal(WizardResources.Text("ImportIntro_Google"), Wizard.ImportIntro);
        Assert.Equal(WizardResources.Text("ImportSteps_Google"), Wizard.ImportSteps);
        Assert.Equal(WizardResources.Text("OpenConsole_Google"), Wizard.OpenConsoleText);

        Wizard.OpenConsoleCommand.Execute(null);
        Uri console = Assert.Single(_harness.Platform.Opened);
        Assert.Equal(Uri.UriSchemeHttps, console.Scheme);
    }

    [Fact]
    public async Task Importing_the_Google_client_file_reads_its_content_and_continues_to_sign_in()
    {
        _harness.Platform.PickedFile = () => """{"installed":{"client_id":"fictional-client.example.com"}}""";
        await _harness.EnterAddressAsync("someone@gmail.com");

        await Wizard.ImportClientFileCommand.ExecuteAsync(null);

        Assert.Equal("""{"installed":{"client_id":"fictional-client.example.com"}}""", Assert.Single(_harness.Clients.GoogleImports));
        Assert.Equal(AccountWizardStep.OAuthSignIn, Wizard.Step);
        Assert.Null(Wizard.ErrorText);
    }

    [Fact]
    public async Task Cancelling_the_file_choice_changes_nothing()
    {
        await _harness.EnterAddressAsync("someone@gmail.com");

        await Wizard.ImportClientFileCommand.ExecuteAsync(null);

        Assert.Empty(_harness.Clients.GoogleImports);
        Assert.Equal(AccountWizardStep.OAuthClientImport, Wizard.Step);
        Assert.Null(Wizard.ErrorText);
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_is_explained()
    {
        _harness.Platform.PickedFile = () => throw new IOException("locked");
        await _harness.EnterAddressAsync("someone@gmail.com");

        await Wizard.ImportClientFileCommand.ExecuteAsync(null);

        Assert.Equal(WizardResources.Text("ImportFileUnreadable"), Wizard.ErrorText);
        Assert.Empty(_harness.Clients.GoogleImports);
    }

    public static TheoryData<OAuthClientImportProblem> ImportProblems() => [.. Enum.GetValues<OAuthClientImportProblem>()];

    [Theory]
    [MemberData(nameof(ImportProblems))]
    public async Task Each_reason_a_client_is_rejected_is_explained_and_the_import_step_stays(OAuthClientImportProblem problem)
    {
        _harness.Platform.PickedFile = () => "{}";
        _harness.Clients.NextImport = OAuthClientImportResult.Rejected(problem);
        await _harness.EnterAddressAsync("someone@gmail.com");

        await Wizard.ImportClientFileCommand.ExecuteAsync(null);

        Assert.Equal(AccountWizardStep.OAuthClientImport, Wizard.Step);
        Assert.Equal(WizardResources.Text("ImportProblem_" + problem), Wizard.ErrorText);
    }

    [Fact]
    public async Task A_Microsoft_client_is_imported_from_its_application_id_and_tenant()
    {
        await _harness.EnterAddressAsync("someone@outlook.com");
        Assert.True(Wizard.IsMicrosoftImport);
        Assert.Equal(WizardResources.Text("ImportSteps_Microsoft"), Wizard.ImportSteps);
        Assert.False(Wizard.ImportMicrosoftClientCommand.CanExecute(null));

        Wizard.MicrosoftClientId = " 00000000-0000-4000-8000-0000000000aa ";
        Wizard.MicrosoftTenant = "contoso.example.com";
        await Wizard.ImportMicrosoftClientCommand.ExecuteAsync(null);

        Assert.Equal((" 00000000-0000-4000-8000-0000000000aa ", "contoso.example.com"), Assert.Single(_harness.Clients.MicrosoftImports));
        Assert.Equal(AccountWizardStep.OAuthSignIn, Wizard.Step);
    }

    [Fact]
    public async Task Signing_in_waits_for_the_browser_and_cancelling_returns_to_the_sign_in_step_without_an_account()
    {
        await ReachSignInAsync();
        var started = new TaskCompletionSource();
        WaitForCancellation(browserOpened: true, started);

        Task signingIn = Wizard.SignInCommand.ExecuteAsync(null);
        await started.Task;

        Assert.Equal(AccountWizardStep.OAuthWaiting, Wizard.Step);
        Assert.Equal(WizardResources.Text("Step_OAuthWaiting"), Wizard.StepTitle);
        Assert.Equal(WizardResources.Format("WaitingBrowserOpened", "Google"), Wizard.WaitingText);
        Assert.False(Wizard.BrowserFailedToOpen);
        Assert.True(Wizard.CancelSignInCommand.CanExecute(null));

        Wizard.CancelSignInCommand.Execute(null);
        await signingIn;

        Assert.True(_harness.Accounts.OAuthAdds[0].Token.IsCancellationRequested);
        Assert.Equal(AccountWizardStep.OAuthSignIn, Wizard.Step);
        Assert.Null(Wizard.ErrorText);
        Assert.True(Wizard.IsOpen);
        Assert.Empty(_harness.Added);
    }

    [Fact]
    public async Task When_the_browser_does_not_open_the_sign_in_address_can_be_copied()
    {
        await ReachSignInAsync();
        var started = new TaskCompletionSource();
        WaitForCancellation(browserOpened: false, started);
        Task signingIn = Wizard.SignInCommand.ExecuteAsync(null);
        await started.Task;

        Assert.True(Wizard.BrowserFailedToOpen);
        Assert.Equal(WizardResources.Text("WaitingBrowserNotOpened"), Wizard.WaitingText);
        Wizard.CopySignInAddressCommand.Execute(null);

        Assert.Equal(AuthorizationUri.AbsoluteUri, Assert.Single(_harness.Platform.Copied));
        Assert.Equal(WizardResources.Text("SignInAddressCopied"), Wizard.CopyStatus);

        Wizard.CancelSignInCommand.Execute(null);
        await signingIn;
        Assert.False(Wizard.CopySignInAddressCommand.CanExecute(null));
    }

    [Fact]
    public async Task Closing_the_wizard_while_waiting_cancels_the_sign_in()
    {
        await ReachSignInAsync();
        var started = new TaskCompletionSource();
        WaitForCancellation(browserOpened: true, started);
        Task signingIn = Wizard.SignInCommand.ExecuteAsync(null);
        await started.Task;

        Wizard.CloseCommand.Execute(null);
        await signingIn;

        Assert.True(_harness.Accounts.OAuthAdds[0].Token.IsCancellationRequested);
        Assert.Empty(_harness.Added);
    }

    [Fact]
    public async Task A_denied_sign_in_is_explained_on_the_sign_in_step()
    {
        await ReachSignInAsync();
        _harness.Accounts.RespondToOAuth(new AccountSetupResult(AccountSetupOutcome.OAuthSignInFailed)
        {
            OAuthSignIn = OAuthSignInResult.Failed(new MailError(MailErrorReason.AuthorizationDenied, "access_denied")),
        });

        await Wizard.SignInCommand.ExecuteAsync(null);

        Assert.Equal(AccountWizardStep.OAuthSignIn, Wizard.Step);
        Assert.Equal(WizardResources.Text("ErrorReason_AuthorizationDenied"), Wizard.ErrorText);
        Assert.Equal(WizardResources.Text("ErrorAdvice_AuthorizationDenied"), Wizard.ErrorAdvice);
    }

    [Theory]
    [InlineData(0, "SignInTimedOut")]
    [InlineData(2, "SignInStaleResponse")]
    public async Task A_sign_in_that_times_out_is_explained(int rejectedRedirects, string key)
    {
        await ReachSignInAsync();
        _harness.Accounts.RespondToOAuth(new AccountSetupResult(AccountSetupOutcome.OAuthSignInFailed) { OAuthSignIn = OAuthSignInResult.TimedOut(rejectedRedirects) });

        await Wizard.SignInCommand.ExecuteAsync(null);

        Assert.Equal(WizardResources.Text(key), Wizard.ErrorText);
    }

    [Fact]
    public async Task A_client_that_can_no_longer_be_used_sends_the_user_back_to_import_it()
    {
        await ReachSignInAsync();
        _harness.Accounts.RespondToOAuth(new AccountSetupResult(AccountSetupOutcome.OAuthClientUnavailable) { Error = new MailError(MailErrorReason.SecretUndecryptable) });

        await Wizard.SignInCommand.ExecuteAsync(null);

        Assert.Equal(AccountWizardStep.OAuthClientImport, Wizard.Step);
        Assert.Equal(WizardResources.Text("ClientUnavailable"), Wizard.ErrorText);
    }

    [Fact]
    public async Task A_failed_check_after_signing_in_shows_both_servers_and_trusting_signs_in_again_with_the_fingerprint()
    {
        await ReachSignInAsync();
        var certificate = new ServerCertificateInfo("CN=imap.example.net", "CN=Proxy", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddYears(60), Sha256, CertificateProblems.ChainInvalid);
        _harness.Accounts.RespondToOAuth(FakeAccountUseCases.CheckFailed(new MailError(MailErrorReason.CertificateUntrusted) { Certificate = certificate }, null));
        await Wizard.SignInCommand.ExecuteAsync(null);
        Assert.Equal(AccountWizardStep.CheckResult, Wizard.Step);
        Assert.Equal(WizardResources.Text("RetrySignIn"), Wizard.RetryText);

        await Wizard.IncomingCheck.TrustCertificateCommand.ExecuteAsync(null);

        OAuthAccountRequest retried = _harness.Accounts.OAuthAdds[1].Request;
        Assert.Same(MailProviders.Google, retried.Provider);
        Assert.Equal(Sha256, retried.IncomingPinnedCertificate);
        AccountAddedEventArgs added = Assert.Single(_harness.Added);
        Assert.Equal(WizardResources.Format("CompletedAdded", "someone@gmail.com"), added.Message);
    }

    [Fact]
    public async Task The_display_name_is_passed_with_the_provider()
    {
        Wizard.DisplayName = " 工作 ";
        await ReachSignInAsync("someone@hotmail.com");

        await Wizard.SignInCommand.ExecuteAsync(null);

        OAuthAccountRequest request = Assert.Single(_harness.Accounts.OAuthAdds).Request;
        Assert.Same(MailProviders.Microsoft, request.Provider);
        Assert.Equal("工作", request.DisplayName);
    }

    [Fact]
    public async Task The_wizard_can_go_back_from_sign_in_to_change_the_client()
    {
        await ReachSignInAsync();

        Wizard.ChangeClientCommand.Execute(null);

        Assert.Equal(AccountWizardStep.OAuthClientImport, Wizard.Step);
    }
}
