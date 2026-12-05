using MailDesk.Core.Compose;

namespace MailDesk.Presentation.Compose;

/// <summary>寄件者選擇器的一個項目：一個身分與它的顯示文字，依帳號分組。</summary>
/// <param name="Identity">身分。</param>
/// <param name="Text">顯示文字：有顯示名稱時是「名稱 &lt;位址&gt;」，否則是位址。</param>
/// <param name="AccountText">所屬帳號的分組標題：帳號身分的位址。</param>
public sealed record ComposeIdentityOption(SendingIdentity Identity, string Text, string AccountText)
{
    public override string ToString() => Text;

    /// <summary>為身分清單建立選項；分組標題取自每個帳號的帳號身分（找不到時用身分自己的位址）。</summary>
    internal static IReadOnlyList<ComposeIdentityOption> From(IEnumerable<SendingIdentity> identities)
    {
        List<SendingIdentity> all = [.. identities];
        Dictionary<long, string> accounts = all
            .Where(identity => identity.IsAccountIdentity)
            .GroupBy(identity => identity.Account.Value)
            .ToDictionary(group => group.Key, group => group.First().Address);
        return [.. all.Select(identity => new ComposeIdentityOption(
            identity,
            string.IsNullOrWhiteSpace(identity.DisplayName)
                ? identity.Address
                : ComposeStrings.Table.Format("Identity.WithName", identity.DisplayName, identity.Address),
            accounts.GetValueOrDefault(identity.Account.Value, identity.Address)))];
    }
}
