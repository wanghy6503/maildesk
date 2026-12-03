using MailDesk.Core.Sync;

namespace MailDesk.Core.Tests.Sync.Model;

/// <summary>模型伺服器的能力與特性。</summary>
internal sealed record ModelProfile(bool QResync, bool CondStore, bool ESearch, uint? MessageLimit, bool ReportsUidNext, bool ModSeqQuirk)
{
    public ServerCapabilities Capabilities => new()
    {
        CondStore = CondStore || QResync,
        QResync = QResync,
        ESearch = ESearch,
        MessageLimit = MessageLimit,
    };

    public override string ToString() =>
        $"{(QResync ? "QRESYNC" : CondStore ? "CONDSTORE" : "plain")}"
        + $"{(ESearch ? "+ESEARCH" : string.Empty)}"
        + $"{(MessageLimit is { } limit ? $"+MESSAGELIMIT={limit}" : string.Empty)}"
        + $"{(ReportsUidNext ? string.Empty : "+no-UIDNEXT")}"
        + $"{(ModSeqQuirk ? "+modseq-0" : string.Empty)}";
}

/// <summary>伺服器上的一封郵件：識別（同一封郵件在重建後的新世代中相同）、旗標與最後一次改變的 mod-sequence。</summary>
internal sealed record ModelMessage(int Identity, int Flags, ulong ModSeq);

/// <summary>回應中的一封郵件。</summary>
internal readonly record struct ModelSummary(uint Uid, int Identity, int Flags);

/// <summary>
/// 記憶體內的 IMAP 資料夾：UIDVALIDITY、UIDNEXT、HIGHESTMODSEQ、每封郵件的旗標與 MODSEQ，以及刪除的紀錄（VANISHED 用）。
/// 任何改變都推進 HIGHESTMODSEQ；同一個世代中 UID 不重複使用。
/// </summary>
internal sealed class ModelFolder(string name, uint uidValidity)
{
    private readonly List<(uint Uid, ulong ModSeq)> _expunged = [];

    public string Name { get; } = name;

    public uint UidValidity { get; private set; } = uidValidity;

    public uint UidNext { get; private set; } = 1;

    public ulong HighestModSeq { get; private set; } = 1;

    public SortedDictionary<uint, ModelMessage> Messages { get; } = [];

    public int Unseen => Messages.Values.Count(message => (message.Flags & 1) == 0);

    public uint Append(int identity, int flags)
    {
        uint uid = UidNext++;
        Messages[uid] = new ModelMessage(identity, flags, ++HighestModSeq);
        return uid;
    }

    /// <summary>UIDNEXT 前進但沒有留下郵件：郵件在被看到之前就已刪除。</summary>
    public void SkipUids(uint count)
    {
        UidNext += count;
        HighestModSeq++;
    }

    public void Expunge(uint uid)
    {
        Messages.Remove(uid);
        _expunged.Add((uid, ++HighestModSeq));
    }

    public void SetFlags(uint uid, int flags) => Messages[uid] = Messages[uid] with { Flags = flags, ModSeq = ++HighestModSeq };

    /// <summary>刪除後以新的 UIDVALIDITY 重建：UID 從 1 重新編號。</summary>
    public void Recreate(uint newUidValidity, IEnumerable<(int Identity, int Flags)> messages)
    {
        UidValidity = newUidValidity;
        UidNext = 1;
        HighestModSeq = 1;
        Messages.Clear();
        _expunged.Clear();
        foreach ((int identity, int flags) in messages)
        {
            Append(identity, flags);
        }
    }

    public uint MaxUid => Messages.Count == 0 ? 0 : Messages.Keys.Max();

    /// <summary>自 <paramref name="modSeq"/> 之後被刪除、在範圍內的 UID。</summary>
    public IEnumerable<uint> ExpungedSince(ulong modSeq, UidRange range) =>
        _expunged.Where(entry => entry.ModSeq > modSeq && range.Contains(entry.Uid)).Select(entry => entry.Uid);

    /// <summary>範圍內任何時候被刪除過的 UID（伺服器可以多回報較早被刪除的 UID）。</summary>
    public IEnumerable<uint> ExpungedEver(UidRange range) => _expunged.Where(entry => range.Contains(entry.Uid)).Select(entry => entry.Uid);
}

/// <summary>
/// 依能力回應 STATUS、EXAMINE、旗標摘要、完整摘要與 UID SEARCH 的模型伺服器。只讀取，不改變郵件；
/// 範圍超過 MESSAGELIMIT 時擲出例外，代表規劃違反了限制。
/// </summary>
internal sealed class ModelServer(ModelProfile profile, Random random)
{
    public ModelProfile Profile { get; } = profile;

    public List<ModelFolder> Folders { get; } = [];

    /// <summary>模擬特例：伺服器偶爾不回報 HIGHESTMODSEQ（第一次以 CONDSTORE 開啟只被 APPEND 過的信箱）。</summary>
    public bool QuirksEnabled { get; set; } = true;

    public FolderServerState Status(ModelFolder folder) =>
        new(folder.UidValidity, Profile.ReportsUidNext ? folder.UidNext : null, false, ReportedModSeq(folder), folder.Messages.Count, folder.Unseen);

    public FolderServerState Examine(ModelFolder folder)
    {
        bool estimated = !Profile.ReportsUidNext;
        uint uidNext = estimated ? folder.MaxUid + 1 : folder.UidNext;
        return new FolderServerState(folder.UidValidity, uidNext, estimated, ReportedModSeq(folder), folder.Messages.Count, unseen: null);
    }

    public (List<ModelSummary> Items, List<uint> Vanished) FetchFlags(ModelFolder folder, UidRange range, ulong? changedSince, bool vanished)
    {
        CheckLimit(range.Count);
        if (changedSince is not null && !(Profile.CondStore || Profile.QResync))
        {
            throw new InvalidOperationException("CHANGEDSINCE was sent to a server without CONDSTORE.");
        }

        if (vanished && (changedSince is null || !Profile.QResync))
        {
            throw new InvalidOperationException("VANISHED needs QRESYNC and CHANGEDSINCE.");
        }

        List<ModelSummary> items = [.. InRange(folder, range)
            .Where(pair => changedSince is not { } since || pair.Value.ModSeq > since)
            .Select(pair => new ModelSummary(pair.Key, pair.Value.Identity, pair.Value.Flags))];
        List<uint> gone = [];
        if (vanished)
        {
            // 伺服器可以多回報較早被刪除的 UID，但一定不包含仍存在的郵件
            IEnumerable<uint> reported = random.Next(4) == 0 ? folder.ExpungedEver(range) : folder.ExpungedSince(changedSince!.Value, range);
            gone = [.. reported.Distinct().Order()];
        }

        return (items, gone);
    }

    /// <summary>以 UID 集合抓取旗標摘要；MESSAGELIMIT 以集合的 UID 數計算。</summary>
    public List<ModelSummary> FetchFlags(ModelFolder folder, IReadOnlyList<uint> uids)
    {
        CheckLimit((uint)uids.Count);
        return [.. uids.Where(folder.Messages.ContainsKey).Select(uid => new ModelSummary(uid, folder.Messages[uid].Identity, folder.Messages[uid].Flags))];
    }

    public List<ModelSummary> FetchSummaries(ModelFolder folder, UidRange range, IReadOnlyList<uint>? uids)
    {
        CheckLimit(uids is null ? range.Count : (uint)uids.Count);
        IEnumerable<KeyValuePair<uint, ModelMessage>> selected = uids is null
            ? InRange(folder, range)
            : uids.Where(folder.Messages.ContainsKey).Select(uid => new KeyValuePair<uint, ModelMessage>(uid, folder.Messages[uid]));
        return [.. selected.Select(pair => new ModelSummary(pair.Key, pair.Value.Identity, pair.Value.Flags))];
    }

    public List<uint> Search(ModelFolder folder, UidRange range)
    {
        CheckLimit(range.Count);
        if (range.Count > SyncPlanner.SearchBatchSize)
        {
            throw new InvalidOperationException($"UID SEARCH over {range.Count} UIDs exceeds the per-command limit.");
        }

        return [.. InRange(folder, range).Select(pair => pair.Key)];
    }

    public int Count(ModelFolder folder, UidRange range)
    {
        CheckLimit(range.Count);
        if (!Profile.ESearch)
        {
            throw new InvalidOperationException("SEARCH RETURN (COUNT) was sent to a server without ESEARCH.");
        }

        return InRange(folder, range).Count();
    }

    private static IEnumerable<KeyValuePair<uint, ModelMessage>> InRange(ModelFolder folder, UidRange range) =>
        folder.Messages.Where(pair => range.Contains(pair.Key));

    private ulong? ReportedModSeq(ModelFolder folder) =>
        !(Profile.CondStore || Profile.QResync) ? null
        : Profile.ModSeqQuirk && QuirksEnabled && random.Next(5) == 0 ? null
        : folder.HighestModSeq;

    private void CheckLimit(uint count)
    {
        if (Profile.MessageLimit is { } limit && count > limit)
        {
            throw new InvalidOperationException($"A command covering {count} UIDs exceeds MESSAGELIMIT={limit}.");
        }
    }
}
