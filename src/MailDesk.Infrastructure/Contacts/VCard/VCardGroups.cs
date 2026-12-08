using MailDesk.Core.Compose;

namespace MailDesk.Infrastructure.Contacts.VCard;

/// <summary>
/// 以資源表示的群組卡片：產生、改名、加入與移出成員。修改只改動名稱或成員的屬性，其他屬性原樣保留。
/// 讀取群組的名稱與成員以 <see cref="VCardContacts.Read"/>（名稱是 <see cref="Core.Contacts.ContactCard.DisplayName"/>）。
/// </summary>
/// <remarks>
/// 成員以 <c>urn:uuid:&lt;UID&gt;</c> 寫入：<see cref="VCardGroupForm.Kind"/> 用 <c>MEMBER</c>，<see cref="VCardGroupForm.AddressBookServer"/>
/// 用 <c>X-ADDRESSBOOKSERVER-MEMBER</c>。修改既有的群組時沿用卡片中已有的成員屬性的名稱，沒有成員時依卡片的群組形式。
/// 成員的 <c>UID</c> 不分大小寫比對，傳入的值可以帶或不帶 <c>urn:uuid:</c> 前綴。
/// </remarks>
public static class VCardGroups
{
    /// <summary>
    /// 產生新的群組卡片：<c>PRODID</c>、<c>UID</c>、群組的標示、<c>FN</c>（3.0 另有 <c>N</c>，名稱放在姓的位置）與每位成員（重複的只寫一次）。
    /// </summary>
    /// <param name="name">群組名稱。</param>
    /// <param name="memberUids">成員的 <c>UID</c>。</param>
    /// <param name="form">群組的形式（沿用通訊錄已有的群組使用的形式）。</param>
    /// <param name="version">3.0 或 4.0。</param>
    /// <param name="random">亂數來源；正式環境傳入密碼學等級的來源。</param>
    public static VCardDocument Create(string name, IEnumerable<string> memberUids, VCardGroupForm form, VCardVersion version, RandomFill random)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(memberUids);
        ArgumentNullException.ThrowIfNull(random);
        string kind = form == VCardGroupForm.Kind ? "KIND" : "X-ADDRESSBOOKSERVER-KIND";
        var editor = new VCardEditor(VCardContacts.Writable(version), VCardContacts.Header(version, random));
        editor.Add(VCardProperty.Create(null, kind, [], "group"));
        editor.SetText("FN", name.Trim(), keepWhenEmpty: true);
        if (version == VCardVersion.Version30)
        {
            VCardContacts.SetName(editor, new Core.Contacts.ContactName { Family = name.Trim() });
        }

        return AddMembers(editor.ToDocument(), memberUids);
    }

    /// <summary>改名：更新 <c>FN</c>，有 <c>N</c> 時也更新它的第一個部分（Apple 的群組卡片以它作為名稱），其他部分不變。</summary>
    /// <exception cref="NotSupportedException">卡片是 2.1。</exception>
    public static VCardDocument Rename(VCardDocument group, string name)
    {
        VCardEditor editor = Editor(group);
        ArgumentNullException.ThrowIfNull(name);
        editor.SetText("FN", name.Trim(), keepWhenEmpty: true);
        if (editor.First("N") is not null)
        {
            editor.SetComponents("N", [(0, name.Trim())], deleteWhenEmpty: false, minimumComponents: 1);
        }

        return editor.ToDocument();
    }

    /// <summary>加入成員：還不是成員的 <c>UID</c> 依序加在最後一個成員屬性（任何形式的值）之後，沒有成員時加在最後。</summary>
    /// <exception cref="ArgumentException">卡片不是群組卡片。</exception>
    /// <exception cref="NotSupportedException">卡片是 2.1。</exception>
    public static VCardDocument AddMembers(VCardDocument group, IEnumerable<string> memberUids)
    {
        VCardEditor editor = Editor(group);
        ArgumentNullException.ThrowIfNull(memberUids);
        VCardGroupForm form = VCardContacts.Read(group).GroupForm ?? throw new ArgumentException("The card is not a group.", nameof(group));
        List<VCardBound<string>> members = VCardContacts.Members(editor.Properties);
        string memberName = editor.Properties.Any(property => property.Is("MEMBER")) ? "MEMBER"
            : editor.Properties.Any(property => property.Is("X-ADDRESSBOOKSERVER-MEMBER")) ? "X-ADDRESSBOOKSERVER-MEMBER"
            : form == VCardGroupForm.Kind ? "MEMBER" : "X-ADDRESSBOOKSERVER-MEMBER";
        var present = new HashSet<string>(members.Select(member => member.Item), StringComparer.OrdinalIgnoreCase);
        int last = -1;
        for (int i = 0; i < editor.Properties.Count; i++)
        {
            last = IsMember(editor.Properties[i]) ? i : last;
        }

        int index = last >= 0 ? last + 1 : editor.Properties.Count;
        foreach (string uid in memberUids.Select(VCardContacts.StripUrnUuid).Where(uid => uid.Length > 0))
        {
            if (present.Add(uid))
            {
                editor.Insert(index++, VCardProperty.Create(null, memberName, [], "urn:uuid:" + uid));
            }
        }

        return editor.ToDocument();
    }

    /// <summary>移出成員：刪除 <c>UID</c> 符合的成員屬性（兩種形式都找）；不是成員的 <c>UID</c> 略過。</summary>
    /// <exception cref="NotSupportedException">卡片是 2.1。</exception>
    public static VCardDocument RemoveMembers(VCardDocument group, IEnumerable<string> memberUids)
    {
        VCardEditor editor = Editor(group);
        ArgumentNullException.ThrowIfNull(memberUids);
        var removed = new HashSet<string>(memberUids.Select(VCardContacts.StripUrnUuid), StringComparer.OrdinalIgnoreCase);
        editor.Remove(VCardContacts.Members(editor.Properties).Where(member => removed.Contains(member.Item)).Select(member => member.Property));
        return editor.ToDocument();
    }

    private static bool IsMember(VCardProperty property) => property.Is("MEMBER") || property.Is("X-ADDRESSBOOKSERVER-MEMBER");

    private static VCardEditor Editor(VCardDocument group)
    {
        ArgumentNullException.ThrowIfNull(group);
        return group.SupportsWriteBack ? new VCardEditor(group.Version, group.Properties) : throw new NotSupportedException("Only vCard 3.0 and 4.0 cards can be written back.");
    }
}
