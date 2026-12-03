using MailDesk.Core.Sync;

namespace MailDesk.Core.Tests.Sync.Model;

/// <summary>本機的一份副本：以世代與 UID 識別，帶有郵件的識別與旗標。</summary>
internal sealed record LocalCopy(int Identity, int Flags);

/// <summary>
/// 一個資料夾已寫入（已提交）的本機狀態：檢查點與副本。當機時只有這些留下。
/// </summary>
internal sealed class ModelLocalFolder
{
    public SyncCheckpoint? Checkpoint { get; set; }

    public Dictionary<(uint Generation, uint Uid), LocalCopy> Copies { get; } = [];

    /// <summary>檢查點世代中、UID 在範圍內的副本。</summary>
    public IEnumerable<uint> UidsIn(UidRange? range) =>
        Checkpoint is not { } checkpoint || range is not { } bounds
            ? []
            : Copies.Keys.Where(key => key.Generation == checkpoint.UidValidity && bounds.Contains(key.Uid)).Select(key => key.Uid);

    public int CountInSyncedRange => UidsIn(Checkpoint?.SyncedRange).Count();

    /// <summary>已同步範圍中、檢查點世代的副本裡 UID 最大的 <paramref name="count"/> 個，由大到小。</summary>
    public uint[] Newest(int count) => [.. UidsIn(Checkpoint?.SyncedRange).OrderDescending().Take(count)];

    /// <summary>一份副本的旗標；沒有這份副本時為 <see langword="null"/>。</summary>
    public int? FlagsOf(uint uid) =>
        Checkpoint is { } checkpoint && Copies.TryGetValue((checkpoint.UidValidity, uid), out LocalCopy? copy) ? copy.Flags : null;

    public uint? HighestUid =>
        Checkpoint is not { } checkpoint ? null
        : Copies.Keys.Where(key => key.Generation == checkpoint.UidValidity).Select(key => (uint?)key.Uid).Max();
}

/// <summary>
/// 一個交易：在提交時一次套用。提交後檢查本機與伺服器之間必須永遠成立的不變條件。
/// </summary>
internal sealed class ModelTransaction
{
    public List<(uint Generation, uint Uid, LocalCopy Copy)> Upserts { get; } = [];

    public List<(uint Generation, uint Uid, int Flags)> FlagUpdates { get; } = [];

    public List<(uint Generation, uint Uid)> Removals { get; } = [];

    public SyncCheckpoint? Checkpoint { get; set; }

    /// <summary>世代重設：移除副本後寫入新的檢查點。</summary>
    public ResetGenerationStep? Reset { get; set; }
}

/// <summary>以模型伺服器的實際內容檢查本機狀態的不變條件。</summary>
internal static class ModelInvariants
{
    /// <summary>
    /// 提交一個交易：不誤刪與已同步範圍只擴大每次都檢查；<paramref name="checkAll"/> 時再檢查所有的不變條件
    /// （執行者在步驟的最後一個交易與當機的時間點要求，也就是每個會留下來的狀態）。
    /// </summary>
    /// <param name="local">本機的資料夾。</param>
    /// <param name="server">提交時伺服器的資料夾。</param>
    /// <param name="transaction">要提交的交易。</param>
    /// <param name="checkAll">提交後檢查所有的不變條件。</param>
    public static void Commit(ModelLocalFolder local, ModelFolder server, ModelTransaction transaction, bool checkAll = true)
    {
        SyncCheckpoint? before = local.Checkpoint;
        if (transaction.Reset is { } reset)
        {
            // 模型伺服器不會在同一個世代中讓 UIDNEXT 變小，所以同一個世代的重設一定是誤判（例如以估計值判斷）
            if (before is not null && before.UidValidity == reset.NewCheckpoint.UidValidity && server.UidValidity == before.UidValidity)
            {
                throw new InvalidOperationException($"{server.Name}: the generation {before.UidValidity} was reset although the server never changed it.");
            }

            foreach ((uint Generation, uint Uid) key in local.Copies.Keys.ToList())
            {
                if (reset.RemoveAllCopies || key.Generation != reset.NewCheckpoint.UidValidity)
                {
                    local.Copies.Remove(key);
                }
            }
        }

        foreach ((uint generation, uint uid) in transaction.Removals)
        {
            // 不誤刪：伺服器上目前世代仍存在的郵件，副本不得被移除
            if (server.UidValidity == generation && server.Messages.ContainsKey(uid))
            {
                throw new InvalidOperationException($"{server.Name}: the copy of UID {uid} was removed while the message still exists on the server.");
            }

            local.Copies.Remove((generation, uid));
        }

        foreach ((uint generation, uint uid, LocalCopy copy) in transaction.Upserts)
        {
            local.Copies[(generation, uid)] = copy;
        }

        foreach ((uint generation, uint uid, int flags) in transaction.FlagUpdates)
        {
            if (local.Copies.TryGetValue((generation, uid), out LocalCopy? copy))
            {
                local.Copies[(generation, uid)] = copy with { Flags = flags };
            }
        }

        if (transaction.Checkpoint is { } checkpoint)
        {
            CheckProgress(server.Name, before, checkpoint, transaction.Reset is not null);
            local.Checkpoint = checkpoint;
        }

        if (checkAll)
        {
            Check(local, server);
        }
    }

    /// <summary>已同步的範圍除了世代重設以外只擴大；世代只在重設時改變。</summary>
    private static void CheckProgress(string name, SyncCheckpoint? before, SyncCheckpoint after, bool reset)
    {
        if (reset || before is null)
        {
            if (!reset)
            {
                throw new InvalidOperationException($"{name}: a checkpoint was created without a generation reset.");
            }

            return;
        }

        if (after.UidValidity != before.UidValidity)
        {
            throw new InvalidOperationException($"{name}: the generation changed without a generation reset.");
        }

        if (after.UidNext < before.UidNext || after.SyncedMinUid > before.SyncedMinUid)
        {
            throw new InvalidOperationException(
                $"{name}: the synced range shrank from [{before.SyncedMinUid}, {before.UidNext}) to [{after.SyncedMinUid}, {after.UidNext}).");
        }
    }

    /// <summary>必須在每次提交後成立的條件。</summary>
    public static void Check(ModelLocalFolder local, ModelFolder server)
    {
        if (local.Checkpoint is not { } checkpoint)
        {
            if (local.Copies.Count > 0)
            {
                throw new InvalidOperationException($"{server.Name}: copies exist without a checkpoint.");
            }

            return;
        }

        // 每個副本都屬於檢查點的世代
        foreach ((uint generation, uint uid) in local.Copies.Keys)
        {
            if (generation != checkpoint.UidValidity)
            {
                throw new InvalidOperationException($"{server.Name}: copy {generation}/{uid} is not of the checkpoint generation {checkpoint.UidValidity}.");
            }
        }

        if (server.UidValidity != checkpoint.UidValidity)
        {
            return;
        }

        if (checkpoint.HighestModSeq is { } baseline && baseline > server.HighestModSeq)
        {
            throw new InvalidOperationException($"{server.Name}: the MODSEQ baseline {baseline} is ahead of the server {server.HighestModSeq}.");
        }

        foreach ((uint uid, ModelMessage message) in server.Messages)
        {
            bool synced = uid >= checkpoint.SyncedMinUid && uid < checkpoint.UidNext;
            bool has = local.Copies.TryGetValue((checkpoint.UidValidity, uid), out LocalCopy? copy);

            // 不漏信：已同步範圍中伺服器上存在的郵件都已寫入副本
            if (synced && !has)
            {
                throw new InvalidOperationException(
                    $"{server.Name}: UID {uid} exists on the server inside the synced range [{checkpoint.SyncedMinUid}, {checkpoint.UidNext}) but has no copy.");
            }

            if (has && copy!.Identity != message.Identity)
            {
                throw new InvalidOperationException($"{server.Name}: the copy of UID {uid} is message {copy.Identity}, the server has {message.Identity}.");
            }

            // MODSEQ 的意義：已同步範圍中的旗標至少反映到基準
            if (synced && checkpoint.HighestModSeq is { } modSeq && message.ModSeq <= modSeq && copy!.Flags != message.Flags)
            {
                throw new InvalidOperationException(
                    $"{server.Name}: UID {uid} changed at MODSEQ {message.ModSeq} <= baseline {modSeq} but the copy has flags {copy.Flags}, the server {message.Flags}.");
            }
        }
    }

    /// <summary>停止變異並收斂之後：本機的副本與伺服器完全一致。</summary>
    public static void CheckConverged(ModelLocalFolder local, ModelFolder server, bool flags)
    {
        SyncCheckpoint checkpoint = local.Checkpoint
            ?? throw new InvalidOperationException($"{server.Name}: no checkpoint after convergence.");
        if (checkpoint.UidValidity != server.UidValidity || !checkpoint.BackfillComplete || checkpoint.UidNext <= server.MaxUid)
        {
            throw new InvalidOperationException(
                $"{server.Name}: checkpoint {checkpoint.UidValidity} [{checkpoint.SyncedMinUid}, {checkpoint.UidNext}) does not cover generation {server.UidValidity} up to UID {server.MaxUid}.");
        }

        var expected = server.Messages.ToDictionary(pair => pair.Key, pair => pair.Value);
        foreach (((uint _, uint uid), LocalCopy copy) in local.Copies)
        {
            if (!expected.TryGetValue(uid, out ModelMessage? message))
            {
                throw new InvalidOperationException($"{server.Name}: the local copy of UID {uid} no longer exists on the server.");
            }

            if (flags && copy.Flags != message.Flags)
            {
                throw new InvalidOperationException($"{server.Name}: UID {uid} has flags {copy.Flags} locally and {message.Flags} on the server.");
            }
        }

        if (local.Copies.Count != expected.Count)
        {
            throw new InvalidOperationException($"{server.Name}: {local.Copies.Count} local copies, {expected.Count} messages on the server.");
        }
    }
}
