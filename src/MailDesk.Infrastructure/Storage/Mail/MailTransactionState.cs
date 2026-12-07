using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Storage.Mail;

/// <summary>
/// 一個寫入交易中郵件儲存的狀態：被動到、提交前要重算的郵件與討論串，以及這個交易內的快取。
/// </summary>
internal sealed class MailTransactionState
{
    /// <summary>旗標與孤兒狀態要重算的郵件。</summary>
    public HashSet<long> Messages { get; } = [];

    /// <summary>彙總與成員關係要整列重算的討論串。</summary>
    public HashSet<long> Threads { get; } = [];

    public Dictionary<long, AccountFacts> Accounts { get; } = [];

    public Dictionary<long, AccountViews> Views { get; } = [];

    /// <summary>這個交易的現在時間（Unix 毫秒），郵件儲存第一次處理這個交易時決定。</summary>
    public long? Now { get; set; }
}

/// <summary>重算需要的帳號資料。</summary>
/// <param name="Address">帳號本身的位址，比較不分大小寫。</param>
/// <param name="UsesLabels">帳號使用標籤。</param>
/// <param name="IsLocalArchive">帳號是本機封存：同步取得的集合、郵件與副本都不能寫入它。</param>
internal sealed record AccountFacts(string Address, bool UsesLabels, bool IsLocalArchive = false);

/// <summary>帳號的兩個檢視集合。</summary>
internal readonly record struct AccountViews(long Starred, long AllMail);

/// <summary>
/// 這個交易中新增、新到達、內文改變與刪除的郵件，供同一交易中的其他參與者（例如全文索引、規則）使用。
/// 以 <c>transaction.State&lt;MailWriteLog&gt;()</c> 取得；與參與者的登錄順序無關，寫入方法執行時就已記錄。
/// </summary>
public sealed class MailWriteLog
{
    private readonly HashSet<MessageId> _created = [];
    private readonly HashSet<MessageId> _bodyWritten = [];
    private readonly HashSet<MessageId> _deleted = [];
    private readonly HashSet<MessageId> _arrived = [];

    /// <summary>這個交易建立的郵件。</summary>
    public IReadOnlySet<MessageId> Created => _created;

    /// <summary>
    /// 這個交易建立的郵件中，由同步的新郵件步驟在初次同步已完成的資料夾寫入的（新到達的郵件，規則只套用於它們）。
    /// 回補、核對、搜尋補抓、繫結時已存在的郵件與本機草稿都不在其中。是 <see cref="Created"/> 的子集合。
    /// </summary>
    public IReadOnlySet<MessageId> Arrived => _arrived;

    /// <summary>寫入了內文部分內容的郵件（不含之後在同一交易中被刪除的）。</summary>
    public IReadOnlySet<MessageId> BodyWritten => _bodyWritten;

    /// <summary>被清除或隨帳號刪除的郵件。</summary>
    public IReadOnlySet<MessageId> Deleted => _deleted;

    internal void MessageCreated(long message) => _created.Add(new MessageId(message));

    internal void BodyContentWritten(long message) => _bodyWritten.Add(new MessageId(message));

    /// <summary>同步的寫入記下這個交易建立的郵件是新到達的；不是這個交易建立的郵件不記。</summary>
    internal void MessageArrived(MessageId message)
    {
        if (_created.Contains(message))
        {
            _arrived.Add(message);
        }
    }

    internal void MessageDeleted(long message)
    {
        var id = new MessageId(message);
        _created.Remove(id);
        _bodyWritten.Remove(id);
        _arrived.Remove(id);
        _deleted.Add(id);
    }
}
