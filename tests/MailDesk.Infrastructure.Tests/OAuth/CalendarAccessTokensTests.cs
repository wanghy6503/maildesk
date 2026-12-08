using System.Net;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Dav;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Infrastructure.Tests.Contacts.Sync;

namespace MailDesk.Infrastructure.Tests.OAuth;

public sealed class CalendarAccessTokensTests : IAsyncDisposable
{
    private const string GoogleCalendar = "https://www.googleapis.com/auth/calendar";

    private static readonly AccountId Account = new(1);

    private readonly OAuthHarness _h = new();
    private readonly FixedAccountSettings _settings = new();
    private readonly MemoryScopeGrants _grants = new();
    private readonly CalendarAccessTokens _tokens;
    private readonly SecretId _refresh;

    public CalendarAccessTokensTests()
    {
        _refresh = _h.ProvisionRefreshToken(_h.Google);
        _settings.Result = AccountSettingsReadResult.Loaded(OAuthHarness.OAuthSettings(_h.GoogleClient, _refresh));
        _tokens = new CalendarAccessTokens(_settings, new OAuthAccessTokens(_h.Tokens), _grants);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _h.DisposeAsync();

    [Fact]
    public async Task Without_a_saved_calendar_grant_there_is_no_token_and_no_request()
    {
        Assert.Null(await _tokens.GetAsync(Account, Token));
        Assert.Empty(_h.Google.TokenRequests);
    }

    [Fact]
    public async Task A_granted_calendar_scope_gives_a_calendar_token_cached_apart_from_mail()
    {
        _grants.Saved[OAuthScopeKind.Calendar] = [GoogleCalendar];
        _h.Google.Grant(GoogleCalendar);

        string? token = await _tokens.GetAsync(Account, Token);
        OAuthAccessToken mail = await _h.Tokens.GetAccessTokenAsync(_h.GoogleClient, _refresh, Token);

        Assert.NotNull(token);
        Assert.NotEqual(token, mail.Value);
        Assert.Equal(token, await _tokens.GetAsync(Account, Token));

        _tokens.Reject(Account, token);
        Assert.NotEqual(token, await _tokens.GetAsync(Account, Token));
    }

    [Fact]
    public async Task A_grant_the_server_no_longer_has_is_reported_as_not_granted()
    {
        _grants.Saved[OAuthScopeKind.Calendar] = [GoogleCalendar];

        Assert.Null(await _tokens.GetAsync(Account, Token));
    }

    [Fact]
    public async Task A_server_outage_becomes_a_temporary_DAV_failure()
    {
        _grants.Saved[OAuthScopeKind.Calendar] = [GoogleCalendar];
        _h.Google.InjectResponse(HttpStatusCode.ServiceUnavailable, """{"error":"temporarily_unavailable"}""");

        DavException failure = await Assert.ThrowsAsync<DavException>(async () => await _tokens.GetAsync(Account, Token));

        Assert.Equal(DavFailure.ServerUnavailable, failure.Failure);
        _h.Observe(failure);
    }

    [Fact]
    public async Task A_revoked_refresh_token_is_a_credential_rejection()
    {
        _grants.Saved[OAuthScopeKind.Calendar] = [GoogleCalendar];
        _h.Google.RevokeRefreshToken();

        DavException failure = await Assert.ThrowsAsync<DavException>(async () => await _tokens.GetAsync(Account, Token));

        Assert.Equal(DavFailure.CredentialRejected, failure.Failure);
        Assert.Equal(MailErrorReason.AuthorizationRevoked, failure.Error.Reason);
        _h.Observe(failure);
    }
}
