using Dapper;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Core.Restore;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Restore;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using MailDesk.Infrastructure.Tests.Sending;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Restore;

/// <summary>
/// 由測試控制的還原後的暫停：記憶體中的狀態，<see cref="Release"/> 時依序通知訂閱者（與產品的實作相同，解除之後不能再回到暫停）。
/// 檢查各個元件的閘門時使用；資料庫中的暫停以 <see cref="StoredRestoreHold"/> 測試。
/// </summary>
internal sealed class TestRestoreHold : IRestoreHold
{
    /// <summary>測試使用的還原來源。</summary>
    public static readonly RestoreOrigin Origin = new(new DateTimeOffset(2026, 11, 30, 18, 0, 0, TimeSpan.Zero), BackupScope.UserData, "1.0.0-test");

    private readonly Lock _gate = new();
    private readonly List<Action<RestoreHoldState>> _handlers = [];
    private RestoreHoldState _state;

    public TestRestoreHold(bool held = true) =>
        _state = held ? new RestoreHoldState(true, Origin, Origin.BackupCreatedAt.AddHours(1), null) : RestoreHoldState.NotRestored;

    public RestoreHoldState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public bool IsHeld => State.IsHeld;

    /// <summary>目前的訂閱者數。</summary>
    public int Subscribers
    {
        get
        {
            lock (_gate)
            {
                return _handlers.Count;
            }
        }
    }

    public IDisposable Subscribe(Action<RestoreHoldState> handler)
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

    public Task ReleaseAsync(CancellationToken cancellationToken = default)
    {
        Release(DateTimeOffset.UtcNow);
        return Task.CompletedTask;
    }

    /// <summary>解除並在呼叫端的執行緒上依序通知訂閱者；已經解除或沒有暫停時不做任何事。</summary>
    public void Release(DateTimeOffset releasedAt)
    {
        RestoreHoldState released;
        Action<RestoreHoldState>[] handlers;
        lock (_gate)
        {
            if (!_state.IsHeld)
            {
                return;
            }

            _state = released = _state with { IsHeld = false, ReleasedAt = releasedAt };
            handlers = [.. _handlers];
        }

        foreach (Action<RestoreHoldState> handler in handlers)
        {
            handler(released);
        }
    }

    private sealed class Unsubscribe(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}

/// <summary>
/// 還原的測試環境：寄送的測試環境（暫存目錄中的郵件資料庫、產品的寫入者、讀取端、郵件儲存與寄送的狀態機），
/// 加上操作日誌，以及以還原管線的方式在另一條連線上準備資料庫、讀出暫停與還原核對的方法。
/// </summary>
internal sealed class RestoreFixture : IDisposable
{
    /// <summary>還原的來源：一份「設定與無法重新下載的資料」的備份。</summary>
    public static readonly RestoreOrigin Origin = new(new DateTimeOffset(2026, 11, 30, 18, 0, 0, TimeSpan.Zero), BackupScope.UserData, "1.2.3");

    private readonly List<IDisposable> _owned = [];

    public RestoreFixture()
    {
        Log = new OperationLog(Time);
        Connections = new StorageConnectionFactory(Sending.DatabasePath);
    }

    public SendingFixture Sending { get; } = new();

    public ManualTime Time => Sending.Time;

    public MailStore Mail => Sending.Mail;

    public OperationLog Log { get; }

    public StorageConnectionFactory Connections { get; }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>以還原管線的方式準備資料庫：另一條連線，資料庫沒有被其他寫入交易使用。</summary>
    public void Apply(RestoreOrigin? origin = null, DateTimeOffset? restoredAt = null)
    {
        using SqliteConnection connection = Connections.OpenWriteConnection();
        RestoredDatabasePreparation.Apply(connection, origin ?? Origin, restoredAt ?? Time.Now);
    }

    /// <summary>讀出資料庫中的暫停（模擬應用程式啟動）；釋放環境時一併釋放。</summary>
    public StoredRestoreHold LoadHold()
    {
        StoredRestoreHold hold = StoredRestoreHold.Load(Connections, Sending.Writer, Time, NullLogger<StoredRestoreHold>.Instance);
        _owned.Add(hold);
        return hold;
    }

    /// <summary>以讀出的暫停建立還原核對；釋放環境時一併釋放。</summary>
    public RestoreReviewService Review(StoredRestoreHold hold)
    {
        var review = new RestoreReviewService(Sending.Reader, hold, Sending.Outbox, Time, NullLogger<RestoreReviewService>.Instance);
        _owned.Add(review);
        return review;
    }

    public Task<T> ScalarAsync<T>(string sql, object? parameters = null) => Sending.ScalarAsync<T>(sql, parameters);

    public Task<List<T>> QueryAsync<T>(string sql, object? parameters = null) => Sending.QueryAsync<T>(sql, parameters);

    /// <summary>資料庫中的暫停：(備份時間, 範圍, 版本, 還原時間, 解除時間)；沒有時為 <see langword="null"/>。</summary>
    public async Task<(long Created, string Scope, string Version, long Restored, long? Released)?> HoldRowAsync() =>
        (await QueryAsync<(long, string, string, long, long?)>("SELECT backup_created_at, backup_scope, app_version, restored_at, released_at FROM restore_hold"))
            .Select(row => ((long, string, string, long, long?)?)row)
            .SingleOrDefault();

    /// <summary>寄送的 (狀態, 需要處理的原因, 下次嘗試的時間)。</summary>
    public async Task<(string State, string? Reason, long? NextAttemptAt)> SubmissionAsync(SubmissionId submission) =>
        (await QueryAsync<(string, string?, long?)>(
            "SELECT state, attention_reason, next_attempt_at FROM submission WHERE id = @id",
            new { id = submission.Value })).Single();

    /// <summary>一封在帳號收件匣（UID 1 起依序）的郵件，未讀。</summary>
    public Task<(MessageId Message, FolderId Inbox, long Uid)> InboxMessageAsync(AccountId account, string messageId, long uid = 1) =>
        Sending.WriteAsync(t =>
        {
            FolderId inbox = Mail.UpsertCollection(t, account, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
            StoredMessage stored = Mail.WriteMessage(t, account, TestMail.Message(messageId));
            Mail.UpsertPlacement(t, stored.Id, inbox, 1, uid, PlacementFlagSet.None);
            return (stored.Id, inbox, uid);
        });

    /// <summary>在日誌中寫入一個等待中的「標為已讀」，傳回操作的識別碼。</summary>
    public Task<long> MarkReadAsync(AccountId account, MessageId message, FolderId folder, long uid) =>
        Sending.WriteAsync(t => Log.Append(
            t,
            Log.CreateBatch(t, nameof(MailActionKind.MarkRead), 1, OperationSource.User),
            new PlannedOperation(account, folder, new SetFlagIntent(MailFlagKind.Seen, true), [new OperationTarget(message, new ConfirmedCopy(folder, 1, (uint)uid)) { Previous = false }])));

    /// <summary>操作的狀態。</summary>
    public Task<string> OperationStateAsync(long operation) =>
        ScalarAsync<string>("SELECT state FROM operation WHERE id = @id", new { id = operation });

    /// <summary>郵件投影後是否未讀。</summary>
    public async Task<bool> IsUnreadAsync(MessageId message) =>
        await ScalarAsync<long>("SELECT is_unread FROM message WHERE id = @id", new { id = message.Value }) != 0;

    public void Dispose()
    {
        foreach (IDisposable owned in Enumerable.Reverse(_owned))
        {
            owned.Dispose();
        }

        Sending.Dispose();
    }

    /// <summary>以 Dapper 在寫入交易中執行一個敘述（測試準備資料用）。</summary>
    public Task ExecuteAsync(string sql, object? parameters = null) =>
        Sending.WriteAsync(t => t.Connection.Execute(sql, parameters, t.Transaction));
}
