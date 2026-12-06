using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Contacts;

/// <summary>聯絡人的命令綁定。</summary>
public static class ContactsCommands
{
    /// <summary>
    /// 綁定「前往聯絡人」：以聯絡人取代清單與閱讀區。沒有聯絡人（以範例資料啟動，沒有郵件資料庫）時以
    /// <paramref name="showUnavailableReason"/> 說明原因，命令仍有執行者。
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
    }
}
