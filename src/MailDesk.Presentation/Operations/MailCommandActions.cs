using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Operations;

/// <summary>命令與它執行的動作之間的對應。可用性與執行都以它決定命令代表哪一個動作。</summary>
public static class MailCommandActions
{
    /// <summary>
    /// 命令代表的動作；不是郵件操作的命令為 <see langword="null"/>。
    /// 切換類的命令（星號、已讀或未讀）在這裡是其中一個方向，實際的目標值由執行時依作用對象決定。
    /// </summary>
    public static MailActionKind? Of(string commandId) => commandId switch
    {
        CommandIds.Archive => MailActionKind.Archive,
        CommandIds.Delete or CommandIds.MessageDelete => MailActionKind.Delete,
        CommandIds.DeletePermanently => MailActionKind.DeletePermanently,
        CommandIds.MarkRead => MailActionKind.MarkRead,
        CommandIds.MarkUnread or CommandIds.MessageMarkUnread => MailActionKind.MarkUnread,
        CommandIds.ToggleStar or CommandIds.MessageToggleStar => MailActionKind.Star,
        CommandIds.MarkJunk => MailActionKind.MarkJunk,
        CommandIds.MarkNotJunk => MailActionKind.MarkNotJunk,
        CommandIds.RemoveFromView => MailActionKind.RemoveFromView,

        // 兩個選擇器的可用性與它們會送出的動作相同：移動要單一帳號，標籤還要帳號使用標籤
        CommandIds.Move => MailActionKind.MoveToFolder,
        CommandIds.Label => MailActionKind.AddLabel,
        _ => null,
    };

    /// <summary>作用對象中的討論串，依清單順序；單一郵件的作用對象是它所屬的討論串。</summary>
    /// <exception cref="ArgumentException">作用對象中有既不是討論串也不是單一郵件的項目。</exception>
    public static IReadOnlyList<ThreadId> ThreadsOf(CommandTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return [.. target.Items.Select(item => item switch
        {
            ThreadId thread => thread,
            MessageTarget message => message.Thread,
            _ => throw new ArgumentException("A mail command acts on conversations or on a single message.", nameof(target)),
        })];
    }
}
