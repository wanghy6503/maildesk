using System.Runtime.Versioning;
using System.Text;
using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.SingleInstance;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Integration.Tests.Mime;
using MailDesk.SyncCli;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.SyncCli;

/// <summary>
/// 命令列診斷的 <c>rebuild-search</c>：在設定檔的資料庫上清空並重寫全文索引與每封郵件的索引狀態，顯示進度；
/// 不接受參數；設定檔正被使用時不執行。不需要郵件伺服器，命令列在同一個程序中執行。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
[SupportedOSPlatform("windows")]
public sealed class RebuildSearchCommandTests : IDisposable
{
    private const int MessageCount = 450;

    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;
    private readonly int _previousHeaderLimit = MimeKit.ParserOptions.Default.MaxHeaderLength;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "maildesk-cli-tests", Guid.NewGuid().ToString("N"));

    private string Profile => Path.Combine(_root, "profile");

    public void Dispose()
    {
        MimeKit.ParserOptions.Default.MaxHeaderLength = _previousHeaderLimit;
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task Rebuild_search_rewrites_the_index_and_the_status_of_every_message_and_shows_the_progress()
    {
        ProfileLayout profile = ProfileLayout.Resolve(Profile);
        await SeedAsync(profile);
        using (SqliteConnection connection = new StorageConnectionFactory(profile.DatabaseFile).OpenWriteConnection())
        {
            // 索引被清空、索引狀態一部分遺失、一部分是另一個版本
            connection.Execute(
                """
                INSERT INTO search_unigram (search_unigram) VALUES ('delete-all');
                INSERT INTO search_trigram (search_trigram) VALUES ('delete-all');
                DELETE FROM search_document WHERE message_id % 2 = 0;
                UPDATE search_document SET index_version = @Version;
                """,
                new { Version = SearchIndex.CurrentVersion + 1 });
        }

        CliRun run = await RunAsync("--profile", Profile, "rebuild-search");

        Assert.True(run.Exit == SyncCliApp.Succeeded, run.ToString());
        Assert.Equal(
            [
                $"Rebuilding the search index of {MessageCount} messages.",
                $"  200/{MessageCount} (44%)",
                $"  400/{MessageCount} (88%)",
                $"  {MessageCount}/{MessageCount} (100%)",
                $"Rebuilt the search index of {MessageCount} messages.",
            ],
            Lines(run.Output));
        Assert.Empty(run.Error);

        using SqliteConnection check = new StorageConnectionFactory(profile.DatabaseFile).OpenReadConnection();
        Assert.Equal(
            check.Query<long>("SELECT id FROM message ORDER BY id"),
            check.Query<long>("SELECT message_id FROM search_document WHERE index_version = @Version ORDER BY message_id", new { Version = SearchIndex.CurrentVersion }));
        Assert.Equal(MessageCount / 2, check.QuerySingle<long>("SELECT count(*) FROM search_document WHERE body_indexed = 1"));
        Assert.Equal(MessageCount, SearchQuery.FindMessages(check, null, "季度報告", 1_000).Count);
        Assert.Single(SearchQuery.FindMessages(check, null, "附件7.pdf", 1_000));
        Assert.Single(SearchQuery.FindMessages(check, null, "invoice-0042", 1_000));
    }

    [Fact]
    public async Task Rebuild_search_of_an_empty_profile_reports_zero_messages()
    {
        CliRun run = await RunAsync("--profile", Profile, "rebuild-search");

        Assert.True(run.Exit == SyncCliApp.Succeeded, run.ToString());
        Assert.Equal(["Rebuilding the search index of 0 messages.", "Rebuilt the search index of 0 messages."], Lines(run.Output));
    }

    [Fact]
    public async Task Rebuild_search_takes_no_arguments_or_options()
    {
        CliRun extra = await RunAsync("--profile", Profile, "rebuild-search", "now");
        CliRun option = await RunAsync("--profile", Profile, "rebuild-search", "--until-idle");

        Assert.Equal(SyncCliApp.InvalidArguments, extra.Exit);
        Assert.Contains("Expected: rebuild-search.", extra.Error, StringComparison.Ordinal);
        Assert.Equal(SyncCliApp.InvalidArguments, option.Exit);
        Assert.Contains("--until-idle does not apply to this command.", option.Error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Profile));
    }

    [Fact]
    public async Task Rebuild_search_leaves_a_profile_in_use_untouched()
    {
        using SingleInstanceGuard running = SingleInstanceGuard.Acquire(ProfileLayout.Resolve(Profile).Root);
        Assert.True(running.IsPrimary);

        CliRun run = await RunAsync("--profile", Profile, "rebuild-search");

        Assert.Equal(SyncCliApp.Failed, run.Exit);
        Assert.Contains("is in use", run.Error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Profile));
    }

    /// <summary>
    /// 以產品的寫入路徑在設定檔中寫入郵件：每封有主旨、附件，一半的內文已下載；每 50 封一個交易。
    /// </summary>
    private async Task SeedAsync(ProfileLayout profile)
    {
        profile.EnsureCreated();
        var connections = new StorageConnectionFactory(profile.DatabaseFile);
        new MigrationRunner(connections, profile.BackupsDirectory, StorageSchema.Migrations, TimeProvider.System, NullLogger<MigrationRunner>.Instance).Migrate();
        var store = new MailStore(TimeProvider.System);
        var content = new ContentStore(profile.ContentDirectory, NullLogger<ContentStore>.Instance);
        using var writer = new StorageWriter(connections, [store, new SearchIndex(content)], TimeProvider.System, NullLogger<StorageWriter>.Instance);
        (AccountId account, FolderId inbox) = await writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, t =>
        {
            AccountId id = store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
            return (id, store.UpsertCollection(t, id, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox));
        }, _cancellationToken);

        var start = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        for (int first = 0; first < MessageCount; first += 50)
        {
            var batch = new List<(IncomingMessage Message, StoredContent? Body)>();
            for (int i = first; i < first + 50; i++)
            {
                IncomingMessage message = new()
                {
                    MessageIdHeader = $"<m{i}@example.com>",
                    Subject = $"季度報告 {i}",
                    Addresses = new MessageAddresses { From = [new EmailAddress(null, "sender@example.org")], To = [new EmailAddress(null, "me@example.com")] },
                    Date = start.AddMinutes(-i),
                    ReceivedAt = start.AddMinutes(-i),
                    Parts =
                    [
                        new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8" },
                        new MessagePart("2", "application/pdf", PartRole.Attachment) { FileName = $"附件{i}.pdf" },
                    ],
                };
                StoredContent? body = i % 2 == 0
                    ? await content.WriteAsync(Encoding.UTF8.GetBytes($"內文 invoice-{i:D4}"), _cancellationToken)
                    : null;
                batch.Add((message, body));
            }

            int uid = first;
            await writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, t =>
            {
                foreach ((IncomingMessage message, StoredContent? body) in batch)
                {
                    StoredMessage stored = store.WriteMessage(t, account, message);
                    store.UpsertPlacement(t, stored.Id, inbox, 1, ++uid, PlacementFlagSet.None);
                    if (body is { } downloaded)
                    {
                        store.WritePartContent(t, stored.Id, "1", downloaded.Hash.Value, downloaded.Length);
                    }
                }
            }, _cancellationToken);
        }
    }

    private static string[] Lines(string text) =>
        [.. text.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0)];

    private async Task<CliRun> RunAsync(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = await SyncCliApp.RunAsync(args, new StringReader(string.Empty), output, error, cancellationToken: _cancellationToken);
        SqliteConnection.ClearAllPools();
        return new CliRun(exit, output.ToString(), error.ToString());
    }

    private sealed record CliRun(int Exit, string Output, string Error)
    {
        public override string ToString() => $"exit {Exit}{Environment.NewLine}{Output}{Environment.NewLine}{Error}";
    }
}
