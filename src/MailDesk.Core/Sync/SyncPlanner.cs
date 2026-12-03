using System.Collections.Immutable;

namespace MailDesk.Core.Sync;

/// <summary>
/// 同步規劃：由資料夾的檢查點、這一輪伺服器回報的狀態、能力與本機的事實，決定這個資料夾這一輪依序執行的步驟。
/// 純邏輯：不連線、不讀寫資料庫、不讀取時鐘，時間一律由輸入提供。
/// </summary>
public static class SyncPlanner
{
    /// <summary>新郵件、掃描與核對每批抓取的 UID 數。</summary>
    public const uint FetchBatchSize = 1024;

    /// <summary>回補的第一段：讓初次同步儘快看到最新的郵件。</summary>
    public const uint FirstBackfillSegmentSize = 750;

    /// <summary>回補第一段之後每段的 UID 數。</summary>
    public const uint BackfillSegmentSize = 1024;

    /// <summary><c>UID SEARCH UID</c> 每個命令的範圍上限。</summary>
    public const uint SearchBatchSize = 10_000;

    /// <summary>淺掃涵蓋已同步範圍中本機最新（UID 最大）的這麼多個副本。</summary>
    public const int ShallowScanSize = 400;

    /// <summary>快速同步的掃描涵蓋已同步範圍中本機最新（UID 最大）的這麼多個副本。</summary>
    public const int QuickScanSize = 100;

    /// <summary>淺掃的間隔：距上次超過這個時間才再做。</summary>
    public static TimeSpan ShallowScanInterval { get; } = TimeSpan.FromMinutes(2);

    /// <summary>深掃的間隔：距上次超過這個時間、而且伺服器的計數改變時才再做。</summary>
    public static TimeSpan DeepScanInterval { get; } = TimeSpan.FromMinutes(10);

    /// <summary>回補尚未完成時，以數量或存在的 UID 核對已同步範圍的間隔。</summary>
    public static TimeSpan PresenceCheckInterval { get; } = TimeSpan.FromMinutes(10);

    /// <summary>核對掃描的間隔。</summary>
    public static TimeSpan VerificationInterval { get; } = TimeSpan.FromHours(24);

    /// <summary>
    /// 開始一個資料夾的一輪。回傳的 <see cref="FolderRound.Current"/> 是第一個步驟；沒有任何步驟時這個資料夾這一輪不必開啟。
    /// </summary>
    /// <exception cref="ArgumentException">
    /// 輸入缺少必要的值、本機副本數是負的，或 <see cref="FolderRoundInput.NewestLocalUids"/> 與檢查點、副本數不一致。
    /// </exception>
    public static FolderRound StartRound(FolderRoundInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Server, nameof(input));
        ArgumentNullException.ThrowIfNull(input.Capabilities, nameof(input));
        ArgumentNullException.ThrowIfNull(input.Memory, nameof(input));
        ArgumentNullException.ThrowIfNull(input.NewestLocalUids, nameof(input));
        ArgumentOutOfRangeException.ThrowIfNegative(input.LocalCopyCount, nameof(input));
        return FolderRound.Start(input, NewestLocalUids(input));
    }

    /// <summary>
    /// 連線上未經請求的 VANISHED（選取中的資料夾有郵件被刪除）要移除的副本：只限檢查點的已同步範圍，
    /// 而且開啟的資料夾與檢查點是同一個世代。不改變檢查點。
    /// </summary>
    /// <param name="checkpoint">資料夾目前的檢查點。</param>
    /// <param name="openedUidValidity">回報 VANISHED 的那次開啟的 UIDVALIDITY。</param>
    /// <param name="vanished">VANISHED 回報的 UID。</param>
    /// <returns>要移除的副本的 UID，由小到大。</returns>
    public static IReadOnlyList<uint> RemovalsForVanished(SyncCheckpoint? checkpoint, uint openedUidValidity, IEnumerable<uint> vanished)
    {
        ArgumentNullException.ThrowIfNull(vanished);
        if (checkpoint?.SyncedRange is not { } synced || checkpoint.UidValidity != openedUidValidity)
        {
            return [];
        }

        return [.. vanished.Where(synced.Contains).Distinct().Order()];
    }

    /// <summary>
    /// 檢查並整理本機最新的副本：都在檢查點的已同步範圍內、不重複、個數是 <c>min(400, 副本數)</c>，由大到小排列。
    /// 個數對不上通常表示查詢沒有限制在已同步範圍與檢查點的世代，或與副本數不是同一個條件。
    /// </summary>
    private static ImmutableArray<uint> NewestLocalUids(FolderRoundInput input)
    {
        UidRange? synced = input.Checkpoint?.SyncedRange;
        ImmutableArray<uint> newest = [.. input.NewestLocalUids.Distinct().OrderDescending()];
        int expected = Math.Min(ShallowScanSize, input.LocalCopyCount);
        if (newest.Length != input.NewestLocalUids.Count || newest.Length != expected)
        {
            throw new ArgumentException(
                $"NewestLocalUids must hold the {expected} highest distinct UIDs of the local copies in the synced range, not {input.NewestLocalUids.Count}.",
                nameof(input));
        }

        if (newest.Any(uid => synced?.Contains(uid) != true))
        {
            throw new ArgumentException("NewestLocalUids must lie inside the synced range of the checkpoint.", nameof(input));
        }

        return newest;
    }

    /// <summary>核對掃描是否到期：沒有核對過，或距上次超過 24 小時。</summary>
    public static bool VerificationDue(DateTimeOffset? verifiedAt, DateTimeOffset now) =>
        verifiedAt is not { } last || now - last > VerificationInterval;

    /// <summary>
    /// 規劃一個資料夾這一輪的步驟。<paramref name="server"/> 一定有 UIDNEXT（回報的值或估計值）；
    /// <paramref name="newestLocalUids"/> 是已同步範圍中本機最新的副本，由大到小。
    /// </summary>
    internal static ImmutableList<SyncStep> Plan(
        SyncCheckpoint? checkpoint,
        FolderServerState server,
        ServerCapabilities capabilities,
        SyncPass pass,
        FolderScanMemory memory,
        int localCopyCount,
        uint? highestLocalUid,
        ImmutableArray<uint> newestLocalUids,
        DateTimeOffset now)
    {
        uint serverUidNext = server.UidNext ?? throw new ArgumentException("Planning needs the server UIDNEXT or its estimate.", nameof(server));
        var steps = ImmutableList.CreateBuilder<SyncStep>();
        bool condStore = capabilities.CondStore || capabilities.QResync;
        ulong? serverModSeq = UsableModSeq(server, condStore);
        uint? limit = capabilities.MessageLimit;
        uint fetchBatch = Cap(FetchBatchSize, limit);

        // 世代：沒有檢查點、UIDVALIDITY 改變，或伺服器回報的 UIDNEXT 變小。估計的 UIDNEXT 在最新的郵件被刪除時本來就會變小，不能據以判斷
        SyncCheckpoint cp;
        if (checkpoint is null
            || checkpoint.UidValidity != server.UidValidity
            || (!server.UidNextEstimated && serverUidNext < checkpoint.UidNext))
        {
            bool removeAll = checkpoint is not null && checkpoint.UidValidity == server.UidValidity;
            cp = new SyncCheckpoint(server.UidValidity, serverUidNext, serverUidNext, serverModSeq, verifiedAt: null);
            steps.Add(new ResetGenerationStep(cp, removeAll));
            localCopyCount = 0;
            highestLocalUid = null;
            newestLocalUids = [];
        }
        else
        {
            cp = checkpoint;
        }

        // 伺服器的 MODSEQ 小於基準（從備份還原等）：清除基準並排定核對掃描
        ulong? baseline = cp.HighestModSeq;
        DateTimeOffset? verifiedAt = cp.VerifiedAt;
        if (baseline is { } previous && serverModSeq is { } reported && reported < previous)
        {
            steps.Add(new DiscardModSeqBaselineStep());
            baseline = null;
            verifiedAt = null;
        }

        UidRange? synced = cp.SyncedRange;
        bool changesTracked = condStore && baseline is not null && serverModSeq is not null;
        ulong? advanceTo = null;

        // 已同步範圍的變更
        if (synced is { } range)
        {
            if (changesTracked)
            {
                if (serverModSeq > baseline)
                {
                    foreach (UidRange chunk in Chunks(range, limit ?? uint.MaxValue, descending: true))
                    {
                        steps.Add(new FetchFlagsStep(chunk, baseline, capabilities.QResync, SyncStepPurpose.Changes, SyncWritePriority.Sync));
                    }

                    advanceTo = serverModSeq;
                }
            }
            else if (pass == SyncPass.Full && condStore && serverModSeq is not null)
            {
                // 沒有基準：只以淺掃推進基準會漏掉範圍中較舊的郵件在基準之前的變更，所以整個範圍掃描一次之後才建立基準
                AddFlagScan(steps, range, fetchBatch, SyncStepPurpose.BaselineScan, SyncWritePriority.Background);
                advanceTo = serverModSeq;
            }
            else if (pass == SyncPass.Quick)
            {
                // 快速同步是因為資料夾可能有變化才執行的，伺服器沒有 MODSEQ 可比較時一律掃描最新的 100 封
                AddNewestScan(steps, newestLocalUids, QuickScanSize, fetchBatch, SyncStepPurpose.QuickScan, SyncWritePriority.Sync);
            }
            else if (DeepScanDue(memory, server, now))
            {
                AddFlagScan(steps, range, fetchBatch, SyncStepPurpose.DeepScan, SyncWritePriority.Background);
            }
            else if (ShallowScanDue(memory, now))
            {
                AddNewestScan(steps, newestLocalUids, ShallowScanSize, fetchBatch, SyncStepPurpose.ShallowScan, SyncWritePriority.Background);
            }
        }
        else if (serverModSeq is { } modSeq && (baseline is null || modSeq > baseline))
        {
            // 已同步範圍是空的：沒有可能漏掉的變更，之後寫入的郵件都在這一輪開始之後才抓取
            advanceTo = modSeq;
        }

        // 新郵件：由小到大分批；UIDNEXT 是估計值時，延伸到本機最大的 UID，讓抓取途中斷線留下的副本被重新核對
        ulong newUpper = (ulong)serverUidNext - 1;
        if (server.UidNextEstimated && highestLocalUid is { } highest && highest > newUpper)
        {
            newUpper = highest;
        }

        bool newMessages = newUpper >= cp.UidNext;
        if (newMessages)
        {
            foreach (UidRange chunk in Chunks(new UidRange(cp.UidNext, (uint)newUpper), fetchBatch, descending: false))
            {
                steps.Add(new FetchSummariesStep(chunk, null, SyncStepPurpose.NewMessages, SyncWritePriority.Sync));
            }
        }

        // 存在核對：QRESYNC 有基準時由 VANISHED 取得刪除，其他情形都要核對
        if (pass == SyncPass.Full && !(capabilities.QResync && changesTracked))
        {
            if (cp.BackfillComplete)
            {
                if (newMessages)
                {
                    // 新郵件寫入之後才能比較，所以由執行者在那時提供本機的副本數
                    steps.Add(new ComparePresenceStep(server.Count, new UidRange(1, (uint)newUpper)));
                }
                else if (synced is { } compared && server.Count != localCopyCount)
                {
                    AddSearch(steps, compared, limit);
                }
            }
            else if (synced is { } partial && PresenceCheckDue(memory, now))
            {
                // 回補尚未完成：伺服器的郵件數包含尚未同步的郵件，只能比較已同步範圍內的數量
                if (capabilities.ESearch)
                {
                    foreach (UidRange chunk in Chunks(partial, limit ?? uint.MaxValue, descending: true))
                    {
                        steps.Add(new CountUidsStep(chunk, SyncStepPurpose.PresenceCheck, SyncWritePriority.Sync));
                    }
                }
                else
                {
                    AddSearch(steps, partial, limit);
                }
            }
        }

        if (advanceTo is { } target)
        {
            steps.Add(new AdvanceModSeqStep(target));
        }

        // 回補：每輪最多一段，各資料夾輪流
        if (pass == SyncPass.Full && cp.SyncedMinUid > 1)
        {
            uint size = Cap(cp.SyncedMinUid == cp.UidNext ? FirstBackfillSegmentSize : BackfillSegmentSize, limit);
            uint last = cp.SyncedMinUid - 1;
            uint first = last >= size ? last - size + 1 : 1;
            steps.Add(new FetchSummariesStep(new UidRange(first, last), null, SyncStepPurpose.Backfill, SyncWritePriority.Background));
        }

        // 核對掃描：回補完成之後才做
        if (pass == SyncPass.Full && cp.BackfillComplete && VerificationDue(verifiedAt, now))
        {
            if (synced is { } verified)
            {
                AddFlagScan(steps, verified, fetchBatch, SyncStepPurpose.Verification, SyncWritePriority.Background);
            }

            steps.Add(new RecordVerificationStep(now));
        }

        return steps.ToImmutable();
    }

    /// <summary>
    /// 伺服器的 STATUS 沒有回報 UIDNEXT 時，以計數、MODSEQ 與到期的工作決定要不要開啟資料夾取得完整的狀態。
    /// </summary>
    internal static bool NeedsOpenWithoutUidNext(FolderRoundInput input)
    {
        SyncCheckpoint? cp = input.Checkpoint;
        FolderServerState server = input.Server;
        if (cp is null || cp.UidValidity != server.UidValidity)
        {
            return true;
        }

        if (input.Memory.LastServerCounts is not { } last || ServerCounts.Of(server).DiffersFrom(last))
        {
            return true;
        }

        bool condStore = input.Capabilities.CondStore || input.Capabilities.QResync;
        ulong? serverModSeq = UsableModSeq(server, condStore);
        if (serverModSeq is not null && serverModSeq != cp.HighestModSeq)
        {
            return true;
        }

        bool changesTracked = condStore && cp.HighestModSeq is not null && serverModSeq is not null;
        bool hasRange = cp.SyncedRange is not null;
        bool hasCopies = input.NewestLocalUids.Count > 0;
        if (input.Pass == SyncPass.Quick)
        {
            return hasCopies && !changesTracked;
        }

        return !cp.BackfillComplete
            || VerificationDue(cp.VerifiedAt, input.Now)
            || (hasRange && !changesTracked && DeepScanDue(input.Memory, server, input.Now))
            || (hasCopies && !changesTracked && ShallowScanDue(input.Memory, input.Now))
            || (!(input.Capabilities.QResync && changesTracked) && server.Count != input.LocalCopyCount);
    }

    /// <summary>把範圍切成每段不超過 <paramref name="size"/> 個 UID 的區間。</summary>
    internal static IEnumerable<UidRange> Chunks(UidRange range, uint size, bool descending)
    {
        if (descending)
        {
            uint last = range.Last;
            while (true)
            {
                uint first = last - range.First + 1 > size ? last - size + 1 : range.First;
                yield return new UidRange(first, last);
                if (first == range.First)
                {
                    yield break;
                }

                last = first - 1;
            }
        }

        uint start = range.First;
        while (true)
        {
            uint end = range.Last - start + 1 > size ? start + size - 1 : range.Last;
            yield return new UidRange(start, end);
            if (end == range.Last)
            {
                yield break;
            }

            start = end + 1;
        }
    }

    /// <summary>補上本機缺少的副本：一組 UID 依個數分批抓取完整摘要。</summary>
    internal static IEnumerable<FetchSummariesStep> RepairSteps(IEnumerable<uint> uids, uint? limit, SyncStepPurpose purpose, SyncWritePriority priority)
    {
        uint[] sorted = [.. uids.Distinct().Order()];
        int batch = (int)Cap(FetchBatchSize, limit);
        for (int start = 0; start < sorted.Length; start += batch)
        {
            uint[] part = sorted[start..Math.Min(sorted.Length, start + batch)];
            yield return new FetchSummariesStep(new UidRange(part[0], part[^1]), part, purpose, priority);
        }
    }

    /// <summary>以 <c>UID SEARCH UID</c> 取得範圍內存在的 UID，每個命令不超過 10,000 個 UID 與 MESSAGELIMIT。</summary>
    internal static IEnumerable<SearchUidsStep> SearchSteps(UidRange range, uint? limit, SyncStepPurpose purpose, SyncWritePriority priority) =>
        Chunks(range, Cap(SearchBatchSize, limit), descending: true).Select(chunk => new SearchUidsStep(chunk, purpose, priority));

    private static void AddSearch(ImmutableList<SyncStep>.Builder steps, UidRange range, uint? limit) =>
        steps.AddRange(SearchSteps(range, limit, SyncStepPurpose.PresenceCheck, SyncWritePriority.Sync));

    private static void AddFlagScan(ImmutableList<SyncStep>.Builder steps, UidRange range, uint batch, SyncStepPurpose purpose, SyncWritePriority priority)
    {
        foreach (UidRange chunk in Chunks(range, batch, descending: true))
        {
            steps.Add(new FetchFlagsStep(chunk, null, vanished: false, purpose, priority));
        }
    }

    /// <summary>
    /// 以 UID 集合抓取本機最新的 <paramref name="count"/> 個副本的旗標，由大到小每批不超過 <paramref name="batch"/> 個。
    /// 以數值範圍取最大的幾百個 UID 在 UID 稀疏的資料夾只涵蓋很少的郵件，所以依本機實際的副本取。
    /// </summary>
    private static void AddNewestScan(
        ImmutableList<SyncStep>.Builder steps, ImmutableArray<uint> newestLocalUids, int count, uint batch, SyncStepPurpose purpose, SyncWritePriority priority)
    {
        foreach (uint[] chunk in newestLocalUids.Take(count).Chunk((int)batch))
        {
            steps.Add(new FetchFlagsStep([.. chunk.Order()], purpose, priority));
        }
    }

    private static uint Cap(uint size, uint? limit) => limit is { } max && max < size ? max : size;

    /// <summary>可以當成基準的 HIGHESTMODSEQ：伺服器有 CONDSTORE，而且值可以存進檢查點。</summary>
    private static ulong? UsableModSeq(FolderServerState server, bool condStore) =>
        condStore && server.HighestModSeq is { } value && value <= long.MaxValue ? value : null;

    private static bool ShallowScanDue(FolderScanMemory memory, DateTimeOffset now) =>
        memory.LastShallowScanAt is not { } last || now - last > ShallowScanInterval;

    private static bool DeepScanDue(FolderScanMemory memory, FolderServerState server, DateTimeOffset now) =>
        (memory.LastDeepScanAt is not { } last || now - last > DeepScanInterval)
        && (memory.CountsAtLastDeepScan is not { } counts || ServerCounts.Of(server).DiffersFrom(counts));

    private static bool PresenceCheckDue(FolderScanMemory memory, DateTimeOffset now) =>
        memory.LastPresenceCheckAt is not { } last || now - last > PresenceCheckInterval;
}
