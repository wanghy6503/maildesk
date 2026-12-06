using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Compose.Recipients;

/// <summary>收件者自動完成的一個建議。</summary>
/// <param name="Address">位址（收件者歷史保存的小寫形式）。</param>
/// <param name="DisplayName">最近看到的名稱；沒有時為 <see langword="null"/>。</param>
/// <param name="Score">排名分數，越大越前面；跨帳號合併時取各帳號中最大的分數。</param>
/// <param name="LastSeenAt">最近一次往來的時間；分數相同時較新的排前面。</param>
public sealed record RecipientSuggestion(string Address, string? DisplayName, long Score, DateTimeOffset LastSeenAt)
{
    /// <summary>
    /// 位址屬於手動建立的本機聯絡人：分數相同時排在只有往來擷取的位址之前，名稱以聯絡人的名稱為準。
    /// 分數仍是這個位址在收件者歷史中的往來頻率（沒有往來時是 0）。
    /// </summary>
    public bool IsContact { get; init; }
}

/// <summary>收件者欄位的自動完成來源：依往來頻率排名的收件者歷史，加上手動建立的本機聯絡人。</summary>
public interface IRecipientSuggestions
{
    /// <summary>
    /// 傳回這些帳號的收件者歷史與手動聯絡人中符合 <paramref name="query"/> 的位址（比對規則見 <see cref="RecipientMatching.Matches"/>），
    /// 依分數由大到小、相同時手動聯絡人優先、再依最近往來時間由新到舊、再依位址排列；同一個位址（不分大小寫）只出現一次，
    /// 有名稱的優先（<see cref="RecipientMatching.Merge"/>）。被隱藏的往來擷取位址不出現（屬於手動聯絡人的除外）。
    /// 不存在的帳號沒有任何結果；不擲出找不到的例外。
    /// </summary>
    /// <param name="accounts">要查詢的帳號；草稿有寄件身分時是它的帳號，沒有時是所有帳號。空的清單傳回空的結果。</param>
    /// <param name="query">使用者輸入的文字；去掉前後空白後為空時傳回空的結果。</param>
    /// <param name="limit">最多傳回的筆數，必須大於 0。</param>
    /// <param name="cancellationToken">取消查詢；取消時擲出 <see cref="OperationCanceledException"/>。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> 不大於 0。</exception>
    Task<IReadOnlyList<RecipientSuggestion>> FindAsync(
        IReadOnlyList<AccountId> accounts,
        string query,
        int limit,
        CancellationToken cancellationToken = default);
}
