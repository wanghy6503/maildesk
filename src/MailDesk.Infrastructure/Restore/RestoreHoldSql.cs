using MailDesk.Core.Restore;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Restore;

/// <summary>還原後的暫停在郵件資料庫中的讀寫：一列（設定檔層級），解除的時間是 NULL 時仍在暫停。</summary>
internal static class RestoreHoldSql
{
    private const string UserDataScope = "user_data";
    private const string FullSnapshotScope = "full_snapshot";

    /// <summary>讀出暫停的狀態；沒有任何列時是 <see cref="RestoreHoldState.NotRestored"/>。</summary>
    public static RestoreHoldState Read(SqliteConnection connection, SqliteTransaction? transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT backup_created_at, backup_scope, app_version, restored_at, released_at FROM restore_hold WHERE id = 1";
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return RestoreHoldState.NotRestored;
        }

        var origin = new RestoreOrigin(Time(reader.GetInt64(0)), ParseScope(reader.GetString(1)), reader.GetString(2));
        DateTimeOffset? releasedAt = reader.Int64OrNull(4) is { } released ? Time(released) : null;
        return new RestoreHoldState(releasedAt is null, origin, Time(reader.GetInt64(3)), releasedAt);
    }

    /// <summary>
    /// 寫入新的暫停：先刪除資料庫中原有的列（備份本身可能來自一個還原過的設定檔），再寫入這次還原的來源與時間。
    /// </summary>
    public static void Hold(SqliteConnection connection, SqliteTransaction transaction, RestoreOrigin origin, DateTimeOffset restoredAt)
    {
        Execute(connection, transaction, "DELETE FROM restore_hold");
        Execute(
            connection,
            transaction,
            """
            INSERT INTO restore_hold (id, backup_created_at, backup_scope, app_version, restored_at, released_at)
            VALUES (1, @created, @scope, @version, @restored, NULL)
            """,
            ("@created", origin.BackupCreatedAt.ToUnixTimeMilliseconds()),
            ("@scope", Name(origin.Scope)),
            ("@version", origin.AppVersion),
            ("@restored", restoredAt.ToUnixTimeMilliseconds()));
    }

    /// <summary>
    /// 在寫入交易中保存解除的時間（還在暫停時才寫入），傳回資料庫中的解除時間；這個設定檔不是由還原建立時為 <see langword="null"/>。
    /// </summary>
    public static DateTimeOffset? Release(IWriteTransaction transaction, DateTimeOffset releasedAt)
    {
        transaction.Execute(
            "UPDATE restore_hold SET released_at = @at WHERE id = 1 AND released_at IS NULL",
            ("@at", releasedAt.ToUnixTimeMilliseconds()));
        return transaction.Int64OrNull("SELECT released_at FROM restore_hold WHERE id = 1") is { } stored ? Time(stored) : null;
    }

    /// <summary>資料庫中的時間是毫秒，記憶體中的狀態也只保留到毫秒，重新讀出時才會完全相同。</summary>
    public static DateTimeOffset Time(long unixMilliseconds) => DateTimeOffset.FromUnixTimeMilliseconds(unixMilliseconds);

    private static string Name(BackupScope scope) => scope switch
    {
        BackupScope.UserData => UserDataScope,
        BackupScope.FullSnapshot => FullSnapshotScope,
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, null),
    };

    private static BackupScope ParseScope(string name) => name switch
    {
        UserDataScope => BackupScope.UserData,
        FullSnapshotScope => BackupScope.FullSnapshot,
        _ => throw new InvalidOperationException($"Unknown backup scope '{name}'."),
    };

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, params (string Name, object? Value)[] parameters)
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

        command.ExecuteNonQuery();
    }
}
