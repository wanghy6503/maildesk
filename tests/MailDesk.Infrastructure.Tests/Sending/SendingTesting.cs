using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Tests.Storage.Core;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Sending;

/// <summary>
/// 草稿參與者的替身：依契約檢查並轉換草稿的狀態（編輯中 → 已提交 → 編輯中，提交成功時刪除），並記錄每一次呼叫。
/// 可以要求凍結時擲出例外，驗證寄送與排程和它一起回復。
/// </summary>
internal sealed class FakeDraftParticipant : IDraftSubmissionParticipant
{
    private readonly Lock _gate = new();
    private readonly List<(string Call, DraftId Draft)> _calls = [];

    /// <summary>為真時 <see cref="MarkSubmitted"/> 擲出例外。</summary>
    public bool FailOnMarkSubmitted { get; set; }

    public IReadOnlyList<(string Call, DraftId Draft)> Calls
    {
        get
        {
            lock (_gate)
            {
                return [.. _calls];
            }
        }
    }

    public void MarkSubmitted(IWriteTransaction transaction, DraftId draft)
    {
        Record(nameof(MarkSubmitted), draft);
        if (FailOnMarkSubmitted)
        {
            throw new InvalidOperationException("The draft refused to be submitted.");
        }

        Transition(transaction, draft, "editing", "submitted");
    }

    public void ReturnToEditing(IWriteTransaction transaction, DraftId draft)
    {
        Record(nameof(ReturnToEditing), draft);
        Transition(transaction, draft, "submitted", "editing");
    }

    public void CompleteSent(IWriteTransaction transaction, DraftId draft)
    {
        Record(nameof(CompleteSent), draft);
        transaction.Connection.Execute("DELETE FROM draft WHERE id = @id", new { id = draft.Value }, transaction.Transaction);
    }

    private static void Transition(IWriteTransaction transaction, DraftId draft, string from, string to)
    {
        int rows = transaction.Connection.Execute(
            "UPDATE draft SET state = @to WHERE id = @id AND state = @from",
            new { id = draft.Value, from, to },
            transaction.Transaction);
        if (rows != 1)
        {
            throw new InvalidOperationException($"The draft is not {from}.");
        }
    }

    private void Record(string call, DraftId draft)
    {
        lock (_gate)
        {
            _calls.Add((call, draft));
        }
    }
}

/// <summary>
/// 寄送的測試環境：暫存目錄中的郵件資料庫（所有移轉）、產品的寫入者與讀取端、郵件儲存、寄送的狀態機、
/// 入口、讀取與排程的擁有者。寄送的通知以寫入者上的下一個請求為界線，所以一律使用真正的寫入者。
/// </summary>
internal sealed class SendingFixture : IDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    /// <summary>測試共用的快照位址；寄送只記錄它，不讀取內容。</summary>
    public static readonly ContentHash Snapshot = ContentHash.Parse(new string('a', ContentHash.Length));

    private readonly StorageScratch _scratch = new StorageScratch().WithDatabase(StorageSchema.Migrations);

    public SendingFixture(ILogger<SubmissionStore>? logger = null)
    {
        Time = new ManualTime(Start);
        Mail = new MailStore(Time);
        Writer = _scratch.Writer(TimeProvider.System, null, Mail);
        Reader = _scratch.Reader();
        Notifier = new SubmissionChangeNotifier(Writer, Writer);
        Store = new SubmissionStore(Drafts, Notifier, Time, logger ?? NullLogger<SubmissionStore>.Instance);
        Service = new SubmissionService(Writer, Reader, Store, Time);
        Outbox = new StorageSubmissionReader(Reader, Notifier, Time);
        Handler = new SendScheduleHandler(Store);
    }

    public ManualTime Time { get; }

    public MailStore Mail { get; }

    public StorageWriter Writer { get; }

    public StorageReader Reader { get; }

    public FakeDraftParticipant Drafts { get; } = new();

    public SubmissionChangeNotifier Notifier { get; }

    public SubmissionStore Store { get; }

    public SubmissionService Service { get; }

    public StorageSubmissionReader Outbox { get; }

    public SendScheduleHandler Handler { get; }

    public string DatabasePath => _scratch.DatabasePath;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public Task<T> WriteAsync<T>(Func<IWriteTransaction, T> work) =>
        Writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, work, Token);

    public Task WriteAsync(Action<IWriteTransaction> work) =>
        Writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, work, Token);

    public Task<T> ScalarAsync<T>(string sql, object? parameters = null) =>
        Reader.ReadAsync((connection, transaction) => connection.ExecuteScalar<T>(sql, parameters, transaction)!, Token);

    public Task<List<T>> QueryAsync<T>(string sql, object? parameters = null) =>
        Reader.ReadAsync((connection, transaction) => connection.Query<T>(sql, parameters, transaction).AsList(), Token);

    /// <summary>提交狀態在資料庫中的名稱；寄送不存在時為 <see langword="null"/>。</summary>
    public Task<string?> StateAsync(SubmissionId submission) =>
        ScalarAsync<string?>("SELECT state FROM submission WHERE id = @id", new { id = submission.Value });

    /// <summary>寄送的排程：(狀態, 到期時間)，依建立的順序。</summary>
    public Task<List<(string State, long DueAt)>> SchedulesAsync(SubmissionId submission) =>
        QueryAsync<(string, long)>("SELECT state, due_at FROM schedule WHERE kind = 'send' AND owner_id = @id ORDER BY id", new { id = submission.Value });

    public Task<AccountId> AddAccountAsync(AccountProvider provider = AccountProvider.Imap, string address = "me@example.com") =>
        WriteAsync(t => Mail.AddAccount(t, new NewAccount(address, "Me", provider)));

    public async Task<IdentityId> AccountIdentityAsync(AccountId account) =>
        new(await ScalarAsync<long>("SELECT id FROM identity WHERE account_id = @account AND is_account = 1", new { account = account.Value }));

    public Task<IdentityId> AddIdentityAsync(AccountId account, string address) =>
        WriteAsync(t => new IdentityId(t.Connection.ExecuteScalar<long>(
            """
            INSERT INTO identity (account_id, address, display_name, sort_order, created_at)
            VALUES (@account, @address, 'Alias', 1, 0) RETURNING id
            """,
            new { account = account.Value, address },
            t.Transaction)));

    public Task<DraftId> AddDraftAsync(AccountId account, IdentityId? identity = null) =>
        WriteAsync(t => new DraftId(t.Connection.ExecuteScalar<long>(
            """
            INSERT INTO draft (account_id, identity_id, kind, header_message_id, created_at, updated_at)
            VALUES (@account, @identity, 'new', @messageId, 0, 0) RETURNING id
            """,
            new { account = account.Value, identity = identity?.Value, messageId = $"<{Guid.NewGuid():N}@example.com>" },
            t.Transaction)));

    /// <summary>建立寄送需要的資料：草稿、身分與帳號由呼叫端提供。</summary>
    public static NewSubmission Request(AccountId account, IdentityId identity, DraftId draft) => new()
    {
        Draft = draft,
        Account = account,
        Identity = identity,
        Content = Snapshot,
        Size = 1234,
        Envelope = new SubmissionEnvelope("me@example.com", ["bob@example.org", "carol@example.net"]),
        MessageId = "<abcdefghijklmnopqrstuvwxyz@example.com>",
        Subject = "Quarterly report",
        Recipients = [new EmailAddress("Bob", "bob@example.org"), new EmailAddress(null, "carol@example.net")],
    };

    public Task<SubmissionId> CreateAsync(NewSubmission request) => WriteAsync(t => Store.Create(t, request));

    /// <summary>新帳號（預設是一般 IMAP）、它的帳號身分與一份草稿，建立一筆寄送；<paramref name="configure"/> 可以調整請求。</summary>
    public async Task<Sent> SubmitAsync(Func<NewSubmission, NewSubmission>? configure = null, AccountProvider provider = AccountProvider.Imap)
    {
        AccountId account = await AddAccountAsync(provider);
        IdentityId identity = await AccountIdentityAsync(account);
        DraftId draft = await AddDraftAsync(account, identity);
        NewSubmission request = Request(account, identity, draft);
        SubmissionId submission = await CreateAsync(configure is null ? request : configure(request));
        return new Sent(submission, account, identity, draft);
    }

    /// <summary>依排程服務的作法觸發寄送排程：以等待中為條件改為已觸發（或已錯過），成功才在同一個交易中通知擁有者。</summary>
    /// <returns>排程原本是等待中而且已改變時為真。</returns>
    public Task<bool> FireScheduleAsync(SubmissionId submission, bool missed = false) =>
        WriteAsync(t =>
        {
            long? schedule = t.Connection.ExecuteScalar<long?>(
                "SELECT id FROM schedule WHERE kind = 'send' AND owner_id = @owner AND state = 'pending'",
                new { owner = submission.Value },
                t.Transaction);
            if (schedule is null)
            {
                return false;
            }

            int changed = t.Connection.Execute(
                "UPDATE schedule SET state = @state, fired_at = @now WHERE id = @id AND state = 'pending'",
                new { id = schedule, state = missed ? "missed" : "fired", now = Time.Now.ToUnixTimeMilliseconds() },
                t.Transaction);
            if (changed != 1)
            {
                return false;
            }

            if (missed)
            {
                Handler.OnMissed(t, submission.Value);
            }
            else
            {
                Handler.OnFired(t, submission.Value);
            }

            return true;
        });

    /// <summary>開始提交並確認已改為提交中，傳回工作單。</summary>
    public async Task<SubmissionTicket> StartAsync(SubmissionId submission)
    {
        SubmissionStart start = await Service.BeginAsync(submission, Token);
        return Assert.IsType<SubmissionStarted>(start).Ticket;
    }

    public void Dispose()
    {
        Notifier.Dispose();
        Writer.Dispose();
        Reader.Dispose();
        _scratch.Dispose();
    }

    /// <summary>建立的寄送與它的帳號、身分與草稿。</summary>
    public sealed record Sent(SubmissionId Submission, AccountId Account, IdentityId Identity, DraftId Draft);
}

/// <summary>以事件計數等待寄送通知的觀察者。</summary>
internal sealed class ChangeCounter : IDisposable
{
    private readonly SubmissionChangeNotifier _notifier;
    private readonly Lock _gate = new();
    private int _count;
    private TaskCompletionSource _next = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ChangeCounter(SubmissionChangeNotifier notifier)
    {
        _notifier = notifier;
        _notifier.Changed += OnChanged;
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _count;
            }
        }
    }

    /// <summary>下一次通知；呼叫之後才發生的通知才算。</summary>
    public Task NextAsync()
    {
        lock (_gate)
        {
            return _next.Task;
        }
    }

    /// <summary>
    /// 等到累計的通知數達到 <paramref name=count/>。寄送的通知在寫入完成之後才非同步地引發，
    /// 所以測試以累計數確認前面的寫入都已通知，再觀察之後的寫入。
    /// </summary>
    public async Task WaitForCountAsync(int count)
    {
        while (true)
        {
            Task next;
            lock (_gate)
            {
                if (_count >= count)
                {
                    return;
                }

                next = _next.Task;
            }

            await next.WaitAsync(StorageScratch.Timeout, TestContext.Current.CancellationToken);
        }
    }

    public void Dispose() => _notifier.Changed -= OnChanged;

    private void OnChanged(object? sender, EventArgs e)
    {
        TaskCompletionSource completed;
        lock (_gate)
        {
            _count++;
            completed = _next;
            _next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        completed.SetResult();
    }
}
