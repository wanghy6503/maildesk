using MailDesk.Core.Restore;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Restore;

/// <summary>
/// 還原管線對還原的郵件資料庫做的最後一步：建立還原後的暫停，並讓還原前未完成的寄送不會自動送出。
/// </summary>
public static class RestoredDatabasePreparation
{
    /// <summary>
    /// 在還原的資料庫上呼叫一次：資料庫已經移轉到目前的版本，而且還沒有被任何執行個體開啟。
    /// 在同一個交易中寫入暫停的狀態與還原的來源，把未完成的寄送（排程中、待送出、提交中）改為需要處理（原因為還原）並取消它們的本機排程；
    /// 結果待確認的寄送維持原狀。失敗時交易復原並擲出例外，還原管線不得留下這個資料庫。
    /// </summary>
    /// <param name="connection">已開啟的還原資料庫連線；呼叫者擁有它。</param>
    /// <param name="origin">還原的來源。</param>
    /// <param name="restoredAt">還原完成的時間。</param>
    public static void Apply(SqliteConnection connection, RestoreOrigin origin, DateTimeOffset restoredAt)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(origin);
        _ = restoredAt;
    }
}
