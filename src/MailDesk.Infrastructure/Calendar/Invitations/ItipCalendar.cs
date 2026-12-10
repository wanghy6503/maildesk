using MailDesk.Core.Compose;
using MailDesk.Infrastructure.Calendar.Editing;
using MailDesk.Infrastructure.Calendar.ICalendar;
using MailDesk.Infrastructure.Invites;

namespace MailDesk.Infrastructure.Calendar.Invitations;

/// <summary>
/// 以行事曆的原文逐行組成 iTIP 的訊息：只留下要寄的事件元件與時區定義，加上 <c>METHOD</c>、產品識別換成 MailDesk 的，
/// 去掉提醒（提醒是個人的）。其他行與原文逐字相同，所以讀不懂的屬性與不是 <c>mailto:</c> 的與會者照樣寄出。
/// </summary>
internal static class ItipCalendar
{
    /// <summary>
    /// 組成訊息。<paramref name="keep"/> 是要寄的事件元件（必須已在 <paramref name="document"/> 的最上層），
    /// 其他事件、待辦等元件去掉，時區定義保留。這個方法會修改 <paramref name="document"/>。
    /// </summary>
    public static string Compose(IcalDocument document, IReadOnlyCollection<IcalBlock> keep, string method)
    {
        IcalBlock root = document.Root;
        var kept = new HashSet<IcalBlock>(keep, ReferenceEqualityComparer.Instance);
        root.Items.RemoveAll(item => item is IcalBlock block && !block.Is("VTIMEZONE") && !kept.Contains(block));
        root.Items.RemoveAll(item => item is IcalLine line && line.Is("METHOD"));
        int product = root.Items.FindIndex(item => item is IcalLine line && line.Is("PRODID"));
        if (product >= 0)
        {
            root.Items[product] = ((IcalLine)root.Items[product]).WithText("PRODID:" + InviteReplyCalendar.ProductId);
        }

        int anchor = root.Items.FindLastIndex(item => item is IcalLine line && (line.Is("VERSION") || line.Is("PRODID")));
        root.Items.Insert(anchor + 1, IcalLine.Compose(["METHOD"], method));
        foreach (IcalBlock block in kept)
        {
            block.Items.RemoveAll(item => item is IcalBlock child && child.Is("VALARM"));
        }

        return document.ToText();
    }

    /// <summary>設定元件的一個屬性：已有時換掉第一行（其他同名的行去掉），沒有時加在 <c>UID</c> 之後。</summary>
    public static void Set(IcalBlock block, string name, string value)
    {
        IcalLine line = IcalLine.Compose([name], value);
        int index = block.Items.FindIndex(item => item is IcalLine existing && existing.Is(name));
        if (index >= 0)
        {
            block.Items[index] = line;
            for (int other = block.Items.Count - 1; other > index; other--)
            {
                if (block.Items[other] is IcalLine duplicate && duplicate.Is(name))
                {
                    block.Items.RemoveAt(other);
                }
            }

            return;
        }

        int uid = block.Items.FindIndex(item => item is IcalLine existing && existing.Is("UID"));
        block.Items.Insert(uid >= 0 ? uid + 1 : BlockChanges.PropertyEnd(block), line);
    }

    /// <summary>去掉元件中名稱是 <paramref name="names"/> 之一的屬性行（不含子元件的行）。</summary>
    public static void Remove(IcalBlock block, params string[] names) =>
        block.Items.RemoveAll(item => item is IcalLine line && names.Any(line.Is));

    /// <summary>
    /// 元件的與會者只留下 <paramref name="attendees"/>（位址的等價形式）的 <c>mailto:</c> 行；
    /// 其他與會者的行（含不是 <c>mailto:</c> 的）去掉，<paramref name="extra"/> 中還沒有的行加在最後一個屬性之後。
    /// </summary>
    public static void KeepAttendees(IcalBlock block, IReadOnlySet<string> attendees, IEnumerable<IcalLine> extra)
    {
        block.Items.RemoveAll(item => item is IcalLine line && line.Is("ATTENDEE") && !attendees.Contains(Key(line)));
        var present = new HashSet<string>(block.Lines.Where(line => line.Is("ATTENDEE")).Select(Key), StringComparer.Ordinal);
        foreach (IcalLine line in extra)
        {
            string key = Key(line);
            if (key.Length > 0 && attendees.Contains(key) && present.Add(key))
            {
                block.Items.Insert(BlockChanges.PropertyEnd(block), line);
            }
        }
    }

    /// <summary>與會者行的位址的等價形式；不是 <c>mailto:</c> 時是空字串。</summary>
    public static string Key(IcalLine attendee) =>
        IcalValues.MailtoAddress(attendee.Value) is { Length: > 0 } address ? AddressEquivalence.Normalize(address) : string.Empty;
}
