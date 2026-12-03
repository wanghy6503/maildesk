using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Sync;

/// <summary>列出資料夾寫入的結果。</summary>
/// <param name="Folders">被同步的資料夾，依伺服器列出的順序。</param>
/// <param name="Labels">使用標籤的帳號的標籤目錄；不使用標籤時為 <see langword="null"/>。</param>
/// <param name="Removed">被刪除的集合。</param>
public sealed record FolderListingResult(IReadOnlyList<SyncFolder> Folders, LabelDirectory? Labels, IReadOnlyList<FolderId> Removed);

/// <summary>把伺服器列出的資料夾寫成帳號的集合。</summary>
public static class FolderListingWriter
{
    /// <summary>
    /// 在一個交易中把列出的資料夾寫成集合：被同步的資料夾與（使用標籤的帳號的）標籤以 <see cref="MailStore.UpsertCollection"/> 寫入偵測到的角色；
    /// 伺服器上已不存在的資料夾刪除。伺服器沒有列出的標籤只在沒有任何郵件指派時刪除：Gmail 可以在 IMAP 中隱藏標籤，
    /// LIST 不列出它，郵件的 X-GM-LABELS 卻仍然帶著它；若照樣刪除，每次寫入郵件時又以不認得的名稱建立、下次列出時再刪除，
    /// 郵件的這個標籤就會遺失。保留的標籤也放進標籤目錄。伺服器上真的刪除的標籤，在郵件的標籤更新之後沒有指派，下一次列出時刪除。
    /// </summary>
    /// <param name="transaction">寫入交易。</param>
    /// <param name="store">郵件儲存。</param>
    /// <param name="account">帳號。</param>
    /// <param name="listing">伺服器列出的資料夾。</param>
    public static FolderListingResult Write(IWriteTransaction transaction, MailStore store, AccountId account, FolderListing listing)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(listing);
        store.SetUsesLabels(transaction, account, listing.UsesLabels);
        List<(long Id, string Kind, string Path)> existing = transaction.Query(
            "SELECT id, kind, path FROM folder WHERE account_id = @account AND kind IN ('folder', 'label')",
            r => (r.GetInt64(0), r.GetString(1), r.GetString(2)),
            ("@account", account.Value));

        var kept = new HashSet<long>();
        var synced = new List<(FolderId Id, string Path)>();
        var labels = new Dictionary<string, FolderId>(StringComparer.Ordinal);
        var systemLabels = new Dictionary<GmailSystemLabel, FolderId>();
        string? labelDelimiter = null;
        string? folderDelimiter = null;
        foreach (RemoteFolder remote in listing.Folders)
        {
            bool isLabel = remote.Treatment == FolderTreatment.Label;
            if (remote.Treatment == FolderTreatment.Ignored || (isLabel && !listing.UsesLabels))
            {
                continue;
            }

            string? delimiter = remote.Delimiter?.ToString();
            FolderId id = store.UpsertCollection(transaction, account, isLabel ? CollectionKind.Label : CollectionKind.Folder, remote.Path, delimiter, remote.Role);
            kept.Add(id.Value);
            if (isLabel)
            {
                labels[remote.Path] = id;
                labelDelimiter ??= delimiter;
                if (remote.SystemLabel is { } system)
                {
                    systemLabels[system] = id;
                }
            }
            else
            {
                synced.Add((id, remote.Path));
                folderDelimiter ??= delimiter;
            }
        }

        var removed = new List<FolderId>();
        foreach ((long id, string kind, string path) in existing.Where(row => !kept.Contains(row.Id)))
        {
            if (listing.UsesLabels && kind == "label" && HasAssignments(transaction, id))
            {
                labels.TryAdd(path, new FolderId(id));
                continue;
            }

            store.DeleteCollection(transaction, new FolderId(id));
            removed.Add(new FolderId(id));
        }

        // 角色以儲存的結果為準：被同一帳號的其他集合佔用或使用者指定的角色不被偵測覆蓋
        Dictionary<long, string> roles = transaction.Query(
                "SELECT id, role FROM folder WHERE account_id = @account AND kind = 'folder'",
                r => (Id: r.GetInt64(0), Role: r.GetString(1)),
                ("@account", account.Value))
            .ToDictionary(row => row.Id, row => row.Role);
        SyncFolder[] folders = [.. synced.Select(entry => new SyncFolder(entry.Id, entry.Path, RoleOf(roles[entry.Id.Value])))];
        LabelDirectory? directory = listing.UsesLabels ? new LabelDirectory(labels, systemLabels, labelDelimiter ?? folderDelimiter) : null;
        return new FolderListingResult(folders, directory, removed);
    }

    private static bool HasAssignments(IWriteTransaction transaction, long label) =>
        transaction.Query("SELECT 1 FROM message_label WHERE label_id = @label LIMIT 1", _ => true, ("@label", label)).Count > 0;

    private static CollectionRole RoleOf(string role) =>
        Enum.GetValues<CollectionRole>().FirstOrDefault(value => MailSql.Name(value) == role, CollectionRole.General);
}
