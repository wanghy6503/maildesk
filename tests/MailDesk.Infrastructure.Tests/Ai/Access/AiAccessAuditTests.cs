using Dapper;
using MailDesk.Core.Ai.Access;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Ai.Access;

/// <summary>稽核：每次呼叫一筆、分類正確、不含郵件內容、保留期限與筆數、讀取的篩選與清除。</summary>
public sealed class AiAccessAuditTests : IDisposable
{
    private readonly MailboxAccessFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Every_call_writes_one_record_with_its_outcome()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Hello") { Body = "Body" });
        StoredMessage junk = await _fixture.DeliverAsync(account.Id, account.Junk, new TestMail("Junk"));
        _fixture.Grant(MailboxAccessLevel.Organize, MailboxAccessFixture.Open(account.Id, account.Junk));
        string thread = MailboxToolIds.Format(mail.Thread);

        await _fixture.InvokeAsync(MailboxToolNames.GetThread, $$"""{"thread":"{{thread}}"}""", session: "chat-1");
        await _fixture.InvokeAsync(MailboxToolNames.GetThread, $$"""{"thread":"{{MailboxToolIds.Format(junk.Thread)}}"}""", session: "chat-1");
        await _fixture.InvokeAsync(MailboxToolNames.GetThread, """{"thread":"t:1","bogus":true}""", session: "chat-1");
        await _fixture.InvokeAsync(MailboxToolNames.ArchiveThreads, $$"""{"threads":["{{thread}}"]}""", session: "chat-1");
        await _fixture.InvokeAsync(MailboxToolNames.RequestSend, """{"account":"a:1","to":["bob@example.org"],"subject":"Hi","body":"Hello"}""", session: "chat-1");
        await _fixture.InvokeAsync("delete_everything", "{}", session: "chat-1");

        List<AiAccessAuditEntry> entries = [.. (await _fixture.AuditAsync()).Reverse()];

        Assert.Equal(6, entries.Count);
        Assert.All(entries, entry => Assert.Equal(AiClientKind.Assistant, entry.Client));
        Assert.All(entries, entry => Assert.Equal("chat-1", entry.SessionId));
        Assert.Equal(
            [
                (MailboxToolNames.GetThread, MailboxAccessLevel.ReadOnly, MailboxToolOutcome.Allowed, 1),
                (MailboxToolNames.GetThread, MailboxAccessLevel.ReadOnly, MailboxToolOutcome.Denied, 0),
                (MailboxToolNames.GetThread, MailboxAccessLevel.ReadOnly, MailboxToolOutcome.InvalidArguments, 0),
                (MailboxToolNames.ArchiveThreads, MailboxAccessLevel.Organize, MailboxToolOutcome.ProposalCreated, 1),
                (MailboxToolNames.RequestSend, MailboxAccessLevel.Send, MailboxToolOutcome.Denied, 0),
                ("delete_everything", MailboxAccessLevel.ReadOnly, MailboxToolOutcome.Denied, 0),
            ],
            entries.Select(e => (e.Tool, e.Level, e.Outcome, e.ItemCount)));
        Assert.Equal($"thread={thread} start=0 limit=20", entries[0].Arguments);
        Assert.Equal($"threads=1 [{thread}] proposal=p:1", entries[3].Arguments);
        Assert.StartsWith("invalid: ", entries[2].Arguments, StringComparison.Ordinal);
        Assert.Equal(MailboxAccessFixture.Start, entries[0].Time);
    }

    [Fact]
    public async Task A_failing_tool_is_recorded_as_an_error_and_returns_no_data()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Hello") { Attachments = [("a.txt", "text/plain", "secret text")] });
        _fixture.Grant(MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(account.Id));
        _fixture.Storage.Connection.Execute("DROP TABLE message_part");

        MailboxToolResult result = await _fixture.InvokeAsync(MailboxToolNames.GetAttachmentText, $$"""{"attachment":"{{MailboxToolIds.Format(mail.Id)}}/1"}""");

        Assert.Equal(MailboxToolOutcome.Error, result.Outcome);
        Assert.Equal("The tool failed; no data was returned.", result.Text);
        Assert.Equal(MailboxToolOutcome.Error, Assert.Single(await _fixture.AuditAsync()).Outcome);
    }

    [Fact]
    public async Task A_call_whose_audit_record_cannot_be_written_withholds_the_result()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Hello") { Body = "private body" });
        _fixture.Grant(MailboxAccessLevel.ReadOnly, MailboxAccessFixture.Open(account.Id));
        _fixture.Storage.Connection.Execute("DROP TABLE ai_access_audit");

        MailboxToolResult result = await _fixture.InvokeAsync(MailboxToolNames.GetMessage, $$"""{"message":"{{MailboxToolIds.Format(mail.Id)}}"}""");

        Assert.Equal(MailboxToolOutcome.Error, result.Outcome);
        Assert.DoesNotContain("private body", result.Text, StringComparison.Ordinal);
        Assert.Empty(result.Messages);
    }

    [Fact]
    public async Task Records_contain_no_mail_content_and_at_most_two_hundred_characters_of_a_query()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(
            account.Id,
            account.Inbox,
            new TestMail("Confidential merger") { From = new Core.Mailbox.EmailAddress("Ceo Name", "ceo@example.com"), Body = "The price is 42 million", Attachments = [("plan.txt", "text/plain", "step one")] });
        _fixture.Grant(MailboxAccessLevel.Send, MailboxAccessFixture.Open(account.Id));
        string message = MailboxToolIds.Format(mail.Id);
        string longQuery = "merger " + new string('q', 400);

        await _fixture.InvokeAsync(MailboxToolNames.GetMessage, $$"""{"message":"{{message}}"}""");
        await _fixture.InvokeAsync(MailboxToolNames.GetAttachmentText, $$"""{"attachment":"{{message}}/1"}""");
        await _fixture.InvokeAsync(MailboxToolNames.SearchMail, $$"""{"query":"{{longQuery}}"}""");
        await _fixture.InvokeAsync(MailboxToolNames.RequestSend, $$"""{"account":"{{MailboxToolIds.Format(account.Id)}}","to":["bob@example.org"],"subject":"Secret plan","body":"Wire the money"}""");
        await _fixture.InvokeAsync(MailboxToolNames.CreateReplyDraft, $$"""{"message":"{{message}}","body":"Agreed, wire it"}""");

        IReadOnlyList<AiAccessAuditEntry> entries = await _fixture.AuditAsync();
        string all = string.Join("\n", entries.Select(e => e.Arguments));
        foreach (string secret in new[] { "Confidential", "Ceo Name", "ceo@example.com", "42 million", "step one", "plan.txt", "bob@example.org", "Secret plan", "Wire the money", "Agreed" })
        {
            Assert.DoesNotContain(secret, all, StringComparison.Ordinal);
        }

        AiAccessAuditEntry search = Assert.Single(entries, e => e.Tool == MailboxToolNames.SearchMail);
        Assert.EndsWith("query=" + longQuery[..200], search.Arguments, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Records_older_than_thirty_days_are_removed_when_a_new_record_is_written()
    {
        await _fixture.Audit.RecordAsync(AiClientKind.Mcp, "old", MailboxToolNames.ListAccounts, MailboxAccessLevel.ReadOnly, MailboxToolOutcome.Allowed, 0, string.Empty, MailboxAccessFixture.Token);
        _fixture.Clock.Advance(TimeSpan.FromDays(29));
        await _fixture.Audit.RecordAsync(AiClientKind.Mcp, "recent", MailboxToolNames.ListAccounts, MailboxAccessLevel.ReadOnly, MailboxToolOutcome.Allowed, 0, string.Empty, MailboxAccessFixture.Token);
        _fixture.Clock.Advance(TimeSpan.FromDays(1) + TimeSpan.FromMinutes(1));

        await _fixture.Audit.RecordAsync(AiClientKind.Mcp, "new", MailboxToolNames.ListAccounts, MailboxAccessLevel.ReadOnly, MailboxToolOutcome.Allowed, 0, string.Empty, MailboxAccessFixture.Token);

        Assert.Equal(["new", "recent"], (await _fixture.AuditAsync()).Select(e => e.SessionId));
    }

    [Fact]
    public async Task Records_past_the_retention_period_are_not_read_even_before_the_next_write()
    {
        await _fixture.Audit.RecordAsync(AiClientKind.Mcp, "old", MailboxToolNames.ListAccounts, MailboxAccessLevel.ReadOnly, MailboxToolOutcome.Allowed, 0, string.Empty, MailboxAccessFixture.Token);
        _fixture.Clock.Advance(TimeSpan.FromDays(31));

        Assert.Empty(await _fixture.AuditAsync());
    }

    [Fact]
    public async Task Only_the_latest_ten_thousand_records_are_kept()
    {
        long at = MailboxAccessFixture.Start.ToUnixTimeMilliseconds();
        _fixture.Storage.Connection.Execute(
            """
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 10005)
            INSERT INTO ai_access_audit (at, client, session_id, tool, level, outcome, item_count, arguments)
            SELECT @at, 'assistant', 'bulk-' || i, 'list_accounts', 'read_only', 'allowed', 0, '' FROM n
            """,
            new { at });

        await _fixture.Audit.RecordAsync(AiClientKind.Assistant, "last", MailboxToolNames.ListAccounts, MailboxAccessLevel.ReadOnly, MailboxToolOutcome.Allowed, 0, string.Empty, MailboxAccessFixture.Token);

        Assert.Equal(IAiAccessAudit.RetentionCount, _fixture.Storage.Connection.ExecuteScalar<long>("SELECT count(*) FROM ai_access_audit"));
        Assert.Equal("bulk-7", _fixture.Storage.Connection.ExecuteScalar<string>("SELECT session_id FROM ai_access_audit ORDER BY id LIMIT 1"));
        Assert.Equal("last", _fixture.Storage.Connection.ExecuteScalar<string>("SELECT session_id FROM ai_access_audit ORDER BY id DESC LIMIT 1"));
    }

    [Fact]
    public async Task Reading_filters_by_client_and_time_and_pages_from_newest_to_oldest()
    {
        for (int i = 0; i < 5; i++)
        {
            await _fixture.Audit.RecordAsync(i % 2 == 0 ? AiClientKind.Mcp : AiClientKind.Assistant, $"s{i}", MailboxToolNames.ListAccounts, MailboxAccessLevel.ReadOnly, MailboxToolOutcome.Allowed, i, string.Empty, MailboxAccessFixture.Token);
            _fixture.Clock.Advance(TimeSpan.FromHours(1));
        }

        AiAccessAuditPage mcp = await _fixture.Audit.ReadAsync(new AiAccessAuditQuery(Client: AiClientKind.Mcp, Limit: 2), MailboxAccessFixture.Token);
        AiAccessAuditPage rest = await _fixture.Audit.ReadAsync(new AiAccessAuditQuery(Client: AiClientKind.Mcp, Before: mcp.NextBefore, Limit: 2), MailboxAccessFixture.Token);
        AiAccessAuditPage window = await _fixture.Audit.ReadAsync(
            new AiAccessAuditQuery(From: MailboxAccessFixture.Start.AddHours(1), To: MailboxAccessFixture.Start.AddHours(3)),
            MailboxAccessFixture.Token);

        Assert.Equal(["s4", "s2"], mcp.Entries.Select(e => e.SessionId));
        Assert.NotNull(mcp.NextBefore);
        Assert.Equal(["s0"], rest.Entries.Select(e => e.SessionId));
        Assert.Null(rest.NextBefore);
        Assert.Equal(["s2", "s1"], window.Entries.Select(e => e.SessionId));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _fixture.Audit.ReadAsync(new AiAccessAuditQuery(Limit: 0), MailboxAccessFixture.Token));
    }

    [Fact]
    public async Task Clearing_removes_the_records_of_one_client_or_all_of_them()
    {
        int changed = 0;
        _fixture.Audit.Changed += (_, _) => changed++;
        await _fixture.Audit.RecordAsync(AiClientKind.Mcp, "m", MailboxToolNames.ListAccounts, MailboxAccessLevel.ReadOnly, MailboxToolOutcome.Allowed, 0, string.Empty, MailboxAccessFixture.Token);
        await _fixture.Audit.RecordAsync(AiClientKind.Assistant, "a", MailboxToolNames.ListAccounts, MailboxAccessLevel.ReadOnly, MailboxToolOutcome.Allowed, 0, string.Empty, MailboxAccessFixture.Token);

        Assert.Equal(1, await _fixture.Audit.ClearAsync(AiClientKind.Mcp, MailboxAccessFixture.Token));
        Assert.Equal(["a"], (await _fixture.AuditAsync()).Select(e => e.SessionId));
        Assert.Equal(1, await _fixture.Audit.ClearAsync(null, MailboxAccessFixture.Token));
        Assert.Empty(await _fixture.AuditAsync());
        Assert.Equal(4, changed);
    }

    [Fact]
    public async Task A_cancelled_call_is_recorded_as_an_error_and_ends_with_the_cancellation()
    {
        ImapAccount account = await _fixture.ImapAccountAsync();
        StoredMessage mail = await _fixture.DeliverAsync(account.Id, account.Inbox, new TestMail("Hello"));
        _fixture.Grant(MailboxAccessLevel.Organize, MailboxAccessFixture.Open(account.Id));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(MailboxAccessFixture.Token);
        _fixture.Proposals.BeforeSubmit = token =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _fixture.Tools.InvokeAsync(
            new Core.Ai.Proposals.AiProposalOrigin(AiClientKind.Assistant, "s1", "Test agent"),
            MailboxToolNames.ArchiveThreads,
            $$"""{"threads":["{{MailboxToolIds.Format(mail.Thread)}}"]}""",
            cancellation.Token).AsTask());

        AiAccessAuditEntry entry = Assert.Single(await _fixture.AuditAsync());
        Assert.Equal(MailboxToolOutcome.Error, entry.Outcome);
        Assert.Equal("cancelled", entry.Arguments);
        Assert.Empty(_fixture.Proposals.Submitted);
    }

    [Fact]
    public async Task Overlong_session_and_tool_names_are_cut_to_the_stored_limits()
    {
        await _fixture.InvokeAsync(new string('x', 300), "{}", session: new string('s', 500));

        AiAccessAuditEntry entry = Assert.Single(await _fixture.AuditAsync());
        Assert.Equal(64, entry.Tool.Length);
        Assert.Equal(200, entry.SessionId.Length);
        Assert.Equal(MailboxToolOutcome.Denied, entry.Outcome);
    }
}
