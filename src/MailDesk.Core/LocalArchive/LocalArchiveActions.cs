using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;

namespace MailDesk.Core.LocalArchive;

/// <summary>本機封存的一封郵件：它唯一的本機副本所在的資料夾與旗標。</summary>
/// <param name="Id">郵件。</param>
/// <param name="Received">收信時間。</param>
/// <param name="Folder">本機副本所在的資料夾。</param>
/// <param name="Seen">已讀。</param>
/// <param name="Flagged">星號。</param>
public sealed record ArchivedMessageFacts(MessageId Id, DateTimeOffset Received, FolderId Folder, bool Seen, bool Flagged);

/// <summary>作用對象中一個本機封存的討論串與它所有的郵件。</summary>
/// <param name="Id">討論串。</param>
/// <param name="Messages">郵件。</param>
public sealed record ArchivedThreadFacts(ThreadId Id, IReadOnlyList<ArchivedMessageFacts> Messages);

/// <summary>對本機封存一封郵件的一個改變。</summary>
public abstract record ArchiveChange(MessageId Message);

/// <summary>把已讀或星號設為目標值；只列出與目標值不同的郵件，所以原本的值是目標值的相反。</summary>
public sealed record ArchiveFlagChange(MessageId Message, FolderId Folder, MailFlagKind Flag, bool Value) : ArchiveChange(Message);

/// <summary>把本機副本移到同一個本機封存的另一個資料夾。</summary>
public sealed record ArchiveMove(MessageId Message, FolderId From, FolderId To) : ArchiveChange(Message);

/// <summary>永久刪除郵件。</summary>
public sealed record ArchiveDeletion(MessageId Message) : ArchiveChange(Message);

/// <summary>一個動作在本機封存的結果：要做的改變，以及每個討論串屬於改變、沒有需要變更、略過三者之一。</summary>
/// <param name="Changes">改變，依討論串與郵件的順序。</param>
/// <param name="Changed">有改變的討論串。</param>
/// <param name="Unchanged">沒有需要改變的討論串。</param>
/// <param name="Skipped">略過的討論串與原因。</param>
public sealed record ArchivePlan(
    IReadOnlyList<ArchiveChange> Changes,
    IReadOnlyList<ThreadId> Changed,
    IReadOnlyList<ThreadId> Unchanged,
    IReadOnlyList<SkippedThread> Skipped);

/// <summary>
/// 本機封存的動作策略。本機封存沒有伺服器的角色，所以只有已讀、星號、在本機封存的資料夾之間搬移與永久刪除：
/// 刪除一律是永久刪除（介面先確認）、「從這個檢視移除」只在星號檢視中是移除星號；封存、垃圾郵件與標籤不提供。
/// 範圍與有伺服器的帳號相同：標為未讀與加上星號作用在最後一封（資料夾的檢視中優先取該資料夾中的），
/// 搬移與刪除在資料夾的檢視中只作用在該資料夾中的郵件，在星號、所有郵件與搜尋結果中作用在整個討論串。純邏輯。
/// </summary>
public static class LocalArchiveActions
{
    /// <summary>
    /// 動作在本機封存、目前的檢視中實際執行的動作；不適用而會被略過時為 <see langword="null"/>。介面以它決定是否要確認永久刪除。
    /// </summary>
    public static MailActionKind? ResolveKind(MailAction action, MailboxView view, AccountFacts account)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(account);
        return MailViewPlacements.Of(view, account) is { } placement ? Resolve(action, placement, account).Kind : null;
    }

    /// <summary>
    /// 本機封存的討論串在這個動作下要做的改變。
    /// </summary>
    /// <param name="action">動作。</param>
    /// <param name="view">目前的檢視。</param>
    /// <param name="threads">作用對象中本機封存的討論串，依清單順序。</param>
    /// <param name="account">本機封存帳號的事實（資料夾）。</param>
    public static ArchivePlan Plan(MailAction action, MailboxView view, IReadOnlyList<ArchivedThreadFacts> threads, AccountFacts account)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(threads);
        ArgumentNullException.ThrowIfNull(account);

        var changes = new List<ArchiveChange>();
        var changed = new List<ThreadId>();
        var unchanged = new List<ThreadId>();
        var skipped = new List<SkippedThread>();
        MailViewPlacement? placement = MailViewPlacements.Of(view, account);
        (MailActionKind? kind, FolderId? target, SkipReason? skip) = placement is { } known
            ? Resolve(action, known, account)
            : (null, null, SkipReason.OtherAccount);
        foreach (ArchivedThreadFacts thread in threads)
        {
            if (skip is { } reason)
            {
                skipped.Add(new SkippedThread(thread.Id, reason));
                continue;
            }

            int before = changes.Count;
            Plan(kind!.Value, target, action.Message, view, placement!.Value, thread, changes);
            (changes.Count > before ? changed : unchanged).Add(thread.Id);
        }

        return new ArchivePlan(changes, changed, unchanged, skipped);
    }

    private static (MailActionKind? Kind, FolderId? Target, SkipReason? Skip) Resolve(MailAction action, MailViewPlacement placement, AccountFacts account)
    {
        switch (action.Kind)
        {
            case MailActionKind.MarkRead or MailActionKind.MarkUnread or MailActionKind.Star or MailActionKind.Unstar:
                return (action.Kind, null, null);
            case MailActionKind.Delete or MailActionKind.DeletePermanently:
                return (MailActionKind.DeletePermanently, null, null);
            case MailActionKind.MoveToFolder or MailActionKind.DropOn:
                return account.Find(action.Target!.Value) is { IsLabel: false } destination
                    ? (MailActionKind.MoveToFolder, destination.Id, null)
                    : (null, null, SkipReason.OtherAccount);
            case MailActionKind.RemoveFromView:
                return placement == MailViewPlacement.Starred ? (MailActionKind.Unstar, null, null) : (null, null, SkipReason.NotApplicableInView);
            case MailActionKind.Archive:
                return (null, null, SkipReason.NoArchiveFolder);
            case MailActionKind.MarkJunk:
                return (null, null, SkipReason.NoJunkFolder);
            case MailActionKind.MoveToLabel or MailActionKind.AddLabel or MailActionKind.RemoveLabel:
                return (null, null, SkipReason.LabelsNotSupported);
            default:
                // 不是垃圾郵件、已回覆與已轉寄都需要伺服器上的狀態
                return (null, null, SkipReason.NotApplicableInView);
        }
    }

    private static void Plan(
        MailActionKind kind,
        FolderId? target,
        MessageId? named,
        MailboxView view,
        MailViewPlacement placement,
        ArchivedThreadFacts thread,
        List<ArchiveChange> changes)
    {
        IEnumerable<ArchivedMessageFacts> scope = named is { } id ? thread.Messages.Where(message => message.Id == id) : thread.Messages;
        FolderId? collection = placement == MailViewPlacement.GeneralFolder ? view.Folder : null;
        switch (kind)
        {
            case MailActionKind.MarkRead:
                changes.AddRange(thread.Messages.Where(message => !message.Seen).Select(message => new ArchiveFlagChange(message.Id, message.Folder, MailFlagKind.Seen, true)));
                break;
            case MailActionKind.MarkUnread:
                if (Chosen(thread, named, collection) is { Seen: true } read)
                {
                    changes.Add(new ArchiveFlagChange(read.Id, read.Folder, MailFlagKind.Seen, false));
                }

                break;
            case MailActionKind.Star:
                if (Chosen(thread, named, collection) is { } chosen && !scope.Any(message => message.Flagged))
                {
                    changes.Add(new ArchiveFlagChange(chosen.Id, chosen.Folder, MailFlagKind.Flagged, true));
                }

                break;
            case MailActionKind.Unstar:
                changes.AddRange(scope.Where(message => message.Flagged).Select(message => new ArchiveFlagChange(message.Id, message.Folder, MailFlagKind.Flagged, false)));
                break;
            case MailActionKind.MoveToFolder:
                changes.AddRange(InSourceScope(scope, collection)
                    .Where(message => message.Folder != target)
                    .Select(message => new ArchiveMove(message.Id, message.Folder, target!.Value)));
                break;
            default:
                changes.AddRange(InSourceScope(scope, collection).Select(message => new ArchiveDeletion(message.Id)));
                break;
        }
    }

    /// <summary>搬移與刪除的來源範圍：資料夾的檢視中只有該資料夾中的郵件，其他檢視是整個討論串。</summary>
    private static IEnumerable<ArchivedMessageFacts> InSourceScope(IEnumerable<ArchivedMessageFacts> scope, FolderId? collection) =>
        collection is { } folder ? scope.Where(message => message.Folder == folder) : scope;

    /// <summary>標為未讀與加上星號作用的郵件：指定的那一封，否則是最後一封（資料夾的檢視中優先取該資料夾中的）。</summary>
    private static ArchivedMessageFacts? Chosen(ArchivedThreadFacts thread, MessageId? named, FolderId? collection)
    {
        if (named is { } id)
        {
            return thread.Messages.FirstOrDefault(message => message.Id == id);
        }

        IEnumerable<ArchivedMessageFacts> candidates = thread.Messages;
        if (collection is { } folder && thread.Messages.Any(message => message.Folder == folder))
        {
            candidates = thread.Messages.Where(message => message.Folder == folder);
        }

        return candidates.OrderBy(message => message.Received).ThenBy(message => message.Id.Value).LastOrDefault();
    }
}
