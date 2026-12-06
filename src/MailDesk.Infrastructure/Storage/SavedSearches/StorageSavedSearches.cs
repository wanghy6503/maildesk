using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MailDesk.Infrastructure.Storage.SavedSearches;

/// <summary>
/// 以郵件資料庫實作的已儲存的搜尋與最近的搜尋。每個寫入是一個互動優先級、來源為本機操作的交易；
/// 這兩張表不屬於郵件，寫入不產生郵件的變更。
/// </summary>
public sealed class StorageSavedSearches : ISavedSearchStore, IRecentSearchStore
{
    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly TimeProvider _time;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="writer">寫入者。</param>
    /// <param name="time">建立與最後使用的時間。</param>
    public StorageSavedSearches(IStorageReader reader, IStorageWriter writer, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(time);
        _reader = reader;
        _writer = writer;
        _time = time;
    }

    public event EventHandler? Changed;

    public Task<IReadOnlyList<SavedSearch>> ListAsync(CancellationToken cancellationToken = default) =>
        _reader.ReadAsync<IReadOnlyList<SavedSearch>>(
            (connection, transaction) => [.. connection.Query<(long Id, string Name, string Query, string Scope)>(
                    "SELECT id, name, query_text, scope FROM saved_search ORDER BY sort_order, id",
                    transaction: transaction)
                .Select(row => new SavedSearch(new SavedSearchId(row.Id), row.Name, row.Query, SearchScopeJson.Read(row.Scope)))],
            cancellationToken);

    public async Task<SavedSearch> CreateAsync(string name, string queryText, MailboxView scope, CancellationToken cancellationToken = default)
    {
        string trimmedName = Required(name, nameof(name));
        string query = Required(queryText, nameof(queryText));
        ArgumentNullException.ThrowIfNull(scope);
        string json = SearchScopeJson.Write(scope);
        long id = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => t.Int64(
                """
                INSERT INTO saved_search (name, query_text, scope, sort_order, created_at)
                VALUES (@name, @query, @scope, (SELECT coalesce(max(sort_order), -1) + 1 FROM saved_search), @now)
                RETURNING id
                """,
                ("@name", trimmedName),
                ("@query", query),
                ("@scope", json),
                ("@now", _time.GetUtcNow().ToUnixTimeMilliseconds())),
            cancellationToken).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
        return new SavedSearch(new SavedSearchId(id), trimmedName, query, SearchScopeJson.Read(json));
    }

    public Task<bool> RenameAsync(SavedSearchId id, string name, CancellationToken cancellationToken = default)
    {
        string trimmed = Required(name, nameof(name));
        return UpdateAsync(t => t.Execute("UPDATE saved_search SET name = @name WHERE id = @id", ("@name", trimmed), ("@id", id.Value)) > 0, cancellationToken);
    }

    public Task<bool> ChangeScopeAsync(SavedSearchId id, MailboxView scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        string json = SearchScopeJson.Write(scope);
        return UpdateAsync(t => t.Execute("UPDATE saved_search SET scope = @scope WHERE id = @id", ("@scope", json), ("@id", id.Value)) > 0, cancellationToken);
    }

    public Task<bool> DeleteAsync(SavedSearchId id, CancellationToken cancellationToken = default) =>
        UpdateAsync(t => t.Execute("DELETE FROM saved_search WHERE id = @id", ("@id", id.Value)) > 0, cancellationToken);

    public Task<bool> MoveAsync(SavedSearchId id, int index, CancellationToken cancellationToken = default) =>
        UpdateAsync(
            t =>
            {
                List<long> order = t.Query("SELECT id FROM saved_search ORDER BY sort_order, id", reader => reader.GetInt64(0));
                if (!order.Remove(id.Value))
                {
                    return false;
                }

                order.Insert(Math.Clamp(index, 0, order.Count), id.Value);

                // 重新編號為連續的整數，之後的新增一律排在最後
                for (int i = 0; i < order.Count; i++)
                {
                    t.Execute("UPDATE saved_search SET sort_order = @order WHERE id = @id", ("@order", i), ("@id", order[i]));
                }

                return true;
            },
            cancellationToken);

    Task<IReadOnlyList<RecentSearch>> IRecentSearchStore.ListAsync(CancellationToken cancellationToken) =>
        _reader.ReadAsync<IReadOnlyList<RecentSearch>>(
            (connection, transaction) => [.. connection.Query<(string Query, string Scope, long LastUsed)>(
                    "SELECT query_text, scope, last_used_at FROM recent_search ORDER BY last_used_at DESC, id DESC LIMIT @limit",
                    new { limit = IRecentSearchStore.Capacity },
                    transaction)
                .Select(row => new RecentSearch(row.Query, SearchScopeJson.Read(row.Scope), DateTimeOffset.FromUnixTimeMilliseconds(row.LastUsed)))],
            cancellationToken);

    public Task RecordAsync(string queryText, MailboxView scope, CancellationToken cancellationToken = default)
    {
        string query = Required(queryText, nameof(queryText));
        ArgumentNullException.ThrowIfNull(scope);
        string json = SearchScopeJson.Write(scope);
        return _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                t.Execute(
                    """
                    INSERT INTO recent_search (query_text, scope, last_used_at) VALUES (@query, @scope, @now)
                    ON CONFLICT (query_text, scope) DO UPDATE SET last_used_at = excluded.last_used_at
                    """,
                    ("@query", query),
                    ("@scope", json),
                    ("@now", _time.GetUtcNow().ToUnixTimeMilliseconds()));

                // 只保留最近使用的幾筆；時間相同時較晚寫入的（識別碼較大）比較新
                return t.Execute(
                    """
                    DELETE FROM recent_search WHERE id NOT IN
                        (SELECT id FROM recent_search ORDER BY last_used_at DESC, id DESC LIMIT @limit)
                    """,
                    ("@limit", IRecentSearchStore.Capacity));
            },
            cancellationToken);
    }

    public Task ClearAsync(CancellationToken cancellationToken = default) =>
        _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => t.Execute("DELETE FROM recent_search"),
            cancellationToken);

    private async Task<bool> UpdateAsync(Func<IWriteTransaction, bool> work, CancellationToken cancellationToken)
    {
        bool changed = await _writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, work, cancellationToken).ConfigureAwait(false);
        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return changed;
    }

    private static string Required(string value, string parameter)
    {
        ArgumentNullException.ThrowIfNull(value, parameter);
        string trimmed = value.Trim();
        return trimmed.Length > 0 ? trimmed : throw new ArgumentException("The value cannot be empty.", parameter);
    }
}

/// <summary>已儲存的搜尋與最近的搜尋的相依注入註冊。</summary>
public static class SavedSearchServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="ISavedSearchStore"/> 與 <see cref="IRecentSearchStore"/>（同一個單一實例）。
    /// 需要容器中已有郵件儲存的註冊（讀取與寫入者）；已註冊過時不覆寫。
    /// </summary>
    public static IServiceCollection AddSavedSearches(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(provider => new StorageSavedSearches(
            provider.GetRequiredService<IStorageReader>(),
            provider.GetRequiredService<IStorageWriter>(),
            provider.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<ISavedSearchStore>(provider => provider.GetRequiredService<StorageSavedSearches>());
        services.TryAddSingleton<IRecentSearchStore>(provider => provider.GetRequiredService<StorageSavedSearches>());
        return services;
    }
}
