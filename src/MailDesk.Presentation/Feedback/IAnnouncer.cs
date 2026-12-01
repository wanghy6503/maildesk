namespace MailDesk.Presentation.Feedback;

/// <summary>
/// 把一段文字交給螢幕助讀程式朗讀一次，由介面層實作。回饋服務只在規則要求朗讀的時刻呼叫它：
/// 短暫通知與通知列的新項目出現時，以及倒數開始時；倒數的每秒更新不朗讀。
/// </summary>
public interface IAnnouncer
{
    void Announce(string text);
}
