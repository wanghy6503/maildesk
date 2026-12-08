using MailDesk.Core.Accounts;
using MailDesk.Core.Calendar;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Accounts;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Tests.Dav;
using MailDesk.Infrastructure.Tests.OAuth;
using MailDesk.Infrastructure.Tests.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Calendar.Sync;

/// <summary>
/// 帳號的行事曆連線：Google 以行事曆範圍的 access token（Bearer）連到 Google 的 CalDAV 端點、主要行事曆是自己的；
/// 沒有授予範圍時需要授權；Microsoft 帳號不支援；密碼類帳號沿用收信的帳密與放行的憑證。
/// </summary>
public sealed class CalendarAccountAccessTests
{
    private const string Pinned = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Google_accounts_use_the_google_endpoint_with_a_bearer_token_and_own_their_primary_calendar()
    {
        var server = new FakeCalDav("https://apidata.googleusercontent.com", "/caldav/v2/me%40example.com/user/");
        server.AddCalendar("Me", "/caldav/v2/me%40example.com/events/");
        server.AddCalendar("Team", "/caldav/v2/team%40group.example.org/events/");
        var tokens = new FakeTokens("token-1");
        var secrets = new InMemorySecretStore();
        await using var fixture = new CalendarFixture(server, provider: "gmail", createAccess: storage => new CalendarAccountAccess(storage, Settings(storage), secrets, tokens));
        await WriteOAuthSettingsAsync(fixture, secrets, OAuthProvider.Google);

        CalendarEnableResult enabled = await fixture.Sync.EnableAsync(fixture.Account, null, null, _cancellationToken);

        Assert.Equal(CalendarEnableOutcome.Enabled, enabled.Outcome);
        FakeRequest first = server.Server.Requests[0];
        Assert.Equal(new Uri("https://apidata.googleusercontent.com/caldav/v2/me%40example.com/user"), first.Uri);
        Assert.All(server.Server.Requests, request => Assert.Equal("Bearer token-1", request.Authorization));
        Dictionary<string, CalendarInfo> calendars = (await fixture.Directory.GetCalendarsAsync(_cancellationToken)).ToDictionary(calendar => calendar.Name);
        Assert.Equal(CalendarOwnership.Mine, calendars["Me"].Ownership);
        Assert.Equal(CalendarOwnership.Unknown, calendars["Team"].Ownership);
        Assert.Equal(1L, fixture.Scalar<long>("SELECT json_extract(capabilities, '$.notifiesOrganizerOnAnswer') FROM calendar WHERE name = 'Me'"));
    }

    [Fact]
    public async Task A_rejected_google_token_is_discarded_and_the_next_request_uses_a_fresh_one()
    {
        var server = new FakeCalDav("https://apidata.googleusercontent.com", "/caldav/v2/me%40example.com/user/");
        server.AddCalendar("Me", "/caldav/v2/me%40example.com/events/");
        var tokens = new FakeTokens("token-1");
        var secrets = new InMemorySecretStore();
        await using var fixture = new CalendarFixture(server, provider: "gmail", createAccess: storage => new CalendarAccountAccess(storage, Settings(storage), secrets, tokens));
        await WriteOAuthSettingsAsync(fixture, secrets, OAuthProvider.Google);
        await fixture.EnableAndSyncAsync();
        server.Intercept = request => request.Authorization == "Bearer token-1" ? Replies.Status(401) : null;

        CalendarSyncStatus rejected = await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);
        tokens.Next = "token-2";
        CalendarSyncStatus retried = await fixture.Sync.RunOnceAsync(fixture.Account, _cancellationToken);

        Assert.Equal(CalendarSyncState.Waiting, rejected.State);
        Assert.Equal(["token-1"], tokens.Rejected);
        Assert.Equal(CalendarSyncState.Idle, retried.State);
    }

    [Fact]
    public async Task Google_accounts_without_the_calendar_scope_need_authorization()
    {
        var server = new FakeCalDav("https://apidata.googleusercontent.com", "/caldav/v2/me%40example.com/user/");
        var secrets = new InMemorySecretStore();
        var tokens = new FakeTokens(null);
        await using var fixture = new CalendarFixture(server, provider: "gmail", createAccess: storage => new CalendarAccountAccess(storage, Settings(storage), secrets, tokens));
        await WriteOAuthSettingsAsync(fixture, secrets, OAuthProvider.Google);

        CalendarEnableResult result = await fixture.Sync.EnableAsync(fixture.Account, null, null, _cancellationToken);

        Assert.Equal(CalendarEnableOutcome.AuthorizationRequired, result.Outcome);
        Assert.Empty(server.Server.Requests);
    }

    [Fact]
    public async Task Google_accounts_need_authorization_when_no_token_source_is_registered()
    {
        var secrets = new InMemorySecretStore();
        await using var fixture = new CalendarFixture(provider: "gmail", createAccess: storage => new CalendarAccountAccess(storage, Settings(storage), secrets));
        await WriteOAuthSettingsAsync(fixture, secrets, OAuthProvider.Google);

        CalendarEnableResult result = await fixture.Sync.EnableAsync(fixture.Account, null, null, _cancellationToken);

        Assert.Equal(CalendarEnableOutcome.AuthorizationRequired, result.Outcome);
    }

    [Fact]
    public async Task Microsoft_accounts_are_not_supported_and_nothing_is_contacted()
    {
        var secrets = new InMemorySecretStore();
        await using var fixture = new CalendarFixture(provider: "microsoft", createAccess: storage => new CalendarAccountAccess(storage, Settings(storage), secrets, new FakeTokens("token")));
        await WriteOAuthSettingsAsync(fixture, secrets, OAuthProvider.Microsoft);

        CalendarEnableResult result = await fixture.Sync.EnableAsync(fixture.Account, null, null, _cancellationToken);

        Assert.Equal(CalendarEnableOutcome.NotSupported, result.Outcome);
        Assert.Empty(fixture.Server.Server.Requests);
    }

    [Fact]
    public async Task Password_accounts_reuse_the_incoming_login_and_its_pinned_certificate()
    {
        var secrets = new InMemorySecretStore();
        using var storage = new TestStorage();
        AccountId account = CalendarTesting.AddAccount(storage, CalendarTesting.Me);
        SecretId secret = secrets.Create("fictional-app-password");
        var server = new ServerSettings("imap.example.com", 993, ConnectionSecurity.SslOnConnect, "me", AuthenticationMethod.Password, secret, Pinned);
        var outgoing = new ServerSettings("smtp.example.com", 465, ConnectionSecurity.SslOnConnect, "me", AuthenticationMethod.Password, secret);
        await Settings(storage).WriteAsync(account, new AccountConnectionSettings(server, outgoing), _cancellationToken);
        var access = new CalendarAccountAccess(storage, Settings(storage), secrets);

        CalendarAccountConnection connection = await access.GetAsync(account, _cancellationToken);

        Assert.Null(connection.Failure);
        Assert.Equal(CalendarProvider.Generic, connection.Provider);
        Assert.Equal("example.com", connection.Domain);
        Assert.Null(connection.Endpoint);
        Assert.Equal([Pinned], connection.TrustedCertificates);
        Assert.Equal("Basic", (await connection.Authentication!.GetHeaderAsync(_cancellationToken)).Scheme);
    }

    private static AccountSettingsStore Settings(TestStorage storage) => new(storage, storage, NullLogger<AccountSettingsStore>.Instance);

    private async Task WriteOAuthSettingsAsync(CalendarFixture fixture, InMemorySecretStore secrets, OAuthProvider provider)
    {
        SecretId refresh = secrets.Create("fictional-refresh-token");
        var incoming = new ServerSettings("imap.example.com", 993, ConnectionSecurity.SslOnConnect, CalendarTesting.Me, AuthenticationMethod.OAuth2, refresh);
        var settings = new AccountConnectionSettings(
            incoming,
            new ServerSettings("smtp.example.com", 465, ConnectionSecurity.SslOnConnect, CalendarTesting.Me, AuthenticationMethod.OAuth2, refresh),
            new OAuthClientRegistration(
                provider,
                "fictional-client",
                provider == OAuthProvider.Google ? secrets.Create("fictional-client-secret") : null,
                provider == OAuthProvider.Microsoft ? "common" : null));
        Assert.True(await Settings(fixture.Storage).WriteAsync(fixture.Account, settings, _cancellationToken));
    }

    /// <summary>行事曆範圍的權杖替身：傳回 <see cref="Next"/>，記錄被拒的權杖。</summary>
    private sealed class FakeTokens(string? first) : ICalendarAccessTokens
    {
        public string? Next { get; set; } = first;

        public List<string> Rejected { get; } = [];

        public ValueTask<string?> GetAsync(AccountId account, CancellationToken cancellationToken) => ValueTask.FromResult(Next);

        public void Reject(AccountId account, string accessToken) => Rejected.Add(accessToken);
    }
}
