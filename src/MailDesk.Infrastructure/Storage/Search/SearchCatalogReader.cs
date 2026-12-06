using System.Globalization;
using System.Resources;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Storage.Search;

/// <summary>一個帳號的識別碼、位址與名稱，供 <c>account:</c> 比對。</summary>
internal sealed record SearchAccount(AccountId Id, string Address, string Name);

/// <summary>搜尋需要的資料夾、標籤、檢視集合與帳號，取自同一個讀取交易。</summary>
/// <param name="Locations">位置的解析（含介面語言的角色名稱）。</param>
/// <param name="Accounts">所有帳號。</param>
internal sealed record SearchCatalog(SearchLocationCatalog Locations, IReadOnlyList<SearchAccount> Accounts);

/// <summary>
/// 從資料庫讀出搜尋的目錄。有角色的集合以角色的名稱為顯示名稱；使用標籤的帳號的所有郵件資料夾以封存的角色呈現，
/// 與資料夾窗格相同。介面語言的角色名稱取自詳細標頭使用的角色名稱資源，星號與所有郵件兩個檢視另有自己的資源。
/// </summary>
internal static class SearchCatalogReader
{
    /// <summary>詳細標頭中資料夾角色的名稱：沿用同一份資源，搜尋接受的名稱與畫面上看到的一致。</summary>
    private static readonly ResourceManager FolderRoleNames = new("MailDesk.Infrastructure.Storage.Reading.LocationStrings", typeof(SearchCatalogReader).Assembly);

    private static readonly ResourceManager ViewNames = new(typeof(SearchLocationStrings).FullName!, typeof(SearchCatalogReader).Assembly);

    private static readonly (string Key, SearchLocationRole Role, ResourceManager Resources)[] RoleNames =
    [
        ("Inbox", SearchLocationRole.Inbox, FolderRoleNames),
        ("Drafts", SearchLocationRole.Drafts, FolderRoleNames),
        ("Sent", SearchLocationRole.Sent, FolderRoleNames),
        ("Archive", SearchLocationRole.Archive, FolderRoleNames),
        ("Junk", SearchLocationRole.Spam, FolderRoleNames),
        ("Trash", SearchLocationRole.Trash, FolderRoleNames),
        ("Starred", SearchLocationRole.Starred, ViewNames),
        ("AllMail", SearchLocationRole.All, ViewNames),
    ];

    /// <summary>讀出所有集合與帳號；<paramref name="culture"/> 是介面語言，決定接受的角色名稱與角色集合的顯示名稱。</summary>
    public static SearchCatalog Read(SqliteConnection connection, SqliteTransaction transaction, CultureInfo culture)
    {
        Dictionary<SearchLocationRole, string> names = RoleNames.ToDictionary(
            entry => entry.Role,
            entry => entry.Resources.GetString(entry.Key, culture) ?? throw new MissingManifestResourceException($"The resource '{entry.Key}' is not defined."));

        var locations = new List<SearchLocation>();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT id, account_id, kind, role, path, delimiter FROM folder ORDER BY account_id, id";
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                string path = reader.GetString(4);
                SearchLocationRole? role = Role(reader.GetString(3));
                locations.Add(new SearchLocation(
                    new FolderId(reader.GetInt64(0)),
                    new AccountId(reader.GetInt64(1)),
                    Kind(reader.GetString(2)),
                    role,
                    path,
                    role is { } r ? names[r] : LastSegment(path, reader.StringOrNull(5))));
            }
        }

        var accounts = new List<SearchAccount>();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT id, address, display_name FROM account ORDER BY id";
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                accounts.Add(new SearchAccount(new AccountId(reader.GetInt64(0)), reader.GetString(1), reader.GetString(2)));
            }
        }

        return new SearchCatalog(new SearchLocationCatalog(locations, names.Select(n => new KeyValuePair<string, SearchLocationRole>(n.Value, n.Key))), accounts);
    }

    private static SearchLocationKind Kind(string kind) => kind switch
    {
        MailSql.LabelKind => SearchLocationKind.Label,
        MailSql.ViewKind => SearchLocationKind.View,
        _ => SearchLocationKind.Folder,
    };

    private static SearchLocationRole? Role(string role) => role switch
    {
        "inbox" => SearchLocationRole.Inbox,
        "sent" => SearchLocationRole.Sent,
        MailSql.DraftsRole => SearchLocationRole.Drafts,
        "archive" or MailSql.AllRole => SearchLocationRole.Archive,
        MailSql.TrashRole => SearchLocationRole.Trash,
        MailSql.JunkRole => SearchLocationRole.Spam,
        MailSql.StarredViewRole => SearchLocationRole.Starred,
        MailSql.AllMailViewRole => SearchLocationRole.All,
        _ => null,
    };

    private static string LastSegment(string path, string? delimiter)
    {
        if (string.IsNullOrEmpty(delimiter))
        {
            return path;
        }

        int last = path.LastIndexOf(delimiter, StringComparison.Ordinal);
        return last >= 0 && last + delimiter.Length < path.Length ? path[(last + delimiter.Length)..] : path;
    }
}
