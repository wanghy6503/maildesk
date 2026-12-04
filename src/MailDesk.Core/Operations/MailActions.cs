using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Operations;

/// <summary>使用者對討論串的動作。策略依目前的檢視與帳號把它轉成操作。</summary>
public enum MailActionKind
{
    MarkRead,
    MarkUnread,
    Star,
    Unstar,
    Archive,

    /// <summary>移到垃圾桶；在垃圾桶的檢視中是永久刪除。</summary>
    Delete,
    DeletePermanently,
    MarkJunk,
    MarkNotJunk,

    /// <summary>移到目標資料夾。</summary>
    MoveToFolder,

    /// <summary>使用標籤的帳號：加上目標標籤、去掉目前的標籤。</summary>
    MoveToLabel,

    /// <summary>使用標籤的帳號：加上目標標籤（標籤選擇器）。</summary>
    AddLabel,

    /// <summary>使用標籤的帳號：去掉目標標籤（標籤選擇器）。</summary>
    RemoveLabel,

    /// <summary>依目前的檢視轉成封存、刪除、移除星號或去掉標籤。</summary>
    RemoveFromView,

    /// <summary>拖到資料夾窗格的目標資料夾或標籤；依目標轉成其他動作。拖到星號檢視以 <see cref="Star"/> 表示。</summary>
    DropOn,
}

/// <summary>一個動作與它的參數。</summary>
public sealed record MailAction
{
    /// <param name="kind">動作。</param>
    /// <param name="target">移到資料夾、移到標籤、加上或去掉標籤、拖放的目標；其他動作沒有。</param>
    /// <param name="message">逐封的命令只作用在這封郵件；只有標為未讀、加上與移除星號、刪除與永久刪除可以指定。</param>
    /// <exception cref="ArgumentException">目標或郵件與動作不符。</exception>
    public MailAction(MailActionKind kind, FolderId? target = null, MessageId? message = null)
    {
        bool needsTarget = kind is MailActionKind.MoveToFolder or MailActionKind.MoveToLabel
            or MailActionKind.AddLabel or MailActionKind.RemoveLabel or MailActionKind.DropOn;
        if (needsTarget != target.HasValue)
        {
            throw new ArgumentException($"{kind} {(needsTarget ? "needs" : "takes no")} target.", nameof(target));
        }

        bool allowsMessage = kind is MailActionKind.MarkUnread or MailActionKind.Star or MailActionKind.Unstar
            or MailActionKind.Delete or MailActionKind.DeletePermanently;
        if (message.HasValue && !allowsMessage)
        {
            throw new ArgumentException($"{kind} acts on whole threads.", nameof(message));
        }

        Kind = kind;
        Target = target;
        Message = message;
    }

    public MailActionKind Kind { get; }

    public FolderId? Target { get; }

    public MessageId? Message { get; }
}
