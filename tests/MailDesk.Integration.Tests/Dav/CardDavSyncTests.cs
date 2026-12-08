using MailDesk.Infrastructure.Contacts.CardDav;
using MailDesk.Infrastructure.Dav;
using MailDesk.ProtocolTesting.Dav;

namespace MailDesk.Integration.Tests.Dav;

/// <summary>
/// 對 Radicale 的 CardDAV 同步：初次的同步報告、新增修改刪除之後的增量、無效權杖的辨識與退回比對、
/// 不使用同步報告時以 <c>getctag</c> 與 <c>getetag</c> 比對，以及以網址清單分批讀取。
/// </summary>
[Collection(RadicaleCollectionDefinition.Name)]
public sealed class CardDavSyncTests(RadicaleFixture fixture)
{
    private const string VCard = "text/vcard";

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    private RadicaleServer Server => fixture.Server;

    [Fact]
    public async Task The_first_sync_lists_every_card_and_the_next_one_reports_only_what_changed()
    {
        (DavTestAccount account, Uri book) = await NewBookAsync();
        Uri alice = await PutCardAsync(account, book, "alice");
        Uri bob = await PutCardAsync(account, book, "bob");
        Uri carol = await PutCardAsync(account, book, "carol");
        var service = new CardDavService(DavTestSupport.Connector());
        using CardDavClient client = service.Open(Server.BaseUri, account.Basic(), Server.Trusted());

        DavChanges initial = await client.GetChangesAsync(new DavCollectionState(book, null, null), Known(), _cancellationToken);

        Assert.Equal(DavChangeSource.Initial, initial.Source);
        Assert.Equal([alice, bob, carol], initial.Changed.Select(m => m.Href).Order(UriOrder.Instance));
        Assert.All(initial.Changed, member => Assert.NotNull(member.ETag));
        Assert.Empty(initial.Removed);
        Assert.NotNull(initial.SyncToken);
        List<DavFetchedResource> fetched = await FetchAllAsync(client, book, [.. initial.Changed.Select(m => m.Href)]);
        Assert.All(fetched, resource => Assert.Equal(DavFetchStatus.Fetched, resource.Status));
        DavFetchedResource aliceCard = Assert.Single(fetched, resource => resource.Href == alice);

        // 伺服器會重新排列屬性；經過 XML 之後換行還原為 CRLF，伺服器不認得的屬性與參數保留
        Assert.Contains("UID:alice\r\n", aliceCard.Content, StringComparison.Ordinal);
        Assert.Contains("X-MAILDESK-TEST;FOO=bar:keep me\r\n", aliceCard.Content, StringComparison.Ordinal);
        Assert.DoesNotMatch("(?<!\r)\n", aliceCard.Content!);
        Dictionary<Uri, string> known = fetched.ToDictionary(resource => resource.Href, resource => resource.ETag!);

        Uri dave = await PutCardAsync(account, book, "dave");
        await Server.PutAsync(account, bob, DavTestSupport.Card("bob", "Bob Renamed"), VCard, _cancellationToken);
        await Server.DeleteAsync(account, carol, _cancellationToken);

        DavChanges incremental = await client.GetChangesAsync(new DavCollectionState(book, initial.SyncToken, null), known, _cancellationToken);

        Assert.Equal(DavChangeSource.Incremental, incremental.Source);
        Assert.Equal([bob, dave], incremental.Changed.Select(m => m.Href).Order(UriOrder.Instance));
        Assert.Equal([carol], incremental.Removed);
        Assert.NotEqual(initial.SyncToken, incremental.SyncToken);
        Assert.False(incremental.SyncTokenRejected);
    }

    [Fact]
    public async Task An_invalid_sync_token_is_recognized_and_the_changes_come_from_comparing_etags()
    {
        (DavTestAccount account, Uri book) = await NewBookAsync();
        Uri alice = await PutCardAsync(account, book, "alice");
        Uri bob = await PutCardAsync(account, book, "bob");
        using CardDavClient client = new CardDavService(DavTestSupport.Connector()).Open(Server.BaseUri, account.Basic(), Server.Trusted());
        DavChanges initial = await client.GetChangesAsync(new DavCollectionState(book, null, null), Known(), _cancellationToken);
        Dictionary<Uri, string> known = initial.Changed.ToDictionary(m => m.Href, m => m.ETag!);
        Uri gone = new(book, "gone.vcf");
        known[gone] = "\"stale\"";
        await Server.PutAsync(account, alice, DavTestSupport.Card("alice", "Alice Changed"), VCard, _cancellationToken);

        DavChanges changes = await client.GetChangesAsync(
            new DavCollectionState(book, "http://radicale.org/ns/sync/not-a-real-token", null), known, _cancellationToken);

        Assert.True(changes.SyncTokenRejected);
        Assert.Equal(DavChangeSource.Compared, changes.Source);
        Assert.True(changes.SyncCollectionSupported);
        Assert.Equal([alice], changes.Changed.Select(m => m.Href));
        Assert.Equal([gone], changes.Removed);
        Assert.DoesNotContain(changes.Changed, m => m.Href == bob);

        // 比對之後仍取得新的權杖與 getctag，下一輪可以回到增量
        Assert.NotNull(changes.SyncToken);
        Assert.NotNull(changes.CTag);
    }

    [Fact]
    public async Task Without_the_sync_report_an_unchanged_ctag_ends_early_and_a_changed_one_compares_etags()
    {
        (DavTestAccount account, Uri book) = await NewBookAsync();
        Uri alice = await PutCardAsync(account, book, "alice");
        using CardDavClient client = new CardDavService(DavTestSupport.Connector()).Open(Server.BaseUri, account.Basic(), Server.Trusted());

        DavChanges first = await client.GetChangesAsync(new DavCollectionState(book, null, null, SyncCollectionSupported: false), Known(), _cancellationToken);
        Assert.Equal(DavChangeSource.Compared, first.Source);
        Assert.Equal([alice], first.Changed.Select(m => m.Href));
        Assert.Null(first.SyncToken);
        Assert.NotNull(first.CTag);
        Dictionary<Uri, string> known = first.Changed.ToDictionary(m => m.Href, m => m.ETag!);

        DavChanges unchanged = await client.GetChangesAsync(new DavCollectionState(book, null, first.CTag, SyncCollectionSupported: false), known, _cancellationToken);
        Assert.Equal(DavChangeSource.Unchanged, unchanged.Source);
        Assert.Empty(unchanged.Changed);
        Assert.Empty(unchanged.Removed);

        Uri bob = await PutCardAsync(account, book, "bob");
        await Server.DeleteAsync(account, alice, _cancellationToken);
        DavChanges compared = await client.GetChangesAsync(new DavCollectionState(book, null, first.CTag, SyncCollectionSupported: false), known, _cancellationToken);
        Assert.Equal(DavChangeSource.Compared, compared.Source);
        Assert.Equal([bob], compared.Changed.Select(m => m.Href));
        Assert.Equal([alice], compared.Removed);
        Assert.NotEqual(first.CTag, compared.CTag);
    }

    [Fact]
    public async Task Multiget_reads_in_batches_of_the_requested_size_and_reports_missing_cards()
    {
        (DavTestAccount account, Uri book) = await NewBookAsync();
        var hrefs = new List<Uri>();
        foreach (int i in Enumerable.Range(1, 7))
        {
            hrefs.Add(await PutCardAsync(account, book, $"person{i}"));
        }

        Uri missing = new(book, "missing.vcf");
        hrefs.Add(missing);
        using DavClient dav = Server.OpenCardDav(account);

        var batches = new List<IReadOnlyList<DavFetchedResource>>();
        await foreach (IReadOnlyList<DavFetchedResource> batch in dav.FetchAsync(book, hrefs, batchSize: 3, _cancellationToken))
        {
            batches.Add(batch);
        }

        Assert.Equal([3, 3, 2], batches.Select(batch => batch.Count));
        DavFetchedResource[] all = [.. batches.SelectMany(batch => batch)];
        Assert.Equal(hrefs, all.Select(resource => resource.Href));
        Assert.Equal(7, all.Count(resource => resource.Status == DavFetchStatus.Fetched && resource.Content!.Contains("UID:person", StringComparison.Ordinal)));
        Assert.Equal(DavFetchStatus.Missing, all[^1].Status);
    }

    private static Dictionary<Uri, string> Known() => [];

    private static async Task<List<DavFetchedResource>> FetchAllAsync(CardDavClient client, Uri book, IReadOnlyList<Uri> hrefs)
    {
        var all = new List<DavFetchedResource>();
        await foreach (IReadOnlyList<DavFetchedResource> batch in client.FetchAsync(book, hrefs, TestContext.Current.CancellationToken))
        {
            all.AddRange(batch);
        }

        return all;
    }

    private async Task<(DavTestAccount Account, Uri Book)> NewBookAsync()
    {
        DavTestAccount account = Server.CreateAccount();
        Uri book = await Server.CreateAddressBookAsync(account, "contacts", "Contacts", null, _cancellationToken);
        return (account, book);
    }

    private async Task<Uri> PutCardAsync(DavTestAccount account, Uri book, string uid)
    {
        var href = new Uri(book, uid + ".vcf");
        await Server.PutAsync(account, href, DavTestSupport.Card(uid, uid), VCard, _cancellationToken);
        return href;
    }
}

/// <summary>依絕對網址的文字排序，讓清單的比較不受伺服器回傳的順序影響。</summary>
internal sealed class UriOrder : IComparer<Uri>
{
    public static readonly UriOrder Instance = new();

    public int Compare(Uri? x, Uri? y) => string.CompareOrdinal(x?.AbsoluteUri, y?.AbsoluteUri);
}
