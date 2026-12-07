using System.Text;
using FlaUI.Core.AutomationElements;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 電腦上的郵件檔與原始郵件的旅程：以 <c>.eml</c> 檔的路徑啟動時，郵件檔在自己的閱讀視窗中開啟，
/// 標頭有「匯入到本機封存」「另存」「檢視原始內容」；按「檢視原始內容」開啟原始郵件視窗並顯示完整原始內容；
/// 按「匯入到本機封存」之後資料夾窗格出現本機封存。
/// </summary>
/// <remarks>
/// <para>
/// 只使用 UI Automation 的叫用，不送出作業系統層級的鍵盤或滑鼠輸入，也不把視窗帶到前景。
/// 檔案對話框是系統的對話框，這裡一律不碰：開啟改以啟動參數，匯入是視窗自己的按鈕（匯入到預設資料夾，不開對話框）。
/// </para>
/// <para>
/// 標為明確執行：本機封存的介面（<c>AddLocalArchiveInterface</c>）接到外殼之前不會通過，由整合的一方決定何時納入例行執行。
/// </para>
/// </remarks>
public sealed class MessageFileJourneyTests
{
    private const string ReaderWindowId = "MailDesk.ReaderWindow";
    private const string ReaderSubjectId = "MailDesk.ReaderWindow.Subject";
    private const string RawWindowId = "MailDesk.RawMessage";
    private const string RawContentId = "MailDesk.RawMessage.Content";
    private const string ImportActionId = "messageFile.import";
    private const string SaveAsActionId = "messageFile.saveAs";
    private const string ViewRawActionId = "messageFile.viewRaw";
    private const string Subject = "設計檢視的紀錄";
    private const string MessageIdHeader = "<journey-1@example.com>";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    [Fact(Explicit = true)]
    public void F01_launching_with_an_eml_file_opens_it_in_its_own_window_with_the_file_actions()
    {
        string file = WriteMessageFile();
        using AppSession session = Launch(file);
        try
        {
            AutomationElement window = WaitForFileWindow(session);
            Assert.NotNull(Within(window, ImportActionId));
            Assert.NotNull(Within(window, SaveAsActionId));
            Assert.NotNull(Within(window, ViewRawActionId));
            session.CaptureScreenshot("f01-message-file", window);

            window.Patterns.Window.Pattern.Close();
            Assert.True(Wait.UntilTrue(() => FileWindows(session).Length == 0, Timeout), "The message file window did not close.");
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("f01");
            throw;
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact(Explicit = true)]
    public void F02_viewing_the_source_of_an_opened_file_shows_its_complete_raw_content()
    {
        string file = WriteMessageFile();
        using AppSession session = Launch(file);
        try
        {
            AutomationElement window = WaitForFileWindow(session);
            Within(window, ViewRawActionId)!.Patterns.Invoke.Pattern.Invoke();

            AutomationElement? raw = Wait.Until(() => RawWindows(session).FirstOrDefault(), Timeout);
            Assert.True(raw is not null, "No raw message window appeared.");
            AutomationElement content = session.FindElement(RawContentId);
            Assert.True(
                Wait.UntilTrue(() => content.Patterns.Value.Pattern.Value.Value.Contains(MessageIdHeader, StringComparison.Ordinal), Timeout),
                "The raw message window does not show the message's headers.");

            // 原始內容是檔案本身的位元組：標頭與內文都原樣出現，沒有經過任何轉譯
            string text = content.Patterns.Value.Pattern.Value.Value;
            Assert.Contains("Content-Type: text/html", text, StringComparison.Ordinal);
            Assert.Contains("<p>附上首頁的視覺方向。</p>", text, StringComparison.Ordinal);
            session.CaptureScreenshot("f02-raw-message", raw!);

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("f02");
            throw;
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact(Explicit = true)]
    public void F03_importing_an_opened_file_creates_the_local_archive_in_the_folder_pane()
    {
        string file = WriteMessageFile();
        using AppSession session = Launch(file);
        try
        {
            AutomationElement window = WaitForFileWindow(session);
            Within(window, ImportActionId)!.Patterns.Invoke.Pattern.Invoke();

            AutomationElement folders = session.FindElement(ShellIds.FolderPane);
            Assert.True(
                Wait.UntilTrue(() => folders.FindFirstDescendant(condition => condition.ByName("本機封存")) is not null, Timeout),
                "The folder pane does not show the local archive after the import.");
            session.CaptureScreenshot("f03-local-archive", session.MainWindow);

            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot("f03");
            throw;
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static AppSession Launch(string file) => AppSession.Launch(new AppLaunchOptions
    {
        Theme = AppTheme.Light,
        PrepareProfile = ProfileSettings.InChinese().Window(20, 20, 1440, 900).Prepare,
        ExtraArguments = [file],
    });

    /// <summary>一封 HTML 的郵件檔；路徑在暫存目錄下，測試結束時刪除。</summary>
    private static string WriteMessageFile()
    {
        string path = Path.Combine(Path.GetTempPath(), $"maildesk-journey-{Guid.NewGuid():N}.eml");
        File.WriteAllText(
            path,
            string.Join(
                "\r\n",
                "From: 設計 <design@example.org>",
                "To: 我 <me@example.com>",
                $"Subject: =?utf-8?B?{Convert.ToBase64String(Encoding.UTF8.GetBytes(Subject))}?=",
                "Date: Mon, 02 Mar 2026 08:00:00 +0800",
                $"Message-ID: {MessageIdHeader}",
                "MIME-Version: 1.0",
                "Content-Type: text/html; charset=utf-8",
                "Content-Transfer-Encoding: 8bit",
                string.Empty,
                "<p>附上首頁的視覺方向。</p>",
                string.Empty),
            Encoding.UTF8);
        return path;
    }

    /// <summary>等到郵件檔的閱讀視窗出現，而且標頭是檔案中的主旨。</summary>
    private static AutomationElement WaitForFileWindow(AppSession session)
    {
        AutomationElement? window = Wait.Until(() => FileWindows(session).FirstOrDefault(), Timeout);
        Assert.True(window is not null, "No window appeared for the message file.");
        AutomationElement subject = session.FindElement(ReaderSubjectId);
        Assert.True(Wait.UntilTrue(() => subject.Name == Subject, Timeout), "The window does not show the file's subject: " + subject.Name);
        Shell.Settle();
        return window!;
    }

    private static AutomationElement[] FileWindows(AppSession session) => WindowsOf(session, ReaderWindowId);

    private static AutomationElement[] RawWindows(AppSession session) => WindowsOf(session, RawWindowId);

    private static AutomationElement[] WindowsOf(AppSession session, string automationId) =>
        session.MainWindow.Automation.GetDesktop().FindAllChildren(condition =>
            condition.ByProcessId(session.ProcessId).And(condition.ByAutomationId(automationId)));

    private static AutomationElement? Within(AutomationElement window, string automationId) =>
        Wait.Until(() => window.FindFirstDescendant(condition => condition.ByAutomationId(automationId)), Timeout);
}
