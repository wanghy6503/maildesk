using MailDesk.Infrastructure.Logging;

namespace MailDesk.Infrastructure.Tests.Logging;

public sealed class SensitiveDataRedactorTests
{
    [Theory]
    [InlineData("password=hunter2-secret", "hunter2-secret")]
    [InlineData("Password: hunter2-secret", "hunter2-secret")]
    [InlineData("pwd = hunter2-secret;", "hunter2-secret")]
    [InlineData(@"{""refresh_token"":""1//0gAbCdEfGh"",""scope"":""mail""}", "1//0gAbCdEfGh")]
    [InlineData(@"{""access_token"": ""ya29.a0AfH6SMBx"", ""expires_in"": 3599}", "ya29.a0AfH6SMBx")]
    [InlineData("grant_type=refresh_token&client_secret=GOCSPX-abc123&client_id=42", "GOCSPX-abc123")]
    [InlineData("X-Api-Key: sk-live-0123456789", "sk-live-0123456789")]
    [InlineData("apikey=sk-live-0123456789", "sk-live-0123456789")]
    [InlineData("code_verifier=dBjftJeZ4CVP-mB92K27uhbUJU1p1r", "dBjftJeZ4CVP-mB92K27uhbUJU1p1r")]
    public void Named_secret_values_are_masked(string text, string secret)
    {
        string redacted = SensitiveDataRedactor.Redact(text);

        Assert.DoesNotContain(secret, redacted, StringComparison.Ordinal);
        Assert.Contains(SensitiveDataRedactor.Mask, redacted, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Authorization: Bearer ya29.a0AfH6SMBxQ_long_token", "ya29.a0AfH6SMBxQ_long_token")]
    [InlineData("sent header 'Authorization: Basic dXNlcjpwYXNzd29yZA=='", "dXNlcjpwYXNzd29yZA==")]
    [InlineData("retrying with bearer abcdefghijklmnop", "abcdefghijklmnop")]
    public void Authorization_credentials_are_masked(string text, string secret)
    {
        string redacted = SensitiveDataRedactor.Redact(text);

        Assert.DoesNotContain(secret, redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void Authorization_code_and_state_in_a_redirect_address_are_masked()
    {
        string redacted = SensitiveDataRedactor.Redact("GET http://127.0.0.1:51234/?state=af0ifjsldkj&code=4/0AX4XfWh-example&scope=mail HTTP/1.1");

        Assert.DoesNotContain("4/0AX4XfWh-example", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("af0ifjsldkj", redacted, StringComparison.Ordinal);
        Assert.Contains("scope=mail", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void Json_web_tokens_are_masked_wherever_they_appear()
    {
        const string Token = "eyJhbGciOiJSUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.SflKxwRJSMeKKF2QT4fwpMeJf36POk6yJV";

        string redacted = SensitiveDataRedactor.Redact($"server replied with {Token} and closed");

        Assert.Equal($"server replied with {SensitiveDataRedactor.Mask} and closed", redacted);
    }

    [Theory]
    [InlineData("Login failed for yichun.lin@example.com", "Login failed for ***@example.com")]
    [InlineData("<a.b+tag@mail.example.org>", "<***@mail.example.org>")]
    public void Email_addresses_keep_only_their_domain(string text, string expected)
    {
        Assert.Equal(expected, SensitiveDataRedactor.Redact(text));
    }

    [Fact]
    public void User_profile_directory_is_replaced_so_the_sign_in_name_does_not_appear()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string path = Path.Combine(profile, "AppData", "Local", "MailDesk", "logs");

        string redacted = SensitiveDataRedactor.Redact($"Opening {path}");

        Assert.Equal(@"Opening %USERPROFILE%\AppData\Local\MailDesk\logs", redacted);
    }

    [Theory]
    [InlineData("Sync finished in 420 ms for account 7 (folder INBOX, 12 new)")]
    [InlineData("Process exited with code 2")]
    [InlineData("HTTP status code: 503, error code=E_TIMEOUT")]
    [InlineData("The token bucket allows 5 requests per second")]
    [InlineData("")]
    public void Ordinary_diagnostics_are_left_unchanged(string text)
    {
        Assert.Equal(text, SensitiveDataRedactor.Redact(text));
    }

    [Fact]
    public void Redacting_twice_gives_the_same_result()
    {
        string once = SensitiveDataRedactor.Redact("password=hunter2 token: abc123 user a@example.com");

        Assert.Equal(once, SensitiveDataRedactor.Redact(once));
    }
}
