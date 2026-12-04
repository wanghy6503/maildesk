using System.Globalization;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Status;

namespace MailDesk.Presentation.Tests.Mailbox;

/// <summary>立即在呼叫的執行緒上執行的同步內容，代表通知已經在介面執行緒上送達。</summary>
internal sealed class InlineSynchronizationContext : SynchronizationContext
{
    public override void Post(SendOrPostCallback d, object? state) => d(state);

    public override void Send(SendOrPostCallback d, object? state) => d(state);
}

/// <summary>先排隊、由測試決定何時執行的同步內容，用來模擬通知晚一點才送達介面執行緒。</summary>
internal sealed class QueuedSynchronizationContext : SynchronizationContext
{
    private readonly Queue<(SendOrPostCallback Callback, object? State)> _queue = new();

    public int Pending => _queue.Count;

    public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue((d, state));

    public void RunAll()
    {
        while (_queue.TryDequeue(out var work))
        {
            work.Callback(work.State);
        }
    }
}

/// <summary>固定在某個時刻與時區的時間來源。</summary>
internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public static readonly TimeZoneInfo Taipei =
        TimeZoneInfo.CreateCustomTimeZone("Test+08", TimeSpan.FromHours(8), "Test+08", "Test+08");

    /// <summary>2026-12-24（星期四）15:30，UTC+8。</summary>
    public static readonly DateTimeOffset Thursday = new(2026, 12, 24, 15, 30, 0, TimeSpan.FromHours(8));

    public DateTimeOffset Now { get; set; } = now;

    public override TimeZoneInfo LocalTimeZone => Taipei;

    public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
}

/// <summary>在範圍內把目前執行緒的介面文化與格式文化設為指定的語言，結束時還原。</summary>
internal sealed class CultureScope : IDisposable
{
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
    private readonly CultureInfo _uiCulture = CultureInfo.CurrentUICulture;

    private CultureScope(string name)
    {
        var culture = CultureInfo.GetCultureInfo(name);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    public static CultureScope Chinese() => new("zh-TW");

    public static CultureScope English() => new("en-US");

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _culture;
        CultureInfo.CurrentUICulture = _uiCulture;
    }
}

internal static class Mail
{
    public static readonly AccountId Work = new(1);
    public static readonly AccountId Personal = new(2);

    public static readonly Account WorkAccount = new(Work, "青嶼科技", "me@example.com", 1);
    public static readonly Account PersonalAccount = new(Personal, "個人信箱", "me@example.org", 3);

    public static ThreadSummary Thread(
        long id,
        DateTimeOffset? time = null,
        AccountId? account = null,
        string subject = "主旨",
        string? snippet = "摘要",
        IReadOnlyList<EmailAddress>? senders = null,
        IReadOnlyList<EmailAddress>? recipients = null,
        int messageCount = 1,
        bool unread = false,
        bool starred = false,
        bool attachments = false,
        bool draft = false,
        bool pendingSync = false,
        bool needsAttention = false) => new(
            new ThreadId(id),
            account ?? Work,
            senders ?? [new EmailAddress("寄件者" + id, $"sender{id}@example.com")],
            recipients ?? [],
            subject,
            snippet,
            time ?? FixedTimeProvider.Thursday.AddMinutes(-id),
            messageCount,
            unread,
            starred,
            attachments,
            draft,
            pendingSync,
            needsAttention);

    /// <summary>1 到 <paramref name="count"/> 號討論串，越小的號碼越新，依清單順序排列。</summary>
    public static List<ThreadSummary> Threads(int count, AccountId? account = null) =>
        [.. Enumerable.Range(1, count).Select(i => Thread(i, account: account))];

    public static MailboxDirectory Directory(params Account[] accounts) => new(
        [.. accounts.Select(account => new AccountFolders(account, []))],
        new Dictionary<MailboxViewKind, FolderCounts>());

    /// <summary>沒有同步服務的狀態呈現模型；不需要帳號狀態的測試用它。</summary>
    public static SyncStatusViewModel NoSync() => new(null, new StatusBarService(), new InlineSynchronizationContext());

    /// <summary>接在指定的同步服務上的狀態呈現模型，通知立即套用。</summary>
    public static SyncStatusViewModel Sync(IMailSyncService service, StatusBarService? statusBar = null) =>
        new(service, statusBar ?? new StatusBarService(), new InlineSynchronizationContext());
}

/// <summary>由測試控制內容與時機的討論串清單來源。</summary>
internal sealed class FakeThreadSource : IThreadListSource
{
    private long _generation;

    /// <summary>每個檢視的全部討論串，依清單順序排列。</summary>
    public Func<MailboxView, IReadOnlyList<ThreadSummary>> Data { get; set; } = _ => [];

    /// <summary>為 <see langword="true"/> 時，載入要等測試呼叫 <see cref="FakeQuery.Release"/> 才完成。</summary>
    public bool HoldLoads { get; set; }

    public List<FakeQuery> Opened { get; } = [];

    public FakeQuery Last => Opened[^1];

    public IThreadListQuery Open(MailboxView view)
    {
        var query = new FakeQuery(this, view, ++_generation);
        Opened.Add(query);
        return query;
    }
}

internal sealed class FakeQuery(FakeThreadSource source, MailboxView view, long generation) : IThreadListQuery
{
    private TaskCompletionSource? _gate;
    private int _offset;

    public event EventHandler<ThreadListChange>? Changed;

    public MailboxView View { get; } = view;

    public long Generation { get; } = generation;

    public List<int> Requests { get; } = [];

    public bool IsDisposed { get; private set; }

    public async ValueTask<ThreadListPage> LoadMoreAsync(int count, CancellationToken cancellationToken)
    {
        Requests.Add(count);
        if (source.HoldLoads)
        {
            _gate = new TaskCompletionSource();
            await _gate.Task;
        }

        IReadOnlyList<ThreadSummary> all = source.Data(View);
        List<ThreadSummary> page = [.. all.Skip(_offset).Take(count)];
        _offset += page.Count;
        return new ThreadListPage(Generation, page, _offset < all.Count);
    }

    public void Release() => _gate!.SetResult();

    public void Emit(
        IEnumerable<ThreadId> order,
        IReadOnlyList<ThreadSummary>? added = null,
        IReadOnlyList<ThreadSummary>? updated = null,
        IReadOnlyList<ThreadRemoval>? removed = null,
        bool hasMore = false) =>
        Changed?.Invoke(this, new ThreadListChange(Generation, [.. order], added ?? [], updated ?? [], removed ?? [], hasMore));

    public void Dispose() => IsDisposed = true;
}

internal sealed class FakeDirectory : IMailboxDirectory
{
    public event EventHandler? Changed;

    public MailboxDirectory Value { get; set; } = Mail.Directory(Mail.WorkAccount, Mail.PersonalAccount);

    public ValueTask<MailboxDirectory> GetAsync(CancellationToken cancellationToken) => ValueTask.FromResult(Value);

    public void Change(MailboxDirectory value)
    {
        Value = value;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>由測試決定何時發布每個帳號狀態的同步服務。</summary>
internal sealed class FakeMailSyncService : IMailSyncService
{
    private readonly Dictionary<AccountId, AccountSyncStatus> _statuses = [];
    private readonly List<Action<AccountSyncStatus>> _handlers = [];

    public List<AccountId> SyncNowCalls { get; } = [];

    public List<AccountId> RetryCalls { get; } = [];

    public IReadOnlyList<AccountSyncStatus> Statuses => [.. _statuses.Values];

    public AccountSyncStatus? StatusOf(AccountId account) => _statuses.GetValueOrDefault(account);

    public IDisposable Subscribe(Action<AccountSyncStatus> handler)
    {
        _handlers.Add(handler);
        return new Unsubscribe(() => _handlers.Remove(handler));
    }

    /// <summary>發布一個狀態，像同步執行者那樣通知訂閱者。</summary>
    public void Publish(AccountSyncStatus status)
    {
        _statuses[status.Account] = status;
        foreach (Action<AccountSyncStatus> handler in _handlers.ToList())
        {
            handler(status);
        }
    }

    /// <summary>發布一個只指定狀態與錯誤的快照。</summary>
    public void Publish(
        AccountId account,
        AccountSyncState state,
        MailError? error = null,
        SyncActivity? activity = null,
        DateTimeOffset? lastFullRoundCompletedAt = null) =>
        Publish(new AccountSyncStatus
        {
            Account = account,
            State = state,
            Error = error,
            Activity = activity,
            LastFullRoundCompletedAt = lastFullRoundCompletedAt,
        });

    public Task StartAccountAsync(AccountId account, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task StopAccountAsync(AccountId account, AccountStopReason reason, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public void SyncNow(AccountId account) => SyncNowCalls.Add(account);

    public void Retry(AccountId account) => RetryCalls.Add(account);

    public void SettingsChanged(AccountId account)
    {
    }

    public void SystemResumed()
    {
    }

    private sealed class Unsubscribe(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}

internal sealed class FakeThreadReader : IThreadReader
{
    private readonly Dictionary<ThreadId, TaskCompletionSource> _gates = [];

    public Dictionary<ThreadId, ThreadContent> Threads { get; } = [];

    public Dictionary<MessageId, MessageBody> Bodies { get; } = [];

    public List<MessageId> BodyRequests { get; } = [];

    /// <summary>為 <see langword="true"/> 時，討論串內容要等測試呼叫 <see cref="Release"/> 才送達。</summary>
    public bool HoldThreads { get; set; }

    public async ValueTask<ThreadContent?> GetThreadAsync(ThreadId thread, CancellationToken cancellationToken)
    {
        if (HoldThreads)
        {
            var gate = new TaskCompletionSource();
            _gates[thread] = gate;
            await gate.Task;
        }

        return Threads.GetValueOrDefault(thread);
    }

    public ValueTask<MessageBody?> GetBodyAsync(MessageId message, CancellationToken cancellationToken)
    {
        BodyRequests.Add(message);
        return ValueTask.FromResult(Bodies.GetValueOrDefault(message));
    }

    public void Release(ThreadId thread) => _gates[thread].SetResult();
}
