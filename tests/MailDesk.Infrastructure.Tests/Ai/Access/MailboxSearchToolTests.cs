using System.Text.RegularExpressions;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Ai.Access;

/// <summary>搜尋與計數：授權的過濾在上限與計數之前，查詢的錯誤不透露範圍外的資料夾。</summary>
public sealed partial class MailboxSearchToolTests : IDisposable
{
    private const string Denied = "Not found or not permitted.";

    private readonly MailboxAccessFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Unauthorized_and_excluded_threads_do_not_take_places_within_the_limit()
    {
        Mailboxes mailboxes = await SetUpAsync();

        MailboxToolResult result = await _fixture.InvokeAsync(MailboxToolNames.SearchMail, """{"query":"invoice","limit":3}""");

        Assert.Equal(MailboxToolOutcome.Allowed, result.Outcome);
        Assert.Equal(3, result.ItemCount);
        Assert.Equal(mailboxes.Visible.AsEnumerable().Reverse(), result.Threads);
        Assert.DoesNotContain("more available", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Junk invoice", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Other invoice", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Count_mail_counts_only_threads_that_may_be_accessed()
    {
        await SetUpAsync();

        MailboxToolResult result = await _fixture.InvokeAsync(MailboxToolNames.CountMail, """{"query":"invoice"}""");

        Assert.Equal(MailboxToolOutcome.Allowed, result.Outcome);
        Assert.Equal(3, result.ItemCount);
        Assert.Contains("Matching threads: 3.", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_cursor_continues_after_the_last_result()
    {
        Mailboxes mailboxes = await SetUpAsync();

        MailboxToolResult first = await _fixture.InvokeAsync(MailboxToolNames.SearchMail, """{"query":"invoice","limit":2}""");
        string cursor = Cursor().Match(first.Text).Groups[1].Value;
        MailboxToolResult second = await _fixture.InvokeAsync(MailboxToolNames.SearchMail, $$"""{"query":"invoice","limit":2,"cursor":"{{cursor}}"}""");

        Assert.Equal([mailboxes.Visible[2], mailboxes.Visible[1]], first.Threads);
        Assert.Contains("more available", first.Text, StringComparison.Ordinal);
        Assert.Equal([mailboxes.Visible[0]], second.Threads);
        Assert.DoesNotContain("more available", second.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Results_from_several_granted_accounts_are_merged_newest_first()
    {
        ImapAccount a = await _fixture.ImapAccountAsync("a@example.com");
        ImapAccount b = await _fixture.ImapAccountAsync("b@example.org");
        StoredMessage a1 = await _fixture.DeliverAsync(a.Id, a.Inbox, new TestMail("Report one") { Minute = 1 });
        StoredMessage b2 = await _fixture.DeliverAsync(b.Id, b.Inbox, new TestMail("Report two") { Minute = 2 });
        StoredMessage a3 = await _fixture.DeliverAsync(a.Id, a.Inbox, new TestMail("Report three") { Minute = 3 });
        _fixture.Grant(MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(a.Id), MailboxAccessFixture.Open(b.Id));

        MailboxToolResult all = await _fixture.InvokeAsync(MailboxToolNames.SearchMail, """{"query":"report"}""");
        MailboxToolResult onlyB = await _fixture.InvokeAsync(MailboxToolNames.SearchMail, $$"""{"query":"report","account":"{{MailboxToolIds.Format(b.Id)}}"}""");

        Assert.Equal([a3.Thread, b2.Thread, a1.Thread], all.Threads);
        Assert.Equal([b2.Thread], onlyB.Threads);
    }

    [Fact]
    public async Task Searching_an_account_outside_the_grant_is_denied_like_a_missing_one()
    {
        Mailboxes mailboxes = await SetUpAsync();

        MailboxToolResult other = await _fixture.InvokeAsync(MailboxToolNames.SearchMail, $$"""{"query":"invoice","account":"{{MailboxToolIds.Format(mailboxes.Other)}}"}""");
        MailboxToolResult missing = await _fixture.InvokeAsync(MailboxToolNames.SearchMail, """{"query":"invoice","account":"a:999"}""");
        MailboxToolResult malformed = await _fixture.InvokeAsync(MailboxToolNames.CountMail, """{"query":"invoice","account":"me@example.com"}""");
        MailboxToolResult counted = await _fixture.InvokeAsync(MailboxToolNames.CountMail, $$"""{"query":"invoice","account":"{{MailboxToolIds.Format(mailboxes.Other)}}"}""");

        foreach (MailboxToolResult result in new[] { other, missing, malformed, counted })
        {
            Assert.Equal(MailboxToolOutcome.Denied, result.Outcome);
            Assert.Equal(Denied, result.Text);
            Assert.Equal(0, result.ItemCount);
        }
    }

    [Fact]
    public async Task An_account_term_cannot_reach_an_account_outside_the_grant()
    {
        await SetUpAsync();

        MailboxToolResult result = await _fixture.InvokeAsync(MailboxToolNames.SearchMail, """{"query":"invoice account:other@example.net"}""");
        MailboxToolResult counted = await _fixture.InvokeAsync(MailboxToolNames.CountMail, """{"query":"invoice account:other@example.net"}""");

        Assert.Equal(MailboxToolOutcome.Allowed, result.Outcome);
        Assert.Empty(result.Threads);
        Assert.Equal(0, counted.ItemCount);
    }

    [Fact]
    public async Task An_invalid_query_returns_the_term_and_the_reason()
    {
        await SetUpAsync();

        MailboxToolResult result = await _fixture.InvokeAsync(MailboxToolNames.SearchMail, """{"query":"invoice after:2026-13-45"}""");
        MailboxToolResult counted = await _fixture.InvokeAsync(MailboxToolNames.CountMail, """{"query":"is:important"}""");

        Assert.Equal(MailboxToolOutcome.InvalidArguments, result.Outcome);
        Assert.Contains("The term \"after:2026-13-45\" is not a valid date", result.Text, StringComparison.Ordinal);
        Assert.Empty(result.Threads);
        Assert.Equal(MailboxToolOutcome.InvalidArguments, counted.Outcome);
        Assert.Contains("unsupported is: or has: value", counted.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_location_that_is_excluded_or_outside_the_grant_reads_as_unknown()
    {
        Mailboxes mailboxes = await SetUpAsync();
        await _fixture.CollectionAsync(mailboxes.Other, "Secret project");

        MailboxToolResult excluded = await _fixture.InvokeAsync(MailboxToolNames.SearchMail, """{"query":"in:Junk"}""");
        MailboxToolResult elsewhere = await _fixture.InvokeAsync(MailboxToolNames.SearchMail, """{"query":"in:\"Secret project\""}""");
        MailboxToolResult missing = await _fixture.InvokeAsync(MailboxToolNames.SearchMail, """{"query":"in:\"No such folder\""}""");

        foreach (MailboxToolResult result in new[] { excluded, elsewhere, missing })
        {
            Assert.Equal(MailboxToolOutcome.InvalidArguments, result.Outcome);
            Assert.Contains("does not name a folder, label or role you may access", result.Text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_trash_can_be_searched_when_it_is_not_excluded()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage trashed = await _fixture.DeliverAsync(account.Id, account.Trash, new TestMail("Old invoice"));
        await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("New invoice") { Minute = 5 });
        _fixture.Grant(MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(account.Id, account.Junk));

        MailboxToolResult result = await _fixture.InvokeAsync(MailboxToolNames.SearchMail, """{"query":"invoice in:trash"}""");

        Assert.Equal([trashed.Thread], result.Threads);
    }

    [Fact]
    public async Task Without_a_grant_nothing_matches()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Invoice"));

        MailboxToolResult search = await _fixture.InvokeAsync(MailboxToolNames.SearchMail, """{"query":"invoice"}""");
        MailboxToolResult count = await _fixture.InvokeAsync(MailboxToolNames.CountMail, """{"query":"invoice"}""");

        Assert.Equal(MailboxToolOutcome.Allowed, search.Outcome);
        Assert.Empty(search.Threads);
        Assert.Contains("No matching threads.", search.Text, StringComparison.Ordinal);
        Assert.Equal(0, count.ItemCount);
    }

    [Fact]
    public async Task A_thread_summary_shows_senders_subject_date_count_and_unread_state()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(
            account.Id,
            account.Inbox,
            new TestMail("Quarterly invoice") { From = new EmailAddress("Bob", "bob@example.org"), Minute = 90, Flags = PlacementFlagSet.None });
        _fixture.Grant(MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(account.Id));

        MailboxToolResult result = await _fixture.InvokeAsync(MailboxToolNames.SearchMail, """{"query":"invoice"}""");

        string thread = MailboxToolIds.Format(mail.Thread);
        Assert.Contains($"- {thread} (account {MailboxToolIds.Format(account.Id)}, 1 message, unread, last 2026-12-01T09:30:00+08:00)", result.Text, StringComparison.Ordinal);
        Assert.Contains($"<email id=\"{thread}\">\nFrom: Bob <bob@example.org>\nSubject: Quarterly invoice\n</email>", result.Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// 授權的帳號中三個符合的討論串（收件匣，較舊），排除的垃圾郵件中五個（較新），未授權的帳號中五個（最新）。
    /// </summary>
    private async Task<Mailboxes> SetUpAsync()
    {
        ImapAccount open = await _fixture.ImapAccountAsync("me@example.com");
        ImapAccount other = await _fixture.ImapAccountAsync("other@example.net");
        var visible = new List<ThreadId>();
        for (int i = 0; i < 3; i++)
        {
            visible.Add((await _fixture.DeliverAsync(open.Id, open.Inbox, new TestMail($"Visible invoice {i}") { Minute = i })).Thread);
        }

        for (int i = 0; i < 5; i++)
        {
            await _fixture.DeliverAsync(open.Id, open.Junk, new TestMail($"Junk invoice {i}") { Minute = 10 + i });
            await _fixture.DeliverAsync(other.Id, other.Inbox, new TestMail($"Other invoice {i}") { Minute = 20 + i });
        }

        _fixture.Grant(MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(open.Id, open.Junk));
        return new Mailboxes(open.Id, other.Id, visible);
    }

    [GeneratedRegex("cursor \"([0-9]+\\.[0-9]+)\"")]
    private static partial Regex Cursor();

    private sealed record Mailboxes(AccountId Open, AccountId Other, List<ThreadId> Visible);
}
