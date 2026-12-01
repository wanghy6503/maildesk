using MailDesk.ProtocolTesting.Imap;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>SEARCH：以 Message-ID、UID 範圍、日期與旗標搜尋時送出的命令與回傳內容。</summary>
public sealed class ImapSearchTests(DovecotFixture fixture)
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Message_id_header_search_is_a_substring_match_so_candidates_must_be_verified()
    {
        ImapTestAccount account = fixture.CreateAccount();
        TestMessage[] messages =
        [
            new TestMessageBuilder(1).WithMessageId("seed-5@example.com").Build(),
            new TestMessageBuilder(2).WithMessageId("re-seed-5@example.com").Build(),
            new TestMessageBuilder(3).WithMessageId("seed-5@example.community").Build(),
            new TestMessageBuilder(4).WithMessageId("seed-15@example.com").Build(),
        ];
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", messages, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);

        IList<UniqueId> candidates = await client.Inbox.SearchAsync(SearchQuery.HeaderContains("Message-ID", "seed-5@example.com"), _cancellationToken);
        IList<IMessageSummary> verified = await client.Inbox.FetchAsync(candidates, MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope, _cancellationToken);

        Assert.Contains("UID SEARCH RETURN (ALL) HEADER Message-ID seed-5@example.com", proxy.Transcript.ClientCommands());
        Assert.Equal([uids[0], uids[1], uids[2]], candidates);
        Assert.Equal([uids[0]], verified.Where(s => s.Envelope?.MessageId == "seed-5@example.com").Select(s => s.UniqueId));
    }

    [Fact]
    public async Task Search_by_uid_range_date_and_flag_returns_ascending_uids_through_esearch()
    {
        ImapTestAccount account = fixture.CreateAccount();
        TestMessage[] messages =
        [
            new TestMessageBuilder(1).WithDate(new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero)).WithFlags(MessageFlags.Seen).Build(),
            new TestMessageBuilder(2).WithDate(new DateTimeOffset(2026, 2, 1, 9, 0, 0, TimeSpan.Zero)).WithFlags(MessageFlags.Flagged).Build(),
            new TestMessageBuilder(3).WithDate(new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero)).Build(),
            new TestMessageBuilder(4).WithDate(new DateTimeOffset(2026, 4, 1, 9, 0, 0, TimeSpan.Zero)).WithFlags(MessageFlags.Seen | MessageFlags.Flagged).Build(),
        ];
        IReadOnlyList<UniqueId> uids = await account.SeedAsync("INBOX", messages, _cancellationToken);
        await using FaultProxy proxy = fixture.StartProxy();
        using ImapClient client = await account.ConnectAsync(proxy.Host, proxy.Port, _cancellationToken);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, _cancellationToken);

        IList<UniqueId> range = await client.Inbox.SearchAsync(SearchQuery.Uids(new UniqueIdRange(uids[1], uids[2])), _cancellationToken);
        IList<UniqueId> sentSince = await client.Inbox.SearchAsync(SearchQuery.SentSince(new DateTime(2026, 2, 15)), _cancellationToken);
        IList<UniqueId> deliveredAfter = await client.Inbox.SearchAsync(SearchQuery.DeliveredAfter(new DateTime(2026, 2, 15)), _cancellationToken);
        IList<UniqueId> unseenFlagged = await client.Inbox.SearchAsync(SearchQuery.NotSeen.And(SearchQuery.Flagged), _cancellationToken);
        SearchResults counted = await client.Inbox.SearchAsync(SearchOptions.Count | SearchOptions.Min | SearchOptions.Max, SearchQuery.Flagged, _cancellationToken);

        Assert.Equal([uids[1], uids[2]], range);
        Assert.Equal([uids[2], uids[3]], sentSince);
        Assert.Equal([uids[2], uids[3]], deliveredAfter);
        Assert.Equal([uids[1]], unseenFlagged);
        Assert.IsType<UniqueIdSet>(range);
        Assert.Equal((2, uids[1], uids[3]), (counted.Count, counted.Min, counted.Max));
        Assert.Empty(counted.UniqueIds);
        Assert.Equal(
            [
                "UID SEARCH RETURN (ALL) UID 2:3",
                "UID SEARCH RETURN (ALL) SENTSINCE 15-Feb-2026",
                "UID SEARCH RETURN (ALL) SINCE 15-Feb-2026",
                "UID SEARCH RETURN (ALL) UNSEEN FLAGGED",
                "UID SEARCH RETURN (COUNT MIN MAX) FLAGGED",
            ],
            proxy.Transcript.ClientCommands().Where(c => c.StartsWith("UID SEARCH", StringComparison.Ordinal)));
    }
}
