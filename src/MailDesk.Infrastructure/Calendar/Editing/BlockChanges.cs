using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.ICalendar;

namespace MailDesk.Infrastructure.Calendar.Editing;

/// <summary>
/// 一次編輯對元件區塊的修改：只改動需要的行，並記下每個區塊是否被修改、修改的內容是否是來賓看得到的
/// （時間、規則、排除與加入的日期、標題、地點、描述、來賓），最後依此更新序號與時間戳記。
/// 行的文字沒有改變時不算修改（保留原來的摺行）。
/// </summary>
internal sealed class BlockChanges
{
    private readonly Dictionary<IcalBlock, bool> _touched = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IcalBlock, int> _created = new(ReferenceEqualityComparer.Instance);

    /// <summary>被修改的區塊。</summary>
    public IEnumerable<IcalBlock> Touched => _touched.Keys;

    /// <summary>屬性行的最後位置：第一個子元件（例如提醒）之前；沒有子元件時是區塊的最後。</summary>
    public static int PropertyEnd(IcalBlock block)
    {
        int index = block.Items.FindIndex(item => item is IcalBlock);
        return index < 0 ? block.Items.Count : index;
    }

    public bool IsTouched(IcalBlock block) => _touched.ContainsKey(block);

    public bool IsVisible(IcalBlock block) => _touched.TryGetValue(block, out bool visible) && visible;

    public void Mark(IcalBlock block, bool visible) => _touched[block] = (_touched.TryGetValue(block, out bool already) && already) || visible;

    /// <summary>記下新增的例外與它的系列的序號：新例外的序號由系列的序號決定。</summary>
    public void Created(IcalBlock block, int seriesSequence) => _created[block] = seriesSequence;

    /// <summary>換掉一行；文字相同時不算修改。</summary>
    public void Replace(IcalBlock block, int index, IcalLine line, bool visible)
    {
        if (((IcalLine)block.Items[index]).Text == line.Text)
        {
            return;
        }

        block.Items[index] = line;
        Mark(block, visible);
    }

    public void Insert(IcalBlock block, int index, IcalNode node, bool visible)
    {
        block.Items.Insert(index, node);
        Mark(block, visible);
    }

    public void RemoveAt(IcalBlock block, int index, bool visible)
    {
        block.Items.RemoveAt(index);
        Mark(block, visible);
    }

    /// <summary>
    /// 設定屬性：有同名的行時換掉第一行的參數與值（其他同名的行去掉），沒有時加在 <paramref name="after"/> 之後（沒有它時加在屬性的最後）。
    /// </summary>
    public void Set(IcalBlock block, string name, IReadOnlyList<string> parameters, string value, bool visible, string? after = null)
    {
        int index = block.Items.FindIndex(item => item is IcalLine line && line.Is(name));
        if (index >= 0)
        {
            IcalLine existing = (IcalLine)block.Items[index];
            Replace(block, index, existing.WithText(string.Join(';', [existing.Segments[0], .. parameters]) + ":" + value), visible);
            for (int other = block.Items.Count - 1; other > index; other--)
            {
                if (block.Items[other] is IcalLine line && line.Is(name))
                {
                    RemoveAt(block, other, visible);
                }
            }

            return;
        }

        int anchor = after is null ? -1 : block.Items.FindIndex(item => item is IcalLine line && line.Is(after));
        Insert(block, anchor >= 0 ? anchor + 1 : PropertyEnd(block), IcalLine.Compose([name, .. parameters], value), visible);
    }

    /// <summary>換掉第一個同名的行的值，參數不變；沒有時加一行。</summary>
    public void SetValue(IcalBlock block, string name, string value, bool visible, string? after = null)
    {
        int index = block.Items.FindIndex(item => item is IcalLine line && line.Is(name));
        if (index < 0)
        {
            Set(block, name, [], value, visible, after);
            return;
        }

        IcalLine existing = (IcalLine)block.Items[index];
        Replace(block, index, existing.WithText(string.Join(';', existing.Segments) + ":" + value), visible);
    }

    /// <summary>去掉所有同名的行。</summary>
    public void RemoveAll(IcalBlock block, string name, bool visible)
    {
        for (int index = block.Items.Count - 1; index >= 0; index--)
        {
            if (block.Items[index] is IcalLine line && line.Is(name))
            {
                RemoveAt(block, index, visible);
            }
        }
    }

    /// <summary>
    /// 依角色更新被修改的區塊的序號與時間戳記：主辦人修改來賓看得到的內容時序號加一（新的例外是系列的序號加一）、
    /// <c>DTSTAMP</c> 與已有的 <c>LAST-MODIFIED</c> 改為現在；只改提醒或顯示為時序號不變；來賓的修改兩者都不改。
    /// </summary>
    public void Stamp(CalendarEventRole role, DateTimeOffset now)
    {
        if (role != CalendarEventRole.Organizer)
        {
            return;
        }

        string stamp = IcalValues.Stamp(now);
        foreach ((IcalBlock block, bool visible) in _touched.ToList())
        {
            // 新的例外複製自系列，序號已是系列的序號；只改提醒或顯示為時保持不變
            if (visible)
            {
                int sequence = _created.TryGetValue(block, out int series) ? series : new EventComponent(block).Sequence;
                SetValue(block, "SEQUENCE", (sequence + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), visible, after: "DTSTAMP");
            }

            SetValue(block, "DTSTAMP", stamp, visible, after: "UID");
            int modified = block.Items.FindIndex(item => item is IcalLine line && line.Is("LAST-MODIFIED"));
            if (modified >= 0)
            {
                SetValue(block, "LAST-MODIFIED", stamp, visible);
            }
        }
    }
}
