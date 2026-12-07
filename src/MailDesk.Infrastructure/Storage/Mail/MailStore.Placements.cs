using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Operations;

namespace MailDesk.Infrastructure.Storage.Mail;

public sealed partial class MailStore
{
    /// <summary>
    /// 新增或更新副本（以資料夾、世代與 UID 識別）與它的旗標。
    /// </summary>
    /// <remarks>
    /// 使用標籤的帳號每封郵件最多一份副本，只能在所有郵件、垃圾郵件或垃圾桶：寫入新副本時移除同一封郵件的其他副本。
    /// 同一個位置原本是另一封郵件的副本時，改為這封郵件的副本（伺服器不會在同一個世代重用 UID，這只是讓本機資料跟上伺服器）。
    /// 同一個識別鍵在同一個資料夾出現兩次時是兩份副本，不合併。
    /// </remarks>
    /// <exception cref="InvalidOperationException">郵件或資料夾不存在、兩者屬於不同帳號、集合不是資料夾，或違反使用標籤的帳號的副本規則。</exception>
    public void UpsertPlacement(IWriteTransaction transaction, MessageId message, FolderId folder, long uidValidity, long uid, PlacementFlagSet flags)
    {
        MailTransactionState state = Begin(transaction);
        ArgumentOutOfRangeException.ThrowIfLessThan(uidValidity, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(uid, 1);
        long flagBits = FlagBits(flags);
        MessageRow row = LoadMessage(transaction, message);
        CollectionRow collection = LoadCollection(transaction, folder);
        if (collection.Account != row.Account)
        {
            throw new InvalidOperationException("A placement must be in a folder of the message's account.");
        }

        if (collection.Kind != MailSql.FolderKind)
        {
            throw new InvalidOperationException("Placements are only in folders; labels are assigned with SetLabels.");
        }

        AccountFacts facts = Account(transaction, state, row.Account);
        RequireServerAccount(facts);
        bool changed = false;
        if (facts.UsesLabels)
        {
            if (!IsPlacementRole(collection.Role))
            {
                throw new InvalidOperationException("In an account that uses labels, messages are only in the all mail, junk and trash folders.");
            }

            changed = transaction.Execute(
                "DELETE FROM placement WHERE message_id = @message AND NOT (folder_id = @folder AND uid_validity = @uidValidity AND uid = @uid)",
                ("@message", row.Id),
                ("@folder", collection.Id),
                ("@uidValidity", uidValidity),
                ("@uid", uid)) > 0;
        }

        List<(long Id, long Message, long Flags)> slots = Slot(transaction, collection.Id, uidValidity, uid);
        if (slots.Count == 0)
        {
            transaction.Execute(
                "INSERT INTO placement (message_id, folder_id, uid_validity, uid, flags) VALUES (@message, @folder, @uidValidity, @uid, @flags)",
                ("@message", row.Id),
                ("@folder", collection.Id),
                ("@uidValidity", uidValidity),
                ("@uid", uid),
                ("@flags", flagBits));
            changed = true;
        }
        else if (slots[0].Message != row.Id || slots[0].Flags != flagBits)
        {
            transaction.Execute(
                "UPDATE placement SET message_id = @message, flags = @flags WHERE id = @id",
                ("@message", row.Id),
                ("@flags", flagBits),
                ("@id", slots[0].Id));
            if (slots[0].Message != row.Id)
            {
                Touch(transaction, state, [slots[0].Message], threads: true, changed: true);
            }

            changed = true;
        }

        if (changed)
        {
            Touch(transaction, state, row, thread: true);
        }
    }

    /// <summary>更新一份副本的旗標。</summary>
    /// <returns>副本存在。</returns>
    public bool SetPlacementFlags(IWriteTransaction transaction, FolderId folder, long uidValidity, long uid, PlacementFlagSet flags)
    {
        MailTransactionState state = Begin(transaction);
        long flagBits = FlagBits(flags);
        List<(long Id, long Message, long Flags)> slots = Slot(transaction, folder.Value, uidValidity, uid);
        if (slots.Count == 0)
        {
            return false;
        }

        if (slots[0].Flags != flagBits)
        {
            transaction.Execute("UPDATE placement SET flags = @flags WHERE id = @id", ("@flags", flagBits), ("@id", slots[0].Id));

            // 旗標只經由郵件的旗標影響討論串，討論串是否重算由郵件旗標的重算決定
            Touch(transaction, state, [slots[0].Message], threads: false, changed: true);
        }

        return true;
    }

    /// <summary>移除一份副本。郵件失去最後一份副本時成為孤兒。</summary>
    /// <returns>副本存在。</returns>
    public bool RemovePlacement(IWriteTransaction transaction, FolderId folder, long uidValidity, long uid)
    {
        MailTransactionState state = Begin(transaction);
        List<long> messages = transaction.Query(
            "DELETE FROM placement WHERE folder_id = @folder AND uid_validity = @uidValidity AND uid = @uid RETURNING message_id",
            r => r.GetInt64(0),
            ("@folder", folder.Value),
            ("@uidValidity", uidValidity),
            ("@uid", uid));
        Touch(transaction, state, messages, threads: true, changed: true);
        return messages.Count > 0;
    }

    /// <summary>
    /// 移除資料夾中世代不是 <paramref name="uidValidity"/> 的所有副本；資料夾的 UIDVALIDITY 改變時使用。
    /// 同一個交易中，這個資料夾舊世代的等待中與送出中操作改為失敗：它們的 UID 不再指向同一封郵件。
    /// </summary>
    /// <returns>移除的副本數。</returns>
    public int RemovePlacementsOutsideEpoch(IWriteTransaction transaction, FolderId folder, long uidValidity)
    {
        MailTransactionState state = Begin(transaction);
        OperationWrites.FailOutsideEpoch(transaction, folder.Value, uidValidity, Now(state));
        List<long> messages = transaction.Query(
            "DELETE FROM placement WHERE folder_id = @folder AND uid_validity <> @uidValidity RETURNING message_id",
            r => r.GetInt64(0),
            ("@folder", folder.Value),
            ("@uidValidity", uidValidity));
        Touch(transaction, state, messages, threads: true, changed: true);
        return messages.Count;
    }

    /// <summary>以 <paramref name="labels"/> 整組取代郵件帶有的標籤。</summary>
    /// <exception cref="InvalidOperationException">帳號不使用標籤卻指定了標籤。</exception>
    /// <exception cref="ArgumentException">有不是同一帳號標籤的集合。</exception>
    public void SetLabels(IWriteTransaction transaction, MessageId message, IReadOnlyCollection<FolderId> labels)
    {
        MailTransactionState state = Begin(transaction);
        ArgumentNullException.ThrowIfNull(labels);
        MessageRow row = LoadMessage(transaction, message);
        HashSet<long> wanted = [.. labels.Select(l => l.Value)];
        if (wanted.Count > 0)
        {
            if (!Account(transaction, state, row.Account).UsesLabels)
            {
                throw new InvalidOperationException("Only messages of accounts that use labels have labels.");
            }

            long valid = transaction.Int64(
                "SELECT count(*) FROM folder WHERE id IN (SELECT value FROM json_each(@ids)) AND account_id = @account AND kind = 'label'",
                ("@ids", MailSql.JsonArray(wanted)),
                ("@account", row.Account));
            if (valid != wanted.Count)
            {
                throw new ArgumentException("Every label must be a label of the message's account.", nameof(labels));
            }
        }

        HashSet<long> current = [.. transaction.Query("SELECT label_id FROM message_label WHERE message_id = @id", r => r.GetInt64(0), ("@id", row.Id))];
        long[] removed = [.. current.Except(wanted)];
        long[] added = [.. wanted.Except(current)];
        if (removed.Length == 0 && added.Length == 0)
        {
            return;
        }

        transaction.Execute(
            "DELETE FROM message_label WHERE message_id = @id AND label_id IN (SELECT value FROM json_each(@labels))",
            ("@id", row.Id),
            ("@labels", MailSql.JsonArray(removed)));
        transaction.Execute(
            "INSERT INTO message_label (message_id, label_id) SELECT @id, value FROM json_each(@labels)",
            ("@id", row.Id),
            ("@labels", MailSql.JsonArray(added)));
        Touch(transaction, state, row, thread: true);
    }

    private static List<(long Id, long Message, long Flags)> Slot(IWriteTransaction transaction, long folder, long uidValidity, long uid) =>
        transaction.Query(
            "SELECT id, message_id, flags FROM placement WHERE folder_id = @folder AND uid_validity = @uidValidity AND uid = @uid",
            r => (r.GetInt64(0), r.GetInt64(1), r.GetInt64(2)),
            ("@folder", folder),
            ("@uidValidity", uidValidity),
            ("@uid", uid));

    private static long FlagBits(PlacementFlagSet flags)
    {
        const PlacementFlagSet all = PlacementFlagSet.Seen | PlacementFlagSet.Flagged | PlacementFlagSet.Draft | PlacementFlagSet.Answered | PlacementFlagSet.Forwarded;
        if ((flags & ~all) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(flags), flags, "Unknown placement flag.");
        }

        return (long)flags;
    }
}
