using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Sending.Transport;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Sending.Transport;

/// <summary>
/// 寄送工作者的測試環境：暫存目錄中的郵件資料庫、產品的寫入者、讀取端與寄送狀態機，以只在測試推進時前進的時間來源計時；
/// 傳輸、連線設定、網路與帳號狀態都是替身。
/// </summary>
internal sealed class WorkerFixture : IAsyncDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly StorageScratch _scratch = new StorageScratch().WithDatabase(StorageSchema.Migrations);
    private SendingWorker? _worker;

    public WorkerFixture()
    {
        Mail = new MailStore(Time);
        Writer = _scratch.Writer(TimeProvider.System, null, Mail);
        Reader = _scratch.Reader();
        Notifier = new SubmissionChangeNotifier(Writer, Writer);
        Store = new SubmissionStore(new FakeDraftParticipant(), Notifier, Time, NullLogger<SubmissionStore>.Instance);
        Service = new SubmissionService(Writer, Reader, Store, Time);
    }

    public ManualTimeProvider Time { get; } = new(Start);

    public MailStore Mail { get; }

    public StorageWriter Writer { get; }

    public StorageReader Reader { get; }

    public SubmissionChangeNotifier Notifier { get; }

    public SubmissionStore Store { get; }

    public SubmissionService Service { get; }

    public FakeTransport Transport { get; } = new();

    public FakeSettingsStore Settings { get; } = new();

    public FakeNetwork Network { get; } = new();

    public FakeAccountStatuses Accounts { get; } = new();

    /// <summary>工作者回報帳號狀態的驗證失敗，依呼叫的順序。</summary>
    public List<(AccountId Account, MailError Error)> Reports { get; } = [];

    public SendingWorker Worker => _worker ?? throw new InvalidOperationException("The worker has not been started.");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async Task<SendingWorker> StartWorkerAsync()
    {
        _worker = new SendingWorker(
            Service,
            Notifier,
            Transport,
            Settings,
            Reader,
            Network,
            Accounts,
            (account, error) =>
            {
                lock (Reports)
                {
                    Reports.Add((account, error));
                }
            },
            Time,
            NullLogger<SendingWorker>.Instance);
        await _worker.StartAsync(Token);
        return _worker;
    }

    public Task<AccountId> AddAccountAsync(string address) =>
        Writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, t => Mail.AddAccount(t, new NewAccount(address, "Me", AccountProvider.Imap)), Token);

    /// <summary>在帳號建立一筆待送出的寄送（帳號身分、一份草稿）。</summary>
    public async Task<SubmissionId> SubmitAsync(AccountId account)
    {
        return await Writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                var identity = new IdentityId(t.Connection.ExecuteScalar<long>(
                    "SELECT id FROM identity WHERE account_id = @account AND is_account = 1",
                    new { account = account.Value },
                    t.Transaction));
                var draft = new DraftId(t.Connection.ExecuteScalar<long>(
                    """
                    INSERT INTO draft (account_id, identity_id, kind, header_message_id, created_at, updated_at)
                    VALUES (@account, @identity, 'new', @messageId, 0, 0) RETURNING id
                    """,
                    new { account = account.Value, identity = identity.Value, messageId = $"<{Guid.NewGuid():N}@example.com>" },
                    t.Transaction));
                return Store.Create(t, SendingFixture.Request(account, identity, draft) with { MessageId = $"<{Guid.NewGuid():N}@example.com>" });
            },
            Token);
    }

    public Task<string?> StateAsync(SubmissionId submission) =>
        Reader.ReadAsync((c, t) => c.ExecuteScalar<string?>("SELECT state FROM submission WHERE id = @id", new { id = submission.Value }, t), Token);

    public Task<(long Attempts, long? NextAttemptAt)> AttemptsAsync(SubmissionId submission) =>
        Reader.ReadAsync(
            (c, t) => c.QuerySingle<(long, long?)>("SELECT attempts, next_attempt_at FROM submission WHERE id = @id", new { id = submission.Value }, t),
            Token);

    /// <summary>等到提交狀態成為 <paramref name="state"/>。</summary>
    public Task WaitForStateAsync(SubmissionId submission, string state) =>
        Eventually.Async(async () => await StateAsync(submission) == state, $"submission {submission.Value} to be {state}");

    public async ValueTask DisposeAsync()
    {
        if (_worker is not null)
        {
            // 測試失敗時可能還有進行中的提交；以真實時間的期限中斷它們，不必推進時間來源
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _worker.StopAsync(timeout.Token);
            await _worker.DisposeAsync();
        }

        Notifier.Dispose();
        Writer.Dispose();
        Reader.Dispose();
        _scratch.Dispose();
    }
}

/// <summary>在條件成立之前反覆檢查；可以每次推進時間來源，讓計時器到期的順序不影響結果。</summary>
internal static class Eventually
{
    public static async Task Async(Func<Task<bool>> condition, string description, ManualTimeProvider? time = null, TimeSpan? advance = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(StorageScratch.Timeout);
        while (!await condition())
        {
            if (timeout.IsCancellationRequested)
            {
                Assert.Fail($"Timed out waiting for {description}.");
            }

            if (time is not null && advance is { } step)
            {
                time.Advance(step);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken);
        }
    }

    public static Task That(Func<bool> condition, string description, ManualTimeProvider? time = null, TimeSpan? advance = null) =>
        Async(() => Task.FromResult(condition()), description, time, advance);

    /// <summary>
    /// 給工作者一段時間做它不該做的事：沒有可以等待的事件時，否定的斷言只能在一段時間之後檢查。
    /// </summary>
    public static Task Settle() => Task.Delay(TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);
}

/// <summary>傳輸的替身：記錄每一次呼叫，依序取用測試排入的行為；沒有排入時立即接受。</summary>
internal sealed class FakeTransport : ISubmissionTransport
{
    private readonly Lock _gate = new();
    private readonly Queue<Func<SubmissionTicket, CancellationToken, Task<SubmissionResult>>> _behaviors = new();
    private readonly List<SubmissionTicket> _calls = [];
    private int _running;
    private int _maxConcurrent;

    public IReadOnlyList<SubmissionTicket> Calls
    {
        get
        {
            lock (_gate)
            {
                return [.. _calls];
            }
        }
    }

    public int MaxConcurrent => Volatile.Read(ref _maxConcurrent);

    /// <summary>下一次呼叫的行為。</summary>
    public void Then(Func<SubmissionTicket, CancellationToken, Task<SubmissionResult>> behavior)
    {
        lock (_gate)
        {
            _behaviors.Enqueue(behavior);
        }
    }

    public void ThenReturn(SubmissionResult result) => Then((_, _) => Task.FromResult(result));

    /// <summary>下一次呼叫等到傳回的來源被設定結果才完成。</summary>
    public TaskCompletionSource<SubmissionResult> ThenBlock()
    {
        var release = new TaskCompletionSource<SubmissionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Then((_, _) => release.Task);
        return release;
    }

    public Task WaitForCallsAsync(int count) => Eventually.That(() => Calls.Count >= count, $"{count} transport call(s)");

    public async Task<SubmissionResult> SubmitAsync(SubmissionTicket ticket, AccountConnectionSettings settings, CancellationToken cancellationToken)
    {
        Func<SubmissionTicket, CancellationToken, Task<SubmissionResult>>? behavior;
        lock (_gate)
        {
            _calls.Add(ticket);
            _behaviors.TryDequeue(out behavior);
        }

        int running = Interlocked.Increment(ref _running);
        int max;
        do
        {
            max = Volatile.Read(ref _maxConcurrent);
        }
        while (running > max && Interlocked.CompareExchange(ref _maxConcurrent, running, max) != max);

        try
        {
            // 測試失敗而沒有放行時，關閉的中斷仍能結束這次呼叫
            return behavior is null ? new SubmissionAccepted("2.0.0 Ok") : await behavior(ticket, cancellationToken).WaitAsync(cancellationToken);
        }
        finally
        {
            Interlocked.Decrement(ref _running);
        }
    }
}

/// <summary>連線設定的替身：預設每個帳號都是以密碼登入的設定。</summary>
internal sealed class FakeSettingsStore : IAccountSettingsStore
{
    public AuthenticationMethod Authentication { get; set; } = AuthenticationMethod.Password;

    public AccountSettingsStatus Status { get; set; } = AccountSettingsStatus.Loaded;

    public Task<AccountSettingsReadResult> ReadAsync(AccountId account, CancellationToken cancellationToken = default)
    {
        if (Status != AccountSettingsStatus.Loaded)
        {
            return Task.FromResult(AccountSettingsReadResult.Unavailable(Status));
        }

        SecretId secret = SecretId.New();
        OAuthClientRegistration? client = Authentication == AuthenticationMethod.OAuth2
            ? new OAuthClientRegistration(OAuthProvider.Google, "desktop-client.example", SecretId.New(), null)
            : null;
        return Task.FromResult(AccountSettingsReadResult.Loaded(new AccountConnectionSettings(
            new ServerSettings("imap.example.com", 993, ConnectionSecurity.SslOnConnect, "me@example.com", Authentication, secret),
            new ServerSettings("smtp.example.com", 465, ConnectionSecurity.SslOnConnect, "me@example.com", Authentication, secret),
            client)));
    }

    public Task<bool> WriteAsync(AccountId account, AccountConnectionSettings settings, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<IReadOnlySet<SecretId>> ListSecretsAsync(AccountId account, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

/// <summary>網路可用性的替身。</summary>
internal sealed class FakeNetwork : INetworkAvailability
{
    private readonly Lock _gate = new();
    private readonly List<Action<bool>> _handlers = [];
    private volatile bool _available = true;

    public bool IsAvailable => _available;

    public void Set(bool available)
    {
        _available = available;
        Action<bool>[] handlers;
        lock (_gate)
        {
            handlers = [.. _handlers];
        }

        foreach (Action<bool> handler in handlers)
        {
            handler(available);
        }
    }

    public IDisposable Subscribe(Action<bool> changed)
    {
        lock (_gate)
        {
            _handlers.Add(changed);
        }

        return new Unsubscribe(() =>
        {
            lock (_gate)
            {
                _handlers.Remove(changed);
            }
        });
    }

    private sealed class Unsubscribe(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}

/// <summary>帳號狀態的替身：測試發布狀態，訂閱者依序收到。</summary>
internal sealed class FakeAccountStatuses : IMailSyncService
{
    private readonly Lock _gate = new();
    private readonly Dictionary<AccountId, AccountSyncStatus> _statuses = [];
    private readonly List<Action<AccountSyncStatus>> _handlers = [];

    public IReadOnlyList<AccountSyncStatus> Statuses
    {
        get
        {
            lock (_gate)
            {
                return [.. _statuses.Values];
            }
        }
    }

    public void Publish(AccountId account, AccountSyncState state)
    {
        var status = new AccountSyncStatus { Account = account, State = state };
        Action<AccountSyncStatus>[] handlers;
        lock (_gate)
        {
            _statuses[account] = status;
            handlers = [.. _handlers];
        }

        foreach (Action<AccountSyncStatus> handler in handlers)
        {
            handler(status);
        }
    }

    public AccountSyncStatus? StatusOf(AccountId account)
    {
        lock (_gate)
        {
            return _statuses.GetValueOrDefault(account);
        }
    }

    public IDisposable Subscribe(Action<AccountSyncStatus> handler)
    {
        lock (_gate)
        {
            _handlers.Add(handler);
        }

        return new Unsubscribe(() =>
        {
            lock (_gate)
            {
                _handlers.Remove(handler);
            }
        });
    }

    public Task StartAccountAsync(AccountId account, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task StopAccountAsync(AccountId account, AccountStopReason reason, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public void SyncNow(AccountId account)
    {
    }

    public void Retry(AccountId account)
    {
    }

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
