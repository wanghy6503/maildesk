using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Scheduling;
using MailDesk.Infrastructure.Snooze;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Lists;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Storage.Reading;
using MailDesk.Infrastructure.Storage.Search;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Mime;
using MailDesk.Infrastructure.Tests.Scheduling;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;

namespace MailDesk.Infrastructure.Tests.Snooze;

/// <summary>一個使用資料夾的帳號：收件匣、封存與垃圾桶。</summary>
internal sealed record SnoozeMailbox(AccountId Account, FolderId Inbox, FolderId Archive, FolderId Trash, FolderId AllMail);

/// <summary>
/// 稍後處理的測試環境：暫存目錄中的郵件資料庫與產品的寫入者、讀取端（郵件儲存與提早喚回的記錄依桌面程式的順序登錄）、
/// 操作日誌、本機排程與稍後處理的服務，以 <see cref="SchedulerClock"/> 計時：<see cref="AdvanceAsync"/> 是應用程式正常執行，
/// <see cref="RestartAsync"/> 是關機或睡眠跨過一段時間後重新啟動。
/// </summary>
internal sealed class SnoozeFixture : IDisposable
{
    /// <summary>2026-12-01（星期二）09:00 UTC。</summary>
    public static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly StorageScratch _scratch = new StorageScratch().WithDatabase(StorageSchema.Migrations);
    private readonly ISettingsStore? _settings;
    private readonly Dictionary<MessageId, string> _headers = [];
    private uint _nextUid = 100;
    private int _nextMessage;

    public SnoozeFixture(ISettingsStore? settings = null)
    {
        _settings = settings;
        Store = new MailStore(Clock);
        Replies = new SnoozeReplyRecorder(settings);
        var content = new ContentStore(Path.Combine(_scratch.Root, "content"), NullLogger<ContentStore>.Instance);
        Writer = _scratch.Writer(participants: [Store, new SearchIndex(content), Replies]);
        Reader = _scratch.Reader();
        Schedules = new ScheduleStore(Writer, Clock);
        Operations = new MailOperations(Writer, new OperationLog(Clock), new MailActionPlanner());
        Lists = new ThreadListSource(Reader, Writer, Clock, NullLogger<ThreadListSource>.Instance);
        Directory = new StorageMailboxDirectory(Reader, Writer, Clock, NullLogger<StorageMailboxDirectory>.Instance);
        (Service, Scheduler) = NewServices();
    }

    public SchedulerClock Clock { get; } = new(Start);

    public MailStore Store { get; }

    public SnoozeReplyRecorder Replies { get; }

    public StorageWriter Writer { get; }

    public StorageReader Reader { get; }

    public ScheduleStore Schedules { get; }

    public MailOperations Operations { get; }

    public ThreadListSource Lists { get; }

    public StorageMailboxDirectory Directory { get; }

    public SnoozeService Service { get; private set; }

    public ScheduleService Scheduler { get; private set; }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>啟動排程服務與稍後處理的服務，等第一次評估完成。</summary>
    public async Task StartAsync()
    {
        await Scheduler.StartAsync(Token);
        await Service.StartAsync(Token);
        await IdleAsync();
    }

    /// <summary>
    /// 模擬應用程式結束、經過 <paramref name="downtime"/>（關機或睡眠，計時器不會到期）之後重新啟動：
    /// 舊的服務停止並釋放，新的服務以同一個資料庫與設定建立並啟動。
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

    /// <summary>
    /// 時間正常前進（計時器會到期），等之後的評估與背景處理完成。先等之前的寫入引發的評估完成：
    /// 評估在時鐘前進之後才設定的計時器，要等下一次前進才會到期。
    /// </summary>
    public async Task AdvanceAsync(TimeSpan by)
    {
        await IdleAsync();
        Clock.Advance(by);
        await IdleAsync();
    }

    /// <summary>等排程服務與稍後處理的服務都沒有進行中的工作；兩者會互相引發，所以多等幾輪。</summary>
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

    /// <summary>建立使用資料夾的帳號與它的收件匣、封存、垃圾桶與寄件備份；<paramref name="address"/> 是帳號本身的位址。</summary>
    public Task<SnoozeMailbox> MailboxAsync(string address = "me@example.com") =>
        WriteAsync(t =>
        {
            AccountId account = Store.AddAccount(t, new NewAccount(address, "Me", AccountProvider.Imap));
            FolderId Folder(string path, CollectionRole role) => Store.UpsertCollection(t, account, CollectionKind.Folder, path, "/", role);
            FolderId inbox = Folder("INBOX", CollectionRole.Inbox);
            FolderId archive = Folder("Archive", CollectionRole.Archive);
            FolderId trash = Folder("Trash", CollectionRole.Trash);
            Folder("Sent", CollectionRole.Sent);
            long allMail = t.Connection.ExecuteScalar<long>(
                "SELECT id FROM folder WHERE account_id = @account AND role = 'all_mail'", new { account = account.Value }, t.Transaction);
            return new SnoozeMailbox(account, inbox, archive, trash, new FolderId(allMail));
        });

    /// <summary>
    /// 寫入一封郵件到資料夾（像回補，不是新到達的郵件），收信時間是開始之後第 <paramref name="minute"/> 分鐘。
    /// 指定 <paramref name="replyTo"/> 時回覆那一封，歸入它的討論串；沒有指定 <paramref name="subject"/> 時主旨是「Subject 編號」。
    /// </summary>
    public Task<StoredMessage> DeliverAsync(
        SnoozeMailbox mailbox,
        FolderId folder,
        int minute,
        PlacementFlagSet flags = PlacementFlagSet.None,
        StoredMessage? replyTo = null,
        string from = "alice@example.com",
        string? subject = null)
    {
        int number = Interlocked.Increment(ref _nextMessage);
        long uid = _nextUid++;
        string? parent = replyTo is { } parentMessage ? _headers[parentMessage.Id] : null;
        string header = $"<m{number}@example.com>";
        IncomingMessage message = TestMail.Message(
            header,
            subject: subject ?? $"Subject {number}",
            from: from,
            date: Start.AddMinutes(minute),
            received: Start.AddMinutes(minute),
            inReplyTo: parent is null ? null : [parent]);
        return WriteAsync(t =>
        {
            StoredMessage stored = Store.WriteMessage(t, mailbox.Account, message);
            Store.UpsertPlacement(t, stored.Id, folder, 1, uid, flags);
            _headers[stored.Id] = header;
            return stored;
        });
    }

    /// <summary>
    /// 以同步的新郵件步驟（初次同步已完成的資料夾）寫入一封回覆 <paramref name="original"/> 的新到達郵件。
    /// </summary>
    public Task<StoredMessage> ArriveReplyAsync(SnoozeMailbox mailbox, StoredMessage original, string from, FolderId? folder = null, ImapFlagSet flags = ImapFlagSet.None)
    {
        var mime = new MimeMessage();
        mime.From.Add(MailboxAddress.Parse(from));
        mime.To.Add(MailboxAddress.Parse("me@example.com"));
        mime.Subject = "Re: reply";
        mime.MessageId = $"r{Interlocked.Increment(ref _nextMessage)}@example.com";
        mime.InReplyTo = _headers[original.Id].Trim('<', '>');
        mime.Date = Clock.GetUtcNow();
        mime.Body = new TextPart("plain") { Text = "Thanks" };
        FullMessageSummary summary = MimeTesting.Summary(mime, _nextUid++) with { Flags = flags, InternalDate = Clock.GetUtcNow() };
        var writer = new FolderSyncWriter(Store, mailbox.Account, folder ?? mailbox.Inbox, uidValidity: 1, labels: null, arrivals: true);
        return WriteAsync(t => writer.WriteMessage(t, summary, IncomingMessageMapper.Map(summary)));
    }

    /// <summary>討論串的稍後處理紀錄：(狀態, 原因, 有沒有排序時間)；沒有紀錄時為 <see langword="null"/>。</summary>
    public async Task<(string State, string? Reason, bool Ordered)?> RowAsync(ThreadId thread)
    {
        List<(string, string?, long?)> rows = await QueryAsync<(string, string?, long?)>(
            "SELECT state, woken_reason, sort_at FROM snooze WHERE thread_id = @id", new { id = thread.Value });
        return rows.Count == 0 ? null : (rows[0].Item1, rows[0].Item2, rows[0].Item3 is not null);
    }

    /// <summary>討論串等待中的喚回排程數。</summary>
    public Task<long> PendingSchedulesAsync(ThreadId thread) =>
        ReadAsync<long>("SELECT count(*) FROM schedule WHERE kind = 'snooze' AND owner_id = @id AND state = 'pending'", new { id = thread.Value });

    /// <summary>以新開啟的查詢讀出檢視的前 <paramref name="count"/> 個討論串。</summary>
    public async Task<IReadOnlyList<ThreadSummary>> ListAsync(MailboxView view, int count = 50)
    {
        using IThreadListQuery query = Lists.Open(view);
        return (await query.LoadMoreAsync(count, Token)).Items;
    }

    /// <summary>資料夾窗格的快照。</summary>
    public async Task<MailboxDirectory> DirectoryAsync() => await Directory.GetAsync(Token);

    /// <summary>帳號的收件匣在資料夾窗格中的計數。</summary>
    public static FolderCounts InboxCounts(MailboxDirectory directory, SnoozeMailbox mailbox) =>
        directory.Accounts.Single(a => a.Account.Id == mailbox.Account).Folders.Single(f => f.Id == mailbox.Inbox).Counts;

    public void Dispose()
    {
        Scheduler.Dispose();
        Service.Dispose();
        Directory.Dispose();
        Writer.Dispose();
        Reader.Dispose();
        _scratch.Dispose();
    }

    private (SnoozeService Service, ScheduleService Scheduler) NewServices()
    {
        var service = new SnoozeService(Writer, Reader, Schedules, Operations, Replies, Clock, NullLogger<SnoozeService>.Instance);
        var scheduler = new ScheduleService(Writer, Schedules, [service], Clock, NullLogger<ScheduleService>.Instance);
        return (service, scheduler);
    }
}
