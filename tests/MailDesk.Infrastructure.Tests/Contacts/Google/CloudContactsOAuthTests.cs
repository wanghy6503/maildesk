using System.Text.Json.Nodes;
using MailDesk.Core.Accounts;
using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Calendar.Sync;
using MailDesk.Infrastructure.Contacts;
using MailDesk.Infrastructure.Contacts.Google;
using MailDesk.Infrastructure.Contacts.MicrosoftGraph;
using MailDesk.Infrastructure.Contacts.Sync;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Infrastructure.Tests.Contacts.Sync;
using MailDesk.Infrastructure.Tests.OAuth;
using MailDesk.Infrastructure.Tests.Storage;
using MailDesk.ProtocolTesting.Contacts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Contacts.Google;

/// <summary>
/// 與真正的權杖管理整合：以假授權伺服器發出的通訊錄範圍的權杖完成開啟 → 同步 → 修改 → 送出；權杖被拒時刷新並重送；登錄方法組成的容器。
/// </summary>
public sealed class CloudContactsOAuthTests : IAsyncDisposable
{
    private readonly OAuthHarness _h = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _h.DisposeAsync();

    [Fact]
    public async Task A_Google_account_enables_syncs_edits_and_sends_with_a_refreshed_contacts_token()
    {
        const string scope = "https://www.googleapis.com/auth/contacts";
        await using var server = new FakeGooglePeopleServer();
        SecretId refresh = _h.ProvisionRefreshToken(_h.Google);
        _h.Google.Grant(scope);
        string? stale = null;
        server.AcceptToken = token => token != stale && token == _h.Google.LastAccessToken;
        server.AddPerson(new JsonObject { ["names"] = new JsonArray(new JsonObject { ["unstructuredName"] = "Alice" }) });
        await using var fixture = new CloudContactsFixture(
            OAuthProvider.Google,
            (http, tokens) => new GoogleContactsProvider(http, tokens, TimeProvider.System, NullLogger<GoogleContactsProvider>.Instance, server.ApiBase),
            new OAuthAccessTokens(_h.Tokens),
            refresh,
            _h.GoogleClient);

        await fixture.EnableAsync(scope);
        await fixture.SyncAsync();
        ContactEntry alice = await fixture.ContactAsync("Alice");
        await fixture.Book.UpdateContactAsync(alice.Id, alice.Card with { JobTitle = "Engineer" }, Token);

        // 目前的權杖在伺服器端失效：被拒時丟棄、刷新，再重送同一個請求
        stale = _h.Google.LastAccessToken;
        int before = server.Requests.Count;
        await fixture.SyncAsync();
        List<FakeRestRequest> round = [.. server.Requests.Skip(before)];

        Assert.Equal("Engineer", (await fixture.ContactAsync("Alice")).Card.JobTitle);
        Assert.Equal(stale, round[0].BearerToken);
        Assert.Equal(round[0].Path, round[1].Path);
        Assert.All(round.Skip(1), request => Assert.Equal(_h.Google.LastAccessToken, request.BearerToken));
        Assert.Contains(round, request => request.Method == "PATCH");
        Assert.Equal(2, _h.Google.TokenRequests.Count);
    }

    [Fact]
    public async Task A_Microsoft_account_enables_syncs_edits_and_sends_with_a_Graph_token_apart_from_mail()
    {
        const string scope = "https://graph.microsoft.com/Contacts.ReadWrite";
        await using var server = new FakeGraphContactsServer();
        SecretId refresh = _h.ProvisionRefreshToken(_h.Microsoft);
        _h.Microsoft.Grant(scope);
        server.AcceptToken = token => token == _h.Microsoft.LastAccessToken;
        server.AddContact(FakeGraphContactsServer.DefaultFolder, new JsonObject { ["displayName"] = "Alice" });
        await using var fixture = new CloudContactsFixture(
            OAuthProvider.Microsoft,
            (http, tokens) => new MicrosoftContactsProvider(http, tokens, TimeProvider.System, NullLogger<MicrosoftContactsProvider>.Instance, server.ApiBase),
            new OAuthAccessTokens(_h.Tokens),
            refresh,
            _h.MicrosoftClient);

        await fixture.EnableAsync(scope);
        await fixture.SyncAsync();
        ContactEntry alice = await fixture.ContactAsync("Alice");
        await fixture.Book.UpdateContactAsync(alice.Id, alice.Card with { JobTitle = "Engineer" }, Token);
        await fixture.SyncAsync();

        Assert.Equal("Engineer", server.Contact(Assert.Single(server.Patches).Id)["jobTitle"]!.GetValue<string>());
        Assert.All(_h.Microsoft.TokenRequests, form => Assert.Equal(scope + " offline_access openid email", form["scope"]));
    }

    [Fact]
    public async Task The_registration_methods_add_both_providers_the_consent_service_and_the_calendar_tokens_once()
    {
        using var storage = new TestStorage();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Infrastructure.Storage.IStorageReader>(storage);
        services.AddSingleton<Infrastructure.Storage.IStorageWriter>(storage);
        services.AddSingleton<Infrastructure.Storage.IChangeSetFeed>(storage);
        services.AddSingleton<IAccountSettingsStore>(new FixedAccountSettings());
        services.AddSingleton<ISecretStore>(_h.Secrets);

        services.AddContactSync();
        services.AddGoogleContacts();
        services.AddMicrosoftContacts();
        services.AddGoogleContacts();
        await using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Equal(
            [typeof(CardDavAddressBookProvider), typeof(GoogleContactsProvider), typeof(MicrosoftContactsProvider)],
            provider.GetServices<IAddressBookProvider>().Select(item => item.GetType()));
        Assert.IsType<OAuthScopeConsent>(provider.GetRequiredService<IOAuthScopeConsent>());
        Assert.IsType<CalendarAccessTokens>(provider.GetRequiredService<ICalendarAccessTokens>());
        Assert.Same(provider.GetRequiredService<OAuthAuthorizer>(), provider.GetRequiredService<IOAuthAuthorizer>());
        Assert.Equal(OAuthScopeStatus.NotApplicable, await provider.GetRequiredService<IOAuthScopeConsent>().GetStatusAsync(new Core.Mailbox.AccountId(1), OAuthScopeKind.Contacts, Token));
    }
}
