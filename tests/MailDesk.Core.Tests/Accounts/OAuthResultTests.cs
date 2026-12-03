using MailDesk.Core.Accounts;

namespace MailDesk.Core.Tests.Accounts;

public sealed class OAuthResultTests
{
    private static readonly SecretId RefreshToken = SecretId.Parse("0123456789abcdef0123456789abcdef");

    [Fact]
    public void Only_a_successful_sign_in_carries_a_refresh_token()
    {
        OAuthSignInResult success = OAuthSignInResult.Success(RefreshToken, "user@example.com", rejectedRedirects: 2);

        Assert.True(success.Succeeded);
        Assert.Equal(OAuthSignInOutcome.Succeeded, success.Outcome);
        Assert.Equal(RefreshToken, success.RefreshToken);
        Assert.Equal("user@example.com", success.Address);
        Assert.Null(success.Error);
        Assert.Equal(2, success.RejectedRedirects);

        foreach (OAuthSignInResult other in new[]
        {
            OAuthSignInResult.Cancelled(),
            OAuthSignInResult.TimedOut(1),
            OAuthSignInResult.WrongAccount("other@example.com"),
            OAuthSignInResult.Failed(new MailError(MailErrorReason.AuthorizationDenied, "authorize; error=access_denied")),
        })
        {
            Assert.False(other.Succeeded);
            Assert.Null(other.RefreshToken);
        }
    }

    [Fact]
    public void Wrong_account_carries_the_address_that_signed_in_and_failure_carries_the_error()
    {
        var error = new MailError(MailErrorReason.ScopeNotGranted, "mail-scope");

        Assert.Equal("other@example.com", OAuthSignInResult.WrongAccount("other@example.com").Address);
        Assert.Same(error, OAuthSignInResult.Failed(error).Error);
        Assert.Equal(OAuthSignInOutcome.Failed, OAuthSignInResult.Failed(error).Outcome);
    }

    [Fact]
    public void Description_omits_the_address()
    {
        Assert.Equal("Succeeded", OAuthSignInResult.Success(RefreshToken, "user@example.com").ToString());
        Assert.Equal("WrongAccount", OAuthSignInResult.WrongAccount("other@example.com").ToString());
        Assert.Equal("Failed Policy/AuthorizationDenied", OAuthSignInResult.Failed(new MailError(MailErrorReason.AuthorizationDenied)).ToString());
        Assert.DoesNotContain(
            "client",
            new OAuthAuthorizationStarted(new Uri("https://accounts.example.com/authorize?client_id=client"), BrowserOpened: false).ToString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Invalid_results_cannot_be_created()
    {
        Assert.Throws<ArgumentException>(() => OAuthSignInResult.Success(default, "user@example.com"));
        Assert.Throws<ArgumentException>(() => OAuthSignInResult.Success(RefreshToken, " "));
        Assert.Throws<ArgumentOutOfRangeException>(() => OAuthSignInResult.Cancelled(-1));
        Assert.Throws<ArgumentNullException>(() => OAuthSignInResult.Failed(null!));
        Assert.Throws<ArgumentNullException>(() => OAuthRevocationResult.Failed(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => OAuthClientImportResult.Rejected((OAuthClientImportProblem)99));
    }

    [Fact]
    public void Revocation_and_import_results_report_their_outcome()
    {
        var registration = new OAuthClientRegistration(OAuthProvider.Microsoft, "00000000-0000-4000-8000-000000000001", null, null);

        Assert.Equal(OAuthRevocationOutcome.Revoked, OAuthRevocationResult.Revoked.Outcome);
        Assert.Equal(OAuthRevocationOutcome.NotSupported, OAuthRevocationResult.NotSupported.Outcome);
        Assert.Equal(MailErrorReason.Unreachable, OAuthRevocationResult.Failed(new MailError(MailErrorReason.Unreachable)).Error!.Reason);
        Assert.True(OAuthClientImportResult.Imported(registration).Succeeded);
        Assert.Same(registration, OAuthClientImportResult.Imported(registration).Registration);
        Assert.Equal(OAuthClientImportProblem.NotDesktopClient, OAuthClientImportResult.Rejected(OAuthClientImportProblem.NotDesktopClient).Problem);
        Assert.False(OAuthClientImportResult.Rejected(OAuthClientImportProblem.NotDesktopClient).Succeeded);
    }
}
