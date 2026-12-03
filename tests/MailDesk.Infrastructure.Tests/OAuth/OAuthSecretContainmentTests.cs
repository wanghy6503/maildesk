using MailDesk.Core.Accounts;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Tests.OAuth;

/// <summary>
/// 每個 OAuth 測試類別都在結束時以 <see cref="OAuthHarness.AssertNoSecretsLeaked"/> 檢查日誌、例外與結果的文字。
/// 這裡確認那個檢查真的看得到每一種機密，而且真的會發現外洩。
/// </summary>
public sealed class OAuthSecretContainmentTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Audit_covers_every_kind_of_secret_of_a_full_flow_and_none_of_them_leaks()
    {
        await using var harness = new OAuthHarness();
        harness.Google.RotateRefreshTokens = true;

        SignInRun run = await harness.SignInAsync(harness.GoogleClient, null, Cancellation);
        SecretId refreshToken = run.Result.RefreshToken!.Value;
        AccountConnectionSettings settings = OAuthHarness.OAuthSettings(harness.GoogleClient, refreshToken);
        MailCredential credential = await harness.Credentials.GetAsync(settings, MailService.Incoming, Cancellation);
        harness.Credentials.Reject(settings, MailService.Incoming, credential);
        harness.Observe(await harness.Credentials.GetAsync(settings, MailService.Incoming, Cancellation));
        harness.Observe(await harness.Authorizer.RevokeAsync(harness.GoogleClient, refreshToken, Cancellation));
        harness.Observe(credential);

        IReadOnlyDictionary<string, string> exchange = harness.Google.TokenRequests[0];
        IReadOnlyList<string> sensitive = harness.SensitiveValues;
        Assert.Contains(exchange["code"], sensitive);
        Assert.Contains(exchange["code_verifier"], sensitive);
        Assert.Contains(exchange["client_secret"], sensitive);
        Assert.Contains(sensitive, value => value.StartsWith("access-", StringComparison.Ordinal));
        Assert.True(sensitive.Count(value => value.StartsWith("refresh-", StringComparison.Ordinal)) >= 2, "The rotated refresh tokens are audited.");
        Assert.NotEmpty(harness.Log.Entries);
        harness.AssertNoSecretsLeaked();
    }

    [Fact]
    public async Task Audit_detects_a_secret_written_to_the_log()
    {
        var harness = new OAuthHarness();
        try
        {
            await harness.Tokens.GetAccessTokenAsync(harness.GoogleClient, harness.ProvisionRefreshToken(harness.Google), Cancellation);
            ILogger logger = harness.Log.For<OAuthSecretContainmentTests>();
#pragma warning disable CA1848, CA2254 // 故意以一般的日誌方法寫出機密，確認檢查會發現
            logger.LogInformation("Leaked " + harness.Google.LastAccessToken);
#pragma warning restore CA1848, CA2254

            Assert.ThrowsAny<Exception>(harness.AssertNoSecretsLeaked);
        }
        finally
        {
            harness.Http.Dispose();
        }
    }
}
