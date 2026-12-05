using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Compose;

/// <summary>
/// 寄件身分：寄出郵件時使用的 From。每個帳號恰好有一個帳號身分（位址就是登入的信箱，不能刪除），
/// 另外可以有任意個別名身分。
/// </summary>
/// <param name="Id">識別碼。</param>
/// <param name="Account">所屬帳號。</param>
/// <param name="Address">位址；同一個帳號內不分大小寫不重複。</param>
/// <param name="DisplayName">顯示名稱；沒有時是空字串。</param>
/// <param name="ReplyTo">回覆地址；沒有時為 <see langword="null"/>。</param>
/// <param name="DefaultSignature">預設簽名；沒有時為 <see langword="null"/>。</param>
/// <param name="IsAccountIdentity">是帳號身分。</param>
/// <param name="SortOrder">在帳號內的排序，小的在前。</param>
/// <param name="Version">位址、顯示名稱或回覆地址改變時加一；寄送凍結時記下，提交前比對。</param>
public sealed record SendingIdentity(
    IdentityId Id,
    AccountId Account,
    string Address,
    string DisplayName,
    string? ReplyTo,
    SignatureId? DefaultSignature,
    bool IsAccountIdentity,
    int SortOrder,
    long Version);
