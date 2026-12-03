using System.Globalization;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;

namespace MailDesk.Core.Tests.Sync.Model;

/// <summary>
/// 測試用的同步執行迴圈：依規劃的步驟對模型伺服器下命令、以套用函式的輸出寫入本機（可分成多個交易）。
/// 隨機穿插伺服器的變異、不完整的回應、抓取途中斷線、步驟之間與交易之間的當機。停止變異後再執行有限的幾輪，
/// 本機必須與伺服器完全一致。
/// </summary>
internal sealed class ModelSyncRunner
{
    private const double MutationChance = 0.3;
    private const double TruncateChance = 0.07;
    private const double DisconnectChance = 0.04;
    private const double CrashBetweenStepsChance = 0.025;
    private const double CrashBetweenTransactionsChance = 0.05;

    private static readonly (string Name, FolderRole Role)[] FolderLayout =
        [("Trash", FolderRole.Trash), ("INBOX", FolderRole.Inbox), ("Archive", FolderRole.General)];

    private readonly Random _random;
    private readonly ModelServer _server;
    private readonly ServerCapabilities _capabilities;
    private readonly Dictionary<ModelFolder, ModelLocalFolder> _local = [];
    private readonly Dictionary<ModelFolder, FolderScanMemory> _memory = [];
    private readonly Dictionary<ModelFolder, SyncedFolder> _synced = [];
    private readonly List<string> _log = [];
    private readonly List<uint> _pendingVanished = [];
    private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private bool _faults = true;
    private int _nextIdentity = 1;
    private uint _nextUidValidity = 100;
    private ModelFolder? _selected;
    private uint _selectedUidValidity;

    public ModelSyncRunner(int seed, ModelProfile profile)
    {
        Seed = seed;
        Profile = profile;
        _random = new Random(seed);
        _server = new ModelServer(profile, _random);
        _capabilities = profile.Capabilities;
        long id = 1;
        foreach ((string name, FolderRole role) in FolderLayout)
        {
            var folder = new ModelFolder(name, _nextUidValidity++);
            _server.Folders.Add(folder);
            _local[folder] = new ModelLocalFolder();
            _memory[folder] = FolderScanMemory.AfterStart(_now);
            _synced[folder] = new SyncedFolder(new FolderId(id++), role, name);
            Populate(folder, _random.Next(0, 1200));
        }
    }

    private enum FolderOutcome
    {
        Done,
        MoreWork,
        FolderError,
        Disconnected,
        Crashed,
    }

    public int Seed { get; }

    public ModelProfile Profile { get; }

    /// <summary>套用過的步驟數。</summary>
    public int AppliedSteps { get; private set; }

    /// <summary>執行變異的一輪數，然後停止變異並收斂、檢查一致。</summary>
    public void Run(int rounds)
    {
        try
        {
            for (int round = 0; round < rounds; round++)
            {
                _now += TimeSpan.FromSeconds(_random.Next(0, 300));
                if (_random.Next(25) == 0)
                {
                    _now += TimeSpan.FromHours(25);
                }

                if (_random.Next(5) == 0)
                {
                    ModelFolder inbox = _server.Folders.Single(folder => folder.Name == "INBOX");
                    _log.Add($"round {round} quick sync @{Minutes()}");
                    RunFolder(inbox, SyncPass.Quick);
                }
                else
                {
                    _log.Add($"round {round} full @{Minutes()}");
                    RunFullRound();
                }
            }

            Converge();
        }
        catch (Exception exception)
        {
            const int Tail = 400;
            IEnumerable<string> steps = _log.Count > Tail ? ["...", .. _log.Skip(_log.Count - Tail)] : _log;
            Assert.Fail(
                $"seed {Seed} profile {Profile}: {exception.Message}{Environment.NewLine}{string.Join(Environment.NewLine, steps)}{Environment.NewLine}{exception}");
        }
    }

    private void Converge()
    {
        _faults = false;
        _server.QuirksEnabled = false;
        _log.Add("-- mutations stop --");
        for (int round = 0; round < 400 && RunFullRound(); round++)
        {
            _now += TimeSpan.FromMinutes(3);
        }

        // 淺掃、深掃與數量核對的計時器都到期過一次
        for (int round = 0; round < 6; round++)
        {
            _now += TimeSpan.FromMinutes(3);
            RunFullRound();
        }

        foreach (ModelFolder folder in _server.Folders)
        {
            ModelInvariants.CheckConverged(_local[folder], folder, flags: Profile.CondStore || Profile.QResync);
        }

        // 核對掃描補上兩者皆無時淺掃與深掃沒有涵蓋的旗標變更
        _now += TimeSpan.FromHours(25);
        _log.Add($"-- verification @{Minutes()} --");
        for (int round = 0; round < 10 && RunFullRound(); round++)
        {
            _now += TimeSpan.FromMinutes(3);
        }

        foreach (ModelFolder folder in _server.Folders)
        {
            ModelInvariants.CheckConverged(_local[folder], folder, flags: true);
        }
    }

    /// <summary>完整的一輪；回傳是否有資料夾還有待做的工作。</summary>
    private bool RunFullRound()
    {
        bool more = false;
        foreach (SyncedFolder synced in SyncRoundSchedule.Order(_synced.Values))
        {
            ModelFolder folder = _synced.Single(pair => pair.Value == synced).Key;
            FolderOutcome outcome = RunFolder(folder, SyncPass.Full);
            if (outcome is FolderOutcome.Disconnected or FolderOutcome.Crashed)
            {
                return true;
            }

            more |= outcome is FolderOutcome.MoreWork or FolderOutcome.FolderError;
        }

        return more;
    }

    private FolderOutcome RunFolder(ModelFolder folder, SyncPass pass)
    {
        MaybeMutate();
        ModelLocalFolder local = _local[folder];
        FolderServerState status = _server.Status(folder);
        uint[] newest = local.Newest(SyncPlanner.ShallowScanSize);
        FolderRound round = SyncPlanner.StartRound(new FolderRoundInput
        {
            Checkpoint = local.Checkpoint,
            Server = status,
            Capabilities = _capabilities,
            Pass = pass,
            Memory = _memory[folder],
            LocalCopyCount = local.CountInSyncedRange,
            HighestLocalUid = local.HighestUid,
            NewestLocalUids = newest,
            Now = _now,
        });
        _memory[folder] = round.Memory;
        _log.Add($"  {folder.Name} status {Describe(status)} checkpoint {Describe(local.Checkpoint)}");
        bool opened = false;
        var scans = new ScanCoverage(folder, local, newest);

        while (round.Current is SyncStep step)
        {
            MaybeMutate();
            if (_faults && Roll(CrashBetweenStepsChance))
            {
                Crash();
                return FolderOutcome.Crashed;
            }

            if (step.RequiresOpenFolder && !opened)
            {
                FolderServerState state = _server.Examine(folder);
                _selected = folder;
                _selectedUidValidity = folder.UidValidity;
                _pendingVanished.Clear();
                opened = true;
                round = round.Opened(state);
                _memory[folder] = round.Memory;
                _log.Add($"  {folder.Name} opened {Describe(state)}");
                continue;
            }

            if (step.RequiresOpenFolder && folder.UidValidity != _selectedUidValidity)
            {
                // 選取中的資料夾被重建：伺服器回應錯誤，這個資料夾這一輪略過
                _log.Add($"  {folder.Name} was recreated while selected; the folder is skipped");
                _selected = null;
                return FolderOutcome.FolderError;
            }

            CheckShape(step);
            (StepResult result, List<ModelSummary> data, bool disconnected) = Execute(folder, step);
            LocalCopies copies = step.LocalCopiesNeeded switch
            {
                LocalCopiesNeeded.Uids => LocalCopies.Listed(local.UidsIn(step.LocalRange)),
                LocalCopiesNeeded.Count => LocalCopies.Counted(local.UidsIn(step.LocalRange).Count()),
                _ => LocalCopies.None,
            };
            StepOutcome outcome = round.Apply(result, copies);
            AppliedSteps++;
            _log.Add(
                $"  {folder.Name} {Describe(step)} -> {Describe(result)}{(disconnected ? " DISCONNECTED" : string.Empty)}"
                + $" => checkpoint {Describe(outcome.Checkpoint)} removed [{string.Join(",", outcome.RemovedUids)}]");

            if (!Write(folder, local, step, data, outcome))
            {
                Crash();
                return FolderOutcome.Crashed;
            }

            scans.After(step, result, copies, outcome.Next);
            round = outcome.Next;
            _memory[folder] = round.Memory;
            DrainUnsolicitedVanished(folder, local);
            if (disconnected)
            {
                _selected = null;
                return FolderOutcome.Disconnected;
            }
        }

        return round.HasMoreWork ? FolderOutcome.MoreWork : FolderOutcome.Done;
    }

    /// <summary>規劃遵守的批次大小：抓取每批 1,024 個 UID（CHANGEDSINCE 除外）、UID SEARCH 每個命令 10,000 個。</summary>
    private static void CheckShape(SyncStep step)
    {
        (uint count, uint max) = step switch
        {
            FetchFlagsStep { Uids: { } uids } => ((uint)uids.Count, SyncPlanner.FetchBatchSize),
            FetchFlagsStep { ChangedSince: null } flags => (flags.Range.Count, SyncPlanner.FetchBatchSize),
            FetchSummariesStep { Uids: { } uids } => ((uint)uids.Count, SyncPlanner.FetchBatchSize),
            FetchSummariesStep summaries => (summaries.Range.Count, SyncPlanner.FetchBatchSize),
            SearchUidsStep search => (search.Range.Count, SyncPlanner.SearchBatchSize),
            _ => (0u, 0u),
        };
        if (count > max)
        {
            throw new InvalidOperationException($"{step.GetType().Name} covers {count} UIDs, more than {max}.");
        }
    }

    private (StepResult Result, List<ModelSummary> Data, bool Disconnected) Execute(ModelFolder folder, SyncStep step)
    {
        int fault = !_faults || !step.RequiresOpenFolder ? 0 : Roll(TruncateChance) ? 1 : Roll(DisconnectChance) ? 2 : 0;
        switch (step)
        {
            case FetchFlagsStep { Uids: { } uids }:
                {
                    (List<ModelSummary> kept, _) = Cut(_server.FetchFlags(folder, uids), [], fault);
                    return (StepResult.Fetched([.. kept.Select(item => item.Uid)], fault == 0), kept, fault == 2);
                }

            case FetchFlagsStep flags:
                {
                    (List<ModelSummary> items, List<uint> vanished) = _server.FetchFlags(folder, flags.Range, flags.ChangedSince, flags.Vanished);
                    (List<ModelSummary> kept, List<uint> gone) = Cut(items, vanished, fault);
                    return (StepResult.Fetched([.. kept.Select(item => item.Uid)], fault == 0, gone), kept, fault == 2);
                }

            case FetchSummariesStep summaries:
                {
                    List<ModelSummary> items = _server.FetchSummaries(folder, summaries.Range, summaries.Uids);
                    (List<ModelSummary> kept, _) = Cut(items, [], fault);
                    return (StepResult.Fetched([.. kept.Select(item => item.Uid)], fault == 0), kept, fault == 2);
                }

            case SearchUidsStep search:
                {
                    List<ModelSummary> items = [.. _server.Search(folder, search.Range).Select(uid => new ModelSummary(uid, 0, 0))];
                    (List<ModelSummary> kept, _) = Cut(items, [], fault);
                    return (StepResult.Searched([.. kept.Select(item => item.Uid)], fault == 0), [], fault == 2);
                }

            case CountUidsStep count:
                int counted = _server.Count(folder, count.Range);
                return (StepResult.Counted(fault == 0 ? counted : 0, fault == 0), [], fault == 2);

            default:
                return (StepResult.Done, [], false);
        }
    }

    /// <summary>
    /// 不完整的回應：<c>[MESSAGELIMIT]</c> 時伺服器只回最大的一部分 UID；斷線時只收到開頭的一部分（VANISHED 在前）。
    /// </summary>
    private (List<ModelSummary> Items, List<uint> Vanished) Cut(List<ModelSummary> items, List<uint> vanished, int fault)
    {
        List<ModelSummary> ordered = [.. items.OrderBy(item => item.Uid)];
        int kept = ordered.Count == 0 ? 0 : _random.Next(0, ordered.Count);
        return fault switch
        {
            1 => ([.. ordered.Skip(ordered.Count - kept)], vanished),
            2 => ([.. ordered.Take(_random.Next(0, ordered.Count + 1))], [.. vanished.Take(_random.Next(0, vanished.Count + 1))]),
            _ => (ordered, vanished),
        };
    }

    /// <summary>以一個或多個交易寫入步驟的結果；檢查點與最後一批資料在同一個交易中。回傳 false 表示中途當機。</summary>
    private bool Write(ModelFolder folder, ModelLocalFolder local, SyncStep step, List<ModelSummary> data, StepOutcome outcome)
    {
        uint generation = outcome.Checkpoint.UidValidity;
        if (step is ResetGenerationStep reset)
        {
            ModelInvariants.Commit(local, folder, new ModelTransaction { Reset = reset, Checkpoint = outcome.Checkpoint });
            return true;
        }

        int parts = _faults ? _random.Next(1, 4) : 1;
        int size = Math.Max(1, (data.Count + parts - 1) / parts);
        List<List<ModelSummary>> batches = [.. data.Chunk(size).Select(chunk => chunk.ToList())];
        if (batches.Count == 0)
        {
            batches.Add([]);
        }

        for (int index = 0; index < batches.Count; index++)
        {
            var transaction = new ModelTransaction();
            foreach (ModelSummary item in batches[index])
            {
                if (step is FetchSummariesStep)
                {
                    transaction.Upserts.Add((generation, item.Uid, new LocalCopy(item.Identity, item.Flags)));
                }
                else
                {
                    transaction.FlagUpdates.Add((generation, item.Uid, item.Flags));
                }
            }

            if (index == batches.Count - 1)
            {
                transaction.Removals.AddRange(outcome.RemovedUids.Select(uid => (generation, uid)));
                transaction.Checkpoint = outcome.Checkpoint;
            }

            bool last = index == batches.Count - 1;
            bool crash = !last && _faults && Roll(CrashBetweenTransactionsChance);
            ModelInvariants.Commit(local, folder, transaction, checkAll: last || crash);
            if (crash)
            {
                _log.Add($"  {folder.Name} crash after transaction {index + 1} of {batches.Count}");
                return false;
            }
        }

        return true;
    }

    /// <summary>連線上未經請求的 VANISHED：選取中的資料夾在命令之間被刪除的郵件。</summary>
    private void DrainUnsolicitedVanished(ModelFolder folder, ModelLocalFolder local)
    {
        if (_pendingVanished.Count == 0 || _selected != folder)
        {
            return;
        }

        IReadOnlyList<uint> removals = SyncPlanner.RemovalsForVanished(local.Checkpoint, _selectedUidValidity, _pendingVanished);
        _log.Add($"  {folder.Name} unsolicited VANISHED [{string.Join(",", _pendingVanished)}] removes [{string.Join(",", removals)}]");
        _pendingVanished.Clear();
        if (removals.Count > 0)
        {
            var transaction = new ModelTransaction();
            transaction.Removals.AddRange(removals.Select(uid => (local.Checkpoint!.UidValidity, uid)));
            ModelInvariants.Commit(local, folder, transaction);
        }
    }

    private void Crash()
    {
        _log.Add($"  CRASH @{Minutes()}: in-memory state is discarded");
        _selected = null;
        _pendingVanished.Clear();
        foreach (ModelFolder folder in _server.Folders)
        {
            _memory[folder] = FolderScanMemory.AfterStart(_now);
        }
    }

    private void MaybeMutate()
    {
        if (!_faults || !Roll(MutationChance))
        {
            return;
        }

        int operations = _random.Next(1, 4);
        for (int i = 0; i < operations; i++)
        {
            ModelFolder folder = _server.Folders[_random.Next(_server.Folders.Count)];
            int roll = _random.Next(100);
            if (roll < 35)
            {
                int count = _random.Next(1, 4);
                for (int n = 0; n < count; n++)
                {
                    folder.Append(_nextIdentity++, _random.Next(32));
                }

                _log.Add($"  * {folder.Name} append {count} -> UIDNEXT {folder.UidNext}");
            }
            else if (roll < 39)
            {
                int before = folder.Messages.Count;
                Populate(folder, _random.Next(50, 700));
                _log.Add($"  * {folder.Name} bulk append {folder.Messages.Count - before} -> UIDNEXT {folder.UidNext}");
            }
            else if (roll < 64 && folder.Messages.Count > 0)
            {
                // 有時刪除最新的幾封：估計的 UIDNEXT 因此變小，可能低於抓取途中斷線時寫入的副本；
                // 有時大量封存或搬走：剩下的 UID 很稀疏
                uint[] uids = roll >= 61
                    ? [.. folder.Messages.Keys.Where(_ => _random.Next(10) != 0)]
                    : _random.Next(5) == 0
                        ? [.. folder.Messages.Keys.Reverse().Take(_random.Next(1, 6))]
                        : [RandomUid(folder)];
                foreach (uint uid in uids)
                {
                    folder.Expunge(uid);
                    if (folder == _selected && Profile.QResync)
                    {
                        _pendingVanished.Add(uid);
                    }
                }

                _log.Add(uids.Length > 5 ? $"  * {folder.Name} expunge {uids.Length} messages, {folder.Messages.Count} left" : $"  * {folder.Name} expunge {string.Join(",", uids)}");
            }
            else if (roll < 97 && folder.Messages.Count > 0)
            {
                // 一半的旗標變更落在最新的郵件：淺掃與快速同步要及時看到它們，即使郵件數與未讀數都沒變
                uint uid = _random.Next(2) == 0 ? folder.Messages.Keys.Reverse().ElementAt(_random.Next(Math.Min(folder.Messages.Count, 40))) : RandomUid(folder);
                int flags = (folder.Messages[uid].Flags + _random.Next(1, 32)) % 32;
                folder.SetFlags(uid, flags);
                _log.Add($"  * {folder.Name} flags {uid} = {flags} @{folder.HighestModSeq}");
            }
            else if (roll < 99)
            {
                folder.SkipUids((uint)_random.Next(1, 50));
                _log.Add($"  * {folder.Name} UIDNEXT skips to {folder.UidNext}");
            }
            else
            {
                List<(int, int)> kept = [.. folder.Messages.Values.Where(_ => _random.Next(2) == 0).Select(message => (message.Identity, message.Flags))];
                int fresh = _random.Next(0, 6);
                for (int n = 0; n < fresh; n++)
                {
                    kept.Add((_nextIdentity++, _random.Next(32)));
                }

                folder.Recreate(_nextUidValidity++, kept.OrderBy(_ => _random.Next()));
                _log.Add($"  * {folder.Name} recreated as UIDVALIDITY {folder.UidValidity} with {folder.Messages.Count} messages");
            }
        }
    }

    /// <summary>加入郵件，夾雜在被看到之前就已刪除的 UID，偶爾是很長的一段（UID 稀疏）。</summary>
    private void Populate(ModelFolder folder, int count)
    {
        for (int n = 0; n < count; n++)
        {
            if (_random.Next(80) == 0)
            {
                folder.SkipUids((uint)_random.Next(50, 600));
            }
            else if (_random.Next(3) == 0)
            {
                folder.SkipUids((uint)_random.Next(1, 4));
            }

            folder.Append(_nextIdentity++, _random.Next(32));
        }
    }

    private uint RandomUid(ModelFolder folder) => folder.Messages.Keys.ElementAt(_random.Next(folder.Messages.Count));

    private bool Roll(double chance) => _random.NextDouble() < chance;

    private string Minutes() => ((_now - new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)).TotalMinutes).ToString("0", CultureInfo.InvariantCulture) + "m";

    private static string Describe(FolderServerState state) =>
        $"V{state.UidValidity} N{state.UidNext?.ToString(CultureInfo.InvariantCulture) ?? "-"}{(state.UidNextEstimated ? "~" : string.Empty)}"
        + $" M{state.HighestModSeq?.ToString(CultureInfo.InvariantCulture) ?? "-"} C{state.Count} U{state.Unseen?.ToString(CultureInfo.InvariantCulture) ?? "-"}";

    private static string Describe(SyncCheckpoint? checkpoint) =>
        checkpoint is null ? "none"
        : $"V{checkpoint.UidValidity} [{checkpoint.SyncedMinUid},{checkpoint.UidNext}) M{checkpoint.HighestModSeq?.ToString(CultureInfo.InvariantCulture) ?? "-"}"
          + $" verified {(checkpoint.VerifiedAt is null ? "never" : "yes")}";

    private static string Describe(SyncStep step) => step switch
    {
        ResetGenerationStep reset => $"Reset(removeAll={reset.RemoveAllCopies})",
        FetchFlagsStep flags => $"Flags[{flags.Purpose}] {flags.Range}{(flags.ChangedSince is { } since ? $" CHANGEDSINCE {since}" : string.Empty)}{(flags.Vanished ? " VANISHED" : string.Empty)}",
        FetchSummariesStep { Uids: { } uids } summaries => $"Summaries[{summaries.Purpose}] {{{string.Join(",", uids)}}}",
        FetchSummariesStep summaries => $"Summaries[{summaries.Purpose}] {summaries.Range}",
        SearchUidsStep search => $"Search[{search.Purpose}] {search.Range}",
        CountUidsStep count => $"Count[{count.Purpose}] {count.Range}",
        ComparePresenceStep compare => $"ComparePresence server={compare.ServerCount} {compare.SyncedRange}",
        AdvanceModSeqStep advance => $"AdvanceModSeq {advance.ModSeq}",
        RecordVerificationStep => "RecordVerification",
        _ => step.GetType().Name,
    };

    private static string Describe(StepResult result) => result.Kind switch
    {
        StepResultKind.Fetched or StepResultKind.Searched =>
            $"{result.Uids.Count} uids{(result.Vanished.Count > 0 ? $" vanished [{string.Join(",", result.Vanished)}]" : string.Empty)}{(result.Complete ? string.Empty : " INCOMPLETE")}",
        StepResultKind.Counted => result.Complete ? $"count {result.Count}" : "count INCOMPLETE",
        _ => "done",
    };
}
