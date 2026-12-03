using System.Text.Json;
using MailDesk.Core.Accounts;

namespace MailDesk.Core.Tests.Accounts;

public sealed class MailErrorTests
{
    [Fact]
    public void Every_reason_belongs_to_a_category()
    {
        foreach (MailErrorReason reason in Enum.GetValues<MailErrorReason>())
        {
            Assert.True(Enum.IsDefined(new MailError(reason).Category), reason.ToString());
        }
    }

    [Theory]
    [InlineData(MailErrorReason.CredentialRejected, MailErrorCategory.Authentication)]
    [InlineData(MailErrorReason.AuthorizationRevoked, MailErrorCategory.Authentication)]
    [InlineData(MailErrorReason.SecretUndecryptable, MailErrorCategory.Authentication)]
    [InlineData(MailErrorReason.CertificateUntrusted, MailErrorCategory.Authentication)]
    [InlineData(MailErrorReason.ConnectionLost, MailErrorCategory.Network)]
    [InlineData(MailErrorReason.TimedOut, MailErrorCategory.Network)]
    [InlineData(MailErrorReason.ProtocolDisabled, MailErrorCategory.Policy)]
    [InlineData(MailErrorReason.AuthorizationDenied, MailErrorCategory.Policy)]
    [InlineData(MailErrorReason.ScopeNotGranted, MailErrorCategory.Policy)]
    [InlineData(MailErrorReason.TooManyConnections, MailErrorCategory.Server)]
    [InlineData(MailErrorReason.CommandRejected, MailErrorCategory.Protocol)]
    [InlineData(MailErrorReason.FolderMissing, MailErrorCategory.Data)]
    public void Category_follows_the_classification_table(MailErrorReason reason, MailErrorCategory category)
    {
        Assert.Equal(category, new MailError(reason).Category);
    }

    [Fact]
    public void Undefined_reason_has_no_category()
    {
        Assert.Throws<InvalidOperationException>(() => new MailError((MailErrorReason)999).Category);
    }

    [Fact]
    public void Exception_carries_the_error_and_describes_it_only_by_category_reason_and_diagnostic_code()
    {
        var error = new MailError(MailErrorReason.AuthorizationRevoked, "invalid_grant");
        var inner = new InvalidOperationException("token endpoint said no");

        var exception = new MailErrorException(error, inner);

        Assert.Same(error, exception.Error);
        Assert.Same(inner, exception.InnerException);
        Assert.Equal("Authentication/AuthorizationRevoked (invalid_grant)", exception.Message);
        Assert.Equal("Network/Unreachable", new MailError(MailErrorReason.Unreachable).ToString());
    }

    [Fact]
    public void Untrusted_certificate_error_carries_the_certificate_for_review()
    {
        var certificate = new ServerCertificateInfo(
            "CN=imap.example.com",
            "CN=Example Root",
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new string('a', 64),
            CertificateProblems.ChainInvalid | CertificateProblems.NameMismatch);

        var error = new MailError(MailErrorReason.CertificateUntrusted) { Certificate = certificate };

        Assert.Same(certificate, error.Certificate);
        Assert.Equal(MailErrorCategory.Authentication, error.Category);
    }

    [Fact]
    public void Credentials_never_show_their_secret_in_text_or_json()
    {
        MailCredential[] credentials =
        [
            new PasswordCredential("user@example.com", "correct horse battery staple"),
            new AccessTokenCredential("user@example.com", "ya29.secret-access-token", DateTimeOffset.UnixEpoch),
        ];

        foreach (MailCredential credential in credentials)
        {
            string text = credential + " " + JsonSerializer.Serialize<object>(credential);

            Assert.DoesNotContain("correct horse", text, StringComparison.Ordinal);
            Assert.DoesNotContain("secret-access-token", text, StringComparison.Ordinal);
            Assert.Equal("user@example.com", credential.UserName);
        }
    }

    [Fact]
    public void Credentials_need_a_user_name_and_a_secret()
    {
        Assert.ThrowsAny<ArgumentException>(() => new PasswordCredential(" ", "password"));
        Assert.ThrowsAny<ArgumentException>(() => new PasswordCredential("user@example.com", string.Empty));
        Assert.ThrowsAny<ArgumentException>(() => new AccessTokenCredential("user@example.com", string.Empty, DateTimeOffset.UnixEpoch));
    }
}
