using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.SavedSearches;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Storage.SavedSearches;

/// <summary>
/// 已儲存的搜尋（新增、重新命名、改變範圍、刪除、調整順序）與最近的搜尋（同一筆只更新時間、最多十筆、清除），
/// 以及範圍的 JSON 往返與無法解析時的退回。
/// </summary>
public sealed class SavedSearchStoreTests : IDisposable
{
    private static readonly AccountId Work = new(1);
    private static readonly MailboxView WorkInbox = new(MailboxViewKind.Folder, Work, new FolderId(7)) { Filter = ThreadFilter.Unread };

    private readonly StorageScratch _scratch = new StorageScratch().WithDatabase(StorageSchema.Migrations);
    private readonly StorageWriter _writer;
    private readonly StorageReader _reader;
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero));
    private readonly StorageSavedSearches _store;
    private int _changed;

    public SavedSearchStoreTests()
    {
        _writer = _scratch.Writer();
        _reader = _scratch.Reader();
        _store = new StorageSavedSearches(_reader, _writer, _time);
        _store.Changed += (_, _) => _changed++;
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IRecentSearchStore Recent => _store;

    public void Dispose()
    {
        _writer.Dispose();
        _reader.Dispose();
        _scratch.Dispose();
    }

    [Fact]
    public async Task A_saved_search_keeps_its_trimmed_name_query_and_scope_without_the_search_text()
    {
        SavedSearch created = await _store.CreateAsync("  季報  ", " from:boss@example.com 季報 ", WorkInbox with { SearchText = "ignored", SearchIncludesTrashAndSpam = true }, Token);

        SavedSearch listed = Assert.Single(await _store.ListAsync(Token));
        Assert.Equal(created, listed);
        Assert.Equal("季報", listed.Name);
        Assert.Equal("from:boss@example.com 季報", listed.QueryText);
        Assert.Equal(WorkInbox with { SearchIncludesTrashAndSpam = true }, listed.Scope);
        Assert.False(listed.Scope.IsSearch);
        Assert.Equal(1, _changed);
    }

    [Fact]
    public async Task Saved_searches_are_renamed_rescoped_and_deleted_and_report_whether_they_still_exist()
    {
        SavedSearch search = await _store.CreateAsync("季報", "季報", WorkInbox, Token);

        Assert.True(await _store.RenameAsync(search.Id, " 每季報告 ", Token));
        Assert.True(await _store.ChangeScopeAsync(search.Id, new MailboxView(MailboxViewKind.AllMail), Token));
        SavedSearch changed = Assert.Single(await _store.ListAsync(Token));
        Assert.Equal(("每季報告", new MailboxView(MailboxViewKind.AllMail)), (changed.Name, changed.Scope));

        Assert.True(await _store.DeleteAsync(search.Id, Token));
        Assert.Empty(await _store.ListAsync(Token));
        Assert.False(await _store.RenameAsync(search.Id, "x", Token));
        Assert.False(await _store.DeleteAsync(search.Id, Token));
        Assert.False(await _store.MoveAsync(search.Id, 0, Token));
        Assert.Equal(4, _changed);
    }

    [Fact]
    public async Task New_searches_go_last_and_moving_one_keeps_the_relative_order_of_the_others()
    {
        SavedSearch a = await _store.CreateAsync("A", "a", WorkInbox, Token);
        SavedSearch b = await _store.CreateAsync("B", "b", WorkInbox, Token);
        SavedSearch c = await _store.CreateAsync("C", "c", WorkInbox, Token);

        Assert.True(await _store.MoveAsync(c.Id, 0, Token));
        Assert.Equal(["C", "A", "B"], Names(await _store.ListAsync(Token)));

        Assert.True(await _store.MoveAsync(c.Id, 99, Token));
        Assert.Equal(["A", "B", "C"], Names(await _store.ListAsync(Token)));

        Assert.True(await _store.MoveAsync(a.Id, 1, Token));
        await _store.CreateAsync("D", "d", WorkInbox, Token);
        Assert.Equal(["B", "A", "C", "D"], Names(await _store.ListAsync(Token)));
        Assert.NotEqual(a.Id, b.Id);
    }

    [Theory]
    [InlineData("", "q")]
    [InlineData("  ", "q")]
    [InlineData("name", " ")]
    public async Task A_saved_search_needs_a_name_and_a_query(string name, string query)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _store.CreateAsync(name, query, WorkInbox, Token));
        Assert.Empty(await _store.ListAsync(Token));
    }

    [Fact]
    public async Task Running_the_same_search_again_only_moves_it_to_the_top()
    {
        await Recent.RecordAsync("季報", WorkInbox, Token);
        _time.Advance(TimeSpan.FromMinutes(1));
        await Recent.RecordAsync("合約", WorkInbox, Token);
        _time.Advance(TimeSpan.FromMinutes(1));
        await Recent.RecordAsync("季報", WorkInbox with { SearchText = "季報" }, Token);
        _time.Advance(TimeSpan.FromMinutes(1));
        await Recent.RecordAsync("季報", new MailboxView(MailboxViewKind.AllMail), Token);

        IReadOnlyList<RecentSearch> recent = await Recent.ListAsync(Token);

        Assert.Equal(["季報", "季報", "合約"], recent.Select(r => r.QueryText));
        Assert.Equal(new MailboxView(MailboxViewKind.AllMail), recent[0].Scope);
        Assert.Equal(WorkInbox, recent[1].Scope);
        Assert.Equal(_time.GetUtcNow().AddMinutes(-1), recent[1].LastUsedAt);
    }

    [Fact]
    public async Task Only_the_ten_most_recently_used_searches_are_kept_and_they_can_be_cleared()
    {
        for (int i = 0; i < 12; i++)
        {
            await Recent.RecordAsync($"q{i}", WorkInbox, Token);
            _time.Advance(TimeSpan.FromSeconds(1));
        }

        IReadOnlyList<RecentSearch> recent = await Recent.ListAsync(Token);
        Assert.Equal(IRecentSearchStore.Capacity, recent.Count);
        Assert.Equal(10, IRecentSearchStore.Capacity);
        Assert.Equal("q11", recent[0].QueryText);
        Assert.Equal("q2", recent[^1].QueryText);
        Assert.Equal(10, Count("SELECT count(*) FROM recent_search"));

        await Recent.ClearAsync(Token);
        Assert.Empty(await Recent.ListAsync(Token));
    }

    [Fact]
    public async Task An_unreadable_scope_opens_as_all_mail_instead_of_failing()
    {
        SavedSearch search = await _store.CreateAsync("x", "x", WorkInbox, Token);
        using (SqliteConnection connection = _scratch.Connections.OpenWriteConnection())
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE saved_search SET scope = '{\"kind\":\"somethingNew\"}' WHERE id = $id";
            command.Parameters.AddWithValue("$id", search.Id.Value);
            command.ExecuteNonQuery();
        }

        Assert.Equal(new MailboxView(MailboxViewKind.AllMail), Assert.Single(await _store.ListAsync(Token)).Scope);
    }

    [Theory]
    [InlineData("{\"kind\":\"folder\"}")]
    [InlineData("{\"kind\":\"starred\",\"folder\":3}")]
    [InlineData("{\"kind\":\"inbox\",\"filter\":2}")]
    [InlineData("[]")]
    public void Scope_json_that_does_not_describe_a_valid_view_reads_as_all_mail(string json)
    {
        Assert.Equal(new MailboxView(MailboxViewKind.AllMail), SearchScopeJson.Read(json));
    }

    [Fact]
    public void Scope_json_names_its_values_and_reads_back_the_same_view()
    {
        MailboxView label = new MailboxView(MailboxViewKind.Label, Work, new FolderId(9)) { Filter = ThreadFilter.HasAttachments };

        string json = SearchScopeJson.Write(label with { SearchText = "x" });

        Assert.Equal("{\"kind\":\"label\",\"account\":1,\"folder\":9,\"filter\":\"hasAttachments\",\"trashAndSpam\":false}", json);
        Assert.Equal(label, SearchScopeJson.Read(json));
        Assert.Equal(new MailboxView(MailboxViewKind.UnifiedInbox), SearchScopeJson.Read(SearchScopeJson.Write(new MailboxView(MailboxViewKind.UnifiedInbox))));
    }

    [Fact]
    public void The_tables_reject_empty_values_and_scope_text_that_is_not_json()
    {
        using SqliteConnection connection = _scratch.Connections.OpenWriteConnection();

        Assert.Throws<SqliteException>(() => Execute(connection, "INSERT INTO saved_search (name, query_text, scope, sort_order, created_at) VALUES (' ', 'q', '{}', 0, 0)"));
        Assert.Throws<SqliteException>(() => Execute(connection, "INSERT INTO saved_search (name, query_text, scope, sort_order, created_at) VALUES ('n', '', '{}', 0, 0)"));
        Assert.Throws<SqliteException>(() => Execute(connection, "INSERT INTO saved_search (name, query_text, scope, sort_order, created_at) VALUES ('n', 'q', 'not json', 0, 0)"));
        Assert.Throws<SqliteException>(() => Execute(connection, "INSERT INTO recent_search (query_text, scope, last_used_at) VALUES ('q', 'not json', 0)"));
        Execute(connection, "INSERT INTO recent_search (query_text, scope, last_used_at) VALUES ('q', '{}', 0)");
        Assert.Throws<SqliteException>(() => Execute(connection, "INSERT INTO recent_search (query_text, scope, last_used_at) VALUES ('q', '{}', 1)"));
    }

    private static string[] Names(IReadOnlyList<SavedSearch> searches) => [.. searches.Select(s => s.Name)];

    private int Count(string sql)
    {
        using SqliteConnection connection = _scratch.Connections.OpenReadConnection();
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // 測試中的 SQL 都是常數
        command.CommandText = sql;
#pragma warning restore CA2100
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // 測試中的 SQL 都是常數
        command.CommandText = sql;
#pragma warning restore CA2100
        command.ExecuteNonQuery();
    }
}
