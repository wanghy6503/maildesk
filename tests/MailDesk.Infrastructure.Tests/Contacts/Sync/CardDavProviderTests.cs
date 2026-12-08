using System.Globalization;
using MailDesk.Core.Accounts;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Contacts.Sync;
using MailDesk.Infrastructure.Dav;
using MailDesk.Infrastructure.Tests.Dav;

namespace MailDesk.Infrastructure.Tests.Contacts.Sync;

/// <summary>
/// CardDAV 供應者的探索：DNS 服務紀錄指向與電子郵件不同網域的主機時，送出任何帳密之前停下要求確認，確認後才連線；
/// 同一個網域的主機不需要確認；使用者輸入的網址必須是 https。無法解讀的卡片以寬鬆讀取的名稱或網址的最後一段命名。
/// </summary>
public sealed class CardDavProviderTests
{
    private static readonly ContactSyncAccount Account = new(new AccountId(1), "user@example.com", "imap", FixedAccountSettings.Password, ContactSyncSettings.Off);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_service_record_on_another_domain_stops_before_any_credentials_are_sent()
    {
        var server = new FakeDavServer(_ => Replies.Status(404));
        CardDavAddressBookProvider provider = Provider(server, "dav.example.net");

        ContactSyncException stopped = await Assert.ThrowsAsync<ContactSyncException>(() => provider.DiscoverAsync(Account, new ContactSyncEnableRequest(), Token));

        Assert.Equal((ContactSyncFailure.HostConfirmationRequired, "dav.example.net"), (stopped.Failure, stopped.Host));
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task A_confirmed_host_is_contacted_with_the_credentials()
    {
        var server = new FakeDavServer(_ => Replies.Status(404));
        CardDavAddressBookProvider provider = Provider(server, "dav.example.net");

        await Assert.ThrowsAsync<ContactSyncException>(() => provider.DiscoverAsync(Account, new ContactSyncEnableRequest { ConfirmedHost = "DAV.example.net" }, Token));

        FakeRequest first = server.Requests[0];
        Assert.Equal("dav.example.net", first.Uri.Host);
        Assert.StartsWith("Basic ", first.Authorization, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_service_record_on_the_same_registrable_domain_needs_no_confirmation()
    {
        var server = new FakeDavServer(_ => Replies.Status(404));
        CardDavAddressBookProvider provider = Provider(server, "contacts.example.com");

        await Assert.ThrowsAsync<ContactSyncException>(() => provider.DiscoverAsync(Account, new ContactSyncEnableRequest(), Token));

        Assert.Equal("contacts.example.com", server.Requests[0].Uri.Host);
    }

    [Fact]
    public async Task A_typed_address_must_be_https()
    {
        var server = new FakeDavServer(_ => Replies.Status(404));

        ContactSyncException refused = await Assert.ThrowsAsync<ContactSyncException>(
            () => Provider(server, null).DiscoverAsync(Account, new ContactSyncEnableRequest { Url = new Uri("http://dav.example.com/") }, Token));

        Assert.Equal(ContactSyncFailure.HttpsRequired, refused.Failure);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public void Unreadable_cards_are_named_by_a_lenient_read_or_by_the_last_segment_of_their_address()
    {
        CardDavAddressBookProvider provider = Provider(new FakeDavServer(_ => Replies.Status(404)), null);

        ParsedRemoteItem broken = provider.Parse("https://dav.example.com/a/x.vcf", "BEGIN:VCARD\r\nVERSION:3.0\r\nFN:Broken Name\r\n");
        ParsedRemoteItem tooLarge = provider.Parse("https://dav.example.com/a/%E7%8E%8B.vcf", null);
        ParsedRemoteItem group = provider.Parse("https://dav.example.com/a/g.vcf", ContactSyncFixture.KindGroup("g", "Team", "m1"));

        Assert.Equal((false, "Broken Name"), (broken.Readable, broken.Card.DisplayName));
        Assert.Equal((false, "王"), (tooLarge.Readable, tooLarge.Card.DisplayName));
        Assert.Equal((true, true, ContactGroupForm.VCardKind, ContactRawFormat.VCard40), (group.Readable, group.IsGroup, group.GroupForm, group.Format));
        Assert.Equal(["m1"], group.MemberUids);
    }

    private static CardDavAddressBookProvider Provider(FakeDavServer server, string? serviceHost)
    {
        var dns = new FakeDns();
        if (serviceHost is not null)
        {
            dns.Services["_carddavs._tcp.example.com"] = [new DnsServiceRecord(serviceHost, 443, 0, 0)];
        }

        return new CardDavAddressBookProvider(DavTesting.Connector(server, dns: dns), new PasswordSecrets(), CultureInfo.InvariantCulture);
    }

    private sealed class PasswordSecrets : ISecretStore
    {
        public SecretId Create(string value) => throw new NotSupportedException();

        public SecretReadResult Read(SecretId id) => new SecretFound("fictional-password");

        public void Replace(SecretId id, string value) => throw new NotSupportedException();

        public void Delete(SecretId id) => throw new NotSupportedException();
    }
}
