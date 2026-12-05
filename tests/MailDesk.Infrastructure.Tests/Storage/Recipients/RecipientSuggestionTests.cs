using Dapper;
using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Recipients;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.Infrastructure.Tests.Storage.Recipients;

/// <summary>以收件者歷史實作的自動完成來源：分詞開頭的比對、跨帳號合併、有名稱者優先與筆數。</summary>
public sealed class RecipientSuggestionTests
{
    private static readonly AccountId Work = new(1);
    private static readonly AccountId Personal = new(2);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("ming", true)]
    [InlineData("MING", true)]
    [InlineData("wang", true)]
    [InlineData("exam", true)]
    [InlineData("xiao", true)]
    [InlineData("ing", false)]
    [InlineData("ample", false)]
    [InlineData(" ming ", true)]
    [InlineData("  ", false)]
    public void Matching_looks_at_the_start_of_the_name_the_address_and_each_of_their_words(string query, bool expected)
    {
        Assert.Equal(expected, RecipientMatching.Matches("Wang Xiaoming", "ming.wang@example.com", query));
    }

    [Fact]
    public void Matching_a_cjk_name_uses_its_beginning()
    {
        Assert.True(RecipientMatching.Matches("王小明", "ming@example.com", "王"));
        Assert.False(RecipientMatching.Matches("王小明", "ming@example.com", "小"));
    }

    [Fact]
    public async Task Suggestions_match_word_starts_keep_the_ranking_and_respect_the_limit()
    {
        var history = new FakeHistory();
        history.Add(Work, Ranked("amy@example.com", "Amy Chen", sent: 5));
        history.Add(Work, Ranked("ming.wang@example.com", "Ming", sent: 3));
        history.Add(Work, Ranked("chen.li@example.com", null, sent: 2));
        history.Add(Work, Ranked("bob@example.com", "Bob", sent: 1));
        var suggestions = new HistoryRecipientSuggestions(history);

        IReadOnlyList<RecipientSuggestion> chen = await suggestions.FindAsync([Work], "chen", 8, Token);
        IReadOnlyList<RecipientSuggestion> limited = await suggestions.FindAsync([Work], "e", 1, Token);

        Assert.Equal(["amy@example.com", "chen.li@example.com"], chen.Select(suggestion => suggestion.Address));
        Assert.Equal(["amy@example.com"], limited.Select(suggestion => suggestion.Address));
        Assert.All(history.Prefixes, prefix => Assert.Equal(string.Empty, prefix));
    }

    [Fact]
    public async Task Across_accounts_an_address_appears_once_with_its_name_and_the_best_rank()
    {
        var history = new FakeHistory();
        history.Add(Work, Ranked("ming@example.com", null, sent: 4, hour: 1));
        history.Add(Work, Ranked("mia@example.com", "Mia", sent: 3));
        history.Add(Personal, Ranked("MING@example.com", "Wang Ming", sent: 1, hour: 5));
        history.Add(Personal, Ranked("mike@example.com", "Mike", sent: 5));
        var suggestions = new HistoryRecipientSuggestions(history);

        IReadOnlyList<RecipientSuggestion> merged = await suggestions.FindAsync([Work, Personal], "mi", 8, Token);

        Assert.Equal(["mike@example.com", "ming@example.com", "mia@example.com"], merged.Select(suggestion => suggestion.Address));
        RecipientSuggestion ming = merged[1];
        Assert.Equal("Wang Ming", ming.DisplayName);
        Assert.Equal(40, ming.Score);
        Assert.Equal(MailFixture.Start.AddHours(5), ming.LastSeenAt);
    }

    [Fact]
    public void Merging_prefers_the_named_entry_of_the_higher_rank_when_both_have_names()
    {
        RecipientSuggestion[] candidates =
        [
            new("ming@example.com", "Ming", 3, MailFixture.Start),
            new("Ming@Example.com", "Wang Ming", 9, MailFixture.Start),
            new("ming@EXAMPLE.com", "  ", 20, MailFixture.Start),
        ];

        RecipientSuggestion merged = Assert.Single(RecipientMatching.Merge(candidates, 8));

        Assert.Equal("Wang Ming", merged.DisplayName);
        Assert.Equal(20, merged.Score);
    }

    [Fact]
    public async Task Empty_text_or_no_accounts_return_nothing_without_reading_the_history()
    {
        var history = new FakeHistory();
        history.Add(Work, Ranked("ming@example.com", "Ming", sent: 1));
        var suggestions = new HistoryRecipientSuggestions(history);

        Assert.Empty(await suggestions.FindAsync([Work], "  ", 8, Token));
        Assert.Empty(await suggestions.FindAsync([], "mi", 8, Token));
        Assert.Empty(history.Prefixes);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => suggestions.FindAsync([Work], "mi", 0, Token));
    }

    [Fact]
    public async Task The_adapter_reads_the_real_history_of_the_requested_account()
    {
        using var fixture = new RecipientFixture();
        AccountId account = await fixture.AddAccountAsync();
        AccountId other = await fixture.AddAccountAsync("other@example.com");
        Insert(fixture, account, "ming.wang@example.com", "Wang Ming", sent: 2);
        Insert(fixture, account, "amy@example.com", "Amy", sent: 9);
        Insert(fixture, other, "wang.li@example.com", "Li", sent: 9);

        IRecipientSuggestions suggestions = new ServiceCollection()
            .AddSingleton<IRecipientHistoryReader>(fixture.Reader)
            .AddRecipientSuggestions()
            .BuildServiceProvider()
            .GetRequiredService<IRecipientSuggestions>();

        IReadOnlyList<RecipientSuggestion> found = await suggestions.FindAsync([account], "wang", 8, Token);

        RecipientSuggestion ming = Assert.Single(found);
        Assert.Equal(("ming.wang@example.com", "Wang Ming", 20L), (ming.Address, ming.DisplayName, ming.Score));
    }

    private static RankedRecipient Ranked(string address, string? name, long sent, int hour = 0) =>
        new(address, name, sent, 0, MailFixture.Start.AddHours(hour));

    private static void Insert(RecipientFixture fixture, AccountId account, string address, string name, long sent) =>
        fixture.Connection.Execute(
            """
            INSERT INTO recipient (account_id, address, display_name, sent_count, received_count, last_seen_at)
            VALUES (@account, @address, @name, @sent, 0, @seenAt)
            """,
            new { account = account.Value, address, name, sent, seenAt = MailFixture.Start.ToUnixTimeMilliseconds() });

    /// <summary>依加入的順序（視為已排名）傳回紀錄的收件者歷史，並記下每次讀取的前綴。</summary>
    private sealed class FakeHistory : IRecipientHistoryReader
    {
        private readonly Dictionary<AccountId, List<RankedRecipient>> _rows = [];

        public List<string> Prefixes { get; } = [];

        public void Add(AccountId account, RankedRecipient recipient)
        {
            if (!_rows.TryGetValue(account, out List<RankedRecipient>? rows))
            {
                _rows[account] = rows = [];
            }

            rows.Add(recipient);
        }

        public Task<IReadOnlyList<RankedRecipient>> FindAsync(AccountId account, string prefix, int limit, CancellationToken cancellationToken = default)
        {
            Prefixes.Add(prefix);
            IReadOnlyList<RankedRecipient> rows = _rows.TryGetValue(account, out List<RankedRecipient>? found)
                ? [.. found.Where(row => row.Address.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Take(limit)]
                : [];
            return Task.FromResult(rows);
        }
    }
}
