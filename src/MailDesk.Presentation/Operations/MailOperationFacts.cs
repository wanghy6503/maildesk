using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;

namespace MailDesk.Presentation.Operations;

/// <summary>
/// 郵件操作需要的事實：一個討論串屬於哪一個帳號，以及那個帳號的資料夾、標籤與能力。
/// 由外殼以目前的帳號、資料夾樹與已載入的清單提供。
/// </summary>
/// <remarks>只能在介面執行緒上呼叫；內容隨帳號與資料夾樹改變，呼叫端不要保存結果。</remarks>
public interface IMailOperationFacts
{
    /// <summary>帳號的事實；帳號已不存在時為 <see langword="null"/>。</summary>
    AccountFacts? Account(AccountId account);

    /// <summary>討論串所屬的帳號；討論串不在已載入的資料中而查不到時為 <see langword="null"/>。</summary>
    AccountId? AccountOf(ThreadId thread);

    /// <summary>
    /// 帳號最上層的資料夾與標籤，依顯示順序；帳號已不存在時是空的。
    /// 移動與標籤的選擇器以它列出目的地，所以這裡帶有顯示名稱，而不只是識別碼。
    /// </summary>
    IReadOnlyList<MailFolder> Collections(AccountId account);
}

/// <summary>以 <see cref="IMailOperationFacts"/> 的兩個基本查詢組成的常用問題。</summary>
public static class MailOperationFactsExtensions
{
    /// <summary>
    /// 這些討論串所屬的每個帳號的事實，供可用性與策略使用；查不到帳號、或帳號已不存在的討論串不列入。
    /// </summary>
    public static IReadOnlyDictionary<AccountId, AccountFacts> AccountsOf(
        this IMailOperationFacts facts,
        IReadOnlyList<ThreadId> threads)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(threads);

        var accounts = new Dictionary<AccountId, AccountFacts>();
        foreach (ThreadId thread in threads)
        {
            if (facts.AccountOf(thread) is { } id && !accounts.ContainsKey(id) && facts.Account(id) is { } account)
            {
                accounts[id] = account;
            }
        }

        return accounts;
    }
}
