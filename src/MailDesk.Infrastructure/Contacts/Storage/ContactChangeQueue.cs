using System.Text.Json;
using MailDesk.Core.Contacts;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Contacts.Storage;

/// <summary>
/// 待送出變更的內容（JSON）：新增的穩定識別、修改的欄位與新值、群組的名稱與成員的增減（聯絡人的識別碼，送出時才換成伺服器的 <c>UID</c>）。
/// 放棄的變更另外保存對象當時的欄位，供需要處理的說明與「在這台電腦重新建立」使用。
/// </summary>
internal sealed class ChangePayload
{
    public string? ClientKey { get; set; }

    public string[]? Changed { get; set; }

    public JsonElement? After { get; set; }

    public string? Name { get; set; }

    public long[]? Add { get; set; }

    public long[]? Remove { get; set; }

    public static ChangePayload Read(string json) => ContactJson.Deserialize<ChangePayload>(json);

    public string Write() => ContactJson.Serialize(this);

    public ContactCard? AfterCard => After is { ValueKind: JsonValueKind.Object } after ? ContactJson.ReadCard(after.GetRawText()) : null;

    public ContactCardFields ChangedFields => ContactJson.Fields(Changed);

    public ChangePayload WithAfter(ContactCard card)
    {
        using var document = JsonDocument.Parse(ContactJson.Write(card));
        After = document.RootElement.Clone();
        return this;
    }
}

/// <summary>
/// 同步的通訊錄的寫入：在呼叫端的寫入交易中記下意圖並套用合併的規則。顯示的欄位由呼叫端更新；這裡只處理變更的列。
/// </summary>
/// <remarks>
/// 合併只發生在還沒送出（等待中）的變更上，送出中的變更不合併，之後的變更排在它後面：
/// 修改＋修改＝一筆修改（欄位取聯集、後者的值）；新增＋修改＝新增（送出時以當時顯示的欄位建立）；新增＋刪除＝兩者都不送（聯絡人直接刪除）；
/// 修改＋刪除＝刪除。群組相同：新增吸收之後的改名與成員的增減，改名取最後一次，成員的增減互相抵銷。
/// 版本衝突而需要處理的變更仍是有效的意圖：刪除時一併捨棄，其他時候新的變更排在它後面。
/// </remarks>
internal static class ContactChangeQueue
{
    /// <summary>新增的聯絡人（顯示的列已寫入，<c>UID</c> 就是 <paramref name="clientKey"/>）。</summary>
    public static void ContactCreated(SqliteConnection connection, SqliteTransaction transaction, long book, long contact, string clientKey, string title, long now) =>
        Insert(connection, transaction, book, contact, null, ChangeStates.Create, new ChangePayload { ClientKey = clientKey }, null, title, now);

    /// <summary>修改了顯示的欄位（<paramref name="before"/> 是修改前的列，顯示的欄位由呼叫端改為 <paramref name="after"/>）。</summary>
    public static void ContactUpdated(SqliteConnection connection, SqliteTransaction transaction, ContactRow before, ContactCard after, string title, long now)
    {
        ContactCardFields changed = before.Card.ChangedFields(after.Normalize());
        if (changed == ContactCardFields.None)
        {
            return;
        }

        ChangeRow? last = ContactRows.ChangesOf(connection, transaction, before.Id, null).LastOrDefault();
        if (last is { State: ChangeStates.Pending, Kind: ChangeStates.Create })
        {
            return;
        }

        if (last is { State: ChangeStates.Pending, Kind: ChangeStates.Update })
        {
            ChangePayload merged = ChangePayload.Read(last.Payload);
            merged.Changed = ContactJson.FieldNames(merged.ChangedFields | changed);
            SetPayload(connection, transaction, last.Id, merged.WithAfter(after));
            return;
        }

        Insert(
            connection,
            transaction,
            before.Book,
            before.Id,
            null,
            ChangeStates.Update,
            new ChangePayload { Changed = ContactJson.FieldNames(changed) }.WithAfter(after),
            before.ETag,
            title,
            now);
    }

    /// <summary>
    /// 刪除聯絡人。還沒送出的新增：聯絡人直接刪除（連同它的變更），傳回 <see langword="true"/>；
    /// 否則捨棄還沒送出的修改、標示等待刪除並記下刪除的意圖，傳回 <see langword="false"/>。
    /// </summary>
    public static bool ContactDeleted(SqliteConnection connection, SqliteTransaction transaction, ContactRow contact, string title, long now)
    {
        List<ChangeRow> live = ContactRows.ChangesOf(connection, transaction, contact.Id, null);
        if (live.Any(change => change.Kind == ChangeStates.Create && change.State != ChangeStates.Sending))
        {
            ContactRows.Execute(connection, transaction, "DELETE FROM contact WHERE id = @id", ("@id", contact.Id));
            return true;
        }

        foreach (ChangeRow change in live.Where(change => change.Kind == ChangeStates.Update && change.State != ChangeStates.Sending))
        {
            Delete(connection, transaction, change.Id);
        }

        ContactRows.Execute(connection, transaction, "UPDATE contact SET pending_delete = 1, modified_at = @now WHERE id = @id", ("@now", now), ("@id", contact.Id));
        Insert(connection, transaction, contact.Book, contact.Id, null, ChangeStates.Delete, new ChangePayload(), contact.ETag, title, now);
        return false;
    }

    /// <summary>新增的群組（顯示的列已寫入）。</summary>
    public static void GroupCreated(SqliteConnection connection, SqliteTransaction transaction, long book, long group, string clientKey, string name, long now) =>
        Insert(connection, transaction, book, null, group, ChangeStates.GroupCreate, new ChangePayload { ClientKey = clientKey }, null, name, now);

    /// <summary>群組改名（顯示的名稱由呼叫端更新）。</summary>
    public static void GroupRenamed(SqliteConnection connection, SqliteTransaction transaction, GroupRow group, string name, long now)
    {
        List<ChangeRow> pending = PendingOf(connection, transaction, group.Id);
        if (pending.Any(change => change.Kind == ChangeStates.GroupCreate))
        {
            return;
        }

        if (pending.FirstOrDefault(change => change.Kind == ChangeStates.GroupRename) is { } rename)
        {
            ChangePayload payload = ChangePayload.Read(rename.Payload);
            payload.Name = name;
            SetPayload(connection, transaction, rename.Id, payload);
            return;
        }

        Insert(connection, transaction, group.Book, null, group.Id, ChangeStates.GroupRename, new ChangePayload { Name = name }, group.ETag, group.Name, now);
    }

    /// <summary>加入與移出成員（顯示的成員關係由呼叫端更新）；兩者都是空的時不做任何事。</summary>
    public static void GroupMembersChanged(SqliteConnection connection, SqliteTransaction transaction, GroupRow group, IReadOnlyCollection<long> added, IReadOnlyCollection<long> removed, long now)
    {
        if (added.Count == 0 && removed.Count == 0)
        {
            return;
        }

        List<ChangeRow> pending = PendingOf(connection, transaction, group.Id);
        if (pending.Any(change => change.Kind == ChangeStates.GroupCreate))
        {
            return;
        }

        ChangeRow? existing = pending.FirstOrDefault(change => change.Kind == ChangeStates.GroupMembers);
        ChangePayload payload = existing is null ? new ChangePayload() : ChangePayload.Read(existing.Payload);
        var add = new List<long>(payload.Add ?? []);
        var remove = new List<long>(payload.Remove ?? []);
        foreach (long contact in added)
        {
            if (!remove.Remove(contact) && !add.Contains(contact))
            {
                add.Add(contact);
            }
        }

        foreach (long contact in removed)
        {
            if (!add.Remove(contact) && !remove.Contains(contact))
            {
                remove.Add(contact);
            }
        }

        payload.Add = add.Count == 0 ? null : [.. add];
        payload.Remove = remove.Count == 0 ? null : [.. remove];
        if (existing is not null)
        {
            if (add.Count == 0 && remove.Count == 0)
            {
                Delete(connection, transaction, existing.Id);
            }
            else
            {
                SetPayload(connection, transaction, existing.Id, payload);
            }
        }
        else if (add.Count > 0 || remove.Count > 0)
        {
            Insert(connection, transaction, group.Book, null, group.Id, ChangeStates.GroupMembers, payload, group.ETag, group.Name, now);
        }
    }

    /// <summary>
    /// 刪除群組。還沒送出的新增：群組直接刪除，傳回 <see langword="true"/>；否則捨棄還沒送出的改名與成員的增減、標示等待刪除並記下意圖。
    /// </summary>
    public static bool GroupDeleted(SqliteConnection connection, SqliteTransaction transaction, GroupRow group, long now)
    {
        List<ChangeRow> live = ContactRows.ChangesOf(connection, transaction, null, group.Id);
        if (live.Any(change => change.Kind == ChangeStates.GroupCreate && change.State != ChangeStates.Sending))
        {
            ContactRows.Execute(connection, transaction, "DELETE FROM contact_group WHERE id = @id", ("@id", group.Id));
            return true;
        }

        foreach (ChangeRow change in live.Where(change => change.Kind is ChangeStates.GroupRename or ChangeStates.GroupMembers && change.State != ChangeStates.Sending))
        {
            Delete(connection, transaction, change.Id);
        }

        ContactRows.Execute(connection, transaction, "UPDATE contact_group SET pending_delete = 1, modified_at = @now WHERE id = @id", ("@now", now), ("@id", group.Id));
        Insert(connection, transaction, group.Book, null, group.Id, ChangeStates.GroupDelete, new ChangePayload(), group.ETag, group.Name, now);
        return false;
    }

    /// <summary>
    /// 把一筆變更改為放棄（需要處理，不再指向對象）：保存對象當時的欄位（<paramref name="card"/>，可以沒有）與失敗的分類。
    /// </summary>
    public static void Abandon(SqliteConnection connection, SqliteTransaction transaction, ChangeRow change, string reason, string? error, ContactCard? card)
    {
        ChangePayload payload = ChangePayload.Read(change.Payload);
        if (card is not null)
        {
            payload.WithAfter(card);
        }

        ContactRows.Execute(
            connection,
            transaction,
            """
            UPDATE contact_change SET contact_id = NULL, group_id = NULL, state = 'attention', attention_reason = @reason, last_error = @error, payload = @payload
            WHERE id = @id
            """,
            ("@reason", reason),
            ("@error", error),
            ("@payload", payload.Write()),
            ("@id", change.Id));
    }

    public static void Delete(SqliteConnection connection, SqliteTransaction transaction, long change) =>
        ContactRows.Execute(connection, transaction, "DELETE FROM contact_change WHERE id = @id", ("@id", change));

    private static List<ChangeRow> PendingOf(SqliteConnection connection, SqliteTransaction transaction, long group) =>
        [.. ContactRows.ChangesOf(connection, transaction, null, group).Where(change => change.State == ChangeStates.Pending)];

    private static void SetPayload(SqliteConnection connection, SqliteTransaction transaction, long change, ChangePayload payload) =>
        ContactRows.Execute(connection, transaction, "UPDATE contact_change SET payload = @payload WHERE id = @id", ("@payload", payload.Write()), ("@id", change));

    private static void Insert(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long book,
        long? contact,
        long? group,
        string kind,
        ChangePayload payload,
        string? baseETag,
        string title,
        long now) =>
        ContactRows.Execute(
            connection,
            transaction,
            """
            INSERT INTO contact_change (address_book_id, contact_id, group_id, kind, payload, base_etag, title, state, created_at)
            VALUES (@book, @contact, @group, @kind, @payload, @base, @title, 'pending', @now)
            """,
            ("@book", book),
            ("@contact", contact),
            ("@group", group),
            ("@kind", kind),
            ("@payload", payload.Write()),
            ("@base", baseETag),
            ("@title", title),
            ("@now", now));
}
