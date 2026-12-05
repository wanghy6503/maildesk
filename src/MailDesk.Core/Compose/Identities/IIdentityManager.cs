using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Compose.Identities;

/// <summary>新增或修改一個寄件身分時填寫的欄位。</summary>
/// <param name="Address">位址；帳號身分的位址不能修改，必須等於原本的位址（不分大小寫）。</param>
/// <param name="DisplayName">顯示名稱；沒有時是空字串。前後的空白在保存時去掉。</param>
/// <param name="ReplyTo">回覆地址；沒有時為 <see langword="null"/> 或空白。</param>
/// <param name="DefaultSignature">預設簽名；沒有時為 <see langword="null"/>。</param>
public sealed record IdentityEdit(string Address, string DisplayName, string? ReplyTo, SignatureId? DefaultSignature);

/// <summary>身分的新增、修改或刪除的結果。</summary>
public enum IdentityChangeStatus
{
    /// <summary>已保存（或已刪除）。</summary>
    Saved,

    /// <summary>帳號或身分不存在（可能已被刪除）。</summary>
    NotFound,

    /// <summary>位址不是合法的電子郵件位址。</summary>
    InvalidAddress,

    /// <summary>同一個帳號中已經有相同位址（不分大小寫）的身分。</summary>
    DuplicateAddress,

    /// <summary>回覆地址不是合法的電子郵件位址。</summary>
    InvalidReplyTo,

    /// <summary>帳號身分的位址就是登入的信箱，不能修改。</summary>
    AccountAddressLocked,

    /// <summary>帳號身分不能刪除。</summary>
    AccountIdentityRequired,

    /// <summary>指定的預設簽名不存在（可能已被刪除）。</summary>
    SignatureNotFound,
}

/// <summary>身分的新增、修改或刪除的結果。</summary>
/// <param name="Status">結果。</param>
/// <param name="Identity">新增或修改的身分；失敗或刪除時為 <see langword="null"/>。</param>
public sealed record IdentityChangeResult(IdentityChangeStatus Status, IdentityId? Identity = null)
{
    /// <summary>已保存。</summary>
    public bool Succeeded => Status == IdentityChangeStatus.Saved;
}

/// <summary>管理介面列出的一個帳號與它的寄件身分。</summary>
/// <param name="Account">帳號。</param>
/// <param name="Address">帳號的位址。</param>
/// <param name="DisplayName">帳號的顯示名稱；沒有時是空字串。</param>
/// <param name="IsEnabled">帳號啟用中（停用中的帳號不能寄送，但它的身分仍可以管理）。</param>
/// <param name="Identities">帳號的身分，依排序（帳號身分不一定在最前面）。</param>
public sealed record IdentityAccount(AccountId Account, string Address, string DisplayName, bool IsEnabled, IReadOnlyList<SendingIdentity> Identities);

/// <summary>
/// 寄件身分的管理：列出所有帳號的身分、新增別名、修改與刪除。
/// </summary>
/// <remarks>
/// <para>
/// 規則：帳號身分不能刪除、位址不能修改；別名的位址必須合法、同一帳號內不分大小寫不重複；回覆地址空白表示沒有。
/// 位址、顯示名稱或回覆地址改變時身分的版本加一（排定的寄送據此發現寄件者已改變）。
/// </para>
/// <para>
/// 身分新增、刪除或位址改變時，「我的位址」隨之改變，在同一個交易中重算該帳號所有討論串的寄件者與收件者彙總。
/// 刪除身分時，使用它的草稿改用同一帳號的帳號身分；以它為寄件者、尚未提交的寄送不改用其他身分（提交前的檢查會擋下）。
/// </para>
/// <para>失敗以結果回傳，不擲例外；只有取消擲出 <see cref="OperationCanceledException"/>。</para>
/// </remarks>
public interface IIdentityManager
{
    /// <summary>身分新增、修改或刪除之後（交易已提交）引發；處理常式在寫入的呼叫端的執行緒上執行，必須立即返回。</summary>
    event EventHandler? Changed;

    /// <summary>所有帳號（包含停用中的）與它們的身分，依帳號的排序。</summary>
    Task<IReadOnlyList<IdentityAccount>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>為帳號新增一個別名身分，排在帳號所有身分之後。</summary>
    Task<IdentityChangeResult> AddAsync(AccountId account, IdentityEdit edit, CancellationToken cancellationToken = default);

    /// <summary>修改一個身分。帳號身分只能修改顯示名稱、回覆地址與預設簽名。</summary>
    Task<IdentityChangeResult> UpdateAsync(IdentityId identity, IdentityEdit edit, CancellationToken cancellationToken = default);

    /// <summary>刪除一個別名身分；帳號身分不能刪除。</summary>
    Task<IdentityChangeResult> DeleteAsync(IdentityId identity, CancellationToken cancellationToken = default);
}
