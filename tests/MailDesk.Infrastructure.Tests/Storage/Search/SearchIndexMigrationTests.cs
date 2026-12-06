using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Storage.Search;

/// <summary>
/// 全文索引第二版的移轉：從前一版的資料庫升級後，主要索引以新的欄位重建、變體索引與索引狀態建立，
/// 舊的索引列不再存在，所以既有的每封郵件都要由背景補上；補上之後新的欄位（附件檔名）找得到。
/// </summary>
public sealed class SearchIndexMigrationTests
{
    private const int PreviousVersion = 8;

    private static readonly string[] MainColumns = ["subject", "sender", "recipients", "body", "attachments"];

    private static readonly string[] VariantColumns = ["subject", "body", "attachments"];

    [Fact]
    public void The_migration_follows_the_previous_version()
    {
        Assert.Contains(StorageSchema.Migrations, m => m.Version == PreviousVersion + 1 && m.Name == "search_index");
    }

    [Fact]
    public async Task Upgrading_rebuilds_the_indexes_with_the_new_columns_and_leaves_every_existing_message_to_the_backfill()
    {
        using StorageScratch scratch = new StorageScratch().WithDatabase([.. StorageSchema.Migrations.Where(m => m.Version <= PreviousVersion)]);
        CancellationToken token = TestContext.Current.CancellationToken;
        var store = new MailStore(TimeProvider.System);
        MessageId[] messages;
        using (StorageWriter writer = scratch.Writer(participants: [store]))
        {
            messages = await writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, t =>
            {
                AccountId account = store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
                FolderId inbox = store.UpsertCollection(t, account, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
                var ids = new MessageId[3];
                for (int i = 0; i < ids.Length; i++)
                {
                    MessagePart[] parts =
                    [
                        new("1", "text/plain", PartRole.Body) { Charset = "utf-8" },
                        new("2", "application/pdf", PartRole.Attachment) { FileName = $"季度報表{i}.pdf" },
                    ];
                    ids[i] = store.WriteMessage(t, account, TestMail.Message($"<m{i}@x>", subject: $"舊信 {i}", received: MailFixture.Start.AddMinutes(i), parts: parts)).Id;
                    store.UpsertPlacement(t, ids[i], inbox, 1, i + 1, PlacementFlagSet.None);
                }

                return ids;
            }, token);
        }

        // 前一版的增量維護寫入的索引列（含保留給變體的欄位）
        using (SqliteConnection connection = scratch.Connections.OpenWriteConnection())
        {
            connection.Execute(
                "INSERT INTO search_unigram (rowid, subject, sender, recipients, body, variants) VALUES (@Id, ' 舊  信 ', '', '', '', '')",
                messages.Select(m => new { Id = m.Value }));
        }

        MigrationResult result = scratch.Runner(StorageSchema.Migrations).Migrate();

        Assert.Equal(PreviousVersion, result.PreviousVersion);
        Assert.Equal(StorageSchema.LatestVersion, result.CurrentVersion);
        Assert.NotNull(result.BackupPath);
        using (SqliteConnection connection = scratch.Connections.OpenReadConnection())
        {
            Assert.Equal(MainColumns, Columns(connection, "search_unigram"));
            Assert.Equal(MainColumns, Columns(connection, "search_trigram"));
            Assert.Equal(VariantColumns, Columns(connection, "search_variant_unigram"));
            Assert.Equal(VariantColumns, Columns(connection, "search_variant_trigram"));
            AssertContentlessFts(connection, "search_unigram", "tokenize = 'unicode61 remove_diacritics 2'");
            AssertContentlessFts(connection, "search_trigram", "tokenize = 'trigram remove_diacritics 1'");
            AssertContentlessFts(connection, "search_variant_unigram", "tokenize = 'unicode61 remove_diacritics 2'");
            AssertContentlessFts(connection, "search_variant_trigram", "tokenize = 'trigram remove_diacritics 1'");

            Assert.Equal(
                ["message_id|INTEGER|0|1", "index_version|INTEGER|1|0", "body_indexed|INTEGER|1|0", "variants_version|TEXT|0|0"],
                connection.Query<string>("SELECT name || '|' || type || '|' || \"notnull\" || '|' || pk FROM pragma_table_info('search_document') ORDER BY cid"));
            Assert.Equal(
                "message|message_id|id|CASCADE",
                connection.QuerySingle<string>("SELECT \"table\" || '|' || \"from\" || '|' || \"to\" || '|' || on_delete FROM pragma_foreign_key_list('search_document')"));

            Assert.Empty(connection.Query<long>("SELECT rowid FROM search_unigram"));
            Assert.Empty(connection.Query<long>("SELECT rowid FROM search_trigram"));
            Assert.Equal(0, connection.QuerySingle<long>("SELECT count(*) FROM search_document"));
            Assert.Equal("ok", connection.QuerySingle<string>("PRAGMA integrity_check"));
        }

        // 既有的郵件都在補上的範圍內，補上之後以新的欄位找得到
        var content = new ContentStore(Path.Combine(scratch.Root, "content"), NullLogger<ContentStore>.Instance);
        var index = new SearchIndex(content);
        using StorageWriter upgraded = scratch.Writer(participants: [store, index]);
        using StorageReader reader = scratch.Reader();
        var progress = new List<SearchIndexProgress>();

        int rewritten = await index.BackfillAsync(upgraded, new InlineProgress<SearchIndexProgress>(progress.Add), token);

        Assert.Equal(messages.Length, rewritten);
        Assert.Equal([new SearchIndexProgress(0, messages.Length, IsBackfilling: false)], progress);
        Assert.Equal([.. messages.Reverse()], await reader.ReadAsync((c, t) => SearchQuery.FindMessages(c, t, "季度報表", 10), token));
        Assert.Equal([messages[1]], await reader.ReadAsync((c, t) => SearchQuery.FindMessages(c, t, "報表1.pdf", 10), token));
        Assert.Equal(
            [.. messages.Select(m => $"{m.Value}|{SearchIndex.CurrentVersion}|0|")],
            await reader.ReadAsync((c, t) => c.Query<string>("SELECT message_id || '|' || index_version || '|' || body_indexed || '|' || ifnull(variants_version, '') FROM search_document ORDER BY message_id", transaction: t).AsList(), token));
    }

    [Fact]
    public async Task Index_status_is_deleted_with_its_message_by_the_foreign_key()
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        StoredMessage stored = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>", subject: "串聯"), uid: 1);
        Assert.Equal(1, fixture.Connection.QuerySingle<long>("SELECT count(*) FROM search_document"));

        // 不經由寫入路徑直接刪除郵件：外鍵仍然刪除它的索引狀態
        fixture.Connection.Execute("DELETE FROM message WHERE id = @Id", new { Id = stored.Id.Value });

        Assert.Equal(0, fixture.Connection.QuerySingle<long>("SELECT count(*) FROM search_document"));
        Assert.Throws<SqliteException>(() => fixture.Connection.Execute(
            "INSERT INTO search_document (message_id, index_version, body_indexed) VALUES (@Id, 1, 0)",
            new { Id = stored.Id.Value }));
    }

    [Theory]
    [InlineData("INSERT INTO search_document (message_id, index_version, body_indexed) VALUES (@Id, 0, 0)")]
    [InlineData("INSERT INTO search_document (message_id, index_version, body_indexed) VALUES (@Id, 1, 2)")]
    [InlineData("INSERT INTO search_document (message_id, index_version, body_indexed, variants_version) VALUES (@Id, 1, 0, '')")]
    [InlineData("INSERT INTO search_document (message_id, index_version, body_indexed) VALUES (@Id, 'one', 0)")]
    public async Task Index_status_rows_that_break_the_schema_are_rejected(string sql)
    {
        using var fixture = new SearchFixture();
        (AccountId account, FolderId inbox) = await fixture.SetupAsync();
        StoredMessage stored = await fixture.DeliverAsync(account, inbox, TestMail.Message("<a@x>"), uid: 1);
        fixture.Connection.Execute("DELETE FROM search_document");

        Assert.Throws<SqliteException>(() => fixture.Connection.Execute(sql, new { Id = stored.Id.Value }));
    }

    private static string[] Columns(SqliteConnection connection, string table) =>
        [.. connection.Query<string>("SELECT name FROM pragma_table_info(@Table) ORDER BY cid", new { Table = table })];

    private static void AssertContentlessFts(SqliteConnection connection, string table, string tokenizer)
    {
        string sql = connection.QuerySingle<string>("SELECT sql FROM sqlite_schema WHERE name = @Table", new { Table = table });
        Assert.StartsWith("CREATE VIRTUAL TABLE " + table + " USING fts5", sql, StringComparison.Ordinal);
        Assert.Contains("content = ''", sql, StringComparison.Ordinal);
        Assert.Contains("contentless_delete = 1", sql, StringComparison.Ordinal);
        Assert.Contains(tokenizer, sql, StringComparison.Ordinal);
    }
}
