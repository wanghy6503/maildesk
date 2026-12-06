using MailDesk.Core.Ai.Access;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Ai.Access;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Ai.Access;

/// <summary>「稽核」分頁：篩選、分頁、清除與新紀錄的提示；每一列的文字。</summary>
public sealed class AiAuditPageTests : IDisposable
{
    private readonly AiHarness _harness = new();
    private readonly FakeAudit _audit = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public async Task Records_are_listed_newest_first_with_localized_text_and_local_time()
    {
        _audit.Add(AiClientKind.Mcp, "f3b2c1d0e9a8", MailboxToolNames.SearchMail, MailboxAccessLevel.ReadOnly, MailboxToolOutcome.Allowed, 3, "query=\"invoice\"", hoursAgo: 2);
        _audit.Add(AiClientKind.Assistant, "conversation-1", MailboxToolNames.RequestSend, MailboxAccessLevel.Send, MailboxToolOutcome.ProposalCreated, 1, "account=a:1", hoursAgo: 1);

        AiAuditPageViewModel page = await OpenAsync();

        Assert.Equal(AiSettingsPageIds.Audit, page.Id);
        Assert.Equal("稽核", page.Title);
        Assert.Equal(2, page.Entries.Count);
        AiAuditEntryViewModel newest = page.Entries[0];
        Assert.Equal(("2026-12-24 14:30:00", "助手", "工作階段 conversa…", "request_send（寄送）", "已建立提案", "1", "account=a:1"),
            (newest.Time, newest.Client, newest.Session, newest.Tool, newest.Outcome, newest.Items, newest.Arguments));
        AiAuditEntryViewModel older = page.Entries[1];
        Assert.Equal(("外部代理（MCP）", "search_mail（唯讀）", "允許"), (older.Client, older.Tool, older.Outcome));
        Assert.False(older.IsRefused);
        Assert.Null(page.EmptyText);
        Assert.False(page.HasMore);
    }

    [Fact]
    public async Task Filters_by_client_and_period_read_again()
    {
        _audit.Add(AiClientKind.Mcp, "s", MailboxToolNames.GetThread, MailboxAccessLevel.ReadOnly, MailboxToolOutcome.Denied, 0, "thread=t:9", hoursAgo: 48);
        _audit.Add(AiClientKind.Assistant, "s", MailboxToolNames.ListAccounts, MailboxAccessLevel.ReadOnly, MailboxToolOutcome.Allowed, 1, string.Empty, hoursAgo: 1);
        AiAuditPageViewModel page = await OpenAsync();

        page.SelectedClient = page.Clients.Single(option => option.Value == AiClientKind.Mcp);
        Assert.Equal(["get_thread（唯讀）"], page.Entries.Select(entry => entry.Tool));
        Assert.True(page.Entries[0].IsRefused);
        Assert.Equal(AiClientKind.Mcp, _audit.Queries[^1].Client);

        page.SelectedPeriod = page.Periods.Single(option => option.Value == AiAuditPeriod.LastDay);
        Assert.Empty(page.Entries);
        Assert.Equal("沒有符合條件的紀錄。", page.EmptyText);
        Assert.Equal(FixedTimeProvider.Thursday.AddDays(-1), _audit.Queries[^1].From);
    }

    [Fact]
    public async Task More_records_are_loaded_page_by_page()
    {
        for (int i = 0; i < AiAuditPageViewModel.PageSize + 5; i++)
        {
            _audit.Add(AiClientKind.Mcp, "s", MailboxToolNames.CountMail, MailboxAccessLevel.ReadOnly, MailboxToolOutcome.Allowed, i, string.Empty, hoursAgo: 1);
        }

        AiAuditPageViewModel page = await OpenAsync();
        Assert.Equal(AiAuditPageViewModel.PageSize, page.Entries.Count);
        Assert.True(page.LoadMoreCommand.CanExecute(null));

        await page.LoadMoreCommand.ExecuteAsync(null);

        Assert.Equal(AiAuditPageViewModel.PageSize + 5, page.Entries.Count);
        Assert.Equal(page.Entries.Count, page.Entries.Select(entry => entry.Id).Distinct().Count());
        Assert.False(page.HasMore);
        Assert.False(page.LoadMoreCommand.CanExecute(null));
    }

    [Fact]
    public async Task New_records_are_only_announced_until_refreshed()
    {
        AiAuditPageViewModel page = await OpenAsync();

        _audit.Add(AiClientKind.Mcp, "s", MailboxToolNames.ListAccounts, MailboxAccessLevel.ReadOnly, MailboxToolOutcome.Allowed, 1, string.Empty, hoursAgo: 0);

        Assert.True(page.HasNewEntries);
        Assert.Empty(page.Entries);

        await page.RefreshCommand.ExecuteAsync(null);

        Assert.False(page.HasNewEntries);
        Assert.Single(page.Entries);
    }

    [Fact]
    public async Task Clearing_asks_first_and_clears_only_the_filtered_client()
    {
        _audit.Add(AiClientKind.Mcp, "s", MailboxToolNames.ListAccounts, MailboxAccessLevel.ReadOnly, MailboxToolOutcome.Allowed, 1, string.Empty, hoursAgo: 1);
        _audit.Add(AiClientKind.Assistant, "s", MailboxToolNames.ListAccounts, MailboxAccessLevel.ReadOnly, MailboxToolOutcome.Allowed, 1, string.Empty, hoursAgo: 1);
        AiAuditPageViewModel page = await OpenAsync();
        page.SelectedClient = page.Clients.Single(option => option.Value == AiClientKind.Mcp);

        Task clear = page.ClearCommand.ExecuteAsync(null);
        ConfirmationDialog dialog = _harness.Dialogs.Shown[^1].Dialog;
        Assert.Equal("「外部代理（MCP）」的稽核紀錄都會刪除，無法復原。", dialog.Message);
        Assert.Equal(ConfirmationChoice.Cancel, dialog.DefaultChoice);
        _harness.Answer(ConfirmationChoice.Primary);
        await clear;

        Assert.Equal([AiClientKind.Mcp], _audit.Cleared);
        Assert.Empty(page.Entries);
        Assert.Equal("已清除 1 筆紀錄。", page.Message);
        Assert.Single(_audit.Entries);
    }

    [Fact]
    public async Task A_failure_to_read_is_explained_on_the_page()
    {
        _audit.Fail = true;

        AiAuditPageViewModel page = await OpenAsync();

        Assert.Equal("無法讀取稽核紀錄。", page.Message);
        Assert.Single(_harness.Failures);
        Assert.Empty(page.Entries);
    }

    private async Task<AiAuditPageViewModel> OpenAsync()
    {
        var page = new AiAuditPageViewModel(_harness.Services, new AiAuditServices(_audit, _harness.Time), _harness.Context);
        await page.LoadAsync();
        return page;
    }

    /// <summary>記憶體中的稽核紀錄，依 <see cref="IAiAccessAudit"/> 的規則篩選與分頁。</summary>
    private sealed class FakeAudit : IAiAccessAudit
    {
        private long _next;

        public event EventHandler? Changed;

        public List<AiAccessAuditEntry> Entries { get; } = [];

        public List<AiAccessAuditQuery> Queries { get; } = [];

        public List<AiClientKind?> Cleared { get; } = [];

        public bool Fail { get; set; }

        public void Add(AiClientKind client, string session, string tool, MailboxAccessLevel level, MailboxToolOutcome outcome, int items, string arguments, int hoursAgo)
        {
            Entries.Add(new AiAccessAuditEntry(++_next, FixedTimeProvider.Thursday.AddHours(-hoursAgo), client, session, tool, level, outcome, items, arguments));
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public Task<AiAccessAuditPage> ReadAsync(AiAccessAuditQuery query, CancellationToken cancellationToken)
        {
            if (Fail)
            {
                throw new IOException("The database is locked.");
            }

            Queries.Add(query);
            AiAccessAuditEntry[] matching =
            [
                .. Entries
                    .Where(entry => query.Client is null || entry.Client == query.Client)
                    .Where(entry => query.From is null || entry.Time >= query.From)
                    .Where(entry => query.Before is null || entry.Id < query.Before)
                    .OrderByDescending(entry => entry.Id),
            ];
            AiAccessAuditEntry[] page = [.. matching.Take(query.Limit)];
            return Task.FromResult(new AiAccessAuditPage(page, matching.Length > query.Limit ? page[^1].Id : null));
        }

        public Task<int> ClearAsync(AiClientKind? client, CancellationToken cancellationToken)
        {
            Cleared.Add(client);
            int removed = Entries.RemoveAll(entry => client is null || entry.Client == client);
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.FromResult(removed);
        }
    }
}
