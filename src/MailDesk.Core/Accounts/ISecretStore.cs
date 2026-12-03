namespace MailDesk.Core.Accounts;

/// <summary>
/// 逐項保存的機密：郵件密碼、OAuth refresh token、API key。資料庫與設定中只保存 <see cref="SecretId"/>。
/// </summary>
/// <remarks>
/// 解不開的機密不會被任何讀取或建立的動作改變，也沒有自動修復或重設的路徑：
/// 以空值或預設值蓋掉它，等於在使用者不知情的情況下丟掉唯一能重新使用的憑證。
/// </remarks>
public interface ISecretStore
{
    /// <summary>以新產生的識別碼保存機密並回傳識別碼。不會覆寫任何既有的機密。</summary>
    /// <exception cref="ArgumentException"><paramref name="value"/> 是空字串或不是合法的 Unicode 文字。</exception>
    SecretId Create(string value);

    /// <summary>讀取機密。不改變任何檔案。</summary>
    SecretReadResult Read(SecretId id);

    /// <summary>
    /// 以新的值取代機密，不論原本的內容存不存在、解不解得開。只在取得新的有效值之後呼叫：
    /// 使用者重新驗證成功，或權杖輪替拿到新的 refresh token。不得用來「修復」讀不到的機密。
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="value"/> 是空字串或不是合法的 Unicode 文字。</exception>
    void Replace(SecretId id, string value);

    /// <summary>刪除機密；不存在時不做任何事。只在移除帳號或使用者明確捨棄這個機密時呼叫。</summary>
    void Delete(SecretId id);
}

public static class SecretStoreExtensions
{
    /// <summary>
    /// 刪除一組機密，例如移除帳號之前刪除它的設定參照的所有機密。
    /// 某一個刪除失敗時例外交給呼叫端，已刪除的不會復原；刪除不存在的機密不做任何事，所以可以整組重試。
    /// </summary>
    public static void DeleteAll(this ISecretStore store, IEnumerable<SecretId> ids)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(ids);
        foreach (SecretId id in ids)
        {
            store.Delete(id);
        }
    }
}
