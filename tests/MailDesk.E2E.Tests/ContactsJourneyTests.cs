using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 聯絡人的旅程，在「這台電腦」通訊錄（不需要帳號與伺服器）：新增兩位、瀏覽與搜尋、編輯、新增群組並加入成員、
/// 刪除（確認）。全部以介面自動化的模式操作（叫用、設定值、選取），不送出鍵盤或滑鼠的輸入；
/// 純鍵盤的三欄焦點循環另外寫成明確執行的測試（需要前景）。
/// </summary>
public sealed class ContactsJourneyTests
{
    private const string Ming = "王小明";
    private const string Amy = "Amy Chen";
    private const string Group = "朋友";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    [Fact]
    public void Contacts_on_this_computer_are_added_browsed_searched_edited_grouped_and_deleted()
    {
        using AppSession session = AppSession.Launch(OperationJourneyTests.Options());
        try
        {
            Journey(session);
        }
        catch (Exception exception)
        {
            // 結束時刪除設定檔的失敗會蓋過原本的失敗；先把原因寫進測試輸出
            TestContext.Current.TestOutputHelper?.WriteLine(exception.ToString());
            throw;
        }

        Assert.Equal(0, session.Close());
        WaitUntilProfileIsReleased(session);
    }

    private static void Journey(AppSession session)
    {
        Invoke(session, "MailDesk.NavRail.Contacts");
        session.FindElement("MailDesk.Contacts.Sources", Timeout);

        // 新增：表單預設存入「這台電腦」，說明只存在這台電腦
        AddContact(session, Ming, "ming@example.com");
        AddContact(session, Amy, "amy@example.org");
        WaitForRows(session, [Amy, Ming]);

        // 瀏覽：選取一位，詳情顯示來源與欄位
        Select(Row(session, Ming));
        WaitFor(() => HasField(session, "電子郵件：ming@example.com"), "The detail did not show the selected contact.");

        // 搜尋：名稱的子字串
        session.FindElement("MailDesk.Contacts.Search").Patterns.Value.Pattern.SetValue("小明");
        WaitForRows(session, [Ming]);
        session.FindElement("MailDesk.Contacts.Search").Patterns.Value.Pattern.SetValue(string.Empty);
        WaitForRows(session, [Amy, Ming]);

        // 編輯：加上公司，儲存後詳情顯示它
        Select(Row(session, Ming));
        Invoke(session, "MailDesk.Contacts.Edit");
        session.FindElement("MailDesk.Contacts.Editor.Company", Timeout).Patterns.Value.Pattern.SetValue("青嶼科技");
        Invoke(session, "MailDesk.Contacts.Editor.Save");
        WaitFor(() => HasField(session, "公司：青嶼科技"), "The edited company did not appear in the detail.");

        // 群組：在「這台電腦」新增群組（之後選取它），再回到通訊錄把王小明加入
        Select(Source(session, "這台電腦"));
        Invoke(session, "MailDesk.Contacts.NewGroup");
        session.FindElement("MailDesk.Contacts.Group.Name", Timeout).Patterns.Value.Pattern.SetValue(Group);
        Invoke(session, "MailDesk.Contacts.Group.Save");
        WaitFor(() => Source(session, Group).Patterns.SelectionItem.Pattern.IsSelected.Value, "The new group was not selected.");
        WaitForRows(session, []);

        Select(Source(session, "這台電腦"));
        WaitForRows(session, [Amy, Ming]);
        Select(Row(session, Ming));
        Invoke(session, "MailDesk.Contacts.AddToGroup");
        AutomationElement choices = session.FindElement("MailDesk.Contacts.Group.Choices", Timeout);
        Select(choices.FindFirstDescendant(condition => condition.ByControlType(ControlType.ListItem).And(condition.ByName(Group)))
            ?? throw new InvalidOperationException("The group is not offered."));
        Invoke(session, "MailDesk.Contacts.Group.Add");
        Select(Source(session, Group));
        WaitForRows(session, [Ming]);

        // 刪除：先確認，之後清單不再有那一位
        Select(Source(session, "這台電腦"));
        WaitForRows(session, [Amy, Ming]);
        Select(Row(session, Amy));
        Invoke(session, "MailDesk.Contacts.Delete");
        Assert.Equal("刪除聯絡人", session.FindElement("Dialog.Primary", Timeout).Name);
        Invoke(session, "Dialog.Primary");
        WaitForRows(session, [Ming]);
    }

    /// <summary>
    /// 純鍵盤：聯絡人顯示時 F6 依序經過通訊錄與群組、清單與詳情三欄（不必先以滑鼠點過任何一欄，也沒有選取任何聯絡人），
    /// 經過狀態列等其他區域後繞回通訊錄與群組。需要前景，明確執行。
    /// </summary>
    [Fact(Explicit = true)]
    public void F6_moves_through_the_address_books_the_list_and_the_detail()
    {
        using AppSession session = AppSession.Launch(OperationJourneyTests.Options());
        Invoke(session, "MailDesk.NavRail.Contacts");
        AddContact(session, Ming, "ming@example.com");
        WaitForRows(session, [Ming]);
        Select(Source(session, "這台電腦"));
        WaitForRows(session, [Ming]);
        if (!KeyboardInput.TryBringToForeground(session.MainWindowHandle, TimeSpan.FromSeconds(3)))
        {
            throw new ForegroundLostException("The window under test could not be brought to the foreground; the keyboard path was not run.");
        }

        List<string> visited = [];
        for (int press = 0; press < 10; press++)
        {
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.F6);
            Shell.Settle();
            visited.Add(PaneOf(session));
        }

        string order = string.Join(" > ", visited);
        Assert.True(order.Contains("Sources > List > Detail", StringComparison.Ordinal), "F6 visited: " + order);
        int first = visited.IndexOf("Sources");
        Assert.True(visited.IndexOf("Sources", first + 1) > first, "F6 did not come back around to the address books: " + order);
        Assert.Contains("other", visited);
        Assert.Equal(0, session.Close());
        WaitUntilProfileIsReleased(session);
    }

    /// <summary>
    /// 應用程式結束之後，網頁區的瀏覽器行程可能還要一下子才放開設定檔中的檔案；等到都能獨佔開啟，
    /// 結束時刪除設定檔才不會因為檔案還在使用中而失敗。
    /// </summary>
    private static void WaitUntilProfileIsReleased(AppSession session) =>
        Wait.UntilTrue(
            () => Directory.EnumerateFiles(session.ProfileDirectory, "*", SearchOption.AllDirectories).All(file =>
            {
                try
                {
                    using FileStream stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
                    return true;
                }
                catch (IOException)
                {
                    return false;
                }
                catch (UnauthorizedAccessException)
                {
                    return true;
                }
            }),
            TimeSpan.FromSeconds(15));

    private static void AddContact(AppSession session, string name, string address)
    {
        Invoke(session, "MailDesk.Contacts.New");
        session.FindElement("MailDesk.Contacts.Editor.DisplayName", Timeout).Patterns.Value.Pattern.SetValue(name);
        session.FindElement("MailDesk.Contacts.Editor.Email").Patterns.Value.Pattern.SetValue(address);
        Invoke(session, "MailDesk.Contacts.Editor.Save");
        WaitFor(() => session.TryFindElement("MailDesk.Contacts.Editor", TimeSpan.FromMilliseconds(200)) is null, $"The form for {name} stayed open.");
    }

    /// <summary>詳情的欄位（唯讀的文字方塊，輔助名稱是「欄位：值」）中有這一個。</summary>
    private static bool HasField(AppSession session, string name) =>
        session.TryFindElement("MailDesk.Contacts.Detail.Fields", TimeSpan.FromMilliseconds(200)) is { } fields
        && fields.FindAllDescendants().Any(element => element.Name == name);

    private static void Invoke(AppSession session, string automationId)
    {
        AutomationElement element = session.FindElement(automationId, Timeout);
        WaitFor(() => element.IsEnabled, automationId + " stayed disabled.");
        element.Patterns.Invoke.Pattern.Invoke();
    }

    private static void Select(AutomationElement item)
    {
        item.Patterns.SelectionItem.Pattern.Select();
        Shell.Settle();
    }

    private static AutomationElement Row(AppSession session, string title) =>
        Rows(session).FirstOrDefault(row => row.Name.StartsWith(title + ",", StringComparison.Ordinal) || row.Name == title)
        ?? throw new InvalidOperationException($"No row for {title}: " + string.Join(" | ", Rows(session).Select(row => row.Name)));

    private static AutomationElement Source(AppSession session, string title) =>
        session.FindElement("MailDesk.Contacts.Sources").FindAllChildren(condition => condition.ByControlType(ControlType.ListItem))
            .FirstOrDefault(item => item.Name == title || item.Name.StartsWith(title + "，", StringComparison.Ordinal) || item.Name.StartsWith(title + ",", StringComparison.Ordinal))
        ?? throw new InvalidOperationException($"No address book or group named {title}.");

    private static AutomationElement[] Rows(AppSession session) =>
        session.FindElement("MailDesk.Contacts.List").FindAllChildren(condition => condition.ByControlType(ControlType.ListItem));

    /// <summary>清單恰好是這些聯絡人（排列的順序由資料庫的排序決定，這裡不比較）。</summary>
    private static void WaitForRows(AppSession session, string[] titles)
    {
        bool matched = Wait.UntilTrue(
            () => Rows(session).Select(row => row.Name.Split(',')[0]).Order(StringComparer.Ordinal).SequenceEqual(titles.Order(StringComparer.Ordinal)),
            Timeout);
        Assert.True(matched, $"Expected rows [{string.Join(", ", titles)}] but saw [{string.Join(" | ", Rows(session).Select(row => row.Name))}].");
    }

    private static void WaitFor(Func<bool> condition, string failure) =>
        Assert.True(Wait.UntilTrue(() =>
        {
            try
            {
                return condition();
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                return false;
            }
        }, Timeout), failure);

    /// <summary>焦點所在的聯絡人窗格：通訊錄與群組、清單（含搜尋欄）、詳情（含表單與面板），或其他。</summary>
    private static string PaneOf(AppSession session)
    {
        if (session.FocusedElement() is not { } focused)
        {
            return "none";
        }

        foreach (AutomationElement node in session.AncestorsOf(focused).Prepend(focused))
        {
            switch (node.Properties.AutomationId.ValueOrDefault)
            {
                case "MailDesk.Contacts.Sources":
                    return "Sources";
                case "MailDesk.Contacts.List" or "MailDesk.Contacts.Search":
                    return "List";
                case "MailDesk.Contacts.Detail" or "MailDesk.Contacts.Editor" or "MailDesk.Contacts.Panel" or "MailDesk.Contacts.NoSelection":
                    return "Detail";
                case "MailDesk.MainWindow":
                    return "other";
            }
        }

        return "other";
    }
}
