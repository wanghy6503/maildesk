using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Search;

/// <summary>已儲存的搜尋的穩定識別碼。</summary>
public readonly record struct SavedSearchId(long Value);

/// <summary>
/// 一個已儲存的搜尋：名稱、查詢文字與範圍。只存在這台電腦，不在伺服器上；開啟它就是在範圍中執行查詢。
/// </summary>
/// <param name="Id">識別碼。</param>
/// <param name="Name">顯示在資料夾窗格的名稱，去掉前後空白後不是空的。</param>
/// <param name="QueryText">查詢文字（語法樹轉回的正規文字），不是空的。</param>
/// <param name="Scope">
/// 範圍：檢視描述的種類、帳號、資料夾或標籤、篩選與是否包含垃圾桶與垃圾郵件；<see cref="MailboxView.SearchText"/> 一律是空的。
/// 範圍中的帳號或資料夾可能已不存在，開啟之前由呼叫端檢查。
/// </param>
public sealed record SavedSearch(SavedSearchId Id, string Name, string QueryText, MailboxView Scope);

/// <summary>一筆最近的搜尋：查詢文字、範圍與最後使用的時間。</summary>
/// <param name="QueryText">查詢文字（語法樹轉回的正規文字）。</param>
/// <param name="Scope">執行時的範圍；<see cref="MailboxView.SearchText"/> 一律是空的。</param>
/// <param name="LastUsedAt">最後一次執行的時間。</param>
public sealed record RecentSearch(string QueryText, MailboxView Scope, DateTimeOffset LastUsedAt);

/// <summary>
/// 已儲存的搜尋的保存，依使用者排定的順序。所有方法都可以在任何執行緒上呼叫；寫入完成之後才傳回。
/// </summary>
public interface ISavedSearchStore
{
    /// <summary>全部已儲存的搜尋，依使用者排定的順序（新儲存的排在最後）。</summary>
    Task<IReadOnlyList<SavedSearch>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>儲存一個搜尋，排在最後。</summary>
    /// <param name="name">名稱；前後的空白會被去掉。</param>
    /// <param name="queryText">查詢文字；前後的空白會被去掉。</param>
    /// <param name="scope">範圍；其中的搜尋文字不保存。</param>
    /// <param name="cancellationToken">在寫入開始之前取消時不寫入。</param>
    /// <returns>新儲存的搜尋。</returns>
    /// <exception cref="ArgumentException">名稱或查詢文字是空的。</exception>
    Task<SavedSearch> CreateAsync(string name, string queryText, MailboxView scope, CancellationToken cancellationToken = default);

    /// <summary>重新命名；前後的空白會被去掉。</summary>
    /// <returns>找到並更新了這個搜尋；它已被刪除時為 <see langword="false"/>。</returns>
    /// <exception cref="ArgumentException">名稱是空的。</exception>
    Task<bool> RenameAsync(SavedSearchId id, string name, CancellationToken cancellationToken = default);

    /// <summary>改變範圍，例如範圍中的帳號或資料夾已不存在時改為所有郵件。範圍中的搜尋文字不保存。</summary>
    /// <returns>找到並更新了這個搜尋；它已被刪除時為 <see langword="false"/>。</returns>
    Task<bool> ChangeScopeAsync(SavedSearchId id, MailboxView scope, CancellationToken cancellationToken = default);

    /// <summary>刪除。</summary>
    /// <returns>找到並刪除了這個搜尋；它已被刪除時為 <see langword="false"/>。</returns>
    Task<bool> DeleteAsync(SavedSearchId id, CancellationToken cancellationToken = default);

    /// <summary>把搜尋移到清單中的 <paramref name="index"/>（從 0 起算；超出範圍時移到最前或最後），其他搜尋的相對順序不變。</summary>
    /// <returns>找到並移動了這個搜尋；它已被刪除時為 <see langword="false"/>。</returns>
    Task<bool> MoveAsync(SavedSearchId id, int index, CancellationToken cancellationToken = default);

    /// <summary>新增、重新命名、改變範圍、刪除或移動之後引發。可能在任何執行緒上引發。</summary>
    event EventHandler? Changed;
}

/// <summary>
/// 最近的搜尋，只存在這台電腦。同一個查詢文字與範圍只保留一筆；最多保留 <see cref="Capacity"/> 筆，超過時刪除最久沒有使用的。
/// 所有方法都可以在任何執行緒上呼叫；寫入完成之後才傳回。
/// </summary>
public interface IRecentSearchStore
{
    /// <summary>最多保留的筆數。</summary>
    const int Capacity = 10;

    /// <summary>最近的搜尋，最後使用的時間由新到舊。</summary>
    Task<IReadOnlyList<RecentSearch>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>記錄一次執行：同一個查詢文字與範圍已有紀錄時更新它的時間，否則新增一筆。範圍中的搜尋文字不保存。</summary>
    /// <exception cref="ArgumentException">查詢文字是空的。</exception>
    Task RecordAsync(string queryText, MailboxView scope, CancellationToken cancellationToken = default);

    /// <summary>清除全部紀錄。</summary>
    Task ClearAsync(CancellationToken cancellationToken = default);
}
