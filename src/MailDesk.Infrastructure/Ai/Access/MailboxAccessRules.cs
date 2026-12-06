using Dapper;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Operations;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Ai.Access;

/// <summary>
/// 存取檢查的資料規則，在呼叫端的讀取交易中執行：政策的檢查、工具的過濾與輸出閘門都以它判斷，
/// 所以同一個讀取交易中的檢查與讀出的資料是同一份快照。
/// </summary>
/// <remarks>
/// <para>
/// 討論串可以存取，是指它存在（至少有一封存在的郵件）、屬於授權的帳號，而且沒有任何郵件位於排除的資料夾或帶排除的標籤（排除優先）。
/// 「位於」同時以三種資料判斷，任何一種成立就排除：討論串的成員關係（套上未結束操作之後的有效副本與有效標籤）、
/// 已確認的副本與標籤指派（包含還沒有成為成員關係的標籤，例如垃圾桶中的郵件帶有的標籤），以及以排除的集合為目的地或標籤的未結束操作。
/// 這是刻意的保守：郵件正在移入或移出排除的位置時，兩邊的狀態都當作排除。
/// </para>
/// <para>排除的識別碼取所有授權帳號的排除清單的聯集；資料夾與標籤的識別碼屬於單一帳號，所以與逐帳號判斷相同。</para>
/// </remarks>
internal static class MailboxAccessRules
{
    private const string AllowedThreadsSql =
        $"""
        SELECT t.id FROM thread t
        WHERE t.id IN (SELECT value FROM json_each(@threads))
          AND t.message_count > 0
          AND t.account_id IN (SELECT value FROM json_each(@accounts))
          AND NOT EXISTS (
              SELECT 1 FROM thread_folder tf
              WHERE tf.thread_id = t.id AND tf.folder_id IN (SELECT value FROM json_each(@excluded)))
          AND NOT EXISTS (
              SELECT 1 FROM message m JOIN placement p ON p.message_id = m.id
              WHERE m.thread_id = t.id AND p.folder_id IN (SELECT value FROM json_each(@excluded)))
          AND NOT EXISTS (
              SELECT 1 FROM message m JOIN message_label ml ON ml.message_id = m.id
              WHERE m.thread_id = t.id AND ml.label_id IN (SELECT value FROM json_each(@excluded)))
          AND NOT EXISTS (
              SELECT 1 FROM message m
              JOIN operation_target ot ON ot.message_id = m.id
              JOIN operation o ON o.id = ot.operation_id
              WHERE m.thread_id = t.id AND o.state IN {OperationSql.Unfinished}
                AND (o.destination_id IN (SELECT value FROM json_each(@excluded)) OR o.label_id IN (SELECT value FROM json_each(@excluded))))
        """;

    /// <summary>授權的帳號的識別碼。</summary>
    public static HashSet<long> Accounts(MailboxGrant grant) => [.. grant.Accounts.Select(a => a.Account.Value)];

    /// <summary>所有授權帳號排除的資料夾與標籤的識別碼。</summary>
    public static HashSet<long> Excluded(MailboxGrant grant) => [.. grant.Accounts.SelectMany(a => a.ExcludedFolders).Select(f => f.Value)];

    /// <summary><paramref name="threads"/> 中可以存取的討論串（規則見類別說明）。不可以存取的、不存在的都不在結果中。</summary>
    public static HashSet<long> AllowedThreads(SqliteConnection connection, SqliteTransaction transaction, MailboxGrant grant, IEnumerable<long> threads)
    {
        List<long> candidates = [.. threads.Distinct()];
        if (candidates.Count == 0 || grant.Accounts.Count == 0)
        {
            return [];
        }

        return
        [
            .. connection.Query<long>(
                AllowedThreadsSql,
                new
                {
                    threads = MailSql.JsonArray(candidates),
                    accounts = MailSql.JsonArray(Accounts(grant)),
                    excluded = MailSql.JsonArray(Excluded(grant)),
                },
                transaction),
        ];
    }

    /// <summary>全部的討論串都可以存取；空的清單不成立。</summary>
    public static bool AllThreadsAllowed(SqliteConnection connection, SqliteTransaction transaction, MailboxGrant grant, IReadOnlyCollection<long> threads)
    {
        HashSet<long> distinct = [.. threads];
        return distinct.Count > 0 && AllowedThreads(connection, transaction, grant, distinct).Count == distinct.Count;
    }

    /// <summary>帳號存在而且在授權中。</summary>
    public static bool AccountAllowed(SqliteConnection connection, SqliteTransaction transaction, MailboxGrant grant, AccountId account) =>
        Accounts(grant).Contains(account.Value)
        && connection.ExecuteScalar<long?>("SELECT 1 FROM account WHERE id = @id", new { id = account.Value }, transaction) is not null;

    /// <summary>
    /// 存在的郵件（有副本、不是被取代的草稿伺服器副本）所屬的討論串；郵件不存在時為 <see langword="null"/>。只查找，不檢查授權。
    /// </summary>
    public static ThreadId? ThreadOf(SqliteConnection connection, SqliteTransaction transaction, MessageId message) =>
        connection.ExecuteScalar<long?>(
            "SELECT thread_id FROM message WHERE id = @id AND orphaned_at IS NULL AND is_superseded = 0",
            new { id = message.Value },
            transaction) is { } thread
            ? new ThreadId(thread)
            : null;

    /// <summary>討論串所屬的帳號；討論串不存在時不在結果中。只查找，不檢查授權。</summary>
    public static Dictionary<long, long> AccountsOf(SqliteConnection connection, SqliteTransaction transaction, IEnumerable<long> threads) =>
        connection.Query<(long Thread, long Account)>(
            "SELECT id, account_id FROM thread WHERE id IN (SELECT value FROM json_each(@threads))",
            new { threads = MailSql.JsonArray(threads.Distinct()) },
            transaction).ToDictionary(row => row.Thread, row => row.Account);

    /// <summary>
    /// 全部的集合都存在、屬於 <paramref name="account"/>、種類在 <paramref name="kinds"/> 之中，而且沒有被排除；空的清單成立。
    /// </summary>
    public static bool CollectionsAllowed(
        SqliteConnection connection,
        SqliteTransaction transaction,
        MailboxGrant grant,
        AccountId account,
        IReadOnlyCollection<FolderId> collections,
        params string[] kinds)
    {
        HashSet<long> distinct = [.. collections.Select(c => c.Value)];
        if (distinct.Count == 0)
        {
            return true;
        }

        if (distinct.Overlaps(Excluded(grant)))
        {
            return false;
        }

        long found = connection.ExecuteScalar<long>(
            "SELECT count(*) FROM folder WHERE id IN (SELECT value FROM json_each(@ids)) AND account_id = @account AND kind IN (SELECT value FROM json_each(@kinds))",
            new { ids = MailSql.JsonArray(distinct), account = account.Value, kinds = MailSql.JsonArray(kinds) },
            transaction);
        return found == distinct.Count;
    }
}
