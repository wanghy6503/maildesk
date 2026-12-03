using MailDesk.Core.Sync;

namespace MailDesk.Core.Tests.Sync;

/// <summary>規劃與套用測試共用的輸入。</summary>
internal static class SyncTestKit
{
    public static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    public static ServerCapabilities Plain { get; } = new();

    public static ServerCapabilities CondStore { get; } = new() { CondStore = true };

    public static ServerCapabilities QResync { get; } = new() { CondStore = true, QResync = true };

    /// <summary>剛做完淺掃、深掃與數量核對，沒有任何計時的工作到期。</summary>
    public static FolderScanMemory Quiet(int count = 500, int? unseen = 0) => new()
    {
        LastShallowScanAt = Now - TimeSpan.FromMinutes(1),
        LastDeepScanAt = Now - TimeSpan.FromMinutes(1),
        CountsAtLastDeepScan = new ServerCounts(count, unseen),
        LastPresenceCheckAt = Now - TimeSpan.FromMinutes(1),
        LastServerCounts = new ServerCounts(count, unseen),
    };

    public static FolderServerState Server(uint uidNext = 501, ulong? modSeq = null, int count = 500, int? unseen = 0, uint uidValidity = 7, bool estimated = false) =>
        new(uidValidity, uidNext, estimated, modSeq, count, unseen);

    public static FolderServerState StatusWithoutUidNext(ulong? modSeq = null, int count = 500, int? unseen = 0, uint uidValidity = 7) =>
        new(uidValidity, null, false, modSeq, count, unseen);

    /// <summary>預設是回補已完成、一小時前核對過的檢查點；<paramref name="verified"/> 為 false 時沒有核對時間。</summary>
    public static SyncCheckpoint Synced(
        uint uidNext = 501, uint syncedMin = 1, ulong? modSeq = null, DateTimeOffset? verifiedAt = null, bool verified = true, uint uidValidity = 7) =>
        new(uidValidity, uidNext, syncedMin, modSeq, verifiedAt ?? (verified ? Now - TimeSpan.FromHours(1) : null));

    /// <param name="checkpoint">檢查點。</param>
    /// <param name="server">伺服器狀態。</param>
    /// <param name="capabilities">能力。</param>
    /// <param name="pass">快速同步或完整的一輪。</param>
    /// <param name="memory">記憶體中的掃描狀態；預設沒有到期的工作。</param>
    /// <param name="localCount">已同步範圍中的副本數；預設等於伺服器的郵件數。</param>
    /// <param name="highestLocalUid">本機最大的 UID。</param>
    /// <param name="newest">本機最新的副本；預設是已同步範圍頂端連續的 UID（UID 不稀疏）。</param>
    public static FolderRound Start(
        SyncCheckpoint? checkpoint,
        FolderServerState server,
        ServerCapabilities capabilities,
        SyncPass pass = SyncPass.Full,
        FolderScanMemory? memory = null,
        int? localCount = null,
        uint? highestLocalUid = null,
        IReadOnlyCollection<uint>? newest = null)
    {
        int count = localCount ?? server.Count;
        return SyncPlanner.StartRound(new FolderRoundInput
        {
            Checkpoint = checkpoint,
            Server = server,
            Capabilities = capabilities,
            Pass = pass,
            Memory = memory ?? Quiet(server.Count, server.Unseen),
            LocalCopyCount = count,
            HighestLocalUid = highestLocalUid,
            NewestLocalUids = newest ?? DenseNewest(checkpoint, count),
            Now = Now,
        });
    }

    /// <summary>已同步範圍頂端連續的 <c>min(400, count)</c> 個 UID。</summary>
    public static uint[] DenseNewest(SyncCheckpoint? checkpoint, int count) =>
        checkpoint?.SyncedRange is not { } range
            ? []
            : [.. Enumerable.Range(0, Math.Min(SyncPlanner.ShallowScanSize, count)).Select(offset => range.Last - (uint)offset)];

    /// <summary>旗標摘要的 UID 集合，依步驟的順序串接。</summary>
    public static uint[] ScannedUids(FolderRound round, SyncStepPurpose purpose) =>
        [.. round.RemainingSteps.OfType<FetchFlagsStep>().Where(step => step.Purpose == purpose).SelectMany(step => step.Uids ?? [])];

    /// <summary>步驟的簡短寫法，讓斷言一眼看出順序與範圍。</summary>
    public static string Describe(SyncStep step) => step switch
    {
        ResetGenerationStep reset =>
            $"Reset V{reset.NewCheckpoint.UidValidity} [{reset.NewCheckpoint.SyncedMinUid},{reset.NewCheckpoint.UidNext}) M{reset.NewCheckpoint.HighestModSeq?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"}{(reset.RemoveAllCopies ? " all" : string.Empty)}",
        FetchFlagsStep { Uids: { } uids } flags => $"Flags {flags.Purpose} {uids.Count} of {flags.Range}",
        FetchFlagsStep flags =>
            $"Flags {flags.Purpose} {flags.Range}{(flags.ChangedSince is { } since ? $" since {since}" : string.Empty)}{(flags.Vanished ? " vanished" : string.Empty)}",
        FetchSummariesStep { Uids: { } uids } summaries => $"Summaries {summaries.Purpose} {{{string.Join(",", uids)}}}",
        FetchSummariesStep summaries => $"Summaries {summaries.Purpose} {summaries.Range}",
        SearchUidsStep search => $"Search {search.Range}",
        CountUidsStep count => $"Count {count.Range}",
        ComparePresenceStep compare => $"Compare {compare.ServerCount} {compare.SyncedRange}",
        DiscardModSeqBaselineStep => "DiscardModSeq",
        AdvanceModSeqStep advance => $"Advance {advance.ModSeq}",
        RecordVerificationStep => "RecordVerification",
        OpenFolderStep => "Open",
        _ => step.GetType().Name,
    };

    public static string[] Plan(FolderRound round) => [.. round.RemainingSteps.Select(Describe)];

    public static LocalCopies Local(params uint[] uids) => LocalCopies.Listed(uids);

    /// <summary>以完整的結果套用目前的步驟（只寫入資料庫的步驟以 Done，數量以本機相同的數量）。</summary>
    public static StepOutcome ApplyComplete(FolderRound round, params uint[] uids)
    {
        SyncStep step = round.Current!;
        StepResult result = step switch
        {
            FetchFlagsStep or FetchSummariesStep => StepResult.Fetched(uids, complete: true),
            SearchUidsStep => StepResult.Searched(uids, complete: true),
            CountUidsStep => StepResult.Counted(uids.Length, complete: true),
            _ => StepResult.Done,
        };
        LocalCopies local = step.LocalCopiesNeeded switch
        {
            LocalCopiesNeeded.Uids => LocalCopies.Listed(uids),
            LocalCopiesNeeded.Count => LocalCopies.Counted(uids.Length),
            _ => LocalCopies.None,
        };
        return round.Apply(result, local);
    }

    /// <summary>以完整的結果執行到這一輪結束（本機與伺服器一致）。</summary>
    public static FolderRound RunToEnd(FolderRound round)
    {
        while (round.Current is not null)
        {
            round = ApplyComplete(round).Next;
        }

        return round;
    }
}
