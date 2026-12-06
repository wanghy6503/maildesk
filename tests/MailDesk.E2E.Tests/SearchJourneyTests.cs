using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.E2E.Tests.Harness;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.SavedSearches;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 搜尋、閱讀與返回：搜尋結果是一種檢視，沿用同一個清單與閱讀區，說明列說明這台電腦上的涵蓋範圍；
/// 離開搜尋時回到原本的檢視，選取與閱讀區和進入搜尋之前相同。資料是合成的郵件資料庫，不需要伺服器。
/// </summary>
public sealed class SearchJourneyTests
{
    /// <summary>每十個討論串有一個的主旨主題；搜尋它只會找到這些討論串。</summary>
    private const string Query = "系統維護通知";

    private const string SavedSearchName = "維護通知";
    private const string SearchStatusId = "MailDesk.ListPane.SearchStatus";
    private const int MessageCount = 3_000;

    /// <summary>進入搜尋之前選取的列：不是第一列，返回時才看得出選取是還原的而不是預設的。</summary>
    private const int SelectedRow = 3;

    private static readonly TimeSpan ForegroundTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public void J03_a_saved_search_shows_results_in_the_same_list_and_reading_pane_and_the_inbox_keeps_its_selection()
    {
        using AppSession session = AppSession.Launch(Options());
        var shell = new Shell(session);
        try
        {
            string before = SelectThread(shell, SelectedRow);
            string title = session.FindElement(ShellIds.ListTitle).Name;

            // 已儲存的搜尋：在儲存的範圍執行，結果沿用同一個清單，說明列說明涵蓋範圍
            AutomationElement saved = Wait.Until(() => NavItem(session, SavedSearchName), Timeout)
                ?? throw new InvalidOperationException("The folder pane did not list the saved search: " + NavItemNames(session));
            saved.Patterns.Invoke.Pattern.Invoke();
            AssertResults(session, shell);

            // 開啟一個結果：閱讀區顯示它，與一般的檢視相同
            string result = SelectThread(shell, 0);
            Assert.Contains(Query, result, StringComparison.Ordinal);
            shell.Capture("j03-saved-search-results");

            // 回到統一收件匣（帳號底下的收件匣是另一個檢視）：選取與閱讀區是進入搜尋之前的那個討論串
            AutomationElement inbox = NavItem(session, "統一收件匣")
                ?? throw new InvalidOperationException("The folder pane has no unified inbox: " + NavItemNames(session));
            inbox.Patterns.Invoke.Pattern.Invoke();
            AssertReturned(session, shell, before);
            Assert.Equal(title, session.FindElement(ShellIds.ListTitle).Name);
            shell.Capture("j03-inbox-restored");

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("j03-saved-search");
            throw;
        }
    }

    /// <summary>
    /// 鍵盤的完整路徑：Ctrl+E 到搜尋欄、輸入查詢、Enter 送出；Esc 一層一層退出：清除文字、焦點回到清單、離開搜尋，
    /// 回到原本的檢視時選取、閱讀區與焦點都還原。
    /// </summary>
    /// <remarks>
    /// 需要真正的鍵盤輸入與前景，在有人使用的桌面上會打斷對方，所以標為明確執行（<c>--explicit only</c>）。
    /// 只在開始時要求一次前景；每送出一個按鍵之前都確認前景仍然是受測視窗，不是時立刻停止並標為無法驗證。
    /// 文字以 Unicode 字元事件輸入，不經過輸入法；組字期間不送出查詢由呈現模型的測試驗證。
    /// </remarks>
    [Fact(Explicit = true)]
    public void J03_by_keyboard_searches_reads_and_escapes_back_to_the_previous_view()
    {
        using AppSession session = AppSession.Launch(Options());
        var shell = new Shell(session);
        try
        {
            string before = SelectThread(shell, SelectedRow);
            RequireForeground(session);
            FocusList(session, shell);

            KeyboardInput.PressChord(session.MainWindowHandle, KeyboardInput.Control, KeyboardInput.E);
            Assert.True(Wait.UntilTrue(() => shell.FocusedRegion() == "TitleSearch", Timeout), $"Ctrl+E moved the focus to {shell.FocusedRegion()}.");
            KeyboardInput.TypeText(session.MainWindowHandle, Query);

            // 沒有以方向鍵選取建議時，Enter 送出輸入的文字
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Enter);
            AssertResults(session, shell);
            shell.Capture("j03-keyboard-results");

            // Esc：搜尋欄有文字時清除文字，仍然是搜尋結果
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Escape);
            Assert.Equal("TitleSearch", shell.FocusedRegion());
            Assert.True(shell.IsVisible(SearchStatusId), "Clearing the search box left the search results.");

            // Esc：搜尋欄是空的時候焦點回到清單
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Escape);
            Assert.True(Wait.UntilTrue(() => shell.FocusedRegion() == "List", Timeout), $"The second Esc moved the focus to {shell.FocusedRegion()}.");
            Assert.True(shell.IsVisible(SearchStatusId), "Returning the focus to the list left the search results.");

            // Esc：離開搜尋，選取、閱讀區與焦點都和進入搜尋之前相同
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.Escape);
            AssertReturned(session, shell, before);
            Assert.True(Wait.UntilTrue(() => shell.FocusedRegion() == "List", Timeout), $"Leaving the search moved the focus to {shell.FocusedRegion()}.");
            shell.Capture("j03-keyboard-returned");

            Assert.Equal(0, session.Close());
        }
        catch (ForegroundLostException exception)
        {
            Assert.Skip($"Not verified: {exception.Message}");
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("j03-keyboard");
            throw;
        }
    }

    /// <summary>合成的郵件資料庫加上一個已儲存的搜尋；不自動標已讀，選取不會改變列的內容。</summary>
    private static AppLaunchOptions Options() => new()
    {
        Theme = AppTheme.Light,
        PrepareProfile = directory =>
        {
            ProfileSettings.InChinese().ManualMarkRead().Window(20, 20, 1440, 900).WriteTo(directory);
            SyntheticMailbox.Create(directory, MessageCount);
            SaveSearch(directory);
        },
    };

    /// <summary>以產品的已儲存搜尋寫入一筆：範圍是所有收件匣，查詢文字是語法樹轉回的正規文字。</summary>
    private static void SaveSearch(string profileDirectory)
    {
        ProfileLayout layout = ProfileLayout.Resolve(profileDirectory);
        var connections = new StorageConnectionFactory(layout.DatabaseFile);
        string query = SearchQueryParser.Parse(Query).Query?.ToQueryText()
            ?? throw new InvalidOperationException("The query of the saved search did not parse.");
        using (var reader = new StorageReader(connections))
        using (var writer = new StorageWriter(connections, [], TimeProvider.System, NullLogger<StorageWriter>.Instance))
        {
            var store = new StorageSavedSearches(reader, writer, TimeProvider.System);
            store.CreateAsync(SavedSearchName, query, new MailboxView(MailboxViewKind.UnifiedInbox), TestContext.Current.CancellationToken)
                .GetAwaiter().GetResult();
        }

        SqliteConnection.ClearAllPools();
    }

    /// <summary>選取一列並等閱讀區顯示它；傳回它的主旨。</summary>
    private static string SelectThread(Shell shell, int row)
    {
        string subject = SubjectOf(shell.Row(row));
        shell.SelectRow(row);
        AutomationElement shown = shell.WaitForThread();
        Assert.True(Wait.UntilTrue(() => shown.Name == subject, Timeout), $"The reading pane showed '{shown.Name}' instead of '{subject}'.");
        return subject;
    }

    /// <summary>搜尋結果：說明列出現並說明這台電腦上的涵蓋範圍，清單只有主旨含有查詢的討論串。</summary>
    private static void AssertResults(AppSession session, Shell shell)
    {
        AutomationElement status = session.FindElement(SearchStatusId, Timeout);
        Assert.True(
            Wait.UntilTrue(() => StatusLines(status).Any(line => line.StartsWith("已搜尋這台電腦上", StringComparison.Ordinal)), Timeout),
            "The search status did not explain the local coverage: " + string.Join(" | ", StatusLines(status)));
        Assert.True(
            Wait.UntilTrue(() => shell.Rows() is { Length: > 0 } rows && rows.All(row => row.Name.Contains(Query, StringComparison.Ordinal)), Timeout),
            "The list did not show only the matching threads: " + string.Join(" | ", shell.Rows().Select(row => row.Name)));
    }

    /// <summary>回到原本的檢視：說明列消失，選取的列與閱讀區都是進入搜尋之前的討論串。</summary>
    private static void AssertReturned(AppSession session, Shell shell, string before)
    {
        Assert.True(
            Wait.UntilTrue(() => session.TryFindElement(SearchStatusId, TimeSpan.FromMilliseconds(200)) is not { } status || status.Properties.IsOffscreen.ValueOrDefault, Timeout),
            "The search status stayed after leaving the search.");
        Assert.True(
            Wait.UntilTrue(() => shell.Rows().Where(row => row.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault).Select(SubjectOf).SingleOrDefault() == before, Timeout),
            "The previous selection was not restored: " + string.Join(" | ", shell.Rows().Where(row => row.Patterns.SelectionItem.Pattern.IsSelected.ValueOrDefault).Select(row => row.Name)));
        AutomationElement subject = shell.WaitForThread();
        Assert.True(Wait.UntilTrue(() => subject.Name == before, Timeout), $"The reading pane showed '{subject.Name}' instead of '{before}' after leaving the search.");
    }

    /// <summary>列的輔助名稱中的主旨「主題 #編號」：輔助名稱中它的前面是以全形逗號分隔的寄件者，回覆的主旨多了「Re: 」。</summary>
    private static string SubjectOf(AutomationElement row)
    {
        Match match = Regex.Match(row.Name, @"[^\s，,:]+ #\d+");
        Assert.True(match.Success, $"The row '{row.Name}' has no synthetic subject.");
        return match.Value;
    }

    private static string[] StatusLines(AutomationElement status) =>
        [.. status.FindAllDescendants(condition => condition.ByControlType(ControlType.Text))
            .Select(text => text.Properties.Name.ValueOrDefault ?? string.Empty)
            .Where(text => text.Length > 0)];

    /// <summary>資料夾窗格中標籤是 <paramref name="name"/> 的項目；有未讀時輔助名稱在標籤之後加上數量。</summary>
    private static AutomationElement? NavItem(AppSession session, string name) =>
        session.FindElement(ShellIds.FolderPane)
            .FindAllDescendants(condition => condition.ByClassName("NavItem"))
            .FirstOrDefault(item => item.Name == name || item.Name.StartsWith(name + "，", StringComparison.Ordinal) || item.Name.StartsWith(name + " ", StringComparison.Ordinal));

    private static string NavItemNames(AppSession session) =>
        string.Join(" | ", session.FindElement(ShellIds.FolderPane).FindAllDescendants(condition => condition.ByClassName("NavItem")).Select(item => item.Name));

    /// <summary>
    /// 把受測視窗帶到前景；系統拒絕時不送出任何按鍵，把結果標為無法驗證。這是整個測試唯一一次主動要求前景。
    /// </summary>
    private static void RequireForeground(AppSession session)
    {
        if (!KeyboardInput.TryBringToForeground(session.MainWindowHandle, ForegroundTimeout))
        {
            throw new ForegroundLostException("The window under test could not be brought to the foreground; the keyboard path was not run.");
        }
    }

    /// <summary>以 F6 在區域之間移動，直到清單擁有焦點。</summary>
    private static void FocusList(AppSession session, Shell shell)
    {
        for (int i = 0; i < 7 && shell.FocusedRegion() != "List"; i++)
        {
            KeyboardInput.Press(session.MainWindowHandle, KeyboardInput.F6);
        }

        Assert.Equal("List", shell.FocusedRegion());
    }
}
