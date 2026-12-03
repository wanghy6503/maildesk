using MailDesk.Core.Sync;

namespace MailDesk.Core.Tests.Sync.Model;

/// <summary>
/// 淺掃與快速同步的掃描必須涵蓋本機最新的副本，UID 稀疏時也一樣：一組掃描都完整完成時，掃描過的 UID 包含這一輪開始時
/// 本機最新的 400 個（快速同步 100 個）副本；每一批完整的回應寫入後，這一批中伺服器與本機都有的郵件旗標相同。
/// 兩者合起來就是「最新 400 封之內的旗標變更，在下一次淺掃之後反映到本機」。
/// </summary>
internal sealed class ScanCoverage(ModelFolder server, ModelLocalFolder local, uint[] newestAtStart)
{
    private readonly Dictionary<SyncStepPurpose, HashSet<uint>> _covered = [];
    private readonly HashSet<SyncStepPurpose> _incomplete = [];

    /// <summary>一個步驟的結果寫入之後呼叫。</summary>
    public void After(SyncStep step, StepResult result, LocalCopies copies, FolderRound next)
    {
        SyncStepPurpose purpose = step.Purpose;
        if (purpose is not (SyncStepPurpose.ShallowScan or SyncStepPurpose.QuickScan))
        {
            return;
        }

        if (!_covered.TryGetValue(purpose, out HashSet<uint>? covered))
        {
            covered = [];
            _covered[purpose] = covered;
        }

        if (!result.Complete)
        {
            _incomplete.Add(purpose);
        }
        else if (step is FetchFlagsStep flags)
        {
            // 以數值範圍抓取時，涵蓋的是範圍中本機實際有的副本
            IEnumerable<uint> scanned = flags.Uids ?? (IEnumerable<uint>?)copies.Uids ?? [];
            foreach (uint uid in scanned)
            {
                covered.Add(uid);
                if (local.Checkpoint?.UidValidity == server.UidValidity
                    && server.Messages.TryGetValue(uid, out ModelMessage? message)
                    && local.FlagsOf(uid) is int flagsOfCopy
                    && flagsOfCopy != message.Flags)
                {
                    throw new InvalidOperationException(
                        $"{server.Name}: the {purpose} fetched UID {uid} but the copy has flags {flagsOfCopy}, the server {message.Flags}.");
                }
            }
        }

        if (_incomplete.Contains(purpose) || next.RemainingSteps.Any(remaining => remaining.Purpose == purpose))
        {
            return;
        }

        int expected = purpose == SyncStepPurpose.ShallowScan ? SyncPlanner.ShallowScanSize : SyncPlanner.QuickScanSize;
        uint[] missing = [.. newestAtStart.Take(expected).Where(uid => !covered.Contains(uid))];
        if (missing.Length > 0)
        {
            throw new InvalidOperationException(
                $"{server.Name}: the {purpose} left {missing.Length} of the newest {expected} local copies unscanned, e.g. [{string.Join(",", missing.Take(10))}].");
        }
    }
}
