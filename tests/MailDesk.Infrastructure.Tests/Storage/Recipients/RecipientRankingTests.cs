using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Recipients;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Storage.Recipients;

/// <summary>收件者歷史的排名查詢：分數公式、同分的順序、前綴篩選、筆數與帳號範圍。</summary>
public sealed class RecipientRankingTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 1, 1)]
    [InlineData(0, 9, 9)]
    [InlineData(0, 1000, 9)]
    [InlineData(1, 0, 10)]
    [InlineData(1, 1000, 19)]
    [InlineData(3, 4, 34)]
    public void Score_is_ten_times_sent_plus_received_capped_at_nine(long sent, long received, long score)
    {
        Assert.Equal(score, new RankedRecipient("a@example.com", null, sent, received, MailFixture.Start).Score);
    }

    [Fact]
    public async Task Recipients_are_ranked_by_score_then_by_last_seen_then_by_address()
    {
        using var fixture = new RecipientFixture();
        AccountId account = await fixture.AddAccountAsync();
        Insert(fixture, account, "received-many@example.com", sent: 0, received: 500, hour: 9);
        Insert(fixture, account, "sent-once@example.com", sent: 1, received: 0, hour: 1);
        Insert(fixture, account, "received-few@example.com", sent: 0, received: 3, hour: 9);
        Insert(fixture, account, "sent-twice@example.com", sent: 2, received: 20, hour: 1);
        Insert(fixture, account, "mixed@example.com", sent: 1, received: 5, hour: 1);
        Insert(fixture, account, "tie-older@example.com", sent: 1, received: 5, hour: 0);
        Insert(fixture, account, "tie-newer@example.com", sent: 1, received: 5, hour: 2);
        Insert(fixture, account, "tie-b@example.com", sent: 0, received: 3, hour: 9);

        IReadOnlyList<RankedRecipient> ranked = await fixture.Reader.FindAsync(account, string.Empty, 100, Token);

        Assert.Equal(
            [
                "sent-twice@example.com",
                "tie-newer@example.com",
                "mixed@example.com",
                "tie-older@example.com",
                "sent-once@example.com",
                "received-many@example.com",
                "received-few@example.com",
                "tie-b@example.com",
            ],
            ranked.Select(r => r.Address));
        Assert.Equal([29L, 15, 15, 15, 10, 9, 3, 3], ranked.Select(r => r.Score));
    }

    [Theory]
    [InlineData("bo", "bonnie@example.org bob@example.com")]
    [InlineData("BOB", "bob@example.com")]
    [InlineData("rob", "rs@example.com")]
    [InlineData("Robert S", "rs@example.com")]
    [InlineData("obert", "")]
    [InlineData("example", "")]
    [InlineData("émile", "emile@example.net")]
    [InlineData("ÉMILE", "emile@example.net")]
    [InlineData("  bob  ", "bob@example.com")]
    [InlineData("", "bonnie@example.org rs@example.com emile@example.net bob@example.com")]
    [InlineData("zz", "")]
    public async Task Prefix_matches_the_start_of_the_address_or_the_display_name_ignoring_case(string prefix, string expected)
    {
        using var fixture = new RecipientFixture();
        AccountId account = await fixture.AddAccountAsync();
        Insert(fixture, account, "bob@example.com", sent: 0, received: 1, hour: 1, name: "Bob");
        Insert(fixture, account, "bonnie@example.org", sent: 3, received: 0, hour: 1, name: "Bonnie");
        Insert(fixture, account, "rs@example.com", sent: 2, received: 0, hour: 1, name: "Robert Smith");
        Insert(fixture, account, "emile@example.net", sent: 1, received: 0, hour: 1, name: "Émile Zola");

        IReadOnlyList<RankedRecipient> ranked = await fixture.Reader.FindAsync(account, prefix, 10, Token);

        Assert.Equal(expected.Split(' ', StringSplitOptions.RemoveEmptyEntries), ranked.Select(r => r.Address));
    }

    [Fact]
    public async Task Only_the_first_n_matches_are_returned_with_their_fields()
    {
        using var fixture = new RecipientFixture();
        AccountId account = await fixture.AddAccountAsync();
        for (int i = 0; i < 30; i++)
        {
            Insert(fixture, account, $"user{i:D2}@example.com", sent: 0, received: i % 10, hour: i);
        }

        IReadOnlyList<RankedRecipient> ranked = await fixture.Reader.FindAsync(account, "user", 3, Token);

        Assert.Equal(
            [
                new RankedRecipient("user29@example.com", "Name", 0, 9, MailFixture.Start.AddHours(29)),
                new RankedRecipient("user19@example.com", "Name", 0, 9, MailFixture.Start.AddHours(19)),
                new RankedRecipient("user09@example.com", "Name", 0, 9, MailFixture.Start.AddHours(9)),
            ],
            ranked);
    }

    [Fact]
    public async Task Query_reads_only_the_given_account()
    {
        using var fixture = new RecipientFixture();
        AccountId first = await fixture.AddAccountAsync("first@example.com");
        AccountId second = await fixture.AddAccountAsync("second@example.com");
        Insert(fixture, first, "alice@example.com", sent: 0, received: 1, hour: 1);
        Insert(fixture, second, "alice@example.com", sent: 5, received: 0, hour: 2);
        Insert(fixture, second, "bob@example.com", sent: 1, received: 0, hour: 2);

        RankedRecipient only = Assert.Single(await fixture.Reader.FindAsync(first, string.Empty, 10, Token));

        Assert.Equal(new RankedRecipient("alice@example.com", "Name", 0, 1, MailFixture.Start.AddHours(1)), only);
        Assert.Empty(await fixture.Reader.FindAsync(new AccountId(999), string.Empty, 10, Token));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Limit_must_be_positive(int limit)
    {
        using var fixture = new RecipientFixture();
        AccountId account = await fixture.AddAccountAsync();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => fixture.Reader.FindAsync(account, string.Empty, limit, Token));
    }

    [Fact]
    public async Task Ranking_reflects_history_recorded_from_mail()
    {
        using var fixture = new RecipientFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        for (int i = 0; i < 12; i++)
        {
            await fixture.DeliverAsync(account, inbox, fixture.Mail(RecipientFixture.A("newsletter@example.org", "Letters"), received: MailFixture.Start.AddHours(i)));
        }

        await fixture.DeliverAsync(account, inbox, fixture.Mail(RecipientFixture.A(RecipientFixture.Me), to: [RecipientFixture.A("friend@example.com", "Friend")]));

        IReadOnlyList<RankedRecipient> ranked = await fixture.Reader.FindAsync(account, string.Empty, 10, Token);

        Assert.Equal([("friend@example.com", 10L), ("newsletter@example.org", 9L)], ranked.Select(r => (r.Address, r.Score)));
    }

    private static void Insert(RecipientFixture fixture, AccountId account, string address, long sent, long received, int hour, string name = "Name") =>
        fixture.Connection.Execute(
            """
            INSERT INTO recipient (account_id, address, display_name, sent_count, received_count, last_seen_at)
            VALUES (@account, @address, @name, @sent, @received, @seenAt)
            """,
            new { account = account.Value, address, name, sent, received, seenAt = MailFixture.Start.AddHours(hour).ToUnixTimeMilliseconds() });
}
