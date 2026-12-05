using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;

namespace MailDesk.Core.Tests.Operations;

/// <summary>
/// 策略測試共用的事實：兩個帳號（一個以資料夾分類、一個使用標籤）、它們的集合，
/// 以及把計畫寫成一行文字的描述，讓策略表的每一列期望值直接讀得出來。
/// </summary>
/// <remarks>
/// 描述的格式是「意圖 @資料夾 來源 目標…」，意圖以 <c>seen+</c>、<c>star-</c>、<c>answered+</c>、<c>forwarded+</c>、<c>label+:名稱</c>、
/// <c>move&gt;名稱</c>、<c>expunge</c> 表示；來源是 <c>e</c> 加世代、<c>j</c> 加日誌中的搬移、
/// <c>p</c> 加同一個計畫中的搬移；目標是 <c>m</c> 加郵件、副本、原本的值（<c>+</c> 已有、<c>-</c> 沒有），
/// 搬移記錄原本的標籤時再加上方括號。沒有產生操作時是 <c>unchanged</c>，略過時是 <c>skip</c> 加原因。
/// 每個資料夾的世代各不相同，所以描述也固定了操作帶的是哪一個世代。
/// </remarks>
internal static class MailActionFacts
{
    public static readonly AccountId Folders = new(1);
    public static readonly AccountId Labels = new(2);

    public static readonly FolderId Inbox = new(10);
    public static readonly FolderId Archive = new(11);
    public static readonly FolderId Trash = new(12);
    public static readonly FolderId Junk = new(13);
    public static readonly FolderId Sent = new(14);
    public static readonly FolderId Drafts = new(15);
    public static readonly FolderId Work = new(16);
    public static readonly FolderId Other = new(17);

    public static readonly FolderId AllMail = new(20);
    public static readonly FolderId GmailTrash = new(21);
    public static readonly FolderId GmailJunk = new(22);
    public static readonly FolderId GmailInbox = new(23);
    public static readonly FolderId GmailSent = new(24);
    public static readonly FolderId GmailDrafts = new(25);
    public static readonly FolderId News = new(26);
    public static readonly FolderId Travel = new(27);

    private static readonly DateTimeOffset Origin = new(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(8));

    private static readonly Dictionary<FolderId, string> Names = new()
    {
        [Inbox] = "Inbox",
        [Archive] = "Archive",
        [Trash] = "Trash",
        [Junk] = "Junk",
        [Sent] = "Sent",
        [Drafts] = "Drafts",
        [Work] = "Work",
        [Other] = "Other",
        [AllMail] = "AllMail",
        [GmailTrash] = "GTrash",
        [GmailJunk] = "GJunk",
        [GmailInbox] = "GInbox",
        [GmailSent] = "GSent",
        [GmailDrafts] = "GDrafts",
        [News] = "News",
        [Travel] = "Travel",
    };

    /// <summary>每個資料夾一個固定而且互不相同的世代。</summary>
    public static uint Epoch(FolderId folder) => (uint)(folder.Value - 9);

    // ── 帳號 ────────────────────────────────────────────────────────────

    /// <summary>以資料夾分類的帳號；可以指定缺少哪些角色，測試略過的原因。</summary>
    public static AccountFacts FolderAccount(params FolderRole[] missing) => FolderAccount(canOperate: true, missing);

    public static AccountFacts FolderAccount(bool canOperate, params FolderRole[] missing) =>
        new(Folders, usesLabels: false, canOperate, [.. Collections(missing,
            (Inbox, FolderRole.Inbox, false),
            (Archive, FolderRole.Archive, false),
            (Trash, FolderRole.Trash, false),
            (Junk, FolderRole.Junk, false),
            (Sent, FolderRole.Sent, false),
            (Drafts, FolderRole.Drafts, false),
            (Work, FolderRole.General, false),
            (Other, FolderRole.General, false))]);

    /// <summary>使用標籤的帳號：所有郵件是角色為封存的資料夾，收件匣、寄件備份與草稿是有角色的標籤。</summary>
    public static AccountFacts LabelAccount(params FolderRole[] missing) => LabelAccount(canOperate: true, missing);

    public static AccountFacts LabelAccount(bool canOperate, params FolderRole[] missing) =>
        new(Labels, usesLabels: true, canOperate, [.. Collections(missing,
            (AllMail, FolderRole.Archive, false),
            (GmailTrash, FolderRole.Trash, false),
            (GmailJunk, FolderRole.Junk, false),
            (GmailInbox, FolderRole.Inbox, true),
            (GmailSent, FolderRole.Sent, true),
            (GmailDrafts, FolderRole.Drafts, true),
            (News, FolderRole.General, true),
            (Travel, FolderRole.General, true))]);

    public static IReadOnlyDictionary<AccountId, AccountFacts> WithAccounts(params AccountFacts[] accounts) =>
        accounts.ToDictionary(account => account.Id);

    public static IReadOnlyDictionary<AccountId, AccountFacts> Both { get; } = WithAccounts(FolderAccount(), LabelAccount());

    private static IEnumerable<CollectionFacts> Collections(
        FolderRole[] missing,
        params (FolderId Id, FolderRole Role, bool IsLabel)[] all) =>
        all.Where(collection => collection.Role == FolderRole.General || !missing.Contains(collection.Role))
            .Select(collection => new CollectionFacts(collection.Id, collection.Role, collection.IsLabel));

    // ── 檢視 ────────────────────────────────────────────────────────────

    public static MailboxView UnifiedInbox { get; } = new(MailboxViewKind.UnifiedInbox);

    public static MailboxView StarredView { get; } = new(MailboxViewKind.Starred);

    public static MailboxView AllMailView { get; } = new(MailboxViewKind.AllMail);

    public static MailboxView SentView { get; } = new(MailboxViewKind.Sent);

    public static MailboxView DraftsView { get; } = new(MailboxViewKind.Drafts);

    public static MailboxView SearchResults { get; } = new(MailboxViewKind.UnifiedInbox) { SearchText = "quarterly" };

    public static MailboxView FolderView(FolderId folder) => new(MailboxViewKind.Folder, Folders, folder);

    public static MailboxView LabelView(FolderId label) => new(MailboxViewKind.Label, Labels, label);

    /// <summary>使用標籤的帳號的所有郵件是資料夾，不是標籤。</summary>
    public static MailboxView AllMailFolderView { get; } = new(MailboxViewKind.Folder, Labels, AllMail);

    public static MailboxView GmailFolderView(FolderId folder) => new(MailboxViewKind.Folder, Labels, folder);

    // ── 事實 ────────────────────────────────────────────────────────────

    public static CopyFacts Copy(FolderId folder, uint uid, bool seen = true, bool flagged = false, bool answered = false, bool forwarded = false) =>
        new(new ConfirmedCopy(folder, Epoch(folder), uid), folder, seen, flagged) { Answered = answered, Forwarded = forwarded };

    /// <summary>日誌中一個搬移已經在目的地產生、還沒有繫結的副本。</summary>
    public static CopyFacts Pending(long operation, FolderId folder, bool seen = true, bool flagged = false) =>
        new(new PendingCopy(operation), folder, seen, flagged);

    public static MessageFacts Message(long id, int minutes, IReadOnlyList<CopyFacts> copies, IReadOnlyList<FolderId>? labels = null, bool draft = false) =>
        new(new MessageId(id), Origin.AddMinutes(minutes), draft, copies, labels ?? []);

    public static ThreadFacts Thread(long id, AccountId account, params MessageFacts[] messages) =>
        new(new ThreadId(id), account, messages);

    // ── 執行與描述 ──────────────────────────────────────────────────────

    public static OperationPlan Plan(MailAction action, MailboxView view, ThreadFacts thread) =>
        Plan(action, view, [thread], Both);

    public static OperationPlan Plan(
        MailAction action,
        MailboxView view,
        IReadOnlyList<ThreadFacts> threads,
        IReadOnlyDictionary<AccountId, AccountFacts> accounts) =>
        new MailActionPlanner().Plan(action, view, threads, accounts);

    /// <summary>單一討論串的計畫：產生的操作，或沒有需要變更、略過的原因。</summary>
    public static string Describe(OperationPlan plan)
    {
        if (plan.Skipped.Count > 0)
        {
            return "skip " + string.Join(",", plan.Skipped.Select(skipped => skipped.Reason));
        }

        return plan.Operations.Count == 0 ? "unchanged" : string.Join(" | ", plan.Operations.Select(Describe));
    }

    public static string Describe(PlannedOperation operation)
    {
        string intent = operation.Intent switch
        {
            SetFlagIntent flag => FlagName(flag.Flag) + Sign(flag.Value),
            SetLabelIntent label => $"label{Sign(label.Value)}:{Name(label.Label)}",
            MoveIntent move => $"move>{Name(move.Destination)}",
            ExpungeIntent => "expunge",
            EmptyFolderIntent empty => $"empty:{empty.ThroughUid}",
            _ => "?",
        };

        string source = operation.DependsOn switch
        {
            PendingCopy pending => $"j{pending.Operation}",
            PlannedCopy planned => $"p{planned.Operation}",
            _ => $"e{operation.Epoch}",
        };

        return $"{intent} @{Name(operation.Folder)} {source} {string.Join(' ', operation.Targets.Select(Describe))}";
    }

    private static string Describe(OperationTarget target)
    {
        string copy = target.Copy switch
        {
            ConfirmedCopy confirmed => $"u{confirmed.Uid}",
            PendingCopy pending => $"j{pending.Operation}",
            PlannedCopy planned => $"p{planned.Operation}",
            _ => "?",
        };

        string previous = target.Previous is bool value ? Sign(value) : string.Empty;
        string labels = target.PreviousLabels is null ? string.Empty : $"[{string.Join(',', target.PreviousLabels.Select(Name))}]";
        return $"m{target.Message.Value}{copy}{previous}{labels}";
    }

    private static string FlagName(MailFlagKind flag) => flag switch
    {
        MailFlagKind.Seen => "seen",
        MailFlagKind.Flagged => "star",
        MailFlagKind.Answered => "answered",
        MailFlagKind.Forwarded => "forwarded",
        _ => "?",
    };

    private static string Sign(bool value) => value ? "+" : "-";

    private static string Name(FolderId folder) =>
        Names.TryGetValue(folder, out string? name) ? name : folder.Value.ToString(CultureInfo.InvariantCulture);
}
