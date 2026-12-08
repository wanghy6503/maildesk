using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Contacts;

/// <summary>聯絡人的命令綁定：「前往聯絡人」，以及聯絡人檢視的動作（命令面板與快捷鍵經由它們執行）。</summary>
public static class ContactsCommands
{
    /// <summary>命令的識別字與聯絡人的動作。</summary>
    public static IReadOnlyDictionary<string, ContactsAction> Actions { get; } = new Dictionary<string, ContactsAction>(StringComparer.Ordinal)
    {
        [CommandIds.ContactsNew] = ContactsAction.New,
        [CommandIds.ContactsEdit] = ContactsAction.Edit,
        [CommandIds.ContactsDelete] = ContactsAction.Delete,
        [CommandIds.ContactsAddToGroup] = ContactsAction.AddToGroup,
        [CommandIds.ContactsRemoveFromGroup] = ContactsAction.RemoveFromGroup,
        [CommandIds.ContactsNewGroup] = ContactsAction.NewGroup,
        [CommandIds.ContactsRenameGroup] = ContactsAction.RenameGroup,
        [CommandIds.ContactsDeleteGroup] = ContactsAction.DeleteGroup,
        [CommandIds.ContactsMergeDuplicates] = ContactsAction.MergeDuplicates,
        [CommandIds.ContactsImport] = ContactsAction.Import,
        [CommandIds.ContactsExport] = ContactsAction.ExportAll,
        [CommandIds.ContactsSyncNow] = ContactsAction.SyncNow,
        [CommandIds.ContactsCopyToThisComputer] = ContactsAction.CopyToThisComputer,
    };

    /// <summary>
    /// 綁定「前往聯絡人」與聯絡人的動作。沒有聯絡人（以範例資料啟動，沒有郵件資料庫）時「前往聯絡人」以
    /// <paramref name="showUnavailableReason"/> 說明原因；所有命令仍有執行者。
    /// </summary>
    public static void Bind(CommandRegistry registry, ContactsViewModel? contacts, Action<string> showUnavailableReason)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(showUnavailableReason);
        registry.Bind(CommandIds.GoToContacts, _ =>
        {
            if (contacts is null)
            {
                showUnavailableReason(ContactsStrings.Get("Unavailable"));
                return;
            }

            contacts.Open();
        });

        foreach ((string id, ContactsAction action) in Actions)
        {
            registry.Bind(id, _ => contacts?.ExecuteAsync(action));
        }
    }

    /// <summary>聯絡人的命令不能執行的原因（命令面板中停用並說明）；不是聯絡人的命令或可以執行時為 <see langword="null"/>。</summary>
    public static string? FindUnavailableReason(ContactsViewModel? contacts, string commandId)
    {
        ArgumentNullException.ThrowIfNull(commandId);
        if (!Actions.TryGetValue(commandId, out ContactsAction action))
        {
            return null;
        }

        return contacts is null ? ContactsStrings.Get("Unavailable") : contacts.UnavailableReason(action);
    }
}
