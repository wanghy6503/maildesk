using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.SavedSearches;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Storage.SavedSearches;

/// <summary>已儲存的搜尋的移轉：接在全文索引的移轉之後，升級既有的資料庫時建立兩張空的資料表，既有的資料不受影響。</summary>
public sealed class SavedSearchMigrationTests
{
    private const int PreviousVersion = 9;

    [Fact]
    public void The_migration_follows_the_search_index_migration()
    {
        Assert.Contains(StorageSchema.Migrations, m => m.Version == PreviousVersion && m.Name == "search_index");
        Assert.Contains(StorageSchema.Migrations, m => m.Version == PreviousVersion + 1 && m.Name == "saved_search");
    }

    [Fact]
    public async Task Upgrading_an_existing_database_adds_empty_tables_that_the_store_can_use()
    {
        using StorageScratch scratch = new StorageScratch().WithDatabase([.. StorageSchema.Migrations.Where(m => m.Version <= PreviousVersion)]);
        using (SqliteConnection connection = scratch.Connections.OpenWriteConnection())
        {
            connection.Execute("INSERT INTO account (address, display_name, identity_color, provider, sort_order, created_at) VALUES ('a@example.com', 'A', 1, 'imap', 0, 0)");
        }

        MigrationResult result = scratch.Runner(StorageSchema.Migrations).Migrate();

        Assert.Equal(PreviousVersion, result.PreviousVersion);
        Assert.Equal(StorageSchema.LatestVersion, result.CurrentVersion);
        using (SqliteConnection connection = scratch.Connections.OpenReadConnection())
        {
            Assert.Equal(1, connection.ExecuteScalar<int>("SELECT count(*) FROM account"));
            Assert.Equal(0, connection.ExecuteScalar<int>("SELECT count(*) FROM saved_search"));
            Assert.Equal(0, connection.ExecuteScalar<int>("SELECT count(*) FROM recent_search"));
        }

        CancellationToken token = TestContext.Current.CancellationToken;
        using StorageWriter writer = scratch.Writer();
        using StorageReader reader = scratch.Reader();
        var store = new StorageSavedSearches(reader, writer, TimeProvider.System);
        await store.CreateAsync("季報", "季報", new MailboxView(MailboxViewKind.AllMail), token);
        await ((IRecentSearchStore)store).RecordAsync("季報", new MailboxView(MailboxViewKind.AllMail), token);
        Assert.Single(await store.ListAsync(token));
        Assert.Single(await ((IRecentSearchStore)store).ListAsync(token));
    }
}
