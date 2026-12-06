using MailDesk.Core.Mailbox;
using MailDesk.Core.Snooze;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Snooze;

/// <summary>稍後處理在資料庫中的名稱、讀取與寫入交易中共用的步驟。</summary>
internal static class SnoozeRows
{
    /// <summary>喚回排程的種類；擁有者的識別碼是討論串的識別碼。</summary>
    public const string ScheduleKind = "snooze";

    public const string Snoozed = "snoozed";
    public const string Woken = "woken";

    public const string Columns = "thread_id, account_id, state, wake_at, snoozed_at, woken_reason, woken_at, sort_at";

    public static string Name(SnoozeWakeReason reason) => reason switch
    {
        SnoozeWakeReason.Due => "due",
        SnoozeWakeReason.Late => "late",
        SnoozeWakeReason.Reply => "reply",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, null),
    };

    public static SnoozeWakeReason Reason(string reason) => reason switch
    {
        "due" => SnoozeWakeReason.Due,
        "late" => SnoozeWakeReason.Late,
        "reply" => SnoozeWakeReason.Reply,
        _ => throw new InvalidOperationException($"Unknown snooze wake reason '{reason}'."),
    };

    /// <summary>以 <see cref="Columns"/> 的順序讀出一列。</summary>
    public static ThreadSnooze Map(SqliteDataReader reader) => new(
        new ThreadId(reader.GetInt64(0)),
        new AccountId(reader.GetInt64(1)),
        reader.GetString(2) == Snoozed ? SnoozeState.Snoozed : SnoozeState.Woken,
        Time(reader.GetInt64(3)),
        Time(reader.GetInt64(4)),
        reader.IsDBNull(5) ? null : Reason(reader.GetString(5)),
        reader.IsDBNull(6) ? null : Time(reader.GetInt64(6)),
        reader.IsDBNull(7) ? null : Time(reader.GetInt64(7)));

    public static DateTimeOffset Time(long milliseconds) => DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);

    /// <summary>討論串目前的稍後處理紀錄，以討論串為鍵。</summary>
    public static Dictionary<long, ThreadSnooze> Read(IWriteTransaction transaction, IEnumerable<long> threads) =>
        transaction.Query(
                $"SELECT {Columns} FROM snooze WHERE thread_id IN (SELECT value FROM json_each(@ids))",
                Map,
                ("@ids", MailSql.JsonArray(threads)))
            .ToDictionary(row => row.Thread.Value);

    /// <summary>
    /// 稍後處理的狀態改變了：讓清單與資料夾窗格重新查詢。討論串前後所屬的集合不變（成員關係不因稍後處理改變），
    /// 所以以目前的集合同時作為之前與之後；<paramref name="counts"/> 時這些集合的計數也可能改變（收件匣的隱藏、「稍後處理」的數量）。
    /// </summary>
    public static void Touch(IWriteTransaction transaction, long thread, long account, bool counts)
    {
        HashSet<FolderId> collections =
        [
            .. transaction.Query(
                "SELECT folder_id FROM thread_folder WHERE thread_id = @thread",
                r => new FolderId(r.GetInt64(0)),
                ("@thread", thread)),
        ];
        var accountId = new AccountId(account);
        transaction.Changes.ThreadChanged(new ThreadId(thread), accountId, collections, collections);
        if (counts)
        {
            foreach (FolderId collection in collections)
            {
                transaction.Changes.FolderChanged(collection, accountId, FolderChangeKind.Counts);
            }
        }
    }
}
