using System.Reflection;
using System.Text;
using Dapper;
using MailDesk.Core.Ai;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Maintenance;
using MailDesk.Infrastructure.Conversion;
using MailDesk.Infrastructure.LocalArchive;
using MailDesk.Infrastructure.Maintenance;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Storage.Signatures;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Maintenance;

/// <summary>
/// 用量與三種清除，在檔案中的郵件資料庫與真正的內容檔案區上：各類別的大小與實際的檔案一致（同一個檔案被多個來源參照時歸入使用者資料），
/// 每種清除只刪除它的類別，草稿、待寄與本機封存的內容永遠留著、仍然可以讀取，本機封存的郵件不被標回未下載。
/// </summary>
public sealed class StorageMaintenanceServiceTests : IDisposable
{
    private readonly StorageScratch _scratch = new StorageScratch().WithDatabase(StorageSchema.Migrations);
    private readonly ManualTime _time = new(MailFixture.Start);
    private readonly MailStore _store;
    private readonly StorageWriter _writer;
    private readonly StorageReader _reader;
    private readonly string _contentDirectory;

    // 上一次執行寫入的內容：本次執行的內容檔案區不知道它們，清除才可以刪除
    private readonly ContentStore _earlierRun;
    private readonly ContentStore _content;

    private readonly IContentReferenceSource[] _sources =
    [
        new MessagePartContentSource(),
        new RawMessageContentSource(),
        new DerivedContentReferenceSource(),
        new SubmissionContentSource(),
        new DraftAttachmentContentSource(),
        new LocalArchiveContentSource(),
        new ComposeAssetContentSource(),
    ];

    private Seeded _seeded = null!;

    public StorageMaintenanceServiceTests()
    {
        _store = new MailStore(_time);
        _writer = _scratch.Writer(_time, participants: [_store, new SearchIndex(new ContentStore(Path.Combine(_scratch.Root, "content"), NullLogger<ContentStore>.Instance))]);
        _reader = _scratch.Reader();
        _contentDirectory = Path.Combine(_scratch.Root, "content");
        _earlierRun = new ContentStore(_contentDirectory, NullLogger<ContentStore>.Instance);
        _content = new ContentStore(_contentDirectory, NullLogger<ContentStore>.Instance);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _writer.Dispose();
        _reader.Dispose();
        _scratch.Dispose();
    }

    [Fact]
    public async Task Each_category_matches_the_files_on_disk_and_a_file_shared_with_a_draft_being_edited_counts_as_user_data()
    {
        await SeedAsync();

        StorageUsage usage = await Service().MeasureAsync(Token);

        Assert.Equal(Usage(_seeded.MailBody, _seeded.MailRaw, _seeded.DraftBody), usage.DownloadedMail);
        Assert.Equal(Usage(_seeded.Derived), usage.DerivedContent);
        Assert.Equal(Usage(_seeded.Shared, _seeded.ArchiveRaw, _seeded.Attachment, _seeded.Snapshot), usage.UserData);
        Assert.Equal(Usage(_seeded.Orphan), usage.Unreferenced);
        Assert.Equal(Usage(Directory.EnumerateFiles(_contentDirectory, "*", SearchOption.AllDirectories).Select(path => new FileInfo(path).Length).ToArray()), usage.ContentTotal);

        long database = new[] { "", "-wal", "-shm" }.Select(suffix => new FileInfo(_scratch.DatabasePath + suffix)).Where(file => file.Exists).Sum(file => file.Length);
        Assert.Equal(database, usage.DatabaseBytes);
        Assert.NotNull(usage.SearchIndexBytes);
        Assert.InRange(usage.SearchIndexBytes.Value, 1, usage.DatabaseBytes);
        Assert.InRange(usage.AiResultCacheBytes, 1, usage.DatabaseBytes);
    }

    [Fact]
    public async Task Clearing_downloaded_mail_marks_only_server_mail_as_not_downloaded_and_keeps_drafts_outbox_and_local_archive_readable()
    {
        await SeedAsync();

        CacheClearResult result = await Service().ClearAsync(CacheKind.DownloadedMail, Token);

        // 一般郵件兩封（內文與完整原始內容）、與草稿共用附件的一封；伺服器上的草稿與本機封存不在範圍內
        Assert.Equal(3, result.RemovedEntries);
        Assert.Equal(2, result.DeletedFiles);
        Assert.Equal(_seeded.MailBody.Length + _seeded.MailRaw.Length, result.FreedBytes);
        Assert.False(Exists(_seeded.MailBody));
        Assert.False(Exists(_seeded.MailRaw));
        AssertReadable(_seeded.Shared, _seeded.ArchiveRaw, _seeded.Attachment, _seeded.Snapshot, _seeded.Derived, _seeded.DraftBody);
        Assert.True(Exists(_seeded.Orphan));

        Assert.Equal([0L, 0L, 0L], Scalars("SELECT download_state FROM message WHERE id IN @Ids ORDER BY id", new { Ids = _seeded.ServerMessages }));
        Assert.Equal(0, Scalar("SELECT count(*) FROM message_part WHERE content_hash IS NOT NULL AND message_id IN @Ids", new { Ids = _seeded.ServerMessages }));
        Assert.Equal(2, Scalar("SELECT download_state FROM message WHERE id = @Id", new { Id = _seeded.ArchiveMessage }));
        Assert.Equal(_seeded.ArchiveRaw.Hash.Value, Scalar<string>("SELECT raw_content_hash FROM message WHERE id = @Id", new { Id = _seeded.ArchiveMessage }));
        Assert.Equal(_seeded.DraftBody.Hash.Value, Scalar<string>("SELECT content_hash FROM message_part WHERE message_id = @Id", new { Id = _seeded.DraftMessage }));

        // 再清除一次沒有任何可回收的內容
        Assert.Equal(new CacheClearResult(0, 0, 0), await Service().ClearAsync(CacheKind.DownloadedMail, Token));
    }

    [Fact]
    public async Task Clearing_derived_content_deletes_only_its_rows_and_files()
    {
        await SeedAsync();

        CacheClearResult result = await Service().ClearAsync(CacheKind.DerivedContent, Token);

        Assert.Equal(new CacheClearResult(1, 1, _seeded.Derived.Length), result);
        Assert.Equal(0, Scalar("SELECT count(*) FROM derived_content"));
        Assert.False(Exists(_seeded.Derived));
        AssertReadable(_seeded.MailBody, _seeded.MailRaw, _seeded.Shared, _seeded.ArchiveRaw, _seeded.Attachment, _seeded.Snapshot, _seeded.DraftBody);
        Assert.Equal(1, Scalar("SELECT count(*) FROM ai_result"));
    }

    [Fact]
    public async Task Clearing_ai_results_goes_through_the_gateway_and_deletes_no_content_file()
    {
        await SeedAsync();
        IAiGateway gateway = ClearingGateway.Create(_writer);

        CacheClearResult result = await Service(gateway).ClearAsync(CacheKind.AiResults, Token);

        Assert.Equal(new CacheClearResult(1, 0, 0), result);
        Assert.Equal(0, Scalar("SELECT count(*) FROM ai_result"));
        Assert.Equal(1, Scalar("SELECT count(*) FROM derived_content"));
        AssertReadable(_seeded.MailBody, _seeded.MailRaw, _seeded.Shared, _seeded.ArchiveRaw, _seeded.Attachment, _seeded.Snapshot, _seeded.DraftBody, _seeded.Derived);
        Assert.Equal(new CacheClearResult(0, 0, 0), await Service().ClearAsync(CacheKind.AiResults, Token));
    }

    [Fact]
    public async Task Content_written_during_this_run_is_left_for_the_next_start_and_shows_as_waiting_for_cleanup()
    {
        await SeedAsync();
        StoredContent fresh = await _content.WriteAsync(Encoding.UTF8.GetBytes("downloaded during this run"), Token);
        await _writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, t => _store.WriteRawContent(t, new MessageId(_seeded.ServerMessages[0]), fresh.Hash.Value), Token);

        await Service().ClearAsync(CacheKind.DownloadedMail, Token);
        StorageUsage usage = await Service().MeasureAsync(Token);

        Assert.True(Exists(fresh));
        Assert.Equal(Usage(_seeded.Orphan, fresh), usage.Unreferenced);
        Assert.Equal(Usage(_seeded.DraftBody), usage.DownloadedMail);
    }

    private StorageMaintenanceService Service(IAiGateway? ai = null) =>
        new(_scratch.DatabasePath, _contentDirectory, _reader, _writer, _store, _content, _sources, ai, NullLogger<StorageMaintenanceService>.Instance);

    private static ContentUsage Usage(params StoredContent[] files) => Usage(files.Select(file => file.Length).ToArray());

    private static ContentUsage Usage(long[] lengths) => new(lengths.Length, lengths.Sum());

    private bool Exists(StoredContent content) => File.Exists(Path.Combine(_contentDirectory, content.Hash.Value[..2], content.Hash.Value));

    private void AssertReadable(params StoredContent[] contents)
    {
        foreach (StoredContent content in contents)
        {
            Assert.True(_content.TryOpenRead(content.Hash, out Stream? stream), $"Content {content.Hash.ToShortString()} is gone.");
            stream.Dispose();
        }
    }

    private long Scalar(string sql, object? parameters = null) => Scalar<long>(sql, parameters);

    private T Scalar<T>(string sql, object? parameters = null)
    {
        using SqliteConnection connection = _scratch.Connections.OpenWriteConnection();
        return connection.ExecuteScalar<T>(sql, parameters)!;
    }

    private List<long> Scalars(string sql, object? parameters = null)
    {
        using SqliteConnection connection = _scratch.Connections.OpenWriteConnection();
        return connection.Query<long>(sql, parameters).AsList();
    }

    private async Task<StoredContent> EarlierAsync(string text) => await _earlierRun.WriteAsync(Encoding.UTF8.GetBytes(text), Token);

    /// <summary>
    /// 一個一般帳號：一封有內文、一封有完整原始內容、一封的附件與編輯中草稿的附件是同一個檔案、一封伺服器上的草稿；
    /// 本機封存的一封郵件；一個衍生內容；一筆 AI 結果；草稿的附件與待寄的快照；以及一個沒有被參照的檔案。
    /// 所有內容檔案都由上一次執行寫入。
    /// </summary>
    private async Task SeedAsync()
    {
        var parts = new[] { new MessagePart("1", "text/plain", PartRole.Body) { Charset = "utf-8" } };
        StoredContent mailBody = await EarlierAsync("the body of an ordinary message");
        StoredContent mailRaw = await EarlierAsync("From: alice@example.com\r\nSubject: raw\r\n\r\nraw content");
        StoredContent shared = await EarlierAsync("an attachment that a draft also carries");
        StoredContent draftBody = await EarlierAsync("the body of a draft on the server");
        StoredContent archiveRaw = await EarlierAsync("From: bob@example.org\r\nSubject: archived\r\n\r\nkept only here");
        StoredContent derived = await EarlierAsync("[[\"简体\",\"簡體\"]]");
        StoredContent attachment = await EarlierAsync("an attachment of the draft being edited");
        StoredContent snapshot = await EarlierAsync("From: me@example.com\r\nSubject: queued\r\n\r\nwaiting in the outbox");
        StoredContent orphan = await EarlierAsync("left over from an earlier run");

        (long[] server, long draft, long archive) = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                AccountId account = _store.AddAccount(t, new NewAccount("me@example.com", "Me", AccountProvider.Imap));
                _store.SetUsesLabels(t, account, false);
                FolderId inbox = _store.UpsertCollection(t, account, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
                StoredMessage Deliver(string id, int uid, PlacementFlagSet flags = PlacementFlagSet.Seen)
                {
                    StoredMessage stored = _store.WriteMessage(t, account, TestMail.Message($"<{id}@example.com>", subject: id, received: MailFixture.Start.AddDays(-uid), parts: parts));
                    _store.UpsertPlacement(t, stored.Id, inbox, 1, uid, flags);
                    return stored;
                }

                StoredMessage withBody = Deliver("body", 1);
                _store.WritePartContent(t, withBody.Id, "1", mailBody.Hash.Value, mailBody.Length);
                StoredMessage withRaw = Deliver("raw", 2);
                _store.WriteRawContent(t, withRaw.Id, mailRaw.Hash.Value);
                StoredMessage withShared = Deliver("shared", 3);
                _store.WritePartContent(t, withShared.Id, "1", shared.Hash.Value, shared.Length);
                StoredMessage serverDraft = Deliver("draft", 4, PlacementFlagSet.Seen | PlacementFlagSet.Draft);
                _store.WritePartContent(t, serverDraft.Id, "1", draftBody.Hash.Value, draftBody.Length);

                LocalArchiveAccount local = _store.EnsureLocalArchive(t, "Local archive", "Imported");
                ArchivedMessage archived = _store.WriteArchiveMessage(t, local.Folder!.Value, TestMail.Message("<archived@example.org>", subject: "archived"), archiveRaw.Hash.Value, PlacementFlagSet.Seen);

                var now = new { Now = MailFixture.Start.ToUnixTimeMilliseconds(), Account = account.Value };
                long draftId = t.Connection.ExecuteScalar<long>(
                    "INSERT INTO draft (account_id, kind, header_message_id, created_at, updated_at) VALUES (@Account, 'new', 'editing@example.com', @Now, @Now) RETURNING id",
                    now,
                    t.Transaction);
                foreach ((int ordinal, StoredContent file) in new[] { (0, attachment), (1, shared) })
                {
                    t.Connection.Execute(
                        "INSERT INTO draft_attachment (draft_id, ordinal, file_name, content_type, size, content_hash, source, state) VALUES (@Draft, @Ordinal, 'a.txt', 'text/plain', @Size, @Hash, 'file', 'ready')",
                        new { Draft = draftId, Ordinal = ordinal, Size = file.Length, Hash = file.Hash.Value },
                        t.Transaction);
                }

                t.Connection.Execute(
                    """
                    INSERT INTO submission (account_id, content_hash, size, envelope, header_message_id, identity_version, outgoing_version, state, copy_policy, created_at)
                    VALUES (@Account, @Hash, @Size, '{"from":"me@example.com","recipients":["team@example.org"]}', 'queued@example.com', 1, 1, 'queued', 'check_then_append', @Now)
                    """,
                    new { now.Account, now.Now, Hash = snapshot.Hash.Value, Size = snapshot.Length },
                    t.Transaction);
                t.Connection.Execute(
                    """
                    INSERT INTO derived_content (message_id, body_hash, mode, engine_version, dictionary_version, terms_version, pipeline_version, content_hash, size, last_used_at)
                    VALUES (@Message, @Body, 'taiwanCharacters', 'engine', 'dictionary', 0, 1, @Hash, @Size, @Now)
                    """,
                    new { Message = withBody.Id.Value, Body = new string('a', 64), Hash = derived.Hash.Value, Size = derived.Length, now.Now },
                    t.Transaction);
                long result = t.Connection.ExecuteScalar<long>(
                    """
                    INSERT INTO ai_result (cache_key, action, account_id, text, provider_id, model_profile_id, model_profile_version, model_display_name, created_at)
                    VALUES (@Key, 'summarize', @Account, 'A summary of the message.', 'provider', 'model', 1, 'Test model', @Now) RETURNING id
                    """,
                    new { Key = new string('b', 64), now.Account, now.Now },
                    t.Transaction);
                t.Connection.Execute("INSERT INTO ai_result_source (result_id, message_id) VALUES (@Result, @Message)", new { Result = result, Message = withBody.Id.Value }, t.Transaction);
                return (new[] { withBody.Id.Value, withRaw.Id.Value, withShared.Id.Value }, serverDraft.Id.Value, archived.Message.Value);
            },
            Token);
        _seeded = new Seeded(mailBody, mailRaw, shared, draftBody, archiveRaw, derived, attachment, snapshot, orphan, server, draft, archive);
    }

    private sealed record Seeded(
        StoredContent MailBody,
        StoredContent MailRaw,
        StoredContent Shared,
        StoredContent DraftBody,
        StoredContent ArchiveRaw,
        StoredContent Derived,
        StoredContent Attachment,
        StoredContent Snapshot,
        StoredContent Orphan,
        long[] ServerMessages,
        long DraftMessage,
        long ArchiveMessage);

    /// <summary>只實作清除結果快取的 AI 閘道：刪除所有結果並傳回筆數；其他成員一律擲出例外。</summary>
#pragma warning disable CA1852 // 代理在執行時衍生這個型別，所以不能密封
    internal class ClearingGateway : DispatchProxy
#pragma warning restore CA1852
    {
        private IStorageWriter _writer = null!;

        public static IAiGateway Create(IStorageWriter writer)
        {
            IAiGateway proxy = Create<IAiGateway, ClearingGateway>();
            ((ClearingGateway)(object)proxy)._writer = writer;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == nameof(IAiGateway.ClearCacheAsync)
                ? _writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, t => t.Connection.Execute("DELETE FROM ai_result", transaction: t.Transaction), (CancellationToken)args![0]!)
                : throw new NotSupportedException(targetMethod?.Name);
    }
}
