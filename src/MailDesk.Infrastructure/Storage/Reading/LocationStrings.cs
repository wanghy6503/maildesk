using System.Globalization;
using System.Resources;
using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Storage.Reading;

/// <summary>
/// 郵件所在的資料夾與標籤在詳細標頭中的名稱。有角色的集合以角色的名稱呈現（伺服器上的名稱因語言與供應者而異），
/// 其餘以伺服器上的名稱呈現。依目前的介面文化取用。
/// </summary>
internal static class LocationStrings
{
    private static readonly ResourceManager Resources = new(typeof(LocationStrings).FullName!, typeof(LocationStrings).Assembly);

    /// <summary>集合的顯示名稱；沒有角色時是 <paramref name="storedName"/>。</summary>
    public static string For(FolderRole role, string storedName)
    {
        string? key = role switch
        {
            FolderRole.Inbox => "Inbox",
            FolderRole.Drafts => "Drafts",
            FolderRole.Sent => "Sent",
            FolderRole.Archive => "Archive",
            FolderRole.Junk => "Junk",
            FolderRole.Trash => "Trash",
            _ => null,
        };

        return key is null ? storedName : Get(key);
    }

    private static string Get(string key) =>
        Resources.GetString(key, CultureInfo.CurrentUICulture)
        ?? throw new MissingManifestResourceException($"The resource '{key}' is not defined in '{Resources.BaseName}'.");
}
