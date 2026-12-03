using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Tests.OAuth;

namespace MailDesk.Infrastructure.Tests.Accounts;

public sealed class MailCredentialSourceTests : IAsyncDisposable
{
    private readonly OAuthHarness _harness = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _harness.DisposeAsync();

    [Fact]
    public async Task Password_comes_from_the_referenced_secret_with_each_server_user_name()
    {
        SecretId incoming = _harness.Secrets.Create("incoming-fictional-password");
        SecretId outgoing = _harness.Secrets.Create("outgoing-fictional-password");
        AccountConnectionSettings settings = PasswordSettings(incoming, outgoing);

        PasswordCredential imap = Assert.IsType<PasswordCredential>(await _harness.Credentials.GetAsync(settings, MailService.Incoming, Cancellation));
        PasswordCredential smtp = Assert.IsType<PasswordCredential>(await _harness.Credentials.GetAsync(settings, MailService.Outgoing, Cancellation));

        Assert.Equal(("imap-user@example.com", "incoming-fictional-password"), (imap.UserName, imap.Password));
        Assert.Equal(("smtp-user@example.com", "outgoing-fictional-password"), (smtp.UserName, smtp.Password));
        Assert.Equal(nameof(PasswordCredential), imap.ToString());
    }

    [Theory]
    [InlineData(false, MailErrorReason.SecretMissing)]
    [InlineData(true, MailErrorReason.SecretUndecryptable)]
    public async Task Unreadable_password_is_reported_by_its_reason(bool undecryptable, MailErrorReason reason)
    {
        SecretId password = _harness.Secrets.Create("fictional-password");
        if (undecryptable)
        {
            _harness.Secrets.MakeUndecryptable(password);
        }
        else
        {
            _harness.Secrets.Delete(password);
        }

        MailError error = await _harness.FailureOfAsync(() => _harness.Credentials.GetAsync(PasswordSettings(password, password), MailService.Incoming, Cancellation).AsTask());

        Assert.Equal(reason, error.Reason);
        Assert.Equal("password", error.Diagnostic);
    }

    [Fact]
    public async Task Incoming_and_outgoing_share_one_cached_access_token_with_their_own_user_names()
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Microsoft);
        AccountConnectionSettings settings = OAuthHarness.OAuthSettings(_harness.MicrosoftClient, refreshToken);

        AccessTokenCredential imap = Assert.IsType<AccessTokenCredential>(await _harness.Credentials.GetAsync(settings, MailService.Incoming, Cancellation));
        AccessTokenCredential smtp = Assert.IsType<AccessTokenCredential>(await _harness.Credentials.GetAsync(settings, MailService.Outgoing, Cancellation));

        Assert.Equal(_harness.Microsoft.LastAccessToken, imap.AccessToken);
        Assert.Equal(imap.AccessToken, smtp.AccessToken);
        Assert.Equal(imap.ExpiresAt, smtp.ExpiresAt);
        Assert.Equal("imap-user@example.com", imap.UserName);
        Assert.Equal("smtp-user@example.com", smtp.UserName);
        Assert.Single(_harness.Microsoft.TokenRequests);
        Assert.Equal(nameof(AccessTokenCredential), imap.ToString());
    }

    [Fact]
    public async Task Rejected_access_token_is_refreshed_on_the_next_request_and_rejected_password_changes_nothing()
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Google);
        AccountConnectionSettings settings = OAuthHarness.OAuthSettings(_harness.GoogleClient, refreshToken);
        MailCredential first = await _harness.Credentials.GetAsync(settings, MailService.Incoming, Cancellation);

        _harness.Credentials.Reject(settings, MailService.Outgoing, first);
        AccessTokenCredential second = Assert.IsType<AccessTokenCredential>(await _harness.Credentials.GetAsync(settings, MailService.Incoming, Cancellation));

        Assert.NotEqual(((AccessTokenCredential)first).AccessToken, second.AccessToken);
        Assert.Equal(2, _harness.Google.TokenRequests.Count);

        SecretId password = _harness.Secrets.Create("fictional-password");
        AccountConnectionSettings passwordSettings = PasswordSettings(password, password);
        _harness.Credentials.Reject(passwordSettings, MailService.Incoming, await _harness.Credentials.GetAsync(passwordSettings, MailService.Incoming, Cancellation));
        Assert.Equal("fictional-password", _harness.Secrets.ValueOf(password));
    }

    [Fact]
    public async Task Account_client_secret_that_cannot_be_read_is_reported_as_a_secret_problem()
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Google);
        _harness.Secrets.MakeUndecryptable(_harness.GoogleClient.ClientSecret!.Value);

        MailError error = await _harness.FailureOfAsync(
            () => _harness.Credentials.GetAsync(OAuthHarness.OAuthSettings(_harness.GoogleClient, refreshToken), MailService.Incoming, Cancellation).AsTask());

        Assert.Equal(MailErrorReason.SecretUndecryptable, error.Reason);
        Assert.Equal("client-secret", error.Diagnostic);
        Assert.Empty(_harness.Google.TokenRequests);
    }

    [Fact]
    public async Task Revoked_authorization_reaches_the_caller_as_authorization_revoked()
    {
        SecretId refreshToken = _harness.ProvisionRefreshToken(_harness.Google);
        _harness.Google.RevokeRefreshToken();

        MailError error = await _harness.FailureOfAsync(
            () => _harness.Credentials.GetAsync(OAuthHarness.OAuthSettings(_harness.GoogleClient, refreshToken), MailService.Outgoing, Cancellation).AsTask());

        Assert.Equal(MailErrorReason.AuthorizationRevoked, error.Reason);
    }

    private static AccountConnectionSettings PasswordSettings(SecretId incoming, SecretId outgoing) =>
        new(
            new ServerSettings("imap.example.com", 993, ConnectionSecurity.SslOnConnect, "imap-user@example.com", AuthenticationMethod.Password, incoming),
            new ServerSettings("smtp.example.com", 587, ConnectionSecurity.StartTls, "smtp-user@example.com", AuthenticationMethod.Password, outgoing));
}
