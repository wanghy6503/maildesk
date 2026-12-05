using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Operations;

/// <summary>使用者可以改變的副本旗標。</summary>
public enum MailFlagKind
{
    /// <summary>已讀（IMAP 的 <c>\Seen</c>）。</summary>
    Seen,

    /// <summary>星號（IMAP 的 <c>\Flagged</c>）。</summary>
    Flagged,

    /// <summary>已回覆（IMAP 的 <c>\Answered</c>）：寄出回覆之後由系統標在來源郵件上，使用者不直接改變。</summary>
    Answered,

    /// <summary>已轉寄（IMAP 的 <c>$Forwarded</c> 關鍵字）：寄出轉寄之後由系統標在來源郵件上，使用者不直接改變。</summary>
    Forwarded,
}

/// <summary>
/// 操作的目標副本從哪裡來。一個操作的目標來源都相同：同一個資料夾與世代的已確認副本，
/// 或同一個搬移操作產生的待定副本。
/// </summary>
public abstract record CopyRef
{
    private protected CopyRef()
    {
    }
}

/// <summary>已確認的副本：同步看過、在伺服器上以資料夾、世代與 UID 識別的副本。</summary>
public sealed record ConfirmedCopy : CopyRef
{
    /// <param name="folder">副本所在的資料夾。</param>
    /// <param name="epoch">資料夾的世代（UIDVALIDITY）。</param>
    /// <param name="uid">UID。</param>
    /// <exception cref="ArgumentOutOfRangeException">世代或 UID 是 0。</exception>
    public ConfirmedCopy(FolderId folder, uint epoch, uint uid)
    {
        ArgumentOutOfRangeException.ThrowIfZero(epoch);
        ArgumentOutOfRangeException.ThrowIfZero(uid);
        Folder = folder;
        Epoch = epoch;
        Uid = uid;
    }

    public FolderId Folder { get; }

    public uint Epoch { get; }

    public uint Uid { get; }
}

/// <summary>
/// 日誌中一個搬移操作在目的地產生、還沒有繫結到伺服器副本的待定副本。
/// 以它為目標的操作相依於那個搬移，繫結之後才得到世代與 UID。同一封郵件有多份副本被一起搬移時，
/// 一個以它為目標的目標指的是這個搬移為這封郵件產生的每一份副本，繫結時展開成每一份。
/// </summary>
public sealed record PendingCopy : CopyRef
{
    /// <param name="operation">產生這份副本的搬移操作在日誌中的識別碼。</param>
    /// <exception cref="ArgumentOutOfRangeException">識別碼不是正數。</exception>
    public PendingCopy(long operation)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(operation, 1);
        Operation = operation;
    }

    public long Operation { get; }
}

/// <summary>
/// 同一個計畫中前面一個搬移操作將產生的待定副本，例如 Gmail 的郵件從垃圾郵件移回所有郵件之後再加上收件匣標籤。
/// 和 <see cref="PendingCopy"/> 一樣，一個目標指的是那個搬移為這封郵件產生的每一份副本。
/// </summary>
public sealed record PlannedCopy : CopyRef
{
    /// <param name="operation">產生這份副本的搬移在計畫中的位置。</param>
    /// <exception cref="ArgumentOutOfRangeException">位置是負數。</exception>
    public PlannedCopy(int operation)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(operation);
        Operation = operation;
    }

    public int Operation { get; }
}

/// <summary>操作要伺服器做的事。</summary>
public abstract record OperationIntent
{
    private protected OperationIntent()
    {
    }
}

/// <summary>把目標副本的一個旗標設為目標值（<c>UID STORE</c> 加上或去掉該旗標，不覆寫整組旗標）。</summary>
public sealed record SetFlagIntent(MailFlagKind Flag, bool Value) : OperationIntent;

/// <summary>
/// 使用標籤的帳號：讓目標郵件帶有或不帶有一個標籤（<c>UID STORE</c> 加上或去掉 X-GM-LABELS）。
/// 目標是郵件在所有郵件中的副本。
/// </summary>
public sealed record SetLabelIntent(FolderId Label, bool Value) : OperationIntent;

/// <summary>把目標副本移到另一個資料夾。</summary>
public sealed record MoveIntent(FolderId Destination) : OperationIntent;

/// <summary>永久刪除垃圾桶或垃圾郵件中的目標副本（標記刪除後只清除這些 UID）。</summary>
public sealed record ExpungeIntent : OperationIntent;

/// <summary>清空資料夾：刪除 UID 不大於上界的所有郵件；之後才到達的郵件不受影響。</summary>
public sealed record EmptyFolderIntent : OperationIntent
{
    /// <param name="throughUid">上界：建立時資料夾檢查點的下一個 UID 減一。</param>
    /// <exception cref="ArgumentOutOfRangeException">上界是 0。</exception>
    public EmptyFolderIntent(uint throughUid)
    {
        ArgumentOutOfRangeException.ThrowIfZero(throughUid);
        ThroughUid = throughUid;
    }

    public uint ThroughUid { get; }
}

/// <summary>操作的一個目標：一封郵件的一份副本，以及復原需要的原本的值。</summary>
public sealed record OperationTarget
{
    /// <param name="message">郵件。</param>
    /// <param name="copy">郵件的哪一份副本。計畫中的目標可以是已確認的副本、待定副本，或同一個計畫產生的副本。</param>
    public OperationTarget(MessageId message, CopyRef copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        Message = message;
        Copy = copy;
    }

    public MessageId Message { get; }

    public CopyRef Copy { get; }

    /// <summary>
    /// 建立時投影後的值：設定旗標是這份副本原本的旗標值，設定標籤是郵件原本是否帶有該標籤。
    /// 這兩種操作一定有，其他操作一定沒有。
    /// </summary>
    public bool? Previous { get; init; }

    /// <summary>
    /// 使用標籤的帳號把郵件搬移到垃圾桶或垃圾郵件時，郵件原本的標籤；復原時移回所有郵件再補上它們。
    /// 只有搬移可以有。
    /// </summary>
    public IReadOnlyList<FolderId>? PreviousLabels { get; init; }
}

/// <summary>
/// 計畫中的一個操作：一個帳號、一個資料夾上的一種命令與一組目標。
/// </summary>
/// <remarks>
/// 建構時檢查單一操作內能檢查的規則；目標的郵件是否屬於這個帳號、資料夾的角色是否合適，
/// 由寫入日誌的一方以資料庫的事實檢查。
/// </remarks>
public sealed record PlannedOperation
{
    /// <param name="account">帳號。</param>
    /// <param name="folder">
    /// 執行命令的資料夾：已確認目標所在的資料夾；目標是待定副本時，是產生它的搬移的目的地。
    /// 設定標籤是所有郵件。
    /// </param>
    /// <param name="intent">要伺服器做的事。</param>
    /// <param name="targets">目標，至少一個、不重複，來源都相同。</param>
    /// <exception cref="ArgumentException">目標違反上述規則，或與種類不符。</exception>
    public PlannedOperation(AccountId account, FolderId folder, OperationIntent intent, IReadOnlyList<OperationTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(targets);
        if (targets.Count == 0)
        {
            throw new ArgumentException("An operation needs at least one target.", nameof(targets));
        }

        if (targets.Select(t => (t.Message, t.Copy)).Distinct().Count() != targets.Count)
        {
            throw new ArgumentException("An operation cannot name the same copy twice.", nameof(targets));
        }

        CopyRef first = targets[0].Copy;
        foreach (OperationTarget target in targets)
        {
            bool sameSource = (first, target.Copy) switch
            {
                (ConfirmedCopy a, ConfirmedCopy b) => b.Folder == folder && b.Epoch == a.Epoch,
                (PendingCopy a, PendingCopy b) => a.Operation == b.Operation,
                (PlannedCopy a, PlannedCopy b) => a.Operation == b.Operation,
                _ => false,
            };
            if (!sameSource)
            {
                throw new ArgumentException(
                    "Every target of an operation is a confirmed copy in the operation's folder and epoch, or a copy produced by the same move.",
                    nameof(targets));
            }

            bool needsPrevious = intent is SetFlagIntent or SetLabelIntent;
            if (needsPrevious != target.Previous.HasValue)
            {
                throw new ArgumentException("Setting a flag or a label records each target's previous value; other operations record none.", nameof(targets));
            }

            if (target.PreviousLabels is not null && intent is not MoveIntent)
            {
                throw new ArgumentException("Only a move records the labels a message had before.", nameof(targets));
            }

            if (intent is EmptyFolderIntent empty && (target.Copy is not ConfirmedCopy confirmed || confirmed.Uid > empty.ThroughUid))
            {
                throw new ArgumentException("Emptying a folder targets confirmed copies up to its bound.", nameof(targets));
            }
        }

        if (intent is MoveIntent move && move.Destination == folder)
        {
            throw new ArgumentException("A move needs a destination other than its folder.", nameof(intent));
        }

        Account = account;
        Folder = folder;
        Intent = intent;
        Targets = targets;
    }

    public AccountId Account { get; }

    public FolderId Folder { get; }

    public OperationIntent Intent { get; }

    public IReadOnlyList<OperationTarget> Targets { get; }

    /// <summary>目標所在的世代；目標是待定副本時為 <see langword="null"/>，繫結之後才知道。</summary>
    public uint? Epoch => Targets[0].Copy is ConfirmedCopy copy ? copy.Epoch : null;

    /// <summary>目標是待定副本時，產生它的搬移（日誌中的或同一個計畫中的）；否則為 <see langword="null"/>。</summary>
    public CopyRef? DependsOn => Targets[0].Copy is ConfirmedCopy ? null : Targets[0].Copy;
}

/// <summary>策略略過一個討論串的原因。</summary>
public enum SkipReason
{
    /// <summary>帳號已停用或是範例資料，不能操作。</summary>
    AccountUnavailable,

    /// <summary>帳號沒有封存資料夾。</summary>
    NoArchiveFolder,

    /// <summary>帳號沒有垃圾桶。</summary>
    NoTrashFolder,

    /// <summary>帳號沒有垃圾郵件資料夾。</summary>
    NoJunkFolder,

    /// <summary>帳號沒有收件匣。</summary>
    NoInbox,

    /// <summary>帳號不使用標籤。</summary>
    LabelsNotSupported,

    /// <summary>目的地屬於其他帳號。</summary>
    OtherAccount,

    /// <summary>這個動作在目前的檢視中不適用（例如在垃圾郵件的檢視中標為垃圾郵件）。</summary>
    NotApplicableInView,
}

/// <summary>被略過的討論串與原因。</summary>
public readonly record struct SkippedThread(ThreadId Thread, SkipReason Reason);

/// <summary>
/// 策略對一個動作的結果：一個批次的操作，以及每個輸入的討論串屬於改變、沒有需要變更、略過三者之一。
/// </summary>
public sealed record OperationPlan
{
    /// <param name="operations">
    /// 操作，依建立的順序。以 <see cref="PlannedCopy"/> 為目標的操作排在產生它的搬移之後，
    /// 而且它的資料夾是那個搬移的目的地。
    /// </param>
    /// <param name="changed">產生了操作的討論串。</param>
    /// <param name="unchanged">沒有任何需要改變的副本的討論串。</param>
    /// <param name="skipped">被略過的討論串與原因。</param>
    /// <exception cref="ArgumentException">計畫中的副本指向不存在、不在前面或不是搬移的操作，或同一個討論串出現在兩組中。</exception>
    public OperationPlan(
        IReadOnlyList<PlannedOperation> operations,
        IReadOnlyList<ThreadId> changed,
        IReadOnlyList<ThreadId> unchanged,
        IReadOnlyList<SkippedThread> skipped)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(changed);
        ArgumentNullException.ThrowIfNull(unchanged);
        ArgumentNullException.ThrowIfNull(skipped);

        for (int i = 0; i < operations.Count; i++)
        {
            if (operations[i].DependsOn is not PlannedCopy planned)
            {
                continue;
            }

            bool valid = planned.Operation < i
                && operations[planned.Operation] is { Intent: MoveIntent move } producer
                && producer.Account == operations[i].Account
                && move.Destination == operations[i].Folder;
            if (!valid)
            {
                throw new ArgumentException(
                    "A planned copy names an earlier move of the same account whose destination is the operation's folder.",
                    nameof(operations));
            }
        }

        ThreadId[] all = [.. changed, .. unchanged, .. skipped.Select(s => s.Thread)];
        if (all.Distinct().Count() != all.Length)
        {
            throw new ArgumentException("Each thread is changed, unchanged or skipped, and only once.", nameof(changed));
        }

        if ((changed.Count == 0) != (operations.Count == 0))
        {
            throw new ArgumentException("A plan has operations exactly when some thread is changed.", nameof(changed));
        }

        Operations = operations;
        Changed = changed;
        Unchanged = unchanged;
        Skipped = skipped;
    }

    public IReadOnlyList<PlannedOperation> Operations { get; }

    public IReadOnlyList<ThreadId> Changed { get; }

    public IReadOnlyList<ThreadId> Unchanged { get; }

    public IReadOnlyList<SkippedThread> Skipped { get; }
}
