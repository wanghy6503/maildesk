namespace MailDesk.Presentation.Calendar;

/// <summary>一個事件在一天的格線上的位置：第幾欄、所在的群共有幾欄（以 0 起算），以及它屬於第幾群。</summary>
/// <param name="Column">欄。</param>
/// <param name="Columns">所在的群的欄數；同一群的事件平分寬度。</param>
/// <param name="Group">所在的群（依開始時間的順序，從 0 起算）。</param>
public readonly record struct OverlapSlot(int Column, int Columns, int Group = 0);

/// <summary>
/// 一天之中計時事件的分欄排版：互相重疊（直接或經由其他事件間接重疊）的事件成為一群，群中的每個事件依開始時間放進第一個
/// 已經空出來的欄，群的欄數是它用到的欄數，同一群的事件平分寬度。時間是半開區間，所以背對背的事件不重疊。
/// </summary>
/// <remarks>
/// 輸入的時間是畫面上的長度：長度為零或很短的事件由呼叫端先延長到最小的顯示長度，跨午夜的事件先切成每天一段，
/// 這樣重疊的判斷與畫出來的樣子一致。
/// </remarks>
public static class CalendarOverlapLayout
{
    /// <summary>依輸入的順序傳回每個事件的位置。</summary>
    /// <param name="items">每個事件的開始與結束（任何單位，例如當天的分鐘數）；結束必須不早於開始。</param>
    public static IReadOnlyList<OverlapSlot> Arrange(IReadOnlyList<(double Start, double End)> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var slots = new OverlapSlot[items.Count];
        int[] order = [.. Enumerable.Range(0, items.Count)
            .OrderBy(index => items[index].Start)
            .ThenByDescending(index => items[index].End)
            .ThenBy(index => index)];

        // 目前的群：每一欄最後一個事件的結束、群中的事件與群的結束
        var columnEnds = new List<double>();
        var group = new List<(int Index, int Column)>();
        double groupEnd = double.NegativeInfinity;
        int groups = 0;
        foreach (int index in order)
        {
            (double start, double end) = items[index];
            if (group.Count > 0 && start >= groupEnd)
            {
                Close(group, columnEnds.Count, groups++, slots);
                columnEnds.Clear();
            }

            int column = columnEnds.FindIndex(columnEnd => columnEnd <= start);
            if (column < 0)
            {
                column = columnEnds.Count;
                columnEnds.Add(end);
            }
            else
            {
                columnEnds[column] = end;
            }

            group.Add((index, column));
            groupEnd = group.Count == 1 ? end : Math.Max(groupEnd, end);
        }

        Close(group, columnEnds.Count, groups, slots);
        return slots;
    }

    private static void Close(List<(int Index, int Column)> group, int columns, int number, OverlapSlot[] slots)
    {
        foreach ((int index, int column) in group)
        {
            slots[index] = new OverlapSlot(column, columns, number);
        }

        group.Clear();
    }
}
