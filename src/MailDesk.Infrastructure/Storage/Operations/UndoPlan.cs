using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;

namespace MailDesk.Infrastructure.Storage.Operations;

/// <summary>
/// 投影之後仍然存在的一份已確認副本。反向操作的目標不在其中時（之後被移走或刪除）略過，
/// 那封郵件因此沒有被還原。
/// </summary>
public readonly record struct EffectiveCopy(MessageId Message, FolderId Folder, long Epoch, long Uid);

/// <summary>一個批次的反向操作。</summary>
/// <param name="Operations">
/// 要寫入的反向操作，依寫入的順序；以 <see cref="PlannedCopy"/> 為目標的操作指的是這個清單中
/// 排在它前面的搬移，所以寫入時把索引換成那個操作的識別碼。
/// </param>
/// <param name="NotRestored">目標副本已不在有效副本中而沒有還原的郵件數；同一封郵件只算一次。</param>
public sealed record UndoReversal(IReadOnlyList<PlannedOperation> Operations, int NotRestored);

/// <summary>
/// 復原一個批次時每個操作要做的事：取消還沒送出的與失敗的，為已經套用的建立反向操作。
/// 只依輸入計算，不讀寫任何狀態，所以呼叫端要先在寫入交易中讀出批次當時的狀態、有效副本與還存在的集合。
/// </summary>
/// <remarks>
/// 由後往前處理：後面的意圖先還原，同一封郵件的反向操作因此依相反的順序排隊執行。
/// 永久刪除與清空資料夾沒有反向操作，它們的批次本來就不能復原。
/// </remarks>
public static class UndoPlan
{
    /// <summary>
    /// 由後往前，要取消的操作：等待中的（還沒送出，直接復原）與失敗的（放棄）。
    /// 相依於它們的操作由日誌一起取消，不必列出。
    /// </summary>
    public static IReadOnlyList<long> Cancelled(IReadOnlyList<LoggedOperation> operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        return
        [
            .. operations.Reverse()
                .Where(operation => operation.State is OperationState.Pending or OperationState.Failed)
                .Select(operation => operation.Id),
        ];
    }

    /// <summary>
    /// 由後往前，每個操作的反向操作。完成與失敗的操作只反向結果是已套用的目標；
    /// 送出中與等待目的地的搬移還不知道目標，所以反向操作相依於它，繫結時才填上世代與 UID。
    /// </summary>
    /// <param name="operations">批次中的操作，依識別碼排序，狀態是讀出時的狀態。</param>
    /// <param name="effective">目標郵件投影後的已確認有效副本。</param>
    /// <param name="labels">還存在的集合；已經被刪除的標籤不再補回。</param>
    public static UndoReversal Reversed(
        IReadOnlyList<LoggedOperation> operations,
        HashSet<EffectiveCopy> effective,
        HashSet<FolderId> labels)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(effective);
        ArgumentNullException.ThrowIfNull(labels);

        List<PlannedOperation> reversed = [];
        HashSet<MessageId> notRestored = [];
        for (int i = operations.Count - 1; i >= 0; i--)
        {
            LoggedOperation operation = operations[i];
            switch (operation.Kind)
            {
                case OperationKind.SetFlag when operation.Flag is { } flag:
                    Restore(operation, previous => new SetFlagIntent(flag, previous), effective, reversed, notRestored);
                    break;
                case OperationKind.SetLabel when operation.Label is { } label:
                    Restore(operation, previous => new SetLabelIntent(label, previous), effective, reversed, notRestored);
                    break;
                case OperationKind.Move:
                    ReverseMove(operation, effective, labels, reversed, notRestored);
                    break;
                default:
                    break;
            }
        }

        return new UndoReversal(reversed, notRestored.Count);
    }

    /// <summary>
    /// 設定旗標與設定標籤：原本的值與目標值不同的目標，在同一份副本上設回原本的值。
    /// 原本的值不同的目標各成一個操作，同一個操作的目標才都是同一個意圖。
    /// </summary>
    private static void Restore(
        LoggedOperation operation,
        Func<bool, OperationIntent> intent,
        HashSet<EffectiveCopy> effective,
        List<PlannedOperation> into,
        HashSet<MessageId> notRestored)
    {
        if (operation.State is not (OperationState.Done or OperationState.Failed)
            || operation.Folder is not { } folder
            || operation.Epoch is not { } epoch
            || operation.Value is not { } value)
        {
            return;
        }

        IEnumerable<IGrouping<bool, LoggedTarget>> groups = operation.Targets
            .Where(target => target.Outcome == TargetOutcome.Applied
                && target.Uid is not null
                && target.Previous is { } previous
                && previous != value)
            .GroupBy(target => target.Previous!.Value);
        foreach (IGrouping<bool, LoggedTarget> group in groups)
        {
            List<OperationTarget> targets = [];
            foreach (LoggedTarget target in group)
            {
                if (effective.Contains(new EffectiveCopy(target.Message, folder, epoch, target.Uid!.Value)))
                {
                    targets.Add(new OperationTarget(target.Message, new ConfirmedCopy(folder, (uint)epoch, (uint)target.Uid.Value)) { Previous = value });
                }
                else
                {
                    notRestored.Add(target.Message);
                }
            }

            if (targets.Count > 0)
            {
                into.Add(new PlannedOperation(operation.Account, folder, intent(group.Key), targets));
            }
        }
    }

    /// <summary>
    /// 搬移：每封郵件在目的地的副本移回原本的資料夾。同一封郵件從不同資料夾搬出時，原批次每個來源資料夾
    /// 是一個操作，所以逐操作反向就各自回到自己的資料夾。
    /// </summary>
    private static void ReverseMove(
        LoggedOperation operation,
        HashSet<EffectiveCopy> effective,
        HashSet<FolderId> labels,
        List<PlannedOperation> into,
        HashSet<MessageId> notRestored)
    {
        if (operation.Folder is not { } source || operation.Destination is not { } destination)
        {
            return;
        }

        List<OperationTarget> targets = [];
        switch (operation.State)
        {
            // 同一封郵件的多份副本在目的地只繫結到一份，所以相同的副本只移回一次
            case OperationState.Done or OperationState.Failed:
                foreach (LoggedTarget target in operation.Targets
                    .Where(t => t.Outcome == TargetOutcome.Applied && t.Bound is not null)
                    .DistinctBy(t => (t.Message, t.Bound)))
                {
                    BoundCopy bound = target.Bound!.Value;
                    if (effective.Contains(new EffectiveCopy(target.Message, destination, bound.Epoch, bound.Uid)))
                    {
                        targets.Add(new OperationTarget(target.Message, new ConfirmedCopy(destination, (uint)bound.Epoch, (uint)bound.Uid)));
                    }
                    else
                    {
                        notRestored.Add(target.Message);
                    }
                }

                break;

            // 還沒繫結：目標是它產生的待定副本，它繫結時反向操作才得到世代與 UID，
            // 它失敗或被取消時反向操作由日誌一起取消。每封郵件在目的地只會繫結一份副本。
            case OperationState.Sending or OperationState.AwaitingDestination:
                targets.AddRange(operation.Targets
                    .Where(target => target.Outcome is null)
                    .DistinctBy(target => target.Message)
                    .Select(target => new OperationTarget(target.Message, new PendingCopy(operation.Id))));
                break;

            default:
                return;
        }

        if (targets.Count == 0)
        {
            return;
        }

        int producer = into.Count;
        into.Add(new PlannedOperation(operation.Account, destination, new MoveIntent(source), targets));
        RestoreLabels(operation, [.. targets.Select(target => target.Message)], source, producer, labels, into);
    }

    /// <summary>
    /// 使用標籤的帳號從垃圾桶或垃圾郵件移回所有郵件之後，補上記錄的原本標籤：每個標籤一個操作，
    /// 目標是移回產生的待定副本，所以相依於移回。
    /// </summary>
    /// <param name="operation">原本的搬移。</param>
    /// <param name="restored">移回操作實際還原的郵件。</param>
    /// <param name="folder">移回的目的地，也就是設定標籤要開啟的資料夾。</param>
    /// <param name="producer">移回操作在反向操作清單中的位置。</param>
    /// <param name="labels">還存在的集合。</param>
    /// <param name="into">反向操作清單。</param>
    private static void RestoreLabels(
        LoggedOperation operation,
        HashSet<MessageId> restored,
        FolderId folder,
        int producer,
        HashSet<FolderId> labels,
        List<PlannedOperation> into)
    {
        IEnumerable<IGrouping<FolderId, MessageId>> groups = operation.Targets
            .Where(target => restored.Contains(target.Message) && target.PreviousLabels is not null)
            .SelectMany(target => target.PreviousLabels!.Where(labels.Contains).Select(label => (Label: label, target.Message)))
            .GroupBy(pair => pair.Label, pair => pair.Message);
        foreach (IGrouping<FolderId, MessageId> group in groups)
        {
            into.Add(new PlannedOperation(
                operation.Account,
                folder,
                new SetLabelIntent(group.Key, true),
                [.. group.Distinct().Select(message => new OperationTarget(message, new PlannedCopy(producer)) { Previous = false })]));
        }
    }
}
