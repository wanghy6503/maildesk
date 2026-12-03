namespace MailDesk.Core.Sync;

/// <summary>一輪同步的種類。</summary>
public enum SyncPass
{
    /// <summary>
    /// 快速同步：由 IDLE 通知或輪詢觸發，只處理 IDLE 的資料夾；只做世代、已同步範圍的變更與新郵件，
    /// 沒有存在核對、回補與核對掃描。
    /// </summary>
    Quick,

    /// <summary>完整的一輪：依序處理每個被同步的資料夾的所有步驟。</summary>
    Full,
}

/// <summary>步驟寫入的資料以哪個優先級排入寫入者。</summary>
public enum SyncWritePriority
{
    /// <summary>同步優先級：新郵件、已同步範圍的變更、存在核對，以及快速同步的所有步驟。</summary>
    Sync,

    /// <summary>背景優先級：回補、淺掃、深掃、建立基準的掃描與核對掃描。</summary>
    Background,
}

/// <summary>
/// 步驟在一輪中的用途。同一個用途的步驟屬於同一組；組中任何一個步驟的回應不完整時，
/// 依賴這一組的後續步驟（推進 MODSEQ、存在的數量比較、寫入核對時間）不會出現。
/// </summary>
public enum SyncStepPurpose
{
    /// <summary>開啟資料夾以取得完整的狀態（伺服器的 STATUS 沒有回報 UIDNEXT）。</summary>
    OpenFolder,

    /// <summary>世代重設。</summary>
    ResetGeneration,

    /// <summary>以 CHANGEDSINCE 取得已同步範圍中變更的旗標（有 QRESYNC 時一併取得被刪除的 UID）。</summary>
    Changes,

    /// <summary>淺掃：已同步範圍中最大的一段 UID 的旗標。</summary>
    ShallowScan,

    /// <summary>深掃：整個已同步範圍的旗標。</summary>
    DeepScan,

    /// <summary>快速同步的掃描：已同步範圍中最大的一小段 UID 的旗標。</summary>
    QuickScan,

    /// <summary>沒有 MODSEQ 基準時，以整個已同步範圍的旗標建立基準。</summary>
    BaselineScan,

    /// <summary>新郵件。</summary>
    NewMessages,

    /// <summary>存在核對：比較數量，不同時取得存在的 UID。</summary>
    PresenceCheck,

    /// <summary>伺服器的 MODSEQ 小於基準：清除基準並排定核對掃描。</summary>
    DiscardModSeqBaseline,

    /// <summary>推進 MODSEQ 的基準。</summary>
    AdvanceModSeq,

    /// <summary>回補已同步範圍下方的一段。</summary>
    Backfill,

    /// <summary>核對掃描：整個已同步範圍的旗標，缺少的副本以完整摘要補上。</summary>
    Verification,

    /// <summary>寫入核對時間。</summary>
    RecordVerification,
}

/// <summary>執行者在套用步驟的結果之前，要從資料庫讀出哪些本機副本的資訊。</summary>
public enum LocalCopiesNeeded
{
    /// <summary>不需要；傳入 <see cref="LocalCopies.None"/>。</summary>
    None,

    /// <summary>
    /// <see cref="SyncStep.LocalRange"/> 中屬於檢查點世代的副本數；傳入 <see cref="LocalCopies.Counted"/>。
    /// </summary>
    Count,

    /// <summary>
    /// <see cref="SyncStep.LocalRange"/> 中屬於檢查點世代的副本的 UID；傳入 <see cref="LocalCopies.Listed"/>。
    /// </summary>
    Uids,
}

/// <summary>
/// 同步規劃產生的一個步驟。執行者依 <see cref="FolderRound.Current"/> 一次執行一個步驟，
/// 以 <see cref="FolderRound.Apply"/> 取得要寫入的檢查點與要移除的副本，寫入之後才執行下一個。
/// </summary>
/// <remarks>
/// 所有步驟都可以重做：需要網路的步驟只送出讀取類的命令，只寫入資料庫的步驟寫入的值是確定的。
/// 步驟失敗（配接器擲出錯誤、沒有任何結果）時不呼叫 <see cref="FolderRound.Apply"/>、不寫入檢查點，
/// 捨棄這一輪；下一輪由資料庫中的檢查點重新規劃，失敗的步驟自然重做。
/// </remarks>
public abstract record SyncStep
{
    private protected SyncStep(SyncStepPurpose purpose, SyncWritePriority priority)
    {
        Purpose = purpose;
        Priority = priority;
    }

    /// <summary>步驟的用途。</summary>
    public SyncStepPurpose Purpose { get; }

    /// <summary>步驟寫入的資料使用的寫入優先級。</summary>
    public SyncWritePriority Priority { get; }

    /// <summary>
    /// 步驟要對伺服器下命令，資料夾必須已經開啟（EXAMINE）。執行者在這一輪第一個這樣的步驟之前開啟資料夾，
    /// 並把開啟的結果交給 <see cref="FolderRound.Opened"/>；只寫入資料庫的步驟不需要開啟資料夾。
    /// </summary>
    public virtual bool RequiresOpenFolder => false;

    /// <summary>執行者在套用結果之前要讀出的本機副本資訊。</summary>
    public virtual LocalCopiesNeeded LocalCopiesNeeded => LocalCopiesNeeded.None;

    /// <summary>要讀出本機副本的 UID 範圍；<see cref="LocalCopiesNeeded"/> 是 <see cref="LocalCopiesNeeded.None"/> 時為 <see langword="null"/>。</summary>
    public virtual UidRange? LocalRange => null;
}

/// <summary>
/// 開啟資料夾（EXAMINE）。伺服器的 STATUS 沒有回報 UIDNEXT、而郵件數、未讀數或到期的工作顯示需要處理時，
/// 這一輪的第一個步驟是它：開啟之後把結果交給 <see cref="FolderRound.Opened"/>，由開啟的狀態重新規劃。
/// 它沒有結果可以套用，不呼叫 <see cref="FolderRound.Apply"/>。
/// </summary>
public sealed record OpenFolderStep : SyncStep
{
    internal OpenFolderStep()
        : base(SyncStepPurpose.OpenFolder, SyncWritePriority.Sync)
    {
    }

    public override bool RequiresOpenFolder => true;
}

/// <summary>
/// 世代重設，只寫入資料庫，在一個交易中完成（不受交易時間目標的限制）：
/// 依 <see cref="RemoveAllCopies"/> 移除該資料夾的副本，並寫入 <see cref="NewCheckpoint"/>。
/// 被移除的副本的郵件成為孤兒，識別碼與內容保留。以 <see cref="StepResult.Done"/> 套用。
/// </summary>
public sealed record ResetGenerationStep : SyncStep
{
    internal ResetGenerationStep(SyncCheckpoint newCheckpoint, bool removeAllCopies)
        : base(SyncStepPurpose.ResetGeneration, SyncWritePriority.Sync)
    {
        NewCheckpoint = newCheckpoint;
        RemoveAllCopies = removeAllCopies;
    }

    /// <summary>新的檢查點：世代是伺服器的 UIDVALIDITY，已同步的範圍是空的。</summary>
    public SyncCheckpoint NewCheckpoint { get; }

    /// <summary>
    /// <see langword="true"/>：移除該資料夾的所有副本（世代相同而伺服器的 UIDNEXT 變小，舊的 UID 可能指向別的郵件）；
    /// <see langword="false"/>：只移除世代不等於新檢查點世代的副本。
    /// </summary>
    public bool RemoveAllCopies { get; }
}

/// <summary>
/// 旗標摘要。<see cref="Uids"/> 是 <see langword="null"/> 時抓取整個範圍：<c>UID FETCH &lt;Range&gt; (&lt;旗標摘要&gt;)</c>，
/// <see cref="ChangedSince"/> 有值時加 <c>(CHANGEDSINCE &lt;值&gt;)</c>，<see cref="Vanished"/> 時再加 <c>VANISHED</c>；
/// 否則只抓取 <see cref="Uids"/> 這組 UID（配接器以 UID 集合抓取，集合壓縮成區間、命令長度的限制由配接器處理）。
/// 以 <see cref="StepResult.Fetched"/> 套用：回應中每封郵件的 UID，以及 VANISHED 回報的 UID。
/// 執行者以回應更新本機已有的副本的旗標與標籤；本機沒有副本的 UID 由規劃另外產生完整摘要的步驟補上。
/// </summary>
/// <remarks>
/// 淺掃與快速同步的掃描以 UID 集合抓取本機最新的副本：UID 稀疏的資料夾（郵件多半被封存或搬走）中，
/// 以數值範圍取最大的幾百個 UID 可能只涵蓋十幾封郵件。深掃、建立基準的掃描與核對掃描抓取整個範圍。
/// </remarks>
public sealed record FetchFlagsStep : SyncStep
{
    internal FetchFlagsStep(UidRange range, ulong? changedSince, bool vanished, SyncStepPurpose purpose, SyncWritePriority priority)
        : base(purpose, priority)
    {
        Range = range;
        ChangedSince = changedSince;
        Vanished = vanished;
    }

    /// <summary>抓取一組 UID 的旗標摘要；<paramref name="uids"/> 由小到大、不重複、不是空的。</summary>
    internal FetchFlagsStep(IReadOnlyList<uint> uids, SyncStepPurpose purpose, SyncWritePriority priority)
        : this(new UidRange(uids[0], uids[^1]), changedSince: null, vanished: false, purpose, priority)
    {
        Uids = uids;
    }

    /// <summary>要抓取的 UID 範圍；指定 <see cref="Uids"/> 時是它們的最小值到最大值。範圍或集合的 UID 數一定不超過伺服器的 MESSAGELIMIT。</summary>
    public UidRange Range { get; }

    /// <summary>只抓取這些 UID（由小到大、不重複，最多 1,024 個）；<see langword="null"/> 時抓取整個 <see cref="Range"/>。</summary>
    public IReadOnlyList<uint>? Uids { get; }

    /// <summary>只取得 mod-sequence 大於這個值的郵件；<see langword="null"/> 時取得範圍（或集合）內的所有郵件。</summary>
    public ulong? ChangedSince { get; }

    /// <summary>一併以 VANISHED 取得範圍內被刪除的 UID；只在 QRESYNC 已啟用時為 <see langword="true"/>。</summary>
    public bool Vanished { get; }

    /// <summary>
    /// 完整的回應給出範圍（或集合）內存在的所有 UID，本機有而回應中沒有的副本是被刪除的。
    /// 帶 CHANGEDSINCE 的回應只有變更過的郵件，不能這樣推論。
    /// </summary>
    public bool InfersDeletions => ChangedSince is null;

    public override bool RequiresOpenFolder => true;

    public override LocalCopiesNeeded LocalCopiesNeeded => LocalCopiesNeeded.Uids;

    public override UidRange? LocalRange => Range;
}

/// <summary>
/// 完整摘要：<c>UID FETCH</c> 新郵件、回補或缺少的副本需要的所有項目。<see cref="Uids"/> 是
/// <see langword="null"/> 時抓取整個 <see cref="Range"/>，否則只抓取 <see cref="Uids"/>。
/// 以 <see cref="StepResult.Fetched"/> 套用；執行者把回應中的每封郵件寫成檢查點世代的副本。
/// </summary>
public sealed record FetchSummariesStep : SyncStep
{
    internal FetchSummariesStep(UidRange range, IReadOnlyList<uint>? uids, SyncStepPurpose purpose, SyncWritePriority priority)
        : base(purpose, priority)
    {
        Range = range;
        Uids = uids;
    }

    /// <summary>要抓取的範圍；指定 <see cref="Uids"/> 時是它們的最小值到最大值。</summary>
    public UidRange Range { get; }

    /// <summary>只抓取這些 UID（由小到大、不重複，個數不超過 MESSAGELIMIT）；<see langword="null"/> 時抓取整個範圍。</summary>
    public IReadOnlyList<uint>? Uids { get; }

    public override bool RequiresOpenFolder => true;

    public override LocalCopiesNeeded LocalCopiesNeeded => Uids is null ? LocalCopiesNeeded.Uids : LocalCopiesNeeded.None;

    public override UidRange? LocalRange => Uids is null ? Range : null;
}

/// <summary>
/// 範圍內存在的 UID：<c>UID SEARCH UID &lt;Range&gt;</c>，範圍一定不超過 10,000 個 UID 與 MESSAGELIMIT。
/// 以 <see cref="StepResult.Searched"/> 套用；完整的結果中沒有的本機副本是被刪除的。
/// </summary>
public sealed record SearchUidsStep : SyncStep
{
    internal SearchUidsStep(UidRange range, SyncStepPurpose purpose, SyncWritePriority priority)
        : base(purpose, priority)
    {
        Range = range;
    }

    public UidRange Range { get; }

    public override bool RequiresOpenFolder => true;

    public override LocalCopiesNeeded LocalCopiesNeeded => LocalCopiesNeeded.Uids;

    public override UidRange? LocalRange => Range;
}

/// <summary>
/// 範圍內的郵件數：<c>UID SEARCH RETURN (COUNT) UID &lt;Range&gt;</c>，只在伺服器有 ESEARCH 時出現。
/// 以 <see cref="StepResult.Counted"/> 套用；數量與本機的副本數不同時，規劃接著產生取得存在 UID 的步驟。
/// </summary>
public sealed record CountUidsStep : SyncStep
{
    internal CountUidsStep(UidRange range, SyncStepPurpose purpose, SyncWritePriority priority)
        : base(purpose, priority)
    {
        Range = range;
    }

    public UidRange Range { get; }

    public override bool RequiresOpenFolder => true;

    public override LocalCopiesNeeded LocalCopiesNeeded => LocalCopiesNeeded.Count;

    public override UidRange? LocalRange => Range;
}

/// <summary>
/// 新郵件寫入之後的存在核對：不需要網路，只讀取本機在已同步範圍的副本數，與一輪開始時伺服器的郵件數比較。
/// 以 <see cref="StepResult.Done"/> 套用；數量不同時，規劃接著產生取得存在 UID 的步驟。這個步驟沒有資料要寫入。
/// </summary>
public sealed record ComparePresenceStep : SyncStep
{
    internal ComparePresenceStep(int serverCount, UidRange syncedRange)
        : base(SyncStepPurpose.PresenceCheck, SyncWritePriority.Sync)
    {
        ServerCount = serverCount;
        SyncedRange = syncedRange;
    }

    /// <summary>一輪開始時伺服器回報的郵件數。</summary>
    public int ServerCount { get; }

    /// <summary>新郵件寫入之後的已同步範圍。</summary>
    public UidRange SyncedRange { get; }

    public override LocalCopiesNeeded LocalCopiesNeeded => LocalCopiesNeeded.Count;

    public override UidRange? LocalRange => SyncedRange;
}

/// <summary>
/// 伺服器的 MODSEQ 小於基準（例如從備份還原）：清除基準並清除核對時間（排定核對掃描）。
/// 只寫入檢查點；以 <see cref="StepResult.Done"/> 套用。
/// </summary>
public sealed record DiscardModSeqBaselineStep : SyncStep
{
    internal DiscardModSeqBaselineStep()
        : base(SyncStepPurpose.DiscardModSeqBaseline, SyncWritePriority.Sync)
    {
    }
}

/// <summary>
/// 推進 MODSEQ 的基準到 <see cref="ModSeq"/>（一輪開始時伺服器回報的值）。這一輪的變更都已寫入之後才會出現；
/// 變更的回應不完整時不會出現。只寫入檢查點；以 <see cref="StepResult.Done"/> 套用。
/// </summary>
public sealed record AdvanceModSeqStep : SyncStep
{
    internal AdvanceModSeqStep(ulong modSeq)
        : base(SyncStepPurpose.AdvanceModSeq, SyncWritePriority.Sync)
    {
        ModSeq = modSeq;
    }

    public ulong ModSeq { get; }
}

/// <summary>
/// 寫入核對時間：核對掃描的每個步驟都完整完成之後才會出現。只寫入檢查點；以 <see cref="StepResult.Done"/> 套用。
/// </summary>
public sealed record RecordVerificationStep : SyncStep
{
    internal RecordVerificationStep(DateTimeOffset verifiedAt)
        : base(SyncStepPurpose.RecordVerification, SyncWritePriority.Background)
    {
        VerifiedAt = verifiedAt;
    }

    public DateTimeOffset VerifiedAt { get; }
}
