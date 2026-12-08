using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Contacts.CardDav;
using MailDesk.Infrastructure.Dav;
using MailDesk.ProtocolTesting.Dav;

namespace MailDesk.Integration.Tests.Dav;

/// <summary>
/// 對 Radicale 的 CardDAV 探索：固定探索路徑的轉址、主體與首頁、多本通訊錄與它們的屬性；
/// DNS 服務紀錄沒有路徑時使用目標主機上的固定探索路徑；憑證不受信任與帳密被拒。
/// </summary>
[Collection(RadicaleCollectionDefinition.Name)]
public sealed class CardDavDiscoveryTests(RadicaleFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    private RadicaleServer Server => fixture.Server;

    [Fact]
    public async Task Discovery_follows_the_well_known_redirect_and_lists_both_address_books_with_their_properties()
    {
        DavTestAccount account = Server.CreateAccount();
        Uri personal = await Server.CreateAddressBookAsync(account, "personal", "Personal", "Friends and family", _cancellationToken);
        Uri work = await Server.CreateAddressBookAsync(account, "work", "Work", null, _cancellationToken);
        var service = new CardDavService(DavTestSupport.Connector());

        CardDavDiscovery discovery = await service.DiscoverAsync(
            new Uri(Server.BaseUri, ".well-known/carddav"), null, account.Basic(), Server.Trusted(), _cancellationToken);

        Assert.Equal(DavStartSource.Explicit, discovery.Service.Source);

        // 使用者名稱中的 @ 在伺服器的回應中跳脫成 %40，回傳的網址是同一種正規化的形式
        Assert.Equal(account.Principal, discovery.Service.Principal);
        Assert.Contains("%40", discovery.Service.Principal.AbsolutePath, StringComparison.Ordinal);
        Assert.Equal([account.Principal], discovery.Service.Homes);
        Assert.Equal(2, discovery.AddressBooks.Count);

        CardDavAddressBook first = Assert.Single(discovery.AddressBooks, book => book.Href == personal);
        Assert.Equal("Personal", first.DisplayName);
        Assert.Equal("Friends and family", first.Description);
        Assert.Equal("3.0", first.VCardVersion);
        Assert.False(first.ReadOnly);
        Assert.True(first.SupportsSyncCollection);
        Assert.NotNull(first.CTag);
        Assert.NotNull(first.SyncToken);

        CardDavAddressBook second = Assert.Single(discovery.AddressBooks, book => book.Href == work);
        Assert.Equal("Work", second.DisplayName);
        Assert.Null(second.Description);
    }

    [Fact]
    public async Task A_service_record_without_a_path_leads_to_the_well_known_path_on_its_target_host()
    {
        DavTestAccount account = Server.CreateAccount();
        await Server.CreateAddressBookAsync(account, "contacts", "Contacts", null, _cancellationToken);
        var dns = new StaticDnsLookup();
        dns.Services["_carddavs._tcp.example.com"] = [new DnsServiceRecord("localhost", Server.BaseUri.Port, Priority: 0, Weight: 0)];
        var service = new CardDavService(DavTestSupport.Connector(dns));

        CardDavDiscovery discovery = await service.DiscoverAsync(null, "example.com", account.Basic(), Server.Trusted(), _cancellationToken);

        Assert.Equal(DavStartSource.ServiceRecord, discovery.Service.Source);
        Assert.Equal(new Uri($"https://localhost:{Server.BaseUri.Port}/.well-known/carddav"), discovery.Service.Start);
        Assert.Equal(["SRV _carddavs._tcp.example.com", "TXT _carddavs._tcp.example.com"], dns.Queries);
        Assert.Equal("localhost", discovery.Service.Principal.Host);
        Assert.Single(discovery.AddressBooks);
    }

    [Fact]
    public async Task Without_a_pinned_certificate_discovery_fails_as_untrusted_and_describes_the_certificate()
    {
        DavTestAccount account = Server.CreateAccount();
        var service = new CardDavService(DavTestSupport.Connector());

        DavException error = await Assert.ThrowsAsync<DavException>(() => service.DiscoverAsync(
            new Uri(Server.BaseUri, ".well-known/carddav"), null, account.Basic(), null, _cancellationToken));

        Assert.Equal(DavFailure.CertificateUntrusted, error.Failure);
        Assert.Equal(MailErrorReason.CertificateUntrusted, error.Error.Reason);
        Assert.Equal(Server.CertificateSha256, error.Error.Certificate?.Sha256);
    }

    [Fact]
    public async Task A_wrong_password_is_reported_as_rejected_credentials()
    {
        DavTestAccount account = Server.CreateAccount() with { Password = "not-the-password" };
        var service = new CardDavService(DavTestSupport.Connector());

        DavException error = await Assert.ThrowsAsync<DavException>(() => service.DiscoverAsync(
            new Uri(Server.BaseUri, ".well-known/carddav"), null, account.Basic(), Server.Trusted(), _cancellationToken));

        Assert.Equal(DavFailure.CredentialRejected, error.Failure);
        Assert.Equal(MailErrorCategory.Authentication, error.Error.Category);
        Assert.Equal(401, error.StatusCode);
    }
}
