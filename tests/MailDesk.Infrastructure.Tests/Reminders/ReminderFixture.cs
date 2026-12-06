using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reminders;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Reminders;
using MailDesk.Infrastructure.Scheduling;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Lists;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Mime;
using MailDesk.Infrastructure.Tests.Scheduling;
using MailDesk.Infrastructure.Tests.Sending;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;

namespace MailDesk.Infrastructure.Tests.Reminders;

/// <summary>一個使用資料夾的帳號：收件匣、寄件備份、垃圾桶與所有郵件的檢視集合。</summary>
internal sealed record ReminderMailbox(AccountId Account, FolderId Inbox, FolderId Sent, FolderId Trash, FolderId AllMail);

/// <summary>
/// 提醒的測試環境：暫存目錄中的郵件資料庫與產品的寫入者、讀取端（郵件儲存與提醒的交易參與者依桌面程式的順序登錄）、
/// 本機排程、寄送的狀態機與提醒的服務，以 <see cref="SchedulerClock"/> 計時：<see cref="AdvanceAsync"/> 是應用程式正常執行，
/// <see cref="RestartAsync"/> 是關機跨過一段時間後重新啟動，<see cref="SleepAndResumeAsync"/> 是睡眠後恢復。
/// </summary>
internal sealed class ReminderFixture : IAsyncDisposable
{
    /// <summary>2026-12-01（星期二）09:00 UTC。</summary>
    public static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly StorageScratch _scratch = new StorageScratch().WithDatabase(StorageSchema.Migrations);
    private readonly Dictionary<MessageId, string> _headers = [];
    private uint _nextUid = 100;
    private int _nextMessage;

    public ReminderFixture()
    {
        Store = new MailStore(Clock);
        var content = new ContentStore(Path.Combine(_scratch.Root, "content"), NullLogger<ContentStore>.Instance);
        Writer = _scratch.Writer(participants: [Store, new SearchIndex(content), Watcher]);
        Reader = _scratch.Reader();
        Schedules = new ScheduleStore(Writer, Clock);
        Notifier = new SubmissionChangeNotifier(Writer, Writer);
        Submissions = new SubmissionStore(Drafts, Notifier, Clock, NullLogger<SubmissionStore>.Instance);
        Sending = new SubmissionService(Writer, Reader, Submissions, Clock);
        Lists = new ThreadListSource(Reader, Writer, Clock, NullLogger<ThreadListSource>.Instance);
        Directory = new StorageMailboxDirectory(Reader, Writer, Clock, NullLogger<StorageMailboxDirectory>.Instance);
        (Service, Scheduler) = NewServices();
    }

    public SchedulerClock Clock { get; } = new(Start);

    public MailStore Store { get; }

    public ReminderMailWatcher Watcher { get; } = new();

    public StorageWriter Writer { get; }

    public StorageReader Reader { get; }

    public ScheduleStore Schedules { get; }

    public SubmissionChangeNotifier Notifier { get; }

    public FakeDraftParticipant Drafts { get; } = new();

    public SubmissionStore Submissions { get; }

    public SubmissionService Sending { get; }

    public ThreadListSource Lists { get; }

    public StorageMailboxDirectory Directory { get; }

    public ReminderService Service { get; private set; }

    public ScheduleService Scheduler { get; private set; }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>啟動排程服務與提醒的服務，等第一次評估完成。</summary>
    public async Task StartAsync()
    {
        await Scheduler.StartAsync(Token);
        await Service.StartAsync(Token);
        await IdleAsync();
    }

    /// <summary>
    /// 模擬應用程式結束、經過 <paramref name="downtime"/>（關機，計時器不會到期）之後重新啟動：
    /// 舊的服務停止並釋放，新的服務以同一個資料庫建立並啟動。
    /// </summary>
    public async Task RestartAsync(TimeSpan downtime)
    {
        await Scheduler.StopAsync(Token);
        await Service.StopAsync(Token);
        Scheduler.Dispose();
        Service.Dispose();
        Clock.Jump(downtime);
        (Service, Scheduler) = NewServices();
        await StartAsync();
    }

    /// <summary>電腦睡眠跨過 <paramref name="duration"/> 之後恢復：牆上時鐘前進而計時器沒有到期，桌面程式要求重新評估。</summary>
    public async Task SleepAndResumeAsync(TimeSpan duration)
    {
        Clock.Jump(duration);
        Scheduler.Reevaluate();
        await IdleAsync();
    }

    /// <summary>時間正常前進（計時器會到期），等之後的評估與背景處理完成。</summary>
    public async Task AdvanceAsync(TimeSpan by)
    {
        await IdleAsync();
        Clock.Advance(by);
        await IdleAsync();
    }

    /// <summary>等排程服務與提醒的服務都沒有進行中的工作；兩者會互相引發，所以多等幾輪。</summary>
    public async Task IdleAsync()
    {
        for (int i = 0; i < 3; i++)
        {
            await Scheduler.WhenIdleAsync().WaitAsync(StorageScratch.Timeout, Token);
            await Service.WhenIdleAsync().WaitAsync(StorageScratch.Timeout, Token);
        }
    }

    public Task<T> WriteAsync<T>(Func<IWriteTransaction, T> work, ChangeOrigin origin = ChangeOrigin.Sync) =>
        Writer.ExecuteAsync(WritePriority.Sync, origin, work, Token);

    public Task<T> ReadAsync<T>(string sql, object? parameters = null) =>
        Reader.ReadAsync((connection, transaction) => connection.ExecuteScalar<T>(sql, parameters, transaction)!, Token);

    public Task<List<T>> QueryAsync<T>(string sql, object? parameters = null) =>
        Reader.ReadAsync((connection, transaction) => connection.Query<T>(sql, parameters, transaction).AsList(), Token);

    /// <summary>建立使用資料夾的帳號與它的收件匣、寄件備份與垃圾桶；<paramref name="address"/> 是帳號本身的位址。</summary>
    public Task<ReminderMailbox> MailboxAsync(string address = "me@example.com") =>
        WriteAsync(t =>
        {
            AccountId account = Store.AddAccount(t, new NewAccount(address, "Me", AccountProvider.Imap));
            FolderId Folder(string path, CollectionRole role) => Store.UpsertCollection(t, account, CollectionKind.Folder, path, "/", role);
            FolderId inbox = Folder("INBOX", CollectionRole.Inbox);
            FolderId sent = Folder("Sent", CollectionRole.Sent);
            FolderId trash = Folder("Trash", CollectionRole.Trash);
            long allMail = t.Connection.ExecuteScalar<long>(
                "SELECT id FROM folder WHERE account_id = @account AND role = 'all_mail'", new { account = account.Value }, t.Transaction);
            return new ReminderMailbox(account, inbox, sent, trash, new FolderId(allMail));
        });

    /// <summary>帳號的另一個寄件身分（別名）。</summary>
    public Task AliasAsync(ReminderMailbox mailbox, string address) =>
        WriteAsync(t => t.Connection.Execute(
            "INSERT INTO identity (account_id, address, display_name, sort_order, created_at) VALUES (@account, @address, 'Alias', 1, 0)",
            new { account = mailbox.Account.Value, address },
            t.Transaction));

    /// <summary>
    /// 寫入一封郵件到資料夾（像回補，不是新到達的郵件），收信時間是開始之後第 <paramref name="minute"/> 分鐘。
    /// 指定 <paramref name="replyTo"/> 時回覆那一封，歸入它的討論串；<paramref name="messageId"/> 是不含角括號的 Message-ID。
    /// </summary>
    public Task<StoredMessage> DeliverAsync(
        ReminderMailbox mailbox,
        FolderId folder,
        int minute,
        string from = "alice@example.com",
        StoredMessage? replyTo = null,
        string? messageId = null,
        string[]? references = null)
    {
        int number = Interlocked.Increment(ref _nextMessage);
        long uid = _nextUid++;
        string? parent = replyTo is { } parentMessage ? _headers[parentMessage.Id] : null;
        string header = $"<{messageId ?? $"m{number}@example.com"}>";
        IncomingMessage message = TestMail.Message(
            header,
            subject: $"Subject {number}",
            from: from,
            to: [from == "alice@example.com" ? "me@example.com" : "alice@example.com"],
            date: Start.AddMinutes(minute),
            received: Start.AddMinutes(minute),
            inReplyTo: parent is null ? null : [parent],
            references: references);
        return WriteAsync(t =>
        {
            StoredMessage stored = Store.WriteMessage(t, mailbox.Account, message);
            Store.UpsertPlacement(t, stored.Id, folder, 1, uid, PlacementFlagSet.Seen);
            _headers[stored.Id] = header;
            return stored;
        });
    }

    /// <summary>
    /// 一個討論串：別人寄到收件匣的第一封（第 0 分鐘），以及自己從寄件備份回覆的最後一封（第 5 分鐘）。
    /// 傳回自己那一封。
    /// </summary>
    public async Task<StoredMessage> ConversationEndingWithMineAsync(ReminderMailbox mailbox, string me = "me@example.com")
    {
        StoredMessage first = await DeliverAsync(mailbox, mailbox.Inbox, minute: 0);
        return await DeliverAsync(mailbox, mailbox.Sent, minute: 5, from: me, replyTo: first);
    }

    /// <summary>
    /// 以同步的新郵件步驟（初次同步已完成的資料夾）寫入一封回覆 <paramref name="original"/> 的新到達郵件，收信時間是現在。
    /// </summary>
    public Task<StoredMessage> ArriveReplyAsync(ReminderMailbox mailbox, StoredMessage original, string from, FolderId? folder = null)
    {
        var mime = new MimeMessage();
        mime.From.Add(MailboxAddress.Parse(from));
        mime.To.Add(MailboxAddress.Parse("me@example.com"));
        mime.Subject = "Re: reply";
        mime.MessageId = $"r{Interlocked.Increment(ref _nextMessage)}@example.com";
        mime.InReplyTo = _headers[original.Id].Trim('<', '>');
        mime.Date = Clock.GetUtcNow();
        mime.Body = new TextPart("plain") { Text = "Thanks" };
        FullMessageSummary summary = MimeTesting.Summary(mime, _nextUid++) with { InternalDate = Clock.GetUtcNow() };
        var writer = new FolderSyncWriter(Store, mailbox.Account, folder ?? mailbox.Inbox, uidValidity: 1, labels: null, arrivals: true);
        return WriteAsync(t => writer.WriteMessage(t, summary, IncomingMessageMapper.Map(summary)));
    }

    /// <summary>
    /// 凍結一筆寄送並在同一個交易中記錄撰寫時的提醒（與凍結相同）：<paramref name="source"/> 有值時是回覆它的寄送。
    /// </summary>
    public async Task<SubmissionId> SubmitAsync(ReminderMailbox mailbox, string messageId, ReminderRequest? reminder, StoredMessage? source = null)
    {
        long identity = await ReadAsync<long>("SELECT id FROM identity WHERE account_id = @account AND is_account = 1", new { account = mailbox.Account.Value });
        return await WriteAsync(
            t =>
            {
                long draft = t.Connection.ExecuteScalar<long>(
                    """
                    INSERT INTO draft (account_id, identity_id, kind, header_message_id, created_at, updated_at)
                    VALUES (@account, @identity, @kind, @messageId, 0, 0) RETURNING id
                    """,
                    new { account = mailbox.Account.Value, identity, kind = source is null ? "new" : "reply", messageId },
                    t.Transaction);
                SubmissionId submission = Submissions.Create(t, new NewSubmission
                {
                    Draft = new DraftId(draft),
                    Account = mailbox.Account,
                    Identity = new IdentityId(identity),
                    Content = SendingFixture.Snapshot,
                    Size = 1234,
                    Envelope = new SubmissionEnvelope("me@example.com", ["alice@example.com"]),
                    MessageId = $"<{messageId}>",
                    Subject = "Proposal",
                    Recipients = [new EmailAddress(null, "alice@example.com")],
                    SourceMessage = source?.Id,
                    ReplyKind = source is null ? null : SubmissionReplyKind.Reply,
                });
                if (reminder is not null)
                {
                    ReminderRequests.Record(t, submission, reminder, Clock.GetUtcNow());
                }

                return submission;
            },
            ChangeOrigin.LocalAction);
    }

    /// <summary>
    /// 開始提交並以伺服器接受結束，等提醒的服務建立找得到討論串的撰寫時提醒。寄送的通知在交易之後才非同步引發，
    /// 所以等到已生效而找得到討論串的要求都處理完為止。
    /// </summary>
    public async Task AcceptAsync(SubmissionId submission)
    {
        Assert.IsType<SubmissionStarted>(await Sending.BeginAsync(submission, Token));
        Assert.True((await Sending.RecordResultAsync(submission, new SubmissionAccepted("250 2.0.0 Ok"))).Succeeded);
        DateTime deadline = DateTime.UtcNow + StorageScratch.Timeout;
        while (await ReadAsync<long>(
            """
            SELECT count(*) FROM reminder_request q WHERE q.accepted_at IS NOT NULL
              AND (q.source_message_id IS NOT NULL
                   OR EXISTS (SELECT 1 FROM message m WHERE m.header_message_id = q.header_message_id AND m.is_draft = 0))
            """) > 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the reminder service to create the requested reminder.");
            await Task.Delay(10, Token);
        }

        await IdleAsync();
    }

    /// <summary>討論串最新的提醒：(狀態, 已看過, 有沒有排序時間)；沒有紀錄時為 <see langword="null"/>。</summary>
    public async Task<(string State, bool Seen, bool Ordered)?> RowAsync(ThreadId thread)
    {
        List<(string, long, long?)> rows = await QueryAsync<(string, long, long?)>(
            "SELECT state, seen, sort_at FROM reminder WHERE thread_id = @id ORDER BY id DESC LIMIT 1", new { id = thread.Value });
        return rows.Count == 0 ? null : (rows[0].Item1, rows[0].Item2 != 0, rows[0].Item3 is not null);
    }

    /// <summary>討論串的提醒等待中的期限排程數。</summary>
    public Task<long> PendingSchedulesAsync(ThreadId thread) =>
        ReadAsync<long>(
            "SELECT count(*) FROM schedule WHERE kind = 'reminder' AND state = 'pending' AND owner_id IN (SELECT id FROM reminder WHERE thread_id = @id)",
            new { id = thread.Value });

    /// <summary>以新開啟的查詢讀出檢視的前 <paramref name="count"/> 個討論串。</summary>
    public async Task<IReadOnlyList<ThreadSummary>> ListAsync(MailboxView view, int count = 50)
    {
        using IThreadListQuery query = Lists.Open(view);
        return (await query.LoadMoreAsync(count, Token)).Items;
    }

    /// <summary>資料夾窗格的快照。</summary>
    public async Task<MailboxDirectory> DirectoryAsync() => await Directory.GetAsync(Token);

    /// <summary>先停止服務並等它們閒置（寄送的通知可能在測試結束之後才引發），再釋放資料庫。</summary>
    public async ValueTask DisposeAsync()
    {
        await Scheduler.StopAsync(Token);
        await Service.StopAsync(Token);
        await Scheduler.WhenIdleAsync().WaitAsync(StorageScratch.Timeout, Token);
        await Service.WhenIdleAsync().WaitAsync(StorageScratch.Timeout, Token);
        Scheduler.Dispose();
        Service.Dispose();
        Directory.Dispose();
        Notifier.Dispose();
        Writer.Dispose();
        Reader.Dispose();
        _scratch.Dispose();
    }

    private (ReminderService Service, ScheduleService Scheduler) NewServices()
    {
        var service = new ReminderService(Writer, Reader, Schedules, Watcher, Notifier, Clock, NullLogger<ReminderService>.Instance);
        var scheduler = new ScheduleService(Writer, Schedules, [service], Clock, NullLogger<ScheduleService>.Instance);
        return (service, scheduler);
    }
}
