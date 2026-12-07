using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.LocalArchive;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync.Outbound;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.LocalArchive;

/// <summary>
/// 上傳的要求與狀態機：每封本機封存的郵件一個等待的上傳、只能上傳到有伺服器的帳號的資料夾或標籤、重複上傳的檢查、
/// 只在預期的狀態下轉換、活動明細的列與重試、放棄，以及還沒結束的上傳保留它要送出的原始內容。
/// </summary>
public sealed class ArchiveUploadTests : IDisposable
{
    private readonly ArchiveFixture _fixture = new();
    private readonly ArchiveUploadStore _store;
    private readonly ArchiveUploadWorkSource _source;
    private readonly ArchiveUploadService _service;

    public ArchiveUploadTests()
    {
        _store = new ArchiveUploadStore(_fixture.Mail.Time);
        _source = new ArchiveUploadWorkSource(_fixture.Mail.Storage, _fixture.Mail.Storage, _store, _fixture.Content, _fixture.Mail.Time, NullLoggerFactory.Instance);
        _service = new ArchiveUploadService(_fixture.Mail.Storage, _fixture.Mail.Storage, _store, _source, NullLogger<ArchiveUploadService>.Instance);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Each_archived_message_gets_one_pending_upload_oldest_first_and_the_destination_is_woken()
    {
        (AccountId account, FolderId inbox) = await ServerAsync();
        var host = new CountingHost();
        using IAccountOutboundWork work = _source.Create(account, host);
        var otherHost = new CountingHost();
        using IAccountOutboundWork other = _source.Create(new AccountId(account.Value + 100), otherHost);
        MessageId newer = await ImportAsync("newer@example.com", day: 3);
        MessageId older = await ImportAsync("older@example.com", day: 2);
        StoredMessage server = await _fixture.Mail.DeliverAsync(account, inbox, TestMail.Message("server@example.com"), uid: 1);
        int changes = 0;
        _source.Changed += (_, _) => changes++;

        ArchiveUploadStarted? started = await _service.UploadAsync([newer, older, server.Id], inbox, Token);

        Assert.NotNull(started);
        Assert.Equal(2, started.Messages);
        List<(long Request, long Message, string Hash, string MessageId, long SentAt, string State)> rows = _fixture.Mail.Query<(long, long, string, string, long, string)>(
            "SELECT request_id, message_id, content_hash, header_message_id, sent_at, state FROM archive_upload ORDER BY id");
        Assert.Equal([older.Value, newer.Value], rows.Select(row => row.Message));
        Assert.All(rows, row => Assert.Equal((started.Request, "pending"), (row.Request, row.State)));
        Assert.Equal(["older@example.com", "newer@example.com"], rows.Select(row => row.MessageId));
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(), rows[0].SentAt);
        Assert.Equal(RawHash(older), rows[0].Hash);
        Assert.Equal((1, 0), (host.Wakes, otherHost.Wakes));
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task Only_folders_and_labels_of_a_server_account_other_than_drafts_receive_uploads()
    {
        (AccountId account, _) = await ServerAsync();
        FolderId drafts = await _fixture.Mail.CollectionAsync(account, "Drafts", CollectionRole.Drafts);
        AccountId gmail = await _fixture.Mail.AddAccountAsync("other@example.com", usesLabels: true);
        FolderId label = await _fixture.Mail.CollectionAsync(gmail, "Projects", kind: CollectionKind.Label);
        MessageId message = await ImportAsync("a@example.com");
        FolderId archiveFolder = new(_fixture.Mail.Scalar<long>("SELECT folder_id FROM placement WHERE message_id = @id", new { id = message.Value }));
        FolderId view = _fixture.Mail.Views(account).AllMail;

        Assert.Null(await _service.UploadAsync([message], drafts, Token));
        Assert.Null(await _service.UploadAsync([message], archiveFolder, Token));
        Assert.Null(await _service.UploadAsync([message], view, Token));
        Assert.Equal(0, _fixture.Mail.Scalar<long>("SELECT count(*) FROM archive_upload_request"));

        Assert.NotNull(await _service.UploadAsync([message], label, Token));
    }

    [Fact]
    public async Task Messages_that_are_not_archived_are_not_uploaded()
    {
        (AccountId account, FolderId inbox) = await ServerAsync();
        StoredMessage server = await _fixture.Mail.DeliverAsync(account, inbox, TestMail.Message("server@example.com"), uid: 1);

        Assert.Null(await _service.UploadAsync([server.Id], inbox, Token));
        Assert.Equal(new ArchiveUploadCheck(0, 0), await _service.CheckAsync([server.Id], inbox, Token));
    }

    [Fact]
    public async Task The_check_counts_messages_already_uploaded_to_the_same_folder_until_the_upload_is_abandoned()
    {
        (AccountId account, FolderId inbox) = await ServerAsync();
        FolderId projects = await _fixture.Mail.CollectionAsync(account, "Projects");
        MessageId first = await ImportAsync("first@example.com");
        MessageId second = await ImportAsync("second@example.com");
        Assert.Equal(new ArchiveUploadCheck(2, 0), await _service.CheckAsync([first, second], inbox, Token));

        ArchiveUploadStarted started = (await _service.UploadAsync([first], inbox, Token))!;

        Assert.Equal(new ArchiveUploadCheck(2, 1), await _service.CheckAsync([first, second], inbox, Token));
        Assert.Equal(new ArchiveUploadCheck(2, 0), await _service.CheckAsync([first, second], projects, Token));

        // 完成的上傳仍算已經上傳；放棄的不算
        long upload = UploadIds(started.Request).Single();
        await _fixture.Mail.WriteAsync(t => ArchiveUploadStore.BeginAppend(t, upload, ArchiveUploadState.Pending));
        await _fixture.Mail.WriteAsync(t => _store.Complete(t, upload, ArchiveUploadState.Appending, new AppendedCopy(7, 42)));
        Assert.Equal(new ArchiveUploadCheck(2, 1), await _service.CheckAsync([first, second], inbox, Token));

        ArchiveUploadStarted again = (await _service.UploadAsync([second], inbox, Token))!;
        await _fixture.Mail.WriteAsync(t => _store.Cancel(t, again.Request));
        Assert.Equal(new ArchiveUploadCheck(2, 1), await _service.CheckAsync([first, second], inbox, Token));
    }

    [Fact]
    public async Task Transitions_apply_only_from_the_expected_state()
    {
        (_, FolderId inbox) = await ServerAsync();
        MessageId message = await ImportAsync("a@example.com");
        ArchiveUploadStarted started = (await _service.UploadAsync([message], inbox, Token))!;
        long upload = UploadIds(started.Request).Single();

        Assert.False(await _fixture.Mail.WriteAsync(t => ArchiveUploadStore.MarkUnknown(t, upload)));
        Assert.False(await _fixture.Mail.WriteAsync(t => _store.Complete(t, upload, ArchiveUploadState.Pending, null)));
        Assert.True(await _fixture.Mail.WriteAsync(t => ArchiveUploadStore.BeginAppend(t, upload, ArchiveUploadState.Pending)));
        Assert.False(await _fixture.Mail.WriteAsync(t => ArchiveUploadStore.BeginAppend(t, upload, ArchiveUploadState.Pending)));
        Assert.True(await _fixture.Mail.WriteAsync(t => ArchiveUploadStore.MarkUnknown(t, upload)));
        Assert.Equal("unknown", State(upload));
        Assert.True(await _fixture.Mail.WriteAsync(t => _store.Complete(t, upload, ArchiveUploadState.Unknown, new AppendedCopy(7, 42))));

        Assert.Equal(("done", 7L, 42L), _fixture.Mail.Query<(string, long, long)>("SELECT state, result_uid_validity, result_uid FROM archive_upload WHERE id = @upload", new { upload }).Single());
        Assert.Equal(MailFixture.Start.ToUnixTimeMilliseconds(), _fixture.Mail.Scalar<long>("SELECT finished_at FROM archive_upload WHERE id = @upload", new { upload }));
        Assert.Empty(await ActivityAsync());
    }

    [Fact]
    public async Task Explicit_failures_are_retried_after_one_five_and_fifteen_minutes_then_the_upload_fails()
    {
        (_, FolderId inbox) = await ServerAsync();
        MessageId message = await ImportAsync("a@example.com");
        ArchiveUploadStarted started = (await _service.UploadAsync([message], inbox, Token))!;
        long upload = UploadIds(started.Request).Single();
        var error = new ActivityError("Server", "OverQuota", null);
        var waits = new List<long?>();

        for (int failures = 0; failures <= ArchiveUploadRetry.MaxRetries; failures++)
        {
            Assert.True(await _fixture.Mail.WriteAsync(t => ArchiveUploadStore.BeginAppend(t, upload, ArchiveUploadState.Pending)));
            int counted = failures;
            ArchiveUploadState? next = await _fixture.Mail.WriteAsync(t => _store.RecordFailure(t, upload, ArchiveUploadState.Appending, counted, error));
            Assert.Equal(failures < ArchiveUploadRetry.MaxRetries ? ArchiveUploadState.Pending : ArchiveUploadState.Failed, next);
            waits.Add(_fixture.Mail.Scalar<long?>("SELECT next_attempt_at FROM archive_upload WHERE id = @upload", new { upload }) - MailFixture.Start.ToUnixTimeMilliseconds());
            if (next == ArchiveUploadState.Failed)
            {
                break;
            }
        }

        Assert.Equal([60_000L, 300_000L, 900_000L, null], waits);
        ActivityBatch batch = Assert.Single(await ActivityAsync());
        Assert.Equal(ActivityBatchState.Failed, batch.State);
        Assert.Equal(new ActivityError("Server", "OverQuota", null), batch.LastError);
        Assert.True(batch.CanRetry);
    }

    [Fact]
    public async Task The_activity_adds_upload_requests_with_negative_batch_ids_to_the_operation_batches()
    {
        (AccountId account, FolderId inbox) = await ServerAsync();
        MessageId first = await ImportAsync("first@example.com");
        MessageId second = await ImportAsync("second@example.com");
        var operations = new FakeOperations();
        using var activity = new ArchiveUploadActivity(operations, _fixture.Mail.Storage, _fixture.Mail.Storage, _store, _source);
        _fixture.Mail.Time.Advance(TimeSpan.FromMinutes(1));

        ArchiveUploadStarted started = (await _service.UploadAsync([first, second], inbox, Token))!;
        IReadOnlyList<ActivityBatch> batches = await activity.GetBatchesAsync(Token);

        Assert.Equal(2, batches.Count);
        Assert.Same(operations.Batch, batches[0]);
        ActivityBatch upload = batches[1];
        Assert.Equal(-started.Request, upload.Batch);
        Assert.Equal(account, upload.Account);
        Assert.Equal(ArchiveUploads.ActivityAction, upload.Action);
        Assert.Equal(2, upload.ThreadCount);
        Assert.Equal(MailFixture.Start.AddMinutes(1), upload.CreatedAt);
        Assert.Equal(ActivityBatchState.Pending, upload.State);
        Assert.Null(upload.LastError);
        Assert.False(upload.CanRetry);
        Assert.Empty(upload.Threads);
        Assert.Equal(3 + 2, await activity.CountUnfinishedAsync(account, Token));
        Assert.Equal(3, await activity.CountUnfinishedAsync(new AccountId(account.Value + 100), Token));
    }

    [Fact]
    public async Task Retry_and_abandon_go_to_the_uploads_for_negative_ids_and_to_the_operation_log_otherwise()
    {
        (AccountId account, FolderId inbox) = await ServerAsync();
        var host = new CountingHost();
        using IAccountOutboundWork work = _source.Create(account, host);
        MessageId message = await ImportAsync("a@example.com");
        var operations = new FakeOperations();
        using var activity = new ArchiveUploadActivity(operations, _fixture.Mail.Storage, _fixture.Mail.Storage, _store, _source);
        ArchiveUploadStarted started = (await _service.UploadAsync([message], inbox, Token))!;
        long upload = UploadIds(started.Request).Single();
        await _fixture.Mail.WriteAsync(t => ArchiveUploadStore.Fail(t, upload, ArchiveUploadState.Pending, new ActivityError("Server", "CommandRejected", null)));
        int wakes = host.Wakes;
        int changes = 0;
        activity.Changed += (_, _) => changes++;

        await activity.RetryAsync(-started.Request, Token);

        Assert.Equal("pending", State(upload));
        Assert.Equal(wakes + 1, host.Wakes);
        Assert.Equal(1, changes);

        await activity.AbandonAsync(-started.Request, Token);

        Assert.Equal("cancelled", State(upload));
        Assert.DoesNotContain(await activity.GetBatchesAsync(Token), batch => batch.Batch < 0);
        Assert.Equal(2, changes);

        await activity.RetryAsync(5, Token);
        await activity.AbandonAsync(6, Token);
        Assert.Equal([5L], operations.Retried);
        Assert.Equal([6L], operations.Abandoned);
    }

    [Fact]
    public async Task A_failed_upload_whose_content_is_missing_or_whose_folder_was_deleted_cannot_be_retried()
    {
        (AccountId account, FolderId inbox) = await ServerAsync();
        FolderId projects = await _fixture.Mail.CollectionAsync(account, "Projects");
        MessageId message = await ImportAsync("a@example.com");
        ArchiveUploadStarted missing = (await _service.UploadAsync([message], inbox, Token))!;
        await _fixture.Mail.WriteAsync(t => ArchiveUploadStore.Fail(t, UploadIds(missing.Request).Single(), ArchiveUploadState.Pending, new ActivityError(string.Empty, ArchiveUploads.ContentMissing, null)));
        ArchiveUploadStarted deleted = (await _service.UploadAsync([message], projects, Token))!;
        await _fixture.Mail.WriteAsync(t => ArchiveUploadStore.Fail(t, UploadIds(deleted.Request).Single(), ArchiveUploadState.Pending, new ActivityError("Server", "FolderMissing", null)));
        await _fixture.Mail.WriteAsync(t => _fixture.Mail.Store.DeleteCollection(t, projects));

        IReadOnlyList<ActivityBatch> batches = await ActivityAsync();

        Assert.Equal([false, false], batches.Select(batch => batch.CanRetry));
        Assert.Null(await _fixture.Mail.WriteAsync(t => ArchiveUploadStore.Retry(t, missing.Request)));
        Assert.Null(await _fixture.Mail.WriteAsync(t => ArchiveUploadStore.Retry(t, deleted.Request)));
        Assert.All(UploadIds(missing.Request).Concat(UploadIds(deleted.Request)), upload => Assert.Equal("failed", State(upload)));
    }

    [Fact]
    public async Task An_unfinished_upload_keeps_its_content_referenced_after_the_archived_message_is_deleted()
    {
        (_, FolderId inbox) = await ServerAsync();
        MessageId message = await ImportAsync("a@example.com");
        string hash = RawHash(message);
        ArchiveUploadStarted started = (await _service.UploadAsync([message], inbox, Token))!;
        long upload = UploadIds(started.Request).Single();

        await _fixture.Mail.WriteAsync(t => _fixture.Mail.Store.DeleteArchiveMessages(t, [message]), ChangeOrigin.LocalAction);

        Assert.Null(_fixture.Mail.Scalar<long?>("SELECT message_id FROM archive_upload WHERE id = @upload", new { upload }));
        Assert.Contains(hash, References());
        Assert.Equal(1, (await ActivityAsync()).Single().ThreadCount);

        await _fixture.Mail.WriteAsync(t => ArchiveUploadStore.BeginAppend(t, upload, ArchiveUploadState.Pending));
        await _fixture.Mail.WriteAsync(t => _store.Complete(t, upload, ArchiveUploadState.Appending, null));
        Assert.DoesNotContain(hash, References());
    }

    private async Task<(AccountId Account, FolderId Inbox)> ServerAsync()
    {
        AccountId account = await _fixture.Mail.AddAccountAsync();
        return (account, await _fixture.Mail.CollectionAsync(account, "INBOX", CollectionRole.Inbox));
    }

    /// <summary>匯入一封 EML（Date 是 2026 年 12 月的第 <paramref name="day"/> 天 08:00 UTC），傳回郵件。</summary>
    private async Task<MessageId> ImportAsync(string messageId, int day = 1)
    {
        string eml = Eml.Plain(messageId, subject: messageId).Replace("01 Dec 2026", $"{day:00} Dec 2026", StringComparison.Ordinal);
        ArchiveImportResult result = await _fixture.ImportAsync(_fixture.File(Guid.NewGuid().ToString("N") + ".eml", eml));
        return Assert.Single(result.Items).Message!.Value;
    }

    private string RawHash(MessageId message) =>
        _fixture.Mail.Scalar<string>("SELECT raw_content_hash FROM message WHERE id = @id", new { id = message.Value });

    private List<long> UploadIds(long request) =>
        _fixture.Mail.Query<long>("SELECT id FROM archive_upload WHERE request_id = @request ORDER BY id", new { request });

    private string State(long upload) =>
        _fixture.Mail.Scalar<string>("SELECT state FROM archive_upload WHERE id = @upload", new { upload });

    private Task<IReadOnlyList<ActivityBatch>> ActivityAsync() =>
        _fixture.Mail.Storage.ReadAsync(ArchiveUploadStore.ReadActivity, Token);

    private List<string> References() =>
        [.. new LocalArchiveContentSource().ReadReferencedHashes(_fixture.Mail.Connection, null!)];

    private sealed class CountingHost : IOutboundWorkHost
    {
        public int Wakes { get; private set; }

        public void Wake() => Wakes++;
    }

    /// <summary>操作日誌的活動：一個批次、每個帳號三個還沒結束的操作，記錄重試與放棄。</summary>
    private sealed class FakeOperations : IOperationActivity
    {
        public event EventHandler? Changed;

        public ActivityBatch Batch { get; } = new(1, new AccountId(1), "Archive", 1, MailFixture.Start, ActivityBatchState.Pending, null, false, []);

        public List<long> Retried { get; } = [];

        public List<long> Abandoned { get; } = [];

        public ValueTask<IReadOnlyList<ActivityBatch>> GetBatchesAsync(CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<ActivityBatch>>([Batch]);

        public ValueTask<IReadOnlyList<ActivityBatch>> GetFailedBatchesAsync(ThreadId thread, CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<ActivityBatch>>([]);

        public ValueTask<int> CountUnfinishedAsync(AccountId account, CancellationToken cancellationToken) => ValueTask.FromResult(3);

        public ValueTask RetryAsync(long batch, CancellationToken cancellationToken)
        {
            Retried.Add(batch);
            return ValueTask.CompletedTask;
        }

        public ValueTask AbandonAsync(long batch, CancellationToken cancellationToken)
        {
            Abandoned.Add(batch);
            Changed?.Invoke(this, EventArgs.Empty);
            return ValueTask.CompletedTask;
        }
    }
}
