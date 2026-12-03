using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Storage;

/// <summary>集合的變更種類。</summary>
public enum FolderChangeKind
{
    /// <summary>只有討論串數或未讀討論串數改變。</summary>
    Counts,

    /// <summary>新增、刪除、改名或改變角色：依角色解析集合的檢視要重新解析。</summary>
    Structure,
}

/// <summary>一個資料夾、標籤或檢視集合的變更。</summary>
public readonly record struct FolderChange(FolderId Folder, AccountId Account, FolderChangeKind Kind);

/// <summary>
/// 一個討論串的變更，帶有它在交易前後所屬的集合。查詢的集合與前後任一方有交集時，這個變更與查詢相關：
/// 討論串可能進入、離開，或在查詢的集合中改變了內容或順序。
/// </summary>
/// <param name="Thread">討論串。</param>
/// <param name="Account">所屬帳號。</param>
/// <param name="Before">交易開始前所屬的集合；新的討論串是空集合。</param>
/// <param name="After">交易提交後所屬的集合；被刪除或沒有存在的郵件時是空集合。</param>
public sealed record ThreadChange(ThreadId Thread, AccountId Account, IReadOnlySet<FolderId> Before, IReadOnlySet<FolderId> After);

/// <summary>一封郵件的內容、旗標或副本改變。</summary>
public readonly record struct MessageChange(MessageId Message, ThreadId Thread, AccountId Account);

/// <summary>
/// 一次提交之後發布的變更摘要。序號依提交順序遞增；收到序號 N 的變更集之後才開始的讀取，
/// 一定看得到第 N 次提交的結果。
/// </summary>
/// <param name="Sequence">發布的序號，從 1 開始、每次加一。</param>
/// <param name="Origin">寫入的來源。</param>
/// <param name="Accounts">新增、刪除或改變的帳號。</param>
/// <param name="Folders">改變的集合。</param>
/// <param name="Threads">改變的討論串。</param>
/// <param name="Messages">改變的郵件。</param>
public sealed record ChangeSet(
    long Sequence,
    ChangeOrigin Origin,
    IReadOnlyCollection<AccountId> Accounts,
    IReadOnlyCollection<FolderChange> Folders,
    IReadOnlyCollection<ThreadChange> Threads,
    IReadOnlyCollection<MessageChange> Messages);

/// <summary>
/// 在一個交易中累積變更。同一個實體被記錄多次時合併為一筆：
/// 集合的結構變更涵蓋計數變更；討論串保留第一次記錄的「之前」與最後一次記錄的「之後」。
/// </summary>
public sealed class ChangeSetBuilder
{
    private readonly HashSet<AccountId> _accounts = [];
    private readonly Dictionary<FolderId, FolderChange> _folders = [];
    private readonly Dictionary<ThreadId, ThreadChange> _threads = [];
    private readonly Dictionary<MessageId, MessageChange> _messages = [];

    /// <summary>沒有記錄任何變更。</summary>
    public bool IsEmpty => _accounts.Count == 0 && _folders.Count == 0 && _threads.Count == 0 && _messages.Count == 0;

    public void AccountChanged(AccountId account) => _accounts.Add(account);

    public void FolderChanged(FolderId folder, AccountId account, FolderChangeKind kind)
    {
        if (_folders.TryGetValue(folder, out FolderChange existing) && existing.Kind == FolderChangeKind.Structure)
        {
            return;
        }

        _folders[folder] = new FolderChange(folder, account, kind);
    }

    /// <param name="thread">討論串。</param>
    /// <param name="account">所屬帳號。</param>
    /// <param name="before">記錄這次變動之前所屬的集合。</param>
    /// <param name="after">這次變動之後所屬的集合。</param>
    public void ThreadChanged(ThreadId thread, AccountId account, IReadOnlySet<FolderId> before, IReadOnlySet<FolderId> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        IReadOnlySet<FolderId> first = _threads.TryGetValue(thread, out ThreadChange? existing) ? existing.Before : before;
        _threads[thread] = new ThreadChange(thread, account, first, after);
    }

    public void MessageChanged(MessageId message, ThreadId thread, AccountId account) =>
        _messages[message] = new MessageChange(message, thread, account);

    /// <summary>以累積的變更建立變更集。</summary>
    public ChangeSet Build(long sequence, ChangeOrigin origin) =>
        new(sequence, origin, [.. _accounts], [.. _folders.Values], [.. _threads.Values], [.. _messages.Values]);
}
