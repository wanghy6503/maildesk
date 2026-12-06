using Dapper;
using MailDesk.Core.Ai;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Ai.Gateway;

/// <summary>新任務的一列。</summary>
internal sealed record AiTaskInsert(AiAction Action, AiPriority Priority, AccountId? Account, string FrozenJson, DateTimeOffset CreatedAt);

/// <summary>一次模型呼叫的用量紀錄。</summary>
internal sealed record AiUsageRow(
    DateTimeOffset OccurredAt,
    AiProviderId Provider,
    AiModelProfileId Profile,
    int ProfileVersion,
    string Action,
    AiTaskId? Task,
    AiCallCharge Charge,
    AiFinishReason? Finish);

/// <summary>寫入快取的完成結果。</summary>
internal sealed record AiResultWrite(
    string CacheKey,
    AiAction Action,
    AccountId? Account,
    string Text,
    AiProviderId Provider,
    AiModelProfileId Profile,
    int ProfileVersion,
    string ModelDisplayName,
    string? ResponseModel,
    AiUsageTotals Usage,
    DateTimeOffset CreatedAt,
    IReadOnlyList<MessageId> Sources);

/// <summary>快取中的一列。</summary>
internal sealed record AiResultRow(long Id, AiCachedResult Result);

/// <summary>一段期間計入預算的合計。</summary>
internal sealed record AiChargedTotals(int Calls, long Tokens, decimal Cost, int CallsWithUnknownCost);

/// <summary>
/// 任務、用量與結果快取的資料表。所有寫入經由郵件資料庫的單一寫入者，各在一個交易中；
/// 寫入不改變郵件，所以不發布變更集。
/// </summary>
internal sealed class AiTaskStore
{
    private readonly IStorageWriter _writer;
    private readonly IStorageReader _reader;

    public AiTaskStore(IStorageWriter writer, IStorageReader reader)
    {
        _writer = writer;
        _reader = reader;
    }

    public Task<AiTaskId> InsertTaskAsync(AiTaskInsert task, CancellationToken cancellationToken) =>
        _writer.ExecuteAsync(
            Priority(task.Priority),
            ChangeOrigin.LocalAction,
            t => new AiTaskId(t.Connection.ExecuteScalar<long>(
                """
                INSERT INTO ai_task (action, priority, state, frozen, account_id, created_at)
                VALUES (@action, @priority, 'queued', @frozen, (SELECT id FROM account WHERE id = @account), @created)
                RETURNING id
                """,
                new
                {
                    action = AiCodes.Action(task.Action),
                    priority = AiCodes.Priority(task.Priority),
                    frozen = task.FrozenJson,
                    account = task.Account?.Value,
                    created = task.CreatedAt.ToUnixTimeMilliseconds(),
                },
                t.Transaction)),
            cancellationToken);

    /// <summary>命中快取的任務：建立時就是完成，指向命中的結果。</summary>
    public Task<AiTaskId> InsertCachedTaskAsync(AiTaskInsert task, long resultId, CancellationToken cancellationToken) =>
        _writer.ExecuteAsync(
            Priority(task.Priority),
            ChangeOrigin.LocalAction,
            t => new AiTaskId(t.Connection.ExecuteScalar<long>(
                """
                INSERT INTO ai_task (action, priority, state, frozen, account_id, result_id, from_cache, created_at, finished_at)
                VALUES (@action, @priority, 'completed', @frozen, (SELECT id FROM account WHERE id = @account),
                    (SELECT id FROM ai_result WHERE id = @result), 1, @created, @created)
                RETURNING id
                """,
                new
                {
                    action = AiCodes.Action(task.Action),
                    priority = AiCodes.Priority(task.Priority),
                    frozen = task.FrozenJson,
                    account = task.Account?.Value,
                    result = resultId,
                    created = task.CreatedAt.ToUnixTimeMilliseconds(),
                },
                t.Transaction)),
            cancellationToken);

    public Task MarkRunningAsync(AiTaskId task, AiPriority priority, DateTimeOffset startedAt) =>
        _writer.ExecuteAsync(
            Priority(priority),
            ChangeOrigin.LocalAction,
            t => t.Connection.Execute(
                "UPDATE ai_task SET state = 'running', started_at = @started WHERE id = @id AND state = 'queued'",
                new { id = task.Value, started = startedAt.ToUnixTimeMilliseconds() },
                t.Transaction),
            CancellationToken.None);

    /// <summary>
    /// 結束任務；有完成的結果時在同一個交易中寫入快取。任何一封來源郵件已經不存在時不寫入快取（結果包含已刪除郵件的內容）。
    /// 同一個鍵已有結果時以新的取代。傳回寫入的結果的識別碼。
    /// </summary>
    public Task<long?> FinishTaskAsync(AiTaskId task, AiPriority priority, AiTaskState state, string reasonsJson, DateTimeOffset finishedAt, AiResultWrite? result) =>
        _writer.ExecuteAsync(
            Priority(priority),
            ChangeOrigin.LocalAction,
            t =>
            {
                long? resultId = result is null ? null : WriteResult(t.Connection, t.Transaction, result);
                t.Connection.Execute(
                    "UPDATE ai_task SET state = @state, reasons = @reasons, finished_at = @finished, result_id = @result WHERE id = @id",
                    new { id = task.Value, state = AiCodes.State(state), reasons = reasonsJson, finished = finishedAt.ToUnixTimeMilliseconds(), result = resultId },
                    t.Transaction);
                return resultId;
            },
            CancellationToken.None);

    public Task RecordUsageAsync(AiUsageRow row, AiPriority priority) =>
        _writer.ExecuteAsync(
            Priority(priority),
            ChangeOrigin.LocalAction,
            t => t.Connection.Execute(
                """
                INSERT INTO ai_usage (occurred_at, provider_id, model_profile_id, model_profile_version, action, task_id,
                    input_tokens, output_tokens, cache_read_input_tokens, cache_write_input_tokens,
                    cost_nanousd, charged_tokens, charged_cost_nanousd, finish_reason)
                VALUES (@occurred, @provider, @profile, @version, @action, @task,
                    @input, @output, @cacheRead, @cacheWrite, @cost, @chargedTokens, @chargedCost, @finish)
                """,
                new
                {
                    occurred = row.OccurredAt.ToUnixTimeMilliseconds(),
                    provider = row.Provider.Value,
                    profile = row.Profile.Value,
                    version = row.ProfileVersion,
                    action = row.Action,
                    task = row.Task?.Value,
                    input = row.Charge.Usage?.InputTokens,
                    output = row.Charge.Usage?.OutputTokens,
                    cacheRead = row.Charge.Usage?.CacheReadInputTokens,
                    cacheWrite = row.Charge.Usage?.CacheWriteInputTokens,
                    cost = AiCost.ToNano(row.Charge.Cost),
                    chargedTokens = row.Charge.ChargedTokens,
                    chargedCost = AiCost.ToNano(row.Charge.ChargedCost),
                    finish = AiCodes.Finish(row.Finish),
                },
                t.Transaction),
            CancellationToken.None);

    /// <summary>從 <paramref name="start"/> 起計入預算的合計。</summary>
    public Task<AiChargedTotals> SumChargedAsync(DateTimeOffset start, CancellationToken cancellationToken) =>
        _reader.ReadAsync(
            (connection, transaction) =>
            {
                (long calls, long tokens, long cost, long unknown) = connection.QuerySingle<(long, long, long, long)>(
                    """
                    SELECT count(*), coalesce(sum(charged_tokens), 0), coalesce(sum(charged_cost_nanousd), 0),
                           coalesce(sum(CASE WHEN cost_nanousd IS NULL THEN 1 ELSE 0 END), 0)
                    FROM ai_usage WHERE occurred_at >= @start
                    """,
                    new { start = start.ToUnixTimeMilliseconds() },
                    transaction);
                return new AiChargedTotals((int)calls, tokens, AiCost.FromNano(cost)!.Value, (int)unknown);
            },
            cancellationToken);

    /// <summary>依鍵查詢快取；沒有鍵（不能快取的來源）的位置與沒有命中的位置是 <see langword="null"/>。</summary>
    public Task<IReadOnlyList<AiResultRow?>> FindResultsAsync(IReadOnlyList<string?> keys, CancellationToken cancellationToken) =>
        _reader.ReadAsync<IReadOnlyList<AiResultRow?>>(
            (connection, transaction) =>
            {
                var rows = new AiResultRow?[keys.Count];
                for (int i = 0; i < keys.Count; i++)
                {
                    if (keys[i] is not { } key)
                    {
                        continue;
                    }

                    ResultRecord? record = connection.QuerySingleOrDefault<ResultRecord>(
                        """
                        SELECT id AS Id, text AS Text, model_profile_id AS Profile, model_profile_version AS Version,
                               model_display_name AS DisplayName, response_model AS ResponseModel,
                               input_tokens AS InputTokens, output_tokens AS OutputTokens, cost_nanousd AS CostNano, created_at AS CreatedAt
                        FROM ai_result WHERE cache_key = @key
                        """,
                        new { key },
                        transaction);
                    if (record is not null)
                    {
                        rows[i] = new AiResultRow(record.Id, new AiCachedResult(
                            record.Text,
                            DateTimeOffset.FromUnixTimeMilliseconds(record.CreatedAt),
                            new AiModelProfileId(record.Profile),
                            (int)record.Version,
                            record.DisplayName,
                            record.ResponseModel,
                            new AiUsageTotals(record.InputTokens, record.OutputTokens, AiCost.FromNano(record.CostNano))));
                    }
                }

                return rows;
            },
            cancellationToken);

    /// <summary>刪除全部的結果快取（來源列串聯刪除，任務的結果參照設為空值）。</summary>
    public Task<int> ClearResultsAsync(CancellationToken cancellationToken) =>
        _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => t.Connection.Execute("DELETE FROM ai_result", transaction: t.Transaction),
            cancellationToken);

    /// <summary>把還在排隊或執行中的任務標為已取消（上次應用程式結束時中斷的任務）。</summary>
    public Task<int> CancelUnfinishedAsync(string reasonsJson, DateTimeOffset now, CancellationToken cancellationToken) =>
        _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.Maintenance,
            t => t.Connection.Execute(
                "UPDATE ai_task SET state = 'cancelled', reasons = @reasons, finished_at = @now WHERE state IN ('queued', 'running')",
                new { reasons = reasonsJson, now = now.ToUnixTimeMilliseconds() },
                t.Transaction),
            cancellationToken);

    /// <summary>刪除超過保留期限或超過保留筆數的結束任務，以及超過保留期限的用量紀錄。</summary>
    public Task<int> PruneAsync(DateTimeOffset taskCutoff, int keepTasks, DateTimeOffset usageCutoff, CancellationToken cancellationToken) =>
        _writer.ExecuteAsync(
            WritePriority.Background,
            ChangeOrigin.Maintenance,
            t =>
            {
                int tasks = t.Connection.Execute(
                    """
                    DELETE FROM ai_task
                    WHERE state NOT IN ('queued', 'running')
                      AND (created_at < @cutoff
                           OR id NOT IN (SELECT id FROM ai_task WHERE state NOT IN ('queued', 'running') ORDER BY id DESC LIMIT @keep))
                    """,
                    new { cutoff = taskCutoff.ToUnixTimeMilliseconds(), keep = keepTasks },
                    t.Transaction);
                t.Connection.Execute("DELETE FROM ai_usage WHERE occurred_at < @cutoff", new { cutoff = usageCutoff.ToUnixTimeMilliseconds() }, t.Transaction);
                return tasks;
            },
            cancellationToken);

    private static long? WriteResult(SqliteConnection connection, SqliteTransaction transaction, AiResultWrite result)
    {
        long[] sources = [.. result.Sources.Select(m => m.Value).Distinct()];
        string ids = "[" + string.Join(',', sources) + "]";
        long existing = connection.ExecuteScalar<long>(
            "SELECT count(*) FROM message WHERE id IN (SELECT value FROM json_each(@ids))",
            new { ids },
            transaction);
        if (sources.Length == 0 || existing != sources.Length)
        {
            return null;
        }

        long id = connection.ExecuteScalar<long>(
            """
            INSERT INTO ai_result (cache_key, action, account_id, text, provider_id, model_profile_id, model_profile_version,
                model_display_name, response_model, input_tokens, output_tokens, cost_nanousd, created_at)
            VALUES (@key, @action, (SELECT id FROM account WHERE id = @account), @text, @provider, @profile, @version, @display, @response, @input, @output, @cost, @created)
            ON CONFLICT (cache_key) DO UPDATE SET
                text = excluded.text, model_display_name = excluded.model_display_name, response_model = excluded.response_model,
                input_tokens = excluded.input_tokens, output_tokens = excluded.output_tokens, cost_nanousd = excluded.cost_nanousd,
                created_at = excluded.created_at
            RETURNING id
            """,
            new
            {
                key = result.CacheKey,
                action = AiCodes.Action(result.Action),
                account = result.Account?.Value,
                text = result.Text,
                provider = result.Provider.Value,
                profile = result.Profile.Value,
                version = result.ProfileVersion,
                display = result.ModelDisplayName,
                response = result.ResponseModel,
                input = result.Usage.InputTokens,
                output = result.Usage.OutputTokens,
                cost = AiCost.ToNano(result.Usage.CostUsd),
                created = result.CreatedAt.ToUnixTimeMilliseconds(),
            },
            transaction);
        connection.Execute(
            "INSERT OR IGNORE INTO ai_result_source (result_id, message_id) SELECT @id, value FROM json_each(@ids)",
            new { id, ids },
            transaction);
        return id;
    }

    private static WritePriority Priority(AiPriority priority) =>
        priority == AiPriority.Background ? WritePriority.Background : WritePriority.Interactive;

    private sealed record ResultRecord(
        long Id,
        string Text,
        string Profile,
        long Version,
        string DisplayName,
        string? ResponseModel,
        long? InputTokens,
        long? OutputTokens,
        long? CostNano,
        long CreatedAt);
}
