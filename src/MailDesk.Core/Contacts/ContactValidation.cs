using System.Text;
using MailDesk.Core.Compose;

namespace MailDesk.Core.Contacts;

/// <summary>手動聯絡人的欄位不能保存的原因。</summary>
public enum ContactProblemKind
{
    /// <summary>沒有任何電子郵件位址。</summary>
    NoAddress,

    /// <summary>位址的格式不合法。</summary>
    InvalidAddress,

    /// <summary>同一個位址（不分大小寫）在這個聯絡人中出現了不只一次。</summary>
    DuplicateAddress,

    /// <summary>位址已屬於另一個手動聯絡人；一個位址只能屬於一個手動聯絡人。</summary>
    AddressInUse,
}

/// <summary>一個不能保存的原因。</summary>
/// <param name="Kind">種類。</param>
/// <param name="Address">有問題的位址（使用者輸入的形式）；<see cref="ContactProblemKind.NoAddress"/> 時為 <see langword="null"/>。</param>
/// <param name="Owner">位址已屬於的聯絡人；只有 <see cref="ContactProblemKind.AddressInUse"/> 時有值。</param>
public sealed record ContactProblem(ContactProblemKind Kind, string? Address = null, ContactId? Owner = null);

/// <summary>聯絡人的欄位不能保存；沒有寫入任何東西。</summary>
public sealed class ContactValidationException : Exception
{
    public ContactValidationException()
        : this([])
    {
    }

    public ContactValidationException(string message)
        : base(message)
    {
        Problems = [];
    }

    public ContactValidationException(string message, Exception innerException)
        : base(message, innerException)
    {
        Problems = [];
    }

    /// <param name="problems">原因，依位址的順序。</param>
    public ContactValidationException(IReadOnlyList<ContactProblem> problems)
        : base("The contact cannot be saved: " + string.Join(", ", (problems ?? []).Select(problem => problem.Kind)))
    {
        ArgumentNullException.ThrowIfNull(problems);
        Problems = problems;
    }

    /// <summary>不能保存的原因，依欄位中位址的順序。</summary>
    public IReadOnlyList<ContactProblem> Problems { get; }
}

/// <summary>手動聯絡人的欄位檢查與清單的搜尋比對。純函式，介面在送出之前、服務在寫入之前都以它檢查。</summary>
public static class ContactValidation
{
    /// <summary>
    /// 檢查保存的形式（<see cref="ContactFields.Normalize"/>）能不能保存：至少一個位址、每個位址的格式合法
    /// （<see cref="AddressValidation.IsValid"/>）、同一個位址不重複。位址是否已屬於另一個聯絡人要查資料，由服務檢查。
    /// </summary>
    /// <returns>不能保存的原因，依位址的順序；可以保存時是空的。</returns>
    public static IReadOnlyList<ContactProblem> Validate(ContactFields fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ContactFields normalized = fields.Normalize();
        if (normalized.EmailAddresses.Count == 0)
        {
            return [new ContactProblem(ContactProblemKind.NoAddress)];
        }

        var problems = new List<ContactProblem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var reported = new HashSet<string>(StringComparer.Ordinal);
        foreach (string address in normalized.EmailAddresses)
        {
            if (!AddressValidation.IsValid(address))
            {
                problems.Add(new ContactProblem(ContactProblemKind.InvalidAddress, address));
            }
            else if (!seen.Add(ContactAddresses.Normalize(address)) && reported.Add(ContactAddresses.Normalize(address)))
            {
                problems.Add(new ContactProblem(ContactProblemKind.DuplicateAddress, address));
            }
        }

        return problems;
    }

    /// <summary>
    /// 清單的搜尋：<paramref name="query"/> 是顯示名稱或任何一個位址的子字串。兩邊都先以 NFKC 正規化（全形英數與半形相同），
    /// 再不分大小寫比對。<paramref name="query"/> 去掉前後空白後是空的時符合每一列。
    /// </summary>
    public static bool Matches(ContactSummary contact, string query)
    {
        ArgumentNullException.ThrowIfNull(contact);
        ArgumentNullException.ThrowIfNull(query);
        string folded = Fold(query.Trim());
        return folded.Length == 0
            || Fold(contact.DisplayName).Contains(folded, StringComparison.OrdinalIgnoreCase)
            || contact.Addresses.Any(address => Fold(address).Contains(folded, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 通訊錄清單的搜尋：<paramref name="query"/> 是顯示的名稱（<paramref name="title"/>）、顯示名稱、任何一個位址、電話或公司的子字串。
    /// 比對方式同 <see cref="Matches(ContactSummary, string)"/>；<paramref name="query"/> 去掉前後空白後是空的時符合每一位。
    /// </summary>
    public static bool MatchesCard(ContactCard card, string title, string query)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(query);
        string folded = Fold(query.Trim());
        return folded.Length == 0
            || new[] { title, card.DisplayName, card.Organization }
                .Concat(card.Emails.Select(email => email.Address))
                .Concat(card.Phones.Select(phone => phone.Number))
                .Any(text => Fold(text).Contains(folded, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 群組名稱的開頭符合 <paramref name="query"/>：兩邊都先以 NFKC 正規化、去掉前後空白，再不分大小寫比對。
    /// <paramref name="query"/> 是空白時不符合。
    /// </summary>
    public static bool StartsWith(string name, string query)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(query);
        string folded = Fold(query.Trim());
        return folded.Length > 0 && Fold(name.Trim()).StartsWith(folded, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>NFKC 正規化；含有不成對的代理字元而無法正規化的文字（來自郵件標頭的損壞名稱）保持原樣。</summary>
    private static string Fold(string text)
    {
        try
        {
            return text.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            return text;
        }
    }
}
