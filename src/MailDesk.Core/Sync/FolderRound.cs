using System.Collections.Immutable;

namespace MailDesk.Core.Sync;

/// <summary>
/// 一個資料夾的一輪同步：剩下的步驟、目前的檢查點與只在記憶體中的同步狀態。不可變；每次套用結果都得到新的一輪。
/// </summary>
/// <remarks>
/// 執行者的用法：
/// <list type="number">
/// <item>以 <see cref="SyncPlanner.StartRound"/> 開始，保存 <see cref="Memory"/>。<see cref="Current"/> 是 <see langword="null"/> 時這一輪沒有事做，不開啟資料夾。</item>
/// <item>
/// 遇到第一個 <see cref="SyncStep.RequiresOpenFolder"/> 的步驟之前開啟資料夾（EXAMINE），把開啟的狀態交給 <see cref="Opened"/>，
/// 再以回傳的一輪的 <see cref="Current"/> 繼續；它可能因為世代改變而重新規劃。
/// </item>
/// <item>
/// 執行 <see cref="Current"/>，依 <see cref="SyncStep.LocalCopiesNeeded"/> 讀出本機副本，以 <see cref="Apply"/> 取得
/// <see cref="StepOutcome"/>；把結果的資料、<see cref="StepOutcome.RemovedUids"/> 與 <see cref="StepOutcome.Checkpoint"/>
/// 以步驟的 <see cref="SyncStep.Priority"/> 寫入，檢查點與最後一批資料在同一個交易中。寫入之後才執行下一個步驟。
/// </item>
/// <item>每次得到新的一輪都以它的 <see cref="Memory"/> 取代保存的狀態；<see cref="Current"/> 是 <see langword="null"/> 時這一輪結束。</item>
/// </list>
/// 回應不完整但連線仍可用時照常套用並繼續；連線中斷時套用已收到的部分、寫入，然後捨棄這一輪。
/// 步驟失敗時不套用也不寫入檢查點，捨棄這一輪；下一輪由資料庫中的檢查點重新規劃。程式結束或當機時同樣捨棄，記憶體中的狀態重新開始。
/// </remarks>
public sealed class FolderRound
{
    private readonly FolderRoundInput _input;
    private readonly FolderServerState _server;
    private readonly ImmutableList<SyncStep> _steps;
    private readonly ImmutableHashSet<SyncStepPurpose> _incomplete;
    private readonly LocalFacts _local;

    private FolderRound(
        FolderRoundInput input,
        FolderServerState server,
        SyncCheckpoint? checkpoint,
        FolderScanMemory memory,
        ImmutableList<SyncStep> steps,
        ImmutableHashSet<SyncStepPurpose> incomplete,
        LocalFacts local)
    {
        _input = input;
        _server = server;
        _steps = steps;
        _incomplete = incomplete;
        _local = local;
        Checkpoint = checkpoint;
        Memory = memory;
    }

    /// <summary>下一個要執行的步驟；<see langword="null"/> 時這一輪已經結束。</summary>
    public SyncStep? Current => _steps.IsEmpty ? null : _steps[0];

    /// <summary>
    /// 剩下的步驟，依執行的順序，第一個是 <see cref="Current"/>；供進度顯示（例如估計的總數）。
    /// 套用結果時可能插入後續的步驟（例如補上缺少的副本），也可能略過前提不成立的步驟，所以不是最終的清單。
    /// </summary>
    public IReadOnlyList<SyncStep> RemainingSteps => _steps;

    /// <summary>這一輪已經結束。</summary>
    public bool IsFinished => _steps.IsEmpty;

    /// <summary>目前的檢查點：資料庫中的檢查點，加上這一輪已套用的步驟的結果。初次同步在世代重設之前是 <see langword="null"/>。</summary>
    public SyncCheckpoint? Checkpoint { get; }

    /// <summary>資料夾只在記憶體中的同步狀態；執行者以它取代保存的狀態。</summary>
    public FolderScanMemory Memory { get; }

    /// <summary>
    /// 步驟所屬的世代：需要網路的步驟必須在以這個 UIDVALIDITY 開啟的資料夾上執行。開啟的結果不同時交給 <see cref="Opened"/>，
    /// 它會由開啟的狀態重新規劃。
    /// </summary>
    public uint UidValidity => _server.UidValidity;

    /// <summary>這一輪是快速同步或完整的一輪。</summary>
    public SyncPass Pass => _input.Pass;

    /// <summary>這一輪開始的時間；資料夾這一輪成功時，孤兒清除以它作為這個資料夾最近一次成功的時間。</summary>
    public DateTimeOffset StartedAt => _input.Now;

    /// <summary>
    /// 這一輪已經結束，而且回補與核對掃描以外的步驟（世代、已同步範圍的變更、新郵件、存在核對、推進 MODSEQ）
    /// 都完整完成：資料夾這次執行算是成功處理過一次。
    /// </summary>
    public bool CoreStepsCompleted =>
        IsFinished && _incomplete.All(purpose => purpose is SyncStepPurpose.Backfill or SyncStepPurpose.Verification);

    /// <summary>
    /// 這一輪已經結束、每個回應都完整，而且還有回補或到期的核對掃描：完整的一輪結束後下一輪立即開始。
    /// 有不完整的回應時為 <see langword="false"/>，讓重做等下一次排程，不會對同一個不完整的回應不停重試。
    /// </summary>
    public bool HasMoreWork =>
        IsFinished
        && _input.Pass == SyncPass.Full
        && _incomplete.IsEmpty
        && Checkpoint is { } checkpoint
        && (checkpoint.SyncedMinUid > 1 || SyncPlanner.VerificationDue(checkpoint.VerifiedAt, StartedAt));

    /// <summary>
    /// 資料夾開啟（EXAMINE）之後呼叫。開啟的世代與規劃的不同、伺服器回報的 UIDNEXT 小於檢查點、開啟時的郵件數與規劃時的不同，
    /// 或這一輪是為了取得完整的狀態才開啟時，由開啟的狀態與目前的檢查點重新規劃；否則回傳同一輪。
    /// 開啟時的郵件數才是 UID 搜尋實際看到的郵件：有些伺服器（Gmail 的所有郵件）的 STATUS 一直多算幾封，
    /// 以它規劃會在每一輪都做一次存在核對。
    /// </summary>
    /// <param name="opened">開啟資料夾的結果；一定有 UIDNEXT（回報的值或估計值）。</param>
    /// <exception cref="ArgumentException"><paramref name="opened"/> 沒有 UIDNEXT。</exception>
    public FolderRound Opened(FolderServerState opened)
    {
        ArgumentNullException.ThrowIfNull(opened);
        if (opened.UidNext is not { } uidNext)
        {
            throw new ArgumentException("An opened folder reports UIDNEXT or its estimate.", nameof(opened));
        }

        bool replan = Current is OpenFolderStep
            || opened.UidValidity != _server.UidValidity
            || opened.Count != _server.Count
            || (Checkpoint is { } checkpoint && checkpoint.UidValidity == opened.UidValidity && !opened.UidNextEstimated && uidNext < checkpoint.UidNext);
        if (!replan)
        {
            return this;
        }

        ImmutableList<SyncStep> steps = SyncPlanner.Plan(
            Checkpoint, opened, _input.Capabilities, _input.Pass, Memory, _local.CopyCount, _local.HighestUid, _local.Newest, StartedAt);
        return Create(_input, opened, Checkpoint, Memory, steps, [], _local);
    }

    /// <summary>套用 <see cref="Current"/> 的結果。</summary>
    /// <param name="result">配接器的結果；種類必須對應步驟：只寫入資料庫的步驟是 <see cref="StepResult.Done"/>。</param>
    /// <param name="local">依 <see cref="SyncStep.LocalCopiesNeeded"/> 讀出的本機副本。</param>
    /// <returns>這個步驟的交易要寫入的檢查點、要移除的副本與接下來的一輪。</returns>
    /// <exception cref="InvalidOperationException">這一輪已經結束，或目前的步驟是 <see cref="OpenFolderStep"/>（改用 <see cref="Opened"/>）。</exception>
    /// <exception cref="ArgumentException">結果的種類與步驟不符，或缺少步驟需要的本機副本。</exception>
    public StepOutcome Apply(StepResult result, LocalCopies local)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(local);
        SyncStep step = Current ?? throw new InvalidOperationException("The round has no step left to apply.");
        if (step is OpenFolderStep)
        {
            throw new InvalidOperationException("Open the folder and pass its state to Opened instead.");
        }

        ValidateResult(step, result);
        if (step.LocalCopiesNeeded == LocalCopiesNeeded.Uids && local.Uids is null)
        {
            throw new ArgumentException("This step needs the UIDs of the local copies in its range.", nameof(local));
        }

        var application = new Application(this, step, result, local);
        application.Run();

        ImmutableHashSet<SyncStepPurpose> incomplete = result.Complete ? _incomplete : _incomplete.Add(step.Purpose);
        ImmutableList<SyncStep> remaining = _steps.RemoveAt(0).InsertRange(0, application.FollowUps);
        FolderScanMemory memory = MemoryAfter(step.Purpose, remaining, incomplete);
        SyncCheckpoint checkpoint = application.Checkpoint
            ?? throw new InvalidOperationException("A round without a checkpoint starts with a generation reset.");
        FolderRound next = Create(_input, _server, checkpoint, memory, remaining, incomplete, application.Local);
        return new StepOutcome(checkpoint, [.. application.Removed.Order()], next);
    }

    /// <param name="input">已檢查過的輸入。</param>
    /// <param name="newestLocalUids">已同步範圍中本機最新的副本，由大到小。</param>
    internal static FolderRound Start(FolderRoundInput input, ImmutableArray<uint> newestLocalUids)
    {
        var local = new LocalFacts(input.LocalCopyCount, input.HighestLocalUid, newestLocalUids);
        ImmutableList<SyncStep> steps = input.Server.UidNext is null
            ? SyncPlanner.NeedsOpenWithoutUidNext(input) ? [new OpenFolderStep()] : []
            : SyncPlanner.Plan(
                input.Checkpoint, input.Server, input.Capabilities, input.Pass, input.Memory, local.CopyCount, local.HighestUid, local.Newest, input.Now);
        return Create(input, input.Server, input.Checkpoint, input.Memory, steps, [], local);
    }

    /// <summary>建立一輪：略過前提不成立的步驟；結束時記下這一輪開始時伺服器的計數。</summary>
    private static FolderRound Create(
        FolderRoundInput input,
        FolderServerState server,
        SyncCheckpoint? checkpoint,
        FolderScanMemory memory,
        ImmutableList<SyncStep> steps,
        ImmutableHashSet<SyncStepPurpose> incomplete,
        LocalFacts local)
    {
        while (!steps.IsEmpty && !PreconditionHolds(steps[0], incomplete))
        {
            steps = steps.RemoveAt(0);
        }

        var round = new FolderRound(input, server, checkpoint, memory, steps, incomplete, local);
        return round.CoreStepsCompleted
            ? new FolderRound(input, server, checkpoint, memory with { LastServerCounts = ServerCounts.Of(input.Server) }, steps, incomplete, local)
            : round;
    }

    /// <summary>
    /// 依賴前面一組步驟的步驟：那一組有不完整的回應時不執行。推進 MODSEQ 要變更都已寫入；新郵件之後的數量比較要新郵件都已寫入；
    /// 寫入核對時間要核對掃描都已完成。新郵件的一批不完整時，下一個 UID 停在那一批，之後的批次無法接上，留到下一輪。
    /// </summary>
    private static bool PreconditionHolds(SyncStep step, ImmutableHashSet<SyncStepPurpose> incomplete) => step switch
    {
        FetchSummariesStep { Purpose: SyncStepPurpose.NewMessages, Uids: null } => !incomplete.Contains(SyncStepPurpose.NewMessages),
        AdvanceModSeqStep => !incomplete.Contains(SyncStepPurpose.Changes) && !incomplete.Contains(SyncStepPurpose.BaselineScan),
        ComparePresenceStep => !incomplete.Contains(SyncStepPurpose.NewMessages),
        RecordVerificationStep => !incomplete.Contains(SyncStepPurpose.Verification),
        _ => true,
    };

    private static void ValidateResult(SyncStep step, StepResult result)
    {
        StepResultKind expected = step switch
        {
            FetchFlagsStep or FetchSummariesStep => StepResultKind.Fetched,
            SearchUidsStep => StepResultKind.Searched,
            CountUidsStep => StepResultKind.Counted,
            _ => StepResultKind.Done,
        };
        if (result.Kind != expected)
        {
            throw new ArgumentException($"A {step.GetType().Name} is applied with a {expected} result, not {result.Kind}.", nameof(result));
        }
    }

    /// <summary>一組步驟都完整完成時更新記憶體中的掃描時間。</summary>
    private FolderScanMemory MemoryAfter(SyncStepPurpose purpose, ImmutableList<SyncStep> remaining, ImmutableHashSet<SyncStepPurpose> incomplete)
    {
        if (incomplete.Contains(purpose) || remaining.Any(step => step.Purpose == purpose))
        {
            return Memory;
        }

        return purpose switch
        {
            SyncStepPurpose.ShallowScan => Memory with { LastShallowScanAt = StartedAt },
            SyncStepPurpose.DeepScan => Memory with
            {
                LastDeepScanAt = StartedAt,
                LastShallowScanAt = StartedAt,
                CountsAtLastDeepScan = ServerCounts.Of(_input.Server),
            },
            SyncStepPurpose.PresenceCheck => Memory with { LastPresenceCheckAt = StartedAt },
            _ => Memory,
        };
    }

    /// <summary>
    /// 重新規劃時需要的本機事實：已同步範圍中的副本數、本機最大的 UID 與已同步範圍中最新的副本（由大到小）。
    /// 世代重設移除了所有副本，之後都是空的。
    /// </summary>
    private readonly record struct LocalFacts(int CopyCount, uint? HighestUid, ImmutableArray<uint> Newest);

    /// <summary>套用一個步驟的結果；刪除只限目前世代的已同步範圍（新郵件與回補是這個交易會加入已同步範圍的那一段）。</summary>
    private sealed class Application(FolderRound round, SyncStep step, StepResult result, LocalCopies local)
    {
        public SyncCheckpoint? Checkpoint { get; private set; } = round.Checkpoint;

        public LocalFacts Local { get; private set; } = round._local;

        public HashSet<uint> Removed { get; } = [];

        public List<SyncStep> FollowUps { get; } = [];

        private uint? Limit => round._input.Capabilities.MessageLimit;

        public void Run()
        {
            switch (step)
            {
                case ResetGenerationStep reset:
                    Checkpoint = reset.NewCheckpoint;
                    Local = new LocalFacts(0, null, []);
                    break;
                case FetchFlagsStep flags:
                    ApplyFlags(flags);
                    break;
                case FetchSummariesStep summaries when summaries.Uids is null:
                    ApplyRangeSummaries(summaries);
                    break;
                case SearchUidsStep search:
                    ApplySearch(search);
                    break;
                case CountUidsStep count when result.Complete && result.Count != local.Count:
                    FollowUps.AddRange(SyncPlanner.SearchSteps(count.Range, Limit, count.Purpose, count.Priority));
                    break;
                case ComparePresenceStep compare when compare.ServerCount != local.Count:
                    FollowUps.AddRange(SyncPlanner.SearchSteps(compare.SyncedRange, Limit, compare.Purpose, compare.Priority));
                    break;
                case DiscardModSeqBaselineStep:
                    Checkpoint = Rebuild(Existing, modSeq: null, verifiedAt: null);
                    break;
                case AdvanceModSeqStep advance when Existing.HighestModSeq is not { } baseline || baseline < advance.ModSeq:
                    Checkpoint = Rebuild(Existing, modSeq: advance.ModSeq, verifiedAt: Existing.VerifiedAt);
                    break;
                case RecordVerificationStep verification:
                    Checkpoint = Rebuild(Existing, modSeq: Existing.HighestModSeq, verifiedAt: verification.VerifiedAt);
                    break;
            }
        }

        private SyncCheckpoint Existing =>
            Checkpoint ?? throw new InvalidOperationException("A round without a checkpoint starts with a generation reset.");

        private void ApplyFlags(FetchFlagsStep flags)
        {
            UidRange? synced = Existing.SyncedRange;

            // 以 UID 集合抓取時，回應只說明集合中的 UID；集合之間的其他 UID 不在這次抓取的範圍內
            HashSet<uint>? requested = flags.Uids is { } uids ? [.. uids] : null;
            Func<uint, bool> inScope = requested is null ? flags.Range.Contains : requested.Contains;
            HashSet<uint> present = Present(inScope);
            IReadOnlySet<uint> known = local.Uids!;
            if (flags.InfersDeletions && result.Complete)
            {
                RemoveAbsent(inScope, synced, present, known);
            }

            // VANISHED 是伺服器明確回報的刪除，回應不完整時也套用
            foreach (uint uid in result.Vanished)
            {
                if (flags.Range.Contains(uid) && synced?.Contains(uid) == true && known.Contains(uid))
                {
                    Removed.Add(uid);
                }
            }

            RepairMissing(present, synced, known, flags.Purpose, flags.Priority);
        }

        private void ApplyRangeSummaries(FetchSummariesStep summaries)
        {
            if (!result.Complete)
            {
                return;
            }

            UidRange range = summaries.Range;
            SyncCheckpoint current = Existing;
            SyncCheckpoint? extended = summaries.Purpose switch
            {
                // 每批寫入後，下一個 UID 推進到該批的上界加一；UID 已是最大值時無法再推進
                SyncStepPurpose.NewMessages when range.First <= current.UidNext && range.Last >= current.UidNext && range.Last < uint.MaxValue =>
                    new SyncCheckpoint(current.UidValidity, range.Last + 1, current.SyncedMinUid, current.HighestModSeq, current.VerifiedAt),

                // 每段寫入後，已同步的最小 UID 降到該段的下界，不論範圍內實際有幾封
                SyncStepPurpose.Backfill when range.First < current.SyncedMinUid && range.Last >= current.SyncedMinUid - 1 =>
                    new SyncCheckpoint(current.UidValidity, current.UidNext, range.First, current.HighestModSeq, current.VerifiedAt),
                _ => null,
            };
            if (extended is null)
            {
                return;
            }

            // 這一段在同一個交易中加入已同步範圍：先前不完整的抓取留下、而伺服器上已不存在的副本一併移除
            Checkpoint = extended;
            RemoveAbsent(range.Contains, extended.SyncedRange, Present(range.Contains), local.Uids!);
        }

        private void ApplySearch(SearchUidsStep search)
        {
            UidRange? synced = Existing.SyncedRange;
            HashSet<uint> present = Present(search.Range.Contains);
            IReadOnlySet<uint> known = local.Uids!;
            if (result.Complete)
            {
                RemoveAbsent(search.Range.Contains, synced, present, known);
            }

            RepairMissing(present, synced, known, search.Purpose, search.Priority);
        }

        private HashSet<uint> Present(Func<uint, bool> inScope) => [.. result.Uids.Where(inScope)];

        private void RemoveAbsent(Func<uint, bool> inScope, UidRange? synced, HashSet<uint> present, IReadOnlySet<uint> known)
        {
            foreach (uint uid in known)
            {
                if (inScope(uid) && synced?.Contains(uid) == true && !present.Contains(uid))
                {
                    Removed.Add(uid);
                }
            }
        }

        /// <summary>已同步範圍中伺服器有而本機沒有的郵件：違反檢查點的保證，以完整摘要補上。</summary>
        private void RepairMissing(HashSet<uint> present, UidRange? synced, IReadOnlySet<uint> known, SyncStepPurpose purpose, SyncWritePriority priority)
        {
            IEnumerable<uint> missing = present.Where(uid => synced?.Contains(uid) == true && !known.Contains(uid));
            FollowUps.AddRange(SyncPlanner.RepairSteps(missing, Limit, purpose, priority));
        }

        private static SyncCheckpoint Rebuild(SyncCheckpoint checkpoint, ulong? modSeq, DateTimeOffset? verifiedAt) =>
            new(checkpoint.UidValidity, checkpoint.UidNext, checkpoint.SyncedMinUid, modSeq, verifiedAt);
    }
}
