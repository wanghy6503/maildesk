using Dapper;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Proposals;

/// <summary>
/// 提案的保存（郵件資料庫的 <c>ai_proposal</c> 與 <c>ai_proposal_thread</c>）：工具與代理經由 <see cref="IAiProposalSink"/> 記錄提案，
/// 介面經由 <see cref="IAiProposalStore"/> 列出、觀察與轉換狀態。只記錄與通知，**不執行任何動作**，也不參考任何會造成副作用的服務；
/// 執行提案的型別在介面層，只由使用者的確認路徑呼叫。
/// </summary>
/// <remarks>
/// <para>
/// 每個狀態轉換是一個寫入交易中的條件式更新（例如「待確認才改為處理中」），寫入者一次只執行一個交易，
/// 所以同一個提案同時採用兩次時只有一次成功。寫入不發布變更集（提案不是郵件資料），改以事件通知介面。
/// </para>
/// <para>日誌只記錄識別碼、種類、用戶端與數量，不記錄主旨、位址、內文與模型的說明。</para>
/// </remarks>
public sealed partial class AiProposalStore : IAiProposalSink, IAiProposalStore
{
    /// <summary>已決定的提案保留的天數；寫入新的提案時清理。</summary>
    public const int RetentionDays = 7;

    /// <summary>已決定的提案最多保留的筆數。</summary>
    public const int RetentionCount = 500;

    /// <summary>
    /// 同時待確認的提案上限。外部代理不斷提出提案時，超過上限的提案被拒絕（工具回報錯誤），
    /// 避免清單與資料庫被灌滿；使用者處理或提案過期之後即可再提出。
    /// </summary>
    public const int MaxOpen = 1000;

    /// <summary>工作階段識別與來源名稱的保存上限（字元）。</summary>
    public const int MaxOriginLength = 200;

    /// <summary>模型說明的保存上限（字元）。</summary>
    public const int MaxExplanationLength = 2000;

    private const string ProposalColumns =
        """
        id AS Id, client AS Client, session_id AS SessionId, origin_name AS OriginName, kind AS Kind, account_id AS Account,
        parameters AS Parameters, explanation AS Explanation, status AS Status, created_at AS CreatedAt, decided_at AS DecidedAt,
        result AS Result, failure AS Failure
        """;

    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly TimeProvider _time;
    private readonly ILogger<AiProposalStore> _logger;

    /// <param name="reader">郵件資料庫的讀取。</param>
    /// <param name="writer">郵件資料庫的寫入者。</param>
    /// <param name="time">建立與決定的時間、過期與保留期限的基準。</param>
    /// <param name="logger">日誌。</param>
    public AiProposalStore(IStorageReader reader, IStorageWriter writer, TimeProvider time, ILogger<AiProposalStore> logger)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _reader = reader;
        _writer = writer;
        _time = time;
        _logger = logger;
    }

    /// <inheritdoc/>
    public event EventHandler<AiProposalSubmittedEventArgs>? Submitted;

    /// <inheritdoc/>
    public event EventHandler<AiProposalsChangedEventArgs>? Changed;

    /// <summary>
    /// 記錄一個待確認的提案（不執行任何動作）。整理類的討論串必須都存在而且屬於同一個帳號；草稿的帳號與回覆的郵件必須存在。
    /// 同時保存每個討論串當時的寄件者、主旨與時間供顯示。來源的識別與名稱、模型的說明超過上限時截斷。
    /// </summary>
    /// <exception cref="ArgumentException">
    /// 作用對象已不存在、整理類的討論串不屬於同一個帳號（呼叫端檢查之後才被改變時會發生），或待確認的提案已達上限。
    /// </exception>
    public async ValueTask<AiProposalId> SubmitAsync(AiProposalRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        DateTimeOffset now = _time.GetUtcNow();
        string parameters = AiProposalJson.Write(request.Parameters);
        AiProposal proposal = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.Maintenance,
            transaction => Insert(transaction, request, parameters, now),
            cancellationToken).ConfigureAwait(false);
        ProposalRecorded(_logger, proposal.Id.Value, request.Kind, request.Origin.Client, proposal.Threads.Count);
        Submitted?.Invoke(this, new AiProposalSubmittedEventArgs(proposal));
        Changed?.Invoke(this, new AiProposalsChangedEventArgs([proposal.Id]));
        return proposal.Id;
    }

    /// <inheritdoc/>
    /// <remarks>處理中的提案對外仍是待確認（還沒有結果）。</remarks>
    public async ValueTask<AiProposalStatus?> GetStatusAsync(AiProposalId id, AiProposalOrigin origin, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(origin);
        AiProposal? proposal = await GetAsync(id, cancellationToken).ConfigureAwait(false);
        return proposal is not null && proposal.Origin.Client == origin.Client && proposal.Origin.SessionId == Truncate(origin.SessionId, MaxOriginLength)
            ? proposal.Status
            : null;
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<AiProposal>> ListOpenAsync(CancellationToken cancellationToken)
    {
        long cutoff = Cutoff();
        return _reader.ReadAsync(
            (connection, transaction) => Read(
                connection,
                transaction,
                "WHERE (status = 'pending' AND created_at > @cutoff) OR status = 'applying' ORDER BY created_at, id",
                new { cutoff }),
            cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<AiProposal>> ListRecentAsync(int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        return _reader.ReadAsync(
            (connection, transaction) => Read(
                connection,
                transaction,
                "WHERE status NOT IN ('pending', 'applying') ORDER BY decided_at DESC, id DESC LIMIT @limit",
                new { limit }),
            cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<AiProposal?> GetAsync(AiProposalId id, CancellationToken cancellationToken) =>
        await _reader.ReadAsync((connection, transaction) => ReadOne(connection, transaction, id.Value), cancellationToken).ConfigureAwait(false);

    /// <inheritdoc/>
    /// <exception cref="ArgumentException">
    /// <paramref name="parameters"/> 的型別與種類不符，或改變了不能改變的部分（草稿的帳號、回覆的郵件）。
    /// </exception>
    public async Task<AiProposal?> BeginApplyAsync(AiProposalId id, AiProposalParameters parameters, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        DateTimeOffset now = _time.GetUtcNow();
        (AiProposal? claimed, bool expired) = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.Maintenance,
            transaction =>
            {
                SqliteConnection connection = transaction.Connection;
                if (ReadOne(connection, transaction.Transaction, id.Value) is not { IsOpen: true } current)
                {
                    return ((AiProposal?)null, false);
                }

                if (current.CreatedAt <= now - AiProposalRules.Lifetime)
                {
                    connection.Execute(
                        "UPDATE ai_proposal SET status = 'expired', decided_at = @now WHERE id = @id AND status = 'pending'",
                        new { id = id.Value, now = now.ToUnixTimeMilliseconds() },
                        transaction.Transaction);
                    return (null, true);
                }

                CheckReplacement(current, parameters);
                int updated = connection.Execute(
                    "UPDATE ai_proposal SET status = 'applying', decided_at = @now, parameters = @parameters WHERE id = @id AND status = 'pending'",
                    new { id = id.Value, now = now.ToUnixTimeMilliseconds(), parameters = AiProposalJson.Write(parameters) },
                    transaction.Transaction);
                return updated == 1
                    ? (ReadOne(connection, transaction.Transaction, id.Value), false)
                    : (null, false);
            },
            cancellationToken).ConfigureAwait(false);
        if (claimed is not null || expired)
        {
            StatusChanged(_logger, id.Value, claimed is not null ? "applying" : "expired");
            Changed?.Invoke(this, new AiProposalsChangedEventArgs([id]));
        }

        return claimed;
    }

    /// <inheritdoc/>
    public Task<bool> CompleteAsync(AiProposalId id, AiProposalResult result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);
        return UpdateAsync(
            id,
            "accepted",
            "UPDATE ai_proposal SET status = 'accepted', result = @result WHERE id = @id AND status = 'applying'",
            new { id = id.Value, result = AiProposalJson.WriteResult(result) },
            cancellationToken);
    }

    /// <inheritdoc/>
    public Task<bool> FailAsync(AiProposalId id, AiProposalFailure failure, CancellationToken cancellationToken) =>
        UpdateAsync(
            id,
            "failed",
            "UPDATE ai_proposal SET status = 'failed', failure = @failure WHERE id = @id AND status = 'applying'",
            new { id = id.Value, failure = FailureName(failure) },
            cancellationToken);

    /// <inheritdoc/>
    /// <remarks>建立已超過期限、還沒有被標為過期的提案不能拒絕，這時改為已過期並傳回 <see langword="false"/>。</remarks>
    public async Task<bool> RejectAsync(AiProposalId id, CancellationToken cancellationToken)
    {
        DateTimeOffset now = _time.GetUtcNow();
        (int rejected, int expired) = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.Maintenance,
            transaction =>
            {
                var arguments = new { id = id.Value, now = now.ToUnixTimeMilliseconds(), cutoff = Cutoff(now) };
                int expired = transaction.Connection.Execute(
                    "UPDATE ai_proposal SET status = 'expired', decided_at = @now WHERE id = @id AND status = 'pending' AND created_at <= @cutoff",
                    arguments,
                    transaction.Transaction);
                int rejected = transaction.Connection.Execute(
                    "UPDATE ai_proposal SET status = 'rejected', decided_at = @now WHERE id = @id AND status = 'pending'",
                    arguments,
                    transaction.Transaction);
                return (rejected, expired);
            },
            cancellationToken).ConfigureAwait(false);
        if (rejected + expired > 0)
        {
            StatusChanged(_logger, id.Value, rejected > 0 ? "rejected" : "expired");
            Changed?.Invoke(this, new AiProposalsChangedEventArgs([id]));
        }

        return rejected > 0;
    }

    /// <inheritdoc/>
    public async Task<int> ExpireAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = _time.GetUtcNow();
        List<long> expired = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.Maintenance,
            transaction => ExpireDue(transaction, now),
            cancellationToken).ConfigureAwait(false);
        return Announce(expired);
    }

    /// <inheritdoc/>
    public async Task<int> RecoverAfterRestartAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = _time.GetUtcNow();
        List<long> changed = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.Maintenance,
            transaction =>
            {
                var arguments = new { now = now.ToUnixTimeMilliseconds() };
                List<long> ids =
                [
                    .. transaction.Connection.Query<long>(
                        "UPDATE ai_proposal SET status = 'expired', decided_at = @now WHERE status = 'pending' AND client = 'assistant' RETURNING id",
                        arguments,
                        transaction.Transaction),
                    .. transaction.Connection.Query<long>(
                        "UPDATE ai_proposal SET status = 'failed', failure = 'interrupted' WHERE status = 'applying' RETURNING id",
                        arguments,
                        transaction.Transaction),
                    .. ExpireDue(transaction, now),
                ];
                return ids;
            },
            cancellationToken).ConfigureAwait(false);
        return Announce(changed);
    }

    /// <inheritdoc/>
    public async Task<ThreadId?> FindThreadOfMessageAsync(MessageId message, CancellationToken cancellationToken)
    {
        long? thread = await _reader.ReadAsync(
            (connection, transaction) => connection.ExecuteScalar<long?>("SELECT thread_id FROM message WHERE id = @id", new { id = message.Value }, transaction),
            cancellationToken).ConfigureAwait(false);
        return thread is { } value ? new ThreadId(value) : null;
    }

    private static AiProposal Insert(IWriteTransaction transaction, AiProposalRequest request, string parameters, DateTimeOffset now)
    {
        SqliteConnection connection = transaction.Connection;
        SqliteTransaction sql = transaction.Transaction;
        long open = connection.ExecuteScalar<long>("SELECT count(*) FROM ai_proposal WHERE status IN ('pending', 'applying')", transaction: sql);
        if (open >= MaxOpen)
        {
            throw new ArgumentException("Too many proposals are waiting for the user.", nameof(request));
        }

        (AccountId account, List<SnapshotRow> threads) = Targets(connection, sql, request);
        long created = now.ToUnixTimeMilliseconds();
        long id = connection.ExecuteScalar<long>(
            """
            INSERT INTO ai_proposal (client, session_id, origin_name, kind, account_id, parameters, explanation, status, created_at)
            VALUES (@client, @session, @name, @kind, @account, @parameters, @explanation, 'pending', @created)
            RETURNING id
            """,
            new
            {
                client = ClientName(request.Origin.Client),
                session = Truncate(request.Origin.SessionId, MaxOriginLength),
                name = Truncate(request.Origin.DisplayName, MaxOriginLength),
                kind = KindName(request.Kind),
                account = account.Value,
                parameters,
                explanation = request.Explanation is { } text ? Truncate(text, MaxExplanationLength) : null,
                created,
            },
            sql);
        for (int ordinal = 0; ordinal < threads.Count; ordinal++)
        {
            SnapshotRow row = threads[ordinal];
            connection.Execute(
                "INSERT INTO ai_proposal_thread (proposal_id, ordinal, thread_id, sender, subject, last_at) VALUES (@id, @ordinal, @thread, @sender, @subject, @last)",
                new { id, ordinal, thread = row.Thread, sender = AiProposalJson.FirstSender(row.Senders), subject = row.Subject, last = row.LastAt },
                sql);
        }

        Clean(connection, sql, now);
        return ReadOne(connection, sql, id) ?? throw new InvalidOperationException("The proposal just written cannot be read.");
    }

    /// <summary>作用的帳號與要保存快照的討論串；作用對象不成立時擲出例外，整個提案不記錄。</summary>
    private static (AccountId Account, List<SnapshotRow> Threads) Targets(SqliteConnection connection, SqliteTransaction transaction, AiProposalRequest request)
    {
        switch (request.Parameters)
        {
            case DraftParameters draft:
                if (connection.ExecuteScalar<long?>("SELECT id FROM account WHERE id = @id", new { id = draft.Account.Value }, transaction) is null)
                {
                    throw new ArgumentException("The draft's account does not exist.", nameof(request));
                }

                return (draft.Account, []);

            case ReplyDraftParameters reply:
                ReplySourceRow source = connection.QuerySingleOrDefault<ReplySourceRow>(
                    "SELECT account_id AS Account, thread_id AS Thread, subject AS Subject, addresses AS Senders, received_at AS LastAt FROM message WHERE id = @id",
                    new { id = reply.Message.Value },
                    transaction)
                    ?? throw new ArgumentException("The message to reply to does not exist.", nameof(request));
                return (new AccountId(source.Account), [new SnapshotRow(source.Thread, source.Subject, source.Senders, source.LastAt)]);

            default:
                List<long> ids = [.. request.Threads.Select(thread => thread.Value).Distinct()];
                Dictionary<long, ThreadRow> rows = connection.Query<ThreadRow>(
                    """
                    SELECT t.id AS Id, t.account_id AS Account, t.subject AS Subject, t.senders AS Senders,
                           (SELECT max(m.received_at) FROM message m WHERE m.thread_id = t.id) AS LastAt
                    FROM thread t
                    WHERE t.id IN @ids
                    """,
                    new { ids },
                    transaction).ToDictionary(row => row.Id);
                List<long> accounts = [.. rows.Values.Select(row => row.Account).Distinct()];
                if (rows.Count != ids.Count || accounts.Count != 1)
                {
                    throw new ArgumentException("An organizing proposal acts on existing threads of exactly one account.", nameof(request));
                }

                return (new AccountId(accounts[0]), [.. ids.Select(id => new SnapshotRow(id, rows[id].Subject, rows[id].Senders, rows[id].LastAt))]);
        }
    }

    /// <summary>採用時的參數只能改變可以修改的部分：草稿的帳號與回覆的郵件不能改變。</summary>
    private static void CheckReplacement(AiProposal current, AiProposalParameters parameters)
    {
        if (!AiProposalRules.Fits(current.Kind, parameters))
        {
            throw new ArgumentException($"Parameters of type {parameters.GetType().Name} do not fit {current.Kind}.", nameof(parameters));
        }

        bool keepsTarget = (current.Parameters, parameters) switch
        {
            (DraftParameters before, DraftParameters after) => before.Account == after.Account,
            (ReplyDraftParameters before, ReplyDraftParameters after) => before.Message == after.Message,
            _ => true,
        };
        if (!keepsTarget)
        {
            throw new ArgumentException("The account of a draft and the message of a reply cannot change.", nameof(parameters));
        }
    }

    private static List<long> ExpireDue(IWriteTransaction transaction, DateTimeOffset now) =>
    [
        .. transaction.Connection.Query<long>(
            "UPDATE ai_proposal SET status = 'expired', decided_at = @now WHERE status = 'pending' AND created_at <= @cutoff RETURNING id",
            new { now = now.ToUnixTimeMilliseconds(), cutoff = Cutoff(now) },
            transaction.Transaction),
    ];

    /// <summary>清理超過保留期限或超過保留筆數的已決定提案（快照隨之刪除）。</summary>
    private static void Clean(SqliteConnection connection, SqliteTransaction transaction, DateTimeOffset now)
    {
        connection.Execute(
            "DELETE FROM ai_proposal WHERE status NOT IN ('pending', 'applying') AND decided_at < @cutoff",
            new { cutoff = now.AddDays(-RetentionDays).ToUnixTimeMilliseconds() },
            transaction);
        connection.Execute(
            """
            DELETE FROM ai_proposal
            WHERE status NOT IN ('pending', 'applying')
              AND id NOT IN (SELECT id FROM ai_proposal WHERE status NOT IN ('pending', 'applying') ORDER BY decided_at DESC, id DESC LIMIT @keep)
            """,
            new { keep = RetentionCount },
            transaction);
    }

    private static AiProposal? ReadOne(SqliteConnection connection, SqliteTransaction transaction, long id) =>
        Read(connection, transaction, "WHERE id = @id", new { id }) is [var proposal] ? proposal : null;

    private static IReadOnlyList<AiProposal> Read(SqliteConnection connection, SqliteTransaction transaction, string filter, object arguments)
    {
        List<ProposalRow> rows = [.. connection.Query<ProposalRow>($"SELECT {ProposalColumns} FROM ai_proposal {filter}", arguments, transaction)];
        if (rows.Count == 0)
        {
            return [];
        }

        ILookup<long, AiProposalThread> threads = connection.Query<SnapshotQueryRow>(
            """
            SELECT proposal_id AS Proposal, thread_id AS Thread, sender AS Sender, subject AS Subject, last_at AS LastAt
            FROM ai_proposal_thread
            WHERE proposal_id IN @ids
            ORDER BY proposal_id, ordinal
            """,
            new { ids = rows.Select(row => row.Id).ToList() },
            transaction).ToLookup(
                row => row.Proposal,
                row => new AiProposalThread(new ThreadId(row.Thread), row.Sender, row.Subject, row.LastAt is { } at ? DateTimeOffset.FromUnixTimeMilliseconds(at) : null));
        return [.. rows.Select(row => ToProposal(row, [.. threads[row.Id]]))];
    }

    private static AiProposal ToProposal(ProposalRow row, IReadOnlyList<AiProposalThread> threads)
    {
        AiProposalKind kind = KindOf(row.Kind);
        AiProposalStatus status = row.Status switch
        {
            "accepted" => AiProposalStatus.Accepted,
            "rejected" => AiProposalStatus.Rejected,
            "expired" => AiProposalStatus.Expired,
            "failed" => AiProposalStatus.Failed,
            _ => AiProposalStatus.Pending,
        };
        return new AiProposal(
            new AiProposalId(row.Id),
            new AiProposalOrigin(row.Client == "mcp" ? AiClientKind.Mcp : AiClientKind.Assistant, row.SessionId, row.OriginName),
            kind,
            new AccountId(row.Account),
            threads,
            AiProposalJson.Read(kind, row.Parameters),
            row.Explanation,
            status,
            DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedAt))
        {
            IsApplying = row.Status == "applying",
            DecidedAt = row.DecidedAt is { } decided ? DateTimeOffset.FromUnixTimeMilliseconds(decided) : null,
            Result = row.Result is { } result ? AiProposalJson.ReadResult(result) : null,
            Failure = row.Failure is { } failure ? FailureOf(failure) : null,
        };
    }

    private async Task<bool> UpdateAsync(AiProposalId id, string status, string sql, object arguments, CancellationToken cancellationToken)
    {
        int updated = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.Maintenance,
            transaction => transaction.Connection.Execute(sql, arguments, transaction.Transaction),
            cancellationToken).ConfigureAwait(false);
        if (updated == 0)
        {
            return false;
        }

        StatusChanged(_logger, id.Value, status);
        Changed?.Invoke(this, new AiProposalsChangedEventArgs([id]));
        return true;
    }

    private int Announce(List<long> changed)
    {
        if (changed.Count > 0)
        {
            ProposalsExpired(_logger, changed.Count);
            Changed?.Invoke(this, new AiProposalsChangedEventArgs([.. changed.Distinct().Select(id => new AiProposalId(id))]));
        }

        return changed.Count;
    }

    private long Cutoff() => Cutoff(_time.GetUtcNow());

    private static long Cutoff(DateTimeOffset now) => (now - AiProposalRules.Lifetime).ToUnixTimeMilliseconds();

    private static string Truncate(string text, int limit) => text.Length <= limit ? text : text[..limit];

    private static string ClientName(AiClientKind client) => client switch
    {
        AiClientKind.Assistant => "assistant",
        AiClientKind.Mcp => "mcp",
        _ => throw new ArgumentOutOfRangeException(nameof(client), client, null),
    };

    private static string KindName(AiProposalKind kind) => kind switch
    {
        AiProposalKind.Archive => "archive",
        AiProposalKind.MarkRead => "mark_read",
        AiProposalKind.MarkUnread => "mark_unread",
        AiProposalKind.Star => "star",
        AiProposalKind.Unstar => "unstar",
        AiProposalKind.Move => "move",
        AiProposalKind.Label => "label",
        AiProposalKind.Snooze => "snooze",
        AiProposalKind.CreateDraft => "create_draft",
        AiProposalKind.CreateReplyDraft => "create_reply_draft",
        AiProposalKind.RequestSend => "request_send",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private static AiProposalKind KindOf(string name) => name switch
    {
        "archive" => AiProposalKind.Archive,
        "mark_read" => AiProposalKind.MarkRead,
        "mark_unread" => AiProposalKind.MarkUnread,
        "star" => AiProposalKind.Star,
        "unstar" => AiProposalKind.Unstar,
        "move" => AiProposalKind.Move,
        "label" => AiProposalKind.Label,
        "snooze" => AiProposalKind.Snooze,
        "create_draft" => AiProposalKind.CreateDraft,
        "create_reply_draft" => AiProposalKind.CreateReplyDraft,
        "request_send" => AiProposalKind.RequestSend,
        _ => throw new InvalidOperationException("Unknown proposal kind in the database."),
    };

    private static string FailureName(AiProposalFailure failure) => failure switch
    {
        AiProposalFailure.NotAllowed => "not_allowed",
        AiProposalFailure.InvalidParameters => "invalid",
        AiProposalFailure.ReplyDraftExists => "reply_draft_exists",
        AiProposalFailure.Error => "error",
        AiProposalFailure.Interrupted => "interrupted",
        _ => throw new ArgumentOutOfRangeException(nameof(failure), failure, null),
    };

    private static AiProposalFailure FailureOf(string name) => name switch
    {
        "not_allowed" => AiProposalFailure.NotAllowed,
        "invalid" => AiProposalFailure.InvalidParameters,
        "reply_draft_exists" => AiProposalFailure.ReplyDraftExists,
        "interrupted" => AiProposalFailure.Interrupted,
        _ => AiProposalFailure.Error,
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "Recorded AI proposal {Proposal} of kind {Kind} from {Client} with {Threads} threads")]
    private static partial void ProposalRecorded(ILogger logger, long proposal, AiProposalKind kind, AiClientKind client, int threads);

    [LoggerMessage(Level = LogLevel.Information, Message = "AI proposal {Proposal} is now {Status}")]
    private static partial void StatusChanged(ILogger logger, long proposal, string status);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Count} AI proposals expired or were interrupted")]
    private static partial void ProposalsExpired(ILogger logger, int count);

    private sealed record SnapshotRow(long Thread, string Subject, string Senders, long? LastAt);

#pragma warning disable CA1812 // 由 Dapper 以反射建立
    private sealed class ProposalRow
    {
        public long Id { get; init; }

        public string Client { get; init; } = string.Empty;

        public string SessionId { get; init; } = string.Empty;

        public string OriginName { get; init; } = string.Empty;

        public string Kind { get; init; } = string.Empty;

        public long Account { get; init; }

        public string Parameters { get; init; } = "{}";

        public string? Explanation { get; init; }

        public string Status { get; init; } = string.Empty;

        public long CreatedAt { get; init; }

        public long? DecidedAt { get; init; }

        public string? Result { get; init; }

        public string? Failure { get; init; }
    }

    private sealed class ThreadRow
    {
        public long Id { get; init; }

        public long Account { get; init; }

        public string Subject { get; init; } = string.Empty;

        public string Senders { get; init; } = "[]";

        public long? LastAt { get; init; }
    }

    private sealed class ReplySourceRow
    {
        public long Account { get; init; }

        public long Thread { get; init; }

        public string Subject { get; init; } = string.Empty;

        public string Senders { get; init; } = "{}";

        public long? LastAt { get; init; }
    }

    private sealed class SnapshotQueryRow
    {
        public long Proposal { get; init; }

        public long Thread { get; init; }

        public string Sender { get; init; } = string.Empty;

        public string Subject { get; init; } = string.Empty;

        public long? LastAt { get; init; }
    }
#pragma warning restore CA1812
}
