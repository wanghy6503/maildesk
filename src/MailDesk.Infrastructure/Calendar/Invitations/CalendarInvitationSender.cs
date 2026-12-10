using System.Text;
using System.Text.Json;
using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Restore;
using MailDesk.Core.Sending.Freezing;
using MailDesk.Infrastructure.Calendar.Editing;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Calendar.Storage;
using MailDesk.Infrastructure.Calendar.Writes;
using MailDesk.Infrastructure.Invites;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Calendar.Invitations;

/// <summary>
/// 寄出記錄在 <c>calendar_invitation</c> 的邀請郵件，每一封恰好一次：在一個寫入交易中建立草稿並記下它（已建立草稿），
/// 再以凍結交給寄送的管線（之後由提交狀態機保證不重送），最後標示完成。
/// </summary>
/// <remarks>
/// <para>
/// 只處理待寄的記錄（與已建立草稿的記錄的復原），狀態以明確列出的值篩選：其他狀態（例如寫入還沒有確認的）不在處理的範圍。
/// 當機之後依狀態繼續：已建立草稿而草稿仍是編輯中的凍結它；草稿已提交（已凍結）、已捨棄或已不存在（寄出之後清除）的標示完成，
/// 所以不會建立第二份草稿，也不會重寄。
/// </para>
/// <para>
/// 郵件不經撰寫檢視：純文字的摘要加上 <c>text/calendar; method=…</c> 的部分，與回覆邀請相同的組裝方式；寄出之後在寄件備份中可見。
/// 寄件身分是帳號中位址與主辦人相同的身分（提議新時間是我的與會者），都不是時是帳號身分；沒有可以寄送的身分或凍結失敗時
/// 刪除草稿並列入需要處理（<see cref="ICalendarInvitations"/>）。
/// </para>
/// <para>
/// 啟動時、每次記錄邀請、寫入確認與還原後的暫停解除時處理一次；處理一次只進行一個，期間的要求合併成之後的一次。
/// 還原後的暫停期間不處理。日誌只記錄識別碼、狀態與數量，不記錄位址、主旨與行事曆的內容。
/// </para>
/// </remarks>
public sealed partial class CalendarInvitationSender : ICalendarInvitations, IHostedService, IDisposable
{
    /// <summary>行事曆部分在草稿中的檔名。</summary>
    public const string FileName = "invite.ics";

    private const string Pending = "pending";

    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly IIdentityDirectory _identities;
    private readonly DraftStore _drafts;
    private readonly ISendFreezer _freezer;
    private readonly ContentStore _content;
    private readonly TimeProvider _time;
    private readonly RandomFill _random;
    private readonly ILogger<CalendarInvitationSender> _logger;
    private readonly CalendarStore? _calendars;
    private readonly IRestoreHold? _hold;
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private IDisposable? _holdSubscription;
    private Task _idle = Task.CompletedTask;
    private bool _started;
    private bool _running;
    private bool _again;
    private bool _disposed;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="writer">寫入者：記錄、草稿與狀態。</param>
    /// <param name="identities">寄件身分。</param>
    /// <param name="drafts">草稿儲存：建立邀請郵件的草稿，失敗時刪除它。</param>
    /// <param name="freezer">凍結：交給寄送的管線。</param>
    /// <param name="content">內容檔案區：行事曆部分寫在這裡，成為草稿的附件內容。</param>
    /// <param name="timeProvider">記錄的時間。</param>
    /// <param name="random">郵件的 Message-ID 的亂數來源；正式環境是密碼學等級的亂數。</param>
    /// <param name="logger">日誌。</param>
    /// <param name="calendars">行事曆的儲存：記錄邀請與寫入確認時處理；沒有時只在啟動與記錄提議時處理。</param>
    /// <param name="hold">還原後的暫停：暫停期間不處理，解除時處理。</param>
    public CalendarInvitationSender(
        IStorageReader reader,
        IStorageWriter writer,
        IIdentityDirectory identities,
        DraftStore drafts,
        ISendFreezer freezer,
        ContentStore content,
        TimeProvider timeProvider,
        RandomFill random,
        ILogger<CalendarInvitationSender> logger,
        CalendarStore? calendars = null,
        IRestoreHold? hold = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(identities);
        ArgumentNullException.ThrowIfNull(drafts);
        ArgumentNullException.ThrowIfNull(freezer);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(random);
        ArgumentNullException.ThrowIfNull(logger);
        _reader = reader;
        _writer = writer;
        _identities = identities;
        _drafts = drafts;
        _freezer = freezer;
        _content = content;
        _time = timeProvider;
        _random = random;
        _logger = logger;
        _calendars = calendars;
        _hold = hold;
    }

    /// <inheritdoc/>
    public event EventHandler? Changed;

    /// <summary>最近一次處理；供呼叫端等待，這個工作本身不會失敗。</summary>
    public Task Idle
    {
        get
        {
            lock (_gate)
            {
                return _idle;
            }
        }
    }

    /// <summary>開始：訂閱記錄、寫入確認與暫停的解除，並處理一次（上一次執行留下的記錄）。只有第一次呼叫有作用。</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_started || _disposed)
            {
                return;
            }

            _started = true;
        }

        if (_calendars is not null)
        {
            _calendars.InvitationsRecorded += OnSignal;
            _calendars.WriteConfirmed += OnSignal;
        }

        _holdSubscription = _hold?.Subscribe(state =>
        {
            if (!state.IsHeld)
            {
                Signal();
            }
        });
        Signal();
    }

    /// <summary>要求處理一次待寄的記錄；處理進行中時合併成之後的一次。開始之前與釋放之後不做任何事。</summary>
    public void Signal()
    {
        lock (_gate)
        {
            if (!_started || _disposed)
            {
                return;
            }

            if (_running)
            {
                _again = true;
                return;
            }

            _running = true;
            _idle = Task.Run(RunAsync);
        }
    }

    /// <summary>
    /// 記錄一封要寄的邀請郵件（提議新時間、拒絕提議：不是由行事曆的寫入產生的）並要求處理。沒有收件者時不記錄。
    /// </summary>
    /// <returns>記錄的邀請郵件；沒有收件者時為 <see langword="null"/>。</returns>
    public async Task<CalendarInvitationId?> RecordAsync(AccountId account, CalendarInvitationPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Recipients.Count == 0)
        {
            return null;
        }

        long id = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => t.Connection.ExecuteScalar<long>(
                """
                INSERT INTO calendar_invitation (account_id, change_id, method, recipients, calendar_text, subject, summary, state, created_at)
                VALUES (@account, 0, @method, @recipients, @calendar, @subject, @summary, 'pending', @now) RETURNING id
                """,
                new
                {
                    account = account.Value,
                    method = CalendarStore.MethodName(plan.Method),
                    recipients = JsonSerializer.Serialize(plan.Recipients),
                    calendar = plan.CalendarText,
                    subject = plan.Subject,
                    summary = plan.Summary,
                    now = _time.GetUtcNow().ToUnixTimeMilliseconds(),
                },
                t.Transaction),
            cancellationToken).ConfigureAwait(false);
        Signal();
        return new CalendarInvitationId(id);
    }

    /// <summary>
    /// 處理目前所有待寄的記錄（以及已建立草稿而還沒有完成的）。暫停期間不處理。一般由 <see cref="Signal"/> 在背景呼叫；
    /// 測試可以直接呼叫，但不要與背景的處理同時進行。
    /// </summary>
    public async Task ProcessAsync(CancellationToken cancellationToken = default)
    {
        if (_hold?.IsHeld == true)
        {
            return;
        }

        List<Row> rows = await _reader.ReadAsync(
            (connection, transaction) => connection.Query<Row>(
                """
                SELECT id AS Id, account_id AS Account, method AS Method, recipients AS Recipients, calendar_text AS CalendarText,
                       subject AS Subject, summary AS Summary, draft_id AS Draft, state AS State
                FROM calendar_invitation WHERE state IN ('pending', 'drafted') ORDER BY id
                """,
                transaction: transaction).AsList(),
            cancellationToken).ConfigureAwait(false);
        foreach (Row row in rows)
        {
            if (_hold?.IsHeld == true)
            {
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await SendAsync(row, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // 一封的非預期錯誤不擋住其他的：記錄之後維持原本的狀態，下一次處理時再試
            catch (Exception exception)
#pragma warning restore CA1031
            {
                InvitationFailed(row.Id, exception);
            }
        }
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<CalendarInvitationProblem>> GetProblemsAsync(CancellationToken cancellationToken = default) =>
        _reader.ReadAsync<IReadOnlyList<CalendarInvitationProblem>>(
            (connection, transaction) => [.. connection.Query<ProblemRow>(
                """
                SELECT id AS Id, account_id AS Account, method AS Method, subject AS Subject, last_error AS Error, created_at AS CreatedAt
                FROM calendar_invitation WHERE state = 'attention' ORDER BY created_at, id
                """,
                transaction: transaction).Select(row => row.ToProblem())],
            cancellationToken);

    /// <inheritdoc/>
    public async Task RetryAsync(CalendarInvitationId invitation, CancellationToken cancellationToken = default)
    {
        int changed = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => t.Connection.Execute(
                "UPDATE calendar_invitation SET state = 'pending', last_error = NULL, draft_id = NULL WHERE id = @id AND state = 'attention'",
                new { id = invitation.Value },
                t.Transaction),
            cancellationToken).ConfigureAwait(false);
        if (changed > 0)
        {
            Changed?.Invoke(this, EventArgs.Empty);
            Signal();
        }
    }

    /// <inheritdoc/>
    public async Task DiscardAsync(CalendarInvitationId invitation, CancellationToken cancellationToken = default)
    {
        int changed = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => t.Connection.Execute(
                "DELETE FROM calendar_invitation WHERE id = @id AND state = 'attention'",
                new { id = invitation.Value },
                t.Transaction),
            cancellationToken).ConfigureAwait(false);
        if (changed > 0)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    Task IHostedService.StartAsync(CancellationToken cancellationToken)
    {
        Start();
        return Task.CompletedTask;
    }

    async Task IHostedService.StopAsync(CancellationToken cancellationToken)
    {
        Stop();
        await Idle.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        Stop();
        _lifetime.Dispose();
    }

    private void Stop()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        if (_calendars is not null)
        {
            _calendars.InvitationsRecorded -= OnSignal;
            _calendars.WriteConfirmed -= OnSignal;
        }

        _holdSubscription?.Dispose();
        _lifetime.Cancel();
    }

    private void OnSignal(object? sender, EventArgs e) => Signal();

    private async Task RunAsync()
    {
        while (true)
        {
            try
            {
                await ProcessAsync(_lifetime.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
            }
#pragma warning disable CA1031 // 背景的處理：記錄之後等下一次要求再試，記錄仍是待寄或已建立草稿
            catch (Exception exception)
#pragma warning restore CA1031
            {
                ProcessingFailed(exception);
            }

            lock (_gate)
            {
                if (!_again || _disposed)
                {
                    _running = false;
                    return;
                }

                _again = false;
            }
        }
    }

    private async Task SendAsync(Row row, CancellationToken cancellationToken)
    {
        var account = new AccountId(row.Account);
        DraftId draft;
        long revision = 1;
        if (row.State == Pending)
        {
            SendingIdentity? identity = await IdentityAsync(account, row, cancellationToken).ConfigureAwait(false);
            if (identity is null)
            {
                await ProblemAsync(row.Id, null, CalendarInvitationProblemReason.IdentityUnavailable).ConfigureAwait(false);
                return;
            }

            StoredContent stored = await _content.WriteAsync(Encoding.UTF8.GetBytes(row.CalendarText), cancellationToken).ConfigureAwait(false);
            NewDraft created = Draft(account, identity, row, stored);

            // 建立草稿與記下草稿在同一個交易中：記錄已不是待寄（被刪除或已處理）時不建立
            DraftId? written = await _writer.ExecuteAsync(
                WritePriority.Interactive,
                ChangeOrigin.LocalAction,
                t =>
                {
                    string? state = t.Connection.ExecuteScalar<string?>("SELECT state FROM calendar_invitation WHERE id = @id", new { id = row.Id }, t.Transaction);
                    if (state != Pending)
                    {
                        return (DraftId?)null;
                    }

                    DraftId id = _drafts.Create(t, created);
                    t.Connection.Execute(
                        "UPDATE calendar_invitation SET state = 'drafted', draft_id = @draft WHERE id = @id",
                        new { draft = id.Value, id = row.Id },
                        t.Transaction);
                    return id;
                },
                cancellationToken).ConfigureAwait(false);
            if (written is not { } made)
            {
                return;
            }

            draft = made;
        }
        else
        {
            (string State, long Revision)? current = row.Draft is { } existing
                ? await _reader.ReadAsync(
                    (connection, transaction) => connection.QuerySingleOrDefault<(string, long)?>(
                        "SELECT state, revision FROM draft WHERE id = @id",
                        new { id = existing },
                        transaction),
                    cancellationToken).ConfigureAwait(false)
                : null;

            // 草稿已提交（上一次已凍結）、已捨棄或已不存在（寄出之後清除）：不再建立、不再凍結
            if (current is not { State: "editing" } editing)
            {
                await FinishAsync(row.Id).ConfigureAwait(false);
                return;
            }

            draft = new DraftId(row.Draft!.Value);
            revision = editing.Revision;
        }

        // 草稿已經寫入：之後不再因取消而中斷，凍結它或列入需要處理，不留下半途的草稿
        SendFreezeResult frozen = await _freezer.FreezeAsync(new SendFreezeRequest(draft, revision), CancellationToken.None).ConfigureAwait(false);
        switch (frozen.Status)
        {
            case SendFreezeStatus.Frozen:
                await FinishAsync(row.Id).ConfigureAwait(false);
                InvitationQueued(row.Id, frozen.Submission!.Value.Value);
                return;
            case SendFreezeStatus.DraftNotEditable:
                // 已經凍結過（例如凍結之後、標示完成之前中斷）
                await FinishAsync(row.Id).ConfigureAwait(false);
                return;
            case SendFreezeStatus.DraftChanged:
                // 草稿在建立之後被修改：留給下一次以新的修訂凍結
                return;
            default:
                await ProblemAsync(
                    row.Id,
                    draft,
                    frozen.Status == SendFreezeStatus.IdentityUnavailable ? CalendarInvitationProblemReason.IdentityUnavailable : CalendarInvitationProblemReason.Failed).ConfigureAwait(false);
                return;
        }
    }

    /// <summary>
    /// 寄件身分：帳號中位址與寄件者相同的身分（提議新時間是我的與會者，其他是主辦人），都不是時是帳號身分，再沒有時是第一個身分。
    /// </summary>
    private async Task<SendingIdentity?> IdentityAsync(AccountId account, Row row, CancellationToken cancellationToken)
    {
        IReadOnlyList<SendingIdentity> all = await _identities.ListAsync(cancellationToken).ConfigureAwait(false);
        List<SendingIdentity> mine = [.. all.Where(identity => identity.Account == account)];
        string sender = SenderAddress(row.CalendarText, row.Method == "counter");
        return (sender.Length > 0 ? mine.FirstOrDefault(identity => AddressEquivalence.AreEquivalent(identity.Address, sender)) : null)
            ?? mine.FirstOrDefault(identity => identity.IsAccountIdentity)
            ?? mine.FirstOrDefault();
    }

    /// <summary>行事曆檔中寄件者的位址：第一個事件的主辦人，或（提議新時間）第一個與會者；沒有時是空字串。</summary>
    private static string SenderAddress(string text, bool attendee)
    {
        if (IcalDocument.Parse(text) is not { } document || document.Root.Blocks.FirstOrDefault(block => block.Is("VEVENT")) is not { } item)
        {
            return string.Empty;
        }

        return IcalValues.MailtoAddress(item.Lines.FirstOrDefault(line => line.Is(attendee ? "ATTENDEE" : "ORGANIZER"))?.Value);
    }

    private NewDraft Draft(AccountId account, SendingIdentity identity, Row row, StoredContent stored)
    {
        List<string> recipients = JsonSerializer.Deserialize<List<string>>(row.Recipients) ?? [];
        return new NewDraft(account, DraftKind.New, DraftMessageId.Create(identity.Address, _random), DraftFormat.Plain)
        {
            Identity = identity.Id,
            Addresses = new DraftAddresses([.. recipients.Select(address => new EmailAddress(null, address))], [], []),
            Subject = row.Subject,
            Document = StorageMessageInvites.PlainDocument(row.Summary),
            BodyText = row.Summary,
            Attachments =
            [
                new NewDraftAttachment(FileName, ContentType(row.Method), DraftAttachmentSource.Message)
                {
                    ContentHash = stored.Hash.Value,
                    Size = stored.Length,
                },
            ],
        };
    }

    /// <summary>行事曆部分的類型：寄送的組裝依 <c>method</c> 參數把它放進 <c>multipart/alternative</c>。</summary>
    private static string ContentType(string method) => "text/calendar; charset=utf-8; method=" + method.ToUpperInvariant();

    private Task<int> FinishAsync(long id) =>
        _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => t.Connection.Execute(
                "UPDATE calendar_invitation SET state = 'done' WHERE id = @id AND state IN ('pending', 'drafted')",
                new { id },
                t.Transaction),
            CancellationToken.None);

    /// <summary>列入需要處理：草稿（有時）刪除，記錄的狀態與原因一起寫入。</summary>
    private async Task ProblemAsync(long id, DraftId? draft, CalendarInvitationProblemReason reason)
    {
        await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                if (draft is { } created)
                {
                    _drafts.Delete(t, created);
                }

                return t.Connection.Execute(
                    "UPDATE calendar_invitation SET state = 'attention', last_error = @reason, draft_id = NULL WHERE id = @id",
                    new { id, reason = ReasonName(reason) },
                    t.Transaction);
            },
            CancellationToken.None).ConfigureAwait(false);
        InvitationNotSent(id, reason);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static string ReasonName(CalendarInvitationProblemReason reason) => reason switch
    {
        CalendarInvitationProblemReason.IdentityUnavailable => "identity",
        _ => "failed",
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "Calendar invitation {InvitationId} was frozen into submission {SubmissionId}")]
    private partial void InvitationQueued(long invitationId, long submissionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Calendar invitation {InvitationId} was not sent: {Reason}")]
    private partial void InvitationNotSent(long invitationId, CalendarInvitationProblemReason reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Sending calendar invitation {InvitationId} failed unexpectedly; it stays queued")]
    private partial void InvitationFailed(long invitationId, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Processing the calendar invitations failed; they stay queued")]
    private partial void ProcessingFailed(Exception exception);

    private sealed class Row
    {
        public long Id { get; init; }

        public long Account { get; init; }

        public string Method { get; init; } = string.Empty;

        public string Recipients { get; init; } = "[]";

        public string CalendarText { get; init; } = string.Empty;

        public string Subject { get; init; } = string.Empty;

        public string Summary { get; init; } = string.Empty;

        public long? Draft { get; init; }

        public string State { get; init; } = string.Empty;
    }

    private sealed class ProblemRow
    {
        public long Id { get; init; }

        public long Account { get; init; }

        public string Method { get; init; } = string.Empty;

        public string Subject { get; init; } = string.Empty;

        public string? Error { get; init; }

        public long CreatedAt { get; init; }

        public CalendarInvitationProblem ToProblem() => new(
            new CalendarInvitationId(Id),
            new AccountId(Account),
            Method switch
            {
                "cancel" => CalendarInvitationKind.Cancel,
                "counter" => CalendarInvitationKind.Counter,
                "declinecounter" => CalendarInvitationKind.DeclineCounter,
                _ => CalendarInvitationKind.Request,
            },
            Subject,
            Error == "identity" ? CalendarInvitationProblemReason.IdentityUnavailable : CalendarInvitationProblemReason.Failed,
            DateTimeOffset.FromUnixTimeMilliseconds(CreatedAt));
    }
}
