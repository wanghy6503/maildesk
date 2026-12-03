using System.Collections.Frozen;
using MailDesk.Infrastructure.Storage.Mail;
using MailKit;

namespace MailDesk.Infrastructure.Protocols.Imap;

/// <summary>一個資料夾的處理方式、偵測到的角色與代表的 Gmail 系統標籤。</summary>
public readonly record struct FolderClassification(FolderTreatment Treatment, CollectionRole Role, GmailSystemLabel? SystemLabel);

/// <summary>判定資料夾的處理方式與角色。</summary>
public static partial class FolderClassifier
{
    /// <summary>
    /// 沒有 SPECIAL-USE 屬性時以名稱判定角色的常見名稱：去掉命名空間的前綴後轉小寫的完整路徑。
    /// 只比對最上層的名稱，所以使用者自己建的「封存/2024」之類的子資料夾不會被當成角色資料夾。
    /// </summary>
    public static readonly FrozenDictionary<string, CollectionRole> CommonNames = BuildCommonNames();

    /// <summary>判定一個資料夾。</summary>
    /// <param name="path">完整路徑（已解碼）。</param>
    /// <param name="attributes">LIST 回應的屬性。</param>
    /// <param name="namespacePrefix">個人命名空間的前綴，例如 <c>INBOX.</c>；沒有時是空字串。</param>
    /// <param name="usesLabels">帳號使用標籤（X-GM-EXT-1）。</param>
    public static FolderClassification Classify(string path, FolderAttributes attributes, string namespacePrefix, bool usesLabels)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(namespacePrefix);
        bool inbox = string.Equals(path, "INBOX", StringComparison.OrdinalIgnoreCase);
        return usesLabels ? ClassifyLabelAccount(inbox, attributes) : ClassifyFolderAccount(path, inbox, attributes, namespacePrefix);
    }

    /// <summary>以常見名稱判定角色；名稱表中沒有時為 <see langword="null"/>。</summary>
    public static CollectionRole? RoleFromName(string path, string namespacePrefix)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(namespacePrefix);
        string name = namespacePrefix.Length > 0 && path.StartsWith(namespacePrefix, StringComparison.OrdinalIgnoreCase)
            ? path[namespacePrefix.Length..]
            : path;
        return CommonNames.TryGetValue(name.ToLowerInvariant(), out CollectionRole role) ? role : null;
    }

    /// <summary>
    /// 使用標籤的帳號：只有所有郵件、垃圾郵件、垃圾桶三個是要同步的資料夾，其餘都是標籤；角色只看收件匣的名稱與屬性，
    /// 不比對名稱表（使用者自建的標籤即使叫「Sent」也只是一般的標籤）。
    /// </summary>
    private static FolderClassification ClassifyLabelAccount(bool inbox, FolderAttributes attributes)
    {
        if (inbox)
        {
            return new(FolderTreatment.Label, CollectionRole.Inbox, GmailSystemLabel.Inbox);
        }

        if (Has(attributes, FolderAttributes.All))
        {
            return new(FolderTreatment.Synced, CollectionRole.All, null);
        }

        if (Has(attributes, FolderAttributes.Junk))
        {
            return new(FolderTreatment.Synced, CollectionRole.Junk, null);
        }

        if (Has(attributes, FolderAttributes.Trash))
        {
            return new(FolderTreatment.Synced, CollectionRole.Trash, null);
        }

        if (Has(attributes, FolderAttributes.Flagged))
        {
            return new(FolderTreatment.Ignored, CollectionRole.General, null);
        }

        if (Has(attributes, FolderAttributes.Sent))
        {
            return new(FolderTreatment.Label, CollectionRole.Sent, GmailSystemLabel.Sent);
        }

        if (Has(attributes, FolderAttributes.Drafts))
        {
            return new(FolderTreatment.Label, CollectionRole.Drafts, GmailSystemLabel.Drafts);
        }

        return Has(attributes, FolderAttributes.Important)
            ? new(FolderTreatment.Label, CollectionRole.General, GmailSystemLabel.Important)
            : new(FolderTreatment.Label, CollectionRole.General, null);
    }

    private static FolderClassification ClassifyFolderAccount(string path, bool inbox, FolderAttributes attributes, string namespacePrefix)
    {
        if (inbox)
        {
            return new(FolderTreatment.Synced, CollectionRole.Inbox, null);
        }

        // 不使用標籤的帳號中，\All 與 \Flagged 是虛擬資料夾（例如 ProtonMail Bridge）：內容與其他資料夾重複
        if (Has(attributes, FolderAttributes.All) || Has(attributes, FolderAttributes.Flagged))
        {
            return new(FolderTreatment.Ignored, CollectionRole.General, null);
        }

        CollectionRole? role =
            Has(attributes, FolderAttributes.Drafts) ? CollectionRole.Drafts
            : Has(attributes, FolderAttributes.Sent) ? CollectionRole.Sent
            : Has(attributes, FolderAttributes.Archive) ? CollectionRole.Archive
            : Has(attributes, FolderAttributes.Junk) ? CollectionRole.Junk
            : Has(attributes, FolderAttributes.Trash) ? CollectionRole.Trash
            : RoleFromName(path, namespacePrefix);
        return new(FolderTreatment.Synced, role ?? CollectionRole.General, null);
    }

    private static bool Has(FolderAttributes attributes, FolderAttributes flag) => (attributes & flag) == flag;
}
