using Dapper;
using MailDesk.Core.Ai.Access;
using MailDesk.Infrastructure.Storage;

namespace MailDesk.Infrastructure.Ai.Access;

/// <summary>
/// 工具呼叫的稽核，保存在郵件資料庫的 <c>ai_access_audit</c>。每次寫入在同一個交易中清理超過保留期限或超過保留筆數的紀錄，
/// 所以資料表不會無限成長，也不需要另外的排程。
/// </summary>
/// <remarks>
/// 寫入不發布變更集（稽核不是郵件資料），改以 <see cref="Changed"/> 通知設定中的檢視。紀錄只有識別碼、數量與查詢文字的前段，
/// 由呼叫端（信箱工具）在寫入前整理；這裡另外截斷每個文字欄位，確保不超過資料表的上限。
/// </remarks>
public sealed class AiAccessAuditStore : IAiAccessAudit
{
    /// <summary>工作階段識別的保存上限（字元）。</summary>
    public const int MaxSessionLength = 200;

    /// <summary>工具名稱的保存上限（字元）。</summary>
    public const int MaxToolLength = 64;

    /// <summary>參數摘要的保存上限（字元）。</summary>
    public const int MaxArgumentsLength = 2000;

    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly TimeProvider _time;

    /// <param name="reader">郵件資料庫的讀取。</param>
    /// <param name="writer">郵件資料庫的寫入者。</param>
    /// <param name="time">紀錄的時間與保留期限的基準。</param>
    public AiAccessAuditStore(IStorageReader reader, IStorageWriter writer, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(time);
        _reader = reader;
        _writer = writer;
        _time = time;
    }

    /// <inheritdoc/>
    public event EventHandler? Changed;

    /// <summary>
    /// 寫入一筆紀錄並清理過期與超量的紀錄；時間是現在。文字欄位超過上限時截斷。
    /// </summary>
    /// <returns>寫入的紀錄。</returns>
    public async Task<AiAccessAuditEntry> RecordAsync(
        AiClientKind client,
        string sessionId,
        string tool,
        MailboxAccessLevel level,
        MailboxToolOutcome outcome,
        int itemCount,
        string arguments,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(arguments);
        DateTimeOffset now = _time.GetUtcNow();
        long cutoff = now.AddDays(-IAiAccessAudit.RetentionDays).ToUnixTimeMilliseconds();
        string session = Truncate(sessionId, MaxSessionLength);
        string name = Truncate(tool, MaxToolLength);
        string summary = Truncate(arguments, MaxArgumentsLength);
        int count = Math.Max(0, itemCount);
        long id = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.Maintenance,
            transaction =>
            {
                long inserted = transaction.Connection.ExecuteScalar<long>(
                    """
                    INSERT INTO ai_access_audit (at, client, session_id, tool, level, outcome, item_count, arguments)
                    VALUES (@at, @client, @session, @tool, @level, @outcome, @count, @arguments)
                    RETURNING id
                    """,
                    new
                    {
                        at = now.ToUnixTimeMilliseconds(),
                        client = ClientName(client),
                        session,
                        tool = name,
                        level = LevelName(level),
                        outcome = OutcomeName(outcome),
                        count,
                        arguments = summary,
                    },
                    transaction.Transaction);
                transaction.Connection.Execute("DELETE FROM ai_access_audit WHERE at < @cutoff", new { cutoff }, transaction.Transaction);
                transaction.Connection.Execute(
                    "DELETE FROM ai_access_audit WHERE id <= (SELECT id FROM ai_access_audit ORDER BY id DESC LIMIT 1 OFFSET @keep)",
                    new { keep = IAiAccessAudit.RetentionCount },
                    transaction.Transaction);
                return inserted;
            },
            cancellationToken).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
        return new AiAccessAuditEntry(id, DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds()), client, session, name, level, outcome, count, summary);
    }

    /// <inheritdoc/>
    /// <remarks>超過保留期限、還沒有被下一次寫入清理的紀錄不會讀出。</remarks>
    public Task<AiAccessAuditPage> ReadAsync(AiAccessAuditQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Limit, 1, nameof(query));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.Limit, AiAccessAuditQuery.MaxLimit, nameof(query));
        return _reader.ReadAsync(
            (connection, transaction) =>
            {
                List<AiAccessAuditEntry> rows =
                [
                    .. connection.Query<AuditRow>(
                        """
                        SELECT id AS Id, at AS At, client AS Client, session_id AS SessionId, tool AS Tool, level AS Level,
                               outcome AS Outcome, item_count AS ItemCount, arguments AS Arguments
                        FROM ai_access_audit
                        WHERE at >= @cutoff
                          AND (@client IS NULL OR client = @client)
                          AND (@from IS NULL OR at >= @from)
                          AND (@to IS NULL OR at < @to)
                          AND (@before IS NULL OR id < @before)
                        ORDER BY id DESC
                        LIMIT @take
                        """,
                        new
                        {
                            client = query.Client is { } c ? ClientName(c) : null,
                            from = query.From?.ToUnixTimeMilliseconds(),
                            to = query.To?.ToUnixTimeMilliseconds(),
                            before = query.Before,
                            cutoff = _time.GetUtcNow().AddDays(-IAiAccessAudit.RetentionDays).ToUnixTimeMilliseconds(),
                            take = query.Limit + 1,
                        },
                        transaction).Select(ToEntry),
                ];
                bool more = rows.Count > query.Limit;
                if (more)
                {
                    rows.RemoveAt(rows.Count - 1);
                }

                return new AiAccessAuditPage(rows, more ? rows[^1].Id : null);
            },
            cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<int> ClearAsync(AiClientKind? client, CancellationToken cancellationToken)
    {
        int deleted = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.Maintenance,
            transaction => transaction.Connection.Execute(
                "DELETE FROM ai_access_audit WHERE @client IS NULL OR client = @client",
                new { client = client is { } c ? ClientName(c) : null },
                transaction.Transaction),
            cancellationToken).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
        return deleted;
    }

    private static string Truncate(string text, int limit) => text.Length <= limit ? text : text[..limit];

    private static string ClientName(AiClientKind client) => client switch
    {
        AiClientKind.Assistant => "assistant",
        AiClientKind.Mcp => "mcp",
        _ => throw new ArgumentOutOfRangeException(nameof(client), client, null),
    };

    private static string LevelName(MailboxAccessLevel level) => level switch
    {
        MailboxAccessLevel.ReadOnly => "read_only",
        MailboxAccessLevel.Organize => "organize",
        MailboxAccessLevel.Draft => "draft",
        MailboxAccessLevel.Send => "send",
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, null),
    };

    private static string OutcomeName(MailboxToolOutcome outcome) => outcome switch
    {
        MailboxToolOutcome.Allowed => "allowed",
        MailboxToolOutcome.Denied => "denied",
        MailboxToolOutcome.InvalidArguments => "invalid_arguments",
        MailboxToolOutcome.Error => "error",
        MailboxToolOutcome.ProposalCreated => "proposal_created",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
    };

    private static AiAccessAuditEntry ToEntry(AuditRow row) => new(
        row.Id,
        DateTimeOffset.FromUnixTimeMilliseconds(row.At),
        row.Client == "mcp" ? AiClientKind.Mcp : AiClientKind.Assistant,
        row.SessionId,
        row.Tool,
        row.Level switch
        {
            "organize" => MailboxAccessLevel.Organize,
            "draft" => MailboxAccessLevel.Draft,
            "send" => MailboxAccessLevel.Send,
            _ => MailboxAccessLevel.ReadOnly,
        },
        row.Outcome switch
        {
            "allowed" => MailboxToolOutcome.Allowed,
            "denied" => MailboxToolOutcome.Denied,
            "invalid_arguments" => MailboxToolOutcome.InvalidArguments,
            "proposal_created" => MailboxToolOutcome.ProposalCreated,
            _ => MailboxToolOutcome.Error,
        },
        (int)row.ItemCount,
        row.Arguments);

#pragma warning disable CA1812 // 由 Dapper 以反射建立
    private sealed class AuditRow
    {
        public long Id { get; init; }

        public long At { get; init; }

        public string Client { get; init; } = string.Empty;

        public string SessionId { get; init; } = string.Empty;

        public string Tool { get; init; } = string.Empty;

        public string Level { get; init; } = string.Empty;

        public string Outcome { get; init; } = string.Empty;

        public long ItemCount { get; init; }

        public string Arguments { get; init; } = string.Empty;
    }
#pragma warning restore CA1812
}
