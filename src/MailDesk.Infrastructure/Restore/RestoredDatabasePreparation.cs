using MailDesk.Core.Restore;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Sending;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Restore;

/// <summary>
/// 還原管線對還原的郵件資料庫做的最後一步：建立還原後的暫停，並讓還原前未完成的寄送不會自動送出。
/// </summary>
public static class RestoredDatabasePreparation
{
    private const string UnsentSql =
        $"""
        SELECT id, state, is_delayed, attempts FROM submission
        WHERE state IN ('{SubmissionSql.Scheduled}', '{SubmissionSql.Queued}', '{SubmissionSql.Submitting}')
        ORDER BY id
        """;

    /// <summary>
    /// 在還原的資料庫上呼叫一次：資料庫已經移轉到目前的版本，而且還沒有被任何執行個體開啟。
    /// 在同一個交易中寫入暫停的狀態與還原的來源，把未完成的寄送（排程中、待送出、提交中）改為需要處理（原因為還原）並取消它們的本機排程；
    /// 結果待確認的寄送維持原狀。失敗時交易復原並擲出例外，還原管線不得留下這個資料庫。
    /// </summary>
    /// <remarks>
    /// 同一個交易也移除還在等待評估的規則紀錄：它們是備份之前到達的郵件，原來的設定檔可能已經以規則處理過，
    /// 所以恢復之後不再當成新到達；之後只有伺服器在解除暫停之後才收到的郵件由規則處理。
    /// 備份本身可能來自另一個還原過的設定檔，它帶來的暫停紀錄（含已解除的）由這次還原取代。
    /// </remarks>
    /// <param name="connection">已開啟的還原資料庫連線；呼叫者擁有它，連線上不得有進行中的交易。</param>
    /// <param name="origin">還原的來源。</param>
    /// <param name="restoredAt">還原完成的時間。</param>
    /// <exception cref="SqliteException">資料庫不是目前的版本或寫入失敗；資料庫沒有被修改。</exception>
    public static void Apply(SqliteConnection connection, RestoreOrigin origin, DateTimeOffset restoredAt)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(origin);
        using SqliteTransaction transaction = connection.BeginTransaction();
        RestoreHoldSql.Hold(connection, transaction, origin, restoredAt);
        HoldUnsentSubmissions(connection, transaction);
        Execute(connection, transaction, "DELETE FROM rule_evaluation WHERE state = 'pending'");
        transaction.Commit();
    }

    /// <summary>
    /// 未完成的寄送依提交狀態機的還原事件改為需要處理，並在同一個交易中取消它們等待中的寄送排程；
    /// 下次嘗試的時間一併清除（只有待送出才有）。之前失敗的細節保留，待寄匣照常顯示。
    /// </summary>
    private static void HoldUnsentSubmissions(SqliteConnection connection, SqliteTransaction transaction)
    {
        var unsent = new List<(long Id, SubmissionState State, bool IsDelayed, int Attempts)>();
        using (SqliteCommand select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = UnsentSql;
            using SqliteDataReader reader = select.ExecuteReader();
            while (reader.Read())
            {
                unsent.Add((reader.GetInt64(0), SubmissionSql.ParseState(reader.GetString(1)), reader.Boolean(2), checked((int)reader.GetInt64(3))));
            }
        }

        foreach ((long id, SubmissionState state, bool isDelayed, int attempts) in unsent)
        {
            SubmissionTransition transition = SubmissionRules.Decide(new SubmissionFacts(state, null, isDelayed, attempts), SubmissionEvent.Restored);
            if (transition is not { IsAllowed: true, Next: { } next, AttentionReason: { } reason })
            {
                throw new InvalidOperationException($"A restored submission in state {state} must be held for the user.");
            }

            int changed = Execute(
                connection,
                transaction,
                "UPDATE submission SET state = @next, attention_reason = @reason, next_attempt_at = NULL WHERE id = @id AND state = @current",
                ("@next", SubmissionSql.Name(next)),
                ("@reason", SubmissionSql.Name(reason)),
                ("@id", id),
                ("@current", SubmissionSql.Name(state)));
            if (changed != 1)
            {
                throw new InvalidOperationException("The submission changed state while the restored database was being prepared.");
            }

            Execute(
                connection,
                transaction,
                $"UPDATE schedule SET state = '{SubmissionSql.ScheduleCancelled}' WHERE kind = @kind AND owner_id = @owner AND state = '{SubmissionSql.SchedulePending}'",
                ("@kind", SendScheduleHandler.ScheduleKind),
                ("@owner", id));
        }
    }

    private static int Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // 只有這個類別中的常數 SQL，值一律以參數傳遞
        command.CommandText = sql;
#pragma warning restore CA2100
        foreach ((string name, object? value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command.ExecuteNonQuery();
    }
}
