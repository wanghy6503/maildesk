namespace MailDesk.Core.Reading;

/// <summary>
/// 「一律顯示來自某個寄件者的遠端內容」的保存。以寄件者位址（小寫）為鍵，跨執行有效，可以在設定中移除。
/// 「只顯示這封郵件」不經過這裡：它只在這次執行有效，由閱讀區自己記住。
/// </summary>
/// <remarks>
/// 有任何一份副本在垃圾郵件中的郵件一律不取得遠端內容，即使寄件者已放行；呼叫端負責這個判斷。
/// 實作必須可以由多個執行緒同時呼叫。
/// </remarks>
public interface IRemoteContentAllowList
{
    /// <summary>寄件者已放行。</summary>
    /// <param name="senderAddress">寄件者位址；大小寫與前後空白不影響結果。</param>
    bool Allows(string? senderAddress);

    /// <summary>放行一個寄件者；已經放行時不重複寫入。</summary>
    /// <param name="senderAddress">寄件者位址；不得是空的。</param>
    void Allow(string senderAddress);
}
