using System.Globalization;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Compose.Templates;

/// <summary>插入範本時填值的內建變數。</summary>
public enum BuiltInVariable
{
    /// <summary>第一位收件者的名稱，沒有名稱時為位址的本機部分。</summary>
    RecipientName,

    /// <summary>寄件身分的顯示名稱。</summary>
    MyName,

    /// <summary>今天的日期，依介面語言的長日期格式。</summary>
    Today,
}

/// <summary>插入範本時主旨的處理。</summary>
public enum TemplateSubjectAction
{
    /// <summary>主旨不變。</summary>
    Keep,

    /// <summary>以範本的主旨取代。</summary>
    Replace,

    /// <summary>詢問使用者是否以範本的主旨取代。</summary>
    Ask,
}

/// <summary>插入範本與從草稿建立範本的規則。只依輸入計算。</summary>
public static class TemplateRules
{
    /// <summary>
    /// 主旨的處理：範本有主旨、草稿是新信時，草稿的主旨是空白的就取代，不是空白（而且與範本的不同）就詢問；
    /// 其他種類（回覆、轉寄、再次寄送）與範本沒有主旨時不變。
    /// </summary>
    public static TemplateSubjectAction Subject(DraftKind kind, string currentSubject, string templateSubject)
    {
        if (kind != DraftKind.New || string.IsNullOrWhiteSpace(templateSubject))
        {
            return TemplateSubjectAction.Keep;
        }

        if (string.IsNullOrWhiteSpace(currentSubject))
        {
            return TemplateSubjectAction.Replace;
        }

        return string.Equals(currentSubject.Trim(), templateSubject.Trim(), StringComparison.Ordinal) ? TemplateSubjectAction.Keep : TemplateSubjectAction.Ask;
    }

    /// <summary>插入範本之前要先確認：草稿不是未修改，而且有內容將被取代。</summary>
    /// <param name="isPristine">草稿是未修改。</param>
    /// <param name="documentJson">草稿目前的文件模型。</param>
    public static bool NeedsConfirmation(bool isPristine, string? documentJson) =>
        !isPristine && TemplateDocument.HasReplaceableContent(documentJson);

    /// <summary>從草稿建立範本時保存的主旨：回覆與轉寄類的主旨（帶前綴、屬於那個討論串）不保存，是空字串。</summary>
    public static string SubjectFromDraft(DraftKind kind, string subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        return kind is DraftKind.New or DraftKind.Resend ? subject.Trim() : string.Empty;
    }

    /// <summary>
    /// 內建變數的值，以範本中出現的名稱為鍵。<paramref name="names"/> 是可以辨識的內建變數名稱（呼叫端提供各介面語言的名稱，
    /// 範本在另一種語言下建立時也能填值）；沒有值的內建變數（沒有收件者、身分沒有顯示名稱）值為 <see langword="null"/>，保留為空白變數。
    /// </summary>
    /// <param name="names">變數名稱到內建變數；比較區分大小寫。</param>
    /// <param name="addresses">草稿的收件者；第一位收件者取自收件者欄位。</param>
    /// <param name="identity">寄件身分；還沒有選擇時為 <see langword="null"/>。</param>
    /// <param name="today">今天（介面的本地日期）。</param>
    /// <param name="culture">介面語言；日期依它的長日期格式。</param>
    public static IReadOnlyDictionary<string, string?> BuiltInValues(
        IReadOnlyDictionary<string, BuiltInVariable> names,
        DraftAddresses addresses,
        SendingIdentity? identity,
        DateOnly today,
        CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(addresses);
        ArgumentNullException.ThrowIfNull(culture);
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach ((string name, BuiltInVariable variable) in names)
        {
            values[name] = variable switch
            {
                BuiltInVariable.RecipientName => RecipientName(addresses),
                BuiltInVariable.MyName => string.IsNullOrWhiteSpace(identity?.DisplayName) ? null : identity.DisplayName.Trim(),
                _ => today.ToString(culture.DateTimeFormat.LongDatePattern, culture),
            };
        }

        return values;
    }

    private static string? RecipientName(DraftAddresses addresses)
    {
        if (addresses.To.Count == 0)
        {
            return null;
        }

        EmailAddress first = addresses.To[0];
        if (!string.IsNullOrWhiteSpace(first.DisplayName))
        {
            return first.DisplayName.Trim();
        }

        int at = first.Address.LastIndexOf('@');
        string local = at > 0 ? first.Address[..at] : first.Address;
        return local.Length > 0 ? local : null;
    }
}
