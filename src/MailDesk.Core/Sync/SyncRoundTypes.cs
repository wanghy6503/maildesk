namespace MailDesk.Core.Sync;

/// <summary>步驟結果的種類。</summary>
public enum StepResultKind
{
    /// <summary>只寫入資料庫的步驟已準備好寫入。</summary>
    Done,

    /// <summary>旗標摘要或完整摘要的回應。</summary>
    Fetched,

    /// <summary><c>UID SEARCH UID</c> 的回應。</summary>
    Searched,

    /// <summary><c>UID SEARCH RETURN (COUNT)</c> 的回應。</summary>
    Counted,
}

/// <summary>
/// 配接器執行一個步驟的結果，交給 <see cref="FolderRound.Apply"/>。規劃只需要回應中的 UID 與回應是否完整；
/// 旗標、標籤與摘要的內容由執行者直接寫入。
/// </summary>
public sealed record StepResult
{
    private static readonly uint[] NoUids = [];

    private StepResult(StepResultKind kind, IReadOnlyCollection<uint> uids, IReadOnlyCollection<uint> vanished, int count, bool complete)
    {
        Kind = kind;
        Uids = uids;
        Vanished = vanished;
        Count = count;
        Complete = complete;
    }

    /// <summary>只寫入資料庫的步驟（世代重設、存在的數量比較、推進或清除 MODSEQ、寫入核對時間）的結果。</summary>
    public static StepResult Done { get; } = new(StepResultKind.Done, NoUids, NoUids, 0, complete: true);

    /// <summary>旗標摘要或完整摘要的回應。</summary>
    /// <param name="uids">回應中每封郵件的 UID，包含斷線前已收到的部分。</param>
    /// <param name="complete">
    /// 回應涵蓋整個請求的範圍。回應帶有 <c>[MESSAGELIMIT]</c>、抓取途中斷線，或任何無法確定涵蓋整個範圍的情形都是
    /// <see langword="false"/>：不推論刪除、不推進檢查點，已收到的資料照常寫入，範圍在之後重做。
    /// </param>
    /// <param name="vanished">VANISHED 回報的被刪除的 UID；回應不完整時也照常套用，因為每一個都是伺服器明確回報的刪除。</param>
    public static StepResult Fetched(IReadOnlyCollection<uint> uids, bool complete, IReadOnlyCollection<uint>? vanished = null)
    {
        ArgumentNullException.ThrowIfNull(uids);
        return new(StepResultKind.Fetched, uids, vanished ?? NoUids, 0, complete);
    }

    /// <summary><c>UID SEARCH UID</c> 的回應。</summary>
    /// <param name="uids">範圍內存在的 UID。</param>
    /// <param name="complete">回應涵蓋整個範圍；否則不推論刪除。</param>
    public static StepResult Searched(IReadOnlyCollection<uint> uids, bool complete)
    {
        ArgumentNullException.ThrowIfNull(uids);
        return new(StepResultKind.Searched, uids, NoUids, 0, complete);
    }

    /// <summary><c>UID SEARCH RETURN (COUNT)</c> 的回應。</summary>
    /// <param name="count">範圍內的郵件數；<paramref name="complete"/> 是 <see langword="false"/> 時不使用。</param>
    /// <param name="complete">回應涵蓋整個範圍。</param>
    public static StepResult Counted(int count, bool complete)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        return new(StepResultKind.Counted, NoUids, NoUids, count, complete);
    }

    public StepResultKind Kind { get; }

    public IReadOnlyCollection<uint> Uids { get; }

    public IReadOnlyCollection<uint> Vanished { get; }

    public int Count { get; }

    public bool Complete { get; }
}

/// <summary>
/// 執行者在套用步驟結果之前從資料庫讀出的本機副本：<see cref="SyncStep.LocalRange"/> 中、
/// 世代等於 <see cref="FolderRound.Checkpoint"/> 的副本。依 <see cref="SyncStep.LocalCopiesNeeded"/> 提供。
/// </summary>
public sealed record LocalCopies
{
    private LocalCopies(int count, IReadOnlySet<uint>? uids)
    {
        Count = count;
        Uids = uids;
    }

    /// <summary>步驟不需要本機副本的資訊。</summary>
    public static LocalCopies None { get; } = new(0, null);

    /// <summary>範圍內的副本數。</summary>
    public static LocalCopies Counted(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        return new(count, null);
    }

    /// <summary>範圍內每個副本的 UID。</summary>
    public static LocalCopies Listed(IEnumerable<uint> uids)
    {
        ArgumentNullException.ThrowIfNull(uids);
        var set = new HashSet<uint>(uids);
        return new(set.Count, set);
    }

    public int Count { get; }

    /// <summary>以 <see cref="Listed"/> 提供時的 UID；否則為 <see langword="null"/>。</summary>
    public IReadOnlySet<uint>? Uids { get; }
}

/// <summary>套用一個步驟結果的輸出：這個步驟的交易要寫入的檢查點與要移除的副本，以及這一輪接下來的狀態。</summary>
public sealed record StepOutcome
{
    internal StepOutcome(SyncCheckpoint checkpoint, IReadOnlyList<uint> removedUids, FolderRound next)
    {
        Checkpoint = checkpoint;
        RemovedUids = removedUids;
        Next = next;
    }

    /// <summary>
    /// 與這個步驟的資料在同一個交易中寫入的檢查點；執行者不自行計算檢查點。步驟的資料分成多個交易寫入時，
    /// 前面的交易只寫資料，這個檢查點與最後一批資料在同一個交易中寫入。值與步驟之前相同時也可以照常寫入。
    /// </summary>
    public SyncCheckpoint Checkpoint { get; }

    /// <summary>
    /// 要移除的副本的 UID（檢查點世代），由小到大；都是伺服器上確定不存在的郵件。可以在這個步驟的任何一個交易中移除。
    /// 世代重設要移除的副本由 <see cref="ResetGenerationStep.RemoveAllCopies"/> 表達，不在這裡。
    /// </summary>
    public IReadOnlyList<uint> RemovedUids { get; }

    /// <summary>這一輪接下來的狀態；<see cref="FolderRound.Current"/> 是下一個步驟。</summary>
    public FolderRound Next { get; }
}

/// <summary>伺服器回報的郵件數與未讀數。</summary>
/// <param name="Count">郵件數。</param>
/// <param name="Unseen">未讀數；開啟資料夾的結果沒有提供時為 <see langword="null"/>。</param>
public readonly record struct ServerCounts(int Count, int? Unseen)
{
    /// <summary>從伺服器狀態取出計數。</summary>
    public static ServerCounts Of(FolderServerState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new(state.Count, state.Unseen);
    }

    /// <summary>郵件數不同，或兩邊都有未讀數而不同。</summary>
    public bool DiffersFrom(ServerCounts other) =>
        Count != other.Count || (Unseen is { } unseen && other.Unseen is { } otherUnseen && unseen != otherUnseen);
}

/// <summary>
/// 一個資料夾只在記憶體中的同步狀態：淺掃、深掃與存在數量比較上次的時間，以及上次深掃與上一輪的伺服器計數。
/// 重新啟動後由 <see cref="AfterStart"/> 重新開始，所以重新啟動後的第一次深掃在 10 分鐘之後。
/// 執行者每個資料夾保存一份，每次 <see cref="FolderRound"/> 改變時以 <see cref="FolderRound.Memory"/> 取代。
/// </summary>
public sealed record FolderScanMemory
{
    /// <summary>程式啟動後（或第一次看到資料夾時）的初始狀態。</summary>
    /// <param name="startedAt">程式啟動的時間；第一次深掃在這之後 10 分鐘。</param>
    public static FolderScanMemory AfterStart(DateTimeOffset startedAt) => new() { LastDeepScanAt = startedAt };

    /// <summary>上次完成淺掃（或涵蓋它的深掃）的時間；沒有時淺掃立即到期。</summary>
    public DateTimeOffset? LastShallowScanAt { get; init; }

    /// <summary>上次完成深掃的時間。</summary>
    public DateTimeOffset? LastDeepScanAt { get; init; }

    /// <summary>上次完成深掃時伺服器的計數；沒有時視為計數已改變。</summary>
    public ServerCounts? CountsAtLastDeepScan { get; init; }

    /// <summary>回補尚未完成時，上次完成以數量或存在的 UID 核對已同步範圍的時間。</summary>
    public DateTimeOffset? LastPresenceCheckAt { get; init; }

    /// <summary>
    /// 上一輪（回補與核對掃描以外的步驟都完整完成時）開始時伺服器的計數。伺服器的 STATUS 沒有回報 UIDNEXT 時，
    /// 以計數與它的變化決定要不要開啟資料夾。
    /// </summary>
    public ServerCounts? LastServerCounts { get; init; }
}

/// <summary>規劃一個資料夾這一輪所需的輸入。</summary>
public sealed record FolderRoundInput
{
    /// <summary>資料庫中的檢查點；沒有時是初次同步。</summary>
    public required SyncCheckpoint? Checkpoint { get; init; }

    /// <summary>這一輪開始時伺服器回報的狀態（STATUS 或開啟資料夾的結果）。</summary>
    public required FolderServerState Server { get; init; }

    /// <summary>連線的能力（已套用伺服器特例）。</summary>
    public required ServerCapabilities Capabilities { get; init; }

    /// <summary>這一輪是快速同步或完整的一輪。</summary>
    public required SyncPass Pass { get; init; }

    /// <summary>資料夾只在記憶體中的同步狀態。</summary>
    public required FolderScanMemory Memory { get; init; }

    /// <summary>
    /// 本機在檢查點的已同步範圍中、世代等於檢查點世代的副本數；沒有檢查點時為 0。
    /// </summary>
    public required int LocalCopyCount { get; init; }

    /// <summary>
    /// 與 <see cref="LocalCopyCount"/> 同樣條件的副本中 UID 最大的 <c>min(400, LocalCopyCount)</c> 個（<see cref="SyncPlanner.ShallowScanSize"/>），
    /// 順序不拘；沒有檢查點時是空的。執行者以一個查詢取得：已同步範圍、檢查點世代的副本依 UID 由大到小，<c>LIMIT 400</c>。
    /// 淺掃與快速同步的掃描以 UID 集合抓取這些副本的旗標，所以 UID 稀疏時仍涵蓋最新的 400 封（快速同步是其中最大的 100 封）。
    /// </summary>
    /// <remarks>個數不等於 <c>min(400, LocalCopyCount)</c>、有重複，或有 UID 不在檢查點的已同步範圍內時，<see cref="SyncPlanner.StartRound"/> 擲出 <see cref="ArgumentException"/>。</remarks>
    public required IReadOnlyCollection<uint> NewestLocalUids { get; init; }

    /// <summary>
    /// 本機世代等於檢查點世代的副本中最大的 UID（不限已同步範圍）；沒有副本時為 <see langword="null"/>。
    /// 抓取途中斷線時寫入的郵件可能在已同步範圍之上；伺服器的 UIDNEXT 是估計值時，以它確保這些副本被重新核對。
    /// </summary>
    public uint? HighestLocalUid { get; init; }

    /// <summary>現在時間，也是這一輪開始的時間。</summary>
    public required DateTimeOffset Now { get; init; }
}
