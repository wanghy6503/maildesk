using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;


namespace MailDesk.E2E.Tests.Harness;

/// <summary>主視窗各部分的自動化識別碼。</summary>
internal static class ShellIds
{
    public const string MainWindow = "MailDesk.MainWindow";
    public const string Search = "MailDesk.Search";
    public const string Attention = "MailDesk.Attention";
    public const string CommandBar = "MailDesk.CommandBar";
    public const string ViewOptions = "MailDesk.CommandBar.ViewOptions";
    public const string More = "MailDesk.CommandBar.More";
    public const string NavRail = "MailDesk.NavRail";
    public const string NavRailMail = "MailDesk.NavRail.Mail";
    public const string NavRailSettings = "MailDesk.NavRail.Settings";
    public const string FolderPane = "MailDesk.FolderPane";
    public const string AccountStatus = "MailDesk.FolderPane.AccountStatus";
    public const string AccountStatusMessage = "MailDesk.FolderPane.AccountStatusMessage";
    public const string AccountStatusActions = "MailDesk.FolderPane.AccountStatusActions";
    public const string FolderFlyout = "MailDesk.FolderFlyout";
    public const string FolderSplitter = "MailDesk.FolderSplitter";
    public const string ListPane = "MailDesk.ListPane";
    public const string ListTitle = "MailDesk.ListPane.Title";
    public const string ListRows = "MailDesk.ListPane.Rows";
    public const string ListEmpty = "MailDesk.ListPane.Empty";
    public const string ListSplitter = "MailDesk.ListSplitter";
    public const string ReadingPane = "MailDesk.ReadingPane";
    public const string ReadingEmpty = "MailDesk.ReadingPane.Empty";
    public const string ReadingBatch = "MailDesk.ReadingPane.Batch";
    public const string ReadingSubject = "MailDesk.ReadingPane.Subject";
    public const string ReadingPage = "MailDesk.ReadingPane.Page";
    public const string ReadingSplitter = "MailDesk.ReadingSplitter";
    /// <summary>
    /// 狀態列、通知列與命令列本身是沒有自動化節點的容器（WPF 只為有自己的自動化對應的控制項建立節點），
    /// 因此以它們範本中的控制項作為代表。
    /// </summary>
    public const string StatusText = "StatusBar.Status";

    public const string NotificationDismiss = "NotificationBar.Dismiss";
    public const string Settings = "MailDesk.Settings";
    public const string SettingsTheme = "MailDesk.Settings.Theme";
    public const string SettingsDensity = "MailDesk.Settings.Density";
    public const string SettingsReadingPane = "MailDesk.Settings.ReadingPane";
    public const string SettingsAll = "MailDesk.Settings.AllSettings";
    public const string SettingsCenter = "MailDesk.SettingsCenter";
    public const string SettingsCenterSearch = "MailDesk.SettingsCenter.Search";
    public const string SettingsCenterCategories = "MailDesk.SettingsCenter.Categories";
    public const string SettingsCenterPages = "MailDesk.SettingsCenter.Pages";
    public const string SettingsCenterResults = "MailDesk.SettingsCenter.Results";
    public const string CommandPalette = "MailDesk.CommandPalette";
    public const string CommandPaletteFilter = "MailDesk.CommandPalette.Filter";
    public const string CommandPaletteClose = "MailDesk.CommandPalette.Close";
    public const string ShortcutHelp = "MailDesk.ShortcutHelp";
    public const string ShortcutHelpGroups = "MailDesk.ShortcutHelp.Groups";
    public const string ShortcutHelpClose = "MailDesk.ShortcutHelp.Close";
    public const string Notifications = "MailDesk.Notifications";
    public const string Toast = "MailDesk.Toast";

    /// <summary>命令的識別字同時是命令列按鈕與選單項目的自動化識別碼。</summary>
    public const string ReadingPaneRight = "view.readingPane.right";
    public const string ReadingPaneBottom = "view.readingPane.bottom";
    public const string ReadingPaneOff = "view.readingPane.off";
    public const string ToggleFolderPane = "view.toggleFolderPane";
    public const string DensityCompact = "view.density.compact";
    public const string CommandPaletteCommand = "app.commandPalette";
    public const string Back = "workspace.back";
    public const string ShowShortcuts = "app.showShortcuts";
    public const string FilterUnread = "list.filter.unread";
}

/// <summary>
/// 以 UI Automation 操作主視窗。只使用自動化的樣式（叫用、選取、設定數值），
/// 不模擬系統層級的鍵盤或滑鼠輸入，因此不需要取得前景，也不會影響使用者正在操作的其他程式。
/// </summary>
internal sealed class Shell(AppSession session)
{
    private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(5);

    public AppSession Session { get; } = session;

    /// <summary>目前已建立的郵件列。清單有虛擬化，只會列出畫面上附近的那些。</summary>
    public AutomationElement[] Rows() =>
        [.. Session.FindElement(ShellIds.ListRows)
            .FindAllDescendants(condition => condition.ByClassName("MailRow"))];

    public AutomationElement Row(int index)
    {
        AutomationElement[]? rows = Wait.Until(
            () => Rows() is { Length: > 0 } found && found.Length > index ? found : null,
            SettleTimeout);
        Assert.True(rows is not null, $"The list did not show at least {index + 1} rows.");
        return rows![index];
    }

    /// <summary>把一列設為唯一的選取；清單原本沒有選取時等同使用者點一下。</summary>
    public void SelectRow(int index) => Row(index).Patterns.SelectionItem.Pattern.Select();

    /// <summary>把一列加入選取，形成多選。</summary>
    public void AddRowToSelection(int index) => Row(index).Patterns.SelectionItem.Pattern.AddToSelection();

    /// <summary>叫用一列：只選取它並開啟，與在列上按 Enter 相同；閱讀窗格關閉或視窗太窄時閱讀檢視取代清單。</summary>
    public void OpenRow(int index) => Row(index).Patterns.Invoke.Pattern.Invoke();

    /// <summary>
    /// 等到閱讀頁的內容穩定：網頁內容在輔助技術的樹中出現，而且節點數連續幾次不再改變（卡片與郵件框架都已載入）。
    /// 網頁節點的型別依瀏覽器的對應而定，因此只看數量。
    /// </summary>
    /// <remarks>
    /// 瀏覽器偶爾一直沒有把網頁內容交給輔助技術（畫面已經顯示，樹中只有外框的節點）。這時無法由節點判斷，
    /// 改為固定多等一下再繼續；這個等待只是讓截圖拍到載入完成的畫面，郵件內容是否正確由閱讀的測試斷言。
    /// </remarks>
    public void WaitForReadingContent()
    {
        AutomationElement page = Session.FindElement(ShellIds.ReadingPage);
        int last = -1;
        int stable = 0;
        bool settled = Wait.UntilTrue(
            () =>
            {
                int count = page.FindAllDescendants().Length;
                stable = count > 5 && count == last ? stable + 1 : 0;
                last = count;
                return stable >= 3;
            },
            TimeSpan.FromSeconds(20));
        if (!settled && last <= 2)
        {
            TestContext.Current.TestOutputHelper?.WriteLine("The browser exposed no accessible content for the reading page; waited a fixed time instead.");
            Thread.Sleep(2000);
            return;
        }

        Assert.True(settled, $"The reading page did not settle; it last had {last} accessible elements.");
    }

    /// <summary>
    /// 快捷鍵速查中所有的文字。生效的綁定以文字列在各個命令旁邊，是確認綁定的最直接證據；
    /// 選單項目的快捷鍵提示畫在控制項範本中，輔助技術看不到它。
    /// </summary>
    public string ShortcutHelpText() => string.Join(
        " ",
        Session.FindElement(ShellIds.ShortcutHelpGroups)
            .FindAllDescendants(condition => condition.ByControlType(ControlType.Text))
            .Select(element => element.Properties.Name.ValueOrDefault ?? string.Empty)
            .Where(text => !string.IsNullOrWhiteSpace(text)));

    /// <summary>以覆蓋介面自己的關閉按鈕收起它。</summary>
    public void CloseOverlay(string closeButtonId, string overlayId)
    {
        Session.FindElement(closeButtonId).Patterns.Invoke.Pattern.Invoke();
        Assert.True(
            Wait.UntilTrue(() => Session.TryFindElement(overlayId, TimeSpan.FromMilliseconds(200)) is null, SettleTimeout),
            $"The overlay '{overlayId}' was still shown after its close button was invoked.");
    }

    /// <summary>開啟命令列的選單並叫用其中一個命令。</summary>
    /// <remarks>
    /// 選單在視窗失去作用中狀態時會自行收起，同時有其他視窗啟動的環境中隨時可能發生，
    /// 因此找不到項目時重新開啟選單，最多三次。
    /// </remarks>
    public void InvokeMenuCommand(string menuButtonId, string commandId)
    {
        AutomationElement? item = null;
        for (int attempt = 0; attempt < 3 && item is null; attempt++)
        {
            Session.FindElement(menuButtonId).Patterns.Invoke.Pattern.Invoke();
            item = Session.TryFindElement(commandId, TimeSpan.FromSeconds(3));
        }

        item ??= Session.FindElement(commandId);
        item.Patterns.Invoke.Pattern.Invoke();

        // 選單關閉後才算完成；還開著時後續的截圖會多出一個彈出層
        Wait.UntilTrue(() => Session.TryFindElement(commandId, TimeSpan.FromMilliseconds(200)) is null, SettleTimeout);
    }

    public void OpenSettingsFlyout()
    {
        Session.FindElement(ShellIds.NavRailSettings).Patterns.Invoke.Pattern.Invoke();
        Session.FindElement(ShellIds.Settings);
    }

    /// <summary>設定按鈕是開關；再按一次收起飛出面板。</summary>
    public void CloseSettingsFlyout() => Toggle(ShellIds.NavRailSettings, ShellIds.Settings, open: false);

    /// <summary>以快速設定的「所有設定」開啟設定中心（飛出視窗隨之收起），等到設定中心的視窗出現。</summary>
    public AutomationElement OpenSettingsCenter()
    {
        OpenSettingsFlyout();
        Session.FindElement(ShellIds.SettingsAll).Patterns.Invoke.Pattern.Invoke();
        return Session.FindElement(ShellIds.SettingsCenter);
    }

    /// <summary>在設定中心選擇分類（以分類的英文名稱，例如 <c>AppearanceAndLayout</c>），等到分類成為選取的項目。</summary>
    public void ShowSettingsCategory(string category)
    {
        AutomationElement item = Session.FindElement("MailDesk.SettingsCenter.Category." + category);
        item.Patterns.SelectionItem.Pattern.Select();
        Assert.True(
            Wait.UntilTrue(() => item.Patterns.SelectionItem.Pattern.IsSelected.Value, SettleTimeout),
            $"The settings category '{category}' was not selected.");
    }

    /// <summary>在設定中心目前的分類中選擇頁面（分類有兩個以上的頁面時才有頁面清單）。</summary>
    public void ShowSettingsPage(string pageId)
    {
        AutomationElement item = Session.FindElement("MailDesk.SettingsCenter.Page." + pageId);
        item.Patterns.SelectionItem.Pattern.Select();
        Assert.True(
            Wait.UntilTrue(() => item.Patterns.SelectionItem.Pattern.IsSelected.Value, SettleTimeout),
            $"The settings page '{pageId}' was not selected.");
    }

    /// <summary>以視窗的關閉樣式關閉設定中心，等到它消失。</summary>
    public void CloseSettingsCenter()
    {
        if (Session.TryFindElement(ShellIds.SettingsCenter, TimeSpan.FromMilliseconds(500)) is not { } window)
        {
            return;
        }

        window.Patterns.Window.Pattern.Close();
        Assert.True(
            Wait.UntilTrue(() => Session.TryFindElement(ShellIds.SettingsCenter, TimeSpan.FromMilliseconds(200)) is null, SettleTimeout),
            "The settings center did not close.");
    }

    /// <summary>展開下拉選單，以輔助技術選取名稱相同的項目再收合，等到它成為選取的值。</summary>
    public void ChooseInComboBox(string automationId, string name)
    {
        AutomationElement box = Session.FindElement(automationId);
        box.Patterns.ExpandCollapse.Pattern.Expand();
        AutomationElement item = Wait.Until(
            () => box.FindAllDescendants().FirstOrDefault(child => child.Name == name && child.Patterns.SelectionItem.IsSupported),
            SettleTimeout) ?? throw new InvalidOperationException($"'{automationId}' has no item named '{name}'.");
        item.Patterns.SelectionItem.Pattern.Select();
        box.Patterns.ExpandCollapse.Pattern.Collapse();
        Assert.True(
            Wait.UntilTrue(() => SelectedName(automationId) == name, SettleTimeout),
            $"'{automationId}' is not '{name}'.");
    }

    /// <summary>下拉選單或其他選取控制項目前選取的項目名稱。</summary>
    public string? SelectedName(string automationId) =>
        Session.FindElement(automationId).Patterns.Selection.Pattern.Selection.Value.FirstOrDefault()?.Name;

    /// <summary>資料夾窗格收起來時，導覽軌的工作區按鈕改為開啟浮動的資料夾面板。</summary>
    public void OpenFolderFlyout() => Toggle(ShellIds.NavRailMail, ShellIds.FolderFlyout, open: true);

    public void CloseFolderFlyout() => Toggle(ShellIds.NavRailMail, ShellIds.FolderFlyout, open: false);

    private void Toggle(string buttonId, string contentId, bool open)
    {
        if (open)
        {
            Session.FindElement(buttonId).Patterns.Invoke.Pattern.Invoke();
            Session.FindElement(contentId);
            return;
        }

        // 彈出層可能已經自行收起；這時再按一次反而會把它打開
        if (Session.TryFindElement(contentId, TimeSpan.FromMilliseconds(200)) is null)
        {
            return;
        }

        Session.FindElement(buttonId).Patterns.Invoke.Pattern.Invoke();
        Wait.UntilTrue(() => Session.TryFindElement(contentId, TimeSpan.FromMilliseconds(200)) is null, SettleTimeout);
    }

    /// <summary>設定分隔線兩側窗格的尺寸；分隔線在輔助技術中是一個可調整的數值。</summary>
    public void SetSplitter(string splitterId, double value) =>
        Session.FindElement(splitterId).Patterns.RangeValue.Pattern.SetValue(value);

    public double GetSplitter(string splitterId) =>
        Session.FindElement(splitterId).Patterns.RangeValue.Pattern.Value.Value;

    /// <summary>等待閱讀區顯示單一討論串：標頭的主旨出現。</summary>
    public AutomationElement WaitForThread()
    {
        AutomationElement subject = Session.FindElement(ShellIds.ReadingSubject);
        Wait.UntilTrue(() => !string.IsNullOrWhiteSpace(subject.Name), SettleTimeout);
        return subject;
    }

    /// <summary>等待版面重新排列後再擷取畫面，否則會拍到尚未套用的中間狀態。</summary>
    public string Capture(string name)
    {
        Settle();
        return Session.CaptureScreenshot(name);
    }

    /// <summary>
    /// 只擷取一個元素。飛出面板與選單是獨立的最上層視窗，不會出現在主視窗自己的畫面中，
    /// 因此改為擷取它們所在的那個視窗中屬於該元素的範圍。
    /// </summary>
    /// <param name="reopen">
    /// 元素已經不在時先執行這個動作再擷取，最多三次。彈出層在視窗失去作用中狀態時會自行收起，
    /// 同時有其他視窗啟動的環境中隨時可能發生，而且可能在重新開啟之後又再收起。
    /// </param>
    public string Capture(string name, string automationId, Action? reopen = null)
    {
        Settle();
        AutomationElement? element = Session.TryFindElement(automationId, TimeSpan.FromSeconds(1));
        for (int attempt = 0; attempt < 3 && element is null && reopen is not null; attempt++)
        {
            reopen();
            Settle();
            element = Session.TryFindElement(automationId, TimeSpan.FromSeconds(1));
        }

        return Session.CaptureScreenshot(name, element ?? Session.FindElement(automationId));
    }

    /// <summary>給介面一點時間完成版面、動畫與非同步載入。</summary>
    public static void Settle() => Thread.Sleep(600);

    /// <summary>
    /// 目前擁有鍵盤焦點的區域。狀態列、命令列與導覽軌本身沒有自動化節點，因此由焦點所在元素
    /// 或它的祖先的識別碼判斷；命令列上的按鈕以命令識別字為識別碼。
    /// </summary>
    public string FocusedRegion()
    {
        if (Session.FocusedElement() is not { } focused)
        {
            return "none";
        }

        foreach (AutomationElement node in Session.AncestorsOf(focused))
        {
            string id = node.Properties.AutomationId.ValueOrDefault ?? string.Empty;
            switch (id)
            {
                case ShellIds.Search:
                case "SearchInput":
                case "SearchScope":
                    return "TitleSearch";
                case ShellIds.ViewOptions:
                case ShellIds.More:
                    return "CommandBar";
                case ShellIds.NavRailMail:
                case ShellIds.NavRailSettings:
                case ShellIds.FolderPane:
                case ShellIds.FolderFlyout:
                    return "Navigation";
                case ShellIds.ListPane:
                    return "List";
                case ShellIds.ReadingPane:
                    return "Reading";
                case ShellIds.StatusText:
                    return "StatusBar";
                default:
                    if (id.StartsWith("mail.", StringComparison.Ordinal))
                    {
                        return "CommandBar";
                    }

                    break;
            }
        }

        // 網頁內容是瀏覽器自己的視窗，在自動化的樹中不掛在閱讀窗格底下，以類別名稱辨認
        return Session.AncestorsOf(focused).Any(node =>
            (node.Properties.ClassName.ValueOrDefault ?? string.Empty).StartsWith("Chrome_", StringComparison.Ordinal))
            ? "Reading"
            : "unknown";
    }

    public bool IsVisible(string automationId) =>
        Session.TryFindElement(automationId, TimeSpan.FromMilliseconds(500)) is { } element
        && !element.Properties.IsOffscreen.ValueOrDefault;

    public string StatusText() => Session.FindElement(ShellIds.StatusText).Name;
}
