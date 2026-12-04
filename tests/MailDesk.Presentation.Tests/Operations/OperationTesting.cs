using System.Resources;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Operations;

/// <summary>
/// 操作介面的測試共用的事實：一個以資料夾分類的帳號、一個使用標籤的帳號，以及它們的集合與檢視。
/// </summary>
internal static class Ops
{
    public static readonly AccountId Work = new(1);
    public static readonly AccountId Personal = new(2);

    public static readonly FolderId Inbox = new(10);
    public static readonly FolderId Archive = new(11);
    public static readonly FolderId Trash = new(12);
    public static readonly FolderId Junk = new(13);
    public static readonly FolderId Sent = new(14);
    public static readonly FolderId Drafts = new(15);
    public static readonly FolderId Projects = new(16);
    public static readonly FolderId Receipts = new(17);

    public static readonly FolderId AllMail = new(20);
    public static readonly FolderId LabelInbox = new(21);
    public static readonly FolderId LabelTrash = new(22);
    public static readonly FolderId LabelJunk = new(23);
    public static readonly FolderId LabelSent = new(24);
    public static readonly FolderId LabelDrafts = new(25);
    public static readonly FolderId Travel = new(26);
    public static readonly FolderId News = new(27);

    /// <summary>命令的資源檔是內部型別，測試以它的名稱取得同一份資源。</summary>
    public static StringTable CommandText { get; } =
        new(new ResourceManager("MailDesk.Presentation.Commands.CommandStrings", typeof(CommandRegistry).Assembly));

    public static ThreadId T(long id) => new(id);

    public static List<ThreadId> Ids(params long[] ids) => [.. ids.Select(id => new ThreadId(id))];

    /// <summary>以資料夾分類的帳號。</summary>
    public static AccountFacts FolderAccount(bool canOperate = true) => new(
        Work,
        usesLabels: false,
        canOperate,
        [
            new CollectionFacts(Inbox, FolderRole.Inbox, IsLabel: false),
            new CollectionFacts(Archive, FolderRole.Archive, IsLabel: false),
            new CollectionFacts(Trash, FolderRole.Trash, IsLabel: false),
            new CollectionFacts(Junk, FolderRole.Junk, IsLabel: false),
            new CollectionFacts(Sent, FolderRole.Sent, IsLabel: false),
            new CollectionFacts(Drafts, FolderRole.Drafts, IsLabel: false),
            new CollectionFacts(Projects, FolderRole.General, IsLabel: false),
            new CollectionFacts(Receipts, FolderRole.General, IsLabel: false),
        ]);

    /// <summary>使用標籤的帳號：所有郵件是角色為封存的資料夾，收件匣、寄件備份與草稿是有角色的標籤。</summary>
    public static AccountFacts LabelAccount(bool canOperate = true) => new(
        Personal,
        usesLabels: true,
        canOperate,
        [
            new CollectionFacts(AllMail, FolderRole.Archive, IsLabel: false),
            new CollectionFacts(LabelTrash, FolderRole.Trash, IsLabel: false),
            new CollectionFacts(LabelJunk, FolderRole.Junk, IsLabel: false),
            new CollectionFacts(LabelInbox, FolderRole.Inbox, IsLabel: true),
            new CollectionFacts(LabelSent, FolderRole.Sent, IsLabel: true),
            new CollectionFacts(LabelDrafts, FolderRole.Drafts, IsLabel: true),
            new CollectionFacts(Travel, FolderRole.General, IsLabel: true),
            new CollectionFacts(News, FolderRole.General, IsLabel: true),
        ]);

    /// <summary>帳號在資料夾窗格中的集合，依顯示順序；選擇器從這裡列出目的地。</summary>
    public static IReadOnlyList<MailFolder> CollectionsOf(AccountId account) => account == Personal
        ?
        [
            Folder(AllMail, "所有郵件", FolderRole.Archive),
            Folder(LabelInbox, "收件匣", FolderRole.Inbox, isLabel: true),
            Folder(LabelSent, "寄件備份", FolderRole.Sent, isLabel: true),
            Folder(LabelDrafts, "草稿", FolderRole.Drafts, isLabel: true),
            Folder(LabelJunk, "垃圾郵件", FolderRole.Junk),
            Folder(LabelTrash, "垃圾桶", FolderRole.Trash),
            Folder(Travel, "旅行", FolderRole.General, isLabel: true, children:
            [
                Folder(News, "新聞", FolderRole.General, isLabel: true),
            ]),
        ]
        :
        [
            Folder(Inbox, "收件匣", FolderRole.Inbox),
            Folder(Archive, "封存", FolderRole.Archive),
            Folder(Sent, "寄件備份", FolderRole.Sent),
            Folder(Drafts, "草稿", FolderRole.Drafts),
            Folder(Junk, "垃圾郵件", FolderRole.Junk),
            Folder(Trash, "垃圾桶", FolderRole.Trash),
            Folder(Projects, "專案", FolderRole.General, children:
            [
                Folder(Receipts, "收據", FolderRole.General),
            ]),
        ];

    public static MailFolder Folder(
        FolderId id,
        string name,
        FolderRole role = FolderRole.General,
        bool isLabel = false,
        IReadOnlyList<MailFolder>? children = null) =>
        new(id, name, role, isLabel, default, children ?? []);

    /// <summary>資料夾窗格看到的帳號與它們的集合。</summary>
    public static MailboxDirectory DirectoryOf(params AccountId[] accounts) => new(
        [.. accounts.Select(id => new AccountFolders(id == Personal ? Mail.PersonalAccount : Mail.WorkAccount, CollectionsOf(id)))],
        new Dictionary<MailboxViewKind, FolderCounts>());

    public static MailboxView Unified { get; } = new(MailboxViewKind.UnifiedInbox);

    public static MailboxView FolderView(FolderId folder) => new(MailboxViewKind.Folder, Work, folder);

    public static MailboxView LabelFolderView(FolderId folder) => new(MailboxViewKind.Folder, Personal, folder);

    public static MailboxView LabelView(FolderId label) => new(MailboxViewKind.Label, Personal, label);
}

/// <summary>由測試決定每個討論串屬於哪個帳號、每個帳號有哪些集合的事實。</summary>
internal sealed class FakeOperationFacts : IMailOperationFacts
{
    private readonly Dictionary<AccountId, AccountFacts> _accounts = [];
    private readonly Dictionary<ThreadId, AccountId> _owners = [];

    public AccountFacts? Account(AccountId account) => _accounts.GetValueOrDefault(account);

    public AccountId? AccountOf(ThreadId thread) => _owners.TryGetValue(thread, out AccountId account) ? account : null;

    public IReadOnlyList<MailFolder> Collections(AccountId account) =>
        _accounts.ContainsKey(account) ? Ops.CollectionsOf(account) : [];

    /// <summary>登記一個帳號，並讓這些編號的討論串屬於它。</summary>
    public FakeOperationFacts With(AccountFacts account, params long[] threads)
    {
        _accounts[account.Id] = account;
        foreach (long thread in threads)
        {
            _owners[new ThreadId(thread)] = account.Id;
        }

        return this;
    }
}

/// <summary>由測試決定結果的復原堆疊；記錄每一次的加入與復原。</summary>
internal sealed class FakeUndoHistory : IUndoHistory
{
    private readonly List<UndoEntry> _entries = [];

    public event EventHandler? Changed;

    public bool CanUndo => _entries.Count > 0;

    public List<(MailActionKind Requested, OperationOutcome Outcome)> Pushed { get; } = [];

    /// <summary>被要求復原的批次；<see langword="null"/> 代表最上面的項目（<c>edit.undo</c>）。</summary>
    public List<long?> Undone { get; } = [];

    /// <summary>復原的結果；沒有指定時依堆疊最上面的項目產生沒有遺漏的結果。</summary>
    public UndoOutcome? Result { get; set; }

    /// <summary>復原時擲出的例外；沒有指定時不失敗。</summary>
    public Exception? Failure { get; set; }

    public UndoEntry? Push(MailActionKind requested, OperationOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        Pushed.Add((requested, outcome));
        if (outcome is not { CanUndo: true, Batch: { } batch })
        {
            return null;
        }

        var entry = new UndoEntry(batch, outcome.Action ?? requested, outcome.Changed.Count);
        _entries.Add(entry);
        Changed?.Invoke(this, EventArgs.Empty);
        return entry;
    }

    public ValueTask<UndoOutcome?> UndoLatestAsync(CancellationToken cancellationToken)
    {
        Undone.Add(null);
        return Take(_entries.Count > 0 ? _entries[^1] : null);
    }

    public ValueTask<UndoOutcome?> UndoAsync(long batch, CancellationToken cancellationToken)
    {
        Undone.Add(batch);
        return Take(_entries.Find(entry => entry.Batch == batch));
    }

    /// <summary>像帳號被移除那樣在背景執行緒上改變堆疊。</summary>
    public void Clear()
    {
        _entries.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private ValueTask<UndoOutcome?> Take(UndoEntry? entry)
    {
        if (Failure is { } failure)
        {
            return ValueTask.FromException<UndoOutcome?>(failure);
        }

        if (entry is null)
        {
            return ValueTask.FromResult<UndoOutcome?>(null);
        }

        _entries.Remove(entry);
        Changed?.Invoke(this, EventArgs.Empty);
        return ValueTask.FromResult<UndoOutcome?>(Result ?? new UndoOutcome(entry, NotRestored: 0));
    }
}

/// <summary>
/// 把額外的可用性接到真正的 <see cref="MailCommandAvailability"/> 的工作脈絡；
/// 作用對象由呼叫端直接指定，所以這裡不解析。
/// </summary>
internal sealed class DirectCommandContext(MailCommandAvailability availability) : ICommandContext
{
    public MailAccountState AccountState { get; set; } = MailAccountState.Operable;

    public CommandTarget? Target { get; set; }

    public CommandTarget? GetTarget(CommandTargetKind kind) => Target?.Kind == kind ? Target : null;

    public string? FindUnavailableReason(string commandId, CommandTarget? target) =>
        availability.FindUnavailableReason(commandId, target);
}

/// <summary>由測試決定每個標籤被幾個作用對象帶有。</summary>
internal sealed class FakeThreadLabels : IThreadLabels
{
    public Dictionary<FolderId, int> Counts { get; } = [];

    public List<IReadOnlyList<ThreadId>> Requests { get; } = [];

    public ValueTask<IReadOnlyDictionary<FolderId, int>> CountAsync(IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken)
    {
        Requests.Add(threads);
        return ValueTask.FromResult<IReadOnlyDictionary<FolderId, int>>(new Dictionary<FolderId, int>(Counts));
    }

    public FakeThreadLabels With(FolderId label, int carrying)
    {
        Counts[label] = carrying;
        return this;
    }
}

/// <summary>記錄每一次請求、由測試決定結果的操作入口。</summary>
internal sealed class FakeMailOperations : IMailOperations
{
    private long _batch;

    public List<(MailAction Action, MailboxView View, IReadOnlyList<ThreadId> Threads, OperationSource Source)> Calls { get; } = [];

    /// <summary>每一次請求的結果；沒有指定時全部的討論串都有變更而且可以復原。</summary>
    public Func<MailAction, IReadOnlyList<ThreadId>, OperationOutcome>? Result { get; set; }

    /// <summary>執行時擲出的例外；沒有指定時不失敗。</summary>
    public Exception? Failure { get; set; }

    public (MailAction Action, MailboxView View, IReadOnlyList<ThreadId> Threads, OperationSource Source) Last => Calls[^1];

    public ValueTask<OperationOutcome> PerformAsync(
        MailAction action,
        MailboxView view,
        IReadOnlyList<ThreadId> threads,
        OperationSource source,
        CancellationToken cancellationToken)
    {
        Calls.Add((action, view, threads, source));
        return Failure is { } failure
            ? ValueTask.FromException<OperationOutcome>(failure)
            : ValueTask.FromResult(Result?.Invoke(action, threads) ?? Changed(action, threads, ++_batch));
    }

    /// <summary>全部改變、可以復原的結果。</summary>
    public static OperationOutcome Changed(MailAction action, IReadOnlyList<ThreadId> threads, long batch = 1) =>
        new(batch, [.. threads], [], [], CanUndo: true) { Action = action.Kind };

    /// <summary>沒有產生任何操作的結果。</summary>
    public static OperationOutcome Nothing(IReadOnlyList<ThreadId> unchanged) =>
        new(null, [], [.. unchanged], [], CanUndo: false);
}
