using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Storage.Operations;

/// <summary>
/// 一個尚未結束的操作在一封郵件上的一個目標，投影需要的全部資料。
/// 一個操作在同一封郵件上可以有多個目標（同一個資料夾中的多份合法副本），各是一項。
/// </summary>
/// <param name="Operation">操作的識別碼；投影依它的順序套用。</param>
/// <param name="Kind">操作的種類。</param>
/// <param name="Folder">執行命令的資料夾。</param>
/// <param name="Epoch">目標所在的世代；目標是待定副本、還沒繫結時為 <see langword="null"/>。</param>
/// <param name="Uid">目標副本的 UID；目標是待定副本、還沒繫結時為 <see langword="null"/>。</param>
/// <param name="Flag">設定旗標的旗標名稱。</param>
/// <param name="Value">設定旗標與設定標籤的目標值。</param>
/// <param name="Label">設定標籤的標籤；其他種類是 0。</param>
/// <param name="Destination">搬移的目的資料夾；其他種類是 0。</param>
/// <param name="DestinationRole">目的資料夾的角色。</param>
/// <param name="DependsOn">目標是待定副本時，產生它的搬移；否則是 0。</param>
internal readonly record struct ProjectedTarget(
    long Operation,
    string Kind,
    long Folder,
    long? Epoch,
    long? Uid,
    string? Flag,
    bool Value,
    long Label,
    long Destination,
    string DestinationRole,
    long DependsOn);

/// <summary>
/// 投影的套用規則：從已確認的副本與標籤指派開始，依建立的順序套用以這封郵件為目標的每一個
/// 等待中、送出中與等待目的地的操作，得到有效副本與有效標籤。只依輸入計算，不讀寫資料庫。
/// </summary>
/// <remarks>
/// 目標副本已不在有效副本中（例如同步發現其他用戶端刪除了它）時，該目標沒有效果；這對四種操作一致，
/// 與伺服器的前置條件相同——目標副本不存在時那個目標不送出任何命令。
/// </remarks>
internal static class OperationProjection
{
    /// <summary>
    /// 把 <paramref name="targets"/> 依操作的順序套用在 <paramref name="copies"/> 與 <paramref name="labels"/> 上，
    /// 兩者都就地改變。<paramref name="targets"/> 必須只包含同一封郵件的目標，而且已依操作的識別碼排序。
    /// </summary>
    public static void Apply(List<PlacementFacts> copies, HashSet<long> labels, IReadOnlyList<ProjectedTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(copies);
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(targets);

        var moved = new List<PlacementFacts>();
        foreach (ProjectedTarget target in targets)
        {
            switch (target.Kind)
            {
                case OperationSql.SetFlag:
                    SetFlag(copies, target);
                    break;
                case OperationSql.SetLabel:
                    SetLabel(copies, labels, target);
                    break;
                case OperationSql.Move:
                    MoveCopies(copies, moved, target);
                    break;
                default:
                    Remove(copies, target);
                    break;
            }
        }
    }

    private static void SetFlag(List<PlacementFacts> copies, ProjectedTarget target)
    {
        long bit = OperationSql.Bit(target.Flag ?? string.Empty);
        for (int i = 0; i < copies.Count; i++)
        {
            if (Matches(copies[i], target))
            {
                copies[i] = copies[i] with { Flags = target.Value ? copies[i].Flags | bit : copies[i].Flags & ~bit };
            }
        }
    }

    private static void SetLabel(List<PlacementFacts> copies, HashSet<long> labels, ProjectedTarget target)
    {
        foreach (PlacementFacts copy in copies)
        {
            if (!Matches(copy, target))
            {
                continue;
            }

            if (target.Value)
            {
                labels.Add(target.Label);
            }
            else
            {
                labels.Remove(target.Label);
            }

            return;
        }
    }

    /// <summary>
    /// 移除目標副本，並在目的資料夾加入一份待定副本，旗標等於移除時的值。
    /// 先取出全部要搬的副本再加入，同一個操作的後續目標才不會比對到剛加入的待定副本。
    /// </summary>
    private static void MoveCopies(List<PlacementFacts> copies, List<PlacementFacts> moved, ProjectedTarget target)
    {
        moved.Clear();
        for (int i = copies.Count - 1; i >= 0; i--)
        {
            if (Matches(copies[i], target))
            {
                moved.Add(copies[i]);
                copies.RemoveAt(i);
            }
        }

        foreach (PlacementFacts copy in moved)
        {
            copies.Add(new PlacementFacts(target.Destination, target.DestinationRole, copy.Flags, Epoch: 0, Uid: 0, PendingFrom: target.Operation));
        }
    }

    private static void Remove(List<PlacementFacts> copies, ProjectedTarget target)
    {
        for (int i = copies.Count - 1; i >= 0; i--)
        {
            if (Matches(copies[i], target))
            {
                copies.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// 一份有效副本是不是這個目標指的副本：有世代與 UID 時比對已確認的副本，
    /// 否則比對產生它的那個搬移所產生的待定副本。
    /// </summary>
    private static bool Matches(PlacementFacts copy, ProjectedTarget target) =>
        target is { Epoch: { } epoch, Uid: { } uid }
            ? copy.PendingFrom == 0 && copy.Folder == target.Folder && copy.Epoch == epoch && copy.Uid == uid
            : target.DependsOn != 0 && copy.PendingFrom == target.DependsOn;
}
