using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.OAuth;
using MailDesk.Infrastructure.Tests.Calendar.Sync;
using MailDesk.Infrastructure.Tests.Contacts.Sync;

namespace MailDesk.Infrastructure.Tests.OAuth;

/// <summary>已授予的範圍存在通訊錄與行事曆各自的設定區段，關閉同步之後仍保留，較早版本寫入的設定視為沒有。</summary>
public sealed class OAuthScopeGrantsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Contacts_grants_live_in_the_contacts_settings_and_survive_disabling_sync()
    {
        await using var fixture = new ContactSyncFixture();
        fixture.Server.AddCollection("main");
        var grants = new OAuthScopeGrants(fixture.Sync, null);

        Assert.True(await grants.SaveAsync(ContactSyncFixture.Account, OAuthScopeKind.Contacts, ["scope-a"], Token));
        await fixture.EnableAsync();
        await fixture.Sync.DisableAsync(ContactSyncFixture.Account, Token);

        Assert.Equal(["scope-a"], await grants.ReadAsync(ContactSyncFixture.Account, OAuthScopeKind.Contacts, Token));
        Assert.Empty(await grants.ReadAsync(ContactSyncFixture.Account, OAuthScopeKind.Calendar, Token));
        Assert.False(await grants.SaveAsync(ContactSyncFixture.Account, OAuthScopeKind.Calendar, ["scope-b"], Token));
        Assert.False(await grants.SaveAsync(new AccountId(99), OAuthScopeKind.Contacts, ["scope-a"], Token));
    }

    [Fact]
    public async Task Calendar_grants_survive_enabling_and_disabling_sync()
    {
        var server = new FakeCalDav();
        server.AddCalendar("work");
        await using var fixture = new CalendarFixture(server);
        var grants = new OAuthScopeGrants(null, fixture.Store);

        Assert.True(await grants.SaveAsync(fixture.Account, OAuthScopeKind.Calendar, ["scope-c", "scope-c", " "], Token));
        await fixture.EnableAndSyncAsync();
        Assert.Equal(["scope-c"], await grants.ReadAsync(fixture.Account, OAuthScopeKind.Calendar, Token));
        Assert.True((await fixture.Store.GetSettingsAsync(fixture.Account, Token))!.Enabled);

        await fixture.Sync.DisableAsync(fixture.Account, Token);

        Assert.Equal(["scope-c"], await grants.ReadAsync(fixture.Account, OAuthScopeKind.Calendar, Token));
        Assert.False((await fixture.Store.GetSettingsAsync(fixture.Account, Token))!.Enabled);
    }

    [Fact]
    public void Calendar_settings_written_before_grants_existed_read_as_having_none()
    {
        CalendarAccountSettings settings = CalendarAccountSettings.Parse("""{"version":1,"enabled":true,"serviceUrl":"https://dav.example.com/"}""");

        Assert.True(settings.Enabled);
        Assert.Empty(settings.GrantedScopes);
        Assert.Equal(settings, CalendarAccountSettings.Parse(settings.Serialize()));
        CalendarAccountSettings granted = CalendarAccountSettings.Disabled with { GrantedScopes = ["scope-c"] };
        Assert.Equal(granted, CalendarAccountSettings.Parse(granted.Serialize()));
    }
}
