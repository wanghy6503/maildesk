using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Compose;

/// <summary>草稿的收件者、副本與密件副本，各自依加入的順序排列。</summary>
/// <param name="To">收件者。</param>
/// <param name="Cc">副本。</param>
/// <param name="Bcc">密件副本。</param>
public sealed record DraftAddresses(
    IReadOnlyList<EmailAddress> To,
    IReadOnlyList<EmailAddress> Cc,
    IReadOnlyList<EmailAddress> Bcc)
{
    /// <summary>三個欄位都是空的。</summary>
    public static DraftAddresses Empty { get; } = new([], [], []);

    /// <summary>依收件者、副本、密件副本的順序列出所有位址。</summary>
    public IEnumerable<EmailAddress> All => To.Concat(Cc).Concat(Bcc);
}
