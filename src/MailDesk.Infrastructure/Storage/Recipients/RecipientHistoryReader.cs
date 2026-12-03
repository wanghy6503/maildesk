using MailDesk.Core.Mailbox;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage.Recipients;

/// <summary>收件者歷史中的一個位址與它的排名依據。</summary>
/// <param name="Address">轉為小寫的位址。</param>
/// <param name="DisplayName">最近看到的顯示名稱；沒有時為 <see langword="null"/>。</param>
/// <param name="SentCount">帳號寄給它的郵件數。</param>
/// <param name="ReceivedCount">帳號收到、有它參與的郵件數。</param>
/// <param name="LastSeenAt">最近一封往來郵件的收信時間（位移為零）。</param>
public sealed record RankedRecipient(string Address, string? DisplayName, long SentCount, long ReceivedCount, DateTimeOffset LastSeenAt)
{
    /// <summary>排名分數：<c>10 × 寄出次數 + min(收到次數, 9)</c>。寄出過信的位址永遠排在只收過信的位址之前。</summary>
    public long Score => (10 * SentCount) + Math.Min(ReceivedCount, 9);
}

/// <summary>讀取帳號的收件者歷史，供撰寫時的收件者自動完成與本機聯絡人排名。</summary>
public interface IRecipientHistoryReader
{
    /// <summary>
    /// 傳回帳號的收件者歷史中，位址或顯示名稱以 <paramref name="prefix"/> 開頭（不分大小寫）的前
    /// <paramref name="limit"/> 筆，依 <see cref="RankedRecipient.Score"/> 由大到小，相同時依最後往來時間由新到舊、
    /// 再依位址排列。只讀取這個帳號的紀錄；帳號不存在時傳回空的清單。
    /// </summary>
    /// <param name="account">帳號。</param>
    /// <param name="prefix">前綴；去掉前後空白後為空時不篩選。</param>
    /// <param name="limit">最多傳回的筆數，必須大於 0。</param>
    /// <param name="cancellationToken">取消讀取。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> 不大於 0。</exception>
    Task<IReadOnlyList<RankedRecipient>> FindAsync(AccountId account, string prefix, int limit, CancellationToken cancellationToken = default);
}

/// <summary>以郵件資料庫的唯讀連線實作的收件者歷史讀取。</summary>
/// <remarks>
/// 一次查詢依排名順序讀過帳號的紀錄，在程式中以不分大小寫的前綴篩選，取滿就停止。
/// 排名與顯示名稱的比對沒有索引可用，SQLite 要先排序帳號的全部紀錄（主鍵限定在這個帳號）：
/// 成本與帳號的紀錄數成正比，數千筆是毫秒等級；紀錄數大到影響輸入時的反應時，再以移轉加入分數的運算式索引。
/// </remarks>
public sealed class StorageRecipientHistoryReader : IRecipientHistoryReader
{
    private const string RankedSql =
        """
        SELECT address, display_name, sent_count, received_count, last_seen_at FROM recipient
        WHERE account_id = @account
        ORDER BY 10 * sent_count + min(received_count, 9) DESC, last_seen_at DESC, address
        """;

    private readonly IStorageReader _reader;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    public StorageRecipientHistoryReader(IStorageReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
    }

    public Task<IReadOnlyList<RankedRecipient>> FindAsync(AccountId account, string prefix, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        string trimmed = prefix.Trim();
        return _reader.ReadAsync<IReadOnlyList<RankedRecipient>>((connection, transaction) => Find(connection, transaction, account.Value, trimmed, limit), cancellationToken);
    }

    private static List<RankedRecipient> Find(SqliteConnection connection, SqliteTransaction transaction, long account, string prefix, int limit)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = RankedSql;
        command.Parameters.AddWithValue("@account", account);
        using SqliteDataReader reader = command.ExecuteReader();
        var results = new List<RankedRecipient>();
        while (results.Count < limit && reader.Read())
        {
            string address = reader.GetString(0);
            string? name = reader.IsDBNull(1) ? null : reader.GetString(1);
            if (prefix.Length > 0
                && !address.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && !(name?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ?? false))
            {
                continue;
            }

            results.Add(new RankedRecipient(
                address,
                name,
                reader.GetInt64(2),
                reader.GetInt64(3),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4))));
        }

        return results;
    }
}
